using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// The added drive in the backups, with the real restic: what's on it goes in, a night it's away costs nothing that was
/// backed up before, and it comes back to it, or without it to the main drive, on this computer or another.
/// </summary>
public abstract class DriveBackups : IDisposable
{
    protected const string Name = "Family Drive";

    protected readonly string _temporary = PathPolicy.NormalizeRoot(Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"))).FullName);

    protected string Volume => Path.Combine(_temporary, "Volume");
    protected string Drive => Path.Combine(Volume, "Uncloud");

    public void Dispose()
    {
        try
        {
            BackupService.MakeDeletable(_temporary);
            Directory.Delete(_temporary, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    protected TestHost Host(string name = "host", string? restic = null) => new(Path.Combine(_temporary, name, "config"), settings: new Dictionary<string, string?>
    {
        ["Homebase:Backup:Repository"] = Path.Combine(_temporary, "repository"),
        ["Homebase:Backup:Password"] = "correct horse battery",
        ["Homebase:Backup:Restic"] = restic ?? TestRestic.Path,
        ["Homebase:Backup:Nightly"] = "false"
    });

    protected async Task<(HttpClient Client, string Root, string There)> StartAsync(TestHost app)
    {
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, Directory.CreateDirectory(Path.Combine(_temporary, "host", "root")).FullName);
        var root = await TestHost.UserRootAsync(client);
        app.Services.GetRequiredService<AddedDrive>().Add(Directory.CreateDirectory(Drive).FullName, Name);
        return (client, root, Path.Combine(Drive, "users", Path.GetFileName(root)));
    }

    protected void Unplug() => Directory.Move(Volume, Volume + "-away");
    protected void PlugIn() => Directory.Move(Volume + "-away", Volume);

    protected static void Write(string folder, string path, string content)
    {
        var full = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    protected static async Task<BackupStatus> BackUpAsync(TestHost app) =>
        await app.Services.GetRequiredService<BackupService>().RunAsync(CancellationToken.None);

    protected static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var said = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, said);
        return JsonDocument.Parse(said).RootElement;
    }

    protected static async Task<string[]> NamesAsync(HttpClient client, string backup, string path = "") =>
        (await OkAsync(await client.GetAsync($"/api/backups/{backup}/files?path={Uri.EscapeDataString(path)}")))
            .GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!).ToArray();

    protected static async Task<JsonElement> RestoreAllAsync(HttpClient client, string backup, string path = "") =>
        await OkAsync(await client.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path }));

    protected static async Task Until(Func<Task<bool>> done)
    {
        for (var tries = 0; !await done(); tries++)
        {
            Assert.True(tries < 600, "That took too long.");
            await Task.Delay(50);
        }
    }
}

