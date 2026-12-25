using BlobChatStorage.Core.Models;
using System.Security.Cryptography;
using System.Text.Json;

namespace BlobChatStorage.Core.Services;

public class FileSystemChunkedUploadService : IChunkedUploadService
{
    private readonly string _uploadsPath;
    private readonly string _sessionsPath;
    private readonly IBlobService _blobService;

    public FileSystemChunkedUploadService(string storagePath, IBlobService blobService)
    {
        _uploadsPath = Path.Combine(storagePath, "uploads");
        _sessionsPath = Path.Combine(_uploadsPath, "sessions");
        _blobService = blobService;
        
        Directory.CreateDirectory(_uploadsPath);
        Directory.CreateDirectory(_sessionsPath);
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
        for (int i = 0; i < totalChunks; i++)
        {
            var chunkOffset = i * chunkSize;
            var chunkActualSize = Math.Min(chunkSize, totalSize - chunkOffset);

            session.Chunks.Add(new ChunkInfo
            {
                UploadId = uploadId,
                ChunkNumber = i,
                ChunkSize = chunkActualSize,
                Offset = chunkOffset,
                ChunkPath = Path.Combine(sessionDir, $"chunk_{i:D6}"),
                IsUploaded = false
            });
        }

        await SaveSessionAsync(session);
        return session;
    }

    public async Task<ChunkInfo> UploadChunkAsync(string uploadId, int chunkNumber, Stream chunkData, string? checksum = null)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            throw new InvalidOperationException($"Sesja upload {uploadId} nie istnieje");

        if (session.Status != UploadStatus.Initiated && session.Status != UploadStatus.InProgress)
            throw new InvalidOperationException($"Sesja upload jest w stanie {session.Status}");

        var chunk = session.Chunks.FirstOrDefault(c => c.ChunkNumber == chunkNumber);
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
        using var fileStream = File.Create(chunk.ChunkPath);
        await chunkData.CopyToAsync(fileStream);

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

        // Aktualizuj status sesji
        if (session.Status == UploadStatus.Initiated)
            session.Status = UploadStatus.InProgress;

        // Zaktualizuj ostatni indeks przesłanego kawałka
        if (chunkNumber > session.LastChunkIndex)
            session.LastChunkIndex = chunkNumber;

        await SaveSessionAsync(session);
        return chunk;
    }

    public async Task<BlobInfo> FinalizeUploadAsync(string uploadId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            throw new InvalidOperationException($"Sesja upload {uploadId} nie istnieje");

        // Sprawdź czy wszystkie kawałki zostały przesłane
        if (session.Chunks.Any(c => !c.IsUploaded))
            throw new InvalidOperationException("Nie wszystkie kawałki zostały przesłane");

        try
        {
            // Stwórz tymczasowy plik do składania kawałków
            var tempFilePath = Path.Combine(_uploadsPath, $"temp_{uploadId}");
            
            using (var finalStream = File.Create(tempFilePath))
            {
                // Składaj kawałki w kolejności
                foreach (var chunk in session.Chunks.OrderBy(c => c.ChunkNumber))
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

            // Aktualizuj sesję
            session.Status = UploadStatus.Completed;
            session.CompletedAt = DateTime.UtcNow;
            session.FinalBlobId = blob.Id;
            await SaveSessionAsync(session);

            // Wyczyść pliki tymczasowe
            CleanupSessionFiles(uploadId);

            return blob;
        }
        catch
        {
            session.Status = UploadStatus.Failed;
            await SaveSessionAsync(session);
            throw;
        }
    }

    public async Task<UploadSession?> GetUploadStatusAsync(string uploadId)
    {
        var sessionFile = GetSessionFilePath(uploadId);
        if (!File.Exists(sessionFile))
            return null;

        var json = await File.ReadAllTextAsync(sessionFile);
        return JsonSerializer.Deserialize<UploadSession>(json);
    }

    public async Task<UploadSession?> GetUploadStatusByTokenAsync(string uploadToken)
    {
        var sessionFiles = Directory.GetFiles(_sessionsPath, "*.json");
        foreach (var sessionFile in sessionFiles)
        {
            try
            {
                var json = await File.ReadAllTextAsync(sessionFile);
                var session = JsonSerializer.Deserialize<UploadSession>(json);
                if (session != null && string.Equals(session.UploadToken, uploadToken, StringComparison.Ordinal))
                {
                    return session;
                }
            }
            catch
            {
                // Ignoruj błędy parsowania pojedynczych plików
            }
        }
        return null;
    }

    public async Task<bool> CancelUploadAsync(string uploadId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            return false;

        session.Status = UploadStatus.Cancelled;
        await SaveSessionAsync(session);
        CleanupSessionFiles(uploadId);
        return true;
    }

    public async Task<bool> BindDeviceAsync(string uploadId, string deviceId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            return false;
        session.DeviceId = deviceId;
        await SaveSessionAsync(session);
        return true;
    }

    public async Task<List<int>> GetUploadedChunksAsync(string uploadId)
    {
        var session = await GetUploadStatusAsync(uploadId);
        if (session == null)
            return new List<int>();

        return session.Chunks
            .Where(c => c.IsUploaded)
            .Select(c => c.ChunkNumber)
            .ToList();
    }

    public async Task CleanupExpiredUploadsAsync(TimeSpan maxAge)
    {
        var cutoffTime = DateTime.UtcNow - maxAge;
        var sessionFiles = Directory.GetFiles(_sessionsPath, "*.json");

        foreach (var sessionFile in sessionFiles)
        {
            try
            {
                var json = await File.ReadAllTextAsync(sessionFile);
                var session = JsonSerializer.Deserialize<UploadSession>(json);
                
                if (session != null && 
                    session.CreatedAt < cutoffTime && 
                    (session.Status == UploadStatus.Initiated || session.Status == UploadStatus.InProgress))
                {
                    await CancelUploadAsync(session.UploadId);
                }
            }
            catch
            {
                // Ignoruj błędne pliki sesji
            }
        }
    }

    private async Task SaveSessionAsync(UploadSession session)
    {
        var sessionFile = GetSessionFilePath(session.UploadId);
        if (string.IsNullOrEmpty(session.UploadToken))
        {
            session.UploadToken = Guid.NewGuid().ToString("N");
        }
        if (session.ExpiresAt == null)
        {
            session.ExpiresAt = DateTime.UtcNow.AddDays(7);
        }
        var json = JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(sessionFile, json);
    }

    private void CleanupSessionFiles(string uploadId)
    {
        var sessionDir = GetSessionDirectory(uploadId);
        if (Directory.Exists(sessionDir))
            Directory.Delete(sessionDir, true);

        var sessionFile = GetSessionFilePath(uploadId);
        if (File.Exists(sessionFile))
            File.Delete(sessionFile);

        var tempFile = Path.Combine(_uploadsPath, $"temp_{uploadId}");
        if (File.Exists(tempFile))
            File.Delete(tempFile);
    }

    private string GetSessionDirectory(string uploadId) => Path.Combine(_uploadsPath, uploadId);
    
    private string GetSessionFilePath(string uploadId) => Path.Combine(_sessionsPath, $"{uploadId}.json");

    private async Task<string> CalculateChecksumAsync(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(stream);
        return Convert.ToHexString(hash);
    }
}