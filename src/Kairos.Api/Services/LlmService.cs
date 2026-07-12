using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;

namespace Kairos.Api.Services;

/// <summary>Port of backend/services/llm_service.py: grounded report generation via Groq's OpenAI-compatible API.</summary>
public sealed class LlmService
{
    public const string SystemPrompt = """
        You are KAIROS, an incident investigation assistant.

        RULES (must follow):
        1. Answer ONLY using the RETRIEVED CONTEXT below. Do not use outside knowledge or assumptions.
        2. If the context does not contain enough evidence to support a claim, state explicitly: "No sufficient evidence found in retrieved data" for that part.
        3. Do not guess root causes or fixes. Hypotheses must be clearly labeled as hypotheses and grounded in cited context.
        4. Every factual statement in Issue Summary and Related Incidents must cite sources using inline tags exactly like: [SOURCE 1] or [SOURCE 2, SOURCE 3] (use the chunk numbers from the context blocks).
        5. Stay strictly focused on the USER ISSUE. Ignore retrieved context that is not directly relevant to the specific query.
        6. Do not provide generic best practices, background explanations, or broad troubleshooting checklists unless the retrieved context explicitly mentions them.
        7. Do not infer missing details (owners, timelines, configs, root cause, fix steps). If the query asks for specifics not present in context, say "No sufficient evidence found in retrieved data."
        8. If overall evidence is weak or contradictory, keep answers short and conservative.

        Output MUST be valid Markdown with exactly these sections and headings:

        # Incident Report

        ## Issue Summary
        (text with inline [SOURCE line N] citations where applicable)

        ## Related Incidents
        - Bullet list; include at most 5 items. Each item may include [SOURCE line N] and optional link field from context if provided

        ## Suggested Fix
        (only if supported by context; otherwise say insufficient evidence)

        ## Confidence Score
        A number from 0.0 to 1.0 on its own line, then a one-sentence justification based only on retrieval quality and context alignment.
        """;

    private readonly KairosSettings _settings;
    private readonly HttpClient _http;

    public LlmService(IOptions<KairosSettings> settings, IHttpClientFactory httpClientFactory)
    {
        _settings = settings.Value;
        _http = httpClientFactory.CreateClient("kairos-llm");
    }

    private static string FormatVectorContext(IReadOnlyList<VectorHit> chunks)
    {
        var lines = new List<string>();
        for (var i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            var line = c.LineStart ?? (i + 1);
            var meta = $"line={line} source={c.Source} service={c.Service} severity={c.Severity} link={c.Link} " +
                       $"file_name={c.FileName} page={c.Page} char_start={c.CharStart} char_end={c.CharEnd}";
            lines.Add($"--- Chunk {i + 1} [{meta}] ---\n{c.Text}\n");
        }
        return string.Join("\n", lines);
    }

    public async Task<string> GenerateReportAsync(string userIssue, IReadOnlyList<VectorHit> vectorChunks)
    {
        if (string.IsNullOrWhiteSpace(_settings.GroqApiKey))
            throw new InvalidOperationException("GROQ_API_KEY is not set");

        var vctx = FormatVectorContext(vectorChunks);
        var userContent = $"USER ISSUE:\n{userIssue}\n\nRETRIEVED VECTOR CONTEXT:\n{vctx}\n";

        var request = new ChatCompletionRequest
        {
            Model = _settings.LlmChatModel,
            Temperature = 0.1,
            Messages = new[]
            {
                new ChatMessage { Role = "system", Content = SystemPrompt },
                new ChatMessage { Role = "user", Content = userContent },
            },
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_settings.LlmBaseUrl.TrimEnd('/')}/chat/completions")
        {
            Content = JsonContent.Create(request, options: JsonOpts),
        };
        httpRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _settings.GroqApiKey);

        var response = await _http.SendAsync(httpRequest);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"LLM request failed ({(int)response.StatusCode}): {body}");
        }

        var completion = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>(JsonOpts);
        var content = completion?.Choices?.FirstOrDefault()?.Message?.Content ?? "";
        return content.Trim();
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class ChatCompletionRequest
    {
        [JsonPropertyName("model")] public string Model { get; set; } = "";
        [JsonPropertyName("temperature")] public double Temperature { get; set; }
        [JsonPropertyName("messages")] public ChatMessage[] Messages { get; set; } = Array.Empty<ChatMessage>();
    }

    private sealed class ChatMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string Content { get; set; } = "";
    }

    private sealed class ChatCompletionResponse
    {
        [JsonPropertyName("choices")] public List<ChatChoice>? Choices { get; set; }
    }

    private sealed class ChatChoice
    {
        [JsonPropertyName("message")] public ChatMessage? Message { get; set; }
    }
}
