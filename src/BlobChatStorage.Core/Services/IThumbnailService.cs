using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public sealed record ThumbnailRead(Stream Stream, string ContentType);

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

    // Keep existing third-party implementations source compatible.
    async Task<ThumbnailRead?> OpenThumbnailAsync(string blobId, ThumbnailSize size)
    {
        var info = (await GetThumbnailInfosAsync(blobId)).FirstOrDefault(t => t.Size == size);
        if (info is null || await GetThumbnailAsync(blobId, size) is not { } stream) return null;
        return new ThumbnailRead(stream, info.ContentType);
    }
    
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