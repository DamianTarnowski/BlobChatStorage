using ImageMagick;

namespace BlobChatStorage.Core.Services;

internal static class RasterInput
{
    // Blob objects need not have an extension. Pick a decoder from the
    // supported raster signatures and leave validation to the decoder.
    public static async ValueTask<MagickFormat?> DetectAsync(FileStream stream)
    {
        if (stream.Length < 12) return null;
        var header = new byte[12];
        await stream.ReadExactlyAsync(header);
        stream.Position = 0;
        var data = header.AsSpan();
        if (data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff) return MagickFormat.Jpeg;
        if (data[0] == 0x89 && data[1..].StartsWith("PNG\r\n\x1a\n"u8)) return MagickFormat.Png;
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return MagickFormat.Gif;
        if (data.StartsWith("RIFF"u8) && data[8..].SequenceEqual("WEBP"u8)) return MagickFormat.WebP;
        if (data.StartsWith("BM"u8)) return MagickFormat.Bmp;
        if (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8) ||
            data.StartsWith("II+\0"u8) || data.StartsWith("MM\0+"u8)) return MagickFormat.Tiff;
        return null;
    }

    internal static void Prepare(IMagickImage<byte> image, bool removeMetadata)
    {
        image.AutoOrient();
        image.ResetPage();
        if (image.GetColorProfile() is not null)
            image.TransformColorSpace(ColorProfiles.SRGB);
        else if (image.ColorSpace != ColorSpace.sRGB)
            image.ColorSpace = ColorSpace.sRGB;
        if (removeMetadata) image.Strip();
    }
}
