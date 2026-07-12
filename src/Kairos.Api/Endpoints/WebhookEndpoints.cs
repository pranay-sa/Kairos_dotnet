using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Endpoints;

/// <summary>Port of backend/routes/webhooks.py: Slack, Teams, and Jira inbound webhook ingestion.</summary>
public static class WebhookEndpoints
{
    public static void MapWebhookEndpoints(this WebApplication app)
    {
        app.MapPost("/api/webhook/slack", async (HttpRequest request, QdrantService qdrant, IOptions<KairosSettings> settingsOpt) =>
        {
            var settings = settingsOpt.Value;
            using var reader = new StreamReader(request.Body);
            var raw = await reader.ReadToEndAsync();

            JsonObject body;
            try { body = JsonNode.Parse(string.IsNullOrEmpty(raw) ? "{}" : raw)?.AsObject() ?? new JsonObject(); }
            catch { body = new JsonObject(); }

            if (body["type"]?.GetValue<string>() == "url_verification")
                return Results.Ok(new { challenge = body["challenge"]?.GetValue<string>() ?? "" });

            var signature = request.Headers["x-slack-signature"].FirstOrDefault();
            if (!string.IsNullOrEmpty(settings.SlackSigningSecret) && !string.IsNullOrEmpty(signature))
            {
                var ts = request.Headers["x-slack-request-timestamp"].FirstOrDefault() ?? "0";
                var tsNum = long.TryParse(ts, out var parsed) ? parsed : 0;
                if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - tsNum) > 60 * 5)
                    return Results.Json(new { detail = "Stale request" }, statusCode: 401);

                var baseString = $"v0:{ts}:{raw}";
                var mySig = "v0=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(settings.SlackSigningSecret), Encoding.UTF8.GetBytes(baseString))).ToLowerInvariant();
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(mySig), Encoding.UTF8.GetBytes(signature)))
                    return Results.Json(new { detail = "Invalid signature" }, statusCode: 401);
            }

            var evt = body["event"] as JsonObject ?? new JsonObject();
            var text = evt["text"]?.GetValue<string>()
                       ?? (evt["message"] as JsonObject)?["text"]?.GetValue<string>()
                       ?? body["text"]?.GetValue<string>()
                       ?? "";
            var channel = evt["channel"]?.GetValue<string>() ?? evt["channel_id"]?.GetValue<string>();
            var team = (body["team_id"]?.GetValue<string>() ?? "slack") + ":" + (channel ?? "unknown");

            if (string.IsNullOrWhiteSpace(text))
                return Results.Ok(new { ok = true, ingested = false, reason = "empty" });

            var externalId = evt["client_msg_id"]?.GetValue<string>() ?? evt["event_ts"]?.GetValue<string>();
            await IngestMessageAsync(qdrant, text, "slack", team, link: null, externalId: externalId);
            return Results.Ok(new { ok = true, ingested = true });
        });

        app.MapPost("/api/webhook/teams", async (HttpRequest request, QdrantService qdrant) =>
        {
            using var reader = new StreamReader(request.Body);
            var raw = await reader.ReadToEndAsync();

            JsonObject body;
            try { body = JsonNode.Parse(string.IsNullOrEmpty(raw) ? "{}" : raw)?.AsObject() ?? new JsonObject(); }
            catch { body = new JsonObject(); }

            if (body["type"]?.GetValue<string>() == "message" && body["text"]?.GetValue<string>() == "verify")
                return Results.Ok(body);

            var text = body["text"]?.GetValue<string>() ?? (body["body"] as JsonObject)?["text"]?.GetValue<string>() ?? "";
            var fromName = (body["from"] as JsonObject)?["name"]?.GetValue<string>();
            var service = (fromName ?? "teams") + ":" + (body["channelId"]?.GetValue<string>() ?? "channel");

            if (string.IsNullOrWhiteSpace(text))
                return Results.Ok(new { ok = true, ingested = false, reason = "empty" });

            await IngestMessageAsync(qdrant, text, "teams", service, link: body["link"]?.GetValue<string>());
            return Results.Ok(new { ok = true, ingested = true });
        });

        app.MapPost("/api/webhook/jira", async (HttpRequest request, QdrantService qdrant, IOptions<KairosSettings> settingsOpt) =>
        {
            var settings = settingsOpt.Value;
            using var reader = new StreamReader(request.Body);
            var raw = await reader.ReadToEndAsync();

            JsonObject body;
            try { body = JsonNode.Parse(string.IsNullOrEmpty(raw) ? "{}" : raw)?.AsObject() ?? new JsonObject(); }
            catch { body = new JsonObject(); }

            var issue = body["issue"] as JsonObject ?? new JsonObject();
            var fields = issue["fields"] as JsonObject ?? new JsonObject();
            var summary = fields["summary"]?.GetValue<string>() ?? issue["key"]?.GetValue<string>() ?? "Jira update";
            var descText = AdfConverter.ToText(fields["description"]);
            var text = descText.Trim().Length > 0 ? $"{summary}\n{descText}".Trim() : summary;

            var key = issue["key"]?.GetValue<string>() ?? body["issue_key"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N")[..8];
            var service = (fields["project"] as JsonObject)?["key"]?.GetValue<string>() ?? "jira";
            var baseUrl = (settings.JiraBaseUrl ?? "").TrimEnd('/');
            if (string.IsNullOrEmpty(baseUrl)) baseUrl = "https://example.atlassian.net";
            var browseLink = $"{baseUrl}/browse/{key}";
            var severity = (fields["priority"] as JsonObject)?["name"]?.GetValue<string>();

            var docId = Uuid5.Stable("jira", key);
            await qdrant.UpsertDocumentsAsync(new List<UpsertDocument>
            {
                new()
                {
                    Text = text,
                    Id = docId,
                    Payload = new Dictionary<string, object?>
                    {
                        ["timestamp"] = DateTimeOffset.UtcNow.ToString("o"),
                        ["source"] = "jira",
                        ["service"] = service,
                        ["severity"] = severity,
                        ["file_path"] = null,
                        ["function_name"] = null,
                        ["line_start"] = 1,
                        ["link"] = browseLink,
                    },
                },
            });
            return Results.Ok(new { ok = true, ingested = true });
        });
    }

    private static async Task IngestMessageAsync(
        QdrantService qdrant, string text, string source, string service, string? link = null, string? externalId = null)
    {
        var mid = externalId ?? Guid.NewGuid().ToString();
        await qdrant.UpsertDocumentsAsync(new List<UpsertDocument>
        {
            new()
            {
                Text = text,
                Payload = new Dictionary<string, object?>
                {
                    ["timestamp"] = DateTimeOffset.UtcNow.ToString("o"),
                    ["source"] = source,
                    ["service"] = service,
                    ["severity"] = null,
                    ["external_id"] = mid,
                    ["file_path"] = null,
                    ["function_name"] = null,
                    ["line_start"] = 1,
                    ["link"] = link ?? "",
                },
            },
        });
    }
}
