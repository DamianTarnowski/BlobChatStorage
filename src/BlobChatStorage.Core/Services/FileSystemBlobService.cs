using BlobChatStorage.Core.Models;
using System.Text.Json;

namespace BlobChatStorage.Core.Services;

public class FileSystemBlobService : IBlobService
{
    private readonly string _storagePath;
    private readonly string _metadataPath;

    public FileSystemBlobService(string storagePath)
    {
        _storagePath = storagePath;
        _metadataPath = Path.Combine(_storagePath, "metadata.json");
        Directory.CreateDirectory(_storagePath);
    }

    public async Task<BlobInfo> UploadAsync(string fileName, Stream fileStream, string chatId)
    {
        var blobId = Guid.NewGuid().ToString();
        var blob = new BlobInfo
        {
            Id = blobId,
            FileName = fileName,
            ChatId = chatId,
            CreatedAt = DateTime.UtcNow,
            Size = fileStream.Length,
            FilePath = GetFilePath(blobId)
        };

        // Zapisz plik
        Directory.CreateDirectory(Path.GetDirectoryName(blob.FilePath)!);
        using var fileStreamOut = File.Create(blob.FilePath);
        await fileStream.CopyToAsync(fileStreamOut);

        // Zapisz metadane
        await SaveMetadataAsync(blob);

        return blob;
    }

    public async Task<Stream?> DownloadAsync(string blobId)
    {
        var blob = await GetBlobInfoAsync(blobId);
        if (blob == null || blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow) || !File.Exists(blob.FilePath))
            return null;

        return File.OpenRead(blob.FilePath);
    }

    public async Task<BlobInfo?> GetBlobInfoAsync(string blobId)
    {
        var blobs = await LoadMetadataAsync();
        return blobs.FirstOrDefault(b => b.Id == blobId);
    }

    public async Task<IEnumerable<BlobInfo>> GetBlobsAsync(string chatId)
    {
        var blobs = await LoadMetadataAsync();
        return blobs
            .Where(b => (string.IsNullOrEmpty(chatId) || b.ChatId == chatId)
                && (!b.IsDeleted || (b.DeletedAt != null && b.DeletedAt > DateTime.UtcNow))
                && (b.ExpiresAt == null || b.ExpiresAt > DateTime.UtcNow))
            .OrderByDescending(b => b.CreatedAt)
            .ToList();
    }

    public async Task<bool> DeleteAsync(string blobId)
    {
        var blob = await GetBlobInfoAsync(blobId);
        if (blob == null) return false;

        // Usuń plik
        if (File.Exists(blob.FilePath))
            File.Delete(blob.FilePath);

        // Usuń z metadanych
        var blobs = await LoadMetadataAsync();
        var updatedBlobs = blobs.Where(b => b.Id != blobId).ToList();
        await SaveMetadataAsync(updatedBlobs);

        return true;
    }

    public async Task<bool> SoftDeleteAsync(string blobId, DateTime? hideAt = null)
    {
        var blobs = await LoadMetadataAsync();
        var blob = blobs.FirstOrDefault(b => b.Id == blobId);
        if (blob == null) return false;
        if (!blob.IsDeleted)
        {
            blob.IsDeleted = true;
            blob.DeletedAt = hideAt ?? DateTime.UtcNow;
            await SaveMetadataAsync(blobs);
        }
        return true;
    }

    public async Task<bool> RestoreAsync(string blobId)
    {
        var blobs = await LoadMetadataAsync();
        var blob = blobs.FirstOrDefault(b => b.Id == blobId);
        if (blob == null) return false;
        if (blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow))
        {
            blob.IsDeleted = false;
            blob.DeletedAt = null;
            blob.ExpiresAt = null;
            await SaveMetadataAsync(blobs);
        }
        return true;
    }

    public async Task<int> CleanupExpiredAsync()
    {
        var blobs = await LoadMetadataAsync();
        var now = DateTime.UtcNow;
        var toRemove = blobs.Where(b => (b.ExpiresAt != null && b.ExpiresAt <= now) || (b.IsDeleted && b.DeletedAt != null && b.DeletedAt <= now.AddDays(-7)))
                            .ToList();
        foreach (var blob in toRemove)
        {
            try
            {
                if (File.Exists(blob.FilePath)) File.Delete(blob.FilePath);
            }
            catch { }
            blobs.Remove(blob);
        }
        await SaveMetadataAsync(blobs);
        return toRemove.Count;
    }

    public async Task<bool> SetExpiryAsync(string blobId, DateTime? expiresAt)
    {
        var blobs = await LoadMetadataAsync();
        var blob = blobs.FirstOrDefault(b => b.Id == blobId);
        if (blob == null) return false;
        blob.ExpiresAt = expiresAt;
        await SaveMetadataAsync(blobs);
        return true;
    }

    private string GetFilePath(string blobId)
    {
        var now = DateTime.UtcNow;
        return Path.Combine(_storagePath, now.Year.ToString(), 
            now.Month.ToString("00"), now.Day.ToString("00"), blobId);
    }

    private async Task<List<BlobInfo>> LoadMetadataAsync()
    {
        if (!File.Exists(_metadataPath))
            return new List<BlobInfo>();

        var json = await File.ReadAllTextAsync(_metadataPath);
        return JsonSerializer.Deserialize<List<BlobInfo>>(json) ?? new List<BlobInfo>();
    }

    private async Task SaveMetadataAsync(BlobInfo blob)
    {
        var blobs = await LoadMetadataAsync();
        blobs.Add(blob);
        await SaveMetadataAsync(blobs);
    }

    private async Task SaveMetadataAsync(List<BlobInfo> blobs)
    {
        var json = JsonSerializer.Serialize(blobs, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(_metadataPath, json);
    }
}