public sealed class DriveBackupTests : DriveBackups
{
    [Fact]
    public async Task What_is_on_it_is_backed_up_and_comes_back_to_it()
    {
        using var app = Host();
        var (client, root, there) = await StartAsync(app);
        Write(root, "Letter.txt", "dear");
        Write(there, "Films/one [1].mov", "one");
        Write(there, "Films/two.mov", "two");
        Write(there, ".homebase/move.left.tmp/half.mov", "half");
        var status = await BackUpAsync(app);
        Assert.Equal(BackupOutcome.Succeeded, status.LastOutcome);
        Assert.NotNull(status.LastComplete);
        var backup = status.Snapshot!;

        var top = await OkAsync(await client.GetAsync($"/api/backups/{backup}/files"));
        Assert.Equal([(Name, true), ("Letter.txt", false)],
            top.GetProperty("entries").EnumerateArray().Select(entry => (entry.GetProperty("name").GetString(), entry.GetProperty("isDrive").GetBoolean())));
        Assert.Equal(["Films"], await NamesAsync(client, backup, Name));
        Assert.Equal(["one [1].mov", "two.mov"], await NamesAsync(client, backup, $"{Name}/Films"));

        // Things from both drives at once, each back on its own.
        Directory.Delete(Path.Combine(there, "Films"), recursive: true);
        File.Delete(Path.Combine(root, "Letter.txt"));
        await OkAsync(await client.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { $"{Name}/Films/one [1].mov", "Letter.txt" } }));
        Assert.Equal("one", File.ReadAllText(Path.Combine(there, "Films", "one [1].mov")));
        Assert.Equal("dear", File.ReadAllText(Path.Combine(root, "Letter.txt")));
        var whole = await client.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { Name } });
        Assert.False(whole.IsSuccessStatusCode);
        Assert.Contains("Open “Family Drive”", await whole.Content.ReadAsStringAsync());

        // Everything, on both.
        File.Delete(Path.Combine(root, "Letter.txt"));
        File.WriteAllText(Path.Combine(there, "Films", "one [1].mov"), "changed since");
        var all = await RestoreAllAsync(client, backup);
        Assert.Equal((2, 1, 0), (all.GetProperty("back").GetInt32(), all.GetProperty("beside").GetInt32(), all.GetProperty("unchanged").GetInt32()));
        Assert.Equal("two", File.ReadAllText(Path.Combine(there, "Films", "two.mov")));
        Assert.Equal("one", File.ReadAllText(Path.Combine(there, "Films", "one [1] 2.mov")));
        Assert.Equal(3, (await RestoreAllAsync(client, backup)).GetProperty("unchanged").GetInt32());
        foreach (var folder in new[] { root, there })
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(folder, ".homebase", "restoring")));

        var check = await app.Services.GetRequiredService<BackupService>().CheckAsync(CancellationToken.None);
        Assert.True(check.Passed, check.Message);
    }

    [Fact]
    public async Task A_night_it_is_away_costs_nothing_backed_up_before()
    {
        using var app = Host();
        var (client, root, there) = await StartAsync(app);
        Write(there, "Films/one.mov", "one");
        Write(root, "Letter.txt", "dear");
        var whole = await BackUpAsync(app);
        Unplug();
        for (var night = 0; night < 3; night++)
        {
            Write(root, "Letter.txt", $"night {night}");
            var away = await BackUpAsync(app);
            Assert.Equal(BackupOutcome.Partial, away.LastOutcome);
            Assert.StartsWith("“Family Drive” wasn’t connected", away.Message);
            Assert.Equal(whole.LastComplete, away.LastComplete);
            Assert.DoesNotContain(Name, await NamesAsync(client, away.Snapshot!));
        }
        var backups = app.Services.GetRequiredService<BackupService>();
        var kept = await backups.SnapshotsAsync(CancellationToken.None);
        // Of one day's, the first and last without the drive are kept, and neither has taken the place of the one with it.
        Assert.Equal(3, kept.Count);
        Assert.Equal(whole.Snapshot, kept[0].Id);

        // The drive may never come back. What was on it does, to the main one.
        var all = await RestoreAllAsync(client, whole.Snapshot!);
        Assert.Equal(1, all.GetProperty("back").GetInt32());
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "Family Drive from backup", "Films", "one.mov")));
        await OkAsync(await client.PostAsJsonAsync($"/api/backups/{whole.Snapshot}/restore", new { paths = new[] { $"{Name}/Films" } }));
        Assert.True(Directory.Exists(Path.Combine(root, "Family Drive from backup", "Films 2")));
        Assert.False(Directory.Exists(Volume));

        PlugIn();
        var again = await BackUpAsync(app);
        Assert.Equal(BackupOutcome.Succeeded, again.LastOutcome);
        Assert.Null(again.Message);
        Assert.Equal(["Films"], await NamesAsync(client, again.Snapshot!, Name));
        Assert.Contains(await backups.SnapshotsAsync(CancellationToken.None), known => known.Id == again.Snapshot);
    }

    [Fact]
    public async Task A_backup_it_goes_away_during_is_made_again_without_it()
    {
        // Takes the drive away once restic has read it, the first time there's a backup to make.
        var restic = Path.Combine(_temporary, "restic");
        File.WriteAllText(restic, $"""
            #!/bin/bash
            '{TestRestic.Path}' "$@"
            code=$?
            if [[ " $* " == *" backup "* && -d '{Volume}' ]]; then mv '{Volume}' '{Volume}-away'; exit 3; fi
            exit $code
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(restic, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var app = Host(restic: restic);
        var (client, root, there) = await StartAsync(app);
        Write(there, "one.mov", "one");
        Write(root, "Letter.txt", "dear");

        var status = await BackUpAsync(app);

        Assert.Equal(BackupOutcome.Partial, status.LastOutcome);
        Assert.StartsWith("“Family Drive” wasn’t connected", status.Message);
        Assert.Null(status.LastComplete);
        var only = Assert.Single(await app.Services.GetRequiredService<BackupService>().SnapshotsAsync(CancellationToken.None));
        Assert.Equal(status.Snapshot, only.Id);
        Assert.Equal(["Letter.txt"], await NamesAsync(client, only.Id));
    }
}

/// <summary>What's kept when the drive goes away in the middle of a backup. Apart, so they run beside the others.</summary>
public sealed class DriveRetentionTests : DriveBackups
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_good_backup_from_the_same_day_outlives_one_it_went_away_during(bool back)
    {
        // Once asked to, takes the drive away as restic is about to read it, and perhaps puts it back before the end.
        var (restic, unplug) = (Path.Combine(_temporary, "restic"), Path.Combine(_temporary, "unplug"));
        File.WriteAllText(restic, $"""
            #!/bin/bash
            if [[ " $* " == *" backup "* && -e '{unplug}' ]]; then
              rm '{unplug}'; mv '{Volume}' '{Volume}-away'
              '{TestRestic.Path}' "$@"
              sleep 1
              if {(back ? "true" : "false")}; then mv '{Volume}-away' '{Volume}'; fi
              exit 3
            fi
            exec '{TestRestic.Path}' "$@"
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(restic, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var app = Host();
        var (client, _, there) = await StartAsync(app);
        var clock = new Clock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var backups = new BackupService(
            app.Services.GetRequiredService<ControlDatabase>(), app.Services.GetRequiredService<HostService>(), Path.Combine(_temporary, "host", "config"),
            new BackupTarget(Path.Combine(_temporary, "repository"), "correct horse battery"), restic, new BackupPolicy { DriveLooks = TimeSpan.FromMilliseconds(100) },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupService>.Instance, clock) { Drive = app.Services.GetRequiredService<AddedDrive>() };

        // restic keeps the oldest whatever its age, so there's one before the one that matters.
        await backups.RunAsync(CancellationToken.None);
        Write(there, "Films/one.mov", "one");
        clock.Now = clock.Now.AddDays(3);
        var good = await backups.RunAsync(CancellationToken.None);
        Assert.Equal(BackupOutcome.Succeeded, good.LastOutcome);
        clock.Now = clock.Now.AddHours(1);
        File.WriteAllText(unplug, "");
        var after = await backups.RunAsync(CancellationToken.None);

        Assert.Equal(BackupOutcome.Partial, after.LastOutcome);
        Assert.StartsWith("“Family Drive” wasn’t connected", after.Message);
        Assert.Equal(good.LastComplete, after.LastComplete);
        var kept = await backups.SnapshotsAsync(CancellationToken.None);
        Assert.Equal(3, kept.Count);
        Assert.Contains(kept, known => known.Id == good.Snapshot);
        Assert.Contains(kept, known => known.Id == after.Snapshot);
        Assert.Equal(["Films"], await NamesAsync(client, good.Snapshot!, Name));
    }

    [Fact]
    public async Task A_folder_that_had_its_name_before_comes_back_beside_it()
    {
        using var app = Host();
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, Directory.CreateDirectory(Path.Combine(_temporary, "host", "root")).FullName);
        var root = await TestHost.UserRootAsync(client);
        Write(root, $"{Name}/Films/one.mov", "one");
        var before = (await BackUpAsync(app)).Snapshot!;
        Directory.Delete(Path.Combine(root, Name), recursive: true);
        app.Services.GetRequiredService<AddedDrive>().Add(Directory.CreateDirectory(Drive).FullName, Name);
        var there = Path.Combine(Drive, "users", Path.GetFileName(root));

        await OkAsync(await client.PostAsJsonAsync($"/api/backups/{before}/restore", new { paths = new[] { Name } }));
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, $"{Name} 2", "Films", "one.mov")));
        // Everything of it is there now, so there's nothing to put beside that.
        Assert.Equal(1, (await RestoreAllAsync(client, before)).GetProperty("unchanged").GetInt32());
        Assert.False(Path.Exists(Path.Combine(root, $"{Name} 3")));
        Assert.False(Path.Exists(Path.Combine(there, "Films")));
    }

    [Fact]
    public async Task All_of_a_folder_that_had_its_name_comes_back_whatever_is_on_the_drive()
    {
        using var app = Host();
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, Directory.CreateDirectory(Path.Combine(_temporary, "host", "root")).FullName);
        var root = await TestHost.UserRootAsync(client);
        Write(root, $"{Name}/Films/one.mov", "one");
        Write(root, $"{Name}/Films/two.mov", "two");
        var before = (await BackUpAsync(app)).Snapshot!;
        var there = Path.Combine(Drive, "users", Path.GetFileName(root));
        var written = File.GetLastWriteTimeUtc(Path.Combine(root, Name, "Films", "one.mov"));
        Directory.Delete(Path.Combine(root, Name), recursive: true);
        app.Services.GetRequiredService<AddedDrive>().Add(Directory.CreateDirectory(Drive).FullName, Name);
        // The very same file is on the drive as well.
        Write(there, "Films/one.mov", "one");
        File.SetLastWriteTimeUtc(Path.Combine(there, "Films", "one.mov"), written);

        var all = await RestoreAllAsync(client, before);
        var beside = Path.Combine(root, $"{Name} 2", "Films");
        Assert.Equal(["one.mov", "two.mov"], Directory.EnumerateFiles(beside).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal((2, 0), (all.GetProperty("beside").GetInt32(), all.GetProperty("unchanged").GetInt32()));
        Assert.Equal(["one.mov"], Directory.EnumerateFiles(Path.Combine(there, "Films")).Select(Path.GetFileName));

        // It's all there now, so doing it again doesn't make another.
        Assert.Equal(2, (await RestoreAllAsync(client, before)).GetProperty("unchanged").GetInt32());
        Assert.False(Path.Exists(Path.Combine(root, $"{Name} 3")));
    }
}

