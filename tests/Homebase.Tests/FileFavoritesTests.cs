using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Favorites in My files (docs/technical.md, Favorites): somebody's own, kept by where each file or folder is, going
/// with it when it's moved or renamed here, and never passing to something else that's given its old name.
/// </summary>
public sealed class FileFavoritesTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly TestHost _app;

    public FileFavoritesTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _app = new TestHost(Path.Combine(_temporary, "Config"));
    }

    private async Task<(HttpClient Owner, string Root)> StartAsync(params string[] files)
    {
        var owner = await _app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var root = await TestHost.UserRootAsync(owner);
        foreach (var file in files) Write(root, file);
        return (owner, root);
    }

    private static void Write(string root, string path)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, path);
    }

    private static Task<HttpResponseMessage> StarAsync(HttpClient client, string path, bool favorite = true) =>
        client.PostAsJsonAsync($"/api/files/favorite?path={Uri.EscapeDataString(path)}", new { favorite });

    private static async Task<string[]> FavoritesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/files/favorites")).GetProperty("entries").EnumerateArray()
            .Select(entry =>
            {
                Assert.True(entry.GetProperty("favorite").GetBoolean());
                return entry.GetProperty("path").GetString()!;
            }).Order(StringComparer.Ordinal).ToArray();

    private static async Task<JsonElement> PostAsync(HttpClient client, string address, object body)
    {
        var response = await client.PostAsJsonAsync(address, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static bool Starred(JsonElement listing, string name) =>
        listing.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == name)
            .GetProperty("favorite").GetBoolean();

    [Fact]
    public async Task Files_and_folders_are_favorites_until_they_are_not_wherever_they_are_listed()
    {
        var (owner, _) = await StartAsync("Taxes/2026/return.pdf", "Studio/quote.pdf", "passport.jpg");
        Assert.Empty(await FavoritesAsync(owner));

        foreach (var path in new[] { "Taxes/2026", "Studio/quote.pdf", "passport.jpg", "passport.jpg" })
            (await StarAsync(owner, path)).EnsureSuccessStatusCode();
        Assert.Equal(["Studio/quote.pdf", "Taxes/2026", "passport.jpg"], await FavoritesAsync(owner));

        // Each says what it is, as in any list of files.
        var entries = (await owner.GetFromJsonAsync<JsonElement>("/api/files/favorites")).GetProperty("entries").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("path").GetString()!);
        Assert.True(entries["Taxes/2026"].GetProperty("isDirectory").GetBoolean());
        Assert.Equal("image", entries["passport.jpg"].GetProperty("preview").GetString());
        Assert.Equal("quote.pdf", entries["Studio/quote.pdf"].GetProperty("name").GetString());

        // In its folder, in a search, and for the folder itself once it's open.
        var top = await owner.GetFromJsonAsync<JsonElement>("/api/files");
        Assert.True(Starred(top, "passport.jpg"));
        Assert.False(Starred(top, "Taxes"));
        Assert.False(top.GetProperty("favorite").GetBoolean());
        Assert.True(Starred(await owner.GetFromJsonAsync<JsonElement>("/api/files/search?q=quote"), "quote.pdf"));
        Assert.True((await owner.GetFromJsonAsync<JsonElement>("/api/files?path=Taxes/2026")).GetProperty("favorite").GetBoolean());

        (await StarAsync(owner, "passport.jpg", favorite: false)).EnsureSuccessStatusCode();
        (await StarAsync(owner, "never/was.txt", favorite: false)).EnsureSuccessStatusCode();
        Assert.Equal(["Studio/quote.pdf", "Taxes/2026"], await FavoritesAsync(owner));
        Assert.False(Starred(await owner.GetFromJsonAsync<JsonElement>("/api/files"), "passport.jpg"));
    }

    [Fact]
    public async Task Only_something_inside_My_files_can_be_one()
    {
        var (owner, root) = await StartAsync("notes.txt");
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);
        foreach (var path in new[] { "", "missing.txt", "../Host", ".homebase", "/etc", "linked", "a\\b" })
            Assert.False((await StarAsync(owner, path)).IsSuccessStatusCode, path);
        Assert.False((await owner.PostAsJsonAsync("/api/files/favorite", new { favorite = true })).IsSuccessStatusCode);
        Assert.Empty(await FavoritesAsync(owner));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Anonymous().GetAsync("/api/files/favorites")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await StarAsync(_app.Anonymous(), "notes.txt")).StatusCode);
    }

    [Fact]
    public async Task Each_person_has_their_own()
    {
        var (owner, _) = await StartAsync("notes.txt");
        using var member = await _app.AddUserAsync(owner, "member");
        Write(await TestHost.UserRootAsync(member), "notes.txt");
        (await StarAsync(owner, "notes.txt")).EnsureSuccessStatusCode();

        Assert.Empty(await FavoritesAsync(member));
        Assert.False(Starred(await member.GetFromJsonAsync<JsonElement>("/api/files"), "notes.txt"));
        (await StarAsync(member, "notes.txt", favorite: false)).EnsureSuccessStatusCode();
        Assert.Equal(["notes.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task They_go_with_what_is_moved_or_renamed_here_and_everything_in_it()
    {
        var (owner, _) = await StartAsync("Studio/Lee/quote.pdf", "Studio 2/a.txt", "Archive/b.txt", "100%_done/c.txt", "100xydone/c.txt");
        foreach (var path in new[] { "Studio", "Studio/Lee/quote.pdf", "Studio 2", "100%_done/c.txt", "100xydone/c.txt" })
            (await StarAsync(owner, path)).EnsureSuccessStatusCode();

        await PostAsync(owner, "/api/files/rename", new { path = "Studio", name = "Workshop" });
        await PostAsync(owner, "/api/files/rename", new { path = "100%_done", name = "Done" });
        // One beside it whose name starts the same, or that a pattern would match, is left alone.
        Assert.Equal(["100xydone/c.txt", "Done/c.txt", "Studio 2", "Workshop", "Workshop/Lee/quote.pdf"], await FavoritesAsync(owner));

        await PostAsync(owner, "/api/files/move", new { paths = new[] { "Workshop", "Studio 2" }, destination = "Archive" });
        Assert.Equal(["100xydone/c.txt", "Archive/Studio 2", "Archive/Workshop", "Archive/Workshop/Lee/quote.pdf", "Done/c.txt"],
            await FavoritesAsync(owner));

        // A copy is another file, and nobody has said anything about it.
        await PostAsync(owner, "/api/files/copy", new { paths = new[] { "Archive/Studio 2" }, destination = "" });
        Assert.DoesNotContain("Studio 2", await FavoritesAsync(owner));
    }

    /// <summary>Whether the drive the test is on takes two names that differ by their capitals for one, as most Macs' do.</summary>
    private bool IgnoresCapitals => Directory.Exists(Path.Combine(_temporary, "HOST"));

    [Fact]
    public async Task They_are_told_apart_by_capitals_only_where_the_drive_tells_them_apart()
    {
        var (owner, root) = await StartAsync("Studio/quote.pdf");
        if (!IgnoresCapitals)
        {
            Assert.False((await StarAsync(owner, "STUDIO/Quote.PDF")).IsSuccessStatusCode);
            // Two folders of one name but for that, only one of them a favorite, and only that one's going with it.
            Write(root, "studio/quote.pdf");
            (await StarAsync(owner, "Studio/quote.pdf")).EnsureSuccessStatusCode();
            Assert.False((await owner.GetFromJsonAsync<JsonElement>("/api/files?path=studio")).GetProperty("entries")[0].GetProperty("favorite").GetBoolean());
            await PostAsync(owner, "/api/files/rename", new { path = "studio", name = "Workshop" });
            Assert.Equal(["Studio/quote.pdf"], await FavoritesAsync(owner));
            (await StarAsync(owner, "studio/quote.pdf", favorite: false)).EnsureSuccessStatusCode();
            await PostAsync(owner, "/api/files/delete", new { paths = new[] { "Workshop" } });
            Assert.Equal(["Studio/quote.pdf"], await FavoritesAsync(owner));
            return;
        }

        // However it's asked for, it's kept as it's spelled there, and so it's one wherever it's listed.
        (await StarAsync(owner, "STUDIO/Quote.PDF")).EnsureSuccessStatusCode();
        (await StarAsync(owner, "studio/quote.pdf")).EnsureSuccessStatusCode();
        Assert.Equal(["Studio/quote.pdf"], await FavoritesAsync(owner));
        Assert.True(Starred(await owner.GetFromJsonAsync<JsonElement>("/api/files?path=Studio"), "quote.pdf"));
        await PostAsync(owner, "/api/files/rename", new { path = "Studio", name = "Workshop" });
        Assert.Equal(["Workshop/quote.pdf"], await FavoritesAsync(owner));

        // Renamed for its capitals alone somewhere else, it's still the same folder here.
        Directory.Move(Path.Combine(root, "Workshop"), Path.Combine(root, "workshop"));
        Assert.True(Starred(await owner.GetFromJsonAsync<JsonElement>("/api/files?path=workshop"), "quote.pdf"));
        await PostAsync(owner, "/api/files/rename", new { path = "workshop", name = "Shed" });
        Assert.Equal(["Shed/quote.pdf"], await FavoritesAsync(owner));
        (await StarAsync(owner, "shed/QUOTE.pdf", favorite: false)).EnsureSuccessStatusCode();
        Assert.Empty(await FavoritesAsync(owner));
    }

    [Fact]
    public async Task A_change_of_capitals_alone_keeps_them()
    {
        var (owner, _) = await StartAsync("Studio/quote.pdf");
        foreach (var path in new[] { "Studio", "Studio/quote.pdf" }) (await StarAsync(owner, path)).EnsureSuccessStatusCode();
        await PostAsync(owner, "/api/files/rename", new { path = "Studio", name = "studio" });
        Assert.Equal(["studio", "studio/quote.pdf"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task A_new_file_given_the_name_of_a_deleted_one_is_not_a_favorite()
    {
        var (owner, root) = await StartAsync("Studio/quote.pdf", "Studio 2/keep.txt");
        foreach (var path in new[] { "Studio", "Studio/quote.pdf", "Studio 2" }) (await StarAsync(owner, path)).EnsureSuccessStatusCode();

        await PostAsync(owner, "/api/files/delete", new { paths = new[] { "Studio" } });
        Write(root, "Studio/quote.pdf");
        Assert.Equal(["Studio 2"], await FavoritesAsync(owner));
        Assert.False(Starred(await owner.GetFromJsonAsync<JsonElement>("/api/files"), "Studio"));
    }

    [Fact]
    public async Task One_taken_away_by_another_route_is_left_out_until_it_comes_back()
    {
        var (owner, root) = await StartAsync("a.txt", "b.txt");
        (await StarAsync(owner, "a.txt")).EnsureSuccessStatusCode();
        File.Delete(Path.Combine(root, "a.txt"));
        Assert.Empty(await FavoritesAsync(owner));
        Write(root, "a.txt");
        Assert.Equal(["a.txt"], await FavoritesAsync(owner));

        // But something else moved to its place meanwhile isn't a favorite because it was.
        File.Delete(Path.Combine(root, "a.txt"));
        await PostAsync(owner, "/api/files/rename", new { path = "b.txt", name = "a.txt" });
        Assert.Empty(await FavoritesAsync(owner));
        // And one that is a favorite takes the place of it.
        (await StarAsync(owner, "a.txt")).EnsureSuccessStatusCode();
        File.Delete(Path.Combine(root, "a.txt"));
        Write(root, "c.txt");
        (await StarAsync(owner, "c.txt")).EnsureSuccessStatusCode();
        await PostAsync(owner, "/api/files/rename", new { path = "c.txt", name = "a.txt" });
        Assert.Equal(["a.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task A_star_of_a_renamed_destination_waits_for_the_move_to_finish_following()
    {
        var (owner, root) = await StartAsync("old.txt");
        var userId = _app.Services.GetRequiredService<UserStore>().List().Single().Id;
        var favorites = _app.Services.GetRequiredService<FileFavorites>();
        Task<HttpResponseMessage> star;
        // Pause the rename between placing the file and updating the metadata.
        using (await favorites.TurnAsync(userId, CancellationToken.None))
        {
            File.Move(Path.Combine(root, "old.txt"), Path.Combine(root, "new.txt"));
            star = StarAsync(owner, "new.txt");
            Assert.NotSame(star, await Task.WhenAny(star, Task.Delay(100)));
            favorites.Follow(userId, [new EditedEntry("old.txt", "new.txt")]);
        }
        (await star).EnsureSuccessStatusCode();
        Assert.Equal(["new.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task Renames_wait_for_a_star_to_finish()
    {
        var (owner, root) = await StartAsync("old.txt");
        var userId = _app.Services.GetRequiredService<UserStore>().List().Single().Id;
        var favorites = _app.Services.GetRequiredService<FileFavorites>();
        Task<HttpResponseMessage> rename;
        using (await favorites.TurnAsync(userId, CancellationToken.None))
        {
            rename = owner.PostAsJsonAsync("/api/files/rename", new { path = "old.txt", name = "new.txt" });
            Assert.NotSame(rename, await Task.WhenAny(rename, Task.Delay(100)));
            Assert.True(File.Exists(Path.Combine(root, "old.txt")));
            favorites.Add(userId, "old.txt");
        }
        (await rename).EnsureSuccessStatusCode();
        Assert.Equal(["new.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public void A_drive_disconnected_during_favorite_lookup_does_not_return_a_partial_list()
    {
        Write(_host, "a.txt");
        Write(_host, "b.txt");
        using var library = new LibraryService(_host, new MetadataIndex());
        IEnumerable<string> Paths()
        {
            yield return "a.txt";
            Directory.Move(_host, _host + " away");
            yield return "b.txt";
        }
        try
        {
            Assert.Equal("unavailable", Assert.Throws<LibraryException>(() => library.FindAll(Paths())).Code);
        }
        finally
        {
            if (Directory.Exists(_host + " away")) Directory.Move(_host + " away", _host);
        }
    }

    /// <summary>What to copy, asked for only once it's let go of: a copy that's under way until then, however long it takes.</summary>
    private sealed class HeldUp(string path) : IReadOnlyList<string>, IDisposable
    {
        private readonly ManualResetEventSlim _go = new(), _asked = new();

        public int Count => 1;
        public string this[int index] => path;
        public void Asked() => Assert.True(_asked.Wait(TimeSpan.FromSeconds(30)));
        public void Dispose() => _go.Set();

        public IEnumerator<string> GetEnumerator()
        {
            _asked.Set();
            _go.Wait(TimeSpan.FromSeconds(60));
            yield return path;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task They_are_listed_and_starred_while_a_rename_waits_for_a_long_copy()
    {
        var (owner, _) = await StartAsync("big.mov", "old.txt", "a.txt", "b.txt");
        (await StarAsync(owner, "a.txt")).EnsureSuccessStatusCode();
        (await StarAsync(owner, "old.txt")).EnsureSuccessStatusCode();
        var userId = _app.Services.GetRequiredService<UserStore>().List().Single().Id;
        var library = _app.Services.GetRequiredService<UserWorkspaces>().For(userId).Library;
        Task copy;
        Task<HttpResponseMessage> rename;
        using (var copied = new HeldUp("big.mov"))
        {
            copy = Task.Run(() => library.CopyAsync(copied, "", CancellationToken.None));
            copied.Asked();
            rename = owner.PostAsJsonAsync("/api/files/rename", new { path = "old.txt", name = "new.txt" });
            Assert.NotSame(rename, await Task.WhenAny(rename, Task.Delay(300)));

            Assert.Equal(["a.txt", "old.txt"], await FavoritesAsync(owner).WaitAsync(TimeSpan.FromSeconds(10)));
            (await StarAsync(owner, "b.txt").WaitAsync(TimeSpan.FromSeconds(10))).EnsureSuccessStatusCode();
        }
        await copy;
        (await rename).EnsureSuccessStatusCode();
        Assert.Equal(["a.txt", "b.txt", "new.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task One_that_cannot_be_read_does_not_hide_the_others()
    {
        if (OperatingSystem.IsWindows()) return;
        var (owner, root) = await StartAsync("Shut/a.txt", "b.txt");
        foreach (var path in new[] { "Shut/a.txt", "b.txt" }) (await StarAsync(owner, path)).EnsureSuccessStatusCode();
        var shut = Path.Combine(root, "Shut");
        File.SetUnixFileMode(shut, UnixFileMode.None);
        try
        {
            // Nothing is shut to an administrator.
            if (Environment.IsPrivilegedProcess) return;
            Assert.Equal(["b.txt"], await FavoritesAsync(owner));
        }
        finally { File.SetUnixFileMode(shut, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.Equal(["Shut/a.txt", "b.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task A_drive_that_is_not_connected_is_said_to_be_rather_than_having_no_favorites()
    {
        var (owner, _) = await StartAsync("a.txt");
        (await StarAsync(owner, "a.txt")).EnsureSuccessStatusCode();
        Directory.Move(_host, _host + " away");
        Assert.False((await owner.GetAsync("/api/files/favorites")).IsSuccessStatusCode);
        Directory.Move(_host + " away", _host);
        Assert.Equal(["a.txt"], await FavoritesAsync(owner));
    }

    [Fact]
    public async Task A_note_file_that_Notes_moves_is_still_one_until_it_is_deleted()
    {
        var (owner, _) = await StartAsync();
        var note = (await PostAsync(owner, "/api/notes", new { notebook = (string?)null, content = "<h1>Lisbon</h1><p>March</p>", sitting = "s1", number = 1 }))
            .GetProperty("path").GetString()!;
        (await StarAsync(owner, note)).EnsureSuccessStatusCode();
        var notebook = (await PostAsync(owner, "/api/notes/notebooks", new { name = "Travel" })).GetProperty("path").GetString()!;
        var moved = (await PostAsync(owner, $"/api/notes/move?path={Uri.EscapeDataString(note)}", new { notebook })).GetProperty("path").GetString()!;
        Assert.NotEqual(note, moved);
        Assert.Equal([moved], await FavoritesAsync(owner));

        // So is one in a notebook that's renamed.
        (await owner.PatchAsJsonAsync($"/api/notes/notebooks?path={Uri.EscapeDataString(notebook)}", new { name = "Trips" })).EnsureSuccessStatusCode();
        var renamed = Assert.Single(await FavoritesAsync(owner));
        Assert.Equal(moved.Replace("/Travel/", "/Trips/", StringComparison.Ordinal), renamed);
        moved = renamed;

        (await owner.DeleteAsync($"/api/notes?path={Uri.EscapeDataString(moved)}")).EnsureSuccessStatusCode();
        Assert.Empty(await FavoritesAsync(owner));
    }

    public void Dispose()
    {
        _app.Dispose();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
