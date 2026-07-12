using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;

namespace Kairos.Api.Endpoints;

/// <summary>Port of backend/routes/pr.py: create a branch, commit a Markdown file, open a GitHub PR.</summary>
public static class PrEndpoints
{
    public static void MapPrEndpoints(this WebApplication app)
    {
        app.MapPost("/api/create-pr", async (CreatePrRequest body, IOptions<KairosSettings> settingsOpt, IHttpClientFactory httpClientFactory) =>
        {
            var settings = settingsOpt.Value;

            if (string.IsNullOrEmpty(body.Title) || body.Title.Trim().Length < 3)
                return Results.BadRequest(new { detail = "title must be at least 3 characters" });
            if (string.IsNullOrEmpty(body.Markdown) || body.Markdown.Trim().Length < 10)
                return Results.BadRequest(new { detail = "markdown must be at least 10 characters" });

            if (string.IsNullOrEmpty(settings.GithubToken))
                return Results.Json(new { detail = "GITHUB_TOKEN not configured" }, statusCode: 501);
            if (string.IsNullOrEmpty(settings.GithubOwner) || string.IsNullOrEmpty(settings.GithubRepo))
                return Results.Json(new { detail = "GITHUB_OWNER and GITHUB_REPO must be set" }, statusCode: 501);

            var http = httpClientFactory.CreateClient("kairos-github");
            http.Timeout = TimeSpan.FromSeconds(60);
            var baseUrl = $"https://api.github.com/repos/{settings.GithubOwner}/{settings.GithubRepo}";

            void AddHeaders(HttpRequestMessage req)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.GithubToken);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }

            using var refReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/git/ref/heads/{settings.GithubDefaultBranch}");
            AddHeaders(refReq);
            var refRes = await http.SendAsync(refReq);
            var refBody = await refRes.Content.ReadAsStringAsync();
            if (!refRes.IsSuccessStatusCode)
                return Results.BadRequest(new { detail = $"Cannot read default branch: {refBody}" });
            var baseSha = JsonNode.Parse(refBody)!["object"]!["sha"]!.GetValue<string>();

            var branch = $"{body.BranchPrefix}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            using var createRefReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/git/refs")
            {
                Content = JsonContentOf(new JsonObject { ["ref"] = $"refs/heads/{branch}", ["sha"] = baseSha }),
            };
            AddHeaders(createRefReq);
            var createRefRes = await http.SendAsync(createRefReq);
            if (createRefRes.StatusCode is not (System.Net.HttpStatusCode.Created or System.Net.HttpStatusCode.UnprocessableEntity))
                return Results.BadRequest(new { detail = $"Create branch failed: {await createRefRes.Content.ReadAsStringAsync()}" });

            var contentB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(body.Markdown));
            using var putReq = new HttpRequestMessage(HttpMethod.Put, $"{baseUrl}/contents/{body.Filename}")
            {
                Content = JsonContentOf(new JsonObject { ["message"] = body.Title, ["content"] = contentB64, ["branch"] = branch }),
            };
            AddHeaders(putReq);
            var putRes = await http.SendAsync(putReq);
            if (putRes.StatusCode is not (System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.Created))
                return Results.BadRequest(new { detail = $"Create file failed: {await putRes.Content.ReadAsStringAsync()}" });

            using var prReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/pulls")
            {
                Content = JsonContentOf(new JsonObject
                {
                    ["title"] = body.Title,
                    ["head"] = branch,
                    ["base"] = settings.GithubDefaultBranch,
                    ["body"] = "Automated incident report from KAIROS.",
                }),
            };
            AddHeaders(prReq);
            var prRes = await http.SendAsync(prReq);
            var prBody = await prRes.Content.ReadAsStringAsync();
            if (prRes.StatusCode != System.Net.HttpStatusCode.Created)
                return Results.BadRequest(new { detail = $"Create PR failed: {prBody}" });

            var prData = JsonNode.Parse(prBody)!.AsObject();

            return Results.Ok(new CreatePrResponse
            {
                Branch = branch,
                PullRequestUrl = prData["html_url"]?.GetValue<string>() ?? "",
                FilePath = body.Filename,
            });
        });
    }

    private static StringContent JsonContentOf(JsonObject obj) =>
        new(obj.ToJsonString(), Encoding.UTF8, "application/json");
}
