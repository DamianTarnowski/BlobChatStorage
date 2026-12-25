using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BlobChatStorage.Core.Services;

/// <summary>Sync a new directory entry before acknowledging it in the local database.</summary>
public static partial class LocalStorageSync
{
    // File.OpenHandle rejects directories. On Linux use a read-only directory
    // descriptor, then delegate flushing and ownership to the runtime.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenDirectory(string path, int flags);

    public static void DirectoryEntry(string directory)
    {
        if (!OperatingSystem.IsLinux()) return;
        const int closeOnExec = 0x80000; // O_RDONLY | O_CLOEXEC on Linux
        var fd = OpenDirectory(directory, closeOnExec);
        if (fd < 0)
            throw new IOException("Nie otwarto katalogu do synchronizacji.", new Win32Exception(Marshal.GetLastPInvokeError()));
        using var handle = new SafeFileHandle(fd, ownsHandle: true);
        RandomAccess.FlushToDisk(handle);
    }
}
