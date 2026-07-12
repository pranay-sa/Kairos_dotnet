namespace Kairos.Api.Configuration;

public sealed class KairosSettings
{
    // LLM (Groq is OpenAI-compatible for chat completions)
    public string GroqApiKey { get; set; } = "";
    public string LlmBaseUrl { get; set; } = "https://api.groq.com/openai/v1";
    public string LlmChatModel { get; set; } = "llama-3.1-8b-instant";

    // Local embeddings (no API key required)
    public string EmbeddingModel { get; set; } = "sentence-transformers/all-MiniLM-L6-v2";
    public string FastembedCacheDir { get; set; } = "data/fastembed_cache";

    public string QdrantUrl { get; set; } = "http://localhost:6333";
    public string? QdrantApiKey { get; set; }
    public int QdrantGrpcPort { get; set; } = 6334;
    public string QdrantCollection { get; set; } = "kairos_documents";

    public double ConfidenceThreshold { get; set; } = 0.05;
    public int VectorTopK { get; set; } = 8;

    public string GithubToken { get; set; } = "";
    public string GithubOwner { get; set; } = "";
    public string GithubRepo { get; set; } = "";
    public string GithubDefaultBranch { get; set; } = "main";

    public string SlackSigningSecret { get; set; } = "";
    public string JiraWebhookSecret { get; set; } = "";

    // Jira (optional) - used for backfill + proper browse links
    public string JiraBaseUrl { get; set; } = "https://example.atlassian.net";
    public string JiraEmail { get; set; } = "";
    public string JiraApiToken { get; set; } = "";
    public bool JiraBackfillOnStartup { get; set; } = false;
    public string JiraBackfillJql { get; set; } = "order by updated desc";
    public int JiraBackfillMaxIssues { get; set; } = 200;

    // Azure Monitor / Log Analytics (optional)
    public bool AzureMonitorEnabled { get; set; } = false;
    public int AzurePollIntervalMinutes { get; set; } = 20;
    public string AzureStatePath { get; set; } = "data/azure_monitor_state.json";

    public string AzureTenantId { get; set; } = "";
    public string AzureClientId { get; set; } = "";
    public string AzureClientSecret { get; set; } = "";

    public string AzureLogAnalyticsWorkspaceId { get; set; } = "";
    public string AzureLogAnalyticsEndpoint { get; set; } = "https://api.loganalytics.io";
    public string AzureLogAnalyticsQuery { get; set; } =
        "AppTraces | where TimeGenerated > ago(20m) | project TimeGenerated, SeverityLevel, Message";

    // Microsoft Teams (Graph API) -> Qdrant (optional)
    public bool TeamsSyncEnabled { get; set; } = false;
    public int TeamsPollIntervalMinutes { get; set; } = 10;
    public string TeamsStatePath { get; set; } = "data/teams_graph_state.json";
    public bool TeamsBackfillOnStartup { get; set; } = false;
    public int TeamsBackfillTopMessages { get; set; } = 200;

    // App Registration (client credentials)
    public string MsTenantId { get; set; } = "";
    public string MsClientId { get; set; } = "";
    public string MsClientSecret { get; set; } = "";

    // Users to sync (comma-separated UPNs or user IDs)
    public string TeamsUserIds { get; set; } = "";
    // Optional: pin a single Teams chat id for test endpoints
    public string TeamsChatId { get; set; } = "";

    // PDF ingestion (optional)
    public string PdfStorageDir { get; set; } = "data/pdfs";
    public int PdfMaxUploadMb { get; set; } = 25;
}
