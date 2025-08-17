using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;

namespace BlobChatStorage.Core.Tests.Services;

public class SqliteBlobServiceTests : IDisposable
{
    private readonly BlobDbContext _context;
    private readonly SqliteBlobService _service;
    private readonly string _tempStoragePath;

    public SqliteBlobServiceTests()
    {
        // Setup in-memory database
        var options = new DbContextOptionsBuilder<BlobDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        
        _context = new BlobDbContext(options);
        
        // Setup temporary storage directory
        _tempStoragePath = Path.Combine(Path.GetTempPath(), "BlobTestStorage", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempStoragePath);
        
        _service = new SqliteBlobService(_context, _tempStoragePath, null);
    }

    [Fact]
    public async Task UploadAsync_ValidFile_ShouldCreateBlobAndSaveFile()
    {
        // Arrange
        var fileName = "test.txt";
        var content = "Hello, World!"u8.ToArray();
        var chatId = "chat123";
        
        using var stream = new MemoryStream(content);

        // Act
        var result = await _service.UploadAsync(fileName, stream, chatId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(fileName, result.FileName);
        Assert.Equal(content.Length, result.Size);
        Assert.Equal(chatId, result.ChatId);
        Assert.Equal("text/plain", result.ContentType);
        Assert.True(File.Exists(result.FilePath));
        
        // Verify content was saved correctly
        var savedContent = await File.ReadAllBytesAsync(result.FilePath);
        Assert.Equal(content, savedContent);
        
        // Verify database entry
        var dbBlob = await _context.Blobs.FindAsync(result.Id);
        Assert.NotNull(dbBlob);
        Assert.Equal(fileName, dbBlob.FileName);
        Assert.Equal(content.Length, dbBlob.Size);
        Assert.Equal(chatId, dbBlob.ChatId);
    }

    [Fact]
    public async Task DownloadAsync_ExistingBlob_ShouldReturnCorrectStream()
    {
        // Arrange
        var fileName = "test.txt";
        var content = "Hello, World!"u8.ToArray();
        var chatId = "chat123";
        
        using var uploadStream = new MemoryStream(content);
        var uploadedBlob = await _service.UploadAsync(fileName, uploadStream, chatId);

        // Act
        using var downloadStream = await _service.DownloadAsync(uploadedBlob.Id);

        // Assert
        Assert.NotNull(downloadStream);
        
        using var memoryStream = new MemoryStream();
        await downloadStream.CopyToAsync(memoryStream);
        var downloadedContent = memoryStream.ToArray();
        
        Assert.Equal(content, downloadedContent);
    }

    [Fact]
    public async Task DownloadAsync_NonExistentBlob_ShouldReturnNull()
    {
        // Arrange
        var nonExistentId = "non-existent-id";

        // Act
        var result = await _service.DownloadAsync(nonExistentId);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetBlobInfoAsync_ExistingBlob_ShouldReturnBlobInfo()
    {
        // Arrange
        var fileName = "test.txt";
        var content = "Hello, World!"u8.ToArray();
        var chatId = "chat123";
        
        using var stream = new MemoryStream(content);
        var uploadedBlob = await _service.UploadAsync(fileName, stream, chatId);

        // Act
        var result = await _service.GetBlobInfoAsync(uploadedBlob.Id);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(uploadedBlob.Id, result.Id);
        Assert.Equal(fileName, result.FileName);
        Assert.Equal(content.Length, result.Size);
        Assert.Equal(chatId, result.ChatId);
    }

    [Fact]
    public async Task GetBlobInfoAsync_NonExistentBlob_ShouldReturnNull()
    {
        // Arrange
        var nonExistentId = "non-existent-id";

        // Act
        var result = await _service.GetBlobInfoAsync(nonExistentId);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetBlobsAsync_WithChatId_ShouldReturnOnlyBlobsFromThatChat()
    {
        // Arrange
        var chatId1 = "chat1";
        var chatId2 = "chat2";
        
        using var stream1 = new MemoryStream("content1"u8.ToArray());
        using var stream2 = new MemoryStream("content2"u8.ToArray());
        using var stream3 = new MemoryStream("content3"u8.ToArray());
        
        await _service.UploadAsync("file1.txt", stream1, chatId1);
        await _service.UploadAsync("file2.txt", stream2, chatId1);
        await _service.UploadAsync("file3.txt", stream3, chatId2);

        // Act
        var result = await _service.GetBlobsAsync(chatId1);

        // Assert
        var resultList = result.ToList();
        Assert.Equal(2, resultList.Count);
        Assert.All(resultList, blob => Assert.Equal(chatId1, blob.ChatId));
        Assert.Contains(resultList, blob => blob.FileName == "file1.txt");
        Assert.Contains(resultList, blob => blob.FileName == "file2.txt");
    }

    [Fact]
    public async Task DeleteAsync_ExistingBlob_ShouldDeleteFileAndDatabaseEntry()
    {
        // Arrange
        var fileName = "test.txt";
        var content = "Hello, World!"u8.ToArray();
        var chatId = "chat123";
        
        using var stream = new MemoryStream(content);
        var uploadedBlob = await _service.UploadAsync(fileName, stream, chatId);

        // Act
        var result = await _service.DeleteAsync(uploadedBlob.Id);

        // Assert
        Assert.True(result);
        Assert.False(File.Exists(uploadedBlob.FilePath));
        
        var dbBlob = await _context.Blobs.FindAsync(uploadedBlob.Id);
        Assert.Null(dbBlob);
    }

    [Fact]
    public async Task DeleteAsync_NonExistentBlob_ShouldReturnFalse()
    {
        // Arrange
        var nonExistentId = "non-existent-id";

        // Act
        var result = await _service.DeleteAsync(nonExistentId);

        // Assert
        Assert.False(result);
    }

    [Theory]
    [InlineData("test.txt", "text/plain")]
    [InlineData("image.jpg", "image/jpeg")]
    [InlineData("image.png", "image/png")]
    [InlineData("video.mp4", "video/mp4")]
    [InlineData("document.pdf", "application/pdf")]
    [InlineData("unknown.xyz", "application/octet-stream")]
    public async Task UploadAsync_DifferentFileTypes_ShouldDetectCorrectContentType(string fileName, string expectedContentType)
    {
        // Arrange
        var content = "test content"u8.ToArray();
        var chatId = "chat123";
        
        using var stream = new MemoryStream(content);

        // Act
        var result = await _service.UploadAsync(fileName, stream, chatId);

        // Assert
        Assert.Equal(expectedContentType, result.ContentType);
    }

    [Fact]
    public async Task SoftDelete_ShouldMarkAndHideFromListingAndDownload()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());
        var blob = await _service.UploadAsync("note.txt", stream, "chat-x");

        var ok = await _service.SoftDeleteAsync(blob.Id);
        Assert.True(ok);

        // In DB marked deleted
        var dbBlob = await _context.Blobs.FindAsync(blob.Id);
        Assert.True(dbBlob!.IsDeleted);
        Assert.NotNull(dbBlob.DeletedAt);

        // Not listed
        var list = await _service.GetBlobsAsync("chat-x");
        Assert.DoesNotContain(list, b => b.Id == blob.Id);

        // Not downloadable
        var dl = await _service.DownloadAsync(blob.Id);
        Assert.Null(dl);
    }

    [Fact]
    public async Task Restore_ShouldUnmarkAndShowInListingAndDownload()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());
        var blob = await _service.UploadAsync("note.txt", stream, "chat-x");
        await _service.SoftDeleteAsync(blob.Id);

