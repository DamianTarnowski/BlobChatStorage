using Microsoft.EntityFrameworkCore;
using Moq;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;
using System.Security.Cryptography;

namespace BlobChatStorage.Core.Tests.Services;

public class SqliteChunkedUploadServiceTests : IDisposable
{
    private readonly BlobDbContext _context;
    private readonly Mock<IBlobService> _mockBlobService;
    private readonly Mock<IThumbnailService> _mockThumbnailService;
    private readonly Mock<ICompressionService> _mockCompressionService;
    private readonly SqliteChunkedUploadService _service;
    private readonly string _tempStoragePath;

    public SqliteChunkedUploadServiceTests()
    {
        // Setup in-memory database
        var options = new DbContextOptionsBuilder<BlobDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        
        _context = new BlobDbContext(options);
        
        // Setup mocks
        _mockBlobService = new Mock<IBlobService>();
        _mockThumbnailService = new Mock<IThumbnailService>();
        _mockCompressionService = new Mock<ICompressionService>();
        
        // Setup temporary storage directory
        _tempStoragePath = Path.Combine(Path.GetTempPath(), "ChunkedTestStorage", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempStoragePath);
        
        _service = new SqliteChunkedUploadService(_context, _tempStoragePath, _mockBlobService.Object, _mockThumbnailService.Object, _mockCompressionService.Object);
    }

    [Fact]
    public async Task InitiateUploadAsync_ValidParams_ShouldCreateUploadSession()
    {
        // Arrange
        var fileName = "test.txt";
        var totalSize = 1024L;
        var chatId = "chat123";
        var chunkSize = 256L;

        // Act
        var result = await _service.InitiateUploadAsync(fileName, totalSize, chatId, chunkSize);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(fileName, result.FileName);
        Assert.Equal(totalSize, result.TotalSize);
        Assert.Equal(chunkSize, result.ChunkSize);
        Assert.Equal(4, result.TotalChunks); // 1024 / 256 = 4
        Assert.Equal(chatId, result.ChatId);
        Assert.Equal(UploadStatus.Initiated, result.Status);
        Assert.NotEmpty(result.UploadId);
        
        // Verify database entry
        var dbSession = await _context.UploadSessions.FindAsync(result.UploadId);
        Assert.NotNull(dbSession);
        Assert.Equal(fileName, dbSession.FileName);
    }

    [Theory]
    [InlineData(1000, 256, 4)]    // 1000 / 256 = 3.9... -> 4 chunks
    [InlineData(1024, 256, 4)]    // 1024 / 256 = 4 chunks exactly
    [InlineData(255, 256, 1)]     // smaller than chunk size -> 1 chunk
    [InlineData(257, 256, 2)]     // slightly larger than chunk size -> 2 chunks
    public async Task InitiateUploadAsync_DifferentSizes_ShouldCalculateCorrectChunkCount(long totalSize, long chunkSize, int expectedChunks)
    {
        // Arrange
        var fileName = "test.txt";
        var chatId = "chat123";

        // Act
        var result = await _service.InitiateUploadAsync(fileName, totalSize, chatId, chunkSize);

        // Assert
        Assert.Equal(expectedChunks, result.TotalChunks);
    }

    [Fact]
    public async Task UploadChunkAsync_FirstChunk_ShouldCreateChunkAndUpdateStatus()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        var checksum = await CalculateChecksumAsync(chunkBytes);
        using var chunkData = new MemoryStream(chunkBytes);

        // Act
        var result = await _service.UploadChunkAsync(session.UploadId, 0, chunkData, checksum);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(session.UploadId, result.UploadId);
        Assert.Equal(0, result.ChunkNumber);
        Assert.Equal(chunkBytes.Length, result.ChunkSize);
        Assert.Equal(checksum, result.Checksum);
        Assert.True(result.IsUploaded);
        
        // Verify chunk file exists
        Assert.True(File.Exists(result.ChunkPath));
        var savedData = await File.ReadAllBytesAsync(result.ChunkPath);
        Assert.Equal(chunkBytes, savedData);
        
        // Verify database entry
        var dbChunk = await _context.Chunks.FindAsync(session.UploadId, 0);
        Assert.NotNull(dbChunk);
        Assert.Equal(checksum, dbChunk.Checksum);
        
