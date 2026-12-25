using BlobChatStorage.Core.Models;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace BlobChatStorage.Core.Services;

/// <summary>
/// Simple authentication service z in-memory user store
/// W production można zastąpić przez database-backed implementation
/// </summary>
public class SimpleAuthenticationService : IAuthenticationService
{
    private readonly IJwtTokenService _jwtTokenService;
    private readonly ConcurrentDictionary<string, SimpleUser> _users; // UserId -> User
    private readonly ConcurrentDictionary<string, SimpleUser> _usersByEmail; // Email -> User
    private readonly ConcurrentDictionary<string, string> _refreshTokens; // RefreshToken -> UserId

    public SimpleAuthenticationService(IJwtTokenService jwtTokenService)
    {
        _jwtTokenService = jwtTokenService;
        _users = new ConcurrentDictionary<string, SimpleUser>();
        _usersByEmail = new ConcurrentDictionary<string, SimpleUser>();
        _refreshTokens = new ConcurrentDictionary<string, string>();
        
        // Initialize with demo users dla testing
        InitializeDemoUsers();
    }

    public async Task<AuthResult> LoginAsync(LoginRequest request)
    {
        await Task.Delay(100); // Simulate async operation + slight delay against timing attacks
        
        if (!_usersByEmail.TryGetValue(request.Email.ToLowerInvariant(), out var userFromEmail))
        {
            return AuthResult.Failed("Invalid email or password");
        }

        if (!_users.TryGetValue(userFromEmail.UserId, out var user))
        {
            return AuthResult.Failed("User not found in main dictionary");
        }

        if (!user.IsActive)
        {
            return AuthResult.Failed("Account is deactivated");
        }

        if (!VerifyPassword(request.Password, user.PasswordHash))
        {
            return AuthResult.Failed("Invalid email or password");
        }

        // Check chat access if specific chatId requested
        if (!string.IsNullOrEmpty(request.ChatId))
        {
            if (!user.AllowedChats.Contains(request.ChatId) && !user.Roles.Contains(Roles.Admin))
            {
                return AuthResult.Failed($"Access denied to chat: {request.ChatId}");
            }
        }

        // Generate tokens
        var userWithRoles = await GetUserByIdAsync(user.UserId);
        if (userWithRoles is null)
            return AuthResult.Failed("Nie udało się odczytać konta użytkownika.");
        var accessToken = _jwtTokenService.GenerateAccessToken(userWithRoles);
        var refreshToken = _jwtTokenService.GenerateRefreshToken();
        
        // Store refresh token
        _refreshTokens.TryRemove(user.RefreshToken ?? "", out _); // Remove old refresh token
        _refreshTokens[refreshToken] = user.UserId;
        
        // Update user with new refresh token
        user.RefreshToken = refreshToken;
        user.RefreshTokenExpiresAt = DateTime.UtcNow.AddDays(30);

        var response = new JwtResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = _jwtTokenService.GetTokenExpiration(accessToken),
            User = new UserInfo
            {
                UserId = user.UserId,
                Email = user.Email,
                Name = user.Name,
                Roles = user.Roles,
                AllowedChats = user.AllowedChats
            }
        };

