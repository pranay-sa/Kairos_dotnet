using System.Text.Json.Nodes;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Endpoints;

/// <summary>Port of backend/routes/teams_test.py.</summary>
public static class TeamsTestEndpoints
{
    public static void MapTeamsTestEndpoints(this WebApplication app)
    {
        app.MapPost("/api/teams/test", async (TeamsTestRequest? req, TeamsGraphHelper teams, MsGraphService graph) =>
        {
            var message = req?.Message ?? "kairos teams test";
            var users = teams.ParseUsers();
            if (users.Count < 2)
                return Results.BadRequest(new { detail = "TEAMS_USER_IDS must contain at least two entries" });

            try
            {
                var ua = await teams.ResolveUserAsync(users[0]);
                var ub = await teams.ResolveUserAsync(users[1]);
                var chatId = await teams.FindOneOnOneChatIdAsync(ua.Id, ub.Id);

                var postBody = new JsonObject { ["body"] = new JsonObject { ["contentType"] = "html", ["content"] = message } };
                var posted = await graph.PostJsonAsync($"https://graph.microsoft.com/v1.0/chats/{chatId}/messages", postBody);
                var postedId = (posted["id"]?.GetValue<string>() ?? "").Trim();

                var msgsObj = await graph.GetJsonAsync(
                    $"https://graph.microsoft.com/v1.0/chats/{chatId}/messages",
                    new Dictionary<string, string> { ["$top"] = "10", ["$orderby"] = "createdDateTime desc" });
                var msgs = (msgsObj["value"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();

                var lines = new List<string>();
                var outMsgs = new List<object>();
                foreach (var m in msgs)
                {
                    var created = (m["createdDateTime"]?.GetValue<string>() ?? "").Trim();
                    var body = m["body"] as JsonObject;
                    var content = TeamsGraphHelper.StripHtml(body?["content"]?.GetValue<string>());
                    var fromUser = (m["from"] as JsonObject)?["user"] as JsonObject;
                    var who = (fromUser?["displayName"]?.GetValue<string>() ?? fromUser?["id"]?.GetValue<string>() ?? "unknown").Trim();
                    lines.Add($"[TeamsTest] ({created}) {who}: {content}");
                    outMsgs.Add(new
                    {
                        id = m["id"]?.GetValue<string>() ?? "",
                        createdDateTime = created,
                        @from = who,
                        text = content,
                        webUrl = m["webUrl"]?.GetValue<string>() ?? "",
                    });
                }
                if (lines.Count > 0) Console.WriteLine(string.Join("\n", lines));

                return Results.Ok(new
                {
                    ok = true,
                    chat_id = chatId,
                    posted_message_id = postedId,
                    users = new[]
                    {
                        new { id = ua.Id, upn = ua.UserPrincipalName, name = ua.DisplayName },
                        new { id = ub.Id, upn = ub.UserPrincipalName, name = ub.DisplayName },
                    },
                    messages = outMsgs,
                });
            }
            catch (HttpRequestException exc)
            {
                return Results.Json(new { detail = $"Graph HTTP error: {exc.Message}" }, statusCode: 502);
            }
            catch (Exception exc)
            {
                return Results.Json(new { detail = $"Teams test failed: {exc.Message}" }, statusCode: 500);
            }
        });

        app.MapGet("/api/teams/read", async (TeamsGraphHelper teams) =>
        {
            var chatId = teams.ConfiguredChatId();
            var derived = false;
            if (string.IsNullOrEmpty(chatId))
            {
                var users = teams.ParseUsers();
                if (users.Count < 2)
                    return Results.BadRequest(new
                    {
                        detail = "No configured chat_id. Set TEAMS_CHAT_ID, or run the Teams poller to create TEAMS_STATE_PATH, or provide at least two TEAMS_USER_IDS.",
                    });
                try
                {
                    var ua = await teams.ResolveUserAsync(users[0]);
                    var ub = await teams.ResolveUserAsync(users[1]);
                    chatId = await teams.FindOneOnOneChatIdAsync(ua.Id, ub.Id);
                    derived = true;
                }
                catch (Exception exc)
                {
                    return Results.BadRequest(new { detail = $"Could not derive chat_id from TEAMS_USER_IDS: {exc.Message}" });
                }
            }

            try
            {
                var msgs = await teams.ReadChatMessagesAsync(chatId, 10);
                return Results.Ok(new { ok = true, chat_id = chatId, chat_id_derived = derived, messages = msgs.Take(10) });
            }
            catch (HttpRequestException exc)
            {
                Console.WriteLine($"[kairos][teams_read] Graph HTTP error: {exc.Message}");
                return Results.Json(new { detail = $"Graph HTTP error: {exc.Message}" }, statusCode: 502);
            }
            catch (Exception exc)
            {
                return Results.Json(new { detail = $"Teams read failed: {exc.Message}" }, statusCode: 500);
            }
        });
    }
}
