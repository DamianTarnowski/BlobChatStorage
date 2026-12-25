using System.Threading.Channels;
using BlobChatStorage.Core.Services;

namespace BlobChatStorage.Api.Services;

/// <summary>
/// A durable local inbox. Only the id, stage and retry count are persisted.
/// The channel is a wake-up hint. Process death releases exclusive handles,
/// including a producer's handle held across the metadata commit.
/// </summary>
public sealed class ProcessingJournal : IBlobProcessingJournal
{
    private readonly string _directory;
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
    private readonly Channel<bool> _encode = Channel.CreateBounded<bool>(1);

    public ProcessingJournal(string storagePath)
    {
        _directory = Path.Combine(storagePath, ".processing");
        Directory.CreateDirectory(_directory);
        LocalStorageSync.DirectoryEntry(storagePath);
    }

    public IDisposable Stage(string id)
    {
        var path = Path.Combine(_directory, Guid.ParseExact(id, "D").ToString("D") + ".work");
        // Unix opens a path before taking the exclusive advisory lock.
        // Keep it outside the worker's glob until we hold the lock.
        var staging = OperatingSystem.IsWindows() ? path : Path.ChangeExtension(path, ".stage");
        var file = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            file.WriteByte(0);
            file.Flush(flushToDisk: true);
            if (staging != path) File.Move(staging, path);
            LocalStorageSync.DirectoryEntry(_directory);
            return new Writer(file, _wake.Writer);
        }
        catch
        {
            file.Dispose();
            if (staging != path) File.Delete(staging);
            throw;
        }
    }

    private sealed class Writer(FileStream file, ChannelWriter<bool> wake) : IDisposable
    {
        public void Dispose()
        {
            file.Dispose();
            wake.TryWrite(true);
        }
    }

    internal string[] Pending() => [.. Directory.EnumerateFiles(_directory, "*.work")
        .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out _))];

    internal void WakeEncoder() => _encode.Writer.TryWrite(true);

    internal async Task WaitAsync(bool encode, CancellationToken ct)
    {
        using var cycle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cycle.CancelAfter(TimeSpan.FromSeconds(4));
        try { await (encode ? _encode : _wake).Reader.ReadAsync(cycle.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }

    internal static Work? Claim(string path)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; } // Another process is still publishing or processing.
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && !File.Exists(path)) { return null; }
        try
        {
            int state = file.ReadByte();
            if (state < 0 || state > 12) state = 3; // Unreadable state goes to the failed queue.
            var work = new Work(file, state);
            if (work.Finished || work.Parked || work.Waiting)
            {
                work.Dispose();
                return null;
            }
            return work;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // One byte encodes the stage and its consecutive failures. A retry of
    // an interrupted stage must be idempotent. Never retry a failed item forever.
    internal sealed class Work(FileStream file, int state) : IDisposable
    {
        private const int Attempts = 3;
        private const int Stages = 3;
        public string Id => Path.GetFileNameWithoutExtension(file.Name);
        public int Stage => state / (Attempts + 1);
        public bool Finished => Stage >= Stages;
        public bool ReadyForEncoder => Stage == 2;
        private int Failures => state % (Attempts + 1);
        public bool Parked => !Finished && Failures == Attempts;
        public bool Waiting => Failures > 0 && File.GetLastWriteTimeUtc(file.SafeFileHandle) >
            DateTime.UtcNow.AddSeconds(Failures == 1 ? -5 : -30);

        // Charge before entering a native tool. Even an ungraceful exit counts.
        private bool _executing;
        public void BeginAttempt()
        {
            Save(state + 1);
            _executing = true;
        }

        public void Interrupted()
        {
            if (_executing) Save(state - 1);
            _executing = false;
        }

        public void Next()
        {
            Save((Stage + 1) * (Attempts + 1));
            _executing = false;
        }

        public void Complete()
        {
            Save(Stages * (Attempts + 1));
            _executing = false;
        }

        private void Save(int next)
        {
            file.Position = 0;
            file.WriteByte(checked((byte)next));
            file.Flush(flushToDisk: true);
            state = next;
        }

        public void Dispose()
        {
            var path = file.Name;
            try
            {
                // A failed transcode may itself have lasted longer than its delay.
                // Start the backoff here. A hard exit still leaves the earlier timestamp.
                if (_executing && !Finished && !Parked)
                    File.SetLastWriteTimeUtc(file.SafeFileHandle, DateTime.UtcNow);
            }
            finally { file.Dispose(); }
            try
            {
                if (Finished) File.Delete(path);
                else if (Parked) File.Move(path, Path.ChangeExtension(path, ".failed"), overwrite: true);
            }
            catch (FileNotFoundException) { } // Another process acknowledged it.
            catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 32)
            {
                // Another worker has it open for acknowledgement. The persisted
                // terminal state lets a later scan finish cleanup if necessary.
            }
        }
    }
}
