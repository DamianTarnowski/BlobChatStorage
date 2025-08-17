using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

/// <summary>
/// Authentication service interface
/// </summary>
public interface IAuthenticationService
{
    /// <summary>
    /// Authenticate user with email/password
    /// </summary>
    Task<AuthResult> LoginAsync(LoginRequest request);
    
    /// <summary>
    /// Refresh access token using refresh token
    /// </summary>
    Task<AuthResult> RefreshTokenAsync(RefreshTokenRequest request);
    
    /// <summary>
    /// Validate JWT token
    /// </summary>
    Task<TokenValidationResult> ValidateTokenAsync(string token);
    
    /// <summary>
    /// Revoke refresh token (logout)
    /// </summary>
    Task<bool> RevokeRefreshTokenAsync(string refreshToken);
    
    /// <summary>
    /// Get user by ID (dla internal use)
    /// </summary>
    Task<SimpleUser?> GetUserByIdAsync(string userId);
    
    /// <summary>
    /// Register new user (temporary implementation)
    /// </summary>
    Task<AuthResult> RegisterAsync(string email, string password, string name, List<string>? allowedChats = null);
}