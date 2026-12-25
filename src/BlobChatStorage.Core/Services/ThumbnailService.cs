using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using ImageMagick;
using Microsoft.EntityFrameworkCore;

namespace BlobChatStorage.Core.Services;

public class ThumbnailService : IThumbnailService
{
    private readonly BlobDbContext _context;
    private readonly string _thumbnailsPath;
    private readonly string _locksPath;

    public ThumbnailService(BlobDbContext context, string storagePath)
    {
        _context = context;
        _thumbnailsPath = Path.Combine(storagePath, "thumbnails");
        _locksPath = Path.Combine(storagePath, ".locks", "thumbnails");
        Directory.CreateDirectory(_thumbnailsPath);
    }

    public async Task<List<ThumbnailInfo>> GenerateThumbnailsAsync(string blobId, string filePath, string fileName)
    {
        List<ThumbnailInfo> thumbnails = [];
        if (!SupportsThumbnails(fileName)) return thumbnails;

        foreach (var size in new[] { ThumbnailSize.Small, ThumbnailSize.Medium, ThumbnailSize.Large })
        {
            var thumbnail = await GenerateAsync(blobId, filePath, fileName, new()
            {
                Size = size,
                Quality = size == ThumbnailSize.Small ? 75 : 85
            });
            if (thumbnail is not null) thumbnails.Add(thumbnail);
        }
        return thumbnails;
    }

    public async Task<ThumbnailInfo?> GenerateThumbnailAsync(string blobId, string filePath, ThumbnailGenerationOptions options)
    {
        var name = await _context.Blobs.AsNoTracking().Where(b => b.Id == blobId)
            .Select(b => b.FileName).FirstOrDefaultAsync();
        return await GenerateAsync(blobId, filePath, name ?? filePath, options);
    }

