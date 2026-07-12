using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Endpoints;

/// <summary>
/// Business logic shared between the /api/ingest/* HTTP endpoints and the startup backfill hooks
/// in Program.cs (mirrors run_jira_backfill / run_teams_backfill in backend/routes/ingest.py).
/// </summary>
public sealed class IngestOperations
{
    private readonly KairosSettings _settings;
    private readonly QdrantService _qdrant;
    private readonly JiraService _jira;
    private readonly TeamsGraphHelper _teams;

    public IngestOperations(IOptions<KairosSettings> settings, QdrantService qdrant, JiraService jira, TeamsGraphHelper teams)
    {
        _settings = settings.Value;
        _qdrant = qdrant;
        _jira = jira;
        _teams = teams;
    }

    public async Task<BackfillResult> RunJiraBackfillAsync(string jql, int maxIssues)
    {
        if (maxIssues <= 0) return new BackfillResult { Ingested = 0, Jql = jql, Error = "max_issues must be > 0" };

        const int pageSize = 50;
        var ingested = 0;
        var ids = new List<string>();
        string? nextPageToken = null;

        string baseUrl = "";
        try { baseUrl = _jira.Base().TrimEnd('/'); } catch { baseUrl = ""; }

        while (ingested < maxIssues)
        {
            JsonObject data;
            try
            {
                data = await _jira.SearchIssuesAsync(jql, Math.Min(pageSize, maxIssues - ingested), nextPageToken: nextPageToken);
            }
            catch (InvalidOperationException exc)
            {
                return new BackfillResult { Ingested = ingested, Ids = ids, Jql = jql, Error = exc.Message };
            }

            var issues = (data["issues"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            if (issues.Count == 0) break;

            var documents = new List<UpsertDocument>();
            foreach (var it in issues)
            {
                var key = it["key"]?.GetValue<string>();
                var fields = it["fields"] as JsonObject ?? new JsonObject();
                var summary = fields["summary"]?.GetValue<string>() ?? key ?? "Jira issue";
                var desc = AdfConverter.ToText(fields["description"]);
                var text = desc.Trim().Length > 0 ? $"{summary}\n{desc}".Trim() : summary;

                var proj = (fields["project"] as JsonObject)?["key"]?.GetValue<string>() ?? "jira";
                var prio = (fields["priority"] as JsonObject)?["name"]?.GetValue<string>();
                var updated = fields["updated"]?.GetValue<string>() ?? fields["created"]?.GetValue<string>();
                var link = (!string.IsNullOrEmpty(baseUrl) && !string.IsNullOrEmpty(key)) ? $"{baseUrl}/browse/{key}" : "";

                if (string.IsNullOrEmpty(key)) continue;

                documents.Add(new UpsertDocument
                {
                    Text = text,
                    Id = Uuid5.Stable("jira", key),
                    Payload = new Dictionary<string, object?>
                    {
                        ["timestamp"] = updated,
                        ["source"] = "jira",
                        ["service"] = proj,
                        ["severity"] = prio,
                        ["external_id"] = key,
                        ["file_path"] = null,
                        ["function_name"] = null,
                        ["line_start"] = 1,
                        ["link"] = link,
                    },
                });
            }

            if (documents.Count > 0)
            {
                var outIds = await _qdrant.UpsertDocumentsAsync(documents);
                ingested += outIds.Count;
                ids.AddRange(outIds);
            }

            nextPageToken = data["nextPageToken"]?.GetValue<string>();
            if (string.IsNullOrEmpty(nextPageToken)) break;
        }

        return new BackfillResult { Ingested = ingested, Ids = ids.Take(50).ToList(), Jql = jql };
    }

    public async Task<BackfillResult> RunTeamsBackfillAsync(string? chatId, int topMessages)
    {
        if (topMessages <= 0) return new BackfillResult { Ingested = 0, Error = "top_messages must be > 0" };

        var resolvedChatId = (chatId ?? "").Trim();
        if (resolvedChatId.Length == 0) resolvedChatId = _teams.ConfiguredChatId();

        if (resolvedChatId.Length == 0)
        {
            var users = _teams.ParseUsers();
            if (users.Count >= 2)
            {
                try
                {
                    var ua = await _teams.ResolveUserAsync(users[0]);
                    var ub = await _teams.ResolveUserAsync(users[1]);
                    resolvedChatId = await _teams.FindOneOnOneChatIdAsync(ua.Id, ub.Id);
                }
                catch
                {
                    resolvedChatId = "";
                }
            }
            if (resolvedChatId.Length == 0)
            {
                return new BackfillResult
                {
                    Ingested = 0,
                    Error = "No configured chat_id. Set TEAMS_CHAT_ID, or run the Teams poller to create TEAMS_STATE_PATH, or pass chat_id (or provide at least two TEAMS_USER_IDS to derive one).",
                };
            }
        }

        var msgs = await _teams.ReadChatMessagesAsync(resolvedChatId, topMessages);
        var documents = new List<UpsertDocument>();

        foreach (var m in msgs)
        {
            var mid = (m["id"]?.GetValue<string>() ?? "").Trim();
            if (mid.Length == 0) continue;

            var created = m["createdDateTime"]?.GetValue<string>() ?? DateTimeOffset.UtcNow.ToString("o");
            var body = m["body"] as JsonObject;
            var content = TeamsGraphHelper.StripHtml(body?["content"]?.GetValue<string>());
            if (content.Length == 0) continue;

            var fromUser = (m["from"] as JsonObject)?["user"] as JsonObject;
            var fromId = (fromUser?["id"]?.GetValue<string>() ?? "").Trim();
            var fromName = (fromUser?["displayName"]?.GetValue<string>() ?? "").Trim();
            var who = fromName.Length > 0 ? fromName : (fromId.Length > 0 ? fromId : "unknown");

            documents.Add(new UpsertDocument
            {
                Text = $"[Teams] ({created}) {who}: {content}",
                Id = Uuid5.Stable("teams", resolvedChatId, mid),
                Payload = new Dictionary<string, object?>
                {
                    ["timestamp"] = created,
                    ["source"] = "teams",
                    ["service"] = $"teams_chat:{resolvedChatId}",
                    ["severity"] = null,
                    ["file_path"] = null,
                    ["function_name"] = null,
                    ["line_start"] = 1,
                    ["link"] = m["webUrl"]?.GetValue<string>() ?? "",
                    ["chat_id"] = resolvedChatId,
                    ["message_id"] = mid,
                    ["from_id"] = fromId,
                    ["from_name"] = fromName,
                },
            });
        }

        if (documents.Count == 0) return new BackfillResult { Ingested = 0, ChatId = resolvedChatId };

        var ids = await _qdrant.UpsertDocumentsAsync(documents);
        return new BackfillResult { Ingested = ids.Count, Ids = ids.Take(50).ToList(), ChatId = resolvedChatId };
    }
}
