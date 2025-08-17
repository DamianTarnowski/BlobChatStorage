namespace BlobChatStorage.Core.Models;

public class ChunkInfo
{
    public string UploadId { get; set; } = string.Empty;
    public int ChunkNumber { get; set; }
    public long ChunkSize { get; set; }
    public long Offset { get; set; }
    public string ChunkPath { get; set; } = string.Empty;
    public string Checksum { get; set; } = string.Empty;
    public DateTime UploadedAt { get; set; }
    public bool IsUploaded { get; set; }
}

public class UploadSession
{
    public string UploadId { get; set; } = string.Empty;
    public string UploadToken { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long TotalSize { get; set; }
    public int TotalChunks { get; set; }
    public long ChunkSize { get; set; } = 4 * 1024 * 1024; // 4MB domyślnie
    public string ChatId { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public UploadStatus Status { get; set; }
    public List<ChunkInfo> Chunks { get; set; } = new();
    public string? FinalBlobId { get; set; }
    public string? DeviceId { get; set; }
    public int LastChunkIndex { get; set; } = -1;
}

public enum UploadStatus
{
    Initiated,
    InProgress,
    Completed,
    Failed,
    Cancelled
}