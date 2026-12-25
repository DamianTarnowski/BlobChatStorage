using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using Microsoft.EntityFrameworkCore;
using ImageMagick;
using System.Diagnostics;
using System.IO.Compression;

namespace BlobChatStorage.Core.Services;

public class CompressionService : ICompressionService
{
    private readonly BlobDbContext _context;
    private readonly string _compressionPath;
    private readonly string _locksPath;

    public CompressionService(BlobDbContext context, string storagePath)
    {
        _context = context;
        _compressionPath = Path.Combine(storagePath, "compressed");
        _locksPath = Path.Combine(storagePath, ".locks", "variants");

        // Ensure compression directory exists
        if (!Directory.Exists(_compressionPath))
            Directory.CreateDirectory(_compressionPath);
    }

    public async Task<CompressionInfo?> CompressAsync(string blobId, string filePath, string fileName, CompressionOptions? options = null)
    {
        if (!CanCompress(fileName)) return null;
        options ??= new CompressionOptions();
        var type = options.PreferredType == CompressionType.None
            ? fileName.GetRecommendedCompressionType() : options.PreferredType;
        var source = new FileInfo(filePath);
        var originalSize = source.Exists ? source.Length : 0;
        var extension = type.GetCompressedExtension(Path.GetExtension(fileName));
        var directory = Path.Combine(_compressionPath, blobId);
        CompressionInfo Result(CompressionStatus status, string? reason = null) => new()
        {
            Id = Guid.NewGuid().ToString(),
            BlobId = blobId,
            OriginalFormat = Path.GetExtension(fileName),
            OriginalSize = originalSize,
            CompressedFormat = extension,
            CompressionType = type,
            ProcessorUsed = GetProcessorName(type),
            Quality = Math.Clamp(options.Quality, 1, 100),
            ErrorMessage = reason,
            Status = status
        };

        if (!source.Exists) return Result(CompressionStatus.Failed, "Nie odnaleziono pliku.");
        if (originalSize > options.MaxFileSize)
            return Result(CompressionStatus.Skipped, "Plik przekracza limit rozmiaru dla tego wariantu.");
        if (type == CompressionType.DocumentOptimization)
            return Result(CompressionStatus.Skipped, "Optymalizacja dokumentów nie jest dostępna.");

        int[] rates = type == CompressionType.VideoOptimization
            ? [.. (options.VideoBitrates is { Length: > 0 } ? options.VideoBitrates : [1500]).Distinct().Order()]
            : [0];
        if (type == CompressionType.VideoOptimization && rates.Any(rate => rate < 1 || rate > int.MaxValue / 2))
            return Result(CompressionStatus.Failed, "Nieprawidłowa przepływność wideo.");

        using var lease = await StorageWrites<CompressionService>.EnterStoreAsync(_locksPath, blobId, default);
        List<CompressionInfo> produced = [];
        try
        {
            Directory.CreateDirectory(directory);
            // One encoder at a time. EF receives a single batch of actual
            // files, with no synthetic aggregate pointing at an empty path.
            foreach (var rate in rates)
            {
                var timer = Stopwatch.StartNew();
                var item = Result(CompressionStatus.Processing);
                item.FilePath = Path.Combine(directory, item.Id + extension);
                using var stage = new StagedFile(directory, extension);
                var success = type switch
                {
                    CompressionType.WebP => await CompressToWebPAsync(filePath, stage, options),
                    CompressionType.TextCompression => await CompressTextAsync(filePath, stage),
                    CompressionType.VideoOptimization => await CompressVideoAsync(filePath, stage.Name, rate),
                    _ => false
                };
                if (!success || new FileInfo(stage.Name) is not { Exists: true, Length: > 0 } saved)
                {
                    foreach (var earlier in produced) StagedFile.TryDelete(earlier.FilePath);
                    return Result(CompressionStatus.Failed, "Nie udało się utworzyć wariantu pliku.");
                }

                item.CompressedSize = saved.Length;
                item.ProcessingTime = timer.Elapsed;
                item.Status = CompressionStatus.Completed;
                if (type == CompressionType.VideoOptimization)
                {
                    var size = await VideoTool.DimensionsAsync(stage.Name);
                    if (size is not { } pixels)
                    {
                        foreach (var earlier in produced) StagedFile.TryDelete(earlier.FilePath);
                        return Result(CompressionStatus.Failed, "Nie odczytano wymiarów zakodowanego filmu.");
                    }
                    item.BitrateKbps = rate;
                    item.Width = pixels.Width;
                    item.Height = pixels.Height;
                    item.VariantLabel = $"{pixels.Height}p";
                }
                stage.Publish(item.FilePath);
                produced.Add(item);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            foreach (var earlier in produced) StagedFile.TryDelete(earlier.FilePath);
            return Result(CompressionStatus.Failed, $"Nie utworzono wariantu ({ex.GetType().Name}).");
        }

        _context.Set<CompressionInfo>().AddRange(produced);
        try
        {
            await _context.SaveChangesAsync();
        }
        catch
        {
            foreach (var item in produced) _context.Entry(item).State = EntityState.Detached;
            var ids = produced.Select(item => item.Id).ToArray();
            if (_context.Database.CurrentTransaction is null)
                await StagedFile.DiscardUnreferencedAsync(
                    () => _context.Compressions.AsNoTracking().AnyAsync(row => ids.Contains(row.Id)),
                    produced.Select(item => item.FilePath));
            throw;
        }
        return produced[0];
    }

    private static async Task<bool> CompressToWebPAsync(string path, StagedFile stage, CompressionOptions options)
    {
        await using var input = File.OpenRead(path);
        if (await RasterInput.DetectAsync(input) is not { } format) return false;
        using var frames = new MagickImageCollection();
        if (format is MagickFormat.Gif or MagickFormat.WebP)
        {
            await frames.ReadAsync(input, format);
            if (frames.Count > 0) frames.Coalesce();
        }
        else
        {
            // The first page of a TIFF is the preview, not an animation.
            await frames.ReadAsync(input, new MagickReadSettings { Format = format, FrameCount = 1 });
        }
        if (frames.Count == 0) return false;
        foreach (var frame in frames)
        {
            RasterInput.Prepare(frame, options.RemoveMetadata || !options.PreserveMetadata);
            frame.Quality = (uint)Math.Clamp(options.Quality, 1, 100);
            frame.Settings.SetDefine(MagickFormat.WebP, "lossless", options.WebPLossless);
        }
        await using var output = stage.Create();
        await frames.WriteAsync(output, MagickFormat.WebP);
        return true;
    }

    private static async Task<bool> CompressTextAsync(string inputPath, StagedFile stage)
    {
        await using var input = File.OpenRead(inputPath);
        await using var output = stage.Create();
        await using var gzip = new GZipStream(output, CompressionLevel.Optimal);
        await input.CopyToAsync(gzip);
        return true;
    }

    private static int HeightLimit(int rate) => rate switch
    {
        <= 800 => 480,
        <= 1500 => 720,
        _ => 1080
    };

    private static Task<bool> CompressVideoAsync(string input, string output, int rate) =>
        VideoTool.RunAsync(input, output,
            "-map", "0:a:0?", "-c:v", "libx264", "-preset", "veryfast", "-b:v", $"{rate}k",
            "-maxrate", $"{rate}k", "-bufsize", $"{rate * 2}k",
            "-vf", $"scale=-2:trunc(min(ih\\,{HeightLimit(rate)})/2)*2", "-pix_fmt", "yuv420p",
            "-movflags", "+faststart", "-c:a", "aac", "-b:a", "128k");

    public async Task<CompressionInfo?> GetCompressionInfoAsync(string blobId)
    {
        return await _context.Compressions.AsNoTracking()
            .Where(c => c.BlobId == blobId && c.Status == CompressionStatus.Completed)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<CompressionInfo>> GetCompressionInfosAsync(string blobId)
    {
        return await _context.Compressions.AsNoTracking()
            .Where(c => c.BlobId == blobId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task DeleteCompressedFilesAsync(string blobId)
    {
        using var lease = await StorageWrites<CompressionService>.EnterStoreAsync(_locksPath, blobId, default);
        var compressions = await _context.Set<CompressionInfo>().Where(c => c.BlobId == blobId).ToListAsync();
        if (compressions.Count == 0) return;
        _context.RemoveRange(compressions);
        await _context.SaveChangesAsync();
        if (_context.Database.CurrentTransaction is null)
            foreach (var item in compressions)
                if (!string.IsNullOrEmpty(item.FilePath)) StagedFile.TryDelete(item.FilePath);
    }

    public bool CanCompress(string fileName)
    {
        return fileName.IsCompressible();
    }

    public async Task<CompressionStats> GetCompressionStatsAsync()
    {
        // Count each source once. All of its encoded variants consume space.
        // Aggregate by id and type in SQL, then stream the groups without
        // materializing or tracking every compression record.
        var groups = _context.Compressions.AsNoTracking()
            .Where(c => c.Status == CompressionStatus.Completed)
            .GroupBy(c => new { c.BlobId, c.CompressionType })
            .Select(g => new
            {
                g.Key.BlobId, g.Key.CompressionType,
                Original = g.Max(c => c.OriginalSize),
                Encoded = g.Sum(c => c.CompressedSize)
            })
            .OrderBy(g => g.BlobId);

        var stats = new CompressionStats();
        string? previous = null;
        long source = 0, stored = 0;
        void RecordFile()
        {
            if (previous is null) return;
            stats.TotalFilesCompressed++;
            stats.TotalOriginalSize += source;
            stats.TotalCompressedSize += stored;
            stats.AverageCompressionRatio += source > 0 ? (double)stored / source : 1;
        }

        await foreach (var group in groups.AsAsyncEnumerable())
        {
            if (group.BlobId != previous)
            {
                RecordFile();
                previous = group.BlobId;
                source = stored = 0;
            }
            source = Math.Max(source, group.Original);
            stored += group.Encoded;
            var type = group.CompressionType;
            stats.CompressionTypeStats[type] = stats.CompressionTypeStats.GetValueOrDefault(type) + 1;
        }
        RecordFile();
        if (stats.TotalFilesCompressed > 0) stats.AverageCompressionRatio /= stats.TotalFilesCompressed;
        return stats;
    }

    private static string GetProcessorName(CompressionType compressionType)
    {
        return compressionType switch
        {
            CompressionType.WebP => "Magick.NET",
            CompressionType.VideoOptimization => "FFmpeg",
            CompressionType.DocumentOptimization => "Custom", // Future
            CompressionType.TextCompression => "GZip",
            _ => "None"
        };
    }
}
