using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

// Stwórz 200x200 kolorowy obraz testowy
using var image = new Image<Rgba32>(200, 200);

image.Mutate(x => x
    .BackgroundColor(Color.LightBlue)
    .Fill(Color.Red, new Rectangle(50, 50, 100, 100)));

await image.SaveAsJpegAsync("test_image.jpg");
Console.WriteLine("Test image created: test_image.jpg");