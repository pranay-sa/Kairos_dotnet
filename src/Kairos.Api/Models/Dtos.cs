namespace Kairos.Api.Models;

public sealed class IngestItem
{
    public string Text { get; set; } = "";
    public string? Timestamp { get; set; }
    public string Source { get; set; } = "";
    public string Service { get; set; } = "unknown";
    public string? Severity { get; set; }
    public string? FilePath { get; set; }
    public string? FunctionName { get; set; }
    public long? LineStart { get; set; }
    public string? Link { get; set; }
}

public sealed class IngestRequest
{
    public List<IngestItem> Items { get; set; } = new();
}

public sealed class IngestResponse
{
    public int Inserted { get; set; }
    public List<string> Ids { get; set; } = new();
}

public sealed class InvestigateRequest
{
    public string Issue { get; set; } = "";
}

public sealed class RelatedIncident
{
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public long Line { get; set; }
    public string Link { get; set; } = "";
    public string CitationLabel { get; set; } = "";
}

public sealed class InvestigateResponse
{
    public string Markdown { get; set; } = "";
    public string IssueSummary { get; set; } = "";
    public List<RelatedIncident> RelatedIncidents { get; set; } = new();
    public string RootCauseHypothesis { get; set; } = "";
    public string SuggestedFix { get; set; } = "";
    public double ConfidenceScore { get; set; }
    public bool InsufficientData { get; set; }
    public string? ReportPath { get; set; }
}

public sealed class CreatePrRequest
{
    public string Title { get; set; } = "";
    public string Markdown { get; set; } = "";
    public string Filename { get; set; } = "reports/incident_report.md";
    public string BranchPrefix { get; set; } = "kairos/incident-report";
}

public sealed class CreatePrResponse
{
    public string Branch { get; set; } = "";
    public string PullRequestUrl { get; set; } = "";
    public string FilePath { get; set; } = "";
}

public sealed class TeamsTestRequest
{
    public string Message { get; set; } = "kairos teams test";
}

public sealed class BackfillResult
{
    public int Ingested { get; set; }
    public List<string> Ids { get; set; } = new();
    public string? Jql { get; set; }
    public string? ChatId { get; set; }
    public string? Error { get; set; }
}
