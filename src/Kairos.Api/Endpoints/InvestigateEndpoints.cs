using System.Text.RegularExpressions;
using Kairos.Api.Models;
using Kairos.Api.Rag;

namespace Kairos.Api.Endpoints;

/// <summary>Port of backend/routes/investigate.py.</summary>
public static class InvestigateEndpoints
{
    private static readonly string ReportsDir = Path.Combine(AppContext.BaseDirectory, "reports");

    private static readonly Regex ConfidenceRe = new(@"##\s*Confidence Score\s*\n\s*([0-9]*\.?[0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SectionRe = new(@"##\s*(Issue Summary|Related Incidents|Suggested Fix|Confidence Score)\s*\n(.*?)(?=\n## |\z)", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RestartWordRe = new(@"\brestart\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SourceListRe = new(@"\[(\s*SOURCE\s*\d+(?:\s*,\s*SOURCE\s*\d+)*)\s*\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SourceNumRe = new(@"SOURCE\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonWordRe = new(@"[^\w\-]+", RegexOptions.Compiled);

    public static void MapInvestigateEndpoints(this WebApplication app)
    {
        app.MapPost("/api/investigate", async (InvestigateRequest body, InvestigationAgent agent) =>
        {
            if (string.IsNullOrWhiteSpace(body.Issue) || body.Issue.Trim().Length < 3)
                return Results.BadRequest(new { detail = "issue must be at least 3 characters" });

            AgentResult result;
            try
            {
                result = await agent.RunInvestigationAsync(body.Issue);
            }
            catch (InvalidOperationException exc)
            {
                // Common misconfiguration cases (e.g., missing API key) should not show up as a generic 500.
                return Results.BadRequest(new { detail = exc.Message });
            }
            catch (Exception exc)
            {
                return Results.Json(new { detail = $"Investigation failed: {exc.Message}" }, statusCode: 503);
            }

            var md = result.Markdown;
            var conf = result.ConfidenceScore;
            var hits = result.VectorHits;
            md = DecorateSources(md, hits);

            var parsed = SplitSections(md);
            var issueSummary = parsed.GetValueOrDefault("issue_summary", "");
            var rootCause = parsed.GetValueOrDefault("root_cause_hypothesis", "");
            var suggested = MaybeAddRestartButton(parsed.GetValueOrDefault("suggested_fix", ""));

            var mdConf = ParseConfidenceFromMarkdown(md);
            if (mdConf is not null) conf = mdConf.Value;

            var related = RelatedFromHits(hits);

            Directory.CreateDirectory(ReportsDir);
            var ts = DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss");
            var safe = NonWordRe.Replace(body.Issue.Length > 40 ? body.Issue[..40] : body.Issue, "_");
            if (safe.Length > 40) safe = safe[..40];
            var fname = $"incident_{ts}_{safe}.md";
            var path = Path.Combine(ReportsDir, fname);
            await File.WriteAllTextAsync(path, md);

            return Results.Ok(new InvestigateResponse
            {
                Markdown = md,
                IssueSummary = issueSummary,
                RelatedIncidents = related,
                RootCauseHypothesis = rootCause,
                SuggestedFix = suggested,
                ConfidenceScore = conf,
                InsufficientData = result.InsufficientData,
                ReportPath = path,
            });
        });
    }

    private static double? ParseConfidenceFromMarkdown(string md)
    {
        var m = ConfidenceRe.Match(md);
        if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
        return null;
    }

    private static List<RelatedIncident> RelatedFromHits(List<VectorHit> hits)
    {
        var outList = new List<RelatedIncident>();
        foreach (var h in hits.Take(5))
        {
            var text = (h.Text ?? "").Trim().Replace("\n", " ");
            var title = text.Length > 160 ? text[..160] + "…" : text;
            var line = h.LineStart ?? h.Line ?? 0;
            var src = (h.Source ?? "unknown").Trim();
            var ext = (h.ExternalId ?? "").Trim();
            var fileName = (h.FileName ?? "").Trim();
            var page = h.Page;

            string label;
            if (src.Equals("jira", StringComparison.OrdinalIgnoreCase) && ext.Length > 0)
                label = $"jira {ext}";
            else if (src.Equals("teams", StringComparison.OrdinalIgnoreCase))
                label = "teams message";
            else if (src.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                label = fileName.Length > 0 && page is not null ? $"pdf {fileName} p.{page}" : page is not null ? $"pdf p.{page}" : "pdf";
            else
                label = $"{src} : line {line}";

            outList.Add(new RelatedIncident
            {
                Title = title.Length > 0 ? title : "(empty chunk)",
                Source = src,
                Line = line,
                Link = h.Link ?? "",
                CitationLabel = label,
            });
        }
        return outList;
    }

    private static string DecorateSources(string md, List<VectorHit> hits)
    {
        if (string.IsNullOrEmpty(md) || hits.Count == 0) return md ?? "";

        string Cite(int n)
        {
            var i = n - 1;
            if (i < 0 || i >= hits.Count) return $"Source {n}";
            var h = hits[i];
            var src = (h.Source ?? "source").Trim();
            var line = h.LineStart ?? h.Line ?? 0;
            var link = (h.Link ?? "").Trim();
            var ext = (h.ExternalId ?? "").Trim();
            var fileName = (h.FileName ?? "").Trim();
            var page = h.Page;

            string label;
            if (src.Equals("jira", StringComparison.OrdinalIgnoreCase) && ext.Length > 0)
                label = $"jira {ext}";
            else if (src.Equals("teams", StringComparison.OrdinalIgnoreCase))
                label = "teams message";
            else if (src.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                label = fileName.Length > 0 && page is not null ? $"pdf {fileName} p.{page}" : page is not null ? $"pdf p.{page}" : "pdf";
            else
                label = $"{src} line {line}".Trim();

            return link.Length > 0 ? $"[{label}]({link})" : label;
        }

        return SourceListRe.Replace(md, m =>
        {
            var nums = SourceNumRe.Matches(m.Groups[1].Value).Select(x => int.Parse(x.Groups[1].Value)).ToList();
            if (nums.Count == 0) return m.Value;
            return "(" + string.Join("; ", nums.Select(Cite)) + ")";
        });
    }

    private static string MaybeAddRestartButton(string suggestedFix)
    {
        var text = (suggestedFix ?? "").Trim();
        if (text.Length == 0) return "";
        if (!RestartWordRe.IsMatch(text)) return text;
        if (text.Contains("data-kairos-action=\"restart\"")) return text;
        return text + "\n\n" + "<button type=\"button\" data-kairos-action=\"restart\" class=\"kairos-restart-btn\">Restart</button>";
    }

    private static Dictionary<string, string> SplitSections(string md)
    {
        var parts = new Dictionary<string, string>();
        foreach (Match m in SectionRe.Matches(md ?? ""))
        {
            var key = m.Groups[1].Value.Trim().ToLowerInvariant().Replace(" ", "_");
            parts[key] = m.Groups[2].Value.Trim();
        }
        return parts;
    }
}
