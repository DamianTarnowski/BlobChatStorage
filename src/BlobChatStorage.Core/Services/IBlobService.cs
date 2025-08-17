using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public interface IBlobService
{
    Task<BlobInfo> UploadAsync(string fileName, Stream fileStream, string chatId);
    Task<Stream?> DownloadAsync(string blobId);
    Task<BlobInfo?> GetBlobInfoAsync(string blobId);
    Task<IEnumerable<BlobInfo>> GetBlobsAsync(string chatId);
    Task<bool> DeleteAsync(string blobId);
    Task<bool> SoftDeleteAsync(string blobId, DateTime? hideAt = null);
    Task<bool> RestoreAsync(string blobId);
    Task<int> CleanupExpiredAsync();
    Task<bool> SetExpiryAsync(string blobId, DateTime? expiresAt);
}