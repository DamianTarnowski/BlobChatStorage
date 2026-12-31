using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using Kadr;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.IO.Compression;

namespace BlobChatStorage.Core.Services;

public class CompressionService : ICompressionService
{
    private readonly BlobDbContext _context;
    private readonly string _compressionPath;

    public CompressionService(BlobDbContext context, string storagePath)
    {
        _context = context;
        _compressionPath = Path.Combine(storagePath, "compressed");
        
        // Ensure compression directory exists
        if (!Directory.Exists(_compressionPath))
            Directory.CreateDirectory(_compressionPath);
    }

    public async Task<CompressionInfo?> CompressAsync(string blobId, string filePath, string fileName, CompressionOptions? options = null)
    {
        options ??= new CompressionOptions();
        
        if (!CanCompress(fileName))
            return null;

        var compressionType = options.PreferredType != CompressionType.None 
            ? options.PreferredType 
            : fileName.GetRecommendedCompressionType();

        var compressionInfo = new CompressionInfo
        {
            Id = Guid.NewGuid().ToString(),
            BlobId = blobId,
            OriginalFormat = Path.GetExtension(fileName),
            CompressionType = compressionType,
            Quality = options.Quality,
            ProcessorUsed = GetProcessorName(compressionType),
            Status = CompressionStatus.Processing
        };

        var stopwatch = Stopwatch.StartNew();
        
        try
        {
            // Get original file size
            var originalFileInfo = new FileInfo(filePath);
            compressionInfo.OriginalSize = originalFileInfo.Length;

            // Skip if file is too large
            if (compressionInfo.OriginalSize > options.MaxFileSize)
            {
                compressionInfo.Status = CompressionStatus.Skipped;
                compressionInfo.ErrorMessage = $"File too large: {compressionInfo.OriginalSize} bytes > {options.MaxFileSize} bytes";
                return compressionInfo;
            }

            // Create compressed file path
            var compressedExtension = compressionType.GetCompressedExtension(Path.GetExtension(fileName));
            var compressedFileName = $"{Path.GetFileNameWithoutExtension(fileName)}_compressed{compressedExtension}";
            compressionInfo.FilePath = Path.Combine(_compressionPath, blobId, compressedFileName);
            
            // Ensure directory exists
            var compressedDir = Path.GetDirectoryName(compressionInfo.FilePath)!;
            if (!Directory.Exists(compressedDir))
                Directory.CreateDirectory(compressedDir);

            // Perform compression based on type
            bool success;
            string? error = null;
            if (compressionType == CompressionType.VideoOptimization && options.VideoBitrates?.Length > 1)
            {
                // Multi-bitrate: wygeneruj kilka wariantów i zapisz każdy jako osobny CompressionInfo
                success = await CompressVideoMultiAsync(blobId, filePath, fileName, options);
                // Główny obiekt traktuemy jako Completed bez konkretnego pliku (agregat)
                compressionInfo.Status = success ? CompressionStatus.Completed : CompressionStatus.Failed;
                compressionInfo.FilePath = string.Empty;
                compressionInfo.CompressedFormat = ".mp4";
            }
            else
            {
                success = compressionType switch
                {
                    CompressionType.WebP => (error = await CompressToWebPAsync(filePath, compressionInfo.FilePath, options)) is null,
                    CompressionType.TextCompression => await CompressTextAsync(filePath, compressionInfo.FilePath),
                    CompressionType.VideoOptimization => await CompressVideoAsync(filePath, compressionInfo.FilePath, options),
                    CompressionType.DocumentOptimization => await CompressDocumentAsync(filePath, compressionInfo.FilePath, options),
                    _ => false
                };
            }

            if (success && File.Exists(compressionInfo.FilePath))
            {
                var compressedFileInfo = new FileInfo(compressionInfo.FilePath);
                compressionInfo.CompressedSize = compressedFileInfo.Length;
                compressionInfo.CompressedFormat = Path.GetExtension(compressionInfo.FilePath);
                compressionInfo.Status = CompressionStatus.Completed;
            }
            else
            {
                compressionInfo.Status = CompressionStatus.Failed;
                if (error != null)
                    Console.WriteLine($"WebP compression error: {filePath}: {error}");
                compressionInfo.ErrorMessage = error ?? "Compression failed - no output file generated";
            }
        }
        catch (Exception ex)
        {
            compressionInfo.Status = CompressionStatus.Failed;
            compressionInfo.ErrorMessage = ex.Message;
            
            // Clean up failed compression file
            if (File.Exists(compressionInfo.FilePath))
            {
                try { File.Delete(compressionInfo.FilePath); } catch { }
            }
        }
        finally
        {
            stopwatch.Stop();
            compressionInfo.ProcessingTime = stopwatch.Elapsed;
        }

        // Only save to database if compression was successful or skipped (not failed)
        if (compressionInfo.Status != CompressionStatus.Failed)
        {
            _context.Set<CompressionInfo>().Add(compressionInfo);
            await _context.SaveChangesAsync();
        }

        return compressionInfo;
    }

