#:package Magick.NET-Q8-AnyCPU@15.1.2

using ImageMagick;
using ImageMagick.Drawing;

using var image = new MagickImage(MagickColors.LightBlue, 200, 200);
new Drawables().FillColor(MagickColors.Red).Rectangle(50, 50, 149, 149).Draw(image);
await image.WriteAsync("test_image.jpg", MagickFormat.Jpeg);
Console.WriteLine("Zapisano plik test_image.jpg.");
