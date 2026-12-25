using BlobChatStorage.Api.Services;

namespace BlobChatStorage.Api.Tests;

public sealed class ProcessingJournalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("journal-tests-");
    private ProcessingJournal Open() => new(_root.FullName);

    [Fact]
    public void NoReaderCanStartBeforePublicationOrAlongsideAnotherReader()
    {
        var journal = Open();
        var id = Guid.NewGuid().ToString();
        string path;
        using (journal.Stage(id))
        {
            path = Assert.Single(Open().Pending());
            Assert.Null(ProcessingJournal.Claim(path));
        }
        using (var work = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(work);
            Assert.Equal(id, work.Id);
            Assert.Null(ProcessingJournal.Claim(path));
            work.BeginAttempt();
            work.Next();
        }
        using (var reopened = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(reopened);
            Assert.Equal(1, reopened.Stage);
            reopened.Complete();
        }
        Assert.Empty(journal.Pending());
    }

    [Fact]
    public void AbruptInterruptionsConsumeTheRetryBudgetAndParkOnlyTheFailedJob()
    {
        var journal = Open();
        using (journal.Stage(Guid.NewGuid().ToString())) { }
        var path = Assert.Single(journal.Pending());
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using (var job = ProcessingJournal.Claim(path))
            {
                Assert.NotNull(job);
                job.BeginAttempt();
                Assert.Equal(0, job.Stage);
                // No success acknowledgement, as after process death.
            }
            if (attempt < 3)
            {
                Assert.Null(ProcessingJournal.Claim(path));
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-2));
            }
        }
        Assert.True(File.Exists(Path.ChangeExtension(path, ".failed")));
        Assert.Empty(Open().Pending());

        using (journal.Stage(Guid.NewGuid().ToString())) { }
        using var next = ProcessingJournal.Claim(Assert.Single(Open().Pending()));
        Assert.NotNull(next);
        next.Complete();
    }

    [Fact]
    public void AGracefulShutdownPreservesBothTheStageAndTheRetryBudget()
    {
        var journal = Open();
        using (journal.Stage(Guid.NewGuid().ToString())) { }
        var path = Assert.Single(journal.Pending());
        using (var job = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(job);
            job.BeginAttempt();
            job.Next();
            job.BeginAttempt();
            job.Next();
        }
        for (var cycle = 0; cycle < 5; cycle++)
        {
            using var job = ProcessingJournal.Claim(path);
            Assert.NotNull(job);
            Assert.True(job.ReadyForEncoder);
            job.BeginAttempt();
            job.Interrupted();
        }
        using (var job = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(job);
            job.BeginAttempt();
            job.Next();
        }
        Assert.Empty(journal.Pending());
        Assert.False(File.Exists(Path.ChangeExtension(path, ".failed")));
    }

    [Fact]
    public void SlowFailureDoesNotConsumeTheBackoffBeforeReturning()
    {
        var journal = Open();
        using (journal.Stage(Guid.NewGuid().ToString())) { }
        var path = Assert.Single(journal.Pending());
        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var work = new ProcessingJournal.Work(file, 0))
        {
            work.BeginAttempt();
            // The attempt started two minutes ago. Its failure is being reported now.
            File.SetLastWriteTimeUtc(file.SafeFileHandle, DateTime.UtcNow.AddMinutes(-2));
        }
        Assert.Null(ProcessingJournal.Claim(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
        using var again = ProcessingJournal.Claim(path);
        Assert.NotNull(again);
        again.Complete();
    }

    [Fact]
    public void InterruptionAfterAFailureKeepsTheCorrectBackoff()
    {
        var journal = Open();
        using (journal.Stage(Guid.NewGuid().ToString())) { }
        var path = Assert.Single(journal.Pending());
        using (var job = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(job);
            job.BeginAttempt();
        }
        Assert.Null(ProcessingJournal.Claim(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-2));
        using (var retried = ProcessingJournal.Claim(path))
        {
            Assert.NotNull(retried);
            retried.BeginAttempt();
            retried.Interrupted();
        }
        // The first failed attempt remains recorded after graceful interruption.
        Assert.Null(ProcessingJournal.Claim(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
        using var afterBackoff = ProcessingJournal.Claim(path);
        Assert.NotNull(afterBackoff);
        afterBackoff.Complete();
    }

    [Fact]
    public void DirectoryFlushReportsAnUnavailableLinuxDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            BlobChatStorage.Core.Services.LocalStorageSync.DirectoryEntry(_root.FullName);
            Assert.Throws<IOException>(() =>
                BlobChatStorage.Core.Services.LocalStorageSync.DirectoryEntry(Path.Combine(_root.FullName, "absent")));
        }
    }

    public void Dispose()
    {
        if (_root.LinkTarget is null &&
            _root.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
            _root.Name.StartsWith("journal-tests-", StringComparison.Ordinal))
            _root.Delete(recursive: true);
    }
}
