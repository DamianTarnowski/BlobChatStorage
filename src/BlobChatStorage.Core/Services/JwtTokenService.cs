using BlobChatStorage.Core.Models;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlobChatStorage.Core.Services;

/// <summary>
/// JWT Token Service implementation
/// </summary>
public class JwtTokenService : IJwtTokenService
{
    private readonly string _secretKey;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly TimeSpan _accessTokenExpiry;
    private readonly TimeSpan _refreshTokenExpiry;
    private readonly JwtSecurityTokenHandler _tokenHandler;

    public JwtTokenService(string secretKey, string issuer = "BlobChatStorage", string audience = "BlobChatStorage.Users")
    {
        _secretKey = secretKey ?? throw new ArgumentNullException(nameof(secretKey));
        _issuer = issuer;
        _audience = audience;
        _accessTokenExpiry = TimeSpan.FromHours(1); // Access token valid dla 1 hour
        _refreshTokenExpiry = TimeSpan.FromDays(30); // Refresh token valid dla 30 days
        _tokenHandler = new JwtSecurityTokenHandler();
    }

    public string GenerateAccessToken(SimpleUser user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(CustomClaims.UserId, user.UserId),
            new(CustomClaims.Name, user.Name),
            new(CustomClaims.TokenType, "access"),
            new(JwtRegisteredClaimNames.Sub, user.UserId),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Iat, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
        };

        // Add roles
        foreach (var role in user.Roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role)); // Standard claim dla autoryzacji
        }

        // Add allowed chats as individual claims
        if (user.AllowedChats.Any())
        {
            foreach (var chatId in user.AllowedChats)
            {
                claims.Add(new Claim("chat_access", chatId));
            }
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.Add(_accessTokenExpiry),
            SigningCredentials = credentials,
            Issuer = _issuer,
            Audience = _audience
        };

        var token = _tokenHandler.CreateToken(tokenDescriptor);
        return _tokenHandler.WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        var randomBytes = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomBytes);
        return Convert.ToBase64String(randomBytes);
    }

    public Models.TokenValidationResult ValidateToken(string token)
    {
        try
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secretKey));
            
            var validationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidateIssuer = true,
                ValidIssuer = _issuer,
                ValidateAudience = true,
                ValidAudience = _audience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1) // Allow 1 minute clock skew
            };

            var principal = _tokenHandler.ValidateToken(token, validationParameters, out var validatedToken);

            var userId = GetUserId(principal);
            if (string.IsNullOrEmpty(userId))
            {
                return Models.TokenValidationResult.Invalid("Invalid user ID w token");
            }

            var roles = principal.FindAll(CustomClaims.Role).Select(c => c.Value).ToList();
            var allowedChats = GetAllowedChats(principal);
            var expiresAt = validatedToken.ValidTo;

            return Models.TokenValidationResult.Valid(userId, roles, allowedChats, expiresAt);
        }
        catch (SecurityTokenExpiredException)
        {
            return Models.TokenValidationResult.Invalid("Token expired");
        }
        catch (SecurityTokenInvalidSignatureException)
        {
            return Models.TokenValidationResult.Invalid("Invalid token signature");
        }
        catch (SecurityTokenValidationException ex)
        {
            return Models.TokenValidationResult.Invalid($"Token validation failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            return Models.TokenValidationResult.Invalid($"Token validation error: {ex.Message}");
        }
    }

    public ClaimsPrincipal? GetPrincipalFromToken(string token)
    {
        try
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secretKey));
            
            var validationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidateIssuer = true,
                ValidIssuer = _issuer,
                ValidateAudience = true,
                ValidAudience = _audience,
                ValidateLifetime = false, // Don't validate expiration dla refresh scenarios
                ClockSkew = TimeSpan.Zero
            };

            var principal = _tokenHandler.ValidateToken(token, validationParameters, out _);
            return principal;
        }
        catch
        {
            return null;
        }
    }

    public DateTime GetTokenExpiration(string token)
    {
        try
        {
            var jsonToken = _tokenHandler.ReadJwtToken(token);
            return jsonToken.ValidTo;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    public bool HasChatAccess(ClaimsPrincipal principal, string chatId)
    {
        if (HasRole(principal, Roles.Admin))
        {
            return true;
        }

        var chatAccessClaims = principal.FindAll("chat_access").ToList();

        // Sprawdź, czy chat_access jest pojedynczą wartością, czy tablicą JSON
        if (chatAccessClaims.Count == 1 && chatAccessClaims[0].Value.StartsWith("["))
        {
            try
            {
                var chats = JsonSerializer.Deserialize<List<string>>(chatAccessClaims[0].Value);
                return chats?.Contains(chatId) ?? false;
            }
            catch
            {
                return false; // Błąd deserializacji
            }
        }

        // Sprawdź standardowe, indywidualne oświadczenia
        return chatAccessClaims.Any(c => c.Value == chatId);
    }

    public bool HasRole(ClaimsPrincipal principal, string role)
    {
        return principal.IsInRole(role) || 
               principal.HasClaim(CustomClaims.Role, role);
    }

    public string? GetUserId(ClaimsPrincipal principal)
    {
        return principal.FindFirst(CustomClaims.UserId)?.Value ??
               principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ??
               principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
    }

    public List<string> GetAllowedChats(ClaimsPrincipal principal)
    {
        return principal.FindAll("chat_access").Select(c => c.Value).ToList();
    }
}

/// <summary>
/// Configuration class dla JWT settings
/// </summary>
public class JwtSettings
{
    public string SecretKey { get; set; } = string.Empty;
    public string Issuer { get; set; } = "BlobChatStorage";
    public string Audience { get; set; } = "BlobChatStorage.Users";
    public int AccessTokenExpiryMinutes { get; set; } = 60;
    public int RefreshTokenExpiryDays { get; set; } = 30;
}