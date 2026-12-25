namespace BlobChatStorage.Core.Services;

/// <summary>
/// Stage work before a metadata commit. Releasing the handle allows the
/// worker to look up the committed object. It ignores rolled-back ids.
/// </summary>
public interface IBlobProcessingJournal
{
    IDisposable Stage(string id);
}
