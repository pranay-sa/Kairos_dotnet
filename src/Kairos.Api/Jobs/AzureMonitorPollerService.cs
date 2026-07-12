using Microsoft.Extensions.Options;
using Kairos.Api.Configuration;
using Kairos.Api.Models;
using Kairos.Api.Services;

namespace Kairos.Api.Jobs;

/// <summary>Port of backend/jobs/azure_monitor_poller.py as a BackgroundService.</summary>
public sealed class AzureMonitorPollerService : BackgroundService
{
    private readonly KairosSettings _settings;
    private readonly AzureMonitorService _azureMonitor;
    private readonly QdrantService _qdrant;

    public AzureMonitorPollerService(IOptions<KairosSettings> settings, AzureMonitorService azureMonitor, QdrantService qdrant)
    {
        _settings = settings.Value;
        _azureMonitor = azureMonitor;
        _qdrant = qdrant;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.AzureMonitorEnabled) return;

        var last = _azureMonitor.LoadCheckpoint() ?? DateTimeOffset.UtcNow.AddMinutes(-_settings.AzurePollIntervalMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            var until = DateTimeOffset.UtcNow;
            try
            {
                var rows = await _azureMonitor.QueryLogsAsync(last, until);
                if (rows.Count > 0)
                {
                    var documents = rows.Select(r => new UpsertDocument { Text = r.Text, Payload = r.Payload, Id = r.StableId }).ToList();
                    await _qdrant.UpsertDocumentsAsync(documents);

                    var maxT = last;
                    foreach (var r in rows)
                    {
                        if (DateTimeOffset.TryParse(r.TimeGenerated, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt) && dt > maxT)
                            maxT = dt;
                    }
                    if (maxT > last)
                    {
                        last = maxT;
                        _azureMonitor.SaveCheckpoint(last);
                    }
                }
                else
                {
                    last = until;
                    _azureMonitor.SaveCheckpoint(last);
                }
            }
            catch (Exception exc)
            {
                Console.WriteLine($"[kairos] Azure Monitor poll warning: {exc.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _settings.AzurePollIntervalMinutes * 60)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
