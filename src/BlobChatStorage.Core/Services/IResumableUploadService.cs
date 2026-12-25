using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Services;

public sealed record NewFile(BlobInfo Blob);
public sealed record ExistingFile(BlobInfo Blob);
public union CompletionResult(NewFile, ExistingFile, TransferRefusal);
public union PartResult(ChunkInfo, TransferRefusal);

/// <summary>Typed results for HTTP callers. A retry can recover a lost successful response.</summary>
public interface IResumableUploadService : IChunkedUploadService
{
    Task<PartResult> StorePartAsync(
        string uploadId, int number, Stream input, string? checksum = null, CancellationToken ct = default);

    Task<CompletionResult> CompleteAsync(string uploadId, CancellationToken ct = default, TimeSpan? lifetime = null);
}
