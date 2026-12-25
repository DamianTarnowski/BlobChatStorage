using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.JSInterop;

namespace BlobChatStorage.BlazorWasm.Services;

public class AuthService
{
    private readonly HttpClient _http;
    private readonly ITokenStore _store;
    private readonly AuthStateProvider _authStateProvider;

    public AuthService(HttpClient http, ITokenStore store, AuthStateProvider authStateProvider)
    {
        _http = http;
        _store = store;
        _authStateProvider = authStateProvider;
    }

    public async Task<bool> LoginAsync(string email, string password)
    {
        using var resp = await _http.PostAsJsonAsync("/auth/login", new { email, password });
        if (!resp.IsSuccessStatusCode) return false;
        var json = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var access = root.GetProperty("accessToken").GetString();
        var refresh = root.TryGetProperty("refreshToken", out var value) ? value.GetString() : null;
        if (!string.IsNullOrEmpty(access))
        {
            await _store.SaveAsync(access, refresh);
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
            _authStateProvider.NotifyAuthChanged();
            return true;
        }
        return false;
    }

    public async Task LogoutAsync()
    {
        var tokens = await _store.GetAsync();
        if (!string.IsNullOrEmpty(tokens.refreshToken))
        {
            try { await _http.PostAsJsonAsync("/auth/logout", new { refreshToken = tokens.refreshToken }); } catch { }
        }
        await _store.ClearAsync();
        _http.DefaultRequestHeaders.Authorization = null;
        _authStateProvider.NotifyAuthChanged();
    }
}

public interface ITokenStore
{
    Task SaveAsync(string accessToken, string? refreshToken);
    Task<(string? accessToken, string? refreshToken)> GetAsync();
    Task ClearAsync();
}

public class AuthorizationMessageHandler : DelegatingHandler
{
    private readonly ITokenStore _store;

    public AuthorizationMessageHandler(ITokenStore store)
    {
        _store = store;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (access, _) = await _store.GetAsync();
        if (!string.IsNullOrWhiteSpace(access))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

public class LocalStorageTokenStore : ITokenStore
{
    private const string KeyAccess = "bcs_access";
    private const string KeyRefresh = "bcs_refresh";
    private readonly IJSRuntime _js;

    public LocalStorageTokenStore(IJSRuntime js)
    {
        _js = js;
    }

    public async Task SaveAsync(string accessToken, string? refreshToken)
    {
        try
        {
            if (string.IsNullOrEmpty(refreshToken))
                await _js.InvokeVoidAsync("localStorage.removeItem", KeyRefresh);
            else
                await _js.InvokeVoidAsync("localStorage.setItem", KeyRefresh, refreshToken);
            await _js.InvokeVoidAsync("localStorage.setItem", KeyAccess, accessToken);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("Przeglądarka nie zapisała danych logowania.", ex);
        }
    }

    public async Task<(string? accessToken, string? refreshToken)> GetAsync()
    {
        try
        {
            var access = await _js.InvokeAsync<string?>("localStorage.getItem", KeyAccess);
            var refresh = await _js.InvokeAsync<string?>("localStorage.getItem", KeyRefresh);
            return (access, refresh);
        }
        catch (JSException)
        {
            // Local storage can be disabled. Public pages remain available.
            return (null, null);
        }
    }

    public async Task ClearAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("localStorage.removeItem", KeyAccess);
            await _js.InvokeVoidAsync("localStorage.removeItem", KeyRefresh);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("Przeglądarka nie usunęła danych logowania.", ex);
        }
    }
}
