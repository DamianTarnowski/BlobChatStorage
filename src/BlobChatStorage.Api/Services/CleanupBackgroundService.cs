using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Services;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BlobChatStorage.Api.Services;

public class CleanupBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<EphemeralOptions> _options;
    private readonly ILogger<CleanupBackgroundService> _logger;

    private static readonly Meter CleanupMeter = new("BlobChatStorage.Cleanup");
    private static readonly Counter<long> CleanupRuns = CleanupMeter.CreateCounter<long>("cleanup_runs", description: "Number of cleanup runs started");
    private static readonly Counter<long> CleanupRemoved = CleanupMeter.CreateCounter<long>("cleanup_removed", unit: "items", description: "Number of blobs removed in cleanup");
    private static readonly Counter<long> CleanupFailures = CleanupMeter.CreateCounter<long>("cleanup_failures", description: "Number of cleanup failures");
    private static readonly Histogram<double> CleanupDurationMs = CleanupMeter.CreateHistogram<double>("cleanup_duration_ms", unit: "ms", description: "Cleanup run duration");

    public CleanupBackgroundService(IServiceProvider serviceProvider, IOptions<EphemeralOptions> options, ILogger<CleanupBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Czekaj, aż aplikacja wstanie
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var opts = _options.Value;
            if (opts.EnableAutoCleanup)
            {
                try
                {
                    CleanupRuns.Add(1);
                    var sw = Stopwatch.StartNew();
                    using var scope = _serviceProvider.CreateScope();
                    var blobService = scope.ServiceProvider.GetRequiredService<IBlobService>();

                    if (opts.PhysicalDeleteOnCleanup)
                    {
                        // Obecna implementacja CleanupExpiredAsync kasuje fizycznie – wywołujemy tylko, jeśli to włączone
                        var removed = await blobService.CleanupExpiredAsync();
                        CleanupRemoved.Add(removed);
                        sw.Stop();
                        CleanupDurationMs.Record(sw.Elapsed.TotalMilliseconds);
                        _logger.LogInformation("Cleanup run finished: removed={Removed}, durationMs={DurationMs}, interval={Interval}, graceDays={GraceDays}, physicalDelete={PhysicalDelete}",
                            removed, sw.Elapsed.TotalMilliseconds, opts.CleanupInterval, opts.SoftDeleteGracePeriod.TotalDays, opts.PhysicalDeleteOnCleanup);
                    }
                    else
                    {
                        // Nic nie rób – pozostaw soft-deleted i expired bez usuwania fizycznego
                        sw.Stop();
                        CleanupDurationMs.Record(sw.Elapsed.TotalMilliseconds);
                        _logger.LogInformation("Cleanup run skipped (physical delete disabled). durationMs={DurationMs}, interval={Interval}", sw.Elapsed.TotalMilliseconds, opts.CleanupInterval);
                    }
                }
                catch
                {
                    CleanupFailures.Add(1);
                    _logger.LogWarning("Cleanup run failed");
                }
            }

            var interval = _options.Value.CleanupInterval;
            if (interval <= TimeSpan.Zero) interval = TimeSpan.FromMinutes(15);
            try { await Task.Delay(interval, stoppingToken); } catch { }
        }
    }
}


