namespace Kairos.Api.Configuration;

/// <summary>
/// Reads KairosSettings from environment variables using the exact same UPPER_SNAKE_CASE
/// names as backend/.env.example, so a copied .env file works unchanged. Mirrors
/// pydantic-settings' env-var-per-field behavior explicitly rather than relying on the
/// default ASP.NET Core configuration binder (which does not do snake_case -> PascalCase mapping).
/// </summary>
public static class KairosSettingsLoader
{
    public static KairosSettings Load()
    {
        var s = new KairosSettings
        {
            GroqApiKey = Env("GROQ_API_KEY", ""),
            LlmBaseUrl = Env("LLM_BASE_URL", "https://api.groq.com/openai/v1"),
            LlmChatModel = Env("LLM_CHAT_MODEL", "llama-3.1-8b-instant"),

            EmbeddingModel = Env("EMBEDDING_MODEL", "sentence-transformers/all-MiniLM-L6-v2"),
            FastembedCacheDir = Env("FASTEMBED_CACHE_DIR", "data/fastembed_cache"),

            QdrantUrl = Env("QDRANT_URL", "http://localhost:6333"),
            QdrantApiKey = EnvOrNull("QDRANT_API_KEY"),
            QdrantGrpcPort = EnvInt("QDRANT_GRPC_PORT", 6334),
            QdrantCollection = Env("QDRANT_COLLECTION", "kairos_documents"),

            ConfidenceThreshold = EnvDouble("CONFIDENCE_THRESHOLD", 0.05),
            VectorTopK = EnvInt("VECTOR_TOP_K", 8),

            GithubToken = Env("GITHUB_TOKEN", ""),
            GithubOwner = Env("GITHUB_OWNER", ""),
            GithubRepo = Env("GITHUB_REPO", ""),
            GithubDefaultBranch = Env("GITHUB_DEFAULT_BRANCH", "main"),

            SlackSigningSecret = Env("SLACK_SIGNING_SECRET", ""),
            JiraWebhookSecret = Env("JIRA_WEBHOOK_SECRET", ""),

            JiraBaseUrl = Env("JIRA_BASE_URL", "https://example.atlassian.net"),
            JiraEmail = Env("JIRA_EMAIL", ""),
            JiraApiToken = Env("JIRA_API_TOKEN", ""),
            JiraBackfillOnStartup = EnvBool("JIRA_BACKFILL_ON_STARTUP", false),
            JiraBackfillJql = Env("JIRA_BACKFILL_JQL", "order by updated desc"),
            JiraBackfillMaxIssues = EnvInt("JIRA_BACKFILL_MAX_ISSUES", 200),

            AzureMonitorEnabled = EnvBool("AZURE_MONITOR_ENABLED", false),
            AzurePollIntervalMinutes = EnvInt("AZURE_POLL_INTERVAL_MINUTES", 20),
            AzureStatePath = Env("AZURE_STATE_PATH", "data/azure_monitor_state.json"),

            AzureTenantId = Env("AZURE_TENANT_ID", ""),
            AzureClientId = Env("AZURE_CLIENT_ID", ""),
            AzureClientSecret = Env("AZURE_CLIENT_SECRET", ""),

            AzureLogAnalyticsWorkspaceId = Env("AZURE_LOG_ANALYTICS_WORKSPACE_ID", ""),
            AzureLogAnalyticsEndpoint = Env("AZURE_LOG_ANALYTICS_ENDPOINT", "https://api.loganalytics.io"),
            AzureLogAnalyticsQuery = Env("AZURE_LOG_ANALYTICS_QUERY", "AppTraces | where TimeGenerated > ago(20m) | project TimeGenerated, SeverityLevel, Message"),

            TeamsSyncEnabled = EnvBool("TEAMS_SYNC_ENABLED", false),
            TeamsPollIntervalMinutes = EnvInt("TEAMS_POLL_INTERVAL_MINUTES", 10),
            TeamsStatePath = Env("TEAMS_STATE_PATH", "data/teams_graph_state.json"),
            TeamsBackfillOnStartup = EnvBool("TEAMS_BACKFILL_ON_STARTUP", false),
            TeamsBackfillTopMessages = EnvInt("TEAMS_BACKFILL_TOP_MESSAGES", 200),

            MsTenantId = Env("MS_TENANT_ID", ""),
            MsClientId = Env("MS_CLIENT_ID", ""),
            MsClientSecret = Env("MS_CLIENT_SECRET", ""),

            TeamsUserIds = Env("TEAMS_USER_IDS", ""),
            TeamsChatId = Env("TEAMS_CHAT_ID", ""),

            PdfStorageDir = Env("PDF_STORAGE_DIR", "data/pdfs"),
            PdfMaxUploadMb = EnvInt("PDF_MAX_UPLOAD_MB", 25),
        };

        return s;
    }

    private static string Env(string key, string fallback) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } v ? v : fallback;
    private static string? EnvOrNull(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } v ? v : null;
    private static int EnvInt(string key, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(key), out var v) ? v : fallback;
    private static double EnvDouble(string key, double fallback) => double.TryParse(Environment.GetEnvironmentVariable(key), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
    private static bool EnvBool(string key, bool fallback)
    {
        var raw = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrEmpty(raw)) return fallback;
        return raw.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
    }
}
