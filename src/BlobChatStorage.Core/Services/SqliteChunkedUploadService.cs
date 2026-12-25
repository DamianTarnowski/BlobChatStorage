using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Data;
using System.Security.Cryptography;

namespace BlobChatStorage.Core.Services;

public class SqliteChunkedUploadService : IResumableUploadService
{
    private readonly BlobDbContext _context;
    private readonly string _uploadsPath;
    private readonly string _locksPath;
    private readonly IBlobService _blobService;
    private readonly IThumbnailService _thumbnailService;
    private readonly ICompressionService _compressionService;

    public SqliteChunkedUploadService(BlobDbContext context, string storagePath, IBlobService blobService, IThumbnailService thumbnailService, ICompressionService compressionService)
    {
        _context = context;
        _uploadsPath = Path.Combine(storagePath, "uploads");
        _locksPath = Path.Combine(storagePath, ".locks", "uploads");
        _blobService = blobService;
        _thumbnailService = thumbnailService;
        _compressionService = compressionService;

        Directory.CreateDirectory(_uploadsPath);
    }

    public async Task<UploadSession> InitiateUploadAsync(string fileName, long totalSize, string chatId, long chunkSize = 4 * 1024 * 1024)
    {
        var uploadId = Guid.NewGuid().ToString();
        var totalChunks = TransferPlan.Require(totalSize, chunkSize).Count;

        var session = new UploadSession
        {
            UploadId = uploadId,
            UploadToken = Guid.NewGuid().ToString("N"),
            FileName = fileName,
            TotalSize = totalSize,
            TotalChunks = totalChunks,
            ChunkSize = chunkSize,
            ChatId = chatId,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
            Status = UploadStatus.Initiated
        };

        // Stwórz katalog dla tej sesji
        var sessionDir = GetSessionDirectory(uploadId);
        Directory.CreateDirectory(sessionDir);

        // Przygotuj info o kawałkach
        var chunks = new List<ChunkInfo>(totalChunks);
        for (int i = 0; i < totalChunks; i++)
        {
            var chunkOffset = i * chunkSize;
            var chunkActualSize = Math.Min(chunkSize, totalSize - chunkOffset);

            chunks.Add(new ChunkInfo
            {
                UploadId = uploadId,
                ChunkNumber = i,
                ChunkSize = chunkActualSize,
                Offset = chunkOffset,
                ChunkPath = Path.Combine(sessionDir, $"chunk_{i:D6}"),
                IsUploaded = false,
                UploadedAt = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                Checksum = string.Empty
            });
        }

        // Zapisz do bazy danych
        _context.UploadSessions.Add(session);
        _context.Chunks.AddRange(chunks);
        try
        {
            await _context.SaveChangesAsync();
        }
        catch
        {
            _context.Entry(session).State = EntityState.Detached;
            foreach (var part in chunks) _context.Entry(part).State = EntityState.Detached;
            CleanupSessionFiles(uploadId);
            throw;
        }

        // Odśwież z chunks
        session.Chunks = chunks;
        return session;
    }

    // Existing SDK callers keep their original signatures and exception types.
    // The HTTP endpoints use the result unions below.
    public async Task<ChunkInfo> UploadChunkAsync(string uploadId, int chunkNumber, Stream chunkData, string? checksum = null) =>
        await StorePartAsync(uploadId, chunkNumber, chunkData, checksum) switch
        {
            ChunkInfo part => part,
            TransferRefusal { Code: "invalid_part" or "wrong_size" } invalid => throw new ArgumentException(invalid.Message),
            TransferRefusal refusal => throw new InvalidOperationException(refusal.Message),
            null => throw new InvalidOperationException("Brak wyniku zapisu części.")
        };

