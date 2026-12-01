using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Uncloud.Desktop;

/// <summary>A newer Uncloud for Mac than the one running, and where to download it.</summary>
public sealed record AvailableUpdate(string Version, Uri Download);

/// <summary>
/// Whether there is a newer Uncloud for Mac to download. Every build of main that passes CI replaces
/// the disk images in the <c>mac-latest</c> release, with a small <c>version.json</c> beside them
/// saying which version they are — the same <c>0.N</c> this app was stamped with, which only goes
/// up. That file is uploaded after the disk images, so it never names a version that isn't there
/// to download yet.
/// </summary>
/// <param name="current">
/// This app's version, such as "0.512", or null for a build that wasn't packaged, which has no
/// version to compare and never offers one.
/// </param>
/// <param name="architecture">Which Mac this is, so the download is the one that runs on it.</param>
public sealed class UpdateCheck(HttpClient http, string? current, Architecture architecture)
{
    private const string Release = "https://github.com/ethanteng/homebase/releases/download/mac-latest/";

    /// <summary>What CI publishes beside the disk images: <c>{"version": "0.512", "build": "abc1234"}</c>.</summary>
    public static readonly Uri Feed = new(Release + "version.json");

    /// <summary>The disk image for this Mac: the same links as the help page and the purchase email.</summary>
    public Uri Download { get; } = new(Release + (architecture is Architecture.Arm64
        ? "Uncloud-osx-arm64.dmg"
        : "Uncloud-osx-x64.dmg"));

    /// <summary>Whether this copy has a version to compare at all.</summary>
    public bool CanCheck => Parse(current) is not null;

    /// <summary>
    /// The newer version there is to download, or null when this is the latest. Throws when the
    /// answer can't be had or read — offline, or the release part way through being replaced — so
    /// the caller can try again sooner than it otherwise would.
    /// </summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        if (Parse(current) is not { } mine) return null;
        using var answer = await http.GetAsync(Feed, cancellationToken);
        answer.EnsureSuccessStatusCode();
        var latest = await answer.Content.ReadFromJsonAsync<Latest>(cancellationToken)
            ?? throw new JsonException("The version file was empty.");
        return latest.Version is { } version && Parse(version) is { } theirs && theirs > mine
            ? new AvailableUpdate(version, Download)
            : null;
    }

    /// <summary>"0.512" as a version, or null for anything that isn't one.</summary>
    internal static Version? Parse(string? version) =>
        System.Version.TryParse(version, out var parsed) ? parsed : null;

    private sealed record Latest(string? Version, string? Build);
}
