namespace BlobChatStorage.Api.Services;

public interface IUploadNotificationService
{
    /// <summary>
    /// Notyfikacja o postępie uploadu kawałka
    /// </summary>
    Task NotifyChunkUploadedAsync(string uploadId, int chunkNumber, int totalChunks, double progressPercent);

    /// <summary>
    /// Notyfikacja o rozpoczęciu finalizacji uploadu
    /// </summary>
    Task NotifyUploadFinalizingAsync(string uploadId);

    /// <summary>
    /// Notyfikacja o zakończeniu uploadu z sukcesem
    /// </summary>
    Task NotifyUploadCompletedAsync(string uploadId, string blobId, string fileName, string chatId);

    /// <summary>
    /// Notyfikacja o błędzie podczas uploadu
    /// </summary>
    Task NotifyUploadFailedAsync(string uploadId, string error);

    /// <summary>
    /// Notyfikacja o anulowaniu uploadu
    /// </summary>
    Task NotifyUploadCancelledAsync(string uploadId);

    /// <summary>
    /// Notyfikacja o gotowych miniaturkach
    /// </summary>
    Task NotifyThumbnailsGeneratedAsync(string chatId, string blobId, object[] thumbnails);

    /// <summary>
    /// Notyfikacja o nowym pliku w czacie (dla innych użytkowników)
    /// </summary>
    Task NotifyNewFileInChatAsync(string chatId, object fileInfo, string excludeConnectionId = "");
}