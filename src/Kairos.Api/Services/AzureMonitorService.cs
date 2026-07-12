using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;

namespace Kairos.Api.Services;

public sealed record AzureLogRow(string TimeGenerated, string Text, Dictionary<string, object?> Payload, string StableId);

/// <summary>Port of backend/services/azure_monitor_service.py: client-credentials token cache,
/// Log Analytics KQL query, and a JSON checkpoint file so restarts don't re-ingest the same window.</summary>
public sealed class AzureMonitorService
{
    private readonly KairosSettings _settings;
    private readonly HttpClient _http;
    private string? _token;
    private DateTimeOffset? _tokenExpiry;

    public AzureMonitorService(IOptions<KairosSettings> settings, IHttpClientFactory httpClientFactory)
    {
        _settings = settings.Value;
        _http = httpClientFactory.CreateClient("kairos-azure-monitor");
    }

    private async Task<string> GetTokenAsync()
    {
        if (_token is not null && _tokenExpiry is not null && _tokenExpiry > DateTimeOffset.UtcNow.AddMinutes(2))
            return _token;

        if (string.IsNullOrEmpty(_settings.AzureTenantId) || string.IsNullOrEmpty(_settings.AzureClientId) || string.IsNullOrEmpty(_settings.AzureClientSecret))
            throw new InvalidOperationException("Azure credentials missing (AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET)");

        var url = $"https://login.microsoftonline.com/{_settings.AzureTenantId}/oauth2/v2.0/token";
        var form = new Dictionary<string, string>
        {
            ["client_id"] = _settings.AzureClientId,
            ["client_secret"] = _settings.AzureClientSecret,
            ["grant_type"] = "client_credentials",
            ["scope"] = "https://api.loganalytics.io/.default",
        };

        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form));
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        var token = body["access_token"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("Azure token response missing access_token");

        var expiresIn = body["expires_in"]?.GetValue<int>() ?? 3600;
        _token = token;
        _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        return token;
    }

    public DateTimeOffset? LoadCheckpoint()
    {
        var path = _settings.AzureStatePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            var s = obj?["last_time_generated"]?.GetValue<string>();
            if (string.IsNullOrEmpty(s)) return null;
            return DateTimeOffset.Parse(s, null, DateTimeStyles.AdjustToUniversal);
        }
        catch
        {
            // If the checkpoint file is corrupted, start fresh (don't crash the API).
            return null;
        }
    }

    public void SaveCheckpoint(DateTimeOffset lastTimeGenerated)
    {
        var path = _settings.AzureStatePath;
        if (string.IsNullOrEmpty(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var obj = new JsonObject { ["last_time_generated"] = lastTimeGenerated.ToUniversalTime().ToString("o") };
        File.WriteAllText(path, obj.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    public async Task<List<AzureLogRow>> QueryLogsAsync(DateTimeOffset? since, DateTimeOffset until)
    {
        if (string.IsNullOrEmpty(_settings.AzureLogAnalyticsWorkspaceId))
            throw new InvalidOperationException("AZURE_LOG_ANALYTICS_WORKSPACE_ID missing");

        var token = await GetTokenAsync();
        var endpoint = _settings.AzureLogAnalyticsEndpoint.TrimEnd('/');
        var url = $"{endpoint}/v1/workspaces/{_settings.AzureLogAnalyticsWorkspaceId}/query";
        if (since is not null)
        {
            var timespan = $"{since.Value.ToUniversalTime():o}/{until.ToUniversalTime():o}";
            url += $"?timespan={Uri.EscapeDataString(timespan)}";
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(new JsonObject { ["query"] = _settings.AzureLogAnalyticsQuery }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        var tables = body["tables"] as JsonArray;
        if (tables is null || tables.Count == 0) return new List<AzureLogRow>();

        var table = tables[0]!.AsObject();
        var cols = (table["columns"] as JsonArray)?.Select(c => c?["name"]?.GetValue<string>()).ToList() ?? new List<string?>();
        var rows = table["rows"] as JsonArray ?? new JsonArray();

        var output = new List<AzureLogRow>();
        foreach (var rowNode in rows)
        {
            var row = rowNode as JsonArray;
            if (row is null) continue;

            var rowObj = new Dictionary<string, JsonNode?>();
            for (var i = 0; i < cols.Count; i++)
            {
                var name = cols[i];
                if (string.IsNullOrEmpty(name) || i >= row.Count) continue;
                rowObj[name] = row[i];
            }

            string? Str(string key) => rowObj.TryGetValue(key, out var n) ? n?.ToString() : null;

            var tg = Str("TimeGenerated") ?? Str("timeGenerated") ?? Str("Timestamp") ?? Str("timestamp");
            var timeGenerated = tg ?? until.ToString("o");

            var msg = Str("Message") ?? Str("message") ?? Str("RenderedDescription") ?? Str("msg");
            var text = msg ?? System.Text.Json.JsonSerializer.Serialize(rowObj.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString()));

            var severity = Str("SeverityLevel") ?? Str("Level") ?? Str("severity");
            var service = Str("Cloud_RoleName") ?? Str("AppRoleName") ?? Str("ServiceName") ?? "azure_monitor";

            var stableKey = $"{_settings.AzureLogAnalyticsWorkspaceId}|{timeGenerated}|{service}|{text}";
            var stableId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stableKey))).ToLowerInvariant();

            output.Add(new AzureLogRow(
                TimeGenerated: timeGenerated,
                Text: text,
                Payload: new Dictionary<string, object?>
                {
                    ["timestamp"] = timeGenerated,
                    ["source"] = "azure_monitor",
                    ["service"] = service,
                    ["severity"] = severity,
                },
                StableId: stableId));
        }
        return output;
    }
}
