using System.Text;
using System.Text.Json;

namespace Kairos.Api.Configuration;

/// <summary>
/// Converts C# PascalCase DTO property names to snake_case for both serialization and
/// deserialization, matching pydantic's default field naming (e.g. ConfidenceScore -&gt;
/// confidence_score, InsufficientData -&gt; insufficient_data) so the existing React frontend,
/// written against the FastAPI backend's JSON contract, works unchanged against this port.
/// Idempotent on names that are already snake_case (anonymous objects built with literal
/// snake_case property names, e.g. "pdf_id", pass through unmodified).
/// </summary>
public sealed class SnakeCaseNamingPolicy : JsonNamingPolicy
{
    public override string ConvertName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && name[i - 1] != '_') sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