        var ok = await _service.RestoreAsync(blob.Id);
        Assert.True(ok);

        var list = await _service.GetBlobsAsync("chat-x");
        Assert.Contains(list, b => b.Id == blob.Id);

        var dl = await _service.DownloadAsync(blob.Id);
        Assert.NotNull(dl);
    }

    [Fact]
    public async Task Expiry_ShouldHideWhenExpired()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());
        var blob = await _service.UploadAsync("exp.txt", stream, "chat-e");

        var ok = await _service.SetExpiryAsync(blob.Id, DateTime.UtcNow.AddSeconds(-1));
        Assert.True(ok);

        var list = await _service.GetBlobsAsync("chat-e");
        Assert.DoesNotContain(list, b => b.Id == blob.Id);

        // Opcjonalnie: download może nadal zwrócić stream w implementacji fs, kontraktowo blokujemy na API
        var info = await _service.GetBlobInfoAsync(blob.Id);
        Assert.NotNull(info);
        Assert.True(info!.ExpiresAt.HasValue && info.ExpiresAt.Value <= DateTime.UtcNow);
    }

    [Fact]
    public async Task SoftDelete_WithFutureHideAt_ShouldRemainVisible_UntilHideAt()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());
        var blob = await _service.UploadAsync("future.txt", stream, "chat-s");

        var hideAt = DateTime.UtcNow.AddSeconds(1);
        var ok = await _service.SoftDeleteAsync(blob.Id, hideAt);
        Assert.True(ok);

        // should still be visible before hideAt
        var listBefore = await _service.GetBlobsAsync("chat-s");
        Assert.Contains(listBefore, b => b.Id == blob.Id);

        await Task.Delay(1200);

        var listAfter = await _service.GetBlobsAsync("chat-s");
        Assert.DoesNotContain(listAfter, b => b.Id == blob.Id);
    }

    [Fact]
    public async Task CleanupExpired_ShouldRemoveExpiredAndOldSoftDeleted()
    {
        // Expired blob
        using var s1 = new MemoryStream("1"u8.ToArray());
        var b1 = await _service.UploadAsync("a.txt", s1, "c1");
        var db1 = await _context.Blobs.FindAsync(b1.Id);
        db1!.ExpiresAt = DateTime.UtcNow.AddMinutes(-5);

        // Soft-deleted older than 7 days
        using var s2 = new MemoryStream("2"u8.ToArray());
        var b2 = await _service.UploadAsync("b.txt", s2, "c1");
        var db2 = await _context.Blobs.FindAsync(b2.Id);
        db2!.IsDeleted = true;
        db2.DeletedAt = DateTime.UtcNow.AddDays(-8);

        await _context.SaveChangesAsync();

        var removed = await _service.CleanupExpiredAsync();
        Assert.Equal(2, removed);

        Assert.Null(await _context.Blobs.FindAsync(b1.Id));
        Assert.Null(await _context.Blobs.FindAsync(b2.Id));
    }

    public void Dispose()
    {
        _context.Dispose();
        
        // Cleanup temporary files
        if (Directory.Exists(_tempStoragePath))
        {
            try
            {
                Directory.Delete(_tempStoragePath, recursive: true);
            }
            catch
            {
                // retry once after small delay in case of open handle
                Thread.Sleep(100);
                try { Directory.Delete(_tempStoragePath, recursive: true); } catch { }
            }
        }

    }

    private sealed class NonSeekableStream : Stream
        {
            private readonly Stream _inner;
            public NonSeekableStream(Stream inner) { _inner = inner; }
            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => _inner.CanWrite;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => _inner.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
            protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
            public override async ValueTask DisposeAsync() { await _inner.DisposeAsync(); await base.DisposeAsync(); }
        }

        [Fact]
        public async Task UploadAsync_NonSeekableStream_ShouldSucceed()
        {
            var payload = "nonseek"u8.ToArray();
            await using var ms = new MemoryStream(payload);
            await using var ns = new NonSeekableStream(ms);
            var blob = await _service.UploadAsync("ns.txt", ns, "chat-ns");

            Assert.Equal(payload.Length, blob.Size);
            Assert.True(File.Exists(blob.FilePath));
            var saved = await File.ReadAllBytesAsync(blob.FilePath);
            Assert.Equal(payload, saved);
        }

        [Fact]
        public async Task Encryption_AesGcm_RoundTrip_ShouldDecryptToOriginal_AndHashPlaintext()
        {
            // Prepare encrypted service
            var key = new byte[32];
            new Random(123).NextBytes(key);
            var enc = new AesGcmAtRestEncryptionService(key, enabled: true);
            var encService = new SqliteBlobService(_context, _tempStoragePath, enc);

            var content = "secret-content"u8.ToArray();
            await using var stream = new MemoryStream(content);
            var blob = await encService.UploadAsync("secret.txt", stream, "chat-sec");

            // Plik na dysku jest zaszyfrowany
            var raw = await File.ReadAllBytesAsync(blob.FilePath);
            Assert.NotEqual(content, raw);
            Assert.True(blob.IsEncrypted);

            // Pobranie zwraca plaintext
            await using var dl = await encService.DownloadAsync(blob.Id);
            using var buf = new MemoryStream();
            await dl!.CopyToAsync(buf);
            Assert.Equal(content, buf.ToArray());

            // Hash powinien odpowiadać plaintextowi
            using var sha = System.Security.Cryptography.SHA256.Create();
            var expectedHash = Convert.ToHexString(sha.ComputeHash(content));
            Assert.Equal(expectedHash, blob.ContentHash);
        }
}