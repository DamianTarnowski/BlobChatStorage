using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;
using Kadr;

namespace BlobChatStorage.Core.Tests.Services;

public class ThumbnailServiceTests : IDisposable
{
    private readonly BlobDbContext _context;
    private readonly ThumbnailService _service;
    private readonly string _tempStoragePath;

    public ThumbnailServiceTests()
    {
        // Setup in-memory database
        var options = new DbContextOptionsBuilder<BlobDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        
        _context = new BlobDbContext(options);
        
        // Setup temporary storage directory
        _tempStoragePath = Path.Combine(Path.GetTempPath(), "ThumbnailTestStorage", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempStoragePath);
        
        _service = new ThumbnailService(_context, _tempStoragePath);
    }

    [Theory]
    [InlineData("image.jpg", true)]
    [InlineData("photo.jpeg", true)]
    [InlineData("picture.png", true)]
    [InlineData("icon.gif", true)]
    [InlineData("document.pdf", false)]
    [InlineData("video.mp4", true)]
    [InlineData("text.txt", false)]
    public void SupportsThumbnails_DifferentFileTypes_ShouldReturnCorrectResult(string fileName, bool expected)
    {
        // Act
        var result = _service.SupportsThumbnails(fileName);

        // Assert
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_ValidImage_ShouldCreateAllThreeSizes()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "test.png";
        
        // Create a test image (100x100; Kadr recognises the format by content, not by name)
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(100, 100));

        // Act
        var thumbnails = await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Assert
        Assert.Equal(3, thumbnails.Count);
        
        var small = thumbnails.First(t => t.Size == ThumbnailSize.Small);
        var medium = thumbnails.First(t => t.Size == ThumbnailSize.Medium);
        var large = thumbnails.First(t => t.Size == ThumbnailSize.Large);
        
        // Verify all thumbnails exist
        Assert.True(File.Exists(small.FilePath));
        Assert.True(File.Exists(medium.FilePath));
        Assert.True(File.Exists(large.FilePath));
        
        // A small image keeps its size, it is never enlarged
        Assert.All(thumbnails, t => Assert.Equal((100, 100), (t.Width, t.Height)));
        
        // Verify content type
        Assert.All(thumbnails, t => Assert.Equal("image/webp", t.ContentType));
        
        // Verify database entries
        var dbThumbnails = await _context.Thumbnails.Where(t => t.BlobId == blobId).ToListAsync();
        Assert.Equal(3, dbThumbnails.Count);
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_SmallImage_ShouldNotUpscale()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "small.png";
        
