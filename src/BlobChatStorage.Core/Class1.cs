namespace BlobChatStorage.Core.Models;

public class BlobInfo
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime CreatedAt { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string ChatId { get; set; } = string.Empty;
    // Soft-delete & ephemeral
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }

    // Deduplication & encryption
    public string ContentHash { get; set; } = string.Empty; // SHA-256 hex
    public bool IsPhysicalOwner { get; set; } = true;        // Czy ten rekord jest właścicielem pliku fizycznego
    public bool IsEncrypted { get; set; } = false;           // Rezerwacja pod szyfrowanie w spoczynku

    // Moderacja / kwarantanna
    public ModerationStatus ModerationStatus { get; set; } = ModerationStatus.Clean;
    public string? ModerationDetail { get; set; }
    public bool IsQuarantined { get; set; } = false;
}

public enum ModerationStatus
{
    Pending = 0,
    Clean = 1,
    Flagged = 2,
    Quarantined = 3
}
