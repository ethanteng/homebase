using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Providers;
using Homebase.Core.Sharing;
using Homebase.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// A second drive, with a folder on it for everybody that's in their My files and nowhere near their computers. The drive here
/// is a folder on the same disk as everything else, which Uncloud goes by its own record in telling apart, so everything that
/// would have to be copied from one drive to the other is.
/// </summary>
public sealed class DriveTests : IDisposable
{
    private const string Laptop = "ZZZZZZZ-YYYYYYY-XXXXXXX-WWWWWWW-VVVVVVV-UUUUUUU-TTTTTTT-SSSSSSS";
    private const string Name = "Family Drive";

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _drive;
    private readonly string _config;
    private readonly FakeSyncthing _syncthing = new();

    public DriveTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _drive = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Volume", "Uncloud")).FullName);
        _config = Path.Combine(_temporary, "Config");
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Everything a test is about: somebody with files, and the drive added to where those are.</summary>
    private sealed record World(TestHost App, HttpClient Client, string Root, string There) : IDisposable
    {
        public string Link => Path.Combine(Root, Name);
        public void Dispose() { Client.Dispose(); App.Dispose(); }
    }

    private async Task<World> StartAsync(bool add = true)
    {
        var app = new TestHost(_config, syncthing: _syncthing);
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        if (add) app.Services.GetRequiredService<AddedDrive>().Add(_drive, Name);
        return new World(app, client, root, Path.Combine(_drive, "users", Path.GetFileName(root)));
    }

    /// <summary>Keeps everybody from changing a folder, the way macOS does: refused as not permitted, whatever its permissions.</summary>
    private static void Lock(string folder, bool on)
    {
        using var locking = System.Diagnostics.Process.Start("/usr/bin/chflags", [on ? "uchg" : "nouchg", folder]);
        locking.WaitForExit();
        Assert.Equal(0, locking.ExitCode);
    }

    [Fact]
    public async Task A_locked_drive_reports_possible_causes_and_can_be_added_once_unlocked()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var world = await StartAsync(add: false);
        var requests = Directory.CreateDirectory(Path.Combine(_temporary, "Requests")).FullName;
        using var asked = new DriveRequests(world.App.Services.GetRequiredService<AddedDrive>(),
            world.App.Services.GetRequiredService<Homebase.Core.Backup.BackupService>(), requests, NullLogger<DriveRequests>.Instance);
        async Task<string[]> AskAsync(string id)
        {
            await File.WriteAllTextAsync(Path.Combine(requests, DriveRequests.RequestName), $"{id}\n{_drive}\n{Name}\n");
            asked.Look();
            return await File.ReadAllLinesAsync(Path.Combine(requests, DriveRequests.AnswerName));
        }

        Lock(_drive, true);
        try
        {
            var answer = await AskAsync("one");
            Assert.Equal(["one", "blocked"], answer[..2]);
            Assert.Contains("Check that the folder is unlocked", answer[2]);
            Assert.Contains("If Homebase.Server is off under Full Disk Access", answer[2]);
            Assert.False(Path.Exists(world.Link));
        }
        finally { Lock(_drive, false); }

        // A folder that its own permissions keep Uncloud out of isn't macOS's doing, and turning that on wouldn't help.
        File.SetUnixFileMode(_drive, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Assert.Equal(["two", "refused"], (await AskAsync("two"))[..2]); }
        finally { File.SetUnixFileMode(_drive, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        Assert.Equal(["three", "added"], (await AskAsync("three"))[..2]);
        Assert.True(Path.Exists(world.Link));
    }

    [Fact]
    public async Task Choosing_a_locked_folder_reports_possible_causes()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var world = await StartAsync(add: false);
        var host = new HostService(world.App.Services.GetRequiredService<ControlDatabase>()) { OwnAccount = true };
        Lock(_drive, true);
        try
        {
            var refused = Assert.Throws<LibraryException>(() => host.SelectRoot(_drive));
            Assert.Equal("forbidden", refused.Code);
            Assert.Contains("Check that the folder is unlocked", refused.Message);
            Assert.Contains("If Homebase.Server is off", refused.Message);
        }
        finally { Lock(_drive, false); }
    }

    private void Unplug() => Directory.Move(Path.GetDirectoryName(_drive)!, Path.Combine(_temporary, "Unplugged"));
    private void PlugIn() => Directory.Move(Path.Combine(_temporary, "Unplugged"), Path.GetDirectoryName(_drive)!);

    private static async Task WriteAsync(string root, string path, string content)
    {
        var fullPath = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllTextAsync(fullPath, content);
    }