    public async Task<PartResult> StorePartAsync(
        string uploadId, int number, Stream input, string? checksum = null, CancellationToken ct = default)
    {
        var request = await _context.UploadSessions.AsNoTracking().SingleOrDefaultAsync(s => s.UploadId == uploadId, ct);
        if (request is null) return Missing();
        if (Unavailable(request) is { } problem) return problem;
        if (number < 0 || number >= request.TotalChunks) return InvalidPart();

        // Buffer to a unique file without holding a database write lock.
        // Consume a single extra byte at most to identify an oversized body.
        var expected = Math.Min(request.ChunkSize, request.TotalSize - number * request.ChunkSize);
        using var stage = new StagedFile(_uploadsPath);
        await using (var output = stage.Create())
        {
            if (!await CopyExactAsync(input, output, expected, ct))
                return new TransferRefusal("wrong_size", $"Nieprawidłowy rozmiar kawałka. Oczekiwano {expected} B.");
        }
        var actual = await CalculateChecksumAsync(stage.Name);
        if (!string.IsNullOrEmpty(checksum) && !string.Equals(checksum, actual, StringComparison.OrdinalIgnoreCase))
            return new TransferRefusal("checksum_mismatch", "Suma kontrolna części jest niezgodna.");

        using var lease = await EnterAsync(uploadId, ct);
        var session = await CurrentSessionAsync(uploadId, ct);
        if (session is null) return Missing();
        if (Unavailable(session) is { } changed) return changed;

        var part = await _context.Chunks.FindAsync([uploadId, number], ct);
        if (part is null) return InvalidPart();
        await _context.Entry(part).ReloadAsync(ct);
        if (_context.Entry(part).State == EntityState.Detached) return InvalidPart();
        if (part.ChunkSize != expected)
            return new TransferRefusal("layout_changed", "Sesja ma inny podział pliku.");

        if (!string.IsNullOrEmpty(part.Checksum) && !string.Equals(part.Checksum, actual, StringComparison.OrdinalIgnoreCase))
            return new TransferRefusal("part_conflict", "Zapisana część zawiera inne dane.");

        if (part.IsUploaded && Present(part) &&
            string.Equals(await CalculateChecksumAsync(part.ChunkPath), actual, StringComparison.OrdinalIgnoreCase))
            return part;

        // A receipt always points at a complete, immutable file. If saving
        // the new path rolls back, the previous receipt cannot see new bytes.
        var directory = GetSessionDirectory(uploadId);
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, $"chunk_{number:D6}_{Guid.NewGuid():N}");
        stage.Publish(destination);
        part.ChunkPath = destination;
        part.Checksum = actual;
        part.UploadedAt = DateTime.UtcNow;
        part.IsUploaded = true;
        session.Status = UploadStatus.InProgress;
        session.LastChunkIndex = Math.Max(session.LastChunkIndex, number);
        try
        {
            await _context.SaveChangesAsync(ct);
        }
        catch
        {
            _context.Entry(part).State = EntityState.Detached;
            _context.Entry(session).State = EntityState.Detached;
            // Keep the file in the session directory if the commit status
            // is uncertain. Completion or cancellation removes that folder.
            throw;
        }
        return part;
    }

    private static async Task<bool> CopyExactAsync(Stream input, Stream output, long size, CancellationToken ct)
    {
        if (size <= 0) return false;
        byte[] buffer = new byte[64 * 1024];
        while (size > 0)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size)), ct);
            if (read == 0) return false;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            size -= read;
        }
        return await input.ReadAsync(buffer.AsMemory(0, 1), ct) == 0;
    }

    public async Task<BlobInfo> FinalizeUploadAsync(string uploadId)
    {
        var result = await CompleteAsync(uploadId);
        // Keep the original in-process contract. HTTP queues derivatives separately.
        if (result is NewFile file) await PrepareMediaAsync(file.Blob);
        return result switch
        {
            NewFile created => created.Blob,
            ExistingFile previous => previous.Blob,
            TransferRefusal refusal => throw new InvalidOperationException(refusal.Message),
            null => throw new InvalidOperationException("Brak wyniku scalania pliku.")
        };
    }

    public async Task<CompletionResult> CompleteAsync(
        string uploadId, CancellationToken ct = default, TimeSpan? lifetime = null)
    {
        using var lease = await EnterAsync(uploadId, ct);
        var session = await CurrentSessionAsync(uploadId, ct);
        if (session is null) return Missing();
        if (session.Status == UploadStatus.Completed)
        {
            if (_context.Database.CurrentTransaction is null) CleanupSessionFiles(uploadId);
            return await ReplayAsync(session);
        }
        if (Unavailable(session) is { } problem) return problem;
        var parts = await _context.Chunks.AsNoTracking().Where(c => c.UploadId == uploadId)
            .OrderBy(c => c.ChunkNumber).ToListAsync(ct);
        if (parts.Count != session.TotalChunks || parts.Any(c => !c.IsUploaded || !Present(c)))
            return Incomplete();

        using var stage = new StagedFile(_uploadsPath);
        await using (var output = stage.Create())
        {
            foreach (var part in parts)
            {
                ct.ThrowIfCancellationRequested();
                if (!string.Equals(await CalculateChecksumAsync(part.ChunkPath), part.Checksum, StringComparison.OrdinalIgnoreCase))
                {
                    var receipt = await _context.Chunks.FindAsync([uploadId, part.ChunkNumber], ct);
                    if (receipt is not null)
                    {
                        receipt.IsUploaded = false;
                        await _context.SaveChangesAsync(ct);
                    }
                    return Incomplete();
                }
                await using var input = File.OpenRead(part.ChunkPath);
                if (input.Length != part.ChunkSize || output.Position != part.Offset) return Incomplete();
                await input.CopyToAsync(output, ct);
            }
            if (output.Length != session.TotalSize) return Incomplete();
        }

        ct.ThrowIfCancellationRequested();
        BlobInfo blob;
        var store = _blobService as SqliteBlobService;
        DateTime? expiresAt = null;
        if (lifetime is TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero || !BlobLifetime.TryAdd(DateTime.UtcNow, duration, out var end))
                return new TransferRefusal("invalid_lifetime", "Wybierz prawidłowy czas przechowywania.");
            if (store is null)
                return new TransferRefusal("unsupported_lifetime", "Ten magazyn nie zapisuje terminu razem z plikiem.");
            expiresAt = end;
        }
        await using (var source = File.OpenRead(stage.Name))
        {
            blob = store is null
                ? await _blobService.UploadAsync(session.FileName, source, session.ChatId)
                : await store.PrepareAsync(session.FileName, source, session.ChatId);
        }

        if (expiresAt.HasValue) blob.ExpiresAt = expiresAt;
        session.Status = UploadStatus.Completed;
        session.CompletedAt = DateTime.UtcNow;
        session.FinalBlobId = blob.Id;
        try
        {
            // EF commits the receipt and metadata together in a single save.
            // File IO has already finished, so SQLite does not lock writers
            // for the duration of a potentially large stream copy.
            if (store is not null) await store.PublishAsync(blob);
            else await _context.SaveChangesAsync();
        }
        catch
        {
            _context.Entry(session).State = EntityState.Detached;
            throw;
        }

        if (_context.Database.CurrentTransaction is null) CleanupSessionFiles(uploadId);
        return new NewFile(blob);
    }

    private async Task<CompletionResult> ReplayAsync(UploadSession session)
    {
        if (session.FinalBlobId is { } id && await _blobService.GetBlobInfoAsync(id) is { } blob &&
            blob.IsVisibleAt(DateTime.UtcNow))
            return new ExistingFile(blob);
        return new TransferRefusal("file_unavailable", "Plik zakończonej sesji nie jest już dostępny.");
    }

    private async Task PrepareMediaAsync(BlobInfo blob)
    {
        // Derivatives must not undo the committed file.
        if (_thumbnailService.SupportsThumbnails(blob.FileName))
        {
            try { await _thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, blob.FileName); }
            catch (Exception ex) { Console.WriteLine($"Nie utworzono miniatur ({ex.GetType().Name})."); }
        }
        if (_compressionService.CanCompress(blob.FileName))
        {
            try { await _compressionService.CompressAsync(blob.Id, blob.FilePath, blob.FileName); }
            catch (Exception ex) { Console.WriteLine($"Nie utworzono wariantu pliku ({ex.GetType().Name})."); }
        }
    }

    private static TransferRefusal Missing() => new("unknown_upload", "Sesja przesyłania nie istnieje.");
    private static TransferRefusal InvalidPart() => new("invalid_part", "Część o tym numerze nie istnieje.");
    private static TransferRefusal Incomplete() => new("incomplete", "Nie wszystkie kawałki zostały przesłane.");

    private static TransferRefusal? Unavailable(UploadSession session)
    {
        if (session.Status is not (UploadStatus.Initiated or UploadStatus.InProgress))
            return new("closed_upload", "Ta sesja jest już zamknięta.");
        if (session.ExpiresAt <= DateTime.UtcNow)
            return new("expired_upload", "Sesja przesyłania wygasła.");
        return null;
    }

    private static bool Present(ChunkInfo part) =>
        new FileInfo(part.ChunkPath) is { Exists: true } file && file.Length == part.ChunkSize;

    public async Task<UploadSession?> GetUploadStatusAsync(string uploadId)
    {
        using var lease = await EnterAsync(uploadId);
        var session = await _context.UploadSessions.AsNoTracking().SingleOrDefaultAsync(s => s.UploadId == uploadId);
        return await WithPartsAsync(session);
    }

    public async Task<UploadSession?> GetUploadStatusByTokenAsync(string uploadToken)
    {
        var id = await _context.UploadSessions.AsNoTracking().Where(s => s.UploadToken == uploadToken)
            .Select(s => s.UploadId).FirstOrDefaultAsync();
        return id is null ? null : await GetUploadStatusAsync(id);
    }

    private async Task<UploadSession?> WithPartsAsync(UploadSession? session)
    {
        if (session is null) return null;
        session.Chunks = await _context.Chunks.AsNoTracking()
            .Where(c => c.UploadId == session.UploadId).OrderBy(c => c.ChunkNumber).ToListAsync();
        // After completion the part directory is deliberately released.
        if (session.Status is UploadStatus.Initiated or UploadStatus.InProgress)
            foreach (var part in session.Chunks)
                if (part.IsUploaded && !Present(part)) part.IsUploaded = false;
        return session;
    }

    public async Task<List<int>> GetUploadedChunksAsync(string uploadId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        return session is null ? [] : [.. session.Chunks.Where(c => c.IsUploaded).Select(c => c.ChunkNumber)];
    }

    public async Task<bool> CancelUploadAsync(string uploadId)
    {
        using var lease = await EnterAsync(uploadId);
        var session = await CurrentSessionAsync(uploadId, default);
        if (session is null || session.Status == UploadStatus.Completed) return false;
        if (session.Status != UploadStatus.Cancelled)
        {
            session.Status = UploadStatus.Cancelled;
            await _context.SaveChangesAsync();
        }
        if (_context.Database.CurrentTransaction is null) CleanupSessionFiles(uploadId);
        return true;
    }

    public async Task<bool> BindDeviceAsync(string uploadId, string deviceId)
    {
        using var lease = await EnterAsync(uploadId);
        var session = await CurrentSessionAsync(uploadId, default);
        if (session is null || Unavailable(session) is not null) return false;
        session.DeviceId = deviceId;
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task CleanupExpiredUploadsAsync(TimeSpan maxAge)
    {
        var now = DateTime.UtcNow;
        var cutoff = now - maxAge;
        var ids = await _context.UploadSessions.AsNoTracking()
            .Where(s => (s.CreatedAt < cutoff || s.ExpiresAt <= now) &&
                (s.Status == UploadStatus.Initiated || s.Status == UploadStatus.InProgress))
            .Select(s => s.UploadId).ToListAsync();
        foreach (var id in ids) await CancelUploadAsync(id);

        // Reclaim part folders left behind by a crash after a successful
        // commit. Only touch folders owned by a known, closed session.
        foreach (var path in Directory.EnumerateDirectories(_uploadsPath))
        {
            var id = Path.GetFileName(path);
            if (!Guid.TryParseExact(id, "D", out _)) continue;
            using var lease = await EnterAsync(id);
            if (await _context.UploadSessions.AsNoTracking().AnyAsync(s => s.UploadId == id &&
                (s.Status == UploadStatus.Completed || s.Status == UploadStatus.Cancelled)))
                CleanupSessionFiles(id);
        }
    }

    private async Task<UploadSession?> CurrentSessionAsync(string id, CancellationToken ct)
    {
        var session = await _context.UploadSessions.FindAsync([id], ct);
        if (session is null) return null;
        await _context.Entry(session).ReloadAsync(ct);
        return _context.Entry(session).State == EntityState.Detached ? null : session;
    }

    private Task<IDisposable> EnterAsync(string id, CancellationToken ct = default) =>
        StorageWrites<SqliteChunkedUploadService>.EnterStoreAsync(_locksPath, id, ct);

    private void CleanupSessionFiles(string uploadId)
    {
        if (!Guid.TryParseExact(uploadId, "D", out _)) return;
        var path = GetSessionDirectory(uploadId);
        try
        {
            var folder = new DirectoryInfo(path);
            if (folder.Exists && folder.LinkTarget is null) folder.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Nie usunięto katalogu części ({ex.GetType().Name}).");
        }
    }

    private string GetSessionDirectory(string uploadId) => Path.Combine(_uploadsPath, uploadId);

    private async Task<string> CalculateChecksumAsync(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(stream);
        return Convert.ToHexString(hash);
    }
}
