using System.Text.Json;
using System.Text.Json.Serialization;

namespace Uncloud.Desktop;

/// <summary>What this computer is to Uncloud: nothing yet, the host, or one of somebody's computers.</summary>
public enum DesktopMode { Unset, Host, Computer }

/// <summary>
/// Everything the app remembers, in one small file beside its own Syncthing. Nothing secret is
/// kept here: a pairing code is used once and forgotten, and what lets this computer sync is
/// Syncthing's own key, which never leaves its directory.
/// </summary>
public sealed record DesktopSettings
{
    public DesktopMode Mode { get; init; }

    /// <summary>The Uncloud this computer paired with, as the person reached it.</summary>
    public string? Address { get; init; }
    public string? AccountName { get; init; }
    public string? HostDeviceId { get; init; }

    /// <summary>On the host: whether to open the tunnel so the host can be reached from anywhere.</summary>
    public bool ReachFromAnywhere { get; init; }

    /// <summary>
    /// On a host that runs Uncloud as the person signed in here: whether they have been asked once
    /// to move it into an account of its own. After that the menu offers it, without asking again.
    /// </summary>
    public bool AskedToKeepPrivate { get; init; }

    /// <summary>
    /// On a host in an account of its own: whether somebody here has said whether to keep this Mac
    /// awake, either way. Until then it is offered, ticked, wherever a password is asked anyway.
    /// </summary>
    public bool AskedToKeepAwake { get; init; }

    /// <summary>
    /// The newer Uncloud there is to download, once somebody has been told there is one. They're told
    /// once, in a window; after that the menu says so until one is installed, and a version that
    /// comes out meanwhile takes this one's place.
    /// </summary>
    public string? AnnouncedUpdate { get; init; }

    /// <summary>The installed version running when the last update notice was shown.</summary>
    public string? UpdateNoticeShownFor { get; init; }

    public bool IsPaired => Mode is DesktopMode.Computer && HostDeviceId is { Length: > 0 };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static DesktopSettings Load(DesktopPaths paths)
    {
        try
        {
            return File.Exists(paths.SettingsFile)
                ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(paths.SettingsFile), Json) ?? new()
                : new();
        }
        catch (JsonException)
        {
            // A file somebody broke by hand is no reason to refuse to start; it's set up again.
            return new();
        }
    }

    public void Save(DesktopPaths paths)
    {
        Directory.CreateDirectory(paths.AppData);
        var temporary = paths.SettingsFile + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, paths.SettingsFile, overwrite: true);
    }
}

/// <summary>Where the app keeps its own state, and where people's files land on this computer.</summary>
public sealed class DesktopPaths(string appData, string files)
{
    public string AppData { get; } = appData;
    /// <summary>~/Uncloud: the folder people see, and the only one the app ever writes into.</summary>
    public string Files { get; } = files;
    public string SettingsFile => Path.Combine(AppData, "desktop.json");
    public string Syncthing => Path.Combine(AppData, "syncthing");
    /// <summary>The app's log: a menu-bar app has no console to look at.</summary>
    public string Log => Path.Combine(AppData, "uncloud.log");

    public static DesktopPaths ForThisUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = OperatingSystem.IsMacOS()
            ? Path.Combine(home, "Library", "Application Support", "Uncloud")
            // Without DoNotVerify a folder that doesn't exist yet comes back as "", and the app's
            // state would land wherever it was started from.
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Uncloud");
        return new DesktopPaths(appData, Path.Combine(home, "Uncloud"));
    }
}