        return AuthResult.Successful(response);
    }

    public async Task<AuthResult> RefreshTokenAsync(RefreshTokenRequest request)
    {
        await Task.Delay(50); // Simulate async operation

        if (!_refreshTokens.TryGetValue(request.RefreshToken, out var userId))
        {
            return AuthResult.Failed("Invalid refresh token");
        }

        if (!_users.TryGetValue(userId, out var user))
        {
            return AuthResult.Failed("User not found");
        }

        if (!user.IsActive)
        {
            return AuthResult.Failed("Account is deactivated");
        }

        if (user.RefreshToken != request.RefreshToken)
        {
            return AuthResult.Failed("Invalid refresh token");
        }

        if (user.RefreshTokenExpiresAt == null || user.RefreshTokenExpiresAt <= DateTime.UtcNow)
        {
            return AuthResult.Failed("Refresh token expired");
        }

        // Generate new tokens
        var newAccessToken = _jwtTokenService.GenerateAccessToken(user);
        var newRefreshToken = _jwtTokenService.GenerateRefreshToken();
        
        // Update refresh token
        _refreshTokens.TryRemove(request.RefreshToken, out _);
        _refreshTokens[newRefreshToken] = userId;
        
        user.RefreshToken = newRefreshToken;
        user.RefreshTokenExpiresAt = DateTime.UtcNow.AddDays(30);

        var response = new JwtResponse
        {
            AccessToken = newAccessToken,
            RefreshToken = newRefreshToken,
            ExpiresAt = _jwtTokenService.GetTokenExpiration(newAccessToken),
            User = new UserInfo
            {
                UserId = user.UserId,
                Email = user.Email,
                Name = user.Name,
                Roles = user.Roles,
                AllowedChats = user.AllowedChats
            }
        };

        return AuthResult.Successful(response);
    }

    public async Task<TokenValidationResult> ValidateTokenAsync(string token)
    {
        await Task.Delay(10); // Simulate async operation
        return _jwtTokenService.ValidateToken(token);
    }

    public async Task<bool> RevokeRefreshTokenAsync(string refreshToken)
    {
        await Task.Delay(10); // Simulate async operation
        
        if (_refreshTokens.TryRemove(refreshToken, out var userId))
        {
            if (_users.TryGetValue(userId, out var user))
            {
                user.RefreshToken = null;
                user.RefreshTokenExpiresAt = null;
            }
            return true;
        }
        
        return false;
    }

    public async Task<SimpleUser?> GetUserByIdAsync(string userId)
    {
        await Task.Delay(10); // Simulate async operation
        _users.TryGetValue(userId, out var user);
        return user;
    }

    public async Task<AuthResult> RegisterAsync(string email, string password, string name, List<string>? allowedChats = null)
    {
        await Task.Delay(100); // Simulate async operation
        
        var normalizedEmail = email.ToLowerInvariant();
        
        if (_usersByEmail.ContainsKey(normalizedEmail))
        {
            return AuthResult.Failed("User with this email already exists");
        }

        if (password.Length < 6)
        {
            return AuthResult.Failed("Password must be at least 6 characters long");
        }

        var user = new SimpleUser
        {
            UserId = Guid.NewGuid().ToString(),
            Email = email,
            Name = name,
            PasswordHash = HashPassword(password),
            Roles = new List<string> { Roles.User },
            AllowedChats = allowedChats ?? new List<string>(),
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };

        _users[user.UserId] = user;
        _usersByEmail[normalizedEmail] = user;

        // Auto-login after registration
        var loginRequest = new LoginRequest { Email = email, Password = password };
        return await LoginAsync(loginRequest);
    }

    /// <summary>
    /// Hash password using SHA256 (w production użyj bcrypt lub Argon2)
    /// </summary>
    private static string HashPassword(string password)
    {
        using var sha256 = SHA256.Create();
        var hashedBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));
        return Convert.ToBase64String(hashedBytes);
    }

    /// <summary>
    /// Verify password against hash
    /// </summary>
    private static bool VerifyPassword(string password, string hash)
    {
        var passwordHash = HashPassword(password);
        return passwordHash == hash;
    }

    /// <summary>
    /// Initialize demo users dla testing
    /// </summary>
    private void InitializeDemoUsers()
    {
        var demoUsers = new[]
        {
            new SimpleUser
            {
                UserId = "user1",
                Email = "admin@demo.com",
                Name = "Admin User",
                PasswordHash = HashPassword("admin123"),
                Roles = new List<string> { "admin" },
                AllowedChats = new List<string>(), // Admin ma dostęp do wszystkich
                IsActive = true
            },
            new SimpleUser
            {
                UserId = "user2", 
                Email = "user@demo.com",
                Name = "Regular User",
                PasswordHash = HashPassword("user123"),
                Roles = new List<string> { "user" },
                AllowedChats = new List<string> { "demo-chat", "test-chat", "public-chat" },
                IsActive = true
            },
            new SimpleUser
            {
                UserId = "user3",
                Email = "readonly@demo.com", 
                Name = "ReadOnly User",
                PasswordHash = HashPassword("readonly123"),
                Roles = new List<string> { "readonly" },
                AllowedChats = new List<string> { "demo-chat" },
                IsActive = true
            }
        };

        foreach (var user in demoUsers)
        {
            _users[user.UserId] = user;
            _usersByEmail[user.Email.ToLowerInvariant()] = user;
        }
    }
}

/// <summary>
/// Extension methods dla user management
/// </summary>
public static class SimpleAuthenticationServiceExtensions
{
    /// <summary>
    /// Add new chat access dla user
    /// </summary>
    public static async Task<bool> AddChatAccessAsync(this SimpleAuthenticationService service, string userId, string chatId)
    {
        var user = await service.GetUserByIdAsync(userId);
        if (user != null && !user.AllowedChats.Contains(chatId))
        {
            user.AllowedChats.Add(chatId);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Remove chat access dla user
    /// </summary>
    public static async Task<bool> RemoveChatAccessAsync(this SimpleAuthenticationService service, string userId, string chatId)
    {
        var user = await service.GetUserByIdAsync(userId);
        if (user != null)
        {
            return user.AllowedChats.Remove(chatId);
        }
        return false;
    }
}