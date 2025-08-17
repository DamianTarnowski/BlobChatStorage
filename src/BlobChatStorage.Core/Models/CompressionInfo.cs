namespace BlobChatStorage.Core.Models;

public class CompressionInfo
{
    public string Id { get; set; } = string.Empty;
    public string BlobId { get; set; } = string.Empty;
    public string OriginalFormat { get; set; } = string.Empty;
    public string CompressedFormat { get; set; } = string.Empty;
    public long OriginalSize { get; set; }
    public long CompressedSize { get; set; }
    public double CompressionRatio => OriginalSize > 0 ? (double)CompressedSize / OriginalSize : 1.0;
    public CompressionType CompressionType { get; set; }
    public int Quality { get; set; } = 85; // For lossy compression
    public string FilePath { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public CompressionStatus Status { get; set; } = CompressionStatus.Pending;
    public string? ErrorMessage { get; set; }
    
    // Performance metrics
    public TimeSpan ProcessingTime { get; set; }
    public string ProcessorUsed { get; set; } = string.Empty; // "ImageSharp", "FFmpeg", "Custom"

    // Video-specific metadata (for multi-bitrate variants)
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? BitrateKbps { get; set; }
    public string? VariantLabel { get; set; } // e.g., "480p", "720p", "1080p"
}

public enum CompressionType
{
    None = 0,
    WebP = 1,           // Images: JPEG/PNG → WebP
    VideoOptimization = 2, // Video: recompress for web streaming
    DocumentOptimization = 3, // PDF compression, office docs
    TextCompression = 4,   // gzip, deflate for text files
    Custom = 99
}

public enum CompressionStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3,
    Skipped = 4  // File not suitable for compression
}

public class CompressionOptions
{
    public CompressionType PreferredType { get; set; } = CompressionType.None;
    public int Quality { get; set; } = 85; // 1-100, 85 is good balance
    public bool PreserveMetadata { get; set; } = false;
    public long MaxFileSize { get; set; } = 50 * 1024 * 1024; // 50MB limit
    public bool AggressiveCompression { get; set; } = false;
    
    // WebP specific
    public bool WebPLossless { get; set; } = false;
    
    // Video specific  
    public string VideoCodec { get; set; } = "h264";
    public string VideoProfile { get; set; } = "baseline";
    public int[] VideoBitrates { get; set; } = { 500, 1000, 2000 }; // kbps for multiple qualities
    
    // Document specific
    public bool OptimizeImages { get; set; } = true;
    public bool RemoveMetadata { get; set; } = true;
}

public static class CompressionExtensions
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".tiff", ".gif"
    };
    
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".avi", ".mov", ".wmv", ".flv", ".webm", ".mkv"
    };
    
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx"
    };
    
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".json", ".xml", ".csv", ".log", ".md", ".html", ".css", ".js", ".sql"
    };

    public static CompressionType GetRecommendedCompressionType(this string fileName)
    {
        var extension = Path.GetExtension(fileName);
        
        if (ImageExtensions.Contains(extension))
            return CompressionType.WebP;
            
        if (VideoExtensions.Contains(extension))
            return CompressionType.VideoOptimization;
            
        if (DocumentExtensions.Contains(extension))
            return CompressionType.DocumentOptimization;
            
        if (TextExtensions.Contains(extension))
            return CompressionType.TextCompression;
            
        return CompressionType.None;
    }
    
    public static bool IsCompressible(this string fileName)
    {
        return fileName.GetRecommendedCompressionType() != CompressionType.None;
    }
    
    public static string GetCompressedExtension(this CompressionType compressionType, string originalExtension)
    {
        return compressionType switch
        {
            CompressionType.WebP => ".webp",
            CompressionType.VideoOptimization => ".mp4", // Standardize to MP4
            CompressionType.DocumentOptimization => originalExtension, // Keep same extension
            CompressionType.TextCompression => ".gz",
            _ => originalExtension
        };
    }
}