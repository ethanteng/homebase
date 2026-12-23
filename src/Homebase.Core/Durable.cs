using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Homebase.Core;

/// <summary>
/// Makes sure what's been written is on the drive itself, for before the only other copy of it goes. Anything else can wait
/// for the computer to get round to it, as it does within seconds.
/// </summary>
internal static class Durable
{
    /// <summary>Has a file, or what a folder lists, written out to the drive.</summary>
    public static void Flush(string path, bool folder = false)
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Open(path, 0);
        if (file < 0) throw Failed(path);
        try
        {
            // Not every kind of drive can do this for a folder, which then is written out with everything else.
            if (Sync(file) != 0 && !(folder && Unsupported()))
                throw Failed(path);
        }
        finally { _ = Close(file); }
    }

    /// <summary>
    /// Has the drive put down for good everything that's been written out to it. A Mac's drive otherwise only says it has:
    /// asked once, after everything, since each asking takes a spinning drive a turn or two.
    /// </summary>
    public static void Settle(string path)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var file = Open(path, 0);
        if (file < 0) throw Failed(path);
        try
        {
            if (Control(file, FullSync) != 0 && !Unsupported())
                throw Failed(path);
        }
        finally { _ = Close(file); }
    }

    private const int FullSync = 51;

    // EINVAL and ENOTSUP are used by filesystems that don't support directory sync.
    // Other failures (including EIO and ENODEV) must stop the move.
    private static bool Unsupported()
    {
        var error = Marshal.GetLastPInvokeError();
        return error == 22 || error == (OperatingSystem.IsMacOS() ? 45 : 95);
    }

    private static IOException Failed(string path)
    {
        var error = Marshal.GetLastPInvokeError();
        return new IOException($"“{Path.GetFileName(path)}” couldn’t be written to the drive: {new Win32Exception(error).Message}");
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Sync(int file);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Control(int file, int command);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int file);
}
