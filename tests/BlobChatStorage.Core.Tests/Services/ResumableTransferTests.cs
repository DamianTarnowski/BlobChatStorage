using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BlobChatStorage.Core.Tests.Services;

/// <summary>Each request uses a fresh context and a real SQLite file.</summary>
public sealed class ResumableTransferTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("blob-resume-");

    private BlobDbContext Open()
    {
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root.FullName, "transfer.db"), Pooling = false
        };
        return new BlobDbContext(new DbContextOptionsBuilder<BlobDbContext>()
            .UseSqlite(settings.ConnectionString).Options);
    }

    private SqliteChunkedUploadService Service(BlobDbContext db) => new(db, _root.FullName,
        new SqliteBlobService(db, _root.FullName), new ThumbnailService(db, _root.FullName),
        new CompressionService(db, _root.FullName));

    private async Task<string> StartAsync()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        return (await Service(db).InitiateUploadAsync("capture.bin", 7, "observatory", 3)).UploadId;
    }

    private async Task<ChunkInfo> PutAsync(string id, int index, params byte[] bytes)
    {
        await using var db = Open();
        using var input = new MemoryStream(bytes);
        return await Service(db).UploadChunkAsync(id, index, input);
    }

    private async Task<BlobInfo> FinishAsync(string id)
    {
        await using var db = Open();
        return await Service(db).FinalizeUploadAsync(id);
    }

    private async Task<string> AllPartsAsync()
    {
        var id = await StartAsync();
        await PutAsync(id, 2, 7);
        await PutAsync(id, 0, 1, 2, 3);
        await PutAsync(id, 1, 4, 5, 6);
        return id;
    }

    [Fact]
    public async Task OutOfOrderPartsSurviveReopenAndLostCompletionResponse()
    {
        var id = await AllPartsAsync();
        var original = await FinishAsync(id);
        var retry = await FinishAsync(id);
        Assert.Equal(original.Id, retry.Id);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, await File.ReadAllBytesAsync(original.FilePath));
        await using var db = Open();
        Assert.Equal(1, await db.Blobs.CountAsync());
        var session = Assert.Single(await db.UploadSessions.ToListAsync());
        Assert.Equal(UploadStatus.Completed, session.Status);
        Assert.Equal(original.Id, session.FinalBlobId);
        Assert.Equal(2, session.LastChunkIndex);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root.FullName, "uploads"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task TwoRequestsFinalizingTheSameSessionReturnOneBlob()
    {
        var id = await AllPartsAsync();
        var both = await Task.WhenAll(FinishAsync(id), FinishAsync(id));
        Assert.Equal(both[0].Id, both[1].Id);
        await using var db = Open();
        Assert.Single(await db.Blobs.ToListAsync());
        Assert.Equal(UploadStatus.Completed, (await Service(db).GetUploadStatusAsync(id))!.Status);
    }

    [Fact]
    public async Task ACompletedTransferCannotBeCancelled()
    {
        var id = await AllPartsAsync();
        var blob = await FinishAsync(id);
        await using var db = Open();
        Assert.False(await Service(db).CancelUploadAsync(id));
        var stored = await Service(db).GetUploadStatusAsync(id);
        Assert.Equal(UploadStatus.Completed, stored!.Status);
        Assert.Equal(blob.Id, stored.FinalBlobId);
    }

    [Fact]
    public async Task ACancelledTransferCannotBeReopenedByFinishing()
    {
        var id = await AllPartsAsync();
        await using (var db = Open())
            Assert.True(await Service(db).CancelUploadAsync(id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FinishAsync(id));
        await using var current = Open();
        Assert.Equal(UploadStatus.Cancelled, (await Service(current).GetUploadStatusAsync(id))!.Status);
        Assert.Empty(await current.Blobs.ToListAsync());
    }

    [Fact]
    public async Task ExpiredSessionsDoNotAcceptNewParts()
    {
        var id = await StartAsync();
        await using (var db = Open())
        {
            var session = await db.UploadSessions.SingleAsync();
            session.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => PutAsync(id, 0, 1, 2, 3));
        await using var fresh = Open();
        Assert.Empty(await Service(fresh).GetUploadedChunksAsync(id));
    }

    [Fact]
    public async Task APartMissingOnDiskCanBeSentAgain()
    {
        var id = await StartAsync();
        var part = await PutAsync(id, 0, 1, 2, 3);
        Assert.Equal(Path.Combine(_root.FullName, "uploads", id), Path.GetDirectoryName(Path.GetFullPath(part.ChunkPath)));
        File.Delete(part.ChunkPath);
        await using (var db = Open())
            Assert.Empty(await Service(db).GetUploadedChunksAsync(id));
        var restored = await PutAsync(id, 0, 1, 2, 3);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(restored.ChunkPath));
        await using var reloaded = Open();
        var receipt = await reloaded.Chunks.SingleAsync(c => c.UploadId == id && c.ChunkNumber == 0);
        Assert.True(receipt.IsUploaded);
        Assert.Equal(restored.ChunkPath, receipt.ChunkPath);
        Assert.Equal(part.Checksum, receipt.Checksum);
    }

    [Fact]
    public async Task AForwardOnlyStreamCanBeAcceptedWithoutLength()
    {
        var id = await StartAsync();
        await using var db = Open();
        using var input = new ForwardOnlyStream([1, 2, 3]);
        var chunk = await Service(db).UploadChunkAsync(id, 0, input);
        Assert.True(chunk.IsUploaded);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(chunk.ChunkPath));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task AShortOrLongStreamDoesNotLeaveAReceiptOrPartialFile(int length)
    {
        var id = await StartAsync();
        await using var db = Open();
        using var input = new ForwardOnlyStream(new byte[length]);
        await Assert.ThrowsAsync<ArgumentException>(() => Service(db).UploadChunkAsync(id, 0, input));
        Assert.Empty(await Service(db).GetUploadedChunksAsync(id));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root.FullName, "uploads", id)));
        Assert.True((await PutAsync(id, 0, 1, 2, 3)).IsUploaded);
    }

    [Fact]
    public async Task ConcurrentDistinctPartsAndOneRetryKeepAllReceipts()
    {
        var id = await StartAsync();
        await Task.WhenAll(PutAsync(id, 1, 4, 5, 6), PutAsync(id, 0, 1, 2, 3),
            PutAsync(id, 2, 7), PutAsync(id, 1, 4, 5, 6));
        await using var db = Open();
        Assert.Equal([0, 1, 2], await Service(db).GetUploadedChunksAsync(id));
        var result = await FinishAsync(id);
        Assert.Equal(7, result.Size);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(12, 0)]
    [InlineData(12, -1)]
    public async Task InvalidInputNeverCreatesASession(long bytes, long part)
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            Service(db).InitiateUploadAsync("sample.bin", bytes, "chat", part));
        Assert.Empty(await db.UploadSessions.ToListAsync());
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_root.FullName, "uploads")));
    }

    [Fact]
    public async Task CorruptPartMustBeReplacedBeforeFinishing()
    {
        var id = await AllPartsAsync();
        await using var db = Open();
        var middle = await db.Chunks.AsNoTracking().SingleAsync(c => c.ChunkNumber == 1);
        Assert.Equal(Path.Combine(_root.FullName, "uploads", id), Path.GetDirectoryName(Path.GetFullPath(middle.ChunkPath)));
        await File.WriteAllBytesAsync(middle.ChunkPath, [9, 9, 9]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => FinishAsync(id));
        Assert.Equal([0, 2], await Service(db).GetUploadedChunksAsync(id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PutAsync(id, 1, 8, 8, 8));
        await PutAsync(id, 1, 4, 5, 6);
        var blob = await FinishAsync(id);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, await File.ReadAllBytesAsync(blob.FilePath));
    }

    [Fact]
    public async Task AFailedMetadataCommitPreservesReceiptsAndDoesNotPublishAFile()
    {
        var id = await AllPartsAsync();
        await using var db = Open();
        // Fail just the final metadata write in this isolated test database.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER stop_publish BEFORE UPDATE OF Status ON UploadSessions
            WHEN NEW.Status = 'Completed'
            BEGIN SELECT RAISE(ABORT, 'temporarily unavailable'); END;
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => FinishAsync(id));
        Assert.Empty(await db.Blobs.ToListAsync());
        Assert.Equal([0, 1, 2], await Service(db).GetUploadedChunksAsync(id));
        Assert.Empty(Directory.GetFiles(_root.FullName, "*.bin", SearchOption.AllDirectories));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER stop_publish");
        var blob = await FinishAsync(id);
        Assert.Equal(7, blob.Size);
        Assert.Single(await db.Blobs.ToListAsync());
    }

    [Fact]
    public async Task CancellationWhileReadingLeavesNoReceipt()
    {
        var id = await StartAsync();
        await using var db = Open();
        using var cancelled = new CancellationTokenSource();
        using var input = new InterruptingStream(cancelled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(db).StorePartAsync(id, 0, input, ct: cancelled.Token));
        Assert.Empty(await Service(db).GetUploadedChunksAsync(id));
        Assert.Empty(Directory.GetFiles(_root.FullName, "*.part", SearchOption.AllDirectories));
        Assert.True((await PutAsync(id, 0, 1, 2, 3)).IsUploaded);
    }

    private sealed class InterruptingStream(CancellationTokenSource source) : MemoryStream([1, 2, 3])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            source.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }

    [Fact]
    public async Task RemovingTheOwnerKeepsTheSharedPayloadUntilTheLastCopyIsRemoved()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName);
        var owner = await store.UploadAsync("one.bin", new MemoryStream([1, 2, 3]), "first");
        var copy = await store.UploadAsync("two.bin", new MemoryStream([1, 2, 3]), "second");
        Assert.Equal(owner.FilePath, copy.FilePath);
        Assert.True(await store.DeleteAsync(owner.Id));
        Assert.True(File.Exists(copy.FilePath));
        await using (var read = await store.DownloadAsync(copy.Id))
        {
            Assert.NotNull(read);
            Assert.Equal(1, read.ReadByte());
        }
        Assert.True(await store.DeleteAsync(copy.Id));
        Assert.False(File.Exists(owner.FilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiringOneReferenceCannotRemoveTheOtherFile(bool ownerFirst)
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName);
        var one = await store.UploadAsync("one.bin", new MemoryStream([1, 2, 3]), "first");
        var two = await store.UploadAsync("two.bin", new MemoryStream([1, 2, 3]), "second");
        var expired = ownerFirst ? one : two;
        var active = ownerFirst ? two : one;
        Assert.Equal(expired.FilePath, active.FilePath);
        Assert.True(await store.SetExpiryAsync(expired.Id, DateTime.UtcNow.AddMinutes(-1)));
        Assert.Equal(1, await store.CleanupExpiredAsync());
        Assert.Null(await store.GetBlobInfoAsync(expired.Id));
        Assert.True(File.Exists(active.FilePath));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(active.FilePath));
        Assert.True(await store.DeleteAsync(active.Id));
        Assert.False(File.Exists(active.FilePath));
    }

    [Fact]
    public async Task ParallelIdenticalFilesLeaveOnePhysicalPayload()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        async Task<BlobInfo> SaveAsync(int index)
        {
            await using var context = Open();
            using var input = new MemoryStream(new byte[64 * 1024]);
            return await new SqliteBlobService(context, _root.FullName).UploadAsync($"{index}.bin", input, "shared");
        }
        var records = await Task.WhenAll(Enumerable.Range(1, 5).Select(SaveAsync));
        Assert.Single(records.Select(b => b.FilePath).Distinct());
        Assert.Single(records, b => b.IsPhysicalOwner);
        Assert.Equal(5, await db.Blobs.CountAsync());
        Assert.Equal(1, await db.Blobs.CountAsync(b => b.IsPhysicalOwner));
        Assert.Single(Directory.EnumerateFiles(_root.FullName, "*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RejectedDeletionDoesNotRemoveTheBytesOrLeaveALatentDelete()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName);
        var saved = await store.UploadAsync("sample.bin", new MemoryStream([1, 2, 3]), "original");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER stop_delete BEFORE DELETE ON Blobs
            BEGIN SELECT RAISE(ABORT, 'temporarily unavailable'); END;
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.DeleteAsync(saved.Id));
        Assert.True(File.Exists(saved.FilePath));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER stop_delete");
        Assert.Equal(0, await db.SaveChangesAsync());
        Assert.NotNull(await store.GetBlobInfoAsync(saved.Id));
        Assert.True(await store.DeleteAsync(saved.Id));
        Assert.False(File.Exists(saved.FilePath));
    }

    [Fact]
    public async Task DelayedWorkerDoesNotOverwriteAnExtensionOrAnOwnershipTransfer()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName);
        var first = await store.UploadAsync("one.bin", new MemoryStream([4]), "first");
        var copy = await store.UploadAsync("two.bin", new MemoryStream([4]), "second");
        Assert.False(copy.IsPhysicalOwner);
        var expires = DateTime.UtcNow.AddDays(1);
        await using (var other = Open())
        {
            var next = new SqliteBlobService(other, _root.FullName);
            Assert.True(await next.DeleteAsync(first.Id));
            Assert.True(await next.SetExpiryAsync(copy.Id, expires));
        }
        copy.ModerationDetail = "complete";
        Assert.True(await store.UpdateAsync(copy));
        var current = await db.Blobs.AsNoTracking().SingleAsync();
        Assert.True(current.IsPhysicalOwner);
        Assert.Equal(expires, current.ExpiresAt);
        Assert.Equal("complete", current.ModerationDetail);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now = now.Add(by);
    }

    [Fact]
    public async Task VisibilityAndPhysicalCleanupRespectExactConfiguredBoundaries()
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero));
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName, softDeleteGracePeriod: TimeSpan.FromHours(2), clock: clock);
        var original = await store.UploadAsync("sample.bin", new MemoryStream([1, 2, 3]), "original");
        var hide = clock.GetUtcNow().UtcDateTime.AddMinutes(2);
        Assert.True(await store.SoftDeleteAsync(original.Id, hide));
        clock.Advance(TimeSpan.FromMinutes(2) - TimeSpan.FromTicks(1));
        Assert.Single(await store.GetBlobsAsync("original"));
        await using (var read = await store.DownloadAsync(original.Id))
        {
            Assert.NotNull(read);
            Assert.Equal(1, read.ReadByte());
        }
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Empty(await store.GetBlobsAsync("original"));
        Assert.Null(await store.DownloadAsync(original.Id));
        clock.Advance(TimeSpan.FromHours(2) - TimeSpan.FromTicks(1));
        Assert.Equal(0, await store.CleanupExpiredAsync());
        Assert.True(File.Exists(original.FilePath));
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1, await store.CleanupExpiredAsync());
        Assert.False(File.Exists(original.FilePath));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(long.MaxValue)]
    public async Task InvalidLifetimeKeepsCommittedPartsAndCanBeCorrected(long ticks)
    {
        var id = await AllPartsAsync();
        await using var db = Open();
        var result = await Service(db).CompleteAsync(id, lifetime: TimeSpan.FromTicks(ticks));
        Assert.True(result is TransferRefusal { Code: "invalid_lifetime" });
        Assert.Empty(await db.Blobs.AsNoTracking().ToListAsync());
        Assert.Empty(Directory.GetFiles(_root.FullName, "*.bin", SearchOption.AllDirectories));
        Assert.Equal([0, 1, 2], await Service(db).GetUploadedChunksAsync(id));
        Assert.True(await Service(db).CompleteAsync(id, lifetime: TimeSpan.FromMinutes(1)) is NewFile);
    }

    [Fact]
    public async Task CompletionPersistsLifetimeOnceAndNeverExtendsItOnReplay()
    {
        var id = await AllPartsAsync();
        await using var db = Open();
        var first = await Service(db).CompleteAsync(id, lifetime: TimeSpan.FromMinutes(8));
        Assert.True(first is NewFile);
        var record = await db.Blobs.AsNoTracking().SingleAsync();
        Assert.InRange(record.ExpiresAt!.Value, DateTime.UtcNow.AddMinutes(7), DateTime.UtcNow.AddMinutes(9));
        await using var fresh = Open();
        var repeated = await Service(fresh).CompleteAsync(id, lifetime: TimeSpan.FromDays(2));
        Assert.True(repeated is ExistingFile);
        Assert.Equal(record.ExpiresAt, (await fresh.Blobs.AsNoTracking().SingleAsync()).ExpiresAt);
        Assert.True(await new SqliteBlobService(db, _root.FullName).SetExpiryAsync(record.Id, DateTime.UtcNow.AddMinutes(-1)));
        Assert.True(await Service(fresh).CompleteAsync(id) is TransferRefusal { Code: "file_unavailable" });
    }

    [Fact]
    public async Task UndoSoftDeleteCannotExtendTheDeclaredLifetime()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var store = new SqliteBlobService(db, _root.FullName);
        var saved = await store.UploadAsync("sample.bin", new MemoryStream([9]), "original");
        Assert.True(await store.SoftDeleteAsync(saved.Id));
        Assert.True(await store.SetExpiryAsync(saved.Id, DateTime.UtcNow.AddMinutes(-1)));
        Assert.False(await store.RestoreAsync(saved.Id));
        Assert.Null(await store.DownloadAsync(saved.Id));
        Assert.Equal(1, await store.CleanupExpiredAsync());
    }

    private sealed class ForwardOnlyStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }

    public void Dispose()
    {
        if (_root.LinkTarget is null &&
            _root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
            _root.Name.StartsWith("blob-resume-", StringComparison.Ordinal))
            _root.Delete(recursive: true);
    }
}
