using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Jobs;

/// <summary>Port of backend/jobs/teams_graph_poller.py as a BackgroundService.</summary>
public sealed class TeamsGraphPollerService : BackgroundService
{
    private readonly KairosSettings _settings;
    private readonly TeamsGraphHelper _teams;
    private readonly QdrantService _qdrant;

    public TeamsGraphPollerService(IOptions<KairosSettings> settings, TeamsGraphHelper teams, QdrantService qdrant)
    {
        _settings = settings.Value;
        _teams = teams;
        _qdrant = qdrant;
    }

    private static string IsoNow() => DateTimeOffset.UtcNow.ToString("o");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.TeamsSyncEnabled) return;

        var state = LoadState();
        var lastTsByChat = new Dictionary<string, string>();
        if (state["last_ts_by_chat"] is JsonObject map)
            foreach (var kv in map)
                if (kv.Value is not null) lastTsByChat[kv.Key] = kv.Value.GetValue<string>();

        var users = _teams.ParseUsers();
        if (users.Count == 0)
            Console.WriteLine("[kairos] Teams sync enabled but TEAMS_USER_IDS is empty; nothing to sync.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var user in users)
                {
                    var chats = await _teams.ListUserChatsAsync(user);
                    foreach (var c in chats)
                    {
                        var chatId = (c["id"]?.GetValue<string>() ?? "").Trim();
                        if (string.IsNullOrEmpty(chatId)) continue;

                        lastTsByChat.TryGetValue(chatId, out var sinceIso);
                        var (msgs, newTs) = await _teams.SyncChatMessagesSinceAsync(chatId, sinceIso);
                        if (newTs is not null) lastTsByChat[chatId] = newTs;

                        var documents = new List<UpsertDocument>();
                        foreach (var m in msgs)
                        {
                            var mid = (m["id"]?.GetValue<string>() ?? "").Trim();
                            if (string.IsNullOrEmpty(mid)) continue;

                            var created = m["createdDateTime"]?.GetValue<string>() ?? IsoNow();
                            var body = m["body"] as JsonObject;
                            var content = TeamsGraphHelper.StripHtml(body?["content"]?.GetValue<string>());
                            if (string.IsNullOrEmpty(content)) continue;

                            var fromUser = (m["from"] as JsonObject)?["user"] as JsonObject;
                            var fromId = (fromUser?["id"]?.GetValue<string>() ?? "").Trim();
                            var fromName = (fromUser?["displayName"]?.GetValue<string>() ?? "").Trim();
                            var who = fromName.Length > 0 ? fromName : (fromId.Length > 0 ? fromId : "unknown");

                            documents.Add(new UpsertDocument
                            {
                                Text = $"[Teams] ({created}) {who}: {content}",
                                Id = Uuid5.Stable("teams", "chat", chatId, "message", mid),
                                Payload = new Dictionary<string, object?>
                                {
                                    ["timestamp"] = created,
                                    ["source"] = "teams",
                                    ["service"] = $"teams_chat:{chatId}",
                                    ["severity"] = null,
                                    ["file_path"] = null,
                                    ["function_name"] = null,
                                    ["line_start"] = 1,
                                    ["link"] = m["webUrl"]?.GetValue<string>() ?? "",
                                    ["chat_id"] = chatId,
                                    ["message_id"] = mid,
                                    ["from_id"] = fromId,
                                    ["from_name"] = fromName,
                                },
                            });
                        }

                        if (documents.Count > 0)
                            await _qdrant.UpsertDocumentsAsync(documents);
                    }
                }

                SaveState(lastTsByChat);
            }
            catch (Exception exc)
            {
                Console.WriteLine($"[kairos] Teams Graph poll warning: {exc.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _settings.TeamsPollIntervalMinutes * 60)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private JsonObject LoadState()
    {
        var path = _settings.TeamsStatePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new JsonObject();
        try
        {
            return JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }

    private void SaveState(Dictionary<string, string> lastTsByChat)
    {
        var path = _settings.TeamsStatePath;
        if (string.IsNullOrEmpty(path)) return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var map = new JsonObject();
        foreach (var (k, v) in lastTsByChat) map[k] = v;
        var obj = new JsonObject { ["last_ts_by_chat"] = map, ["updated_at"] = IsoNow() };
        File.WriteAllText(path, obj.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
