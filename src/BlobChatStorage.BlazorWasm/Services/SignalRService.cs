using Microsoft.AspNetCore.SignalR.Client;

namespace BlobChatStorage.BlazorWasm.Services;

public sealed class SignalRService(HttpClient http, ITokenStore store) : IAsyncDisposable
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly HashSet<string> _chats = [];
    private readonly HashSet<string> _uploads = [];
    private HubConnection? _hub;
    private bool _disposed;

    public event Action<string, int, int, double>? ChunkProgress;
    public event Action<string>? UploadFinalizing;
    public event Action<string, string, string>? UploadCompleted;
    public event Action<string, string>? UploadFailed;
    public event Action<string>? UploadCancelled;
    public event Action<string, object[]?>? ThumbnailsGenerated;
    public event Action<string, object?>? NewFileInChat;

    private HubConnection Create()
    {
        var url = new Uri(http.BaseAddress!, "uploadHub");
        var hub = new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.AccessTokenProvider = async () => (await store.GetAsync()).accessToken;
            })
            .WithAutomaticReconnect()
            .Build();

        hub.On<string, int, int, double>("OnChunkUploaded", (uploadId, chunkNumber, totalChunks, progress) => ChunkProgress?.Invoke(uploadId, chunkNumber, totalChunks, progress));
        hub.On<string>("OnUploadFinalizing", uploadId => UploadFinalizing?.Invoke(uploadId));
        hub.On<string, string, string>("OnUploadCompleted", (uploadId, blobId, fileName) => UploadCompleted?.Invoke(uploadId, blobId, fileName));
        hub.On<string, string>("OnUploadFailed", (uploadId, error) => UploadFailed?.Invoke(uploadId, error));
        hub.On<string>("OnUploadCancelled", uploadId => UploadCancelled?.Invoke(uploadId));
        hub.On<string, object[]?>("OnThumbnailsGenerated", (blobId, thumbs) => ThumbnailsGenerated?.Invoke(blobId, thumbs));
        hub.On<string, object?>("OnNewFileInChat", (chatId, info) => NewFileInChat?.Invoke(chatId, info));
        hub.Reconnected += _ => RestoreGroupsAsync(hub);
        return hub;
    }

    private async Task RestoreGroupsAsync(HubConnection hub)
    {
        await _transition.WaitAsync();
        try
        {
            if (_disposed || hub != _hub) return;
            foreach (var chat in _chats)
                await hub.InvokeAsync("JoinChatGroup", chat);
            foreach (var upload in _uploads)
                await hub.InvokeAsync("JoinUploadGroup", upload);
        }
        finally { _transition.Release(); }
    }

    public Task ConnectAsync() => ChangeAsync(null);

    public Task JoinChatAsync(string chatId) => ChangeAsync(new("JoinChatGroup", chatId, _chats));

    public Task JoinUploadAsync(string uploadId) => ChangeAsync(new("JoinUploadGroup", uploadId, _uploads));

    public Task LeaveChatAsync(string chatId) => LeaveAsync(new("LeaveChatGroup", chatId, _chats));

    public Task LeaveUploadAsync(string uploadId) => LeaveAsync(new("LeaveUploadGroup", uploadId, _uploads));

    private async Task LeaveAsync(GroupCommand command)
    {
        await _transition.WaitAsync();
        try
        {
            if (command.Groups.Remove(command.Id) && _hub is { State: HubConnectionState.Connected } hub)
                await hub.InvokeAsync(command.Method, command.Id);
        }
        finally { _transition.Release(); }
    }

    private sealed record GroupCommand(string Method, string Id, HashSet<string> Groups);

    private async Task ChangeAsync(GroupCommand? command)
    {
        await _transition.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var hub = _hub ??= Create();
            if (hub.State == HubConnectionState.Disconnected)
            {
                await hub.StartAsync();
                foreach (var chat in _chats)
                    await hub.InvokeAsync("JoinChatGroup", chat);
                foreach (var upload in _uploads)
                    await hub.InvokeAsync("JoinUploadGroup", upload);
            }
            if (command is null || command.Groups.Contains(command.Id)) return;
            if (hub.State == HubConnectionState.Connected)
                await hub.InvokeAsync(command.Method, command.Id);
            command.Groups.Add(command.Id);
        }
        finally { _transition.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        HubConnection? hub;
        await _transition.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            hub = _hub;
            _hub = null;
            _chats.Clear();
            _uploads.Clear();
        }
        finally { _transition.Release(); }
        if (hub is not null) await hub.DisposeAsync();
    }
}
