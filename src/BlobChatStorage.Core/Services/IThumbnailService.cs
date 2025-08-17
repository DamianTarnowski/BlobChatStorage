using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public interface IThumbnailService
{
    /// <summary>
    /// Generuje miniaturki dla danego pliku
    /// </summary>
    Task<List<ThumbnailInfo>> GenerateThumbnailsAsync(string blobId, string filePath, string fileName);
    
    /// <summary>
    /// Generuje miniaturkę w określonym rozmiarze
    /// </summary>
    Task<ThumbnailInfo?> GenerateThumbnailAsync(string blobId, string filePath, ThumbnailGenerationOptions options);
    
    /// <summary>
    /// Pobiera miniaturkę o określonym rozmiarze
    /// </summary>
    Task<Stream?> GetThumbnailAsync(string blobId, ThumbnailSize size);
    
    /// <summary>
    /// Pobiera informacje o miniaturkach dla danego bloba
    /// </summary>
    Task<List<ThumbnailInfo>> GetThumbnailInfosAsync(string blobId);
    
    /// <summary>
    /// Sprawdza czy plik obsługuje miniaturki
    /// </summary>
    bool SupportsThumbnails(string fileName);
    
    /// <summary>
    /// Usuwa wszystkie miniaturki dla danego bloba
    /// </summary>
    Task<bool> DeleteThumbnailsAsync(string blobId);
}