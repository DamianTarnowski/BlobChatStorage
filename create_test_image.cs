// Uruchom w katalogu głównym repo: dotnet run create_test_image.cs
#:project src/BlobChatStorage.Core/BlobChatStorage.Core.csproj
using Kadr;

// Stwórz 200x200 kolorowy obraz testowy: bitmapa zapisana ręcznie, z której Kadr robi JPEG
const int size = 200;
var bmp = new byte[54 + size * size * 3];
"BM"u8.CopyTo(bmp);
BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
bmp[10] = 54; // początek pikseli
bmp[14] = 40; // długość nagłówka
BitConverter.TryWriteBytes(bmp.AsSpan(18), size);
BitConverter.TryWriteBytes(bmp.AsSpan(22), size);
bmp[26] = 1;
bmp[28] = 24; // bity na piksel

for (var i = 0; i < size * size; i++)
{
    var red = i % size is >= 50 and < 150 && i / size is >= 50 and < 150;
    ReadOnlySpan<byte> bgr = red ? [0, 0, 255] : [230, 216, 173]; // czerwony kwadrat na jasnoniebieskim tle
    bgr.CopyTo(bmp.AsSpan(54 + i * 3));
}

var photo = (PhotoResult.Done)Photo.Process(bmp, new PhotoRequest { Output = PhotoOutput.Jpeg });
await File.WriteAllBytesAsync("test_image.jpg", photo.Bytes);
Console.WriteLine("Test image created: test_image.jpg");
