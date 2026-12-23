using System.Text.Json;
using Homebase.Core.Notes;
using Homebase.Core.Providers;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Accounts;

/// <summary>The drive that was added: what tells it from any other, what it's called, and Uncloud's folder on it.</summary>
public sealed record DriveRecord(string Id, string Name, string Folder)
{
    /// <summary>Everybody's folders on it, laid out as they are under the host's folder.</summary>
    public string Users => Path.Combine(Folder, UserPaths.UsersDirectory);

    /// <summary>What says that what's at that place is this drive, and not an empty folder where it used to be, or another drive.</summary>
    public string Marker => Path.Combine(Folder, ".homebase", $"drive-{Id}");

    public bool Connected => File.Exists(Marker);

    /// <summary>How much room it has, or null while it isn't connected.</summary>
    public StorageReport? Space => Connected ? Storage.For(Folder) : null;
}

/// <summary>
/// A second drive (docs/technical.md, An added drive). Everything stays where it is, and everybody gets one new folder in My
/// files, called what the drive is, for what they choose to put there. That folder is a link to their own on the drive, which
/// is recorded here and followed nowhere else (<see cref="DriveFolders"/>). It isn't synced to anybody's computers.
/// </summary>
public sealed class AddedDrive(ControlDatabase database, HostService host, UserStore users, ImportPlaces places, ILogger<AddedDrive> logger)
{
    internal const string SettingKey = "added_drive";

    // What Uncloud makes at the top of My files by itself, or looks for there. A drive called one of these would become it.
    private static readonly HashSet<string> Uncloud = new(
    [
        .. NotesService.Areas.Select(area => area.Folder), LibraryService.CameraRollFolder, "Dropbox", GoogleTakeout.Folder, AppleExport.Folder,
        EvernoteSource.FolderName, NotionExport.Folder
    ], StringComparer.OrdinalIgnoreCase);

    private readonly Lock _lock = new();
    private bool _read;
    private DriveRecord? _current;

    /// <summary>The drive, or null when none has been added.</summary>
    public DriveRecord? Current
    {
        get
        {
            lock (_lock)
            {
                if (!_read)
                {
                    _current = Parse(database.Setting(SettingKey));
                    _read = true;
                }
                return _current;
            }
        }
    }

    internal static DriveRecord? Parse(string? stored)
    {
        if (stored is null) return null;
        try { return JsonSerializer.Deserialize<DriveRecord>(stored) is { Id.Length: > 0, Name.Length: > 0, Folder.Length: > 0 } drive ? drive : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Adds a drive, by a folder on it that's been opened to Uncloud, and gives everybody theirs. If anything about that fails,
    /// it's all as it was.
    /// </summary>
    public DriveRecord Add(string folder, string name)
    {
        lock (database.ImportPlaces)
        lock (_lock)
        {
            if (Current is { } already)
                throw new LibraryException($"This Uncloud already has another drive, “{already.Name}”.", "conflict");
            var root = host.RequireRoot();
            PathPolicy.Resolve(root, "");
            var at = PathPolicy.NormalizeRoot(folder);
            if (DriveFolder.Under(at, root) || DriveFolder.Under(root, at))
                throw new LibraryException("That’s where everyone’s files are already. Choose a different drive.", "conflict");
            if (places.Conflicting(at) is { } clash)
                throw new LibraryException($"“{clash.Name}” is already a folder to bring files in from. Remove that place before adding this drive.", "conflict");
            var drive = new DriveRecord(Guid.NewGuid().ToString("N"), CleanName(name), at);
            PathPolicy.RejectLink(drive.Users);
            if (Directory.Exists(drive.Users) && Directory.EnumerateFileSystemEntries(drive.Users).Any())
                throw new LibraryException("That folder already has files from an Uncloud in it. Choose a different one.", "conflict");
            var own = Path.GetDirectoryName(drive.Marker)!;
            PathPolicy.RejectLink(own);

            var (madeOwn, madeUsers) = (!Directory.Exists(own), !Directory.Exists(drive.Users));
            var prepared = new List<DriveFolder>();
            try
            {
                DriveFolder.Make(own);
                DriveFolder.Make(drive.Users);
                File.WriteAllText(drive.Marker, "Uncloud knows this drive by this file.\n");
                database.SetSetting(SettingKey, JsonSerializer.Serialize(drive));
                foreach (var person in users.List())
                    Prepare(drive, person.Id, UserPaths.RootFor(root, person.Id), prepared);
                // No library can follow the links until all accounts have been prepared.
                foreach (var theirs in prepared) DriveFolders.Know(theirs);
                _current = drive;
                return drive;
            }
            catch
            {
                _current = null;
                foreach (var theirs in prepared)
                {
                    DriveFolders.Forget(theirs.Root);
                    Undo(() => { if (theirs.IsAt(theirs.Link)) File.Delete(theirs.Link); });
                    Undo(() => SyncService.LetSync(theirs.Root, theirs.Name));
                    // There was nothing there before, so a go after this one isn't refused for what this one made.
                    Undo(() => { if (Directory.Exists(theirs.Target)) Directory.Delete(theirs.Target, recursive: false); });
                }
                Undo(ForgetNames);
                Undo(() => database.RemoveSetting(SettingKey));
                Undo(() => File.Delete(drive.Marker));
                if (madeUsers) Undo(() => { if (Directory.Exists(drive.Users)) Directory.Delete(drive.Users, recursive: false); });
                if (madeOwn) Undo(() => { if (Directory.Exists(own)) Directory.Delete(own, recursive: false); });
                throw;
            }
        }

        void Undo(Action what)
        {
            try { what(); }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                logger.LogWarning(error, "Something from a drive that couldn’t be added was left behind");
            }
        }
    }

    /// <summary>Refuses a folder for everybody's files that's where the added drive's are, or around it.</summary>
    public void RequireApart(string path)
    {
        if (Current is not { } drive) return;
        string root;
        try { root = PathPolicy.NormalizeRoot(path); }
        // Refused for that where it's chosen, which has more to say about it.
        catch (LibraryException) { return; }
        if (DriveFolder.Under(root, drive.Folder) || DriveFolder.Under(drive.Folder, root))
            throw new LibraryException($"That’s where “{drive.Name}” keeps everyone’s folders. Choose a different one.", "conflict");
    }

    /// <summary>Makes sure everybody has theirs, as Uncloud starts and when the host's folder moves.</summary>
    public void OpenAll()
    {
        if (Current is null || host.RootPath is not { } root) return;
        foreach (var person in users.List())
        {
            // The host's own drive may not be there yet. Whoever comes once it is has theirs opened then.
            try { Open(person.Id, UserPaths.RootFor(root, person.Id)); }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Couldn’t open somebody’s folder on the added drive");
            }
        }
    }