/// <summary>The same, for a host rebuilt from the backup. Apart, so they run beside the others.</summary>
public sealed class DriveRebuildTests : DriveBackups
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_computer_without_it_gets_everything(bool away)
    {
        string snapshot, id;
        using (var lost = Host())
        {
            var (client, root, there) = await StartAsync(lost);
            id = Path.GetFileName(root);
            Write(root, "Letter.txt", "dear");
            Write(there, "Films/one.mov", "one");
            Write(there, "Old/gone.mov", "gone");
            await OkAsync(await client.PostAsJsonAsync($"/api/files/favorite?path={Uri.EscapeDataString(Name + "/Films")}", new { favorite = true }));
            await OkAsync(await client.PostAsJsonAsync("/api/files/delete", new { paths = new[] { $"{Name}/Old" } }));
            snapshot = (await BackUpAsync(lost)).Snapshot!;
            if (away)
            {
                Unplug();
                Write(root, "Letter.txt", "dear, since");
                snapshot = (await BackUpAsync(lost)).Snapshot!;
            }
        }

        var config = Path.Combine(_temporary, "new", "config");
        using (var fresh = Host("new"))
        {
            var standIn = await fresh.SignUpAsync("stand-in");
            await TestHost.SetHostRootAsync(standIn, Directory.CreateDirectory(Path.Combine(_temporary, "new", "root")).FullName);
            var backups = fresh.Services.GetRequiredService<BackupService>();
            var ready = new TaskCompletionSource();
            Assert.True(backups.TryStartRebuild(snapshot, ready.SetResult, CancellationToken.None));
            await Until(() => Task.FromResult(ready.Task.IsCompleted || !backups.LastRebuild.Running));
            Assert.True(ready.Task.IsCompleted, backups.LastRebuild.Message);
        }

        using var rebuilt = Host("new");
        using var back = await rebuilt.SignInAsync("owner");
        var here = await TestHost.UserRootAsync(back);
        Assert.Equal(Path.Combine(_temporary, "new", "root", "users", id), here);
        Assert.Equal(away ? "dear, since" : "dear", File.ReadAllText(Path.Combine(here, "Letter.txt")));
        // An ordinary folder now, with what was in it.
        var folder = new DirectoryInfo(Path.Combine(here, Name));
        Assert.Null(folder.LinkTarget);
        Assert.Equal("one", File.ReadAllText(Path.Combine(folder.FullName, "Films", "one.mov")));
        Assert.False(Directory.Exists(Path.Combine(folder.FullName, ".homebase")));
        Assert.Null(rebuilt.Services.GetRequiredService<AddedDrive>().Current);
        var listing = await back.GetFromJsonAsync<JsonElement>($"/api/files?path={Uri.EscapeDataString(Name)}");
        Assert.True(listing.GetProperty("entries")[0].GetProperty("favorite").GetBoolean());
        // What was in Trash there is in Trash here, and goes back where it was.
        var bin = Assert.Single((await back.GetFromJsonAsync<BinListing>("/api/bin"))!.Entries);
        await OkAsync(await back.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { bin.Id } }));
        Assert.Equal("gone", File.ReadAllText(Path.Combine(folder.FullName, "Old", "gone.mov")));
        // And it's a folder like any other.
        await OkAsync(await back.PostAsJsonAsync("/api/files/rename", new { path = Name, name = "Films and more" }));
        // The backups from before still open as they were.
        Assert.Contains("Letter.txt", await NamesAsync(back, snapshot));
        if (!away) Assert.Equal(["Films"], await NamesAsync(back, snapshot, Name));
        Assert.True(File.Exists(Path.Combine(config, "homebase.db")));
    }
}
