namespace BlobChatStorage.Core.Services;

public interface IAtRestEncryptionService
{
    bool IsEnabled { get; }
    Task EncryptToStreamAsync(Stream input, Stream output);
    Task<Stream> DecryptToMemoryStreamAsync(Stream encryptedInput);
}


