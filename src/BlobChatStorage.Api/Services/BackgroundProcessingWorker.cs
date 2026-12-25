using System.Diagnostics;
using System.Diagnostics.Metrics;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Api.Services;

public sealed class BackgroundProcessingWorker(
    ILogger<BackgroundProcessingWorker> logger,
    ProcessingJournal journal,
    IServiceScopeFactory scopes) : BackgroundService
{
    private static readonly Meter Meter = new("BlobChatStorage.Api", "1.0.0");
    private static readonly Counter<long> Scans = Meter.CreateCounter<long>("blob_av_scans_total", "files");
    private static readonly Counter<long> Infected = Meter.CreateCounter<long>("blob_av_infected_total", "files");
    private static readonly Counter<long> Errors = Meter.CreateCounter<long>("blob_av_errors_total", "files");
    private static readonly Histogram<double> CompressionSeconds = Meter.CreateHistogram<double>("compression_seconds", "s");
    private static readonly Histogram<double> VideoSeconds = Meter.CreateHistogram<double>("video_transcode_seconds", "s");
    private static readonly UpDownCounter<long> Active = Meter.CreateUpDownCounter<long>("background_active", "jobs");

    // A long transcode must not hold up the next file's initial checks.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunAsync(false, stoppingToken), RunAsync(true, stoppingToken));

    private async Task RunAsync(bool encode, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var path in journal.Pending())
                {
                    ct.ThrowIfCancellationRequested();
                    try { await RunItemAsync(path, encode, ct); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning("Nie odczytano wpisu kolejki ({Kind}).", ex.GetType().Name);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Nie odczytano kolejki plików ({Kind}).", ex.GetType().Name);
            }
            await journal.WaitAsync(encode, ct);
        }
    }

    private async Task RunItemAsync(string path, bool encode, CancellationToken ct)
    {
        using (var work = ProcessingJournal.Claim(path))
        {
            if (work is null || work.ReadyForEncoder != encode) return;
            Active.Add(1);
            try { await ProcessAsync(work, encode, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                work.Interrupted();
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning("Nie zakończono etapu {Stage} ({Kind}). Wstrzymano ponowienia: {Parked}",
                    work.Stage, ex.GetType().Name, work.Parked);
            }
            finally { Active.Add(-1); }
            if (!work.ReadyForEncoder || encode) return;
        }
        journal.WakeEncoder();
    }

    private async Task ProcessAsync(ProcessingJournal.Work work, bool encode, CancellationToken ct)
    {
        while (!work.Finished && work.ReadyForEncoder == encode)
        {
            ct.ThrowIfCancellationRequested();
            work.BeginAttempt();
            await using var scope = scopes.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            var store = provider.GetRequiredService<IBlobService>();
            var blob = await store.GetBlobInfoAsync(work.Id);
            if (blob is null || !blob.IsVisibleAt(DateTime.UtcNow) || blob.IsQuarantined)
            {
                work.Complete();
                return;
            }

            switch (work.Stage)
            {
                case 0:
                    var scan = await InspectAsync(store, provider.GetRequiredService<IContentScanService>(), blob, ct);
                    if (scan == ContentScanStatus.Error)
                    {
                        logger.LogWarning("Nie zakończono sprawdzania pliku. Wstrzymano ponowienia: {Parked}", work.Parked);
                        return;
                    }
                    if (scan != ContentScanStatus.Clean || blob.IsEncrypted)
                    {
                        work.Complete();
                        return;
                    }
                    break;
                case 1:
                    if (blob.FileName.SupportsThumbnails())
                        await PreviewAsync(provider, blob);
                    break;
                case 2:
                    await CompressAsync(provider, blob);
                    break;
            }
            work.Next();
        }
    }

    private static async Task<ContentScanStatus> InspectAsync(
        IBlobService store, IContentScanService scanner, BlobInfo blob, CancellationToken ct)
    {
        var temp = Path.GetTempFileName();
        ContentScanResult result;
        try
        {
            await using (var stream = await store.DownloadAsync(blob.Id))
            {
                if (stream is null) return ContentScanStatus.Error;
                await using var copy = File.Create(temp);
                await stream.CopyToAsync(copy, ct);
            }
            result = await scanner.ScanAsync(temp, blob.ContentType);
        }
        finally { File.Delete(temp); }

        Scans.Add(1);
        switch (result.Status)
        {
            case ContentScanStatus.Clean:
                blob.ModerationStatus = ModerationStatus.Clean;
                blob.ModerationDetail = null;
                blob.IsQuarantined = false;
                break;
            case ContentScanStatus.Infected:
                Infected.Add(1);
                blob.ModerationStatus = ModerationStatus.Quarantined;
                blob.ModerationDetail = result.Detail;
                blob.IsQuarantined = true;
                break;
            default:
                Errors.Add(1);
                blob.ModerationStatus = ModerationStatus.Flagged;
                blob.ModerationDetail = result.Detail;
                break;
        }
        if (store is SqliteBlobService sqlite) await sqlite.UpdateAsync(blob);
        return result.Status;
    }

    private async Task PreviewAsync(IServiceProvider provider, BlobInfo blob)
    {
        var thumbnails = provider.GetRequiredService<IThumbnailService>();
        var before = (await thumbnails.GetThumbnailInfosAsync(blob.Id)).Select(t => t.FilePath).ToHashSet();
        var items = await thumbnails.GenerateThumbnailsAsync(blob.Id, blob.FilePath, blob.FileName);
        if (items.Count != 3) throw new IOException("Nie utworzono wszystkich miniatur.");
        if (items.Any(t => !before.Contains(t.FilePath)))
        {
            var notifications = provider.GetRequiredService<IUploadNotificationService>();
            await TransferResponses.NotifyAsync(logger, () => notifications.NotifyThumbnailsGeneratedAsync(
                blob.ChatId, blob.Id, [.. items.Select(t => new { t.Size, t.Width, t.Height, t.ContentType })]));
        }
    }

    private static async Task CompressAsync(IServiceProvider provider, BlobInfo blob)
    {
        var service = provider.GetRequiredService<ICompressionService>();
        if (!service.CanCompress(blob.FileName)) return;
        var type = blob.FileName.GetRecommendedCompressionType();
        if (type == CompressionType.DocumentOptimization) return;

        // After a crash the files can have been committed just before the journal
        // advanced. Recover those complete variants instead of producing another set.
        var existing = (await service.GetCompressionInfosAsync(blob.Id)).Where(item =>
            item.Status == CompressionStatus.Completed && item.CompressionType == type &&
            new FileInfo(item.FilePath) is { Exists: true, Length: > 0 } saved && saved.Length == item.CompressedSize);
        var video = type == CompressionType.VideoOptimization;
        CompressionOptions? options = null;
        if (video)
        {
            var rates = provider.GetRequiredService<IConfiguration>()
                .GetSection("Compression:VideoBitratesKbps").Get<int[]>();
            if (rates is not { Length: > 0 }) rates = [800, 1500, 3000];
            var remaining = rates.Except(existing.Select(item => item.BitrateKbps ?? 0)).ToArray();
            if (remaining.Length == 0) return;
            options = new() { PreferredType = type, VideoBitrates = remaining };
        }
        else if (existing.Any()) return;

        var watch = Stopwatch.StartNew();
        var result = await service.CompressAsync(blob.Id, blob.FilePath, blob.FileName, options);
        (video ? VideoSeconds : CompressionSeconds).Record(watch.Elapsed.TotalSeconds);
        if (result is null || result.Status == CompressionStatus.Failed)
            throw new IOException("Brak wariantu pliku.");
    }
}
