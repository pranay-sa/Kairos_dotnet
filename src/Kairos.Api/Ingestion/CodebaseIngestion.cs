using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Ingestion;

/// <summary>Port of backend/ingestion/codebase.py.</summary>
public static class CodebaseIngestion
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "dist", "build", "__pycache__", ".venv",
    };

    private static List<string> ChunkText(string text, int maxChars = 1200)
    {
        text = text.Trim();
        if (text.Length == 0) return new List<string>();
        var chunks = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var len = Math.Min(maxChars, text.Length - i);
            chunks.Add(text.Substring(i, len));
            i += maxChars;
        }
        return chunks;
    }

    private static string? GuessFunctionName(string[] lines, int lineIdx)
    {
        var start = Math.Max(0, lineIdx - 8);
        var end = Math.Min(lines.Length, lineIdx + 3);
        for (var j = start; j < end; j++)
        {
            var line = lines[j].TrimStart();
            if (line.StartsWith("def "))
                return line["def ".Length..].Split('(')[0].Trim();
            if (line.StartsWith("function "))
                return line.Split(' ')[1].Split('(')[0].Trim();
        }
        return null;
    }

    public static async Task<int> IngestCodebaseFolderAsync(
        QdrantService qdrant,
        string root,
        IReadOnlyList<string> includeGlobs,
        string service,
        int maxFiles)
    {
        var rootPath = Path.GetFullPath(root);
        if (!Directory.Exists(rootPath)) return 0;

        var exts = includeGlobs
            .Select(g => g.Trim())
            .Where(g => g.StartsWith("*."))
            .Select(g => g[2..].ToLowerInvariant())
            .ToHashSet();
        var allExt = includeGlobs.Any(g => g.Trim() is "*" or "*.*" or "**/*");

        var files = new List<string>();
        foreach (var dir in EnumerateDirsBreadthFirst(rootPath))
        {
            var parts = dir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Any(p => SkipDirs.Contains(p))) continue;

            string[] filenames;
            try { filenames = Directory.GetFiles(dir); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var f in filenames)
            {
                if (files.Count >= maxFiles) break;
                var suf = Path.GetExtension(f).TrimStart('.').ToLowerInvariant();
                if (!allExt && exts.Count > 0 && !exts.Contains(suf)) continue;
                try
                {
                    var info = new FileInfo(f);
                    if (info.Exists && info.Length < 400_000) files.Add(f);
                }
                catch (IOException) { continue; }
            }
            if (files.Count >= maxFiles) break;
        }

        var documents = new List<UpsertDocument>();

        foreach (var fp in files)
        {
            string raw;
            try { raw = await File.ReadAllTextAsync(fp); }
            catch (IOException) { continue; }

            var lines = raw.Split('\n');
            var rel = Path.GetRelativePath(rootPath, fp);

            var chunks = ChunkText(raw);
            var offset = 0;
            foreach (var chunk in chunks)
            {
                var lineStart = raw[..offset].Count(c => c == '\n') + 1;
                var fn = GuessFunctionName(lines, Math.Max(0, lineStart - 1));

                documents.Add(new UpsertDocument
                {
                    Text = $"FILE {rel}\n{chunk}",
                    Payload = new Dictionary<string, object?>
                    {
                        ["source"] = "codebase",
                        ["service"] = service,
                        ["severity"] = null,
                        ["file_path"] = rel,
                        ["function_name"] = fn,
                        ["line_start"] = lineStart,
                        ["link"] = "",
                        ["timestamp"] = null,
                    },
                });
                offset += chunk.Length;
            }
        }

        if (documents.Count > 0)
            await qdrant.UpsertDocumentsAsync(documents);

        return documents.Count;
    }

    private static IEnumerable<string> EnumerateDirsBreadthFirst(string root)
    {
        yield return root;
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var sub in subdirs)
            {
                yield return sub;
                queue.Enqueue(sub);
            }
        }
    }
}
