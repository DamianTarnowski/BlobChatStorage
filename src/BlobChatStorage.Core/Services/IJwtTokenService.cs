using BlobChatStorage.Core.Models;
using System.Security.Claims;

namespace BlobChatStorage.Core.Services;

/// <summary>
/// Service dla JWT token operations
/// </summary>
public interface IJwtTokenService
{
    /// <summary>
    /// Generate JWT access token dla user
    /// </summary>
    string GenerateAccessToken(SimpleUser user);
    
    /// <summary>
    /// Generate refresh token
    /// </summary>
    string GenerateRefreshToken();
    
    /// <summary>
    /// Validate JWT token and extract claims
    /// </summary>
    Models.TokenValidationResult ValidateToken(string token);
    
    /// <summary>
    /// Extract claims from token without validation (dla expired tokens)
    /// </summary>
    ClaimsPrincipal? GetPrincipalFromToken(string token);
    
    /// <summary>
    /// Get token expiration time
    /// </summary>
    DateTime GetTokenExpiration(string token);
    
    /// <summary>
    /// Check if user has access to specific chat
    /// </summary>
    bool HasChatAccess(ClaimsPrincipal principal, string chatId);
    
    /// <summary>
    /// Check if user has specific role
    /// </summary>
    bool HasRole(ClaimsPrincipal principal, string role);
    
    /// <summary>
    /// Extract user ID from claims
    /// </summary>
    string? GetUserId(ClaimsPrincipal principal);
    
    /// <summary>
    /// Extract allowed chats from claims
    /// </summary>
    List<string> GetAllowedChats(ClaimsPrincipal principal);
}