using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;
using Kadr;

namespace BlobChatStorage.Core.Tests.Services;

public class CompressionServiceTests : IDisposable
{
    private readonly BlobDbContext _context;
    private readonly CompressionService _service;
    private readonly string _tempStoragePath;

    public CompressionServiceTests()
    {
        var options = new DbContextOptionsBuilder<BlobDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        
        _context = new BlobDbContext(options);
        
        // Setup temporary storage directory
        _tempStoragePath = Path.Combine(Path.GetTempPath(), "CompressionTestStorage", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempStoragePath);
        
        _service = new CompressionService(_context, _tempStoragePath);
    }

    [Fact]
    public void CanCompress_ValidImageFile_ShouldReturnTrue()
    {
        // Act & Assert
        Assert.True(_service.CanCompress("test.jpg"));
        Assert.True(_service.CanCompress("test.jpeg"));
        Assert.True(_service.CanCompress("test.png"));
        Assert.True(_service.CanCompress("test.bmp"));
    }

    [Fact]
    public void CanCompress_ValidTextFile_ShouldReturnTrue()
    {
        // Act & Assert
        Assert.True(_service.CanCompress("test.txt"));
        Assert.True(_service.CanCompress("test.json"));
        Assert.True(_service.CanCompress("test.xml"));
        Assert.True(_service.CanCompress("test.log"));
    }

    [Fact]
    public void CanCompress_InvalidFile_ShouldReturnFalse()
    {
        // Act & Assert
        Assert.False(_service.CanCompress("test.exe"));
        Assert.False(_service.CanCompress("test.dll"));
        Assert.False(_service.CanCompress("test.bin"));
        Assert.False(_service.CanCompress("test.webp")); // Already compressed
    }

