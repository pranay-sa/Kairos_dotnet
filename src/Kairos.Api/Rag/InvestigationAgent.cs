using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Rag;

public sealed class AgentResult
{
    public string Markdown { get; set; } = "";
    public double ConfidenceScore { get; set; }
    public bool InsufficientData { get; set; }
    public List<VectorHit> VectorHits { get; set; } = new();
}

/// <summary>
/// Port of backend/rag/agent.py. LangGraph's tiny 3-node graph (retrieve_vector -> validate -> generate)
/// has no direct .NET equivalent, so this is re-implemented as a plain sequential method per the same
/// retrieve/validate/generate steps and routing rule, rather than pulling in a general orchestration framework.
/// </summary>
public sealed class InvestigationAgent
{
    private const string InsufficientDataMarkdown = """
        # Incident Report

        ## Issue Summary
        Insufficient data: retrieval confidence is below the configured threshold or no documents were found in the vector store. No sufficient evidence found.

        ## Related Incidents
        - No sufficient evidence found

        ## Suggested Fix
        No sufficient evidence found in retrieved data.

        ## Confidence Score
        0.0 — Not enough grounded context to investigate.
        """;

    private readonly KairosSettings _settings;
    private readonly EmbeddingService _embeddings;
    private readonly QdrantService _qdrant;
    private readonly LlmService _llm;

    public InvestigationAgent(IOptions<KairosSettings> settings, EmbeddingService embeddings, QdrantService qdrant, LlmService llm)
    {
        _settings = settings.Value;
        _embeddings = embeddings;
        _qdrant = qdrant;
        _llm = llm;
    }

    private double ConfidenceFromHits(List<VectorHit> hits)
    {
        if (hits.Count == 0) return 0.0;
        var scores = hits.Select(h => (double)h.Score).ToList();
        if (scores.Count == 0) return 0.2;
        var avg = scores.Average();
        var coverage = Math.Min(1.0, (double)hits.Count / Math.Max(1, _settings.VectorTopK));
        return Math.Min(1.0, 0.55 * avg + 0.25 * coverage + 0.1);
    }

    public async Task<AgentResult> RunInvestigationAsync(string query)
    {
        // node_vector
        List<VectorHit> hits;
        try
        {
            var vec = await _embeddings.EmbedQueryAsync(query);
            hits = await _qdrant.SearchAsync(vec, _settings.VectorTopK);
        }
        catch (Exception exc)
        {
            // Degrade gracefully when Qdrant is unavailable/misconfigured.
            Console.WriteLine($"[kairos] Qdrant search warning: {exc.Message}");
            hits = new List<VectorHit>();
        }
        var confidence = ConfidenceFromHits(hits);

        // node_validate
        if (confidence < _settings.ConfidenceThreshold || hits.Count == 0)
        {
            return new AgentResult
            {
                Markdown = InsufficientDataMarkdown,
                ConfidenceScore = confidence,
                InsufficientData = true,
                VectorHits = hits,
            };
        }

        // node_generate
        var markdown = await _llm.GenerateReportAsync(query, hits);
        return new AgentResult
        {
            Markdown = markdown,
            ConfidenceScore = confidence,
            InsufficientData = false,
            VectorHits = hits,
        };
    }
}
