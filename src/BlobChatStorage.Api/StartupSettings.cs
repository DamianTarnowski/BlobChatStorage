using System.Text;
using BlobChatStorage.Core.Services;

namespace BlobChatStorage.Api;

// Only messages that contain no configuration values may reach the console.
internal sealed class StartupConfigurationException(string message) : InvalidOperationException(message);

// Read once before creating any directories or opening a database.
internal static class StartupSettings
{
    internal const string JwtKey = "JWT:SecretKey";
    internal const string LinkKey = "SignedUrls:SecretKeyBase64";
    private const string StorageKey = "Storage:AtRestEncryptionKeyBase64";

    internal static string RequireJwt(IConfiguration configuration)
    {
        var key = configuration[JwtKey];
        if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) < 32)
            throw new StartupConfigurationException(
                "JWT:SecretKey requires at least 32 UTF-8 bytes. For a new Development profile run --init-local.");
        return key;
    }

    internal static byte[]? ReadSignedUrlKey(IConfiguration configuration)
    {
        var key = ReadBase64(configuration, LinkKey);
        if (key is { Length: < 32 })
            throw new StartupConfigurationException("SignedUrls:SecretKeyBase64 requires at least 32 decoded bytes.");
        return key;
    }

    internal static IAtRestEncryptionService? ReadEncryption(IConfiguration configuration)
    {
        var setting = configuration["Storage:AtRestEncryptionEnabled"];
        var enabled = false;
        if (!string.IsNullOrEmpty(setting) && !bool.TryParse(setting, out enabled))
            throw new StartupConfigurationException("Storage:AtRestEncryptionEnabled must be true or false.");

        var key = ReadBase64(configuration, StorageKey);
        if (key is null && !enabled) return null;
        if (key is not { Length: 32 })
            throw new StartupConfigurationException("Storage:AtRestEncryptionKeyBase64 requires exactly 32 decoded bytes.");
        return new AesGcmAtRestEncryptionService(key, enabled);
    }

    private static byte[]? ReadBase64(IConfiguration configuration, string name)
    {
        var value = configuration[name];
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new StartupConfigurationException($"{name} must be a Base64 value.");
        }
    }
}
