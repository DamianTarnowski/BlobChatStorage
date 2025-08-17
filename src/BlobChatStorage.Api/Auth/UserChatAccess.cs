namespace BlobChatStorage.Api.Auth;

public class UserChatAccess
{
    public string UserId { get; set; } = string.Empty;
    public string ChatId { get; set; } = string.Empty;
    public DateTime GrantedAt { get; set; } = DateTime.UtcNow;
}


