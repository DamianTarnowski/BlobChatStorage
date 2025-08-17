using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Data;
using System.Security.Cryptography;

namespace BlobChatStorage.Core.Services;

public class SqliteChunkedUploadService : IChunkedUploadService
{
    private readonly BlobDbContext _context;
    private readonly string _uploadsPath;
    private readonly IBlobService _blobService;
    private readonly IThumbnailService _thumbnailService;
    private readonly ICompressionService _compressionService;

    public SqliteChunkedUploadService(BlobDbContext context, string storagePath, IBlobService blobService, IThumbnailService thumbnailService, ICompressionService compressionService)
    {
        _context = context;
        _uploadsPath = Path.Combine(storagePath, "uploads");
        _blobService = blobService;
        _thumbnailService = thumbnailService;
        _compressionService = compressionService;
        
        Directory.CreateDirectory(_uploadsPath);
    }

    public async Task<UploadSession> InitiateUploadAsync(string fileName, long totalSize, string chatId, long chunkSize = 4 * 1024 * 1024)
    {
        var uploadId = Guid.NewGuid().ToString();
        var totalChunks = (int)Math.Ceiling((double)totalSize / chunkSize);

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
        var chunks = new List<ChunkInfo>();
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
                UploadedAt = DateTime.MinValue,
                Checksum = string.Empty
            });
        }

        // Zapisz do bazy danych
        _context.UploadSessions.Add(session);
        _context.Chunks.AddRange(chunks);
        await _context.SaveChangesAsync();

        // Odśwież z chunks
        session.Chunks = chunks;
        return session;
    }

    public async Task<ChunkInfo> UploadChunkAsync(string uploadId, int chunkNumber, Stream chunkData, string? checksum = null)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            throw new InvalidOperationException($"Sesja upload {uploadId} nie istnieje");

        if (session.Status != UploadStatus.Initiated && session.Status != UploadStatus.InProgress)
            throw new InvalidOperationException($"Sesja upload jest w stanie {session.Status}");

        var chunk = await _context.Chunks
            .FirstOrDefaultAsync(c => c.UploadId == uploadId && c.ChunkNumber == chunkNumber);
        
        if (chunk == null)
            throw new ArgumentException($"Kawałek {chunkNumber} nie istnieje");

        if (chunk.IsUploaded)
        {
            // Idempotencja: jeśli kawałek już jest i checksum (jeśli podany) zgadza się, traktuj jako sukces
            if (!string.IsNullOrEmpty(checksum))
            {
                if (string.Equals(chunk.Checksum, checksum, StringComparison.OrdinalIgnoreCase))
                {
                    return chunk;
                }
                else
                {
                    throw new InvalidOperationException($"Kawałek {chunkNumber} został już przesłany i checksum się nie zgadza");
                }
            }
            return chunk;
        }

        // Sprawdź rozmiar kawałka
        if (chunkData.Length != chunk.ChunkSize)
            throw new ArgumentException($"Nieprawidłowy rozmiar kawałka. Oczekiwano {chunk.ChunkSize}, otrzymano {chunkData.Length}");

        // Zapisz kawałek na dysk
        using (var fileStream = File.Create(chunk.ChunkPath))
        {
            await chunkData.CopyToAsync(fileStream);
        } // Ensure file is closed before calculating checksum

        // Wygeneruj i sprawdź checksum
        var calculatedChecksum = await CalculateChecksumAsync(chunk.ChunkPath);
        if (!string.IsNullOrEmpty(checksum) && !string.Equals(checksum, calculatedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(chunk.ChunkPath);
            throw new InvalidOperationException("Checksum kawałka się nie zgadza");
        }

        // Aktualizuj info o kawałku
        chunk.Checksum = calculatedChecksum;
        chunk.UploadedAt = DateTime.UtcNow;
        chunk.IsUploaded = true;

        // Aktualizuj status sesji jeśli to pierwszy kawałek
        if (session.Status == UploadStatus.Initiated)
        {
            session.Status = UploadStatus.InProgress;
            _context.UploadSessions.Update(session);
        }

        _context.Chunks.Update(chunk);
        await _context.SaveChangesAsync();

        // Aktualizuj LastChunkIndex w sesji
        if (chunkNumber > session.LastChunkIndex)
        {
            session.LastChunkIndex = chunkNumber;
            _context.UploadSessions.Update(session);
            await _context.SaveChangesAsync();
        }

        return chunk;
    }

    public async Task<BlobInfo> FinalizeUploadAsync(string uploadId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            throw new InvalidOperationException($"Sesja upload {uploadId} nie istnieje");

        // Sprawdź czy wszystkie kawałki zostały przesłane
        var totalUploaded = await _context.Chunks
            .CountAsync(c => c.UploadId == uploadId && c.IsUploaded);
        
        if (totalUploaded != session.TotalChunks)
            throw new InvalidOperationException("Nie wszystkie kawałki zostały przesłane");

        try
        {
            // Stwórz tymczasowy plik do składania kawałków
            var tempFilePath = Path.Combine(_uploadsPath, $"temp_{uploadId}");
            
            using (var finalStream = File.Create(tempFilePath))
            {
                // Składaj kawałki w kolejności
                var chunks = await _context.Chunks
                    .Where(c => c.UploadId == uploadId)
                    .OrderBy(c => c.ChunkNumber)
                    .ToListAsync();

                foreach (var chunk in chunks)
                {
                    using var chunkStream = File.OpenRead(chunk.ChunkPath);
                    await chunkStream.CopyToAsync(finalStream);
                }
            }

            // Sprawdź końcowy rozmiar
            var finalFileInfo = new FileInfo(tempFilePath);
            if (finalFileInfo.Length != session.TotalSize)
                throw new InvalidOperationException($"Nieprawidłowy końcowy rozmiar pliku. Oczekiwano {session.TotalSize}, otrzymano {finalFileInfo.Length}");

            // Przenieś do normalnego blob storage
            using var finalFileStream = File.OpenRead(tempFilePath);
            var blob = await _blobService.UploadAsync(session.FileName, finalFileStream, session.ChatId);

            // Generuj miniaturki dla obrazów
            if (_thumbnailService.SupportsThumbnails(session.FileName))
            {
                try
                {
                    await _thumbnailService.GenerateThumbnailsAsync(blob.Id, blob.FilePath, session.FileName);
                }
                catch (Exception ex)
                {
                    // Loguj błąd ale nie przerywaj procesu
                    Console.WriteLine($"Błąd generowania miniaturek: {ex.Message}");
                }
            }

            // Kompresuj plik jeśli to możliwe
            if (_compressionService.CanCompress(session.FileName))
            {
                try
                {
                    var compressionResult = await _compressionService.CompressAsync(blob.Id, blob.FilePath, session.FileName);
                    if (compressionResult?.Status == CompressionStatus.Completed)
                    {
                        Console.WriteLine($"Kompresja zakończona sukcesem: {compressionResult.CompressionRatio:P2} redukcji ({compressionResult.OriginalSize} → {compressionResult.CompressedSize} bytes)");
                    }
                }
                catch (Exception ex)
                {
                    // Loguj błąd ale nie przerywaj procesu
                    Console.WriteLine($"Błąd kompresji: {ex.Message}");
                }
            }

            // Aktualizuj sesję
            session.Status = UploadStatus.Completed;
            session.CompletedAt = DateTime.UtcNow;
            session.FinalBlobId = blob.Id;
            
            _context.UploadSessions.Update(session);
            await _context.SaveChangesAsync();

            // Wyczyść pliki tymczasowe
            CleanupSessionFiles(uploadId);

            return blob;
        }
        catch
        {
            session.Status = UploadStatus.Failed;
            _context.UploadSessions.Update(session);
            await _context.SaveChangesAsync();
            throw;
        }
    }

    public async Task<UploadSession?> GetUploadStatusAsync(string uploadId)
    {
        var session = await _context.UploadSessions
            .FirstOrDefaultAsync(s => s.UploadId == uploadId);
        
        if (session != null)
        {
            // Dodaj chunks
            session.Chunks = await _context.Chunks
                .Where(c => c.UploadId == uploadId)
                .OrderBy(c => c.ChunkNumber)
                .ToListAsync();
        }

        return session;
    }

    public async Task<UploadSession?> GetUploadStatusByTokenAsync(string uploadToken)
    {
        var session = await _context.UploadSessions
            .FirstOrDefaultAsync(s => s.UploadToken == uploadToken);

        if (session != null)
        {
            session.Chunks = await _context.Chunks
                .Where(c => c.UploadId == session.UploadId)
                .OrderBy(c => c.ChunkNumber)
                .ToListAsync();
        }

        return session;
    }

    public async Task<bool> CancelUploadAsync(string uploadId)
    {
        var session = await _context.UploadSessions
            .FirstOrDefaultAsync(s => s.UploadId == uploadId);
        
        if (session == null)
            return false;

        session.Status = UploadStatus.Cancelled;
        _context.UploadSessions.Update(session);
        await _context.SaveChangesAsync();
        
        CleanupSessionFiles(uploadId);
        return true;
    }

    public async Task<bool> BindDeviceAsync(string uploadId, string deviceId)
    {
        var session = await _context.UploadSessions.FirstOrDefaultAsync(s => s.UploadId == uploadId);
        if (session == null)
            return false;

        session.DeviceId = deviceId;
        _context.UploadSessions.Update(session);
        await _context.SaveChangesAsync();
        return true;
    }

    public async Task<List<int>> GetUploadedChunksAsync(string uploadId)
    {
        return await _context.Chunks
            .Where(c => c.UploadId == uploadId && c.IsUploaded)
            .Select(c => c.ChunkNumber)
            .ToListAsync();
    }

    public async Task CleanupExpiredUploadsAsync(TimeSpan maxAge)
    {
        var cutoffTime = DateTime.UtcNow - maxAge;
        var expiredSessions = await _context.UploadSessions
            .Where(s => s.CreatedAt < cutoffTime && 
                       (s.Status == UploadStatus.Initiated || s.Status == UploadStatus.InProgress))
            .ToListAsync();

        foreach (var session in expiredSessions)
        {
            await CancelUploadAsync(session.UploadId);
        }
    }

    private void CleanupSessionFiles(string uploadId)
    {
        try
        {
            var sessionDir = GetSessionDirectory(uploadId);
            if (Directory.Exists(sessionDir))
                Directory.Delete(sessionDir, true);

            var tempFile = Path.Combine(_uploadsPath, $"temp_{uploadId}");
            if (File.Exists(tempFile))
            {
                // Retry file deletion with delay if locked
                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        File.Delete(tempFile);
                        break;
                    }
                    catch (IOException) when (i < 2)
                    {
                        Thread.Sleep(100); // Wait 100ms before retry
                    }
                }
            }
        }
        catch (Exception)
        {
            // Ignore cleanup errors - files will be cleaned up later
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