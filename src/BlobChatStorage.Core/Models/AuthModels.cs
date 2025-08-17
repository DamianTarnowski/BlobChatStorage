using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace BlobChatStorage.Core.Models;

/// <summary>
/// Request model dla login
/// </summary>
public class LoginRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;
    
    [Required]
    [MinLength(6)]
    public string Password { get; set; } = string.Empty;
    
    /// <summary>
    /// Optional - specific chat ID for scoped access
    /// </summary>
    public string? ChatId { get; set; }
}

/// <summary>
/// JWT token response
/// </summary>
public class JwtResponse
{
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string TokenType { get; set; } = "Bearer";
    public UserInfo User { get; set; } = new();
}

/// <summary>
/// Refresh token request
/// </summary>
public class RefreshTokenRequest
{
    [Required]
    public string RefreshToken { get; set; } = string.Empty;
}

/// <summary>
/// User information w token response
/// </summary>
public class UserInfo
{
    public string UserId { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new();
    public List<string> AllowedChats { get; set; } = new();
}

/// <summary>
/// Claims stored w JWT token
/// </summary>
public static class CustomClaims
{
    public const string UserId = "user_id";
    public const string Email = "email";
    public const string Name = "name";
    public const string Role = "role";
    public const string AllowedChats = "allowed_chats";
    public const string TokenType = "token_type";
    public const string JwtId = "jti";
}

/// <summary>
/// User roles
/// </summary>
public static class Roles
{
    public const string Admin = "admin";
    public const string User = "user";
    public const string ChatModerator = "chat_moderator";
    public const string ReadOnly = "readonly";
}

public class EphemeralOptions
{
    public bool EnableDefaultExpiry { get; set; } = false;
    public TimeSpan DefaultTtl { get; set; } = TimeSpan.Zero; // np. 24h
    public TimeSpan SoftDeleteGracePeriod { get; set; } = TimeSpan.FromDays(7);
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(15);
    public bool EnableAutoCleanup { get; set; } = false;
    public bool PhysicalDeleteOnCleanup { get; set; } = false;
}

/// <summary>
/// Authentication result
/// </summary>
public class AuthResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public JwtResponse? TokenData { get; set; }
    
    public static AuthResult Successful(JwtResponse tokenData) => new()
    {
        Success = true,
        TokenData = tokenData
    };
    
    public static AuthResult Failed(string errorMessage) => new()
    {
        Success = false,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// Token validation result
/// </summary>
public class TokenValidationResult
{
    public bool IsValid { get; set; }
    public string? UserId { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<string> AllowedChats { get; set; } = new();
    public string? ErrorMessage { get; set; }
    public DateTime? ExpiresAt { get; set; }
    
    public static TokenValidationResult Valid(string userId, List<string> roles, List<string> allowedChats, DateTime expiresAt) => new()
    {
        IsValid = true,
        UserId = userId,
        Roles = roles,
        AllowedChats = allowedChats,
        ExpiresAt = expiresAt
    };
    
    public static TokenValidationResult Invalid(string errorMessage) => new()
    {
        IsValid = false,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// Simplified user model dla authentication
/// Może być zastąpione przez bardziej complex user system
/// </summary>
public class SimpleUser
{
    public string UserId { get; set; } = Guid.NewGuid().ToString();
    public string Email { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new() { "user" };
    public List<string> AllowedChats { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;
    public string? RefreshToken { get; set; }
    public DateTime? RefreshTokenExpiresAt { get; set; }
}