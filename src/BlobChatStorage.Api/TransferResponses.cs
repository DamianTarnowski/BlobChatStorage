using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Api;

internal static class TransferResponses
{
    internal static bool CanResume(UploadSession session) =>
        session.Status is UploadStatus.Initiated or UploadStatus.InProgress &&
        (session.ExpiresAt is null || session.ExpiresAt > DateTime.UtcNow);

    internal static TransferProgress Measure(UploadSession session)
    {
        var uploaded = session.Chunks.Where(c => c.IsUploaded).Select(c => c.ChunkNumber);
        if (TransferPlan.Create(session.TotalSize, session.ChunkSize) is TransferPlan plan)
            return plan.Measure(uploaded);

        // Sessions created before the receipt limit can still be completed.
        return new TransferProgress([.. uploaded],
            [.. session.Chunks.Where(c => !c.IsUploaded).Select(c => c.ChunkNumber)],
            session.Chunks.Where(c => c.IsUploaded).Sum(c => c.ChunkSize), session.TotalSize);
    }

    internal static IResult Status(UploadSession session)
    {
        var progress = Measure(session);
        return Results.Ok(new
        {
            session.UploadId,
            session.FileName,
            session.TotalSize,
            session.TotalChunks,
            session.ChunkSize,
            Status = session.Status.ToString(),
            Progress = $"{progress.UploadedChunks.Length}/{session.TotalChunks}",
            progress.UploadedChunks,
            progress.MissingChunks,
            progress.UploadedBytes,
            progress.Percent,
            CanResume = CanResume(session),
            session.CreatedAt,
            session.ExpiresAt,
            session.CompletedAt,
            session.FinalBlobId
        });
    }

    internal static IResult Ready(BlobInfo blob) => Results.Ok(new
    {
        BlobId = blob.Id,
        blob.FileName,
        blob.Size,
        Message = "Zapisano plik."
    });

    internal static IResult Reject(TransferRefusal error) => Results.Json(error, statusCode: error.Code switch
    {
        "unknown_upload" or "invalid_part" => StatusCodes.Status404NotFound,
        "closed_upload" or "part_conflict" or "layout_changed" => StatusCodes.Status409Conflict,
        "expired_upload" or "file_unavailable" => StatusCodes.Status410Gone,
        _ => StatusCodes.Status400BadRequest
    });

    internal static async Task NotifyAsync(ILogger logger, Func<Task> send)
    {
        try { await send(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A missed update must not turn a successful storage write into a failed transfer.
            logger.LogWarning("Pominięto powiadomienie o przesyłaniu ({Kind}).", ex.GetType().Name);
        }
    }
}
