using Microsoft.AspNetCore.SignalR;
using BlobChatStorage.Api.Hubs;

namespace BlobChatStorage.Api.Services;

public class UploadNotificationService : IUploadNotificationService
{
    private readonly IHubContext<UploadHub> _hubContext;

    public UploadNotificationService(IHubContext<UploadHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public async Task NotifyChunkUploadedAsync(string uploadId, int chunkNumber, int totalChunks)
    {
        var progressPercent = (double)(chunkNumber + 1) / totalChunks * 100;
        
        await _hubContext.Clients
            .Group($"upload_{uploadId}")
            .SendAsync("OnChunkUploaded", uploadId, chunkNumber, totalChunks, Math.Round(progressPercent, 1));
    }

    public async Task NotifyUploadFinalizingAsync(string uploadId)
    {
        await _hubContext.Clients
            .Group($"upload_{uploadId}")
            .SendAsync("OnUploadFinalizing", uploadId);
    }

    public async Task NotifyUploadCompletedAsync(string uploadId, string blobId, string fileName, string chatId)
    {
        // Notyfikuj o zakończeniu uploadu
        await _hubContext.Clients
            .Group($"upload_{uploadId}")
            .SendAsync("OnUploadCompleted", uploadId, blobId, fileName);

        // Notyfikuj o nowym pliku w czacie (wszystkich użytkowników w czacie)
        var fileInfo = new 
        { 
            BlobId = blobId, 
            FileName = fileName, 
            UploadedAt = DateTime.UtcNow,
            Type = "file"
        };

        await _hubContext.Clients
            .Group($"chat_{chatId}")
            .SendAsync("OnNewFileInChat", chatId, fileInfo);
    }

    public async Task NotifyUploadFailedAsync(string uploadId, string error)
    {
        await _hubContext.Clients
            .Group($"upload_{uploadId}")
            .SendAsync("OnUploadFailed", uploadId, error);
    }

    public async Task NotifyUploadCancelledAsync(string uploadId)
    {
        await _hubContext.Clients
            .Group($"upload_{uploadId}")
            .SendAsync("OnUploadCancelled", uploadId);
    }

    public async Task NotifyThumbnailsGeneratedAsync(string blobId, object[] thumbnails)
    {
        // Notyfikacja może być wysłana do wszystkich zainteresowanych
        // W przyszłości można dodać mapowanie blobId -> chatId
        await _hubContext.Clients
            .All
            .SendAsync("OnThumbnailsGenerated", blobId, thumbnails);
    }

    public async Task NotifyNewFileInChatAsync(string chatId, object fileInfo, string excludeConnectionId = "")
    {
        var clients = _hubContext.Clients.Group($"chat_{chatId}");
        
        if (!string.IsNullOrEmpty(excludeConnectionId))
        {
            clients = _hubContext.Clients.GroupExcept($"chat_{chatId}", excludeConnectionId);
        }

        await clients.SendAsync("OnNewFileInChat", chatId, fileInfo);
    }
}