using System.Text.Json.Nodes;

namespace Kairos.Api.Services;

/// <summary>
/// Jira Cloud often sends descriptions in Atlassian Document Format (ADF).
/// Converts a subset of ADF into plain text for embedding/retrieval.
/// Mirrors the duplicated _adf_to_text() found in both routes/ingest.py and routes/webhooks.py.
/// </summary>
public static class AdfConverter
{
    public static string ToText(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "";
            case JsonValue value when value.TryGetValue<string>(out var s):
                return s;
            case JsonValue value:
                return value.ToString();
            case JsonArray array:
                var parts = array.Select(ToText).Where(p => p.Trim().Length > 0);
                return string.Join("\n", parts).Trim();
            case JsonObject obj:
                if (obj["type"]?.GetValue<string>() == "text" && obj["text"] is JsonValue tv && tv.TryGetValue<string>(out var textVal))
                    return textVal;
                if (obj.ContainsKey("content"))
                    return ToText(obj["content"]);
                var vals = obj.Select(kv => ToText(kv.Value)).Where(t => t.Trim().Length > 0);
                return string.Join("\n", vals).Trim();
            default:
                return "";
        }
    }
}
