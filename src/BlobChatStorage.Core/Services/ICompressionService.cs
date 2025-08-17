using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public interface ICompressionService
{
    /// <summary>
    /// Kompresuje plik jeśli to możliwe, zwraca informacje o kompresji
    /// </summary>
    Task<CompressionInfo?> CompressAsync(string blobId, string filePath, string fileName, CompressionOptions? options = null);
    
    /// <summary>
    /// Pobiera informacje o kompresji dla bloba
    /// </summary>
    Task<CompressionInfo?> GetCompressionInfoAsync(string blobId);
    
    /// <summary>
    /// Pobiera wszystkie kompresje dla bloba (może być kilka - np. różne jakości wideo)
    /// </summary>
    Task<IEnumerable<CompressionInfo>> GetCompressionInfosAsync(string blobId);
    
    /// <summary>
    /// Usuwa skompresowane pliki dla bloba
    /// </summary>
    Task DeleteCompressedFilesAsync(string blobId);
    
    /// <summary>
    /// Sprawdza czy plik można skompresować
    /// </summary>
    bool CanCompress(string fileName);
    
    /// <summary>
    /// Pobiera statystyki kompresji (oszczędności storage)
    /// </summary>
    Task<CompressionStats> GetCompressionStatsAsync();
}

public class CompressionStats
{
    public long TotalOriginalSize { get; set; }
    public long TotalCompressedSize { get; set; }
    public long SpaceSaved => TotalOriginalSize - TotalCompressedSize;
    public double AverageCompressionRatio { get; set; }
    public int TotalFilesCompressed { get; set; }
    public Dictionary<CompressionType, int> CompressionTypeStats { get; set; } = new();
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}