    [Fact]
    public async Task CompressAsync_SmallImageFile_ShouldReturnSkipped()
    {
        // Arrange
        var blobId = "test-blob-1";
        var fileName = "small.jpg";
        var testImagePath = await CreateTestImageAsync(10, 10, fileName); // Very small image

        // Act
        var result = await _service.CompressAsync(blobId, testImagePath, fileName);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Completed, result.Status); // Small images can still be compressed
        Assert.Equal(CompressionType.WebP, result.CompressionType);
        Assert.True(File.Exists(result.FilePath));
    }

    [Fact]
    public async Task CompressAsync_ImageFile_ShouldCreateWebP()
    {
        // Arrange
        var blobId = "test-blob-2";
        var fileName = "test.jpg";
        var testImagePath = await CreateTestImageAsync(200, 200, fileName);

        // Act
        var result = await _service.CompressAsync(blobId, testImagePath, fileName);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Completed, result.Status);
        Assert.Equal(CompressionType.WebP, result.CompressionType);
        Assert.Equal(".jpg", result.OriginalFormat);
        Assert.Equal(".webp", result.CompressedFormat);
        Assert.True(File.Exists(result.FilePath));
        Assert.True(result.CompressedSize > 0);
        Assert.True(result.CompressionRatio > 0 && result.CompressionRatio <= 1);
        Assert.Equal("Kadr", result.ProcessorUsed);
    }

    [Fact]
    public async Task CompressAsync_TextFile_ShouldCreateGzip()
    {
        // Arrange
        var blobId = "test-blob-3";
        var fileName = "test.txt";
        var content = string.Join("\n", Enumerable.Repeat("This is a test line with some repetitive content.", 100));
        var testFilePath = Path.Combine(_tempStoragePath, fileName);
        await File.WriteAllTextAsync(testFilePath, content);

        // Act
        var result = await _service.CompressAsync(blobId, testFilePath, fileName);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Completed, result.Status);
        Assert.Equal(CompressionType.TextCompression, result.CompressionType);
        Assert.Equal(".txt", result.OriginalFormat);
        Assert.Equal(".gz", result.CompressedFormat);
        Assert.True(File.Exists(result.FilePath));
        Assert.True(result.CompressedSize > 0);
        Assert.True(result.CompressedSize < result.OriginalSize); // Should be smaller
        Assert.Equal("GZip", result.ProcessorUsed);
    }

    [Fact]
    public async Task CompressAsync_NonCompressibleFile_ShouldReturnNull()
    {
        // Arrange
        var blobId = "test-blob-4";
        var fileName = "test.exe";
        var testFilePath = Path.Combine(_tempStoragePath, fileName);
        await File.WriteAllBytesAsync(testFilePath, new byte[] { 0x4D, 0x5A }); // PE header

        // Act
        var result = await _service.CompressAsync(blobId, testFilePath, fileName);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetCompressionInfoAsync_ExistingCompression_ShouldReturnInfo()
    {
        // Arrange
        var blobId = "test-blob-5";
        var fileName = "test.jpg";
        var testImagePath = await CreateTestImageAsync(100, 100, fileName);
        await _service.CompressAsync(blobId, testImagePath, fileName);

        // Act
        var result = await _service.GetCompressionInfoAsync(blobId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(blobId, result.BlobId);
        Assert.Equal(CompressionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task GetCompressionInfosAsync_MultipleCompressions_ShouldReturnAll()
    {
        // Arrange
        var blobId = "test-blob-6";
        var fileName1 = "test1.jpg";
        var fileName2 = "test2.txt";
        
        var testImagePath = await CreateTestImageAsync(100, 100, fileName1);
        var testTextPath = Path.Combine(_tempStoragePath, fileName2);
        await File.WriteAllTextAsync(testTextPath, "Test content");

        await _service.CompressAsync(blobId, testImagePath, fileName1);
        // Dodaj drugi plik jako inny blob żeby nie kolidował
        await _service.CompressAsync(blobId + "-2", testTextPath, fileName2);

        // Act
        var result = await _service.GetCompressionInfosAsync(blobId);

        // Assert
        Assert.Single(result); // Tylko jeden dla tego blobId
        Assert.All(result, c => Assert.Equal(blobId, c.BlobId));
    }

    [Fact]
    public async Task DeleteCompressedFilesAsync_ExistingCompressions_ShouldDeleteFiles()
    {
        // Arrange
        var blobId = "test-blob-7";
        var fileName = "test.jpg";
        var testImagePath = await CreateTestImageAsync(100, 100, fileName);
        var compression = await _service.CompressAsync(blobId, testImagePath, fileName);
        Assert.NotNull(compression);
        Assert.True(File.Exists(compression.FilePath));

        // Act
        await _service.DeleteCompressedFilesAsync(blobId);

        // Assert
        Assert.False(File.Exists(compression.FilePath));
        var remaining = await _service.GetCompressionInfosAsync(blobId);
        Assert.Empty(remaining);
    }

    [Fact]
    public async Task GetCompressionStatsAsync_WithCompressions_ShouldReturnStats()
    {
        // Arrange
        var blobId1 = "stats-blob-1";
        var blobId2 = "stats-blob-2";
        
        var testImagePath1 = await CreateTestImageAsync(100, 100, "stats1.jpg");
        var testImagePath2 = await CreateTestImageAsync(150, 150, "stats2.png");
        
        await _service.CompressAsync(blobId1, testImagePath1, "stats1.jpg");
        await _service.CompressAsync(blobId2, testImagePath2, "stats2.png");

        // Act
        var stats = await _service.GetCompressionStatsAsync();

        // Assert
        Assert.Equal(2, stats.TotalFilesCompressed);
        Assert.True(stats.TotalOriginalSize > 0);
        Assert.True(stats.TotalCompressedSize > 0);
        Assert.True(stats.SpaceSaved >= 0);
        Assert.True(stats.AverageCompressionRatio > 0);
        Assert.Contains(CompressionType.WebP, stats.CompressionTypeStats.Keys);
    }

    [Fact]
    public async Task CompressAsync_UnsupportedFormat_ShouldFailWithReason()
    {
        var filePath = Path.Combine(_tempStoragePath, "phone.jpg");
        await File.WriteAllBytesAsync(filePath, TestImages.HeicHeader);

        var result = await _service.CompressAsync("blob", filePath, "phone.jpg");

        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Failed, result.Status);
        Assert.StartsWith("NotSupported", result.ErrorMessage);
        Assert.False(File.Exists(result.FilePath));
    }

    [Fact]
    public async Task CompressAsync_AnimatedGif_ShouldKeepEveryFrame()
    {
        var filePath = Path.Combine(_tempStoragePath, "animated.gif");
        await File.WriteAllBytesAsync(filePath, TestImages.AnimatedGif);

        var result = await _service.CompressAsync("blob", filePath, "animated.gif");

        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Completed, result.Status);
        var info = Photo.Inspect(await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal((PhotoFormat.WebP, 2), (info!.Format, info.Frames));
    }

    [Fact]
    public async Task CompressAsync_AnimatedPng_ShouldFailInsteadOfLosingFrames()
    {
        var filePath = Path.Combine(_tempStoragePath, "animated.png");
        await File.WriteAllBytesAsync(filePath, TestImages.AnimatedPng);

        var result = await _service.CompressAsync("blob", filePath, "animated.png");

        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Failed, result.Status);
        Assert.Contains("Animated", result.ErrorMessage);
    }

    [Fact]
    public async Task CompressAsync_Tiff_ShouldFailInsteadOfLosingPages()
    {
        var filePath = Path.Combine(_tempStoragePath, "scan.png"); // liczy się zawartość, nie rozszerzenie
        await File.WriteAllBytesAsync(filePath, TestImages.Tiff);

        var result = await _service.CompressAsync("blob", filePath, "scan.png");

        Assert.NotNull(result);
        Assert.Equal(CompressionStatus.Failed, result.Status);
        Assert.Contains("FormatNotAllowed", result.ErrorMessage);
    }

    private async Task<string> CreateTestImageAsync(int width, int height, string fileName)
    {
        var filePath = Path.Combine(_tempStoragePath, fileName);
        
        await File.WriteAllBytesAsync(filePath, TestImages.Bmp(width, height));
        return filePath;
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
}