using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace BlobChatStorage.BlazorWasm.Services;

public class AuthStateProvider : AuthenticationStateProvider
{
    private readonly ITokenStore _store;

    public AuthStateProvider(ITokenStore store)
    {
        _store = store;
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => ReadStateAsync();

    private async Task<AuthenticationState> ReadStateAsync()
    {
        var (access, _) = await _store.GetAsync();
        if (string.IsNullOrWhiteSpace(access))
        {
            return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
        }
        // Minimal: tylko znacznik zalogowania; parsowanie claims można dodać później
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "user") }, "jwt");
        return new AuthenticationState(new ClaimsPrincipal(identity));
    }

    public void NotifyAuthChanged() => NotifyAuthenticationStateChanged(ReadStateAsync());
}


