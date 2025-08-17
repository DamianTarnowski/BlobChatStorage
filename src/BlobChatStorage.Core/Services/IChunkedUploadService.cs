using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public interface IChunkedUploadService
{
    /// <summary>
    /// Rozpoczyna nową sesję chunked upload
    /// </summary>
    Task<UploadSession> InitiateUploadAsync(string fileName, long totalSize, string chatId, long chunkSize = 4 * 1024 * 1024);
    
    /// <summary>
    /// Przesyła pojedynczy kawałek pliku
    /// </summary>
    Task<ChunkInfo> UploadChunkAsync(string uploadId, int chunkNumber, Stream chunkData, string? checksum = null);
    
    /// <summary>
    /// Finalizuje upload - składa kawałki w jeden plik
    /// </summary>
    Task<BlobInfo> FinalizeUploadAsync(string uploadId);
    
    /// <summary>
    /// Sprawdza status sesji uploadu
    /// </summary>
    Task<UploadSession?> GetUploadStatusAsync(string uploadId);
    Task<UploadSession?> GetUploadStatusByTokenAsync(string uploadToken);
    
    /// <summary>
    /// Anuluje sesję uploadu i usuwa kawałki
    /// </summary>
    Task<bool> CancelUploadAsync(string uploadId);
    Task<bool> BindDeviceAsync(string uploadId, string deviceId);
    
    /// <summary>
    /// Sprawdza które kawałki zostały już przesłane
    /// </summary>
    Task<List<int>> GetUploadedChunksAsync(string uploadId);
    
    /// <summary>
    /// Czyści stare/niepełne sesje uploadu
    /// </summary>
    Task CleanupExpiredUploadsAsync(TimeSpan maxAge);
}