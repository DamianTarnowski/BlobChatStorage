using Kadr;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace BlobChatStorage.Core.Services;

public class ThumbnailService : IThumbnailService
{
    private readonly BlobDbContext _context;
    private readonly string _thumbnailsPath;

    public ThumbnailService(BlobDbContext context, string storagePath)
    {
        _context = context;
        _thumbnailsPath = Path.Combine(storagePath, "thumbnails");
        Directory.CreateDirectory(_thumbnailsPath);
    }

    public async Task<List<ThumbnailInfo>> GenerateThumbnailsAsync(string blobId, string filePath, string fileName)
    {
        if (!SupportsThumbnails(fileName))
            return new List<ThumbnailInfo>();

        // Generuj domyślnie 3 rozmiary (Small/Medium/Large) – Tiny (LQIP) generujemy osobno, by nie łamać testów
        ThumbnailSize[] sizes = [ThumbnailSize.Small, ThumbnailSize.Medium, ThumbnailSize.Large];

        return await GenerateAsync(blobId, filePath, [.. sizes.Select(size => new ThumbnailGenerationOptions
        {
            Size = size,
            Quality = size == ThumbnailSize.Small ? 75 : 85,
            OutputFormat = "webp"
        })]);
    }

    public async Task<ThumbnailInfo?> GenerateThumbnailAsync(string blobId, string filePath, ThumbnailGenerationOptions options)
    {
        return (await GenerateAsync(blobId, filePath, [options])).FirstOrDefault();
    }

    /// <summary>Miniatury w kolejności <paramref name="options"/>. Rozmiary, których nie da się zrobić, są pominięte, a powód jest w logu.</summary>
    private async Task<List<ThumbnailInfo>> GenerateAsync(string blobId, string filePath, ThumbnailGenerationOptions[] options)
    {
        var thumbnails = new List<ThumbnailInfo>();
        try
        {
            if (!File.Exists(filePath))
                return thumbnails;

            // Miniatur, które już istnieją, nie liczymy drugi raz
            var sizes = options.Select(o => o.Size).ToArray();
            thumbnails = await _context.Set<ThumbnailInfo>()
                .Where(t => t.BlobId == blobId && sizes.Contains(t.Size))
                .ToListAsync();
            var missing = options.Where(o => thumbnails.All(t => t.Size != o.Size)).ToArray();

            if (missing.Length > 0)
            {
                Directory.CreateDirectory(Path.Combine(_thumbnailsPath, blobId));

                var created = filePath.IsVideoFile()
                    ? await CreateFromVideoAsync(blobId, filePath, missing)
                    : await CreateFromImageAsync(blobId, filePath, missing);

                _context.Set<ThumbnailInfo>().AddRange(created);
                await _context.SaveChangesAsync();
                thumbnails.AddRange(created);
            }
        }
        catch (Exception ex)
        {
            // Loguj błąd (w przyszłości dodamy ILogger)
            Console.WriteLine($"Błąd generowania miniaturki: {ex.Message}");
        }

        return [.. thumbnails.OrderBy(t => Array.FindIndex(options, o => o.Size == t.Size))];
    }

    /// <summary>Wszystkie rozmiary z jednego odczytu pliku. Kadr obraca według EXIF i usuwa metadane.</summary>
    private async Task<List<ThumbnailInfo>> CreateFromImageAsync(string blobId, string filePath, ThumbnailGenerationOptions[] options)
    {
        await using var input = File.OpenRead(filePath);
        var results = await Photo.ProcessManyAsync(input, options.Select(ToRequest), PhotoSettings.ThumbnailLimits);

        var created = new List<ThumbnailInfo>();
        foreach (var (option, result) in options.Zip(results))
        {
            if (result is PhotoResult.Done photo)
            {
                var path = GetThumbnailPath(blobId, option.Size, option.OutputFormat);
                await File.WriteAllBytesAsync(path, photo.Bytes);
                created.Add(CreateInfo(blobId, option, path, photo.Width, photo.Height));
            }
            else if (result is PhotoResult.Rejected rejected)
            {
                Console.WriteLine($"Nie da się zrobić miniaturki {option.Size} z {filePath}: {rejected.Reason}: {rejected.Message}");
            }
        }

        return created;
    }

