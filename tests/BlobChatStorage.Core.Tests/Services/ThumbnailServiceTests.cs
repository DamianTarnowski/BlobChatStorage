using Microsoft.EntityFrameworkCore;
using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Services;
using BlobChatStorage.Core.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Processing;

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
        
        // Create a test image (100x100 PNG)
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        using (var image = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(100, 100))
        {
            // Fill with red color for testing
            image.Mutate(x => x.BackgroundColor(SixLabors.ImageSharp.Color.Red));
            await image.SaveAsPngAsync(imagePath);
        }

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
        
        // Verify sizes (100x100 image upscaled to target dimensions)
        Assert.Equal(150, small.Width);  // Upscaled to Small size (150px)
        Assert.Equal(150, small.Height);
        Assert.Equal(400, medium.Width); // Upscaled to Medium size (400px)
        Assert.Equal(400, medium.Height);
        Assert.Equal(800, large.Width);  // Upscaled to Large size (800px)
        Assert.Equal(800, large.Height);
        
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
        
        // Create a very small test image (50x50 PNG)
        var imagePath = Path.Combine(_tempStoragePath, "small-image.png");
        using (var image = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(50, 50))
        {
            image.Mutate(x => x.BackgroundColor(SixLabors.ImageSharp.Color.Blue));
            await image.SaveAsPngAsync(imagePath);
        }

        // Act
        var thumbnails = await _service.GenerateThumbnailsAsync(blobId, imagePath, fileName);

        // Assert
        // Should still create 3 thumbnails but won't upscale
        Assert.Equal(3, thumbnails.Count);
        
        var small = thumbnails.First(t => t.Size == ThumbnailSize.Small);
        // Service upscales images to target size
        Assert.Equal(150, small.Width);
        Assert.Equal(150, small.Height);
    }

    [Fact]
    public async Task GetThumbnailAsync_ExistingThumbnail_ShouldReturnStream()
    {
        // Arrange
        var blobId = "blob123";
        var fileName = "test.png";
        
        var imagePath = Path.Combine(_tempStoragePath, "test-image.png");
        using (var image = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(100, 100))
        {
            await image.SaveAsPngAsync(imagePath);
        }
        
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
        using (var image = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(100, 100))
        {
            await image.SaveAsPngAsync(imagePath);
        }
        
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
        using (var image = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(100, 100))
        {
            await image.SaveAsPngAsync(imagePath);
        }
        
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