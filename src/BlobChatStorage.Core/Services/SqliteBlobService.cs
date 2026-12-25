using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Data;

namespace BlobChatStorage.Core.Services;

public class SqliteBlobService : IBlobService
{
    private readonly BlobDbContext _context;
    private readonly string _storagePath;
    private readonly IAtRestEncryptionService? _encryption;

    private readonly IBlobProcessingJournal? _journal;
    private readonly TimeSpan _grace;
    private readonly TimeProvider _clock;
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public SqliteBlobService(BlobDbContext context, string storagePath, IAtRestEncryptionService? encryption = null,
        TimeSpan? softDeleteGracePeriod = null, TimeProvider? clock = null, IBlobProcessingJournal? journal = null)
    {
        _journal = journal;
        _grace = softDeleteGracePeriod ?? TimeSpan.FromDays(7);
        ArgumentOutOfRangeException.ThrowIfLessThan(_grace, TimeSpan.Zero);
        _clock = clock ?? TimeProvider.System;
        _context = context;
        _storagePath = storagePath;
        _encryption = encryption;
        Directory.CreateDirectory(_storagePath);
    }

    public async Task<BlobInfo> UploadAsync(string fileName, Stream fileStream, string chatId)
    {
        var blob = await PrepareAsync(fileName, fileStream, chatId);
        await PublishAsync(blob);
        return blob;
    }

    // Write first, without a database transaction. A chunked transfer adds
    // its final receipt to the same SaveChanges call as the blob metadata.
    internal async Task<BlobInfo> PrepareAsync(string fileName, Stream fileStream, string chatId)
    {
        var blobId = Guid.NewGuid().ToString();
        var extension = Path.GetExtension(fileName);
        var now = Now;
        var dir = Path.Combine(_storagePath, now.Year.ToString(), now.Month.ToString("00"), now.Day.ToString("00"));
        var filePath = Path.Combine(dir, string.IsNullOrWhiteSpace(extension) ? blobId : (blobId + extension));

        var blob = new BlobInfo
        {
            Id = blobId,
            FileName = fileName,
            ChatId = chatId,
            CreatedAt = now,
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
        using var stage = new StagedFile(dir);
        using (var fileStreamOut = stage.Create())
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
        stage.Publish(filePath);
        return blob;
    }

    private Task<IDisposable> CatalogAsync() =>
        StorageWrites<SqliteBlobService>.EnterStoreAsync(Path.Combine(_storagePath, ".locks", "blobs"), "catalog", default);

    internal async Task PublishAsync(BlobInfo blob)
    {
        // Copies and hashing are finished. Serialize only the choice of a
        // physical payload and its reference changes, across local processes.
        var candidate = blob.FilePath;
        try
        {
            using var lease = await CatalogAsync();
            var existing = await _context.Blobs.AsNoTracking()
                .Where(b => b.ContentHash == blob.ContentHash && b.Size == blob.Size && b.IsEncrypted == blob.IsEncrypted)
                .OrderByDescending(b => b.IsPhysicalOwner).ThenBy(b => b.Id)
                .Select(b => b.FilePath).FirstOrDefaultAsync();
            if (existing is not null && File.Exists(existing))
            {
                blob.FilePath = existing;
                blob.IsPhysicalOwner = false;
            }

            // The producer holds an exclusive journal handle until the database
            // has either committed or rejected the new file and any receipt.
            using var pending = _journal?.Stage(blob.Id);
            _context.Blobs.Add(blob);
            await _context.SaveChangesAsync();
            if (candidate != blob.FilePath) StagedFile.TryDelete(candidate);
        }
        catch
        {
            _context.Entry(blob).State = EntityState.Detached;
            // Do not remove a file if a commit succeeded but the response
            // was lost, or if an outer transaction still controls the result.
            if (_context.Database.CurrentTransaction is null)
                await StagedFile.DiscardUnreferencedAsync(
                    () => _context.Blobs.AsNoTracking().AnyAsync(b => b.FilePath == candidate), candidate);
            throw;
        }
    }

    public async Task<Stream?> DownloadAsync(string blobId)
    {
        var blob = await _context.Blobs.AsNoTracking().FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob is null || !blob.IsVisibleAt(Now) || TryOpen(blob.FilePath) is not { } stream)
            return null;
        if (blob.IsEncrypted && _encryption?.IsEnabled == true)
        {
            // Zwracamy odszyfrowany strumień (on-the-fly)
            await using (stream) return await _encryption.DecryptToMemoryStreamAsync(stream);
        }
        return stream;
    }

    public async Task<BlobInfo?> GetBlobInfoAsync(string blobId)
    {
        return await _context.Blobs.AsNoTracking().FirstOrDefaultAsync(b => b.Id == blobId);
    }

    public async Task<IEnumerable<BlobInfo>> GetBlobsAsync(string chatId)
    {
        var now = Now;
        var query = _context.Blobs.AsNoTracking()
            .Where(b => (!b.IsDeleted || b.DeletedAt > now) && (b.ExpiresAt == null || b.ExpiresAt > now));
        if (!string.IsNullOrEmpty(chatId)) query = query.Where(b => b.ChatId == chatId);
        return await query.OrderByDescending(b => b.CreatedAt).ThenBy(b => b.Id).ToListAsync();
    }

