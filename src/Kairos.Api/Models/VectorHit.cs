namespace Kairos.Api.Models;

/// <summary>Mirrors the dict shape returned by backend/services/qdrant_service.py's search().</summary>
public sealed class VectorHit
{
    public string Id { get; set; } = "";
    public float Score { get; set; }
    public string Text { get; set; } = "";
    public string? Timestamp { get; set; }
    public string Source { get; set; } = "unknown";
    public string Service { get; set; } = "";
    public string? Severity { get; set; }
    public string? ExternalId { get; set; }
    public string? FilePath { get; set; }
    public string? FunctionName { get; set; }
    public long? LineStart { get; set; }
    public long? Line { get; set; }
    public string Link { get; set; } = "";
    public string? FileName { get; set; }
    public long? Page { get; set; }
    public long? CharStart { get; set; }
    public long? CharEnd { get; set; }
}

/// <summary>A single document to upsert: text + arbitrary payload fields.</summary>
public sealed class UpsertDocument
{
    public string Text { get; set; } = "";
    public Dictionary<string, object?> Payload { get; set; } = new();
    public string? Id { get; set; }
}
