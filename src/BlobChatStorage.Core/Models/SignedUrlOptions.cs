namespace BlobChatStorage.Core.Models;

public class SignedUrlOptions
{
    // 32 bajty Base64 dla HMAC (np. HMACSHA256)
    public string SecretKeyBase64 { get; set; } = string.Empty;
    public int DefaultTtlSeconds { get; set; } = 300; // 5 minut
    public int AllowedDriftSeconds { get; set; } = 30; // tolerancja zegara
}