    private static FileStream? TryOpen(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private DateTime? GraceCutoff(DateTime now) =>
        BlobLifetime.TryAdd(now, -_grace, out var deadline) ? deadline : null;

    public Task<bool> DeleteAsync(string blobId) => RemoveReferenceAsync(blobId, null);

    // Re-read even tracked rows. A different request may have extended the
    // lifetime or transferred ownership since this context saw them.
    private async Task<BlobInfo?> CurrentAsync(string id)
    {
        var row = await _context.Blobs.FindAsync(id);
        if (row is null) return null;
        await _context.Entry(row).ReloadAsync();
        return _context.Entry(row).State == EntityState.Detached ? null : row;
    }

    private async Task<bool> RemoveReferenceAsync(string id, DateTime? cutoff)
    {
        // Lock order is fixed. Never wait for a video worker under the catalog lock.
        using var images = await StorageWrites<ThumbnailService>.EnterStoreAsync(
            Path.Combine(_storagePath, ".locks", "thumbnails"), id, default);
        using var variants = await StorageWrites<CompressionService>.EnterStoreAsync(
            Path.Combine(_storagePath, ".locks", "variants"), id, default);
        using var lease = await CatalogAsync();
        var blob = await CurrentAsync(id);
        if (blob is null) return false;
        if (cutoff is DateTime limit && !(blob.ExpiresAt <= limit ||
            (blob.IsDeleted && blob.DeletedAt <= GraceCutoff(limit)))) return false;

        var successorId = await _context.Blobs.AsNoTracking().Where(b => b.Id != id && b.FilePath == blob.FilePath)
            .OrderByDescending(b => b.IsPhysicalOwner).ThenBy(b => b.Id)
            .Select(b => b.Id).FirstOrDefaultAsync();
        var files = await _context.Thumbnails.AsNoTracking().Where(t => t.BlobId == id)
            .Select(t => t.FilePath).ToListAsync();
        files.AddRange(await _context.Compressions.AsNoTracking().Where(c => c.BlobId == id)
            .Select(c => c.FilePath).ToListAsync());

        var successor = successorId is null ? null : await CurrentAsync(successorId);
        if (successor is not null) successor.IsPhysicalOwner = true;
        if (successorId is null) files.Add(blob.FilePath);
        _context.Blobs.Remove(blob);
        try
        {
            await _context.SaveChangesAsync();
        }
        catch
        {
            _context.Entry(blob).State = EntityState.Detached;
            if (successor is not null) _context.Entry(successor).State = EntityState.Detached;
            throw;
        }
        if (_context.Database.CurrentTransaction is null)
        {
            foreach (var file in files)
            {
                if (string.IsNullOrWhiteSpace(file)) continue;
                var relative = Path.GetRelativePath(_storagePath, file);
                if (!Path.IsPathRooted(relative) && relative != ".." &&
                    !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    StagedFile.TryDelete(file);
            }
        }
        return true;
    }

    public async Task<bool> SoftDeleteAsync(string blobId, DateTime? hideAt = null)
    {
        using var lease = await CatalogAsync();
        var blob = await CurrentAsync(blobId);
        if (blob is null) return false;
        if (blob.IsDeleted) return true;
        blob.IsDeleted = true;
        blob.DeletedAt = hideAt is DateTime time ? BlobLifetime.ToUtc(time) : Now;
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RestoreAsync(string blobId)
    {
        using var lease = await CatalogAsync();
        var blob = await CurrentAsync(blobId);
        if (blob is null || blob.ExpiresAt <= Now) return false;
        if (!blob.IsDeleted) return true;
        blob.IsDeleted = false;
        blob.DeletedAt = null;
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<int> CleanupExpiredAsync()
    {
        var now = Now;
        var cutoff = GraceCutoff(now);
        var expired = await _context.Blobs.AsNoTracking()
            .Where(b => b.ExpiresAt <= now || (b.IsDeleted && b.DeletedAt <= cutoff))
            .Select(b => b.Id).ToListAsync();
        int count = 0;
        foreach (var id in expired)
            if (await RemoveReferenceAsync(id, now)) count++;
        return count;
    }

    public async Task<bool> SetExpiryAsync(string blobId, DateTime? expiresAt)
    {
        using var lease = await CatalogAsync();
        var blob = await CurrentAsync(blobId);
        if (blob is null) return false;
        blob.ExpiresAt = expiresAt is DateTime time ? BlobLifetime.ToUtc(time) : null;
        await _context.SaveChangesAsync();
        return true;
    }

    // Only copy moderation fields. A worker may have a stale lifetime or reference.
    public async Task<bool> UpdateAsync(BlobInfo blob)
    {
        var (status, detail, quarantined) = (blob.ModerationStatus, blob.ModerationDetail, blob.IsQuarantined);
        using var lease = await CatalogAsync();
        var current = await CurrentAsync(blob.Id);
        if (current is null) return false;
        current.ModerationStatus = status;
        current.ModerationDetail = detail;
        current.IsQuarantined = quarantined;
        await _context.SaveChangesAsync();
        return true;
    }

    // Non-interface helper for admin preview download (ignores soft-delete/expiry, preserves decryption)
    public async Task<Stream?> AdminOpenReadAsync(string blobId)
    {
        var blob = await _context.Blobs.AsNoTracking().FirstOrDefaultAsync(b => b.Id == blobId);
        if (blob == null || TryOpen(blob.FilePath) is not { } rawStream) return null;
        if (blob.IsEncrypted && _encryption?.IsEnabled == true)
        {
            await using (rawStream) return await _encryption.DecryptToMemoryStreamAsync(rawStream);
        }
        return rawStream;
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