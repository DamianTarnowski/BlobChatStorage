using System.Buffers.Binary;
using Kadr;

namespace BlobChatStorage.Core.Tests;

/// <summary>Images for the tests, written by hand.</summary>
internal static class TestImages
{
    /// <summary>A light blue bitmap of 24 bits with a red square in the middle.</summary>
    public static byte[] Bmp(int width, int height)
    {
        var stride = (width * 3 + 3) / 4 * 4;
        var file = new byte[54 + stride * height];
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 24);

        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var red = x >= width / 4 && x < width * 3 / 4 && y >= height / 4 && y < height * 3 / 4;
                ReadOnlySpan<byte> bgr = red ? [0, 0, 255] : [230, 216, 173];
                bgr.CopyTo(file.AsSpan(54 + y * stride + x * 3));
            }

        return file;
    }

    /// <summary>A JPEG with an EXIF block that holds nothing but the orientation.</summary>
    public static byte[] JpegWithOrientation(int width, int height, byte orientation)
    {
        var jpeg = ((PhotoResult.Done)Photo.Process(Bmp(width, height), new PhotoRequest { Output = PhotoOutput.Jpeg })).Bytes;
        byte[] exif =
        [
            0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    /// <summary>The start of a photo from an iPhone.</summary>
    public static byte[] HeicHeader => [0, 0, 0, 24, .. "ftypheic"u8, 0, 0, 0, 0, .. "heicmif1"u8, .. new byte[64]];

    /// <summary>Two frames of one pixel, a red one and a blue one.</summary>
    public static byte[] AnimatedGif
    {
        get
        {
            static byte[] Frame(byte codes) => [0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, codes, 0x01, 0];
            return [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 0, 255, .. Frame(0x44), .. Frame(0x4C), 0x3B];
        }
    }

    /// <summary>A PNG that says it has two frames.</summary>
    public static byte[] AnimatedPng
    {
        get
        {
            var png = ((PhotoResult.Done)Photo.Process(Bmp(8, 8), new PhotoRequest { Output = PhotoOutput.Png })).Bytes;
            byte[] chunk = [.. "acTL"u8, 0, 0, 0, 2, 0, 0, 0, 0];
            var sum = new byte[4];
            var crc = uint.MaxValue;
            foreach (var value in chunk)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(sum, ~crc);
            return [.. png[..33], 0, 0, 0, 8, .. chunk, .. sum, .. png[33..]]; // right after the header
        }
    }

    /// <summary>A grey scan of 8 by 8 pixels, not compressed.</summary>
    public static byte[] Tiff
    {
        get
        {
            (ushort Tag, ushort Type, uint Value)[] entries =
            [
                (256, 4, 8), (257, 4, 8), (258, 3, 8), (259, 3, 1), (262, 3, 1), (273, 4, 8), (277, 3, 1), (278, 4, 8), (279, 4, 64)
            ];
            var file = new byte[8 + 64 + 2 + entries.Length * 12 + 4];
            "II*\0"u8.CopyTo(file);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 72);
            for (var i = 0; i < 64; i++) file[8 + i] = (byte)(i * 4);
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(72), (short)entries.Length);
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = file.AsSpan(74 + i * 12);
                BinaryPrimitives.WriteUInt16LittleEndian(entry, entries[i].Tag);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], entries[i].Type);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], entries[i].Value);
            }

            return file;
        }
    }
}
