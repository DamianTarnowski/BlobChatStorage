using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Services;
using Microsoft.AspNetCore.Identity;

namespace BlobChatStorage.Api.Auth;

public class IdentityAuthService : IAuthenticationService
{
    private readonly UserManager<IdentityUser> _userManager;
    private readonly SignInManager<IdentityUser> _signInManager;
    private readonly IJwtTokenService _jwt;
    private readonly AuthDbContext _authDb;

    public IdentityAuthService(UserManager<IdentityUser> userManager, SignInManager<IdentityUser> signInManager, IJwtTokenService jwt, AuthDbContext authDb)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _jwt = jwt;
        _authDb = authDb;
    }

    public async Task<AuthResult> LoginAsync(LoginRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user == null)
            return AuthResult.Failed("Invalid email or password");

        var ok = await _userManager.CheckPasswordAsync(user, request.Password);
        if (!ok)
            return AuthResult.Failed("Invalid email or password");

        var simple = await ToSimpleUser(user);
        var access = _jwt.GenerateAccessToken(simple);
        var refresh = _jwt.GenerateRefreshToken();
        // Minimalny in-memory refresh (można dodać tabelę w Identity w przyszłości)
        return AuthResult.Successful(new JwtResponse
        {
            AccessToken = access,
            RefreshToken = refresh,
            ExpiresAt = _jwt.GetTokenExpiration(access),
            User = new UserInfo
            {
                UserId = simple.UserId,
                Email = simple.Email,
                Name = simple.Name,
                Roles = simple.Roles,
                AllowedChats = simple.AllowedChats
            }
        });
    }

    public Task<AuthResult> RefreshTokenAsync(RefreshTokenRequest request)
    {
        // TODO: dodać persystencję refresh tokenów; na dziś odrzucamy i prosimy o ponowne logowanie
        return Task.FromResult(AuthResult.Failed("refresh_not_implemented"));
    }

    public Task<TokenValidationResult> ValidateTokenAsync(string token) => Task.FromResult(_jwt.ValidateToken(token));

    public Task<bool> RevokeRefreshTokenAsync(string refreshToken) => Task.FromResult(true);

    public async Task<SimpleUser?> GetUserByIdAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        return user == null ? null : await ToSimpleUser(user);
    }

    public async Task<AuthResult> RegisterAsync(string email, string password, string name, List<string>? allowedChats = null)
    {
        var user = new IdentityUser { UserName = email, Email = email };
        var res = await _userManager.CreateAsync(user, password);
        if (!res.Succeeded)
            return AuthResult.Failed(string.Join(", ", res.Errors.Select(e => e.Description)));

        // Auto-login
        return await LoginAsync(new LoginRequest { Email = email, Password = password });
    }

    private async Task<SimpleUser> ToSimpleUser(IdentityUser user)
    {
        var roles = (await _userManager.GetRolesAsync(user)).ToList();
        var allowed = _authDb.UserChatAccesses.Where(x => x.UserId == user.Id).Select(x => x.ChatId).ToList();
        return new SimpleUser
        {
            UserId = user.Id,
            Email = user.Email ?? string.Empty,
            Name = user.UserName ?? user.Email ?? user.Id,
            Roles = roles,
            AllowedChats = allowed
        };
    }
}


