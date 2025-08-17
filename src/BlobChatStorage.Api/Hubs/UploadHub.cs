using Microsoft.AspNetCore.SignalR;

namespace BlobChatStorage.Api.Hubs;

public class UploadHub : Hub
{
    /// <summary>
    /// Klient dołącza do grupy uploadu dla śledzenia postępu
    /// </summary>
    public async Task JoinUploadGroup(string uploadId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, $"upload_{uploadId}");
    }

    /// <summary>
    /// Klient opuszcza grupę uploadu
    /// </summary>
    public async Task LeaveUploadGroup(string uploadId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"upload_{uploadId}");
    }

    /// <summary>
    /// Klient dołącza do grupy czatu dla notyfikacji o plikach
    /// </summary>
    public async Task JoinChatGroup(string chatId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, $"chat_{chatId}");
    }

    /// <summary>
    /// Klient opuszcza grupę czatu
    /// </summary>
    public async Task LeaveChatGroup(string chatId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"chat_{chatId}");
    }

    /// <summary>
    /// Obsługa rozłączenia klienta
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        // SignalR automatycznie usuwa z grup
        await base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Interfejs dla klientów SignalR - definiuje metody które serwer może wywołać na kliencie
/// </summary>
public interface IUploadClient
{
    /// <summary>
    /// Notyfikacja o postępie uploadu kawałka
    /// </summary>
    Task OnChunkUploaded(string uploadId, int chunkNumber, int totalChunks, double progressPercent);

    /// <summary>
    /// Notyfikacja o rozpoczęciu finalizacji uploadu
    /// </summary>
    Task OnUploadFinalizing(string uploadId);

    /// <summary>
    /// Notyfikacja o zakończeniu uploadu z sukcesem
    /// </summary>
    Task OnUploadCompleted(string uploadId, string blobId, string fileName);

    /// <summary>
    /// Notyfikacja o błędzie podczas uploadu
    /// </summary>
    Task OnUploadFailed(string uploadId, string error);

    /// <summary>
    /// Notyfikacja o anulowaniu uploadu
    /// </summary>
    Task OnUploadCancelled(string uploadId);

    /// <summary>
    /// Notyfikacja o gotowych miniaturkach
    /// </summary>
    Task OnThumbnailsGenerated(string blobId, object[] thumbnails);

    /// <summary>
    /// Notyfikacja o nowym pliku w czacie (dla innych użytkowników)
    /// </summary>
    Task OnNewFileInChat(string chatId, object fileInfo);
}