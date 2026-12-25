namespace BlobChatStorage.Core.Services;

public sealed class StorageBusyException(IOException cause) : IOException("Magazyn jest zajęty.", cause);

/// <summary>Serialize writers for the same object without retaining a lock per upload.</summary>
internal static class StorageWrites<T>
{
    private static readonly SemaphoreSlim[] Gates =
        [.. Enumerable.Range(0, 257).Select(_ => new SemaphoreSlim(1, 1))];

    internal static async Task<IDisposable> EnterAsync(string id, CancellationToken ct = default)
    {
        var gate = Gates[(uint)StringComparer.Ordinal.GetHashCode(id) % Gates.Length];
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    // The local semaphore also prevents contention between waiting tasks
    // inside one process. A short-lived exclusive file handle covers other
    // processes using the same store. Only 256 empty lock files are needed.
    internal static async Task<IDisposable> EnterStoreAsync(string directory, string id, CancellationToken ct)
    {
        var bucket = Guid.TryParseExact(id, "D", out var guid) ? guid.ToString("N")[..2] : "00";
        var local = await EnterAsync(bucket, ct);
        try
        {
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, bucket + ".lck");
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var handle = File.OpenHandle(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return new StoreLease(handle, local);
                }
                catch (IOException) when (attempt < 120 && File.Exists(file))
                {
                    await Task.Delay(Math.Min(250, 10 * (attempt + 1)), ct);
                }
                catch (IOException ex) when (File.Exists(file))
                {
                    throw new StorageBusyException(ex);
                }
            }
        }
        catch
        {
            local.Dispose();
            throw;
        }
    }

    private sealed class StoreLease(IDisposable handle, IDisposable local) : IDisposable
    {
        public void Dispose()
        {
            try { handle.Dispose(); }
            finally { local.Dispose(); }
        }
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

/// <summary>Write beside the destination, then replace it only after the stream closes.</summary>
internal sealed class StagedFile(string directory, string suffix = "") : IDisposable
{
    internal string Name { get; } = Path.Combine(directory, $".{Guid.NewGuid():N}.part{suffix}");

    internal FileStream Create() =>
        new(Name, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal void Publish(string destination)
    {
        using (var handle = File.OpenHandle(Name, FileMode.Open, FileAccess.Write, FileShare.None))
            RandomAccess.FlushToDisk(handle);
        File.Move(Name, destination, overwrite: true);
        LocalStorageSync.DirectoryEntry(Path.GetDirectoryName(Path.GetFullPath(destination))!);
    }

    public void Dispose() => TryDelete(Name);

    // SaveChanges can fail after commit. If the second query also fails,
    // keep the candidate and let the caller report the original error.
    internal static async Task DiscardUnreferencedAsync(Func<Task<bool>> referenced, params IEnumerable<string> paths)
    {
        try
        {
            if (!await referenced())
                foreach (var path in paths) TryDelete(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"Nie potwierdzono stanu zapisu pliku ({ex.GetType().Name}).");
        }
    }

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Nie usunięto pliku tymczasowego ({ex.GetType().Name}).");
        }
    }
}