    private async Task<ThumbnailInfo?> GenerateAsync(
        string blobId, string filePath, string name, ThumbnailGenerationOptions options)
    {
        if (!File.Exists(filePath) || !Enum.IsDefined(options.Size)) return null;
        using var lease = await StorageWrites<ThumbnailService>.EnterStoreAsync(_locksPath, blobId, default);
        var format = options.OutputFormat?.Trim().ToLowerInvariant() switch
        {
            "jpg" or "jpeg" => "jpg",
            "png" => "png",
            _ => "webp"
        };
        var quality = Math.Clamp(options.Quality, 1, 100);
        var shape = options.PreserveAspectRatio ? "fit" : "square";
        var variant = $"{(int)options.Size}-{shape}-q{quality}-";
        var current = await _context.Thumbnails.SingleOrDefaultAsync(t => t.BlobId == blobId && t.Size == options.Size);
        if (current is not null)
        {
            await _context.Entry(current).ReloadAsync();
            if (_context.Entry(current).State == EntityState.Detached) current = null;
        }
        if (current is not null && Path.GetFileName(current.FilePath).StartsWith(variant, StringComparison.Ordinal)
            && Path.GetExtension(current.FilePath) == "." + format
            && new FileInfo(current.FilePath) is { Exists: true, Length: > 0 } saved && saved.Length == current.FileSize)
            return current;

        var directory = Path.Combine(_thumbnailsPath, blobId);
        var path = Path.Combine(directory, $"{variant}{Guid.NewGuid():N}.{format}");
        var previous = current?.FilePath;
        using var temporary = new StagedFile(directory, "." + format);
        try
        {
            Directory.CreateDirectory(directory);
            int side = (int)options.Size;
            if (name.IsVideoFile())
            {
                var filter = options.PreserveAspectRatio
                    ? $"scale={side}:{side}:force_original_aspect_ratio=decrease"
                    : $"scale={side}:{side}";
                // Use the same encoder as image uploads so output format, dimensions
                // and quality have the same meaning for images and video frames.
                using var frame = new StagedFile(directory, ".png");
                if (!await VideoTool.RunAsync(filePath, frame.Name, "-frames:v", "1", "-vf", filter,
                    "-f", "image2", "-update", "1") ||
                    !await RenderAsync(frame.Name, temporary, format, side, quality, options.PreserveAspectRatio))
                    return null;
            }
            else if (!await RenderAsync(filePath, temporary, format, side, quality, options.PreserveAspectRatio))
            {
                return null;
            }

            var info = new MagickImageInfo(temporary.Name);
            var thumbnail = new ThumbnailInfo
            {
                Id = current?.Id ?? Guid.NewGuid().ToString(),
                BlobId = blobId,
                Size = options.Size,
                Width = checked((int)info.Width),
                Height = checked((int)info.Height),
                FilePath = path,
                FileSize = new FileInfo(temporary.Name).Length,
                ContentType = format switch { "jpg" => "image/jpeg", "png" => "image/png", _ => "image/webp" },
                CreatedAt = DateTime.UtcNow
            };

            // Readers keep the old complete file until the new row is committed.
            temporary.Publish(path);
            if (current is null) _context.Thumbnails.Add(thumbnail);
            else _context.Entry(current).CurrentValues.SetValues(thumbnail);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch
            {
                _context.Entry(current ?? thumbnail).State = EntityState.Detached;
                if (_context.Database.CurrentTransaction is null)
                    await StagedFile.DiscardUnreferencedAsync(
                        () => _context.Thumbnails.AsNoTracking().AnyAsync(t => t.FilePath == path), path);
                throw;
            }
            if (_context.Database.CurrentTransaction is null && !string.IsNullOrWhiteSpace(previous) &&
                Path.GetRelativePath(directory, previous) == Path.GetFileName(previous))
                StagedFile.TryDelete(previous);
            return current ?? thumbnail;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException
            or DbUpdateException or System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"Nie utworzono miniatury ({ex.GetType().Name}).");
            return null;
        }
    }

    private static async Task<bool> RenderAsync(
        string path, StagedFile temporary, string output, int side, int quality, bool fit)
    {
        await using var input = File.OpenRead(path);
        if (await RasterInput.DetectAsync(input) is not { } format) return false;
        using var frames = new MagickImageCollection();
        await frames.ReadAsync(input, new MagickReadSettings { Format = format, FrameCount = 1 });
        if (frames.Count == 0) return false;
        if (format is MagickFormat.Gif or MagickFormat.WebP) frames.Coalesce();
        var image = frames[0];
        RasterInput.Prepare(image, removeMetadata: true);

        var longest = (double)Math.Max(image.Width, image.Height);
        uint Scale(uint length) => fit
            ? (uint)Math.Clamp((int)Math.Round(side * (length / longest)), 1, side)
            : (uint)side;
        image.Resize(new MagickGeometry(Scale(image.Width), Scale(image.Height)) { IgnoreAspectRatio = true });
        image.ResetPage();
        image.Quality = (uint)quality;
        if (output == "jpg" && image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        var encoder = output switch
        {
            "jpg" => MagickFormat.Jpeg,
            "png" => MagickFormat.Png,
            _ => MagickFormat.WebP
        };
        await using var destination = temporary.Create();
        await image.WriteAsync(destination, encoder);
        return true;
    }

    public async Task<Stream?> GetThumbnailAsync(string blobId, ThumbnailSize size) =>
        (await OpenThumbnailAsync(blobId, size))?.Stream;

    public async Task<ThumbnailRead?> OpenThumbnailAsync(string blobId, ThumbnailSize size)
    {
        using var lease = await StorageWrites<ThumbnailService>.EnterStoreAsync(_locksPath, blobId, default);
        var thumbnail = await _context.Thumbnails.AsNoTracking().SingleOrDefaultAsync(t => t.BlobId == blobId && t.Size == size);
        if (thumbnail is null || !File.Exists(thumbnail.FilePath)) return null;
        var stream = new FileStream(thumbnail.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return new ThumbnailRead(stream, thumbnail.ContentType);
    }

    public Task<List<ThumbnailInfo>> GetThumbnailInfosAsync(string blobId) =>
        _context.Thumbnails.AsNoTracking().Where(t => t.BlobId == blobId).OrderBy(t => t.Size).ToListAsync();

    public bool SupportsThumbnails(string fileName) => fileName.SupportsThumbnails();

    public async Task<bool> DeleteThumbnailsAsync(string blobId)
    {
        using var lease = await StorageWrites<ThumbnailService>.EnterStoreAsync(_locksPath, blobId, default);
        var thumbnails = await _context.Thumbnails.Where(t => t.BlobId == blobId).ToListAsync();
        if (thumbnails.Count == 0) return false;
        _context.Thumbnails.RemoveRange(thumbnails);
        await _context.SaveChangesAsync();
        if (_context.Database.CurrentTransaction is null)
            foreach (var thumbnail in thumbnails) StagedFile.TryDelete(thumbnail.FilePath);
        return true;
    }
}
