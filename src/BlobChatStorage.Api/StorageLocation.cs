namespace BlobChatStorage.Api;

internal static class StorageLocation
{
    internal static string Resolve(string? configured, bool development)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured, Directory.GetCurrentDirectory());

        // Preserve the deployment layout. Development data belongs to the
        // current OS user, separate from a checkout and its publish output.
        if (!development)
            return Path.Combine(Directory.GetCurrentDirectory(), "storage");

        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create);
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Ustaw Storage:RootPath dla lokalnego magazynu.");
        return Path.Combine(root, "BlobChatStorage", "Development");
    }
}
