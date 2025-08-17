using System.Threading.Channels;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Api.Services;

public enum ProcessingJobType
{
    ContentScan,
    CompressionAuto,
    VideoTranscoding
}

public sealed record ProcessingJob(
    string BlobId,
    string FileName,
    string FilePath,
    string ContentType,
    string ChatId,
    ProcessingJobType Type);

public interface IBackgroundJobQueue
{
    ValueTask EnqueueAsync(ProcessingJob job);
    ValueTask<ProcessingJob> DequeueAsync(CancellationToken cancellationToken);
}

public sealed class BackgroundJobQueue : IBackgroundJobQueue
{
    private readonly Channel<ProcessingJob> _channel;
    private static int _depth;

    public BackgroundJobQueue(int capacity = 256)
    {
        var options = new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        };
        _channel = Channel.CreateBounded<ProcessingJob>(options);
    }

    public ValueTask EnqueueAsync(ProcessingJob job)
    {
        Interlocked.Increment(ref _depth);
        return _channel.Writer.WriteAsync(job);
    }

    public async ValueTask<ProcessingJob> DequeueAsync(CancellationToken cancellationToken)
    {
        var job = await _channel.Reader.ReadAsync(cancellationToken);
        Interlocked.Decrement(ref _depth);
        return job;
    }

    public static int CurrentDepth => Math.Max(0, _depth);
}

public sealed class BackgroundProcessingWorker : BackgroundService
{
    private readonly ILogger<BackgroundProcessingWorker> _logger;
    private readonly IBackgroundJobQueue _queue;
    private readonly IServiceProvider _services;
    private static readonly System.Diagnostics.Metrics.Meter Meter = new("BlobChatStorage.Api", "1.0.0");
    private static readonly System.Diagnostics.Metrics.Counter<long> AvScanCounter = Meter.CreateCounter<long>("blob_av_scans_total", unit: "files", description: "Liczba skanów AV");
    private static readonly System.Diagnostics.Metrics.Counter<long> AvInfectedCounter = Meter.CreateCounter<long>("blob_av_infected_total", unit: "files", description: "Wykryte infekcje AV");
    private static readonly System.Diagnostics.Metrics.Counter<long> AvErroredCounter = Meter.CreateCounter<long>("blob_av_errors_total", unit: "files", description: "Błędy skanowania AV");

