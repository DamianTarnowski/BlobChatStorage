namespace BlobChatStorage.Core.Models;

public class UploadLimitsOptions
{
    public long MaxFileSizeBytes { get; set; } = 500L * 1024 * 1024; // 500MB default
    public List<string> AllowedContentTypes { get; set; } = new();
}


