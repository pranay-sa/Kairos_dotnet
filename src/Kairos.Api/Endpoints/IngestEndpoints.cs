using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Ingestion;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Endpoints;

/// <summary>Port of backend/routes/ingest.py.</summary>
public static class IngestEndpoints
{
    public static void MapIngestEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api");

        group.MapPost("/ingest", async (IngestRequest body, QdrantService qdrant) =>
        {
            var documents = body.Items.Select(it => new UpsertDocument
            {
                Text = it.Text,
                Payload = new Dictionary<string, object?>
                {
                    ["timestamp"] = it.Timestamp ?? DateTimeOffset.UtcNow.ToString("o"),
                    ["source"] = it.Source,
                    ["service"] = it.Service,
                    ["severity"] = it.Severity,
                    ["file_path"] = it.FilePath,
                    ["function_name"] = it.FunctionName,
                    ["line_start"] = it.LineStart,
                    ["link"] = it.Link ?? "",
                },
            }).ToList();

            var ids = await qdrant.UpsertDocumentsAsync(documents);
            return Results.Ok(new IngestResponse { Inserted = ids.Count, Ids = ids });
        });

        group.MapPost("/ingest/pdf", async (IFormFile file, QdrantService qdrant, IOptions<KairosSettings> settingsOpt) =>
        {
            var settings = settingsOpt.Value;
            if (file is null || string.IsNullOrEmpty(file.FileName) || !file.FileName.ToLowerInvariant().EndsWith(".pdf"))
                return Results.BadRequest(new { detail = "Only .pdf files are supported" });

            var maxBytes = (long)settings.PdfMaxUploadMb * 1024 * 1024;
            if (file.Length == 0) return Results.BadRequest(new { detail = "Empty file" });
            if (file.Length > maxBytes) return Results.Json(new { detail = $"PDF too large (max {settings.PdfMaxUploadMb} MB)" }, statusCode: 413);

            var pdfId = Guid.NewGuid().ToString();
            var safeName = new string(file.FileName.Where(c => char.IsLetterOrDigit(c) || "-_. ".Contains(c)).Take(120).ToArray()).Trim();
            var storageDir = PdfStorageDir(settings);
            var outPath = Path.Combine(storageDir, $"{pdfId}_{(safeName.Length > 0 ? safeName : "document")}.pdf");

            await using (var fs = File.Create(outPath))
                await file.CopyToAsync(fs);

            List<string> pages;
            try
            {
                pages = PdfIngestion.ExtractPdfPages(outPath);
            }
            catch (Exception exc)
            {
                try { File.Delete(outPath); } catch { }
                return Results.BadRequest(new { detail = $"Failed to read PDF: {exc.Message}" });
            }

            var chunks = PdfIngestion.ChunkPdfPages(pages);
            if (chunks.Count == 0) return Results.BadRequest(new { detail = "No extractable text found in PDF" });

            var link = $"/api/pdf/{pdfId}";
            var documents = chunks.Select(ch => new UpsertDocument
            {
                Text = ch.Text,
                Id = PdfIngestion.StablePdfChunkId("pdf", pdfId, safeName, ch.Page.ToString(), ch.ChunkIndex.ToString()),
                Payload = new Dictionary<string, object?>
                {
                    ["timestamp"] = DateTimeOffset.UtcNow.ToString("o"),
                    ["source"] = "pdf",
                    ["service"] = "pdf",
                    ["severity"] = null,
                    ["external_id"] = pdfId,
                    ["file_path"] = null,
                    ["function_name"] = null,
                    ["line_start"] = ch.Page,
                    ["link"] = link,
                    ["file_name"] = safeName,
                    ["page"] = ch.Page,
                    ["char_start"] = ch.CharStart,
                    ["char_end"] = ch.CharEnd,
                },
            }).ToList();

            var outIds = await qdrant.UpsertDocumentsAsync(documents);
            return Results.Ok(new { pdf_id = pdfId, ingested = outIds.Count, download_url = link });
        }).DisableAntiforgery();

        group.MapGet("/pdf/{pdfId}", (string pdfId, IOptions<KairosSettings> settingsOpt) =>
        {
            var path = FindPdfPath(settingsOpt.Value, pdfId.Trim());
            if (path is null) return Results.NotFound(new { detail = "PDF not found" });
            var name = Path.GetFileName(path);
            var displayName = name.Contains('_') ? name[(name.IndexOf('_') + 1)..] : name;
            return Results.File(path, "application/pdf", displayName);
        });

        group.MapPost("/ingest/codebase", async (
            QdrantService qdrant,
            [FromQuery] string root = ".",
            [FromQuery(Name = "include_globs")] string includeGlobs = "*.py,*.ts,*.tsx,*.js,*.go,*.yaml",
            [FromQuery] string service = "codebase",
            [FromQuery(Name = "max_files")] int maxFiles = 80) =>
        {
            var n = await CodebaseIngestion.IngestCodebaseFolderAsync(qdrant, root, includeGlobs.Split(','), service, maxFiles);
            return Results.Ok(new { files_indexed = n });
        });

        group.MapPost("/ingest/jira/backfill", async (
            IngestOperations ops,
            [FromQuery] string jql = "order by updated desc",
            [FromQuery(Name = "max_issues")] int maxIssues = 500) =>
        {
            if (maxIssues <= 0) return Results.BadRequest(new { detail = "max_issues must be > 0" });
            var result = await ops.RunJiraBackfillAsync(jql, maxIssues);
            if (result.Error is not null) return Results.BadRequest(new { detail = result.Error });
            return Results.Ok(new { ingested = result.Ingested, ids = result.Ids, jql = result.Jql });
        });

        group.MapPost("/ingest/teams/backfill", async (
            IngestOperations ops,
            [FromQuery(Name = "chat_id")] string? chatId = null,
            [FromQuery(Name = "top_messages")] int topMessages = 200) =>
        {
            if (topMessages <= 0) return Results.BadRequest(new { detail = "top_messages must be > 0" });
            var result = await ops.RunTeamsBackfillAsync(chatId, topMessages);
            if (result.Error is not null) return Results.BadRequest(new { detail = result.Error });
            return Results.Ok(new { ingested = result.Ingested, ids = result.Ids, chat_id = result.ChatId });
        });
    }

    public static string PdfStorageDir(KairosSettings settings)
    {
        var dir = Path.GetFullPath(string.IsNullOrWhiteSpace(settings.PdfStorageDir) ? "data/pdfs" : settings.PdfStorageDir);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string? FindPdfPath(KairosSettings settings, string pdfId)
    {
        var root = PdfStorageDir(settings);
        var matches = Directory.GetFiles(root, $"{pdfId}_*.pdf");
        if (matches.Length > 0) return matches[0];
        var exact = Path.Combine(root, $"{pdfId}.pdf");
        return File.Exists(exact) ? exact : null;
    }
}
