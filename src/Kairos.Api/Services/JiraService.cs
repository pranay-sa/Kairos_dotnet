using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;

namespace Kairos.Api.Services;

/// <summary>Port of backend/services/jira_service.py.</summary>
public sealed class JiraService
{
    private readonly KairosSettings _settings;
    private readonly HttpClient _http;

    public JiraService(IOptions<KairosSettings> settings, IHttpClientFactory httpClientFactory)
    {
        _settings = settings.Value;
        _http = httpClientFactory.CreateClient("kairos-jira");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public string Base()
    {
        var b = (_settings.JiraBaseUrl ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(b)) throw new InvalidOperationException("JIRA_BASE_URL is not set");
        return b;
    }

    private (string Email, string Token) Auth()
    {
        if (string.IsNullOrEmpty(_settings.JiraEmail) || string.IsNullOrEmpty(_settings.JiraApiToken))
            throw new InvalidOperationException("JIRA_EMAIL / JIRA_API_TOKEN are not set");
        return (_settings.JiraEmail, _settings.JiraApiToken);
    }

    public async Task<JsonObject> SearchIssuesAsync(
        string jql,
        int maxResults = 50,
        IReadOnlyList<string>? fields = null,
        string? nextPageToken = null)
    {
        var baseUrl = Base();
        var (email, token) = Auth();

        var resolvedFields = fields ?? new[]
        {
            "summary", "description", "updated", "created", "priority", "project", "issuetype", "status",
        };

        var query = new List<string>
        {
            $"jql={Uri.EscapeDataString(jql)}",
            $"maxResults={maxResults}",
            $"fields={Uri.EscapeDataString(string.Join(",", resolvedFields))}",
        };
        if (!string.IsNullOrEmpty(nextPageToken))
            query.Add($"nextPageToken={Uri.EscapeDataString(nextPageToken)}");

        var url = $"{baseUrl}/rest/api/3/search/jql?{string.Join("&", query)}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var basicAuth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);

        var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            var msg = $"Jira search failed ({(int)response.StatusCode}).";
            if (!string.IsNullOrWhiteSpace(body)) msg += $" Response: {body[..Math.Min(500, body.Length)]}";
            throw new InvalidOperationException(msg);
        }

        return JsonNode.Parse(body)?.AsObject() ?? new JsonObject();
    }
}