        // Verify session status updated
        var dbSession = await _context.UploadSessions.FindAsync(session.UploadId);
        Assert.Equal(UploadStatus.InProgress, dbSession!.Status);
    }

    [Fact]
    public async Task UploadChunkAsync_InvalidUploadId_ShouldThrowException()
    {
        // Arrange
        var invalidUploadId = "invalid-id";
        var chunkBytes = "data"u8.ToArray();
        using var chunkData = new MemoryStream(chunkBytes);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.UploadChunkAsync(invalidUploadId, 0, chunkData, "checksum"));
        
        Assert.Contains("nie istnieje", exception.Message);
    }

    [Fact]
    public async Task UploadChunkAsync_ChunkAlreadyUploaded_ShouldReturnExistingChunk()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        var checksum = await CalculateChecksumAsync(chunkBytes);
        
        using var chunkData1 = new MemoryStream(chunkBytes);
        using var chunkData2 = new MemoryStream(chunkBytes);
        
        // Upload chunk first time
        var firstResult = await _service.UploadChunkAsync(session.UploadId, 0, chunkData1, checksum);

        // Act - uploading same chunk again should return existing chunk (idempotent)
        var secondResult = await _service.UploadChunkAsync(session.UploadId, 0, chunkData2, checksum);

        // Assert
        Assert.Equal(firstResult.UploadId, secondResult.UploadId);
        Assert.Equal(firstResult.ChunkNumber, secondResult.ChunkNumber);
        Assert.Equal(firstResult.Checksum, secondResult.Checksum);
        Assert.True(secondResult.IsUploaded);
    }

    [Fact]
    public async Task GetUploadStatusAsync_ExistingSession_ShouldReturnCorrectStatus()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        using var chunkData = new MemoryStream(chunkBytes);
        
        // Upload first chunk
        await _service.UploadChunkAsync(session.UploadId, 0, chunkData, await CalculateChecksumAsync(chunkBytes));

        // Act
        var result = await _service.GetUploadStatusAsync(session.UploadId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(session.UploadId, result.UploadId);
        Assert.Equal(UploadStatus.InProgress, result.Status);
        Assert.Equal(4, result.TotalChunks);
        // Check progress by counting uploaded chunks
        var uploadedChunks = result.Chunks.Count(c => c.IsUploaded);
        Assert.Equal(1, uploadedChunks);
        var progressPercentage = (double)uploadedChunks / result.TotalChunks * 100;
        Assert.Equal(25.0, progressPercentage); // 1/4 = 25%
    }

    [Fact]
    public async Task GetUploadedChunksAsync_WithUploadedChunks_ShouldReturnCorrectChunks()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        
        using var chunkData1 = new MemoryStream(chunkBytes);
        using var chunkData2 = new MemoryStream(chunkBytes);

        var checksum1 = await CalculateChecksumAsync(chunkBytes);
        var checksum3 = await CalculateChecksumAsync(chunkBytes);
        await _service.UploadChunkAsync(session.UploadId, 0, chunkData1, checksum1);
        await _service.UploadChunkAsync(session.UploadId, 2, chunkData2, checksum3);

        // Act
        var result = await _service.GetUploadedChunksAsync(session.UploadId);

        // Assert
        Assert.Equal(2, result.Count);
        Assert.Contains(result, chunkNumber => chunkNumber == 0);
        Assert.Contains(result, chunkNumber => chunkNumber == 2);
        Assert.DoesNotContain(result, chunkNumber => chunkNumber == 1);
        Assert.DoesNotContain(result, chunkNumber => chunkNumber == 3);
    }

    [Fact]
    public async Task FinalizeUploadAsync_AllChunksUploaded_ShouldCompleteUploadAndGenerateThumbnails()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.jpg", 8, "chat123", 4);
        var chunk1Bytes = "1234"u8.ToArray();
        var chunk2Bytes = "5678"u8.ToArray();
        
        using var chunk1 = new MemoryStream(chunk1Bytes);
        using var chunk2 = new MemoryStream(chunk2Bytes);
        
        var checksum1 = await CalculateChecksumAsync(chunk1Bytes);
        var checksum2 = await CalculateChecksumAsync(chunk2Bytes);
        await _service.UploadChunkAsync(session.UploadId, 0, chunk1, checksum1);
        await _service.UploadChunkAsync(session.UploadId, 1, chunk2, checksum2);
        
        // Setup mock blob service to return a blob
        var expectedBlob = new BlobInfo
        {
            Id = "blob123",
            FileName = "test.jpg",
            Size = 8,
            ChatId = "chat123"
        };
        _mockBlobService.Setup(x => x.UploadAsync("test.jpg", It.IsAny<Stream>(), "chat123"))
                       .ReturnsAsync(expectedBlob);
        
        // Setup mock thumbnail service
        _mockThumbnailService.Setup(x => x.SupportsThumbnails("test.jpg"))
                           .Returns(true);

        // Act
        var result = await _service.FinalizeUploadAsync(session.UploadId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(expectedBlob.Id, result.Id);
        
        // Verify blob service was called with correct content
        _mockBlobService.Verify(x => x.UploadAsync("test.jpg", It.IsAny<Stream>(), "chat123"), Times.Once);
        
        // Verify thumbnail generation was attempted
        _mockThumbnailService.Verify(x => x.GenerateThumbnailsAsync(expectedBlob.Id, expectedBlob.FilePath, "test.jpg"), Times.Once);
        
        // Verify session status is completed
        var dbSession = await _context.UploadSessions.FindAsync(session.UploadId);
        Assert.Equal(UploadStatus.Completed, dbSession!.Status);
        Assert.Equal(expectedBlob.Id, dbSession.FinalBlobId);
        Assert.NotNull(dbSession.CompletedAt);
    }

    [Fact]
    public async Task FinalizeUploadAsync_MissingChunks_ShouldThrowException()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        using var chunkData = new MemoryStream(chunkBytes);
        
        // Upload only first chunk (missing chunks 1, 2, 3)
        await _service.UploadChunkAsync(session.UploadId, 0, chunkData, await CalculateChecksumAsync(chunkBytes));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.FinalizeUploadAsync(session.UploadId));
        
        Assert.Contains("Nie wszystkie kawałki zostały przesłane", exception.Message);
    }

    [Fact]
    public async Task CancelUploadAsync_ExistingSession_ShouldCancelAndCleanup()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 1024, "chat123", 256);
        // Create chunk data that matches expected size (256 bytes)
        var chunkBytes = new byte[256];
        for (int i = 0; i < chunkBytes.Length; i++) chunkBytes[i] = (byte)(i % 256);
        using var chunkData = new MemoryStream(chunkBytes);
        
        await _service.UploadChunkAsync(session.UploadId, 0, chunkData, await CalculateChecksumAsync(chunkBytes));

        // Act
        var result = await _service.CancelUploadAsync(session.UploadId);

        // Assert
        Assert.True(result);
        
        // Verify session status
        var dbSession = await _context.UploadSessions.FindAsync(session.UploadId);
        Assert.Equal(UploadStatus.Cancelled, dbSession!.Status);
    }

    [Fact]
    public async Task FinalizeUploadAsync_NonImageFile_ShouldNotAttemptThumbnailGeneration()
    {
        // Arrange
        var session = await _service.InitiateUploadAsync("test.txt", 4, "chat123", 4);
        var chunkBytes = "test"u8.ToArray(); // This is exactly 4 bytes
        using var chunkData = new MemoryStream(chunkBytes);
        
        await _service.UploadChunkAsync(session.UploadId, 0, chunkData, await CalculateChecksumAsync(chunkBytes));
        
        var expectedBlob = new BlobInfo
        {
            Id = "blob123",
            FileName = "test.txt",
            Size = 4,
            ChatId = "chat123"
        };
        _mockBlobService.Setup(x => x.UploadAsync("test.txt", It.IsAny<Stream>(), "chat123"))
                       .ReturnsAsync(expectedBlob);
        
        _mockThumbnailService.Setup(x => x.SupportsThumbnails("test.txt"))
                           .Returns(false);

        // Act
        var result = await _service.FinalizeUploadAsync(session.UploadId);

        // Assert
        Assert.NotNull(result);
        
        // Verify thumbnail generation was NOT attempted
        _mockThumbnailService.Verify(x => x.GenerateThumbnailsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    public void Dispose()
    {
        _context.Dispose();
        
        // Cleanup temporary files
        if (Directory.Exists(_tempStoragePath))
        {
            Directory.Delete(_tempStoragePath, recursive: true);
        }
    }

    private async Task<string> CalculateChecksumAsync(byte[] data)
    {
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(new MemoryStream(data));
        return Convert.ToHexString(hash);
    }
}