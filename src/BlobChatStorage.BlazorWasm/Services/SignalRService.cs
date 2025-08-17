using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Components;

namespace BlobChatStorage.BlazorWasm.Services;

public class SignalRService : IAsyncDisposable
{
    private readonly NavigationManager _nav;
    private readonly ITokenStore _store;
    private HubConnection? _hub;

    public event Action<string, int, int, double>? ChunkProgress;
    public event Action<string>? UploadFinalizing;
    public event Action<string, string, string>? UploadCompleted;
    public event Action<string, string>? UploadFailed;
    public event Action<string>? UploadCancelled;
    public event Action<string, object[]?>? ThumbnailsGenerated;
    public event Action<string, object?>? NewFileInChat;

    public SignalRService(NavigationManager nav, ITokenStore store)
    {
        _nav = nav;
        _store = store;
    }

    public async Task ConnectAsync()
    {
        if (_hub != null && _hub.State == HubConnectionState.Connected) return;
        var baseUri = new Uri(new Uri(_nav.BaseUri), "uploadHub");
        _hub = new HubConnectionBuilder()
            .WithUrl(baseUri, async options =>
            {
                var (access, _) = await _store.GetAsync();
                if (!string.IsNullOrEmpty(access))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(access);
                }
            })
            .WithAutomaticReconnect()
            .Build();

        _hub.On<string, int, int, double>("OnChunkUploaded", (uploadId, chunkNumber, totalChunks, progress) => ChunkProgress?.Invoke(uploadId, chunkNumber, totalChunks, progress));
        _hub.On<string>("OnUploadFinalizing", uploadId => UploadFinalizing?.Invoke(uploadId));
        _hub.On<string, string, string>("OnUploadCompleted", (uploadId, blobId, fileName) => UploadCompleted?.Invoke(uploadId, blobId, fileName));
        _hub.On<string, string>("OnUploadFailed", (uploadId, error) => UploadFailed?.Invoke(uploadId, error));
        _hub.On<string>("OnUploadCancelled", uploadId => UploadCancelled?.Invoke(uploadId));
        _hub.On<string, object[]?>("OnThumbnailsGenerated", (blobId, thumbs) => ThumbnailsGenerated?.Invoke(blobId, thumbs));
        _hub.On<string, object?>("OnNewFileInChat", (chatId, info) => NewFileInChat?.Invoke(chatId, info));

        await _hub.StartAsync();
    }

    public async Task JoinChatAsync(string chatId)
    {
        await EnsureConnectedAsync();
        await _hub!.InvokeAsync("JoinChatGroup", chatId);
    }

    public async Task LeaveChatAsync(string chatId)
    {
        if (_hub != null)
            await _hub.InvokeAsync("LeaveChatGroup", chatId);
    }

    public async Task JoinUploadAsync(string uploadId)
    {
        await EnsureConnectedAsync();
        await _hub!.InvokeAsync("JoinUploadGroup", uploadId);
    }

    private async Task EnsureConnectedAsync()
    {
        if (_hub == null || _hub.State != HubConnectionState.Connected)
            await ConnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub != null)
        {
            await _hub.DisposeAsync();
        }
    }
}


