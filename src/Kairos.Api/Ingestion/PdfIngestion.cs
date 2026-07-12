using System.Text.RegularExpressions;
using Kairos.Api.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Kairos.Api.Ingestion;

public sealed record PdfChunk(string Text, int Page, int ChunkIndex, int CharStart, int CharEnd);

/// <summary>Port of backend/ingestion/pdf.py, including its section-aware chunking heuristic
/// for "N. &lt;Error Name&gt; ... Suggested Fix:" style documents.</summary>
public static class PdfIngestion
{
    private static readonly Regex WhitespaceRe = new(@"[ \t]+", RegexOptions.Compiled);
    private static readonly Regex SectionStartRe = new(@"^\s*(\d+)\.\s+\S+.*$", RegexOptions.Compiled);
    private static readonly Regex SuggestedFixRe = new(@"^\s*Suggested\s+Fix\s*:?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static string CleanText(string s)
    {
        s = (s ?? "").Replace("\0", " ").Trim();
        return WhitespaceRe.Replace(s, " ");
    }

    public static List<string> ExtractPdfPages(string path)
    {
        using var document = PdfDocument.Open(path);
        var pages = new List<string>();
        foreach (var page in document.GetPages())
        {
            string text;
            try
            {
                text = ContentOrderTextExtractor.GetText(page) ?? "";
            }
            catch
            {
                text = page.Text ?? "";
            }
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            pages.Add(text.Trim());
        }
        return pages;
    }

    public static List<PdfChunk> ChunkPdfPages(List<string> pages, int maxChars = 1400, int overlapChars = 200)
    {
        var chunks = new List<PdfChunk>();

        for (var pageIdx0 = 0; pageIdx0 < pages.Count; pageIdx0++)
        {
            var pageIdx = pageIdx0 + 1;
            var pageTextRaw = pages[pageIdx0] ?? "";
            var pageText = pageTextRaw.Trim();
            if (pageText.Length == 0) continue;

            var lines = pageText.Split('\n').Select(x => x.Trim().Length > 0 ? CleanText(x) : "").ToList();
            pageText = string.Join("\n", lines.Where(x => x != "")).Trim();
            if (pageText.Length == 0) continue;

            var pageLines = pageText.Split('\n');
            var sectionStarts = new List<int>();
            for (var i = 0; i < pageLines.Length; i++)
                if (SectionStartRe.IsMatch(pageLines[i]))
                    sectionStarts.Add(i);

            var useSections = sectionStarts.Count >= 2 || (sectionStarts.Count == 1 && SuggestedFixRe.IsMatch(pageText));

            var chunkIndex = 0;
            if (useSections && sectionStarts.Count > 0)
            {
                var sortedStarts = sectionStarts.Distinct().OrderBy(x => x).ToList();
                sortedStarts.Add(pageLines.Length);

                var prefixChars = new List<int>();
                var running = 0;
                foreach (var ln in pageLines)
                {
                    prefixChars.Add(running);
                    running += ln.Length + 1;
                }

                for (var si = 0; si < sortedStarts.Count - 1; si++)
                {
                    var sLine = sortedStarts[si];
                    var eLine = sortedStarts[si + 1];
                    var sectionText = string.Join("\n", pageLines[sLine..eLine]).Trim();
                    if (sectionText.Length == 0) continue;

                    if (sectionText.Length <= maxChars)
                    {
                        var charStart = prefixChars[sLine];
                        var charEnd = Math.Min(pageText.Length, charStart + sectionText.Length);
                        chunks.Add(new PdfChunk(sectionText, pageIdx, chunkIndex, charStart, charEnd));
                        chunkIndex++;
                        continue;
                    }

                    var n = sectionText.Length;
                    var start = 0;
                    while (start < n)
                    {
                        var end = Math.Min(n, start + maxChars);
                        var text = sectionText[start..end].Trim();
                        if (text.Length > 0)
                        {
                            var charStart = prefixChars[sLine] + start;
                            var charEnd = prefixChars[sLine] + end;
                            chunks.Add(new PdfChunk(text, pageIdx, chunkIndex, charStart, Math.Min(pageText.Length, charEnd)));
                            chunkIndex++;
                        }
                        if (end >= n) break;
                        start = Math.Max(0, end - overlapChars);
                    }
                }
            }
            else
            {
                var start = 0;
                var n = pageText.Length;
                while (start < n)
                {
                    var end = Math.Min(n, start + maxChars);
                    var text = pageText[start..end].Trim();
                    if (text.Length > 0)
                    {
                        chunks.Add(new PdfChunk(text, pageIdx, chunkIndex, start, end));
                        chunkIndex++;
                    }
                    if (end >= n) break;
                    start = Math.Max(0, end - overlapChars);
                }
            }
        }

        return chunks;
    }

    public static string StablePdfChunkId(params string[] parts) => Uuid5.Stable(parts);
}
