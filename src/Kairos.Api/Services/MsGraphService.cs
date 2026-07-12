using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;

namespace Kairos.Api.Services;

public sealed record GraphPage(List<JsonObject> Values, string? NextLink, string? DeltaLink);

/// <summary>Port of backend/services/ms_graph_service.py: client-credentials token cache + JSON GET/POST/paging.</summary>
public sealed class MsGraphService
{
    private readonly KairosSettings _settings;
    private readonly HttpClient _http;
    private string? _token;
    private DateTimeOffset? _tokenExpiry;

    public MsGraphService(IOptions<KairosSettings> settings, IHttpClientFactory httpClientFactory)
    {
        _settings = settings.Value;
        _http = httpClientFactory.CreateClient("kairos-ms-graph");
    }

    private async Task<string> GetTokenAsync()
    {
        if (_token is not null && _tokenExpiry is not null && _tokenExpiry > DateTimeOffset.UtcNow.AddMinutes(2))
            return _token;

        if (string.IsNullOrEmpty(_settings.MsTenantId) || string.IsNullOrEmpty(_settings.MsClientId) || string.IsNullOrEmpty(_settings.MsClientSecret))
            throw new InvalidOperationException("Microsoft credentials missing (MS_TENANT_ID / MS_CLIENT_ID / MS_CLIENT_SECRET)");

        var url = $"https://login.microsoftonline.com/{_settings.MsTenantId}/oauth2/v2.0/token";
        var form = new Dictionary<string, string>
        {
            ["client_id"] = _settings.MsClientId,
            ["client_secret"] = _settings.MsClientSecret,
            ["grant_type"] = "client_credentials",
            ["scope"] = "https://graph.microsoft.com/.default",
        };

        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form));
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        var token = body["access_token"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("Graph token response missing access_token");

        var expiresIn = body["expires_in"]?.GetValue<int>() ?? 3600;
        _token = token;
        _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        return token;
    }

    public async Task<JsonObject> GetJsonAsync(string url, Dictionary<string, string>? queryParams = null)
    {
        var token = await GetTokenAsync();
        var fullUrl = AppendQuery(url, queryParams);

        using var request = new HttpRequestMessage(HttpMethod.Get, fullUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"[kairos][graph] HTTP error method=GET url={fullUrl} status={(int)response.StatusCode} body={Truncate(body, 2000)}");
            response.EnsureSuccessStatusCode();
        }
        return JsonNode.Parse(body)?.AsObject() ?? new JsonObject();
    }

    public async Task<JsonObject> PostJsonAsync(string url, JsonObject? json = null)
    {
        var token = await GetTokenAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent((json ?? new JsonObject()).ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"[kairos][graph] HTTP error method=POST url={url} status={(int)response.StatusCode} body={Truncate(body, 2000)}");
            response.EnsureSuccessStatusCode();
        }
        var parsed = JsonNode.Parse(body);
        return parsed as JsonObject ?? new JsonObject { ["value"] = parsed };
    }

    public async Task<GraphPage> GetPageAsync(string url, Dictionary<string, string>? queryParams = null)
    {
        var body = await GetJsonAsync(url, queryParams);
        var values = (body["value"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var nextLink = body["@odata.nextLink"]?.GetValue<string>();
        var deltaLink = body["@odata.deltaLink"]?.GetValue<string>();
        return new GraphPage(values, nextLink, deltaLink);
    }

    private static string AppendQuery(string url, Dictionary<string, string>? queryParams)
    {
        if (queryParams is null || queryParams.Count == 0) return url;
        var qs = string.Join("&", queryParams.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        var sep = url.Contains('?') ? "&" : "?";
        return $"{url}{sep}{qs}";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
