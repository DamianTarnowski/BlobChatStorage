using Kadr;

namespace BlobChatStorage.Core.Services;

/// <summary>Jedyne miejsce, w którym ustalamy, jakie obrazy przyjmuje Kadr.</summary>
internal static class PhotoSettings
{
    /// <summary>
    /// Domyślne limity Kadru (64 mln pikseli, bok do 16 384), a plik do 50 MB, tak jak <see cref="Models.CompressionOptions.MaxFileSize"/>.
    /// </summary>
    public static PhotoLimits Limits { get; } = PhotoLimits.Default with { MaxBytes = 50 * 1024 * 1024 };

    /// <summary>
    /// Miniaturka powstaje także z pierwszej strony skanu TIFF. Kompresja go nie przyjmuje, bo jej wynik zastępuje oryginał, a skan może mieć więcej stron.
    /// </summary>
    public static PhotoLimits ThumbnailLimits { get; } = Limits.Accepting(PhotoFormat.Tiff);
}