    private static Task<HttpResponseMessage> EditAsync(HttpClient client, string action, string[] paths, string? destination = null, bool background = false) =>
        client.PostAsJsonAsync($"/api/files/{action}", new { paths, destination, background });

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var said = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, said);
        return JsonDocument.Parse(said).RootElement;
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode? status = null)
    {
        var said = await response.Content.ReadAsStringAsync();
        Assert.False(response.IsSuccessStatusCode, said);
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        if (status is { } expected) Assert.Equal(expected, response.StatusCode);
        return said;
    }

    private static async Task<string> WhereAsync(HttpResponseMessage response) =>
        (await OkAsync(response)).GetProperty("items")[0].GetProperty("to").GetString()!;

    private static Task<JsonElement> ListAsync(HttpClient client, string path = "") =>
        client.GetFromJsonAsync<JsonElement>($"/api/files?path={Uri.EscapeDataString(path)}");

    private static string[] Names(JsonElement listing) =>
        listing.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!).ToArray();

    private static JsonElement Row(JsonElement listing, string name = Name) =>
        listing.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == name);

    private static async Task UploadAsync(HttpClient client, string destination, string path, string content, bool merge = false)
    {
        var id = (await OkAsync(await client.PostAsJsonAsync("/api/uploads", new { destination, bytes = content.Length, merge }))).GetProperty("id").GetString();
        await OkAsync(await client.PutAsync($"/api/uploads/{id}?path={Uri.EscapeDataString(path)}", new ByteArrayContent(Encoding.UTF8.GetBytes(content))));
        await OkAsync(await client.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination, merge }));
    }

    /// <summary>What's left out of sight on both drives from anything put together there, which is nothing once it's done.</summary>
    private static string[] Leftovers(World world) =>
        new[] { world.Root, world.There }.Select(folder => Path.Combine(folder, ".homebase")).Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFileSystemEntries(folder, "*.tmp")).ToArray();


    [Fact]
    public async Task An_untracked_destination_directory_cannot_merge_with_a_moved_directory()
    {
        using var world = await StartAsync();
        await WriteAsync(world.Root, "Work/original.txt", "original");
        var library = world.App.Services.GetRequiredService<UserWorkspaces>().For(Path.GetFileName(world.Root)).Library;
        using var carried = await library.CarryAsync(["Work"], Name, [], null, CancellationToken.None);

        // This is also what a second spelling of an already copied directory looks like
        // on a destination volume that considers both spellings equal.
        var staged = Assert.Single(Leftovers(world));
        await WriteAsync(staged, "New/existing.txt", "existing");
        await WriteAsync(world.Root, "Work/New/new.txt", "new");
        var error = await Assert.ThrowsAsync<LibraryException>(() =>
            library.MoveAsync(["Work"], Name, [], carried, CancellationToken.None, null));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("new", File.ReadAllText(Path.Combine(world.Root, "Work/New/new.txt")));
        Assert.False(Directory.Exists(Path.Combine(world.There, "Work")));
    }

    [Fact]
    public void Missing_directory_cannot_pass_a_durability_check()
    {
        if (OperatingSystem.IsWindows()) return;
        var missing = Path.Combine(_drive, "missing");
        Assert.Throws<IOException>(() => Durable.Flush(missing, folder: true));
        if (OperatingSystem.IsMacOS())
            Assert.Throws<IOException>(() => Durable.Settle(missing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_shared_cross_drive_move_checks_both_grants_again_after_copying(bool revokeSource)
    {
        using var world = await StartAsync();
        using var recipient = await world.App.AddUserAsync(world.Client, "robin");
        var recipientRoot = await TestHost.UserRootAsync(recipient);
        var owner = Path.GetFileName(world.Root);
        var person = Path.GetFileName(recipientRoot);
        await WriteAsync(world.Root, "Source/one.txt", "one");
        Directory.CreateDirectory(Path.Combine(world.There, "Destination"));
        var shares = world.App.Services.GetRequiredService<FileShares>();
        var source = shares.Share(owner, person, "Source", ShareAccess.Edit);
        var destination = shares.Share(owner, person, $"{Name}/Destination", ShareAccess.Edit);
        var files = world.App.Services.GetRequiredService<PeopleFiles>()
            .For(world.App.Services.GetRequiredService<UserStore>().Find(person)!);
        var followers = world.App.Services.GetRequiredService<FileFollowers>();
        var turn = await followers.TurnAsync(owner, CancellationToken.None);
        Task<IReadOnlyList<EditedEntry>> moving;
        try
        {
            moving = files.MoveAsync([PersonFiles.Address(source, "Source/one.txt")],
                PersonFiles.Address(destination, destination.Path), CancellationToken.None);
            Assert.False(moving.IsCompleted);
            shares.Share(owner, person, revokeSource ? source.Path : destination.Path, ShareAccess.View);
        }
        finally { turn.Dispose(); }
        var error = await Assert.ThrowsAsync<LibraryException>(() => moving);
        Assert.Equal("forbidden", error.Code);
        Assert.Equal("one", File.ReadAllText(Path.Combine(world.Root, "Source/one.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(world.There, "Destination")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task Added_drive_storage_cannot_be_an_import_place()
    {
        using var world = await StartAsync(add: false);
        var owner = Path.GetFileName(world.Root);
        var places = world.App.Services.GetRequiredService<ImportPlaces>();
        var drive = world.App.Services.GetRequiredService<AddedDrive>();
        var existing = places.Add(owner, Path.GetDirectoryName(_drive)!, "Volume");
        Assert.Equal("conflict", Assert.Throws<LibraryException>(() => drive.Add(_drive, Name)).Code);
        places.Remove(existing.Id, owner);
        drive.Add(_drive, Name);
        foreach (var path in new[] { Path.GetPathRoot(_drive)!, Path.GetDirectoryName(_drive)!, _drive, world.There })
            Assert.Equal("forbidden", Assert.Throws<LibraryException>(() => places.Add(owner, path)).Code);
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        Assert.NotNull(places.Add(owner, outside));

        // A place registered before this protection existed is refused on use as well.
        var database = world.App.Services.GetRequiredService<ControlDatabase>();
        var setting = database.Setting(AddedDrive.SettingKey)!;
        database.RemoveSetting(AddedDrive.SettingKey);
        var legacy = places.Add(owner, _drive, "Old place");
        database.SetSetting(AddedDrive.SettingKey, setting);
        Assert.Equal("forbidden", Assert.Throws<LibraryException>(() => places.Require(legacy.Id, owner)).Code);
    }

    [Fact]
    public async Task Restore_all_checks_the_second_drive_before_merging_the_first()
    {
        using var world = await StartAsync();
        var library = world.App.Services.GetRequiredService<UserWorkspaces>().For(Path.GetFileName(world.Root)).Library;
        var main = library.RestoreFolder();
        var second = library.RestoreFolder(Name);
        await WriteAsync(main, "main.txt", "main");
        await WriteAsync(second, "second.txt", "second");
        Unplug();
        try
        {
            await Assert.ThrowsAsync<LibraryException>(() => library.MergeFromBackupAsync(
                [("", main, 0), (Name, second, 0)], CancellationToken.None));
            Assert.False(File.Exists(Path.Combine(world.Root, "main.txt")));
            Assert.True(File.Exists(Path.Combine(main, "main.txt")));
        }
        finally { PlugIn(); }
    }

    [Fact]
    public async Task Everybody_gets_a_folder_for_it_and_nothing_else_moves()
    {
        using var world = await StartAsync(add: false);
        await WriteAsync(world.Root, "Letter.txt", "dear");
        using var other = await world.App.AddUserAsync(world.Client, "robin");
        var others = await TestHost.UserRootAsync(other);

        world.App.Services.GetRequiredService<AddedDrive>().Add(_drive, Name);

        var listing = await ListAsync(world.Client);
        Assert.Equal([Name, "Letter.txt"], Names(listing));
        Assert.True(Row(listing).GetProperty("driveConnected").GetBoolean());
        Assert.True(Row(listing).GetProperty("isDirectory").GetBoolean());
        Assert.Equal(0, listing.GetProperty("skippedCount").GetInt32());
        // Wherever they are, so that a page asks before anything goes there.
        Assert.Equal(Name, listing.GetProperty("drive").GetString());
        Assert.Equal(Name, (await ListAsync(world.Client, Name)).GetProperty("drive").GetString());

        // What one person puts there nobody else sees.
        await OkAsync(await world.Client.PostAsJsonAsync("/api/files/folder", new { path = Name, name = "Films" }));
        Assert.True(Directory.Exists(Path.Combine(world.There, "Films")));
        Assert.Equal(["Films"], Names(await ListAsync(world.Client, Name)));
        Assert.Empty(Names(await ListAsync(other, Name)));
        Assert.NotEqual(world.Root, others);

        // Somebody who joins after has one too.
        using var later = await world.App.AddUserAsync(world.Client, "sam");
        Assert.Equal([Name], Names(await ListAsync(later)));

        var storage = (await world.Client.GetFromJsonAsync<JsonElement>("/api/storage")).GetProperty("drive");
        Assert.Equal(Name, storage.GetProperty("name").GetString());
        Assert.True(storage.GetProperty("freeBytes").GetInt64() > 0);
        var added = (await world.Client.GetFromJsonAsync<JsonElement>("/api/host/storage")).GetProperty("added");
        Assert.Equal(_drive, added.GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_name_somebody_has_already_is_left_to_them()
    {
        using var world = await StartAsync(add: false);
        await WriteAsync(world.Root, "Family Drive/mine.txt", "mine");
        world.App.Services.GetRequiredService<AddedDrive>().Add(_drive, Name);

        var listing = await ListAsync(world.Client);
        Assert.Equal(["Family Drive", "Family Drive 2"], Names(listing));
        Assert.Equal(["mine.txt"], Names(await ListAsync(world.Client, "Family Drive")));
        await OkAsync(await EditAsync(world.Client, "move", ["Family Drive"], "Family Drive 2"));
        Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(world.There, "Family Drive", "mine.txt")));
    }

    [Theory]
    [InlineData("Notes", "Notes Drive")]
    [InlineData("camera roll", "camera roll Drive")]
    [InlineData("Notion", "Notion Drive")]
    [InlineData("evernote", "evernote Drive")]
    [InlineData("  ..Big/Disk ", "Big-Disk")]
    [InlineData("...", "Drive")]
    public void A_drive_is_called_what_a_folder_can_be(string drive, string folder) => Assert.Equal(folder, AddedDrive.CleanName(drive));

    [Fact]
    public async Task Only_the_link_that_was_made_is_followed()
    {
        using var world = await StartAsync();
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "secret");

        // The same name leading somewhere else, one of another name, one further down, and one on the drive.
        Directory.CreateSymbolicLink(Path.Combine(world.Root, "Other"), world.There);
        Directory.CreateDirectory(Path.Combine(world.Root, "In"));
        Directory.CreateSymbolicLink(Path.Combine(world.Root, "In", Name), world.There);
        Directory.CreateSymbolicLink(Path.Combine(world.There, "out"), outside);
        await RefusedAsync(await world.Client.GetAsync("/api/files?path=Other"));
        await RefusedAsync(await world.Client.GetAsync($"/api/files?path={Uri.EscapeDataString("In/" + Name)}"));
        await RefusedAsync(await world.Client.GetAsync($"/api/files/download?path={Uri.EscapeDataString(Name + "/out/secret.txt")}"));

        File.Delete(world.Link);
        Directory.CreateSymbolicLink(world.Link, outside);
        await RefusedAsync(await world.Client.GetAsync($"/api/files/download?path={Uri.EscapeDataString(Name + "/secret.txt")}"));
        Assert.DoesNotContain(Name, Names(await ListAsync(world.Client)));
    }

    [Fact]
    public async Task The_folder_itself_stays_as_it_is()
    {
        using var world = await StartAsync();
        await WriteAsync(world.Root, "Folder/a.txt", "a");
        foreach (var path in new[] { Name, "family drive" })
        {
            await RefusedAsync(await EditAsync(world.Client, "delete", [path]));
            await RefusedAsync(await EditAsync(world.Client, "move", [path], "Folder"));
            await RefusedAsync(await world.Client.PostAsJsonAsync("/api/files/rename", new { path, name = "Else" }));
        }
        Assert.Contains("is a drive", await RefusedAsync(await EditAsync(world.Client, "delete", [Name])));
        Assert.True(Directory.Exists(world.There));
        Assert.NotNull(new FileInfo(world.Link).LinkTarget);
    }

    [Fact]
    public async Task A_folder_moves_there_and_back_whole()
    {
        using var world = await StartAsync();
        await WriteAsync(world.Root, "Photos/beach.jpg", "beach");
        await WriteAsync(world.Root, "Photos/Trips/day.jpg", "day");
        await WriteAsync(world.Root, "Photos/.hidden", "hidden");
        Directory.CreateDirectory(Path.Combine(world.Root, "Photos", "Empty"));
        Directory.CreateSymbolicLink(Path.Combine(world.Root, "Photos", "link"), "beach.jpg");
        var changed = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(world.Root, "Photos", "Trips", "day.jpg"), changed);
        Directory.SetLastWriteTimeUtc(Path.Combine(world.Root, "Photos", "Trips"), changed);
        await OkAsync(await world.Client.PostAsJsonAsync($"/api/files/favorite?path=Photos", new { favorite = true }));

        Assert.Equal($"{Name}/Photos", await WhereAsync(await EditAsync(world.Client, "move", ["Photos"], Name)));

        Assert.False(Path.Exists(Path.Combine(world.Root, "Photos")));
        var there = Path.Combine(world.There, "Photos");
        Assert.Equal("beach", await File.ReadAllTextAsync(Path.Combine(there, "beach.jpg")));
        Assert.Equal("hidden", await File.ReadAllTextAsync(Path.Combine(there, ".hidden")));
        Assert.Equal("beach.jpg", new FileInfo(Path.Combine(there, "link")).LinkTarget);
        Assert.True(Directory.Exists(Path.Combine(there, "Empty")));
        Assert.Equal(changed, File.GetLastWriteTimeUtc(Path.Combine(there, "Trips", "day.jpg")));
        Assert.Equal(changed, Directory.GetLastWriteTimeUtc(Path.Combine(there, "Trips")));
        // What's kept about it goes along, and nothing of it is left behind, in Trash or anywhere.
        Assert.True(Row(await ListAsync(world.Client, Name), "Photos").GetProperty("favorite").GetBoolean());
        Assert.Empty((await world.Client.GetFromJsonAsync<BinListing>("/api/bin"))!.Entries);
        Assert.Empty(Leftovers(world));

        // Something is there under its name when it comes back.
        await WriteAsync(world.Root, "Photos/other.jpg", "other");
        Assert.Equal("Photos 2", await WhereAsync(await EditAsync(world.Client, "move", [$"{Name}/Photos"], "")));
        Assert.Equal("day", await File.ReadAllTextAsync(Path.Combine(world.Root, "Photos 2", "Trips", "day.jpg")));
        Assert.False(Path.Exists(there));
        Assert.Empty(Leftovers(world));

        // One file, and a copy.
        Assert.Equal($"{Name}/beach.jpg", await WhereAsync(await EditAsync(world.Client, "move", ["Photos 2/beach.jpg"], Name)));
        Assert.Equal($"{Name}/Photos 2", await WhereAsync(await EditAsync(world.Client, "copy", ["Photos 2"], Name)));
        Assert.True(Directory.Exists(Path.Combine(world.Root, "Photos 2")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task What_changes_while_it_is_copied_goes_too()
    {
        using var world = await StartAsync();
        foreach (var name in new[] { "same", "changed", "gone", "swapped" }) await WriteAsync(world.Root, $"Work/{name}.txt", name);
        await WriteAsync(world.Root, "Work/Old/inside.txt", "inside");
        var library = world.App.Services.GetRequiredService<UserWorkspaces>().For(Path.GetFileName(world.Root)).Library;

        using (var carried = await library.CarryAsync(["Work"], Name, [], null, CancellationToken.None))
        {
            // It's all still there while it's being copied, and goes on being used.
            Assert.Equal("same", await File.ReadAllTextAsync(Path.Combine(world.Root, "Work", "same.txt")));
            await WriteAsync(world.Root, "Work/changed.txt", "changed since");
            await WriteAsync(world.Root, "Work/New/new.txt", "new");
            File.Delete(Path.Combine(world.Root, "Work", "gone.txt"));
            Directory.Delete(Path.Combine(world.Root, "Work", "Old"), recursive: true);
            File.Delete(Path.Combine(world.Root, "Work", "swapped.txt"));
            await WriteAsync(world.Root, "Work/swapped.txt/now.txt", "a folder now");
            await library.MoveAsync(["Work"], Name, [], carried, CancellationToken.None, null);
        }

        var there = Path.Combine(world.There, "Work");
        Assert.Equal(["New/new.txt", "changed.txt", "same.txt", "swapped.txt/now.txt"],
            Directory.EnumerateFiles(there, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(there, file)).Order(StringComparer.Ordinal));
        Assert.Equal("changed since", await File.ReadAllTextAsync(Path.Combine(there, "changed.txt")));
        Assert.False(Directory.Exists(Path.Combine(there, "Old")));
        Assert.False(Path.Exists(Path.Combine(world.Root, "Work")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task What_was_copied_ahead_goes_when_the_move_cannot_be_finished()
    {
        using var world = await StartAsync();
        await WriteAsync(world.Root, "Work/one.txt", "one");
        var library = world.App.Services.GetRequiredService<UserWorkspaces>().For(Path.GetFileName(world.Root)).Library;

        var late = Path.Combine(world.Root, "Work", "late.txt");
        using (var carried = await library.CarryAsync(["Work"], Name, [], null, CancellationToken.None))
        {
            await WriteAsync(world.Root, "Work/late.txt", "late");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(late, UnixFileMode.None);
            await Assert.ThrowsAnyAsync<Exception>(() => library.MoveAsync(["Work"], Name, [], carried, CancellationToken.None, null));
        }
        Assert.Empty(Leftovers(world));
        Assert.False(Path.Exists(Path.Combine(world.There, "Work")));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(world.Root, "Work", "one.txt")));

        // One that has become something else since is copied afresh, and the copy of what it was goes too.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(late, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using (var carried = await library.CarryAsync(["Work"], Name, [], null, CancellationToken.None))
        {
            Directory.Delete(Path.Combine(world.Root, "Work"), recursive: true);
            await WriteAsync(world.Root, "Work", "a file now");
            await library.MoveAsync(["Work"], Name, [], carried, CancellationToken.None, null);
        }
        Assert.Equal("a file now", await File.ReadAllTextAsync(Path.Combine(world.There, "Work")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task A_long_move_is_followed_from_the_page()
    {
        using var world = await StartAsync();
        await WriteAsync(world.Root, "Films/one.mov", new string('x', 100_000));
        await WriteAsync(world.Root, "Here/two.txt", "two");

        // One that stays on its drive is as quick as ever.
        Assert.False((await OkAsync(await EditAsync(world.Client, "move", ["Films"], "Here", background: true))).TryGetProperty("moving", out _));
        var moving = (await OkAsync(await EditAsync(world.Client, "move", ["Here/Films"], Name, background: true))).GetProperty("moving");
        Assert.Equal(Name, moving.GetProperty("to").GetString());
        Assert.Equal("Here/Films", moving.GetProperty("paths")[0].GetString());

        async Task<JsonElement> NowAsync() => (await world.Client.GetFromJsonAsync<JsonElement>("/api/files/moves")).GetProperty("moves")[0];
        for (var tries = 0; !(await NowAsync()).GetProperty("finished").GetBoolean(); tries++)
        {
            Assert.True(tries < 200);
            await Task.Delay(25);
        }
        // There before it could be stopped, which is what's said of it.
        var stopped = await OkAsync(await world.Client.DeleteAsync($"/api/files/moves/{moving.GetProperty("id").GetString()}"));
        Assert.True(stopped.GetProperty("moves")[0].GetProperty("finished").GetBoolean());
        Assert.Equal(100_000, new FileInfo(Path.Combine(world.There, "Films", "one.mov")).Length);
        Assert.False(Path.Exists(Path.Combine(world.Root, "Here", "Films")));

        // One that can't be done is said at once.
        await RefusedAsync(await EditAsync(world.Client, "move", ["Nowhere"], Name, background: true), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task It_is_the_drive_wherever_it_is_listed()
    {
        using var world = await StartAsync();
        await WriteAsync(world.There, "Family letters/one.txt", "one");
        await OkAsync(await world.Client.PostAsJsonAsync($"/api/files/favorite?path={Uri.EscapeDataString(Name)}", new { favorite = true }));
        var starred = await world.Client.GetFromJsonAsync<JsonElement>("/api/files/favorites");
        Assert.True(Row(starred).GetProperty("driveConnected").GetBoolean());
        Assert.Equal(Name, starred.GetProperty("drive").GetString());
        var found = await world.Client.GetFromJsonAsync<JsonElement>("/api/files/search?q=family");
        Assert.True(Row(found).GetProperty("driveConnected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Row(found, "Family letters").GetProperty("driveConnected").ValueKind);
    }

    [Fact]
    public async Task A_folder_added_again_is_known_wherever_on_it_that_is()
    {
        using var world = await StartAsync();
        await WriteAsync(world.There, "Photos/a.jpg", "same");
        await WriteAsync(world.There, "Sub/Photos/a.jpg", "same");
        foreach (var destination in new[] { Name, $"{Name}/Sub" })
        {
            var at = destination == Name ? "Photos/a.jpg" : "Sub/Photos/a.jpg";
            var compared = await OkAsync(await world.Client.PostAsJsonAsync("/api/uploads/compare", new
            {
                destination,
                files = new[] { new { path = "Photos/a.jpg", bytes = 4, modified = new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(world.There, at))).ToUnixTimeMilliseconds() } }
            }));
            Assert.Equal("Photos/a.jpg", compared.GetProperty("same")[0].GetString());
            Assert.Equal("Photos", compared.GetProperty("folders")[0].GetString());
        }
    }

    [Fact]
    public async Task What_had_its_name_before_and_was_deleted_goes_back_whole()
    {
        using var world = await StartAsync(add: false);
        await WriteAsync(world.Root, $"{Name}/Films/one.mov", "one");
        await OkAsync(await EditAsync(world.Client, "delete", [$"{Name}/Films"]));
        Directory.Delete(Path.Combine(world.Root, Name));
        world.App.Services.GetRequiredService<AddedDrive>().Add(_drive, Name);
        var id = (await world.Client.GetFromJsonAsync<BinListing>("/api/bin"))!.Entries.Single().Id;
        await OkAsync(await world.Client.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { id } }));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(world.There, "Films", "one.mov")));
        Assert.Empty((await world.Client.GetFromJsonAsync<BinListing>("/api/bin"))!.Entries);
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task What_is_deleted_there_goes_back_there()
    {
        using var world = await StartAsync();
        await WriteAsync(world.There, "Films/one.mov", "one");
        await WriteAsync(world.Root, "Letter.txt", "dear");
        await OkAsync(await EditAsync(world.Client, "delete", [$"{Name}/Films", "Letter.txt"]));

        Assert.Empty(Names(await ListAsync(world.Client, Name)));
        var bin = (await world.Client.GetFromJsonAsync<BinListing>("/api/bin"))!;
        Assert.Equal([$"{Name}/Films", "Letter.txt"], bin.Entries.Select(entry => entry.Path).Order());
        // Each in Trash on its own drive.
        Assert.Single(Directory.EnumerateDirectories(Path.Combine(world.There, ".homebase", "bin")));
        Assert.Single(Directory.EnumerateDirectories(Path.Combine(world.Root, ".homebase", "bin")));

        await OkAsync(await world.Client.PostAsJsonAsync("/api/bin/restore", new { ids = bin.Entries.Select(entry => entry.Id) }));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(world.There, "Films", "one.mov")));
        Assert.True(File.Exists(Path.Combine(world.Root, "Letter.txt")));

        await OkAsync(await EditAsync(world.Client, "delete", [$"{Name}/Films", "Letter.txt"]));
        await OkAsync(await world.Client.PostAsync("/api/bin/empty", null));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(world.There, ".homebase", "bin")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(world.Root, ".homebase", "bin")));
    }

    [Fact]
    public async Task Files_are_added_there_and_found_there()
    {
        using var world = await StartAsync();
        await UploadAsync(world.Client, Name, "Films/one.mov", "one");
        await UploadAsync(world.Client, $"{Name}/Films", "two.mov", "two");
        // Adding the folder again brings what's there up to date.
        await UploadAsync(world.Client, Name, "Films/one.mov", "one again", merge: true);
        Assert.Equal("one again", await File.ReadAllTextAsync(Path.Combine(world.There, "Films", "one.mov")));
        Assert.Equal("two", await File.ReadAllTextAsync(Path.Combine(world.There, "Films", "two.mov")));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(world.There, ".homebase", "uploads")));

        var found = await world.Client.GetFromJsonAsync<JsonElement>("/api/files/search?q=mov");
        Assert.Equal([$"{Name}/Films/one.mov", $"{Name}/Films/two.mov"],
            found.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("path").GetString()).Order());
        var size = await world.Client.GetFromJsonAsync<JsonElement>($"/api/files/size?path={Uri.EscapeDataString(Name)}");
        Assert.Equal(12, size.GetProperty("bytes").GetInt64());
    }

    [Fact]
    public async Task An_upload_begun_for_one_drive_can_be_put_on_the_other()
    {
        using var world = await StartAsync();
        var id = (await OkAsync(await world.Client.PostAsJsonAsync("/api/uploads", new { destination = Name, bytes = 3 }))).GetProperty("id").GetString();
        await OkAsync(await world.Client.PutAsync($"/api/uploads/{id}?path=one.txt", new ByteArrayContent("one"u8.ToArray())));
        Assert.Single((await world.Client.GetFromJsonAsync<JsonElement>("/api/uploads")).EnumerateArray());
        await OkAsync(await world.Client.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "" }));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(world.Root, "one.txt")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task Without_the_drive_everything_else_goes_on_and_nothing_is_made_where_it_was()
    {
        using var world = await StartAsync();
        await WriteAsync(world.There, "Films/one.mov", "one");
        await WriteAsync(world.Root, "Letter.txt", "dear");
        await OkAsync(await world.Client.PostAsJsonAsync($"/api/files/favorite?path={Uri.EscapeDataString(Name + "/Films")}", new { favorite = true }));
        await OkAsync(await EditAsync(world.Client, "delete", ["Letter.txt"]));
        Unplug();

        var listing = await ListAsync(world.Client);
        Assert.False(Row(listing).GetProperty("driveConnected").GetBoolean());
        Assert.Equal(0, listing.GetProperty("skippedCount").GetInt32());
        foreach (var refused in new[]
        {
            await world.Client.GetAsync($"/api/files?path={Uri.EscapeDataString(Name)}"),
            await world.Client.GetAsync($"/api/files/download?path={Uri.EscapeDataString(Name + "/Films/one.mov")}"),
            await world.Client.PostAsJsonAsync("/api/files/folder", new { path = Name, name = "New" }),
            await world.Client.PostAsJsonAsync("/api/uploads", new { destination = Name, bytes = 3 }),
            await EditAsync(world.Client, "delete", [$"{Name}/Films"]),
        })
            Assert.Contains("connected", await RefusedAsync(refused));
        await WriteAsync(world.Root, "Second.txt", "second");
        await RefusedAsync(await EditAsync(world.Client, "move", ["Second.txt"], Name));
        Assert.True(File.Exists(Path.Combine(world.Root, "Second.txt")));
        Assert.Single((await world.Client.GetFromJsonAsync<BinListing>("/api/bin"))!.Entries);
        Assert.Empty((await world.Client.GetFromJsonAsync<JsonElement>("/api/files/search?q=mov")).GetProperty("entries").EnumerateArray());
        Assert.False((await world.Client.GetFromJsonAsync<JsonElement>("/api/storage")).GetProperty("drive").GetProperty("connected").GetBoolean());
        Assert.False(Directory.Exists(Path.GetDirectoryName(_drive)));

        // Another drive in its place isn't it.
        Directory.CreateDirectory(Path.Combine(_drive, "users", Path.GetFileName(world.Root)));
        Assert.False(Row(await ListAsync(world.Client)).GetProperty("driveConnected").GetBoolean());
        Directory.Delete(Path.GetDirectoryName(_drive)!, recursive: true);

        PlugIn();
        Assert.True(Row(await ListAsync(world.Client, Name), "Films").GetProperty("favorite").GetBoolean());
    }

    [Fact]
    public async Task It_is_there_again_after_a_restart_and_when_the_folder_moves()
    {
        string root;
        using (var world = await StartAsync())
        {
            root = world.Root;
            await WriteAsync(world.There, "one.mov", "one");
        }
        using var app = new TestHost(_config, syncthing: _syncthing);
        using var client = await app.SignInAsync("owner");
        Assert.Equal(["one.mov"], Names(await ListAsync(client, Name)));

        Assert.Contains("Family Drive", await RefusedAsync(await client.PutAsJsonAsync("/api/host", new { path = _drive })));
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary, "Elsewhere")).FullName;
        await TestHost.SetHostRootAsync(client, elsewhere);
        Assert.NotEqual(root, await TestHost.UserRootAsync(client));
        Assert.Equal(["one.mov"], Names(await ListAsync(client, Name)));
        await OkAsync(await EditAsync(client, "move", [$"{Name}/one.mov"], ""));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(await TestHost.UserRootAsync(client), "one.mov")));
    }

    [Fact]
    public async Task A_drive_that_cannot_be_added_leaves_nothing_behind()
    {
        using var world = await StartAsync(add: false);
        var drives = world.App.Services.GetRequiredService<AddedDrive>();
        Assert.Throws<LibraryException>(() => drives.Add(_host, Name));
        Assert.Throws<LibraryException>(() => drives.Add(Path.Combine(_host, "users"), Name));
        await WriteAsync(_drive, "users/somebody/theirs.txt", "theirs");
        Assert.Throws<LibraryException>(() => drives.Add(_drive, Name));
        Assert.True(File.Exists(Path.Combine(_drive, "users", "somebody", "theirs.txt")));
        Directory.Delete(Path.Combine(_drive, "users"), recursive: true);

        // Somebody's folder can't have one made in it: a link where the list of what isn't synced would go.
        using var later = await world.App.AddUserAsync(world.Client, "zz-later");
        var laterRoot = await TestHost.UserRootAsync(later);
        File.CreateSymbolicLink(Path.Combine(laterRoot, ".stignore"), Path.Combine(_temporary, "nowhere"));
        Assert.Throws<LibraryException>(() => drives.Add(_drive, Name));
        Assert.Null(drives.Current);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_drive));
        Assert.Empty(Names(await ListAsync(world.Client)));
        File.Delete(Path.Combine(laterRoot, ".stignore"));
        Assert.Null(DriveFolders.At(world.Root));
        Assert.Null(DriveFolders.At(laterRoot));

        drives.Add(_drive, Name);
        Assert.Equal([Name], Names(await ListAsync(world.Client)));
        Assert.Throws<LibraryException>(() => drives.Add(Directory.CreateDirectory(Path.Combine(_temporary, "Third")).FullName, "Third"));
    }

    [Fact]
    public async Task An_accent_in_its_name_is_left_out_however_it_is_kept()
    {
        using var world = await StartAsync(add: false);
        world.App.Services.GetRequiredService<AddedDrive>().Add(_drive, "Caf\u00e9");
        var rules = await File.ReadAllLinesAsync(Path.Combine(world.Root, ".stignore"));
        Assert.Equal(["/Caf\u00e9", "/Cafe\u0301"], rules[..2]);
    }

    [Fact]
    public async Task No_computer_ever_hears_of_it()
    {
        using var world = await StartAsync(add: false);
        await OkAsync(await world.Client.PostAsJsonAsync("/api/sync/devices", new { deviceId = Laptop, name = "Laptop" }));
        await OkAsync(await world.Client.PostAsJsonAsync("/api/sync/folders", new { path = "", deviceIds = new[] { Laptop } }));
        await File.AppendAllLinesAsync(Path.Combine(world.Root, ".stignore"), ["!*"]);

        world.App.Services.GetRequiredService<AddedDrive>().Add(_drive, "Big [1]*");

        // Before anything else in the list, which goes by whichever fits first.
        Assert.Equal("/Big \\[1\\]\\*", (await File.ReadAllLinesAsync(Path.Combine(world.Root, ".stignore")))[0]);
        await OkAsync(await world.Client.PostAsJsonAsync("/api/files/folder", new { path = "Big [1]*", name = "Films" }));
        await RefusedAsync(await world.Client.PostAsJsonAsync("/api/sync/folders", new { path = "Big [1]*", deviceIds = new[] { Laptop } }));
        await RefusedAsync(await world.Client.PostAsJsonAsync("/api/sync/folders", new { path = "Big [1]*/Films", deviceIds = new[] { Laptop } }));
    }

    [Fact]
    public async Task A_page_on_it_is_changed_there()
    {
        using var world = await StartAsync();
        await OkAsync(await world.Client.PostAsJsonAsync("/api/notes", new { content = "<h1>Plans</h1><p>first</p>" }));
        await OkAsync(await EditAsync(world.Client, "move", ["Notes/Plans.html"], Name));
        var path = Uri.EscapeDataString($"{Name}/Plans.html");
        var page = await world.Client.GetAsync($"/api/files/page?path={path}");
        await OkAsync(page);
        using var save = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={path}") { Content = JsonContent.Create(new { content = "<h1>Plans</h1><p>second</p>" }) };
        save.Headers.TryAddWithoutValidation("If-Match", page.Headers.ETag!.ToString());
        await OkAsync(await world.Client.SendAsync(save));
        Assert.Contains("second", await File.ReadAllTextAsync(Path.Combine(world.There, "Plans.html")));
        await OkAsync(await world.Client.PostAsJsonAsync($"/api/files/page/copy?path={path}", new { content = "<h1>Plans</h1><p>third</p>" }));
        Assert.True(File.Exists(Path.Combine(world.There, "Plans copy.html")));
        Assert.Empty(Leftovers(world));
    }

    [Fact]
    public async Task A_drive_asked_for_at_the_computer_is_added_and_said_to_be()
    {
        using var world = await StartAsync(add: false);
        var answer = Path.Combine(_config, "add-drive.answer");
        async Task<string[]> AskAsync(string id, string folder)
        {
            var writing = Path.Combine(_config, "add-drive.new");
            await File.WriteAllLinesAsync(writing, [id, folder, Name]);
            File.Move(writing, Path.Combine(_config, "add-drive"));
            for (var tries = 0; !File.Exists(answer) || (await File.ReadAllLinesAsync(answer))[0] != id; tries++)
            {
                Assert.True(tries < 200, "Nobody answered.");
                await Task.Delay(50);
            }
            return await File.ReadAllLinesAsync(answer);
        }

        Assert.Equal("refused", (await AskAsync("one", _host))[1]);
        Assert.Equal(["two", "added"], await AskAsync("two", _drive));
        Assert.Equal([Name], Names(await ListAsync(world.Client)));
        Assert.Contains("already has another drive", (await AskAsync("three", _drive))[2]);
    }

    [Fact]
    public async Task A_drive_being_added_when_Uncloud_stopped_is_said_to_be_there_once_it_starts()
    {
        using (await StartAsync()) { }
        await File.WriteAllLinesAsync(Path.Combine(_config, "add-drive.working"), ["left", _drive, Name]);
        using var app = new TestHost(_config, syncthing: _syncthing);
        using var client = await app.SignInAsync("owner");
        var answer = Path.Combine(_config, "add-drive.answer");
        for (var tries = 0; !File.Exists(answer); tries++)
        {
            Assert.True(tries < 200, "Nobody answered.");
            await Task.Delay(50);
        }
        Assert.Equal(["left", "added"], await File.ReadAllLinesAsync(answer));
    }

    /// <summary>What <c>mount</c> says on a real Mac, whose Recovery volume can be there with room to write in.</summary>
    [Fact]
    public void The_mac_own_disk_and_what_finder_hides_are_not_drives_to_add() =>
        Assert.Equal(["/Volumes/Family (2) Drive", "/Volumes/LOOSE"], Uncloud.Desktop.AttachedDrives.Apart("""
            /dev/disk3s3s1 on / (apfs, sealed, local, read-only, journaled)
            devfs on /dev (devfs, local, nobrowse)
            /dev/disk3s1 on /System/Volumes/Data (apfs, local, journaled, nobrowse, protect, root data)
            /dev/disk3s5 on /Volumes/Recovery (apfs, local, journaled, nobrowse)
            /dev/disk3s7 on /Volumes/Another (apfs, local, journaled)
            /dev/disk5s1 on /Volumes/Hidden (apfs, local, nodev, journaled, nobrowse)
            /dev/disk6s1 on /Volumes/Installer (hfs, local, nodev, nosuid, read-only)
            /dev/disk8s1 on /Volumes/Family (2) Drive (apfs, local, nodev, nosuid, journaled, noowners)
            /dev/disk9s2 on /Volumes/LOOSE (exfat, local, nodev, nosuid, noowners)
            //sam@office._smb._tcp.local/Shared on /Volumes/Shared (smbfs, nodev, nosuid, mounted by sam)
            """).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("/Volumes/Family Drive", true)]
    [InlineData("/Volumes/.timemachine", false)]
    [InlineData("/Volumes/Family Drive/Inside", false)]
    [InlineData("/Volumes/", false)]
    [InlineData("/System/Volumes/Data", false)]
    [InlineData("/", false)]
    public void Only_drives_that_were_connected_are_offered(string path, bool offered) =>
        Assert.Equal(offered, Uncloud.Desktop.AttachedDrives.Shown(path));
}
