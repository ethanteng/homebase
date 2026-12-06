using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Backup;
using Homebase.Core.Mail;
using Homebase.Core.Vault;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Each person's own files in the backups, from My files: which backups there are, what was in
/// their folder in one, and restoring from it under the bin's rules. Run against the real restic
/// and a repository in a folder, signed in as the people themselves.
/// </summary>
public sealed class BackupFilesTests : IDisposable
{
    private readonly string _temporary = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"))).FullName;

    private TestHost Host() => new(Path.Combine(_temporary, "config"), settings: new Dictionary<string, string?>
    {
        ["Homebase:Backup:Repository"] = Path.Combine(_temporary, "repository"),
        ["Homebase:Backup:Password"] = "correct horse battery",
        ["Homebase:Backup:Restic"] = TestRestic.Path,
        ["Homebase:Backup:Nightly"] = "false"
    });

    private async Task<(HttpClient Admin, HttpClient Member, string MemberRoot, string AdminRoot)> PeopleAsync(TestHost app)
    {
        var admin = await app.SignUpAsync();
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "root")).FullName;
        await TestHost.SetHostRootAsync(admin, root);
        var member = await app.AddUserAsync(admin, "member");
        return (admin, member, await TestHost.UserRootAsync(member), await TestHost.UserRootAsync(admin));
    }

    private static async Task<string> BackUpAsync(HttpClient admin)
    {
        (await admin.PostAsync("/api/host/backup", null)).EnsureSuccessStatusCode();
        await Until(async () => !(await admin.GetFromJsonAsync<JsonElement>("/api/host/backup")).GetProperty("running").GetBoolean());
        var listed = await admin.GetFromJsonAsync<JsonElement>("/api/backups");
        return listed.GetProperty("backups")[0].GetProperty("id").GetString()!;
    }

    private static async Task<string[]> NamesAsync(HttpClient client, string backup, string? path = null)
    {
        var folder = await client.GetFromJsonAsync<JsonElement>(
            $"/api/backups/{backup}/files{(path is null ? "" : $"?path={Uri.EscapeDataString(path)}")}");
        return folder.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!).ToArray();
    }

    [Fact]
    public async Task Each_person_sees_only_their_own_files_in_a_backup()
    {
        using var app = Host();
        var (admin, member, memberRoot, adminRoot) = await PeopleAsync(app);
        File.WriteAllText(Path.Combine(memberRoot, "notes.txt"), "first draft");
        Directory.CreateDirectory(Path.Combine(memberRoot, "Photos", "2024"));
        File.WriteAllText(Path.Combine(memberRoot, "Photos", "beach [1].jpg"), "sand");
        File.WriteAllText(Path.Combine(adminRoot, "diary.txt"), "not for anybody else");
        var backup = await BackUpAsync(admin);

        var listed = await member.GetFromJsonAsync<JsonElement>("/api/backups");
        Assert.True(listed.GetProperty("configured").GetBoolean());
        Assert.Equal(backup, listed.GetProperty("backups")[0].GetProperty("id").GetString());
        Assert.False(listed.GetProperty("backups")[0].TryGetProperty("paths", out _), "where the host keeps everybody's files isn't said");

        Assert.Equal(["Photos", "notes.txt"], await NamesAsync(member, backup));
        Assert.Equal(["2024", "beach [1].jpg"], await NamesAsync(member, backup, "Photos"));
        Assert.Equal(["diary.txt"], await NamesAsync(admin, backup));
        // Nothing above a person's own folder can be named, nor anything hidden in it.
        var adminId = Path.GetFileName(adminRoot);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync($"/api/backups/{backup}/files?path=../{adminId}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync($"/api/backups/{backup}/files?path=.homebase")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/backups/{backup}/files?path=Gone")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync("/api/backups/0123456789abcdef/files")).StatusCode);
        var restored = await member.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { $"../{adminId}/diary.txt" } });
        Assert.Equal(HttpStatusCode.BadRequest, restored.StatusCode);
        Assert.False(File.Exists(Path.Combine(memberRoot, "diary.txt")));
    }

    [Fact]
    public async Task A_restore_puts_things_back_where_they_were_and_keeps_what_is_there_now()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        File.WriteAllText(Path.Combine(root, "notes.txt"), "first draft");
        Directory.CreateDirectory(Path.Combine(root, "Photos", "2024"));
        var photo = RandomNumberGenerator.GetBytes(200 * 1024);
        File.WriteAllBytes(Path.Combine(root, "Photos", "beach [1].jpg"), photo);
        File.WriteAllText(Path.Combine(root, "Photos", "2024", "cost$HOME.jpg"), "a dollar in the name");
        var backup = await BackUpAsync(admin);

        File.WriteAllText(Path.Combine(root, "notes.txt"), "second draft");
        Directory.Delete(Path.Combine(root, "Photos"), recursive: true);

        var answer = await member.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { "notes.txt", "Photos" } });

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var items = (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("from").GetString(), item.GetProperty("to").GetString())).ToArray();
        Assert.Equal([("notes.txt", "notes 2.txt"), ("Photos", "Photos")], items);
        // The newer copy kept; the one from the backup beside it.
        Assert.Equal("second draft", File.ReadAllText(Path.Combine(root, "notes.txt")));
        Assert.Equal("first draft", File.ReadAllText(Path.Combine(root, "notes 2.txt")));
        Assert.Equal(photo, File.ReadAllBytes(Path.Combine(root, "Photos", "beach [1].jpg")));
        Assert.Equal("a dollar in the name", File.ReadAllText(Path.Combine(root, "Photos", "2024", "cost$HOME.jpg")));
        // Nothing left on its way in.
        var restoring = Path.Combine(root, ".homebase", "restoring");
        Assert.True(!Directory.Exists(restoring) || Directory.GetFileSystemEntries(restoring).Length == 0);
    }

    [Fact]
    public async Task A_restore_that_cant_put_everything_back_puts_nothing_back()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        File.WriteAllText(Path.Combine(root, "zed.txt"), "first in line");
        Directory.CreateDirectory(Path.Combine(root, "Docs"));
        File.WriteAllText(Path.Combine(root, "Docs", "notes.txt"), "kept in Docs");
        var backup = await BackUpAsync(admin);
        File.Delete(Path.Combine(root, "zed.txt"));
        Directory.Delete(Path.Combine(root, "Docs"), recursive: true);
        // A file now where the folder was: notes.txt has nowhere to go back to.
        File.WriteAllText(Path.Combine(root, "Docs"), "a file called Docs");

        var answer = await member.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { "zed.txt", "Docs/notes.txt" } });

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Contains("there’s a file by that name there now", await answer.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(root, "zed.txt")), "nothing came back, not even what could have");
        var restoring = Path.Combine(root, ".homebase", "restoring");
        Assert.True(!Directory.Exists(restoring) || Directory.GetFileSystemEntries(restoring).Length == 0);
    }

    [Fact]
    public async Task A_restore_there_isnt_room_for_is_turned_away_before_anything_comes_back()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        File.WriteAllBytes(Path.Combine(root, "big.bin"), RandomNumberGenerator.GetBytes(512 * 1024));
        var backup = await BackUpAsync(admin);
        File.Delete(Path.Combine(root, "big.bin"));
        // Everyone here may now use only a little more than they have.
        (await admin.PutAsJsonAsync("/api/host/storage", new { bytes = 64 * 1024 })).EnsureSuccessStatusCode();

        var answer = await member.PostAsJsonAsync($"/api/backups/{backup}/restore", new { paths = new[] { "big.bin" } });

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Contains("restore less at once", await answer.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(root, "big.bin")));
        var restoring = Path.Combine(root, ".homebase", "restoring");
        Assert.True(!Directory.Exists(restoring) || Directory.GetFileSystemEntries(restoring).Length == 0);
    }

    private static async Task<(int Back, int Beside, int Unchanged, int EmptyFolders)> RestoreAllAsync(HttpClient client, string backup, string path)
    {
        var answer = await client.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var result = await answer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(path, result.GetProperty("folder").GetString());
        return (result.GetProperty("back").GetInt32(), result.GetProperty("beside").GetInt32(),
            result.GetProperty("unchanged").GetInt32(), result.GetProperty("emptyFolders").GetInt32());
    }

    [Fact]
    public async Task Restoring_everything_brings_back_what_is_gone_and_changed_and_leaves_the_rest()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        File.WriteAllText(Path.Combine(root, "notes.txt"), "first draft");
        Directory.CreateDirectory(Path.Combine(root, "Photos", "2024"));
        var photo = RandomNumberGenerator.GetBytes(200 * 1024);
        File.WriteAllBytes(Path.Combine(root, "Photos", "beach [1].jpg"), photo);
        File.WriteAllText(Path.Combine(root, "Photos", "2024", "cost$HOME.jpg"), "a dollar in the name");
        Directory.CreateDirectory(Path.Combine(root, "Docs"));
        File.WriteAllText(Path.Combine(root, "Docs", "a.txt"), "gone later");
        File.WriteAllText(Path.Combine(root, "Docs", "b.txt"), "never touched");
        Directory.CreateDirectory(Path.Combine(root, "Code", ".git"));
        File.WriteAllText(Path.Combine(root, "Code", ".git", "HEAD"), "ref: main");
        File.WriteAllText(Path.Combine(root, "Code", "main.c"), "int main;");
        File.WriteAllText(Path.Combine(root, ".top-secret"), "hidden at the top");
        Directory.CreateDirectory(Path.Combine(root, "Empty", "Inside"));
        var backup = await BackUpAsync(admin);

        File.WriteAllText(Path.Combine(root, "notes.txt"), "second draft");
        Directory.Delete(Path.Combine(root, "Photos"), recursive: true);
        File.Delete(Path.Combine(root, "Docs", "a.txt"));
        File.WriteAllText(Path.Combine(root, "Code", ".git", "HEAD"), "ref: feature");
        File.Delete(Path.Combine(root, ".top-secret"));
        Directory.Delete(Path.Combine(root, "Empty"), recursive: true);
        File.WriteAllText(Path.Combine(root, "new.txt"), "made since");

        var (back, beside, unchanged, empty) = await RestoreAllAsync(member, backup, "");

        // Gone: both photos and a.txt, and a folder with only a folder in it. Changed: notes.txt.
        // As they were: b.txt and main.c.
        Assert.Equal((3, 1, 2, 1), (back, beside, unchanged, empty));
        Assert.True(Directory.Exists(Path.Combine(root, "Empty", "Inside")));
        Assert.Equal("second draft", File.ReadAllText(Path.Combine(root, "notes.txt")));
        Assert.Equal("first draft", File.ReadAllText(Path.Combine(root, "notes 2.txt")));
        Assert.Equal(photo, File.ReadAllBytes(Path.Combine(root, "Photos", "beach [1].jpg")));
        Assert.Equal("a dollar in the name", File.ReadAllText(Path.Combine(root, "Photos", "2024", "cost$HOME.jpg")));
        Assert.Equal("gone later", File.ReadAllText(Path.Combine(root, "Docs", "a.txt")));
        Assert.Equal(["a.txt", "b.txt"], Directory.GetFiles(Path.Combine(root, "Docs")).Select(file => Path.GetFileName(file)!).Order().ToArray());
        // Something hidden that's here stays as it is, with nothing beside it; and nothing hidden at
        // the top of one's folder comes back, as the page doesn't show it.
        Assert.Equal(["HEAD"], Directory.GetFiles(Path.Combine(root, "Code", ".git")).Select(file => Path.GetFileName(file)!).ToArray());
        Assert.Equal("ref: feature", File.ReadAllText(Path.Combine(root, "Code", ".git", "HEAD")));
        Assert.False(File.Exists(Path.Combine(root, ".top-secret")));
        Assert.Equal("made since", File.ReadAllText(Path.Combine(root, "new.txt")));
        var restoring = Path.Combine(root, ".homebase", "restoring");
        Assert.True(!Directory.Exists(restoring) || Directory.GetFileSystemEntries(restoring).Length == 0);

        // Again, and nothing more comes back: the copy beside notes.txt counts as here already.
        Assert.Equal((0, 0, 6, 0), await RestoreAllAsync(member, backup, ""));
        Assert.False(File.Exists(Path.Combine(root, "notes 3.txt")));
    }

    [Fact]
    public async Task Restoring_everything_again_finds_a_folder_it_put_beside_a_file_with_its_name()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        Directory.CreateDirectory(Path.Combine(root, "Photos"));
        File.WriteAllText(Path.Combine(root, "Photos", "beach.jpg"), "sand");
        var backup = await BackUpAsync(admin);
        Directory.Delete(Path.Combine(root, "Photos"), recursive: true);
        File.WriteAllText(Path.Combine(root, "Photos"), "a file where the folder was");

        Assert.Equal((0, 1, 0, 0), await RestoreAllAsync(member, backup, ""));
        Assert.Equal("sand", File.ReadAllText(Path.Combine(root, "Photos 2", "beach.jpg")));

        // Again, and the folder beside the file is recognised rather than copied a second time.
        Assert.Equal((0, 0, 1, 0), await RestoreAllAsync(member, backup, ""));
        Assert.False(Directory.Exists(Path.Combine(root, "Photos 3")));
        Assert.Equal("a file where the folder was", File.ReadAllText(Path.Combine(root, "Photos")));
    }

    [Fact]
    public async Task Restoring_everything_in_a_folder_that_is_gone_makes_it_again()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        Directory.CreateDirectory(Path.Combine(root, "Photos", "2024", "Summer"));
        File.WriteAllText(Path.Combine(root, "Photos", "2024", "Summer", "beach.jpg"), "sand");
        File.WriteAllText(Path.Combine(root, "Photos", "2024", "list.txt"), "film");
        File.WriteAllText(Path.Combine(root, "Photos", "elsewhere.jpg"), "not asked for");
        var backup = await BackUpAsync(admin);
        Directory.Delete(Path.Combine(root, "Photos"), recursive: true);

        Assert.Equal((2, 0, 0, 0), await RestoreAllAsync(member, backup, "Photos/2024"));

        Assert.Equal("sand", File.ReadAllText(Path.Combine(root, "Photos", "2024", "Summer", "beach.jpg")));
        Assert.Equal("film", File.ReadAllText(Path.Combine(root, "Photos", "2024", "list.txt")));
        Assert.False(File.Exists(Path.Combine(root, "Photos", "elsewhere.jpg")), "only what's in the folder asked for");
        // Never anything above one's own folder, nor anything hidden in it.
        var adminId = Path.GetFileName(await TestHost.UserRootAsync(admin));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await member.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path = $"../{adminId}" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await member.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path = ".homebase" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path = "Gone" })).StatusCode);
    }

    [Fact]
    public async Task Restoring_everything_needs_room_only_for_what_comes_back()
    {
        using var app = Host();
        var (admin, member, root, _) = await PeopleAsync(app);
        const int Big = 8 * 1024 * 1024;
        File.WriteAllBytes(Path.Combine(root, "big.bin"), RandomNumberGenerator.GetBytes(Big));
        File.WriteAllText(Path.Combine(root, "small.txt"), "a little");
        var backup = await BackUpAsync(admin);
        File.Delete(Path.Combine(root, "small.txt"));
        // Room for big.bin and a few MB more, not for it twice.
        (await admin.PutAsJsonAsync("/api/host/storage", new { bytes = Big + 4 * 1024 * 1024 })).EnsureSuccessStatusCode();
        // What Uncloud holds is walked afresh at each restore's look for room. Between walks, any
        // space the drive loses counts as Uncloud's, and tests running beside this one take some.
        var allotment = app.Services.GetRequiredService<StorageAllotment>();
        allotment.Invalidate();

        // big.bin is here as it was, so it isn't fetched or counted.
        Assert.Equal((1, 0, 1, 0), await RestoreAllAsync(member, backup, ""));
        Assert.Equal("a little", File.ReadAllText(Path.Combine(root, "small.txt")));

        File.Delete(Path.Combine(root, "big.bin"));
        File.WriteAllBytes(Path.Combine(root, "since.bin"), RandomNumberGenerator.GetBytes(Big));
        allotment.Invalidate();
        var answer = await member.PostAsJsonAsync($"/api/backups/{backup}/restore-all", new { path = "" });
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Contains("restore less at once", await answer.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(root, "big.bin")));
        var restoring = Path.Combine(root, ".homebase", "restoring");
        Assert.True(!Directory.Exists(restoring) || Directory.GetFileSystemEntries(restoring).Length == 0);
    }

    [Fact]
    public async Task The_list_says_what_else_of_yours_the_backups_keep()
    {
        using var app = Host();
        var (admin, member, memberRoot, _) = await PeopleAsync(app);
        await BackUpAsync(admin);
        async Task<JsonElement> AlsoKeptAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement>("/api/backups")).GetProperty("alsoKept");

        // No mail connected, and no vault on this host.
        var nothing = await AlsoKeptAsync(member);
        Assert.Equal(0, nothing.GetProperty("mail").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, nothing.GetProperty("passwords").ValueKind);

        var memberId = Path.GetFileName(memberRoot);
        var server = new MailServer("imap.example.test", 993, MailSecurity.Tls);
        app.Services.GetRequiredService<MailAccountStore>()
            .Add(memberId, "member@example.test", MailProviders.Custom, "member@example.test", server, server, "secret");
        // A vault on the host: its database is what the nightly backup takes.
        var vault = Directory.CreateDirectory(Path.Combine(_temporary, "config", BackupService.VaultFolder)).FullName;
        File.WriteAllText(Path.Combine(vault, "db.sqlite3"), "");

        // Each person's own mail, and nobody else's. The vault is the household's to an administrator
        // without an account in it, and nothing to somebody else without one.
        var members = await AlsoKeptAsync(member);
        Assert.Equal(["member@example.test"], members.GetProperty("mail").EnumerateArray().Select(address => address.GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, members.GetProperty("passwords").ValueKind);
        var admins = await AlsoKeptAsync(admin);
        Assert.Equal(0, admins.GetProperty("mail").GetArrayLength());
        Assert.Equal("household", admins.GetProperty("passwords").GetString());

        app.Services.GetRequiredService<VaultLinks>().Link("vault-member", memberId, "member@example.test");
        Assert.Equal("yours", (await AlsoKeptAsync(member)).GetProperty("passwords").GetString());
    }

    [Fact]
    public async Task Without_backups_there_are_none_to_show()
    {
        using var app = new TestHost(Path.Combine(_temporary, "config"));
        var admin = await app.SignUpAsync();

        var listed = await admin.GetFromJsonAsync<JsonElement>("/api/backups");

        Assert.False(listed.GetProperty("configured").GetBoolean());
        Assert.Equal(0, listed.GetProperty("backups").GetArrayLength());
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("Still waiting after a minute.");
            await Task.Delay(100);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
