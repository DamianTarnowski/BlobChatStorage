using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Data;

namespace BlobChatStorage.Core.Services;

public class SqliteBlobService : IBlobService
{
    private readonly BlobDbContext _context;
    private readonly string _storagePath;
    private readonly IAtRestEncryptionService? _encryption;

    public SqliteBlobService(BlobDbContext context, string storagePath, IAtRestEncryptionService? encryption = null)
    {
        _context = context;
        _storagePath = storagePath;
        _encryption = encryption;
        Directory.CreateDirectory(_storagePath);
    }

    public async Task<BlobInfo> UploadAsync(string fileName, Stream fileStream, string chatId)
    {
        var blobId = Guid.NewGuid().ToString();
        var extension = Path.GetExtension(fileName);
        var now = DateTime.UtcNow;
        var dir = Path.Combine(_storagePath, now.Year.ToString(), now.Month.ToString("00"), now.Day.ToString("00"));
        var filePath = Path.Combine(dir, string.IsNullOrWhiteSpace(extension) ? blobId : (blobId + extension));

        var blob = new BlobInfo
        {
            Id = blobId,
            FileName = fileName,
            ChatId = chatId,
            CreatedAt = DateTime.UtcNow,
            Size = 0,
            FilePath = filePath,
            ContentType = GetContentType(fileName)
        };

        // Zapisz plik
        Directory.CreateDirectory(Path.GetDirectoryName(blob.FilePath)!);
        if (fileStream.CanSeek)
        {
            try { fileStream.Position = 0; } catch { /* ignore */ }
        }
        // Oblicz hash na plaintext przed ewentualnym szyfrowaniem; jednocześnie zapisz plik (TEE: hash + write)
        using (var fileStreamOut = File.Create(blob.FilePath))
        {
            if (_encryption?.IsEnabled == true)
            {
                // Hashuj plaintext, następnie szyfruj; dla nie-seekowalnego wejścia użyj pliku tymczasowego
                if (fileStream.CanSeek)
                {
                    try { fileStream.Position = 0; } catch { }
                    using (var shaPlain = System.Security.Cryptography.SHA256.Create())
                    {
                        var buf = new byte[64 * 1024];
                        int n;
                        long total = 0;
                        var originalPos = fileStream.Position;
                        while ((n = await fileStream.ReadAsync(buf, 0, buf.Length)) > 0)
                        {
                            shaPlain.TransformBlock(buf, 0, n, null, 0);
                            total += n;
                        }
                        shaPlain.TransformFinalBlock(System.Array.Empty<byte>(), 0, 0);
                        blob.ContentHash = Convert.ToHexString(shaPlain.Hash!);
                        blob.Size = total;
                        try { fileStream.Position = originalPos; } catch { }
                    }
                    await _encryption.EncryptToStreamAsync(fileStream, fileStreamOut);
                }
                else
                {
                    var tmpPath = Path.GetTempFileName();
                    try
                    {
                        // Zapisz wejście do tymczasowego pliku
                        await using (var tmpOut = File.Create(tmpPath))
                        {
                            await fileStream.CopyToAsync(tmpOut);
                        }
                        // Hashuj z pliku
                        using (var shaPlain = System.Security.Cryptography.SHA256.Create())
                        await using (var tmpIn = File.OpenRead(tmpPath))
                        {
                            var buf = new byte[64 * 1024];
                            int n;
                            long total = 0;
                            while ((n = await tmpIn.ReadAsync(buf, 0, buf.Length)) > 0)
                            {
                                shaPlain.TransformBlock(buf, 0, n, null, 0);
                                total += n;
                            }
                            shaPlain.TransformFinalBlock(System.Array.Empty<byte>(), 0, 0);
                            blob.ContentHash = Convert.ToHexString(shaPlain.Hash!);
                            blob.Size = total;
                        }
                        // Szyfruj z pliku tymczasowego do docelowego
                        await using (var tmpIn2 = File.OpenRead(tmpPath))
                        {
                            await _encryption.EncryptToStreamAsync(tmpIn2, fileStreamOut);
                        }
                    }
                    finally
                    {
                        try { File.Delete(tmpPath); } catch { }
                    }
                }
                blob.IsEncrypted = true;
            }
            else
            {
                // Hash + write bez szyfrowania
                using var sha = System.Security.Cryptography.SHA256.Create();
                var buffer = new byte[64 * 1024];
                int read;
                long total = 0;
                while ((read = await fileStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await fileStreamOut.WriteAsync(buffer, 0, read);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    total += read;
                }
                sha.TransformFinalBlock(System.Array.Empty<byte>(), 0, 0);
                blob.ContentHash = Convert.ToHexString(sha.Hash!);
                blob.Size = total;
            }
        }
        // Opcjonalna weryfikacja rozmiaru zapisanego pliku
        try
        {
            var savedLen = new FileInfo(blob.FilePath).Length;
            if (savedLen > 0)
            {
                blob.Size = savedLen;
            }
        }
        catch { /* ignore size fix */ }

        // Hash został policzony na plaintext przy zapisie powyżej

        // Deduplikacja: jeśli istnieje inny blob z tym samym hashem i rozmiarem, wskaż na jego fizyczny plik
        if (!string.IsNullOrEmpty(blob.ContentHash))
        {
            var existing = await _context.Blobs
                .Where(b => b.ContentHash == blob.ContentHash && b.Size == blob.Size && b.Id != blob.Id)
                .OrderByDescending(b => b.CreatedAt)
                .FirstOrDefaultAsync();

            if (existing != null && File.Exists(existing.FilePath))
            {
                try
                {
                    // Usuń świeżo zapisany plik i wykorzystaj istniejący
                    if (File.Exists(blob.FilePath)) File.Delete(blob.FilePath);
                }
                catch { /* ignore */ }

                blob.FilePath = existing.FilePath;
                blob.IsPhysicalOwner = false;
            }
            else
            {
                blob.IsPhysicalOwner = true;
            }
        }

        // Zapisz do bazy danych
        _context.Blobs.Add(blob);
        await _context.SaveChangesAsync();

        return blob;
    }

    public async Task<Stream?> DownloadAsync(string blobId)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null || blob.IsDeleted || (blob.ExpiresAt != null && blob.ExpiresAt <= DateTime.UtcNow) || !File.Exists(blob.FilePath))
            return null;

