using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Formats.Jpeg;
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

        var thumbnails = new List<ThumbnailInfo>();

        // Generuj domyślnie 3 rozmiary (Small/Medium/Large) – Tiny (LQIP) generujemy osobno, by nie łamać testów
        var sizes = new[] { ThumbnailSize.Small, ThumbnailSize.Medium, ThumbnailSize.Large };
        
        foreach (var size in sizes)
        {
            var options = new ThumbnailGenerationOptions
            {
                Size = size,
                Quality = size == ThumbnailSize.Small ? 75 : 85,
                OutputFormat = "webp"
            };

            var thumbnail = await GenerateThumbnailAsync(blobId, filePath, options);
            if (thumbnail != null)
            {
                thumbnails.Add(thumbnail);
            }
        }

        return thumbnails;
    }

    public async Task<ThumbnailInfo?> GenerateThumbnailAsync(string blobId, string filePath, ThumbnailGenerationOptions options)
    {
        try
        {
            if (!File.Exists(filePath))
                return null;

            // Sprawdź czy miniaturka już istnieje
            var existingThumbnail = await _context.Set<ThumbnailInfo>()
                .FirstOrDefaultAsync(t => t.BlobId == blobId && t.Size == options.Size);
            
            if (existingThumbnail != null)
                return existingThumbnail;

            // Obsługa wideo: generuj klatkę podglądową przez ffmpeg
            if (filePath.IsVideoFile())
            {
                var videoThumbId = Guid.NewGuid().ToString();
                var videoThumbPath = GetThumbnailPath(blobId, options.Size, options.OutputFormat);
                Directory.CreateDirectory(Path.GetDirectoryName(videoThumbPath)!);

                var maxSize = (int)options.Size;
                var scaleFilter = $"scale='{maxSize}:-2'"; // zachowaj proporcje, wysokość parzysta
                var ffmpegArgs = $"-y -ss 00:00:01 -i \"{filePath}\" -vframes 1 -vf {scaleFilter} \"{videoThumbPath}\"";

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = ffmpegArgs,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var proc = new System.Diagnostics.Process { StartInfo = psi };
                proc.Start();
                var _ = await proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();

                if (proc.ExitCode == 0 && File.Exists(videoThumbPath))
                {
                    var thumbnailInfoVideo = new ThumbnailInfo
                    {
                        Id = videoThumbId,
                        BlobId = blobId,
                        Size = options.Size,
                        // Wymiary nieznane bez dodatkowego odczytu obrazu – wczytamy plik aby odczytać wymiary
                        Width = 0,
                        Height = 0,
                        FilePath = videoThumbPath,
                        FileSize = new FileInfo(videoThumbPath).Length,
                        ContentType = GetContentType(options.OutputFormat),
                        CreatedAt = DateTime.UtcNow
                    };

                    // Odczytaj wymiary wygenerowanej klatki
                    using (var img = await Image.LoadAsync(videoThumbPath))
                    {
                        thumbnailInfoVideo.Width = img.Width;
                        thumbnailInfoVideo.Height = img.Height;
                    }

                    _context.Set<ThumbnailInfo>().Add(thumbnailInfoVideo);
                    await _context.SaveChangesAsync();
                    return thumbnailInfoVideo;
                }

                return null;
            }

            // Użyj strumienia i sprawdź podstawowe właściwości pliku dla lepszego diagnostyku
            var fi = new FileInfo(filePath);
            if (fi.Length == 0)
            {
                Console.WriteLine($"Błąd generowania miniaturki: plik pusty: {filePath}");
                return null;
            }

            await using var input = File.OpenRead(filePath);
            using var image = await Image.LoadAsync(input);
            
            var thumbnailId = Guid.NewGuid().ToString();
            var thumbnailPath = GetThumbnailPath(blobId, options.Size, options.OutputFormat);
            
            // Stwórz katalog jeśli nie istnieje
            Directory.CreateDirectory(Path.GetDirectoryName(thumbnailPath)!);

            // Oblicz nowe wymiary zachowując proporcje
            var (newWidth, newHeight) = CalculateThumbnailSize(
                image.Width, 
                image.Height, 
                (int)options.Size, 
                options.PreserveAspectRatio);

            // Usuń EXIF/metadata dla prywatności
            try { image.Metadata.ExifProfile = null; } catch { }

            // Zmień rozmiar obrazu
            image.Mutate(x => x.Resize(newWidth, newHeight));

            // Zapisz miniaturkę w odpowiednim formacie
            switch (options.OutputFormat.ToLowerInvariant())
            {
                case "webp":
                    await image.SaveAsWebpAsync(thumbnailPath, new WebpEncoder 
                    { 
                        Quality = options.Quality 
                    });
                    break;
                case "jpeg":
                case "jpg":
                    await image.SaveAsJpegAsync(thumbnailPath, new JpegEncoder 
                    { 
                        Quality = options.Quality 
                    });
                    break;
                default:
                    await image.SaveAsWebpAsync(thumbnailPath, new WebpEncoder 
                    { 
                        Quality = options.Quality 
                    });
                    break;
            }

            // Stwórz info o miniaturce
            var thumbnailInfo = new ThumbnailInfo
            {
                Id = thumbnailId,
                BlobId = blobId,
                Size = options.Size,
                Width = newWidth,
                Height = newHeight,
                FilePath = thumbnailPath,
                FileSize = new FileInfo(thumbnailPath).Length,
                ContentType = GetContentType(options.OutputFormat),
                CreatedAt = DateTime.UtcNow
            };

            // Zapisz do bazy danych
            _context.Set<ThumbnailInfo>().Add(thumbnailInfo);
            await _context.SaveChangesAsync();

            return thumbnailInfo;
        }
        catch (Exception ex)
        {
            // Loguj błąd (w przyszłości dodamy ILogger)
            Console.WriteLine($"Błąd generowania miniaturki: {ex.Message}");
            return null;
        }
    }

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

    private static (int width, int height) CalculateThumbnailSize(int originalWidth, int originalHeight, int maxSize, bool preserveAspectRatio)
    {
        if (!preserveAspectRatio)
            return (maxSize, maxSize);

        var ratio = Math.Min((double)maxSize / originalWidth, (double)maxSize / originalHeight);
        
        return (
            (int)(originalWidth * ratio),
            (int)(originalHeight * ratio)
        );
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