    /// <summary>
    /// Makes sure somebody has their folder on the drive, whether or not it's connected, and that it's the one that's followed.
    /// </summary>
    public void Open(string userId, string root)
    {
        lock (_lock)
            if (Current is { } drive) Open(drive, userId, root);
    }

    private void Open(DriveRecord drive, string userId, string root) =>
        DriveFolders.Know(Prepare(drive, userId, root));

    private DriveFolder Prepare(DriveRecord drive, string userId, string root, List<DriveFolder>? prepared = null)
    {
        var target = Path.Combine(drive.Users, userId);
        var name = NameFor(userId);
        // Theirs already, from before, or under that name in a folder that was brought over from another place.
        var there = name is not null && new FileInfo(Path.Combine(root, name)).LinkTarget == target;
        if (!there && (name is null || Occupied(Path.Combine(root, name))))
        {
            // Something of their own has the name now, which is theirs to sync.
            if (name is not null) SyncService.LetSync(root, name);
            name = FreeName(root, drive.Name);
            Name(userId, name);
        }
        var folder = new DriveFolder(root, name!, target, drive.Marker);
        prepared?.Add(folder);
        // Before the link is there to be seen: a computer that syncs all of somebody's files is never to hear of it.
        SyncService.GuardMetadata(root, folder.Name);
        if (drive.Connected) folder.Require();
        if (!there) Directory.CreateSymbolicLink(folder.Link, target);
        return folder;
    }

    /// <summary>What the drive's folder is called in somebody's files: what the drive is, or that with a number when that's taken.</summary>
    private string FreeName(string root, string called)
    {
        var places = Places();
        for (var attempt = 1; ; attempt++)
        {
            var name = attempt == 1 ? called : LibraryService.Fit(called, $" {attempt}", "");
            // A place files are brought in from makes a folder of its name, and what's brought in stays on the main drive.
            if (!places.Contains(name) && !Occupied(Path.Combine(root, name))) return name;
        }
    }

    private static bool Occupied(string path) => Path.Exists(path) || new FileInfo(path).LinkTarget is not null;

    /// <summary>A drive's name as a folder can be called.</summary>
    internal static string CleanName(string name)
    {
        var clean = new string(name.Where(letter => !char.IsControl(letter)).Select(letter => letter is '/' or '\\' or ':' ? '-' : letter).ToArray())
            .Trim().TrimStart('.').Trim();
        if (clean.Length == 0) clean = "Drive";
        if (Uncloud.Contains(clean)) clean += " Drive";
        return LibraryService.Fit(clean, "", "");
    }

    private HashSet<string> Places()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM import_places";
        using var reader = command.ExecuteReader();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) names.Add(ImportPlace.FolderName(reader.GetString(0)));
        return names;
    }

    private string? NameFor(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM drive_folders WHERE user_id = $user";
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() as string;
    }

    private void Name(string userId, string name)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO drive_folders(user_id, name) VALUES ($user, $name)";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$name", name);
        command.ExecuteNonQuery();
    }

    /// <summary>What everybody's folder on the drive is called, by whose it is.</summary>
    public IReadOnlyDictionary<string, string> Names()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT user_id, name FROM drive_folders";
        using var reader = command.ExecuteReader();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read()) names[reader.GetString(0)] = reader.GetString(1);
        return names;
    }

    private void ForgetNames()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM drive_folders";
        command.ExecuteNonQuery();
    }
}