    private async Task<bool> CompressVideoMultiAsync(string blobId, string inputPath, string fileName, CompressionOptions options)
    {
        try
        {
            var outputBase = Path.Combine(_compressionPath, blobId);
            Directory.CreateDirectory(outputBase);

            var tasks = new List<Task<bool>>();
            foreach (var bitrate in options.VideoBitrates.OrderBy(b => b))
            {
                var label = bitrate switch
                {
                    <= 800 => "480p",
                    <= 1500 => "720p",
                    _ => "1080p"
                };

                var variantName = $"{Path.GetFileNameWithoutExtension(fileName)}_{label}_{bitrate}k.mp4";
                var variantPath = Path.Combine(outputBase, variantName);

                tasks.Add(Task.Run(async () =>
                {
                    var singleOptions = new CompressionOptions
                    {
                        PreferredType = options.PreferredType,
                        Quality = options.Quality,
                        PreserveMetadata = options.PreserveMetadata,
                        MaxFileSize = options.MaxFileSize,
                        AggressiveCompression = options.AggressiveCompression,
                        WebPLossless = options.WebPLossless,
                        VideoCodec = options.VideoCodec,
                        VideoProfile = options.VideoProfile,
                        VideoBitrates = new[] { bitrate },
                        OptimizeImages = options.OptimizeImages,
                        RemoveMetadata = options.RemoveMetadata
                    };

                    var ok = await CompressVideoAsync(inputPath, variantPath, singleOptions);
                    if (ok)
                    {
                        var fi = new FileInfo(variantPath);
                        var info = new CompressionInfo
                        {
                            Id = Guid.NewGuid().ToString(),
                            BlobId = blobId,
                            OriginalFormat = Path.GetExtension(fileName),
                            CompressedFormat = ".mp4",
                            CompressionType = CompressionType.VideoOptimization,
                            Status = CompressionStatus.Completed,
                            FilePath = variantPath,
                            OriginalSize = new FileInfo(inputPath).Length,
                            CompressedSize = fi.Length,
                            ProcessorUsed = "FFmpeg",
                            BitrateKbps = bitrate,
                            VariantLabel = label
                        };
                        _context.Set<CompressionInfo>().Add(info);
                        await _context.SaveChangesAsync();
                    }
                    return ok;
                }));
            }

            var results = await Task.WhenAll(tasks);
            return results.Any() && results.All(r => r);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Multi-bitrate compression error: {ex.Message}");
            return false;
        }
    }