    public BackgroundProcessingWorker(
        ILogger<BackgroundProcessingWorker> logger,
        IBackgroundJobQueue queue,
        IServiceProvider services)
    {
        _logger = logger;
        _queue = queue;
        _services = services;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("BackgroundProcessingWorker started");
        var queueDepth = Meter.CreateObservableGauge("background_queue_depth", () => new[] { new System.Diagnostics.Metrics.Measurement<int>(BackgroundJobQueue.CurrentDepth) }, unit: "jobs", description: "Liczba oczekujących jobów w kolejce");
        while (!stoppingToken.IsCancellationRequested)
        {
            ProcessingJob job;
            try
            {
                job = await _queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var scope = _services.CreateScope();
                var thumbnailService = scope.ServiceProvider.GetRequiredService<IThumbnailService>();
                var compressionService = scope.ServiceProvider.GetRequiredService<ICompressionService>();
                var notificationService = scope.ServiceProvider.GetRequiredService<IUploadNotificationService>();
                var contentScanService = scope.ServiceProvider.GetRequiredService<IContentScanService>();
                var blobService = scope.ServiceProvider.GetRequiredService<IBlobService>();
                var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();

                switch (job.Type)
                {
                    case ProcessingJobType.ContentScan:
                        {
                            // Zapewnij skan na plaintext: gdy at-rest encryption włączone, pobierz odszyfrowany stream
                            // i zapisz tymczasowo do pliku, aby skaner plików mógł go przeczytać.
                            var tmpPath = System.IO.Path.GetTempFileName();
                            ContentScanResult scanResult;
                            try
                            {
                                await using (var stream = await blobService.DownloadAsync(job.BlobId))
                                {
                                    if (stream == null)
                                    {
                                        _logger.LogWarning("ContentScan skipped, blob not found: {BlobId}", job.BlobId);
                                        break;
                                    }
                                    await using var tmp = System.IO.File.Create(tmpPath);
                                    await stream.CopyToAsync(tmp);
                                }

                                scanResult = await contentScanService.ScanAsync(tmpPath, job.ContentType);
                            }
                            finally
                            {
                                try { System.IO.File.Delete(tmpPath); } catch { }
                            }
                            AvScanCounter.Add(1);
                            // Zapisz wynik skanu do rekordu blob (moderacja/kwarantanna)
                            try
                            {
                                var blob = await blobService.GetBlobInfoAsync(job.BlobId);
                                if (blob != null)
                                {
                                    switch (scanResult.Status)
                                    {
                                        case ContentScanStatus.Clean:
                                            blob.ModerationStatus = ModerationStatus.Clean;
                                            blob.ModerationDetail = null;
                                            blob.IsQuarantined = false;
                                            break;
                                        case ContentScanStatus.Infected:
                                            AvInfectedCounter.Add(1);
                                            blob.ModerationStatus = ModerationStatus.Quarantined;
                                            blob.ModerationDetail = scanResult.Detail;
                                            blob.IsQuarantined = true;
                                            break;
                                        case ContentScanStatus.Error:
                                            AvErroredCounter.Add(1);
                                            goto default;
                                        default:
                                            blob.ModerationStatus = ModerationStatus.Flagged;
                                            blob.ModerationDetail = scanResult.Detail;
                                            // Nie oznaczamy jako kwarantanna, ale blokada pobierania do czasu ręcznej weryfikacji może być wymagana polityką
                                            break;
                                    }
                                    if (scope.ServiceProvider.GetService<SqliteBlobService>() is SqliteBlobService sqlite)
                                    {
                                        await sqlite.UpdateAsync(blob);
                                    }
                                    else if (blobService is SqliteBlobService sqlite2)
                                    {
                                        await sqlite2.UpdateAsync(blob);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Nie udało się zapisać wyniku skanu dla {BlobId}", job.BlobId);
                            }
                            break;
                        }
                    case ProcessingJobType.CompressionAuto:
                        {
                            if (compressionService.CanCompress(job.FileName))
                            {
                                var sw = System.Diagnostics.Stopwatch.StartNew();
                                await compressionService.CompressAsync(job.BlobId, job.FilePath, job.FileName, options: null);
                                sw.Stop();
                                Meter.CreateHistogram<double>("compression_seconds", unit: "s", description: "Czas kompresji obrazu/tekstu").Record(sw.Elapsed.TotalSeconds);
                                // Można wysłać notyfikację o dostępnych wariantach, jeśli wymagane
                            }
                            // Dodatkowo: dla obrazów można wygenerować miniaturki, ale w API robimy to inline
                            break;
                        }
                    case ProcessingJobType.VideoTranscoding:
                        {
                            // Bitrate'y z konfiguracji
                            int[] bitrates = config.GetSection("Compression:VideoBitratesKbps").Get<int[]>() ?? new[] { 800, 1500, 3000 };
                            var options = new CompressionOptions
                            {
                                PreferredType = CompressionType.VideoOptimization,
                                VideoBitrates = bitrates
                            };
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            await compressionService.CompressAsync(job.BlobId, job.FilePath, job.FileName, options);
                            sw.Stop();
                            Meter.CreateHistogram<double>("video_transcode_seconds", unit: "s", description: "Czas transkodowania wideo").Record(sw.Elapsed.TotalSeconds);
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Błąd przetwarzania joba w tle");
            }
        }
        _logger.LogInformation("BackgroundProcessingWorker stopping");
    }
}