        var stream = File.OpenRead(blob.FilePath);
        if (blob.IsEncrypted && _encryption?.IsEnabled == true)
        {
            // Zwracamy odszyfrowany strumień (on-the-fly)
            return await _encryption.DecryptToMemoryStreamAsync(stream);
        }
        return stream;
    }

    public async Task<BlobInfo?> GetBlobInfoAsync(string blobId)
    {
        return await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
    }

    public async Task<IEnumerable<BlobInfo>> GetBlobsAsync(string chatId)
    {
        if (string.IsNullOrEmpty(chatId))
        {
            // Wszystkie bloby
            return await _context.Blobs
                .Where(b => (!b.IsDeleted || (b.DeletedAt != null && b.DeletedAt > DateTime.UtcNow))
                            && (b.ExpiresAt == null || b.ExpiresAt > DateTime.UtcNow))
                .OrderByDescending(b => b.CreatedAt)
                .ToListAsync();
        }

        return await _context.Blobs
            .Where(b => b.ChatId == chatId
                        && (!b.IsDeleted || (b.DeletedAt != null && b.DeletedAt > DateTime.UtcNow))
                        && (b.ExpiresAt == null || b.ExpiresAt > DateTime.UtcNow))
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();
    }

    public async Task<bool> DeleteAsync(string blobId)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null) return false;

        // Usuń plik tylko jeśli ten rekord jest właścicielem fizycznego pliku i nie ma innych referencji
        if (blob.IsPhysicalOwner)
        {
            var others = await _context.Blobs
                .Where(b => b.Id != blob.Id && b.FilePath == blob.FilePath)
                .AnyAsync();
            if (!others && File.Exists(blob.FilePath))
            {
                File.Delete(blob.FilePath);
            }
        }

        // Usuń z bazy danych
        _context.Blobs.Remove(blob);
        await _context.SaveChangesAsync();

        return true;
    }

    public async Task<bool> SoftDeleteAsync(string blobId, DateTime? hideAt = null)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null) return false;
        if (blob.IsDeleted) return true;

        blob.IsDeleted = true;
        blob.DeletedAt = hideAt ?? DateTime.UtcNow;
        _context.Blobs.Update(blob);
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RestoreAsync(string blobId)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null) return false;
        if (!blob.IsDeleted && (blob.ExpiresAt == null || blob.ExpiresAt > DateTime.UtcNow)) return true;

        blob.IsDeleted = false;
        blob.DeletedAt = null;
        _context.Blobs.Update(blob);
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<int> CleanupExpiredAsync()
    {
        var now = DateTime.UtcNow;
        var expired = await _context.Blobs
            .Where(b => (b.ExpiresAt != null && b.ExpiresAt <= now) || (b.IsDeleted && b.DeletedAt != null && b.DeletedAt <= now.AddDays(-7)))
            .ToListAsync();

        int count = 0;
        foreach (var blob in expired)
        {
            try
            {
                if (File.Exists(blob.FilePath)) File.Delete(blob.FilePath);
            }
            catch { }
            _context.Blobs.Remove(blob);
            count++;
        }
        await _context.SaveChangesAsync();
        return count;
    }

    public async Task<bool> SetExpiryAsync(string blobId, DateTime? expiresAt)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null) return false;
        blob.ExpiresAt = expiresAt;
        _context.Blobs.Update(blob);
        await _context.SaveChangesAsync();
        return true;
    }

    // Non-interface helper for admin moderation updates
    public async Task<bool> UpdateAsync(BlobInfo blob)
    {
        _context.Blobs.Update(blob);
        await _context.SaveChangesAsync();
        return true;
    }

    // Non-interface helper for admin preview download (ignores soft-delete/expiry, preserves decryption)
    public async Task<Stream?> AdminOpenReadAsync(string blobId)
    {
        var blob = await _context.Blobs.FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null) return null;
        if (!File.Exists(blob.FilePath)) return null;

        var rawStream = File.OpenRead(blob.FilePath);
        if (blob.IsEncrypted && _encryption?.IsEnabled == true)
        {
            return await _encryption.DecryptToMemoryStreamAsync(rawStream);
        }
        return rawStream;
    }

    private string GetFilePath(string blobId)
    {
        var now = DateTime.UtcNow;
        return Path.Combine(_storagePath, now.Year.ToString(), 
            now.Month.ToString("00"), now.Day.ToString("00"), blobId);
    }

    private static string GetContentType(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".json" => "application/json",
            ".zip" => "application/zip",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };
    }
}