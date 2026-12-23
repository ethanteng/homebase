using System.Collections.Concurrent;
using System.Text;

namespace Homebase.Core;

/// <summary>
/// One person's folder on the drive that was added to this Uncloud (docs/technical.md, An added drive). It's in their My
/// files as an ordinary folder is, and is really a link to a folder on that drive: the one link in anybody's files that
/// Uncloud made, and so the one that's followed.
/// </summary>
/// <param name="Root">The person's own folder, which the link is at the top of.</param>
/// <param name="Name">What the link, and so the folder, is called there.</param>
/// <param name="Target">Where it leads: the person's folder on the drive.</param>
/// <param name="Marker">A file on the drive that says it's that one. Without it, whatever is at the drive's place isn't it.</param>
public sealed record DriveFolder(string Root, string Name, string Target, string Marker)
{
    public string Link { get; } = Path.Combine(Root, Name);

    public bool Connected => File.Exists(Marker);

    /// <summary>
    /// Refuses to go on while the drive isn't there, rather than finding nothing where it would be, or making something
    /// there. Once it is, the person's folder is made on it if it isn't yet, as when they joined while it was away.
    /// </summary>
    public void Require()
    {
        if (!Connected) throw Away();
        PathPolicy.RejectLink(Path.GetDirectoryName(Target)!);
        PathPolicy.RejectLink(Target);
        if (!Directory.Exists(Target)) Make(Target);
    }

    public LibraryException Away() => new($"“{Name}” isn’t connected. Connect it to the Uncloud computer, then try again.", "unavailable");

    /// <summary>Whether a full path is this folder or in it, by either way of saying where that is.</summary>
    public bool Holds(string fullPath) => Under(fullPath, Link) || Under(fullPath, Target);

    /// <summary>Whether a path in the person's files is this folder or in it, whether or not the drive is there.</summary>
    public bool HoldsRelative(string? path) =>
        path?.Split('/', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } top && Called(top) && IsAt(Path.Combine(Root, top));

    /// <summary>
    /// Whether a name leads here on a drive that takes capitals, and accents written another way, to be the same. What it
    /// leads to is still looked at.
    /// </summary>
    internal bool Called(string name)
    {
        if (name.Equals(Name, StringComparison.OrdinalIgnoreCase)) return true;
        try { return name.Normalize(NormalizationForm.FormC).Equals(Name.Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase); }
        // Not text.
        catch (ArgumentException) { return false; }
    }

    /// <summary>Whether what's at a path is the link Uncloud made, leading where it was made to.</summary>
    internal bool IsAt(string path)
    {
        try { return new FileInfo(path).LinkTarget == Target; }
        // Not a name anything here has.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static void Make(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal static bool Under(string path, string folder) =>
        path.StartsWith(folder, StringComparison.Ordinal) && (path.Length == folder.Length || path[folder.Length] == Path.DirectorySeparatorChar);
}

/// <summary>
/// Everybody's folder on the added drive, by their own folder. Paths are checked in many places that know nothing but whose
/// folder they're in, so which link may be followed is kept here for all of them. Only <see cref="Accounts.AddedDrive"/>
/// says so, from the host's own database: a link that reached anybody's files another way is followed by nobody.
/// </summary>
public static class DriveFolders
{
    private static readonly ConcurrentDictionary<string, DriveFolder> Known = new(StringComparer.Ordinal);

    /// <summary>The folder on the added drive of whoever's files are in <paramref name="root"/>, or null when they have none.</summary>
    public static DriveFolder? At(string root) => Known.GetValueOrDefault(root);

    /// <summary>The folder on the added drive that a full path is in, whosever it is, or null when it's on the main drive.</summary>
    public static DriveFolder? Of(string fullPath)
    {
        foreach (var (_, drive) in Known)
            if (drive.Holds(fullPath)) return drive;
        return null;
    }

    /// <summary>Whether two places are on the same drive, as far as Uncloud keeps them apart.</summary>
    public static bool Together(string one, string other) => Of(one)?.Marker == Of(other)?.Marker;

    /// <summary>The folder a link that's being listed is, or null when it's a link like any other.</summary>
    internal static DriveFolder? Listed(FileSystemInfo entry) =>
        !Known.IsEmpty && Path.GetDirectoryName(entry.FullName) is { } root && At(root) is { } drive
            && entry.Name.Equals(Path.GetFileName(drive.Link), StringComparison.Ordinal) && entry.LinkTarget == drive.Target ? drive : null;

    internal static void Know(DriveFolder drive)
    {
        Known[drive.Root] = drive;
        // The host's folder has moved, and theirs with it: what's on the drive is reached from there now.
        foreach (var (root, other) in Known)
            if (root != drive.Root && other.Target == drive.Target) Known.TryRemove(root, out _);
    }

    internal static void Forget(string root) => Known.TryRemove(root, out _);
}
