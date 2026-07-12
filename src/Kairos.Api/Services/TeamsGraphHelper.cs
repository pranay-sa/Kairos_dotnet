using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;

namespace Kairos.Api.Services;

public sealed record ResolvedUser(string Id, string DisplayName, string UserPrincipalName);

/// <summary>
/// Shared Teams/Graph helpers used by the Teams poller job (backend/jobs/teams_graph_poller.py),
/// the teams_test/teams_read endpoints, and the /api/ingest/teams/backfill endpoint —
/// mirroring the duplicated helper functions that exist across those Python modules.
/// </summary>
public sealed class TeamsGraphHelper
{
    private static readonly Regex TagRe = new("<[^>]+>", RegexOptions.Compiled);

    private readonly KairosSettings _settings;
    private readonly MsGraphService _graph;

    public TeamsGraphHelper(IOptions<KairosSettings> settings, MsGraphService graph)
    {
        _settings = settings.Value;
        _graph = graph;
    }

    public static string StripHtml(string? s)
    {
        s ??= "";
        s = TagRe.Replace(s, "");
        return s.Replace("&nbsp;", " ").Replace("&amp;", "&").Trim();
    }

    public async Task<ResolvedUser> ResolveUserAsync(string user)
    {
        var url = $"https://graph.microsoft.com/v1.0/users/{user}";
        var obj = await _graph.GetJsonAsync(url, new Dictionary<string, string> { ["$select"] = "id,displayName,userPrincipalName" });
        var uid = (obj["id"]?.GetValue<string>() ?? "").Trim();
        if (string.IsNullOrEmpty(uid)) throw new InvalidOperationException($"Could not resolve user: {user}");
        return new ResolvedUser(
            uid,
            (obj["displayName"]?.GetValue<string>() ?? "").Trim(),
            (obj["userPrincipalName"]?.GetValue<string>() ?? "").Trim());
    }

    public async Task<List<JsonObject>> ListUserChatsAsync(string userId)
    {
        var url = $"https://graph.microsoft.com/v1.0/users/{userId}/chats";
        var chats = new List<JsonObject>();
        var page = await _graph.GetPageAsync(url, new Dictionary<string, string> { ["$top"] = "50" });
        chats.AddRange(page.Values);
        while (page.NextLink is not null)
        {
            page = await _graph.GetPageAsync(page.NextLink);
            chats.AddRange(page.Values);
        }
        return chats;
    }

    public async Task<string> FindOneOnOneChatIdAsync(string userAId, string userBId)
    {
        var chats = await ListUserChatsAsync(userAId);

        foreach (var c in chats)
        {
            if ((c["chatType"]?.GetValue<string>() ?? "").ToLowerInvariant() != "oneonone") continue;
            var chatId = (c["id"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(chatId)) continue;

            var membersObj = await _graph.GetJsonAsync($"https://graph.microsoft.com/v1.0/chats/{chatId}/members");
            var members = (membersObj["value"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            var memberUserIds = members.Select(m => (m["userId"]?.GetValue<string>() ?? "").Trim()).ToHashSet();
            if (memberUserIds.Contains(userBId)) return chatId;
        }

        throw new InvalidOperationException("Could not find a 1:1 chat between the first two TEAMS_USER_IDS");
    }

    public string ConfiguredChatId()
    {
        var cid = (_settings.TeamsChatId ?? "").Trim();
        if (!string.IsNullOrEmpty(cid)) return cid;

        var path = (_settings.TeamsStatePath ?? "").Trim();
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                var state = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
                var map = (state?["last_ts_by_chat"] as JsonObject) ?? (state?["delta_by_chat"] as JsonObject);
                if (map is not null)
                {
                    var keys = map.Select(kv => kv.Key.Trim()).Where(k => k.Length > 0).OrderBy(k => k, StringComparer.Ordinal).ToList();
                    if (keys.Count > 0) return keys[0];
                }
            }
            catch
            {
                // ignore corrupt state file
            }
        }
        return "";
    }

    public async Task<List<JsonObject>> ReadChatMessagesAsync(string chatId, int top)
    {
        var want = Math.Max(1, top);
        var pageSize = want > 50 ? 50 : want;
        var url = $"https://graph.microsoft.com/v1.0/chats/{chatId}/messages";
        var page = await _graph.GetPageAsync(url, new Dictionary<string, string> { ["$top"] = pageSize.ToString(), ["$orderby"] = "createdDateTime desc" });
        var msgs = new List<JsonObject>(page.Values);
        while (page.NextLink is not null && msgs.Count < want)
        {
            page = await _graph.GetPageAsync(page.NextLink);
            msgs.AddRange(page.Values);
        }
        return msgs.Take(want).ToList();
    }

    public async Task<(List<JsonObject> Messages, string? NewestTimestamp)> SyncChatMessagesSinceAsync(string chatId, string? sinceIso)
    {
        var url = $"https://graph.microsoft.com/v1.0/chats/{chatId}/messages";
        var page = await _graph.GetPageAsync(url, new Dictionary<string, string> { ["$top"] = "50", ["$orderby"] = "createdDateTime desc" });
        var msgs = new List<JsonObject>(page.Values);
        while (page.NextLink is not null)
        {
            page = await _graph.GetPageAsync(page.NextLink);
            msgs.AddRange(page.Values);
        }

        if (string.IsNullOrEmpty(sinceIso))
        {
            string? newest = null;
            foreach (var m in msgs)
            {
                var t = (m["createdDateTime"]?.GetValue<string>() ?? "").Trim();
                if (t.Length > 0 && (newest is null || string.CompareOrdinal(t, newest) > 0)) newest = t;
            }
            return (msgs, newest);
        }

        var newer = new List<JsonObject>();
        var newestTs = sinceIso;
        foreach (var m in msgs)
        {
            var t = (m["createdDateTime"]?.GetValue<string>() ?? "").Trim();
            if (t.Length == 0) continue;
            if (string.CompareOrdinal(t, sinceIso) > 0)
            {
                newer.Add(m);
                if (string.CompareOrdinal(t, newestTs) > 0) newestTs = t;
            }
        }
        return (newer, newestTs);
    }

    public List<string> ParseUsers()
    {
        var raw = (_settings.TeamsUserIds ?? "").Trim();
        if (raw.Length == 0) return new List<string>();
        return raw.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
    }
}