    /// <summary>Null, gdy plik powstał, a w przeciwnym razie powód, dla którego go nie ma.</summary>
    private static async Task<string?> CompressToWebPAsync(string inputPath, string outputPath, CompressionOptions options)
    {
        try
        {
            await using var input = File.OpenRead(inputPath);
            var request = new PhotoRequest
            {
                Quality = options.Quality,
                Output = options.WebPLossless ? PhotoOutput.WebPLossless : PhotoOutput.WebP,
                KeepAnimation = true // skompresowany plik zastępuje cały oryginał
            };

            switch (await Photo.ProcessAsync(input, request, PhotoSettings.Limits))
            {
                // Animacja GIF i WebP zostaje animacją. Z ruchomego PNG i AVIF Kadr bierze tylko pierwszą klatkę, więc takiego pliku nie zastępujemy.
                case PhotoResult.Done { Frames: 1, Source.Format: PhotoFormat.Png or PhotoFormat.Avif }
                    when Photo.Inspect(await File.ReadAllBytesAsync(inputPath)) is { IsAnimated: true }:
                    return "Animated PNG and AVIF images are not compressed, because only the first frame would be left";
                case PhotoResult.Done photo:
                    await File.WriteAllBytesAsync(outputPath, photo.Bytes);
                    return null;
                case PhotoResult.Rejected rejected:
                    return $"{rejected.Reason}: {rejected.Message}";
                default:
                    return "Unknown result";
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private async Task<bool> CompressTextAsync(string inputPath, string outputPath)
    {
        try
        {
            using var inputStream = File.OpenRead(inputPath);
            using var outputStream = File.Create(outputPath);
            using var gzipStream = new GZipStream(outputStream, CompressionLevel.Optimal);
            
            await inputStream.CopyToAsync(gzipStream);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Text compression error: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> CompressVideoAsync(string inputPath, string outputPath, CompressionOptions options)
    {
        try
        {
            // FFmpeg musi być dostępny w PATH
            var ffmpegPath = "ffmpeg"; // Załóż dostępność w systemie
            var outputDir = Path.GetDirectoryName(outputPath)!;
            if (!Directory.Exists(outputDir)) Directory.CreateDirectory(outputDir);

            // Ustal rozszerzenie wyjściowe na .mp4
            if (!outputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                outputPath = Path.ChangeExtension(outputPath, ".mp4");
            }

            var qualityBitrateKbps = options.VideoBitrates?.OrderBy(b => b).FirstOrDefault() ?? 1500;

            // Komenda: transkoduj do h264/aac, stały bitrate, fast preset
            var args = $"-y -i \"{inputPath}\" -c:v libx264 -preset veryfast -b:v {qualityBitrateKbps}k -maxrate {qualityBitrateKbps}k -bufsize {qualityBitrateKbps * 2}k -movflags +faststart -c:a aac -b:a 128k \"{outputPath}\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            // Opcjonalnie: czytaj logi, żeby uniknąć deadlocka przy dużym output
            var stdErrTask = process.StandardError.ReadToEndAsync();
            var stdOutTask = process.StandardOutput.ReadToEndAsync();
            await Task.WhenAll(stdErrTask, stdOutTask);
            await process.WaitForExitAsync();

            if (process.ExitCode != 0)
            {
                Console.WriteLine($"FFmpeg failed (code {process.ExitCode}). Error: {stdErrTask.Result}");
                return false;
            }

            return File.Exists(outputPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Video compression error: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> CompressDocumentAsync(string inputPath, string outputPath, CompressionOptions options)
    {
        // Placeholder for document compression
        // W przyszłości: PDF compression, office document optimization
        Console.WriteLine($"Document compression not yet implemented for {inputPath}");
        await Task.Delay(1); // Suppress async warning
        return false;
    }

    public async Task<CompressionInfo?> GetCompressionInfoAsync(string blobId)
    {
        return await _context.Set<CompressionInfo>()
            .Where(c => c.BlobId == blobId && c.Status == CompressionStatus.Completed)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<CompressionInfo>> GetCompressionInfosAsync(string blobId)
    {
        return await _context.Set<CompressionInfo>()
            .Where(c => c.BlobId == blobId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task DeleteCompressedFilesAsync(string blobId)
    {
        var compressions = await _context.Set<CompressionInfo>()
            .Where(c => c.BlobId == blobId)
            .ToListAsync();

        foreach (var compression in compressions)
        {
            try
            {
                if (File.Exists(compression.FilePath))
                    File.Delete(compression.FilePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error deleting compressed file {compression.FilePath}: {ex.Message}");
            }
        }

        _context.Set<CompressionInfo>().RemoveRange(compressions);
        await _context.SaveChangesAsync();
    }

    public bool CanCompress(string fileName)
    {
        return fileName.IsCompressible();
    }

    public async Task<CompressionStats> GetCompressionStatsAsync()
    {
        var compressions = await _context.Set<CompressionInfo>()
            .Where(c => c.Status == CompressionStatus.Completed)
            .ToListAsync();

        if (!compressions.Any())
        {
            return new CompressionStats();
        }

        return new CompressionStats
        {
            TotalOriginalSize = compressions.Sum(c => c.OriginalSize),
            TotalCompressedSize = compressions.Sum(c => c.CompressedSize),
            AverageCompressionRatio = compressions.Average(c => c.CompressionRatio),
            TotalFilesCompressed = compressions.Count,
            CompressionTypeStats = compressions
                .GroupBy(c => c.CompressionType)
                .ToDictionary(g => g.Key, g => g.Count())
        };
    }

    private static string GetProcessorName(CompressionType compressionType)
    {
        return compressionType switch
        {
            CompressionType.WebP => "Kadr",
            CompressionType.VideoOptimization => "FFmpeg", // Future
            CompressionType.DocumentOptimization => "Custom", // Future
            CompressionType.TextCompression => "GZip",
            _ => "None"
        };
    }
}