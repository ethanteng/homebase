using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Uncloud.Desktop;

/// <summary>A newer Uncloud than the one running, and where to download it.</summary>
public sealed record AvailableUpdate(string Version, Uri Download);

/// <summary>
/// Whether there is a newer Uncloud to download. For the Mac app, every build of main that passes CI replaces
/// the disk images in the <c>mac-latest</c> release, with a small <c>version.json</c> beside them
/// saying which version they are — the same <c>1.N</c> this app was stamped with (<c>0.N</c> until
/// January 2027), which only goes up. That file is uploaded after the disk images, so it never names a version that isn't there
/// to download yet.
/// </summary>
/// <param name="current">
/// This app's version, such as "0.512", or null for a build that wasn't packaged, which has no
/// version to compare and never offers one.
/// </param>
/// <param name="feed">Where that file is.</param>
/// <param name="download">Where to get the newer one.</param>
public sealed class UpdateCheck(HttpClient http, string? current, Uri feed, Uri download)
{
    /// <param name="architecture">Which Mac this is, so the download is the one that runs on it.</param>
    public UpdateCheck(HttpClient http, string? current, Architecture architecture)
        : this(http, current, Feed, new Uri(Release + (architecture is Architecture.Arm64
            ? "Uncloud-osx-arm64.dmg"
            : "Uncloud-osx-x64.dmg"))) { }

    /// <summary>
    /// The same for the Linux command, which has a release of its own (<c>linux-latest</c>) so that a change to only
    /// one of them offers nobody an update to the other. Its installer is what brings the newer one.
    /// </summary>
    public static UpdateCheck ForLinux(HttpClient http, string? current) => new(http, current, LinuxFeed, LinuxInstaller);

    private const string LinuxRelease = "https://github.com/ethanteng/homebase/releases/download/linux-latest/";
    public static readonly Uri LinuxFeed = new(LinuxRelease + "version.json");
    public static readonly Uri LinuxInstaller = new(LinuxRelease + "install.sh");

    private const string Release = "https://github.com/ethanteng/homebase/releases/download/mac-latest/";

    /// <summary>What CI publishes beside the disk images: <c>{"version": "0.512", "build": "abc1234"}</c>.</summary>
    public static readonly Uri Feed = new(Release + "version.json");

    /// <summary>For a Mac, its disk image: the same links as the help page and the purchase email.</summary>
    public Uri Download { get; } = download;

    /// <summary>Whether this copy has a version to compare at all.</summary>
    public bool CanCheck => Parse(current) is not null;

    internal string? CurrentVersion => current;

    /// <summary>
    /// The newer version there is to download, or null when this is the latest. Throws when the
    /// answer can't be had or read — offline, or the release part way through being replaced — so
    /// the caller can try again sooner than it otherwise would.
    /// </summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        if (Parse(current) is not { } installed) return null;
        using var answer = await http.GetAsync(feed, cancellationToken);
        answer.EnsureSuccessStatusCode();
        var latest = await answer.Content.ReadFromJsonAsync<Latest>(cancellationToken);
        if (latest?.Version is not { } version || Parse(version) is not { } published)
            throw new JsonException("The release file did not contain a valid version.");
        return published > installed ? new AvailableUpdate(version, Download) : null;
    }

    /// <summary>Whether a version is newer than this copy, so that it's still waiting to be installed.</summary>
    public bool IsWaiting(string? version) => IsNewer(version, current);

    /// <summary>Whether one version comes after another. False when either isn't one.</summary>
    public static bool IsNewer(string? version, string? than) =>
        Parse(version) is { } theirs && Parse(than) is { } mine && theirs > mine;

    /// <summary>"0.512" as a version, or null for anything that isn't one.</summary>
    internal static Version? Parse(string? version) =>
        System.Version.TryParse(version, out var parsed) ? parsed : null;

    private sealed record Latest(string? Version, string? Build);
}
