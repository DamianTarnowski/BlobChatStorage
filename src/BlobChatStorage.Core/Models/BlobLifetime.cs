namespace BlobChatStorage.Core.Models;

public static class BlobLifetime
{
    extension(BlobInfo blob)
    {
        public bool IsVisibleAt(DateTime utcNow) =>
            (!blob.IsDeleted || blob.DeletedAt > utcNow) &&
            (blob.ExpiresAt is null || blob.ExpiresAt > utcNow);
    }

    // SQLite returns timestamps without a kind. All instants in this store
    // are UTC. Explicit local values are converted only once, on input.
    internal static DateTime ToUtc(DateTime time) => time.Kind == DateTimeKind.Local
        ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    public static bool TryAdd(DateTime start, TimeSpan duration, out DateTime result)
    {
        if (duration > DateTime.MaxValue - start || duration < DateTime.MinValue - start)
        {
            result = default;
            return false;
        }
        result = start + duration;
        return true;
    }
}
