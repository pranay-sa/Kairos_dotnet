using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Endpoints;

namespace Kairos.Api.Jobs;

/// <summary>
/// Fires the one-shot Jira/Teams backfills on startup (mirrors the two fire-and-forget
/// asyncio.create_task calls in backend/main.py's lifespan), without blocking app startup.
/// StopAsync waits for them to finish, matching the Python lifespan's shutdown await.
/// </summary>
public sealed class StartupBackfillService : IHostedService
{
    private readonly KairosSettings _settings;
    private readonly IngestOperations _ingest;
    private Task? _jiraTask;
    private Task? _teamsTask;

    public StartupBackfillService(IOptions<KairosSettings> settings, IngestOperations ingest)
    {
        _settings = settings.Value;
        _ingest = ingest;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_settings.JiraBackfillOnStartup)
        {
            _jiraTask = Task.Run(async () =>
            {
                try
                {
                    Console.WriteLine("[kairos] Jira backfill on startup: starting");
                    var res = await _ingest.RunJiraBackfillAsync(_settings.JiraBackfillJql, _settings.JiraBackfillMaxIssues);
                    Console.WriteLine(res.Error is not null
                        ? $"[kairos] Jira backfill on startup: failed: {res.Error}"
                        : $"[kairos] Jira backfill on startup: ingested={res.Ingested}");
                }
                catch (Exception exc)
                {
                    Console.WriteLine($"[kairos] Jira backfill on startup: error: {exc.Message}");
                }
            }, cancellationToken);
        }

        if (_settings.TeamsSyncEnabled || _settings.TeamsBackfillOnStartup)
        {
            _teamsTask = Task.Run(async () =>
            {
                try
                {
                    Console.WriteLine("[kairos] Teams backfill on startup: starting");
                    var res = await _ingest.RunTeamsBackfillAsync(null, _settings.TeamsBackfillTopMessages);
                    Console.WriteLine(res.Error is not null
                        ? $"[kairos] Teams backfill on startup: failed: {res.Error}"
                        : $"[kairos] Teams backfill on startup: ingested={res.Ingested} chat_id={res.ChatId}");
                }
                catch (Exception exc)
                {
                    Console.WriteLine($"[kairos] Teams backfill on startup: error: {exc.Message}");
                }
            }, cancellationToken);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var tasks = new[] { _jiraTask, _teamsTask }.Where(t => t is not null).Select(t => t!);
        try { await Task.WhenAll(tasks); } catch { /* best-effort, mirrors Python's swallow-on-shutdown */ }
    }
}
