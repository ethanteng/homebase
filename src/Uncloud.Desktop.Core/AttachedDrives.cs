using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Uncloud.Desktop;

/// <summary>A drive connected to this Mac, and how much room it has.</summary>
public sealed record AttachedDrive(string Name, string Path, long FreeBytes);

/// <summary>The drives connected to this Mac besides its own, with the roomiest first.</summary>
public static partial class AttachedDrives
{
    private const string Volumes = "/Volumes/";

    public static IReadOnlyList<AttachedDrive> List()
    {
        var found = new List<AttachedDrive>();
        var apart = Apart(Mounted());
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                var path = drive.RootDirectory.FullName.TrimEnd('/');
                // One that can't be written on says it has no room. A shared folder of another computer isn't a drive of this one.
                if (Shown(path) && apart.Contains(path) && drive is { IsReady: true, DriveType: not DriveType.Network, AvailableFreeSpace: > 0 })
                    found.Add(new AttachedDrive(System.IO.Path.GetFileName(path), path, drive.AvailableFreeSpace));
            }
            // Taken out just now.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderByDescending(drive => drive.FreeBytes).ToArray();
    }

    /// <summary>
    /// What's on a disk of its own, from what <c>mount</c> says is where. A volume on the disk macOS itself is on shares its
    /// room, and one that Finder doesn't show, such as Recovery, isn't for anybody's files.
    /// </summary>
    internal static IReadOnlySet<string> Apart(string mounted)
    {
        var all = mounted.Split('\n').Select(line => Mount().Match(line)).Where(line => line.Success)
            .Select(line => (Disk: line.Groups[1].Value, Path: line.Groups[2].Value, How: line.Groups[3].Value.Split(", "))).ToArray();
        var own = all.Where(one => one.Path == "/").Select(one => one.Disk).ToHashSet();
        return all.Where(one => !own.Contains(one.Disk) && !one.How.Contains("nobrowse") && !one.How.Contains("read-only")).Select(one => one.Path).ToHashSet();
    }

    [GeneratedRegex(@"^/dev/(disk\d+)\S* on (.+) \(([^()]*)\)$")]
    private static partial Regex Mount();

    private static string Mounted()
    {
        try
        {
            using var mount = Process.Start(new ProcessStartInfo("/sbin/mount") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var said = mount.StandardOutput.ReadToEnd();
            mount.WaitForExit();
            return said;
        }
        // Not known this time, so none are offered. It's asked again in a moment.
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { return ""; }
    }

    internal static bool Shown(string path) =>
        path.StartsWith(Volumes, StringComparison.Ordinal) && path.Length > Volumes.Length
        && !path[Volumes.Length..].Contains('/') && path[Volumes.Length] != '.';
}