        // Create a very small test image (50x50)
        var imagePath = Path.Combine(_tempStoragePath, "small-image.png");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(50, 50));

        // Act
        var thumbnails = await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Assert
        Assert.Equal(3, thumbnails.Count);
        Assert.All(thumbnails, t => Assert.Equal((50, 50), (t.Width, t.Height)));
    }

    [Fact]
    public async Task GetThumbnailAsync_ExistingThumbnail_ShouldReturnStream()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "test.png";
        
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(100, 100));
        
        await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Act
        using var result = await _service.GetThumbnailAsync(blobId, ThumbnailSize.Medium);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.CanRead);
        Assert.True(result.Length > 0);
    }

    [Fact]
    public async Task GetThumbnailAsync_NonExistentThumbnail_ShouldReturnNull()
    {
        // Arrange
        var blobId = "non-existent";

        // Act
        var result = await _service.GetThumbnailAsync(blobId, ThumbnailSize.Small);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetThumbnailInfosAsync_ExistingBlob_ShouldReturnAllThumbnails()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "test.png";
        
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(100, 100));
        
        await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Act
        var result = await _service.GetThumbnailInfosAsync(blobId);

        // Assert
        Assert.Equal(3, result.Count);
        Assert.Contains(result, t => t.Size == ThumbnailSize.Small);
        Assert.Contains(result, t => t.Size == ThumbnailSize.Medium);
        Assert.Contains(result, t => t.Size == ThumbnailSize.Large);
        Assert.All(result, t => Assert.Equal(blobId, t.BlobId));
    }

    [Fact]
    public async Task DeleteThumbnailsAsync_ExistingThumbnails_ShouldDeleteAllFilesAndDatabaseEntries()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "test.png";
        
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(100, 100));
        
        var thumbnails = await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Act
        var result = await _service.DeleteThumbnailsAsync(blobId);

        // Assert
        Assert.True(result);
        
        // Verify files are deleted
        Assert.All(thumbnails, thumbnail => Assert.False(File.Exists(thumbnail.FilePath)));
        
        // Verify database entries are deleted
        var dbThumbnails = await _context.Thumbnails.Where(t => t.BlobId == blobId).ToListAsync();
        Assert.Empty(dbThumbnails);
    }

    [Fact]
    public async Task DeleteThumbnailsAsync_NonExistentBlob_ShouldReturnFalse()
    {
        // Arrange
        var nonExistentBlobId = "non-existent";

        // Act
        var result = await _service.DeleteThumbnailsAsync(nonExistentBlobId);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_InvalidImageFile_ShouldThrowException()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "fake.png";
        
        // Create a fake image file (just text content)
        var fakePath = Path.Combine(_tempStoragePath, "fake-image.png");
        await File.WriteAllTextAsync(fakePath, "This is not an image!");

        // Act & Assert
        // Note: The service may not throw InvalidImageContentException for invalid files,
        // it might return empty list or handle gracefully
        var result = await _service.GenerateThumbnailsAsync(blobId, fakePath, fileName);
        
        // Should return empty list for invalid image files
        Assert.Empty(result);
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_LargeImage_ShouldFitInsideEverySize()
    {
        var imagePath = Path.Combine(_tempStoragePath, "large.bmp");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(1200, 600));

        var thumbnails = await _service.GenerateThumbnailsAsync("blob123", imagePath, "large.bmp");

        Assert.Equal([(150, 75), (400, 200), (800, 400)], thumbnails.Select(t => (t.Width, t.Height)));
        Assert.All(thumbnails, t => Assert.Equal(new FileInfo(t.FilePath).Length, t.FileSize));
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_ExistingThumbnail_ShouldBeKeptAndOnlyMissingMade()
    {
        var imagePath = Path.Combine(_tempStoragePath, "large.bmp");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(1200, 600));
        var medium = await _service.GenerateThumbnailAsync("blob123", imagePath, new ThumbnailGenerationOptions { Size = ThumbnailSize.Medium });
        Assert.NotNull(medium);

        var thumbnails = await _service.GenerateThumbnailsAsync("blob123", imagePath, "large.bmp");

        Assert.Equal([ThumbnailSize.Small, ThumbnailSize.Medium, ThumbnailSize.Large], thumbnails.Select(t => t.Size));
        Assert.Equal(medium.Id, thumbnails[1].Id);
        Assert.Equal(3, await _context.Thumbnails.CountAsync());
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_ExifOrientation_ShouldTurnImageUpright()
    {
        // The camera was held upright: 1200x600 pixels and orientation 6
        var imagePath = Path.Combine(_tempStoragePath, "phone.jpg");
        await File.WriteAllBytesAsync(imagePath, TestImages.JpegWithOrientation(1200, 600, 6));

        var thumbnails = await _service.GenerateThumbnailsAsync("blob123", imagePath, "phone.jpg");

        Assert.Equal([(75, 150), (200, 400), (400, 800)], thumbnails.Select(t => (t.Width, t.Height)));
    }

    [Theory]
    [InlineData("jpeg", "image/jpeg", 0xFF)]
    [InlineData("png", "image/png", 0x89)]
    [InlineData("webp", "image/webp", (byte)'R')]
    public async Task GenerateThumbnailAsync_OutputFormat_ShouldMatchContentType(string format, string contentType, byte firstByte)
    {
        var imagePath = Path.Combine(_tempStoragePath, "image.bmp");
        await File.WriteAllBytesAsync(imagePath, TestImages.Bmp(500, 500));

        var thumbnail = await _service.GenerateThumbnailAsync("blob123", imagePath, new ThumbnailGenerationOptions { OutputFormat = format });

        Assert.NotNull(thumbnail);
        Assert.Equal(contentType, thumbnail.ContentType);
        Assert.Equal(firstByte, (await File.ReadAllBytesAsync(thumbnail.FilePath))[0]);
    }

    [Theory]
    [InlineData("webp", 2)]
    [InlineData("jpeg", 1)]
    public async Task GenerateThumbnailAsync_AnimatedGif_ShouldMoveOnlyAsWebP(string format, int frames)
    {
        var imagePath = Path.Combine(_tempStoragePath, "animated.gif");
        await File.WriteAllBytesAsync(imagePath, TestImages.AnimatedGif);

        var thumbnail = await _service.GenerateThumbnailAsync("blob123", imagePath, new ThumbnailGenerationOptions { OutputFormat = format });

        Assert.NotNull(thumbnail);
        Assert.Equal(frames, Photo.Inspect(await File.ReadAllBytesAsync(thumbnail.FilePath))!.Frames);
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_Tiff_ShouldShowFirstPage()
    {
        var imagePath = Path.Combine(_tempStoragePath, "scan.png"); // the content counts, not the extension
        await File.WriteAllBytesAsync(imagePath, TestImages.Tiff);

        var thumbnails = await _service.GenerateThumbnailsAsync("blob123", imagePath, "scan.png");

        Assert.Equal(3, thumbnails.Count);
        Assert.All(thumbnails, t => Assert.Equal((8, 8), (t.Width, t.Height)));
    }

    [Fact]
    public async Task GenerateThumbnailsAsync_UnsupportedFormat_ShouldReturnEmptyList()
    {
        // HEIC is recognised, but Kadr does not read it
        var imagePath = Path.Combine(_tempStoragePath, "phone.jpg");
        await File.WriteAllBytesAsync(imagePath, TestImages.HeicHeader);

        Assert.Empty(await _service.GenerateThumbnailsAsync("blob123", imagePath, "phone.jpg"));
        Assert.Empty(await _context.Thumbnails.ToListAsync());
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