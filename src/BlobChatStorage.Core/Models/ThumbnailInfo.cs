namespace BlobChatStorage.Core.Models;

public class ThumbnailInfo
{
    public string Id { get; set; } = string.Empty;
    public string BlobId { get; set; } = string.Empty;
    public ThumbnailSize Size { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string ContentType { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public enum ThumbnailSize
{
    Tiny = 64,      // 64px - LQIP do natychmiastowego podglądu
    Small = 150,    // 150px - mały podgląd w liście
    Medium = 400,   // 400px - średni widok w czacie  
    Large = 800     // 800px - duży podgląd przed pobraniem
}

public class ThumbnailGenerationOptions
{
    public ThumbnailSize Size { get; set; } = ThumbnailSize.Medium;
    public int Quality { get; set; } = 85;
    public bool PreserveAspectRatio { get; set; } = true;
    public string OutputFormat { get; set; } = "webp"; // webp, jpeg, png
}

public static class ThumbnailExtensions
{
    public static bool IsImageFile(this string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tiff";
    }

    public static bool IsVideoFile(this string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension is ".mp4" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".mkv";
    }

    public static bool SupportsThumbnails(this string fileName)
    {
        // Obsługuj zarówno obrazy jak i wideo (miniatury dla wideo generujemy przez FFmpeg)
        return fileName.IsImageFile() || fileName.IsVideoFile();
    }
}