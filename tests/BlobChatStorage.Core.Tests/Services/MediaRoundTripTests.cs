using BlobChatStorage.Core.Data;
using BlobChatStorage.Core.Models;
using BlobChatStorage.Core.Services;
using ImageMagick;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BlobChatStorage.Core.Tests.Services;

public sealed class MediaRoundTripTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("blob-media-");

    private BlobDbContext Open()
    {
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root.FullName, "photos.db"), Pooling = false
        };
        return new BlobDbContext(new DbContextOptionsBuilder<BlobDbContext>()
            .UseSqlite(settings.ConnectionString).Options);
    }

    private async Task<BlobInfo> ImportAsync(MemoryStream data, string fileName)
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        data.Position = 0;
        return await new SqliteBlobService(db, _root.FullName).UploadAsync(fileName, data, "studio");
    }

    private async Task<BlobInfo> SourceAsync(uint width = 80, uint height = 40)
    {
        using var sample = new MagickImage(MagickColors.Transparent, width, height);
        using var data = new MemoryStream();
        await sample.WriteAsync(data, MagickFormat.Png);
        return await ImportAsync(data, "tile.png");
    }

    private async Task<ThumbnailInfo> GenerateAsync(BlobInfo source, string format, bool fit = true, int quality = 85)
    {
        await using var db = Open();
        var thumbnail = await new ThumbnailService(db, _root.FullName).GenerateThumbnailAsync(
            source.Id, source.FilePath, new()
            {
                Size = ThumbnailSize.Small, OutputFormat = format,
                PreserveAspectRatio = fit, Quality = quality
            });
        return Assert.IsType<ThumbnailInfo>(thumbnail);
    }

    [Theory]
    [InlineData("png", "image/png", MagickFormat.Png)]
    [InlineData("jpg", "image/jpeg", MagickFormat.Jpeg)]
    [InlineData("webp", "image/webp", MagickFormat.WebP)]
    public async Task MimeTypeAndPixelsAgreeWithTheRequestedOutput(string format, string mediaType, MagickFormat expected)
    {
        var source = await SourceAsync();
        var info = await GenerateAsync(source, format);
        using var image = new MagickImage(info.FilePath);
        Assert.Equal(expected, image.Format);
        Assert.Equal(mediaType, info.ContentType);
        Assert.Equal(150u, image.Width);
        Assert.Equal(75u, image.Height);
        Assert.Equal(info.FileSize, new FileInfo(info.FilePath).Length);
        using var pixels = image.GetPixels();
        var corner = pixels.GetPixel(0, 0).ToColor()!;
        if (expected == MagickFormat.Jpeg)
        {
            Assert.True(corner.R > 245 && corner.G > 245 && corner.B > 245);
        }
        else
        {
            Assert.True(image.HasAlpha);
            Assert.Equal(0, corner.A);
        }
    }

    [Fact]
    public async Task ExtremeAspectRatioKeepsOnePixelOnTheShortSide()
    {
        var source = await SourceAsync(1, 2000);
        var info = await GenerateAsync(source, "png");
        Assert.Equal((1, 150), (info.Width, info.Height));
        using var image = new MagickImage(info.FilePath);
        Assert.Equal((1u, 150u), (image.Width, image.Height));
    }

    [Fact]
    public async Task MissingOrChangedPreviewIsRegeneratedWithoutDuplicatingTheRow()
    {
        var source = await SourceAsync();
        var first = await GenerateAsync(source, "webp");
        var same = await GenerateAsync(source, "webp");
        Assert.Equal(first.FilePath, same.FilePath);
        Assert.StartsWith(Path.Combine(_root.FullName, "thumbnails") + Path.DirectorySeparatorChar,
            Path.GetFullPath(first.FilePath));
        File.Delete(first.FilePath);

        var repaired = await GenerateAsync(source, "webp");
        Assert.True(File.Exists(repaired.FilePath));
        var jpeg = await GenerateAsync(source, "jpeg", fit: false);
        Assert.Equal((150, 150), (jpeg.Width, jpeg.Height));
        Assert.False(File.Exists(repaired.FilePath));
        using var image = new MagickImage(jpeg.FilePath);
        Assert.Equal(MagickFormat.Jpeg, image.Format);
        await using var db = Open();
        Assert.Single(await db.Thumbnails.ToListAsync());
    }

    [Fact]
    public async Task IndependentWorkersShareOneCompleteThumbnail()
    {
        var source = await SourceAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => GenerateAsync(source, "webp")));
        var thumbnail = Assert.Single(results.Select(i => i.FilePath).Distinct());
        using var decoded = new MagickImage(thumbnail);
        Assert.Equal(MagickFormat.WebP, decoded.Format);
        await using var db = Open();
        Assert.Single(await db.Thumbnails.ToListAsync());
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(thumbnail)!));
    }

    [Fact]
    public async Task QualityAndAspectSettingsArePartOfTheCachedVariant()
    {
        var source = await SourceAsync();
        var first = await GenerateAsync(source, "webp", quality: 70);
        var second = await GenerateAsync(source, "webp", quality: 90);
        var third = await GenerateAsync(source, "webp", fit: false, quality: 90);
        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.NotEqual(second.FilePath, third.FilePath);
        Assert.Equal(150, third.Height);
        Assert.False(File.Exists(first.FilePath));
        Assert.False(File.Exists(second.FilePath));
    }

    [Theory]
    [InlineData(MagickFormat.Tiff, "pages.tiff", 1)]
    [InlineData(MagickFormat.Gif, "slides.gif", 2)]
    public async Task DocumentPagesAndAnimationFramesAreDifferent(MagickFormat input, string name, int count)
    {
        using var frames = new MagickImageCollection
        {
            new MagickImage(MagickColors.Red, 80, 40) { AnimationDelay = 20 },
            new MagickImage(MagickColors.Blue, 80, 40) { AnimationDelay = 20 }
        };
        using var data = new MemoryStream();
        await frames.WriteAsync(data, input);
        var source = await ImportAsync(data, name);
        await using var db = Open();
        var result = await new CompressionService(db, _root.FullName).CompressAsync(
            source.Id, source.FilePath, name, new() { WebPLossless = true });
        Assert.Equal(CompressionStatus.Completed, result!.Status);
        using var saved = new MagickImageCollection(result.FilePath);
        Assert.Equal(count, saved.Count);
        Assert.Equal((80u, 40u), (saved[0].Width, saved[0].Height));
        Assert.All(saved, frame => Assert.Equal(MagickFormat.WebP, frame.Format));
    }

    [Fact]
    public async Task TiffOrientationIsAppliedBeforeTheSizeIsComputed()
    {
        using var sample = new MagickImage(MagickColors.Red, 80, 40) { Orientation = Orientation.RightTop };
        using var data = new MemoryStream();
        await sample.WriteAsync(data, MagickFormat.Tiff);
        var source = await ImportAsync(data, "rotated.tiff");
        var info = await GenerateAsync(source, "png");
        Assert.Equal((75, 150), (info.Width, info.Height));
        using var output = new MagickImage(info.FilePath);
        Assert.Equal((75u, 150u), (output.Width, output.Height));
    }

    private sealed class FfmpegFactAttribute : FactAttribute
    {
        public FfmpegFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("BLOBCHAT_TEST_FFMPEG") != "1")
                Skip = "Set BLOBCHAT_TEST_FFMPEG=1 with FFmpeg on PATH to check actual video files.";
        }
    }

    [FfmpegFact]
    public async Task AShortClipProducesAPreviewAndOneUsableFilePerBitrate()
    {
        var path = Path.Combine(_root.FullName, "short test.mp4");
        var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=c=navy:s=320x180:r=10:d=0.6", "-an", "-c:v", "libx264", "-threads", "2", path })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        using var input = new MemoryStream(await File.ReadAllBytesAsync(path));
        var source = await ImportAsync(input, "short clip.mp4");

        await using var db = Open();
        var variants = new CompressionService(db, _root.FullName);
        var first = await variants.CompressAsync(source.Id, source.FilePath, source.FileName, new()
        {
            PreferredType = CompressionType.VideoOptimization,
            VideoBitrates = [350, 600, 350]
        });
        Assert.Equal(CompressionStatus.Completed, first!.Status);
        Assert.True(File.Exists(first.FilePath));
        var stored = (await variants.GetCompressionInfosAsync(source.Id)).OrderBy(v => v.BitrateKbps).ToList();
        Assert.Equal(new int?[] { 350, 600 }, stored.Select(v => v.BitrateKbps));
        Assert.All(stored, item =>
        {
            Assert.Equal(CompressionStatus.Completed, item.Status);
            Assert.Equal(".mp4", item.CompressedFormat);
            Assert.True(item.CompressedSize > 0);
            Assert.Equal(item.CompressedSize, new FileInfo(item.FilePath).Length);
        });
        var preview = await GenerateAsync(source, "png");
        Assert.All(stored, item =>
        {
            Assert.Equal(320, item.Width);
            Assert.Equal(180, item.Height);
            Assert.Equal("180p", item.VariantLabel);
        });
        var stats = await variants.GetCompressionStatsAsync();
        Assert.Equal(1, stats.TotalFilesCompressed);
        Assert.Equal(source.Size, stats.TotalOriginalSize);
        Assert.Equal(stored.Sum(i => i.CompressedSize), stats.TotalCompressedSize);
        Assert.Equal(stats.TotalCompressedSize / (double)source.Size, stats.AverageCompressionRatio, 6);
        Assert.Equal(150, preview.Width);
        Assert.InRange(preview.Height, 83, 85);
    }

    [FfmpegFact]
    public async Task LogicalVideoNameWorksWithAnExtensionlessPayload()
    {
        var path = Path.Combine(_root.FullName, "clip.mp4");
        var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=c=red:s=256x144:r=10:d=0.5", "-an", "-c:v", "libx264", "-threads", "2", path })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        using var input = new MemoryStream(await File.ReadAllBytesAsync(path));
        var source = await ImportAsync(input, "payload");
        var reference = await ImportAsync(input, "clip.mp4");
        Assert.Equal(source.FilePath, reference.FilePath);
        Assert.False(Path.HasExtension(reference.FilePath));

        await using var db = Open();
        var thumbnails = new ThumbnailService(db, _root.FullName);
        var all = await thumbnails.GenerateThumbnailsAsync(reference.Id, reference.FilePath, reference.FileName);
        Assert.Equal(3, all.Count);
        foreach (var thumbnail in all)
        {
            using var image = new MagickImage(thumbnail.FilePath);
            Assert.Equal(MagickFormat.WebP, image.Format);
            Assert.Equal((uint)thumbnail.Size, image.Width);
        }
        var png = await GenerateAsync(reference, "png");
        Assert.Equal("image/png", png.ContentType);
        Assert.Equal(150, png.Width);
        Assert.InRange(png.Height, 83, 85);
    }

    [FfmpegFact]
    public async Task AudioOnlyContainerIsNotPublishedAsVideo()
    {
        var path = Path.Combine(_root.FullName, "silent.mp4");
        var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
            "-t", "0.4", "-c:a", "aac", "-threads", "2", path })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        using var input = new MemoryStream(await File.ReadAllBytesAsync(path));
        var source = await ImportAsync(input, "silent.mp4");
        await using var db = Open();
        var variants = new CompressionService(db, _root.FullName);
        var result = await variants.CompressAsync(source.Id, source.FilePath, source.FileName, new() { VideoBitrates = [350] });
        Assert.Equal(CompressionStatus.Failed, result!.Status);
        Assert.Empty(await db.Compressions.ToListAsync());
        Assert.Empty(Directory.GetFiles(Path.Combine(_root.FullName, "compressed"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DeletingOneCopyRemovesOnlyItsOwnPreviewsAndCompressedFiles()
    {
        var source = await SourceAsync();
        var preview = await GenerateAsync(source, "webp");
        await using var db = Open();
        var variants = new CompressionService(db, _root.FullName);
        var result = await variants.CompressAsync(source.Id, source.FilePath, source.FileName, new() { Quality = 145 });
        Assert.Equal(100, result!.Quality);
        var store = new SqliteBlobService(db, _root.FullName);
        var copy = await store.UploadAsync("copy.png", new MemoryStream(await File.ReadAllBytesAsync(source.FilePath)), "second");
        var survivor = await GenerateAsync(copy, "png");
        Assert.True(await store.DeleteAsync(source.Id));
        Assert.False(File.Exists(preview.FilePath));
        Assert.False(File.Exists(result.FilePath));
        Assert.True(File.Exists(copy.FilePath));
        Assert.True(File.Exists(survivor.FilePath));
        Assert.Empty(await db.Compressions.AsNoTracking().ToListAsync());
        Assert.Equal(copy.Id, (await db.Thumbnails.AsNoTracking().SingleAsync()).BlobId);
    }

    [Fact]
    public async Task RejectedPreviewReplacementKeepsTheOriginalAndReleasesStagedFiles()
    {
        var source = await SourceAsync();
        var original = await GenerateAsync(source, "png");
        await using var db = Open();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_preview BEFORE UPDATE ON Thumbnails
            BEGIN SELECT RAISE(ABORT, 'temporarily unavailable'); END;
            """);
        var service = new ThumbnailService(db, _root.FullName);
        var rejected = await service.GenerateThumbnailAsync(source.Id, source.FilePath, new()
        {
            Size = ThumbnailSize.Small, OutputFormat = "jpg"
        });
        Assert.Null(rejected);
        var opened = await service.OpenThumbnailAsync(source.Id, ThumbnailSize.Small);
        Assert.NotNull(opened);
        await using var content = opened.Stream;
        Assert.Equal("image/png", opened.ContentType);
        using var decoded = new MagickImage(content);
        Assert.Equal(MagickFormat.Png, decoded.Format);
        Assert.Equal(original.FilePath, Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(original.FilePath)!)));
    }

    [Fact]
    public async Task RejectedCompressionReleasesBothCandidateAndStagedFiles()
    {
        var source = await SourceAsync();
        await using var db = Open();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_compression BEFORE INSERT ON Compressions
            BEGIN SELECT RAISE(ABORT, 'temporarily unavailable'); END;
            """);
        var service = new CompressionService(db, _root.FullName);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CompressAsync(source.Id, source.FilePath, source.FileName));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root.FullName, "compressed"), "*", SearchOption.AllDirectories));
        Assert.Equal(0, await db.SaveChangesAsync());
        Assert.True(File.Exists(source.FilePath));
    }

    public void Dispose()
    {
        if (_root.LinkTarget is null &&
            _root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
            _root.Name.StartsWith("blob-media-", StringComparison.Ordinal))
            _root.Delete(recursive: true);
    }
}