    private static PhotoRequest ToRequest(ThumbnailGenerationOptions options)
    {
        var output = options.OutputFormat.ToLowerInvariant() switch
        {
            "jpeg" or "jpg" => PhotoOutput.Jpeg,
            "png" => PhotoOutput.Png,
            _ => PhotoOutput.WebP
        };
        return new()
        {
            Width = (int)options.Size,
            Height = (int)options.Size,
            // Bez zachowania proporcji wychodzi przycięty kwadrat: Kadr nie rozciąga obrazów
            Fit = options.PreserveAspectRatio ? PhotoFit.Inside : PhotoFit.Cover,
            Quality = options.Quality,
            Output = output,
            // Animowany GIF ma animowaną miniaturkę. Umie to tylko WebP, w innych formatach zostaje pierwsza klatka.
            KeepAnimation = output == PhotoOutput.WebP
        };
    }

    /// <summary>Klatka podglądowa filmu w każdym rozmiarze, przez ffmpeg.</summary>
    private async Task<List<ThumbnailInfo>> CreateFromVideoAsync(string blobId, string filePath, ThumbnailGenerationOptions[] options)
    {
        var created = new List<ThumbnailInfo>();
        foreach (var option in options)
        {
            var path = GetThumbnailPath(blobId, option.Size, option.OutputFormat);
            var scaleFilter = $"scale='{(int)option.Size}:-2'"; // zachowaj proporcje, wysokość parzysta

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "ffmpeg",
                Arguments = $"-y -ss 00:00:01 -i \"{filePath}\" -vframes 1 -vf {scaleFilter} \"{path}\"",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = new System.Diagnostics.Process { StartInfo = psi };
            proc.Start();
            await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            if (proc.ExitCode != 0 || !File.Exists(path))
                continue;

            if (Photo.Inspect(await File.ReadAllBytesAsync(path)) is { } frame)
                created.Add(CreateInfo(blobId, option, path, frame.Width, frame.Height));
            else
                Console.WriteLine($"Błąd generowania miniaturki: nie da się odczytać klatki filmu {path}");
        }

        return created;
    }

    private static ThumbnailInfo CreateInfo(string blobId, ThumbnailGenerationOptions options, string path, int width, int height) => new()
    {
        Id = Guid.NewGuid().ToString(),
        BlobId = blobId,
        Size = options.Size,
        Width = width,
        Height = height,
        FilePath = path,
        FileSize = new FileInfo(path).Length,
        ContentType = GetContentType(options.OutputFormat),
        CreatedAt = DateTime.UtcNow
    };

    public async Task<Stream?> GetThumbnailAsync(string blobId, ThumbnailSize size)
    {
        var thumbnail = await _context.Set<ThumbnailInfo>()
            .FirstOrDefaultAsync(t => t.BlobId == blobId && t.Size == size);

        if (thumbnail == null || !File.Exists(thumbnail.FilePath))
            return null;

        return File.OpenRead(thumbnail.FilePath);
    }

    public async Task<List<ThumbnailInfo>> GetThumbnailInfosAsync(string blobId)
    {
        return await _context.Set<ThumbnailInfo>()
            .Where(t => t.BlobId == blobId)
            .OrderBy(t => t.Size)
            .ToListAsync();
    }

    public bool SupportsThumbnails(string fileName)
    {
        return fileName.SupportsThumbnails();
    }

    public async Task<bool> DeleteThumbnailsAsync(string blobId)
    {
        var thumbnails = await _context.Set<ThumbnailInfo>()
            .Where(t => t.BlobId == blobId)
            .ToListAsync();

        if (!thumbnails.Any())
            return false;

        // Usuń pliki z dysku
        foreach (var thumbnail in thumbnails)
        {
            if (File.Exists(thumbnail.FilePath))
                File.Delete(thumbnail.FilePath);
        }

        // Usuń z bazy danych
        _context.Set<ThumbnailInfo>().RemoveRange(thumbnails);
        await _context.SaveChangesAsync();

        return true;
    }

    private string GetThumbnailPath(string blobId, ThumbnailSize size, string format)
    {
        return Path.Combine(_thumbnailsPath, blobId, $"{size.ToString().ToLowerInvariant()}.{format}");
    }

    private static string GetContentType(string format)
    {
        return format.ToLowerInvariant() switch
        {
            "webp" => "image/webp",
            "jpeg" or "jpg" => "image/jpeg",
            "png" => "image/png",
            _ => "image/webp"
        };
    }
}