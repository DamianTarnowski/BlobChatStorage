namespace BlobChatStorage.Core.Models;

public sealed record TransferRefusal(string Code, string Message);
public union PlanResult(TransferPlan, TransferRefusal);

/// <summary>Zero-based parts shared by the API, local store and clients.</summary>
public sealed class TransferPlan
{
    public const int DefaultChunkSize = 4 * 1024 * 1024;

    // Each part has its own persistent receipt. Bound the number of receipts
    // before allocating rows or creating a directory.
    public const int MaxParts = 16_384;

    public long TotalBytes { get; }
    public long ChunkSize { get; }
    public int Count { get; }

    private TransferPlan(long totalBytes, long chunkSize, int count) =>
        (TotalBytes, ChunkSize, Count) = (totalBytes, chunkSize, count);

    public static PlanResult Create(long totalBytes, long chunkSize = DefaultChunkSize)
    {
        if (totalBytes <= 0)
            return new TransferRefusal("empty_file", "Wybierz niepusty plik.");
        if (chunkSize <= 0)
            return new TransferRefusal("invalid_chunk_size", "Rozmiar części musi być dodatni.");

        // Avoid floating point rounding and overflow in (size + step - 1).
        long count = 1 + (totalBytes - 1) / chunkSize;
        if (count > MaxParts)
            return new TransferRefusal("too_many_parts", $"Wybierz większą część. Limit wynosi {MaxParts} części.");
        return new TransferPlan(totalBytes, chunkSize, (int)count);
    }

    public long SizeOf(int number)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(number, Count);
        return Math.Min(ChunkSize, TotalBytes - number * ChunkSize);
    }

    public TransferProgress Measure(IEnumerable<int> receipts)
    {
        var received = receipts.Where(i => i >= 0 && i < Count).Distinct().Order().ToArray();
        var missing = Enumerable.Range(0, Count).Except(received).ToArray();
        return new TransferProgress(received, missing, received.Sum(SizeOf), TotalBytes);
    }

    // Existing service methods expose a throwing API. HTTP and UI callers
    // inspect PlanResult directly so a refusal has its own code and message.
    internal static TransferPlan Require(long totalBytes, long chunkSize) => Create(totalBytes, chunkSize) switch
    {
        TransferPlan plan => plan,
        TransferRefusal refusal => throw new ArgumentException(refusal.Message),
        null => throw new InvalidOperationException("Brak wyniku planowania.")
    };
}

public sealed record TransferProgress(
    int[] UploadedChunks, int[] MissingChunks, long UploadedBytes, long TotalBytes)
{
    public bool Complete => MissingChunks.Length == 0 && UploadedBytes == TotalBytes;
    public double Percent => Complete ? 100 : TotalBytes <= 0 ? 0
        : Math.Min(99.9, Math.Round(100d * UploadedBytes / TotalBytes, 1));
}
