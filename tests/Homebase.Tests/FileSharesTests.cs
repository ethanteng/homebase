using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Sharing;
using Homebase.Core.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Files and folders shared with other people here from My files (docs/technical.md, Sharing with people here): that each can
/// do what they were given of them and no more, that nothing says where they are in their owner's files nor leads anywhere
/// else there, and that nobody loses anything because somebody else moved or deleted it.
/// </summary>
public sealed class FileSharesTests : IAsyncLifetime
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private TestHost _host = null!;
    private HttpClient _sam = null!;
    private HttpClient _priya = null!;
    private HttpClient _theo = null!;

    public async Task InitializeAsync()
    {
        _host = new TestHost(Path.Combine(_temporary, "config"));
        _sam = await _host.SignUpAsync("sam");
        await TestHost.SetHostRootAsync(_sam, Directory.CreateDirectory(Path.Combine(_temporary, "files")).FullName);
        _priya = await _host.AddUserAsync(_sam, "priya");
        _theo = await _host.AddUserAsync(_sam, "theo");
        // Priya's: a folder she shares, among what she doesn't.
        Put("priya", "Home/Family photos/Maine/Boat.jpg", "boat");
        Put("priya", "Home/Family photos/Porch.jpg", "porch");
        Put("priya", "Home/Family photos/List.txt", "one, two");
        Put("priya", "Home/Diary.txt", "secret");
        Put("priya", "Home/Family photos 2/Other.txt", "not this one");
        Put("sam", "Papers/Lease.pdf", "lease");
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Id(string name) => _host.Services.GetRequiredService<UserStore>().List().Single(user => user.Username == name).Id;
    private string Root(string name) => _host.Services.GetRequiredService<UserWorkspaces>().For(Id(name)).Root;
    private string On(string name, string path) => Path.Combine(Root(name), path);
    private bool Has(string name, string path) => File.Exists(On(name, path)) || Directory.Exists(On(name, path));

    private void Put(string name, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(On(name, path))!);
        File.WriteAllText(On(name, path), text);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Query(string? path) => Uri.EscapeDataString(path ?? "");
    private static string Text(JsonElement one, string name) => one.GetProperty(name).GetString()!;

    private Task<HttpResponseMessage> ShareAsync(HttpClient client, string with, string? access, params string[] paths) =>
        client.PutAsJsonAsync("/api/files/people", new { paths, person = Id(with), access });

    private static async Task<JsonElement[]> Shared(HttpClient client) =>
        (await Read(await client.GetAsync("/api/files/shared"))).GetProperty("entries").EnumerateArray().ToArray();

    /// <summary>Priya shares her folder with Sam, who's told what it's known by.</summary>
    private async Task<string> FamilyPhotos(string access, HttpClient? client = null, string person = "sam")
    {
        await Read(await ShareAsync(_priya, person, access, "Home/Family photos"));
        return Text((await Shared(client ?? _sam)).Single(one => Text(one, "name") == "Family photos"), "path");
    }

    private static async Task<JsonElement> Open(HttpClient client, string path) => await Read(await client.GetAsync($"/api/files?path={Query(path)}"));
    private static string[] Names(JsonElement listing) => listing.GetProperty("entries").EnumerateArray().Select(entry => Text(entry, "name")).ToArray();

    private static Task<HttpResponseMessage> Do(HttpClient client, string what, object request) => client.PostAsJsonAsync($"/api/files/{what}", request);

    private static async Task<string[]> Trash(HttpClient client) =>
        (await Read(await client.GetAsync("/api/bin"))).GetProperty("entries").EnumerateArray().Select(item => Text(item, "name")).Order().ToArray();

    private static async Task Refused(HttpStatusCode status, Task<HttpResponseMessage> asking, string? says = null)
    {
        var response = await asking;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        if (says is not null) Assert.Contains(says, JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task What_somebody_shares_is_listed_by_itself_and_says_whose_it_is_and_not_where()
    {
        Assert.Empty(await Shared(_sam));
        var people = (await Read(await Do(_priya, "people", new { paths = new[] { "Home/Family photos" } }))).GetProperty("people").EnumerateArray().ToArray();
        Assert.Equal(["sam", "theo"], people.Select(one => Text(one, "name")).ToArray());
        Assert.All(people, one => Assert.Equal(JsonValueKind.Null, one.GetProperty("access").ValueKind));

        people = (await Read(await ShareAsync(_priya, "sam", "edit", "Home/Family photos"))).GetProperty("people").EnumerateArray().ToArray();
        Assert.Equal("edit", Text(people[0], "access"));
        Assert.Equal(JsonValueKind.Null, people[1].GetProperty("access").ValueKind);

        var folder = Assert.Single(await Shared(_sam));
        Assert.Equal(("Family photos", "priya", "edit", true, true, true), (Text(folder, "name"), Text(folder.GetProperty("owner"), "name"),
            Text(folder, "access"), folder.GetProperty("isDirectory").GetBoolean(), folder.GetProperty("isNew").GetBoolean(), folder.GetProperty("leaves").GetBoolean()));
        var address = Text(folder, "path");
        Assert.Matches("^\\.shared/[0-9a-f]{32}/Family photos$", address);
        Assert.DoesNotContain("Home", await _sam.GetStringAsync("/api/files/shared"));
        Assert.Empty(await Shared(_theo));
        Assert.DoesNotContain("Family", await _sam.GetStringAsync("/api/files"));

        // What's in it, all the way down, by the same address.
        var listing = await Open(_sam, address);
        Assert.Equal(["Maine", "List.txt", "Porch.jpg"], Names(listing));
        Assert.Equal((address, "priya", "edit"), (Text(listing, "path"), Text(listing.GetProperty("owner"), "name"), Text(listing, "access")));
        var maine = listing.GetProperty("entries").EnumerateArray().First();
        Assert.Equal(($"{address}/Maine", false, false), (Text(maine, "path"), maine.GetProperty("leaves").GetBoolean(), maine.GetProperty("isNew").GetBoolean()));
        Assert.Equal([$"{address}/Maine/Boat.jpg"], (await Open(_sam, $"{address}/Maine")).GetProperty("entries").EnumerateArray().Select(one => Text(one, "path")).ToArray());
        Assert.Equal(3, (await Read(await _sam.GetAsync($"/api/files/size?path={Query(address)}"))).GetProperty("files").GetInt32());
        var found = await Read(await _sam.GetAsync($"/api/files/search?path={Query(address)}&q=boat"));
        Assert.Equal([$"{address}/Maine/Boat.jpg"], found.GetProperty("entries").EnumerateArray().Select(one => Text(one, "path")).ToArray());
        Assert.DoesNotContain("Home", found.ToString());

        // Its owner sees who has it, on the folder and not on what's beside it.
        var own = (await Open(_priya, "Home")).GetProperty("entries").EnumerateArray().ToDictionary(one => Text(one, "name"));
        Assert.Equal(["sam"], own["Family photos"].GetProperty("people").EnumerateArray().Select(one => one.GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, own["Family photos 2"].GetProperty("people").ValueKind);
        // And, before she deletes the folder it's in, that something there is shared.
        var links = await Read(await _priya.GetAsync("/api/shares"));
        Assert.Equal(["Home/Family photos"], links.GetProperty("withPeople").EnumerateArray().Select(one => one.GetString()!).ToArray());

        // Stopped, it's gone, and so is its address.
        await Read(await ShareAsync(_priya, "sam", null, "Home/Family photos"));
        Assert.Empty(await Shared(_sam));
        await Refused(HttpStatusCode.NotFound, _sam.GetAsync($"/api/files?path={Query(address)}"), "isn’t shared with you any more");
    }

    [Fact]
    public async Task An_address_leads_nowhere_but_into_what_was_shared()
    {
        var address = await FamilyPhotos("edit");
        var share = string.Join('/', address.Split('/').Take(2));
        foreach (var path in new[] { $"{address}/..", $"{address}/../Diary.txt", $"{share}/../..", $"{address}/.homebase", $"{address}/Maine/../../Diary.txt", $"{address}/Maine\\..\\..\\Diary.txt" })
        {
            foreach (var asked in new[] { "/api/files", "/api/files/file", "/api/files/download", "/api/files/size", "/api/files/page", "/api/files/comments" })
                Assert.False((await _sam.GetAsync($"{asked}?path={Query(path)}")).IsSuccessStatusCode, $"{asked} {path}");
            Assert.False((await Do(_sam, "delete", new { paths = new[] { path } })).IsSuccessStatusCode, path);
            Assert.False((await Do(_sam, "copy", new { paths = new[] { path }, destination = "" })).IsSuccessStatusCode, path);
            Assert.False((await Do(_sam, "copy", new { paths = new[] { "Papers/Lease.pdf" }, destination = path })).IsSuccessStatusCode, path);
        }
        Assert.True(Has("priya", "Home/Diary.txt"));
        Assert.False(Has("priya", "Home/Lease.pdf"));

        // Nobody else can use it, nor guess at one, and the top of them all isn't a folder.
        await Refused(HttpStatusCode.NotFound, _theo.GetAsync($"/api/files?path={Query(address)}"));
        await Refused(HttpStatusCode.NotFound, _sam.GetAsync($"/api/files?path={Query(".shared/nothing/Family photos")}"));
        Assert.False((await _sam.GetAsync("/api/files?path=.shared")).IsSuccessStatusCode);
        Assert.False((await _sam.GetAsync("/api/files?path=.shared/")).IsSuccessStatusCode);

        // A link put there by some other program leads nowhere either.
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(On("priya", "Home/Family photos/Sneak"), On("priya", "Home"));
            Assert.False((await _sam.GetAsync($"/api/files?path={Query($"{address}/Sneak")}")).IsSuccessStatusCode);
            Assert.False((await _sam.GetAsync($"/api/files/download?path={Query($"{address}/Sneak/Diary.txt")}")).IsSuccessStatusCode);
        }

        // What it's called is only there to be read: the folder's own new name is said from then on.
        await Read(await Do(_priya, "rename", new { path = "Home/Family photos", name = "Photos" }));
        Assert.Equal($"{share}/Photos", Text(await Open(_sam, address), "path"));
        Assert.Equal("Photos", Text(Assert.Single(await Shared(_sam)), "name"));
    }

    [Theory]
    [InlineData("view")]
    [InlineData("comment")]
    public async Task Somebody_who_isnt_an_editor_looks_and_takes_nothing(string access)
    {
        var address = await FamilyPhotos(access);
        var porch = $"{address}/Porch.jpg";
        Assert.True((await _sam.GetAsync($"/api/files/file?path={Query(porch)}")).IsSuccessStatusCode);
        await Refused(HttpStatusCode.Forbidden, _sam.GetAsync($"/api/files/download?path={Query(porch)}"), "Only editors can download");
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "copy", new { paths = new[] { porch }, destination = "Papers" }), "priya shared this only to look at");
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "move", new { paths = new[] { porch }, destination = "Papers" }));
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "copy", new { paths = new[] { "Papers/Lease.pdf" }, destination = address }));
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "move", new { paths = new[] { "Papers/Lease.pdf" }, destination = address }));
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "delete", new { paths = new[] { porch } }));
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "rename", new { path = porch, name = "Mine.jpg" }));
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "folder", new { path = address, name = "Mine" }));
        await Refused(HttpStatusCode.Forbidden, _sam.PostAsJsonAsync("/api/uploads", new { destination = address, bytes = 3 }));
        await Refused(HttpStatusCode.Forbidden, _sam.PostAsJsonAsync("/api/uploads/compare", new { destination = address, files = Array.Empty<object>() }));
        Assert.True(Has("priya", "Home/Family photos/Porch.jpg"));
        Assert.True(Has("sam", "Papers/Lease.pdf"));

        // Sharing it on is never anybody's but its owner's.
        Assert.False((await ShareAsync(_sam, "theo", "view", address)).IsSuccessStatusCode);
        Assert.False((await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { address }, access = "view" })).IsSuccessStatusCode);

        var comments = $"/api/files/comments?path={Query(porch)}";
        if (access == "view") await Refused(HttpStatusCode.Forbidden, _sam.GetAsync(comments), "hasn’t shared this for comments");
        else
        {
            await Read(await _priya.PostAsJsonAsync($"/api/files/comments?path={Query("Home/Family photos/Porch.jpg")}", new { body = "Remember this?" }));
            var said = await Read(await _sam.PostAsJsonAsync(comments, new { body = "Of course" }));
            Assert.Equal(("sam", true, false, true), (Text(said, "author"), said.GetProperty("mine").GetBoolean(),
                said.GetProperty("byOwner").GetBoolean(), said.GetProperty("byPerson").GetBoolean()));
            var read = (await Read(await _sam.GetAsync(comments))).GetProperty("comments").EnumerateArray().ToArray();
            Assert.Equal([false, true], read.Select(one => one.GetProperty("mine").GetBoolean()).ToArray());
            // Hers isn't his to delete, and his is hers to.
            Assert.False((await _sam.DeleteAsync($"/api/files/comments/{Text(read[0], "id")}?path={Query(porch)}")).IsSuccessStatusCode);
            var hers = await Read(await _priya.GetAsync($"/api/files/comments?path={Query("Home/Family photos/Porch.jpg")}"));
            Assert.True(hers.GetProperty("commenting").GetBoolean());
            await Read(await _priya.DeleteAsync($"/api/files/comments/{Text(read[1], "id")}?path={Query("Home/Family photos/Porch.jpg")}"));
        }
    }

    [Fact]
    public async Task An_editor_does_what_they_like_in_the_folder_but_not_to_it()
    {
        var address = await FamilyPhotos("edit");
        Assert.Equal("porch", await _sam.GetStringAsync($"/api/files/download?path={Query($"{address}/Porch.jpg")}"));

        Assert.Equal($"{address}/Snow", Text(await Read(await Do(_sam, "folder", new { path = address, name = "Snow" })), "path"));
        var renamed = await Read(await Do(_sam, "rename", new { path = $"{address}/Porch.jpg", name = "Front porch.jpg" }));
        Assert.Equal(($"{address}/Porch.jpg", $"{address}/Front porch.jpg"), (Text(renamed, "from"), Text(renamed, "to")));
        var moved = await Read(await Do(_sam, "move", new { paths = new[] { $"{address}/Front porch.jpg" }, destination = $"{address}/Snow" }));
        Assert.Equal($"{address}/Snow/Front porch.jpg", Text(moved.GetProperty("items")[0], "to"));
        Assert.True(Has("priya", "Home/Family photos/Snow/Front porch.jpg"));
        // Only moved, so there's nothing of it in Trash.
        Assert.Empty(await Trash(_priya));

        // Deleted, it's in the Trash of whoever's it is, who can have it back.
        Assert.Equal(1, (await Read(await Do(_sam, "delete", new { paths = new[] { $"{address}/Snow" } }))).GetProperty("deleted").GetInt32());
        Assert.Equal(["Snow"], await Trash(_priya));
        Assert.Empty(await Trash(_sam));
        var id = Text((await Read(await _priya.GetAsync("/api/bin"))).GetProperty("entries")[0], "id");
        await Read(await _priya.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { id } }));
        Assert.True(Has("priya", "Home/Family photos/Snow/Front porch.jpg"));

        // The folder itself is hers.
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "rename", new { path = address, name = "Mine" }), "“Family photos” is priya’s, so only they can rename it.");
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "move", new { paths = new[] { address }, destination = "Papers" }), "only they can move it");
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "delete", new { paths = new[] { address } }), "only they can delete it");
        // With something he could delete, neither goes.
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "delete", new { paths = new[] { $"{address}/List.txt", address } }));
        Assert.True(Has("priya", "Home/Family photos/List.txt"));
    }

    [Fact]
    public async Task Between_two_peoples_files_a_copy_is_made_and_whoever_had_it_keeps_theirs_in_trash()
    {
        var address = await FamilyPhotos("edit");
        // Copied out, and in.
        var copied = await Read(await Do(_sam, "copy", new { paths = new[] { $"{address}/Maine", "Papers/Lease.pdf" }, destination = "" }));
        Assert.Equal([$"{address}/Maine→Maine", "Papers/Lease.pdf→Lease.pdf"],
            copied.GetProperty("items").EnumerateArray().Select(one => $"{Text(one, "from")}→{Text(one, "to")}").ToArray());
        Assert.True(Has("sam", "Maine/Boat.jpg"));
        Assert.True(Has("priya", "Home/Family photos/Maine/Boat.jpg"));
        // A whole shared folder can be copied, being only read.
        await Read(await Do(_sam, "copy", new { paths = new[] { address }, destination = "Papers" }));
        Assert.True(Has("sam", "Papers/Family photos/Porch.jpg"));

        // Moved in, it's hers, and his original is in his own Trash.
        var moved = await Read(await Do(_sam, "move", new { paths = new[] { "Papers/Lease.pdf" }, destination = $"{address}/Maine" }));
        Assert.Equal($"{address}/Maine/Lease.pdf", Text(moved.GetProperty("items")[0], "to"));
        Assert.True(Has("priya", "Home/Family photos/Maine/Lease.pdf"));
        Assert.False(Has("sam", "Papers/Lease.pdf"));
        Assert.Equal(["Lease.pdf"], await Trash(_sam));
        Assert.Empty(await Trash(_priya));

        // Moved out, it's his, and she still has it in hers.
        await Read(await Do(_sam, "move", new { paths = new[] { $"{address}/List.txt" }, destination = "Papers" }));
        Assert.Equal("one, two", File.ReadAllText(On("sam", "Papers/List.txt")));
        Assert.False(Has("priya", "Home/Family photos/List.txt"));
        Assert.Equal(["List.txt"], await Trash(_priya));

        // From one person's to another's, and a name that's taken is kept.
        Put("theo", "Band/Maine/Set list.txt", "songs");
        await Read(await ShareAsync(_theo, "sam", "edit", "Band"));
        var band = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Band"), "path");
        moved = await Read(await Do(_sam, "move", new { paths = new[] { $"{address}/Maine" }, destination = band }));
        Assert.Equal($"{band}/Maine 2", Text((await Open(_sam, band)).GetProperty("entries").EnumerateArray().Last(), "path").Replace(" copy", " 2"));
        Assert.Equal("songs", File.ReadAllText(On("theo", "Band/Maine/Set list.txt")));
        Assert.DoesNotContain(Id("theo"), moved.ToString());
    }

    [Fact]
    public async Task What_syncs_with_its_owners_computers_stays_where_it_is()
    {
        var address = await FamilyPhotos("edit");
        var ownership = _host.Services.GetRequiredService<SyncOwnership>();
        ownership.ClaimFolder(Id("priya"), "hers", "Home/Family photos/Maine");
        ownership.ClaimFolder(Id("sam"), "his", "Papers");
        await Refused(HttpStatusCode.Conflict, Do(_sam, "move", new { paths = new[] { $"{address}/Maine" }, destination = "" }), "syncs with priya’s computers");
        await Refused(HttpStatusCode.Conflict, Do(_sam, "delete", new { paths = new[] { $"{address}/Maine" } }), "only they can delete it");
        await Refused(HttpStatusCode.Conflict, Do(_sam, "rename", new { path = $"{address}/Maine", name = "Sea" }));
        await Refused(HttpStatusCode.Conflict, Do(_sam, "move", new { paths = new[] { "Papers" }, destination = address }), "Copy it there instead");
        Assert.True(Has("priya", "Home/Family photos/Maine/Boat.jpg"));
        Assert.False(Has("priya", "Home/Family photos/Papers"));
        // What's in one is anybody's to change who may change the rest.
        await Read(await Do(_sam, "delete", new { paths = new[] { $"{address}/Maine/Boat.jpg" } }));
    }

    [Fact]
    public async Task While_files_are_still_arriving_its_left_alone_without_saying_where_theyre_going()
    {
        var address = await FamilyPhotos("edit");
        var library = _host.Services.GetRequiredService<UserWorkspaces>().For(Id("priya")).Library;
        await library.BeginImportAsync("Home", CancellationToken.None);
        try
        {
            foreach (var asking in new Func<Task<HttpResponseMessage>>[]
            {
                () => Do(_sam, "delete", new { paths = new[] { $"{address}/List.txt" } }),
                () => Do(_sam, "rename", new { path = $"{address}/List.txt", name = "Mine.txt" }),
                () => Do(_sam, "folder", new { path = address, name = "Mine" }),
                () => Do(_sam, "copy", new { paths = new[] { "Papers/Lease.pdf" }, destination = address }),
                () => Do(_sam, "move", new { paths = new[] { $"{address}/List.txt" }, destination = "Papers" }),
                () => _sam.PostAsJsonAsync("/api/uploads", new { destination = address, bytes = 1 })
            })
            {
                var response = await asking();
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var said = await response.Content.ReadAsStringAsync();
                Assert.Contains("still bringing files into one of these folders", said);
                Assert.DoesNotContain("Home", said);
            }
        }
        finally { library.EndImport(); }
        await Read(await Do(_sam, "delete", new { paths = new[] { $"{address}/List.txt" } }));
    }

    private static async Task<string> Upload(HttpClient client, string destination, string name, string text, bool merge = false)
    {
        var id = Text(await Read(await client.PostAsJsonAsync("/api/uploads", new { destination, bytes = text.Length, merge })), "id");
        await Read(await client.PutAsync($"/api/uploads/{id}?path={Query(name)}", new ByteArrayContent(Encoding.UTF8.GetBytes(text))));
        return id;
    }

    [Fact]
    public async Task An_editor_adds_files_which_are_the_folders_owners_once_theyre_there()
    {
        var address = await FamilyPhotos("edit");
        var id = await Upload(_sam, address, "Snow.jpg", "snow");
        // Until then it's his, to carry on with or throw away, and nobody else knows of it.
        var waiting = Assert.Single((await Read(await _sam.GetAsync("/api/uploads"))).EnumerateArray().ToArray());
        Assert.Equal(address, Text(waiting, "destination"));
        Assert.Empty((await Read(await _priya.GetAsync("/api/uploads"))).EnumerateArray());
        Assert.False((await _priya.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "" })).IsSuccessStatusCode);

        var finished = await Read(await _sam.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = address }));
        Assert.Equal(("Snow.jpg", $"{address}/Snow.jpg"), (Text(finished.GetProperty("items")[0], "from"), Text(finished.GetProperty("items")[0], "to")));
        Assert.Equal("snow", File.ReadAllText(On("priya", "Home/Family photos/Snow.jpg")));
        Assert.Empty((await Read(await _sam.GetAsync("/api/uploads"))).EnumerateArray());

        // Added again: what's there already is said, and what it takes the place of goes to her Trash.
        File.SetLastWriteTimeUtc(On("priya", "Home/Family photos/Snow.jpg"), DateTime.UtcNow.AddDays(-2));
        var compared = await Read(await _sam.PostAsJsonAsync("/api/uploads/compare", new
            { destination = address, files = new[] { new { path = "Snow.jpg", bytes = 9, modified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() } } }));
        Assert.Equal("Snow.jpg", compared.GetProperty("changed")[0].GetString());
        id = await Upload(_sam, address, "Snow.jpg", "more snow", merge: true);
        Assert.Equal(1, (await Read(await _sam.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = address, merge = true }))).GetProperty("replaced").GetInt32());
        Assert.Equal("more snow", File.ReadAllText(On("priya", "Home/Family photos/Snow.jpg")));
        Assert.Equal(["Snow.jpg"], await Trash(_priya));

        // Not shared any more by the time it's all here, it goes nowhere, and is still his.
        id = await Upload(_sam, address, "Late.jpg", "late");
        await Read(await ShareAsync(_priya, "sam", "view", "Home/Family photos"));
        await Refused(HttpStatusCode.Forbidden, _sam.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = address }));
        Assert.False(Has("priya", "Home/Family photos/Late.jpg"));
        await Read(await _sam.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "Papers" }));
        Assert.True(Has("sam", "Papers/Late.jpg"));
    }

    [Fact]
    public async Task Two_people_adding_to_each_others_folders_at_once_both_do()
    {
        var hers = await FamilyPhotos("edit");
        await Read(await ShareAsync(_sam, "priya", "edit", "Papers"));
        var his = Text(Assert.Single(await Shared(_priya)), "path");
        for (var round = 0; round < 8; round++)
        {
            var ids = await Task.WhenAll(Upload(_sam, hers, $"From sam {round}.txt", "s"), Upload(_priya, his, $"From priya {round}.txt", "p"));
            var both = Task.WhenAll(_sam.PostAsJsonAsync($"/api/uploads/{ids[0]}/finish", new { destination = hers }),
                _priya.PostAsJsonAsync($"/api/uploads/{ids[1]}/finish", new { destination = his }),
                Do(_sam, "folder", new { path = "", name = $"Own {round}" }), Do(_priya, "folder", new { path = "", name = $"Own {round}" }));
            foreach (var response in await both.WaitAsync(TimeSpan.FromSeconds(30))) await Read(response);
        }
        Assert.Equal(8, Directory.GetFiles(On("priya", "Home/Family photos"), "From sam*").Length);
        Assert.Equal(8, Directory.GetFiles(On("sam", "Papers"), "From priya*").Length);
    }

    [Fact]
    public async Task What_anybody_can_do_is_the_most_that_any_of_whats_shared_lets_them()
    {
        var address = await FamilyPhotos("view");
        await Read(await ShareAsync(_priya, "sam", "edit", "Home/Family photos/Maine"));
        var maine = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Maine"), "path");
        // Reached either way, it can be changed, and what's beside it can't.
        Assert.Equal("edit", Text((await Open(_sam, address)).GetProperty("entries")[0], "access"));
        Assert.Equal("view", Text((await Open(_sam, address)).GetProperty("entries")[1], "access"));
        Assert.Equal("boat", await _sam.GetStringAsync($"/api/files/download?path={Query($"{address}/Maine/Boat.jpg")}"));
        await Refused(HttpStatusCode.Forbidden, _sam.GetAsync($"/api/files/download?path={Query($"{address}/Porch.jpg")}"));
        await Read(await Do(_sam, "folder", new { path = maine, name = "More" }));

        var people = await Read(await Do(_priya, "people", new { paths = new[] { "Home/Family photos/Maine" } }));
        var sam = people.GetProperty("people")[0];
        Assert.Equal(("edit", "view"), (Text(sam, "access"), Text(sam, "folder")));
    }

    [Fact]
    public async Task Whats_shared_to_change_in_a_folder_thats_only_to_look_at_stays_where_it_is_however_its_reached()
    {
        var address = await FamilyPhotos("view");
        await Read(await ShareAsync(_priya, "sam", "edit", "Home/Family photos/Maine", "Home/Family photos/List.txt"));
        var maine = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Maine"), "path");
        foreach (var path in new[] { maine, $"{address}/Maine", $"{address}/List.txt" })
        {
            await Refused(HttpStatusCode.Forbidden, Do(_sam, "delete", new { paths = new[] { path } }), "only they can delete it");
            await Refused(HttpStatusCode.Forbidden, Do(_sam, "rename", new { path, name = "Mine" }), "only they can rename it");
            await Refused(HttpStatusCode.Forbidden, Do(_sam, "move", new { paths = new[] { path }, destination = "Papers" }), "only they can move it");
        }
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "move", new { paths = new[] { $"{address}/List.txt" }, destination = maine }));
        Assert.True(Has("priya", "Home/Family photos/Maine/Boat.jpg") && Has("priya", "Home/Family photos/List.txt"));
        Assert.Empty(await Trash(_priya));
        // It says so, for an app not to offer it, of those and not of what's in the folder they can change.
        Assert.All((await Open(_sam, address)).GetProperty("entries").EnumerateArray(), one => Assert.True(one.GetProperty("stays").GetBoolean()));
        Assert.False((await Open(_sam, $"{address}/Maine")).GetProperty("entries")[0].GetProperty("stays").GetBoolean());
        await Read(await Do(_sam, "rename", new { path = $"{address}/Maine/Boat.jpg", name = "Ferry.jpg" }));
        Assert.True(Has("priya", "Home/Family photos/Maine/Ferry.jpg"));

        // With the folder theirs to change too, it's one more thing in there.
        await FamilyPhotos("edit");
        Assert.False((await Open(_sam, address)).GetProperty("entries")[0].GetProperty("stays").GetBoolean());
        await Read(await Do(_sam, "delete", new { paths = new[] { $"{address}/Maine" } }));
        Assert.Equal(["Maine"], await Trash(_priya));
    }

    [Fact]
    public async Task A_page_to_change_gives_only_its_own_files_to_download_from_a_folder_to_look_at()
    {
        Put("priya", "Home/Family photos/Trip.html", "<h1>Trip</h1><p><a href=\"Porch.jpg\">Porch</a> <img src=\"Trip%20files/Map.jpg\"></p>");
        Put("priya", "Home/Family photos/Trip files/Map.jpg", "map");
        var address = await FamilyPhotos("view");
        await Read(await ShareAsync(_priya, "sam", "edit", "Home/Family photos/Trip.html"));
        var alone = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Trip.html"), "path");
        foreach (var page in new[] { alone, $"{address}/Trip.html" })
        {
            Task<HttpResponseMessage> Named(string src, string more = "") => _sam.GetAsync($"/api/files/page-file?page={Query(page)}&src={Query(src)}{more}");
            Assert.True((await Named("Porch.jpg")).IsSuccessStatusCode);
            await Refused(HttpStatusCode.Forbidden, Named("Porch.jpg", "&download=true"), "Only editors can download");
            await Refused(HttpStatusCode.Forbidden, Named("Maine/Boat.jpg", "&download=true"), "Only editors can download");
            Assert.Equal("map", await (await Named("Trip%20files/Map.jpg", "&download=true")).Content.ReadAsStringAsync());
        }
        // What's theirs to download anyway is from a page too.
        await Read(await ShareAsync(_priya, "sam", "edit", "Home/Family photos/Porch.jpg"));
        Assert.Equal("porch", await _sam.GetStringAsync($"/api/files/page-file?page={Query(alone)}&src=Porch.jpg&download=true"));
    }

    [Fact]
    public async Task Several_things_are_shared_together_and_said_to_differ_when_they_do()
    {
        string[] both = ["Home/Family photos", "Home/Diary.txt"];
        await Read(await ShareAsync(_priya, "sam", "edit", both[0]));
        async Task<JsonElement> Sam() => (await Read(await Do(_priya, "people", new { paths = both }))).GetProperty("people")[0];
        var sam = await Sam();
        Assert.Equal((true, JsonValueKind.Null), (sam.GetProperty("mixed").GetBoolean(), sam.GetProperty("access").ValueKind));
        await Read(await ShareAsync(_priya, "sam", "view", both));
        sam = await Sam();
        Assert.Equal((false, "view"), (sam.GetProperty("mixed").GetBoolean(), Text(sam, "access")));
        Assert.Equal(["Diary.txt", "Family photos"], (await Shared(_sam)).Select(one => Text(one, "name")).Order().ToArray());
        // A file by itself is opened, and not looked in.
        var diary = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Diary.txt"), "path");
        Assert.EndsWith("/Diary.txt", diary);
        Assert.True((await _sam.GetAsync($"/api/files/file?path={Query(diary)}")).IsSuccessStatusCode);
        Assert.False((await _sam.GetAsync($"/api/files/file?path={Query(diary + "/../Family photos/Porch.jpg")}")).IsSuccessStatusCode);
        await Read(await ShareAsync(_priya, "sam", null, both));
        Assert.Empty(await Shared(_sam));

        await Refused(HttpStatusCode.NotFound, _priya.PutAsJsonAsync("/api/files/people", new { paths = both, person = Id("priya"), access = "view" }));
        await Refused(HttpStatusCode.NotFound, _priya.PutAsJsonAsync("/api/files/people", new { paths = both, person = "nobody", access = "view" }));
        await Refused(HttpStatusCode.NotFound, ShareAsync(_priya, "sam", "view", "Home/Nothing"));
        Assert.False((await ShareAsync(_priya, "sam", "view", "")).IsSuccessStatusCode);
    }

    private async Task<string> Note(string title, string? notebook = null) =>
        Text(await Read(await _priya.PostAsJsonAsync("/api/notes", new { notebook, content = $"<h1>{title}</h1>" })), "path");

    private async Task<string> Travel() => Text(await Read(await _priya.PostAsJsonAsync("/api/notes/notebooks", new { name = "Travel" })), "path");

    private static async Task<(int Notes, int Files, int Number)> New(HttpClient client)
    {
        var now = await Read(await client.GetAsync("/api/notes/shared/new"));
        var badge = await Read(await client.GetAsync("/api/badge?files=true"));
        Assert.Equal(now.GetProperty("files").GetInt32(), badge.GetProperty("files").GetInt32());
        return (now.GetProperty("notes").GetInt32(), now.GetProperty("files").GetInt32(), badge.GetProperty("count").GetInt32());
    }

    private static async Task<string[]> NotesOf(HttpClient client) => (await Read(await client.GetAsync("/api/notes?people=true&shared=true")))
        .GetProperty("notes").EnumerateArray().Select(one => Text(one, "title")).Order().ToArray();

    [Fact]
    public async Task Notes_shared_from_my_files_are_there_and_in_notes_as_one_thing()
    {
        var book = await Travel();
        await Note("Lisbon", book);
        await Note("Porto", book);
        var alone = await Note("Gifts");
        Put("priya", $"{book}/Ticket.txt", "seat 4");
        // A phone that's told of something has what's shared in its number.
        await Read(await _sam.PutAsJsonAsync("/api/reminders/device", new { token = new string('a', 64), sandbox = true }));

        await Read(await ShareAsync(_priya, "sam", "edit", book));
        var folder = Assert.Single(await Shared(_sam));
        Assert.Equal(("Travel", "edit", true, true), (Text(folder, "name"), Text(folder, "access"), folder.GetProperty("isNew").GetBoolean(), folder.GetProperty("leaves").GetBoolean()));
        Assert.Equal(["Lisbon", "Porto"], await NotesOf(_sam));
        Assert.Equal((1, 1, 1), await New(_sam));
        // All that's in it, and what isn't a note too.
        var address = Text(folder, "path");
        Assert.Equal(["Lisbon.html", "Porto.html", "Ticket.txt"], Names(await Open(_sam, address)));
        Assert.Equal("seat 4", await _sam.GetStringAsync($"/api/files/download?path={Query($"{address}/Ticket.txt")}"));
        // Looked at in one, it's not new in the other.
        await Read(await _sam.PostAsync($"/api/files/shared/seen?path={Query(address)}", null));
        Assert.Equal((0, 0, 0), await New(_sam));

        // It's a folder like any that's shared, to an editor, and the notebook itself stays its owner's.
        await Refused(HttpStatusCode.Forbidden, Do(_sam, "delete", new { paths = new[] { address } }), "only they can delete it");
        await Upload(_sam, address, "Menu.txt", "soup");
        await Read(await Do(_sam, "delete", new { paths = new[] { $"{address}/Lisbon.html" } }));
        Assert.Equal(["Lisbon.html"], await Trash(_priya));
        Assert.False(Has("priya", $"{book}/Lisbon.html"));

        // Both places say who has it and change the same thing.
        Assert.Equal("edit", Text((await Read(await _priya.GetAsync($"/api/notes/people?path={Query(book)}"))).GetProperty("people")[0], "access"));
        await Read(await _priya.PutAsJsonAsync($"/api/notes/people?path={Query(book)}", new { person = Id("sam"), access = "view" }));
        Assert.Equal("view", Text(Assert.Single(await Shared(_sam)), "access"));
        await Refused(HttpStatusCode.Forbidden, _sam.GetAsync($"/api/files/download?path={Query($"{address}/Ticket.txt")}"));
        Assert.Equal("view", Text((await Read(await Do(_priya, "people", new { paths = new[] { $"{book}/Ticket.txt" } }))).GetProperty("people")[0], "folder"));
        var listed = (await Open(_priya, "Notes")).GetProperty("entries").EnumerateArray().Single(one => Text(one, "name") == "Travel");
        Assert.Equal(["sam"], listed.GetProperty("people").EnumerateArray().Select(one => one.GetString()!).ToArray());

        // A note by itself is the same, and off the list in one place it's off in the other.
        await Read(await ShareAsync(_priya, "sam", "edit", alone));
        var gifts = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Gifts.html"), "path");
        Assert.True((await _sam.GetAsync($"/api/files/page?path={Query(gifts)}")).IsSuccessStatusCode);
        await Read(await _sam.DeleteAsync($"/api/files/shared?path={Query(gifts)}"));
        Assert.Equal(["Porto"], await NotesOf(_sam));
        await Read(await ShareAsync(_priya, "sam", null, book));
        Assert.Empty(await Shared(_sam));
        Assert.Empty(await NotesOf(_sam));
        await Refused(HttpStatusCode.NotFound, _sam.GetAsync($"/api/files?path={Query(address)}"));
    }

    [Fact]
    public async Task What_is_shared_from_notes_is_only_there_until_its_shared_from_my_files()
    {
        var book = await Travel();
        await Note("Lisbon", book);
        await Read(await _priya.PutAsJsonAsync($"/api/notes/people?path={Query(book)}", new { person = Id("sam"), access = "edit" }));
        Assert.Equal(["Lisbon"], await NotesOf(_sam));
        Assert.Empty(await Shared(_sam));
        Assert.Equal((1, 0), ((await New(_sam)).Notes, (await New(_sam)).Files));
        // My files says so, and from there it's in both.
        Assert.Equal("edit", Text((await Read(await Do(_priya, "people", new { paths = new[] { book } }))).GetProperty("people")[0], "access"));
        await Read(await ShareAsync(_priya, "sam", "comment", book));
        Assert.Equal(("Travel", "comment"), (Text(Assert.Single(await Shared(_sam)), "name"), Text(Assert.Single(await Shared(_sam)), "access")));

        // A file there that's no note is a file, and all of Notes is a folder.
        Put("priya", $"{book}/Ticket.txt", "seat 4");
        await Read(await ShareAsync(_priya, "theo", "view", $"{book}/Ticket.txt"));
        await Read(await ShareAsync(_priya, "theo", "view", "Notes"));
        Assert.Equal(["Notes", "Ticket.txt"], (await Shared(_theo)).Select(one => Text(one, "name")).Order().ToArray());
        Assert.Empty(await NotesOf(_theo));
    }

    [Fact]
    public async Task All_of_an_apps_notes_shared_as_a_folder_stays_so_when_the_notes_straight_in_it_are_shared_too()
    {
        Put("priya", "Notion/Loose.html", "<h1>Loose</h1>");
        Put("priya", "Notion/Trip/Ticket.txt", "seat 4");
        await Read(await ShareAsync(_priya, "sam", "edit", "Notion"));
        var address = Text(Assert.Single(await Shared(_sam)), "path");
        Task<HttpResponseMessage> FromNotes(string? access) => _priya.PutAsJsonAsync("/api/notes/people?path=Notion", new { person = Id("sam"), access });
        await Read(await FromNotes("view"));
        Assert.Equal(["Loose"], await NotesOf(_sam));
        // One is the folder with all that's in it, and the other isn't, so each is as it was shared and is stopped by itself.
        var folder = Assert.Single(await Shared(_sam));
        Assert.Equal((address, "edit"), (Text(folder, "path"), Text(folder, "access")));
        Assert.Equal("seat 4", await _sam.GetStringAsync($"/api/files/download?path={Query($"{address}/Trip/Ticket.txt")}"));
        await Read(await FromNotes(null));
        Assert.Equal(address, Text(Assert.Single(await Shared(_sam)), "path"));
        await Read(await FromNotes("view"));
        await Read(await ShareAsync(_priya, "sam", null, "Notion"));
        Assert.Empty(await Shared(_sam));
        Assert.Equal(["Loose"], await NotesOf(_sam));
    }

    [Theory]
    [InlineData("Home", "Home/Trip")]
    [InlineData("", "Trip")]
    public async Task A_folder_that_becomes_a_notebook_or_stops_being_one_is_still_shared_once(string destination, string moved)
    {
        // Shared while there was nothing in it but files, and then there's a note.
        Put("priya", "Notion/Trip/Ticket.txt", "seat 4");
        await Read(await ShareAsync(_priya, "sam", "edit", "Notion/Trip"));
        await Read(await ShareAsync(_priya, "theo", "edit", "Notion/Trip"));
        var address = Text(Assert.Single(await Shared(_sam)), "path");
        await Read(await _sam.PostAsync($"/api/files/shared/seen?path={Query(address)}", null));
        Put("priya", "Notion/Trip/Plan.html", "<h1>Plan</h1>");
        Task<JsonElement> People(string path) => Task.Run(async () => (await Read(await Do(_priya, "people", new { paths = new[] { path } }))).GetProperty("people")[0]);
        Assert.Equal("edit", Text(await People("Notion/Trip"), "access"));
        await Read(await ShareAsync(_priya, "sam", "view", "Notion/Trip"));
        Assert.Equal("view", Text(Assert.Single(await Shared(_sam)), "access"));
        Assert.Equal(["Plan"], await NotesOf(_sam));
        // What he has open there is where it was, and he's looked at it already.
        Assert.Equal(address, Text(Assert.Single(await Shared(_sam)), "path"));
        Assert.Equal("seat 4", await _sam.GetStringAsync($"/api/files/file?path={Query($"{address}/Ticket.txt")}"));
        Assert.Equal((0, 0), ((await New(_sam)).Notes, (await New(_sam)).Files));
        // The same when it's Notes that she changes it from, and then it's one thing to stop there.
        var his = Text(Assert.Single(await Shared(_theo)), "path");
        Task<HttpResponseMessage> FromNotes(string? access) => _priya.PutAsJsonAsync($"/api/notes/people?path={Query("Notion/Trip")}", new { person = Id("theo"), access });
        await Read(await FromNotes("comment"));
        var folder = Assert.Single(await Shared(_theo));
        Assert.Equal((his, "comment", true), (Text(folder, "path"), Text(folder, "access"), folder.GetProperty("isNew").GetBoolean()));
        await Read(await FromNotes(null));
        Assert.Empty(await Shared(_theo));

        // Out of Notes, it's a folder that he has, as she's told, and can stop.
        await Read(await Do(_priya, "move", new { paths = new[] { "Notion/Trip" }, destination }));
        Assert.Empty(await NotesOf(_sam));
        Assert.Equal("view", Text(Assert.Single(await Shared(_sam)), "access"));
        Assert.Equal("view", Text(await People(moved), "access"));
        await Read(await ShareAsync(_priya, "sam", "edit", moved));
        Assert.Equal("edit", Text(Assert.Single(await Shared(_sam)), "access"));
        await Read(await ShareAsync(_priya, "sam", null, moved));
        Assert.Empty(await Shared(_sam));
        await Read(await Do(_priya, "move", new { paths = new[] { moved }, destination = "Notion" }));
        Assert.Empty(await NotesOf(_sam));
        Assert.Empty(await Shared(_sam));
    }

    [Fact]
    public async Task A_favorite_of_somebody_elses_is_only_whoever_made_it_one()
    {
        var address = await FamilyPhotos("edit");
        Task<HttpResponseMessage> Star(HttpClient client, string path, bool favorite = true) =>
            client.PostAsJsonAsync($"/api/files/favorite?path={Query(path)}", new { favorite });
        await Read(await Star(_sam, $"{address}/Maine"));
        await Read(await Star(_sam, "Papers"));
        await Read(await Star(_sam, address));
        async Task<string[]> Favorites(HttpClient client, string asked = "?people=true") =>
            (await Read(await client.GetAsync($"/api/files/favorites{asked}"))).GetProperty("entries").EnumerateArray().Select(one => Text(one, "path")).ToArray();
        Assert.Equal(["Papers", address, $"{address}/Maine"], await Favorites(_sam));
        // An app that doesn't know of them isn't given any, and nor is she.
        Assert.Equal(["Papers"], await Favorites(_sam, ""));
        Assert.Empty(await Favorites(_priya));
        var listing = await Open(_sam, address);
        Assert.True(listing.GetProperty("favorite").GetBoolean());
        Assert.True(listing.GetProperty("entries")[0].GetProperty("favorite").GetBoolean());
        Assert.False((await Open(_priya, "Home/Family photos")).GetProperty("entries")[0].GetProperty("favorite").GetBoolean());

        // It goes with it, whoever moves it, isn't there while it isn't shared, and is let go of.
        await Read(await Do(_priya, "rename", new { path = "Home/Family photos/Maine", name = "Sea" }));
        Assert.Contains($"{address}/Sea", await Favorites(_sam));
        await Read(await ShareAsync(_priya, "sam", null, "Home/Family photos"));
        Assert.Equal(["Papers"], await Favorites(_sam));
        address = await FamilyPhotos("view");
        Assert.Contains($"{address}/Sea", await Favorites(_sam));
        await Read(await Star(_sam, $"{address}/Sea", favorite: false));
        Assert.DoesNotContain($"{address}/Sea", await Favorites(_sam));
    }

    [Fact]
    public async Task Its_new_until_its_looked_at_and_can_be_taken_off_the_list()
    {
        var address = await FamilyPhotos("edit");
        async Task<int> News() => (await Read(await _sam.GetAsync("/api/notes/shared/new"))).GetProperty("files").GetInt32();
        Assert.Equal(1, await News());
        await Read(await _sam.PostAsync($"/api/files/shared/seen?path={Query(address)}", null));
        Assert.Equal(0, await News());
        Assert.False(Assert.Single(await Shared(_sam)).GetProperty("isNew").GetBoolean());
        // Being able to do less with it doesn't make it another.
        await FamilyPhotos("view");
        Assert.Equal(0, await News());

        await Refused(HttpStatusCode.Conflict, _sam.DeleteAsync($"/api/files/shared?path={Query($"{address}/Maine")}"), "Remove the folder instead");
        await Refused(HttpStatusCode.NotFound, _theo.DeleteAsync($"/api/files/shared?path={Query(address)}"));
        await Refused(HttpStatusCode.NotFound, _sam.DeleteAsync($"/api/files/shared?path={Query("Papers")}"));
        await Read(await _sam.DeleteAsync($"/api/files/shared?path={Query(address)}"));
        Assert.Empty(await Shared(_sam));
        Assert.True(Has("priya", "Home/Family photos/Porch.jpg"));
        Assert.Equal(JsonValueKind.Null, (await Open(_priya, "Home")).GetProperty("entries")[0].GetProperty("people").ValueKind);
        // Shared again, it's new again.
        await FamilyPhotos("view");
        Assert.Equal(1, await News());
        // Something that's gone isn't waiting to be looked at.
        Directory.Delete(On("priya", "Home/Family photos"), recursive: true);
        Assert.Equal(0, await News());
        Assert.Empty(await Shared(_sam));
    }

    [Fact]
    public async Task It_goes_with_what_its_of_and_ends_when_thats_deleted()
    {
        var address = await FamilyPhotos("edit");
        await Read(await Do(_priya, "folder", new { path = "", name = "Albums" }));
        await Read(await Do(_priya, "move", new { paths = new[] { "Home/Family photos" }, destination = "Albums" }));
        Assert.Equal(["Maine", "List.txt", "Porch.jpg"], Names(await Open(_sam, address)));
        // One of the same name put where it was isn't it.
        Put("priya", "Home/Family photos/New.txt", "another");
        Assert.DoesNotContain("New.txt", Names(await Open(_sam, address)));

        await Read(await Do(_priya, "delete", new { paths = new[] { "Albums" } }));
        Assert.Empty(await Shared(_sam));
        await Refused(HttpStatusCode.NotFound, _sam.GetAsync($"/api/files?path={Query(address)}"));
        var id = Text((await Read(await _priya.GetAsync("/api/bin"))).GetProperty("entries")[0], "id");
        await Read(await _priya.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { id } }));
        Assert.Empty(await Shared(_sam));
    }

    [Fact]
    public async Task Nothing_is_shared_by_or_with_somebody_whos_turned_off_or_gone()
    {
        var address = await FamilyPhotos("edit");
        await Read(await ShareAsync(_sam, "priya", "view", "Papers"));
        var priya = Id("priya");
        async Task Turn(bool off) => (await _sam.PatchAsJsonAsync($"/api/users/{priya}", new { disabled = off })).EnsureSuccessStatusCode();
        await Turn(off: true);
        Assert.Empty(await Shared(_sam));
        await Refused(HttpStatusCode.NotFound, _sam.GetAsync($"/api/files?path={Query(address)}"));
        Assert.Equal(["theo"], (await Read(await Do(_sam, "people", new { paths = new[] { "Papers" } }))).GetProperty("people").EnumerateArray().Select(one => Text(one, "name")).ToArray());
        Assert.Equal(JsonValueKind.Null, (await Open(_sam, "")).GetProperty("entries")[0].GetProperty("people").ValueKind);
        await Turn(off: false);
        Assert.Single(await Shared(_sam));

        (await _sam.DeleteAsync($"/api/users/{priya}")).EnsureSuccessStatusCode();
        Assert.Empty(await Shared(_sam));
        Assert.Empty(_host.Services.GetRequiredService<FileShares>().By(priya));
        Assert.Empty(_host.Services.GetRequiredService<FileShares>().By(Id("sam")));
    }

    [Fact]
    public async Task A_page_in_a_shared_folder_opens_and_is_changed_by_an_editor()
    {
        // One Uncloud saved, so that it can be changed, put among the photos with a picture of its own.
        var note = Text(await Read(await _priya.PostAsJsonAsync("/api/notes", new { content = "<h1>Trip</h1><p>Pack light.</p>" })), "path");
        Directory.Move(On("priya", "Notes"), On("priya", "Home/Family photos/Pages"));
        Put("priya", "Home/Family photos/Pages/Trip files/Map.jpg", "map");
        Put("priya", "Home/Secret.jpg", "secret");
        var page = $"Home/Family photos/Pages/{note.Split('/')[^1]}";
        var address = await FamilyPhotos("view");
        var theirs = $"{address}/Pages/{note.Split('/')[^1]}";

        async Task<(JsonElement Page, string Tag)> Load(string path)
        {
            var response = await _sam.GetAsync($"/api/files/page?path={Query(path)}");
            return (await Read(response), response.Headers.ETag!.ToString());
        }
        async Task<HttpResponseMessage> Save(string path, string tag, string content)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Query(path)}") { Content = JsonContent.Create(new { content }) };
            request.Headers.TryAddWithoutValidation("If-Match", tag);
            return await _sam.SendAsync(request);
        }
        var (read, tag) = await Load(theirs);
        Assert.False(read.GetProperty("editable").GetBoolean());
        await Refused(HttpStatusCode.Forbidden, Save(theirs, tag, "<h1>Trip</h1>"));
        Task<HttpResponseMessage> Named(string path, string src, string more = "") => _sam.GetAsync($"/api/files/page-file?page={Query(path)}&src={Query(src)}{more}");
        Assert.True((await Named(theirs, "Trip%20files/Map.jpg")).IsSuccessStatusCode);
        await Refused(HttpStatusCode.Forbidden, Named(theirs, "Trip%20files/Map.jpg", "&download=true"));
        Assert.Equal(HttpStatusCode.NotFound, (await Named(theirs, "../../Secret.jpg")).StatusCode);

        // Being able to change it is another version of it, so an editor left open hears of it.
        await FamilyPhotos("edit");
        var (changeable, newer) = await Load(theirs);
        Assert.True(changeable.GetProperty("editable").GetBoolean());
        Assert.NotEqual(tag, newer);
        await Read(await Save(theirs, newer, "<h1>Trip</h1><p>Pack lighter.</p>"));
        Assert.Contains("Pack lighter", File.ReadAllText(On("priya", page)));
        await Refused(HttpStatusCode.PreconditionFailed, Save(theirs, newer, "<h1>Trip</h1><p>Too late.</p>"));
        var copy = await Read(await _sam.PostAsJsonAsync($"/api/files/page/copy?path={Query(theirs)}", new { content = "<h1>Trip</h1><p>Too late.</p>", sitting = "laptop" }));
        Assert.StartsWith($"{address}/Pages/", Text(copy, "path"));

        // Shared by itself, with the picture that's its own and nothing else, and a copy of it's shared with whoever made it.
        await Read(await ShareAsync(_priya, "sam", null, "Home/Family photos"));
        await Read(await ShareAsync(_priya, "sam", "edit", page));
        var alone = Text(Assert.Single(await Shared(_sam)), "path");
        Assert.Equal(HttpStatusCode.NotFound, (await Named(alone, "../Porch.jpg")).StatusCode);
        copy = await Read(await _sam.PostAsJsonAsync($"/api/files/page/copy?path={Query(alone)}", new { content = "<h1>Trip</h1><p>Mine.</p>", sitting = "phone" }));
        Assert.Contains(Text(copy, "path"), (await Shared(_sam)).Select(one => Text(one, "path")));
    }

    [Fact]
    public async Task A_shared_page_cannot_grant_access_to_other_files_with_its_links()
    {
        var note = Text(await Read(await _priya.PostAsJsonAsync("/api/notes", new { content = "<h1>Reports</h1>" })), "path");
        var page = "Home/Reports.html";
        File.Move(On("priya", note), On("priya", page));
        Put("priya", "Home/Reports files/Approved.zip", "approved");
        Put("priya", "Home/Reports/Private.zip", "private");
        Put("priya", "Home/Elsewhere.zip", "elsewhere");
        await Read(await ShareAsync(_priya, "sam", "edit", page));
        await Read(await ShareAsync(_priya, "sam", "view", "Home/Elsewhere.zip"));
        var address = Text((await Shared(_sam)).Single(one => Text(one, "name") == "Reports.html"), "path");

        Task<HttpResponseMessage> Download(string src) =>
            _sam.GetAsync($"/api/files/page-file?page={Query(address)}&src={Query(src)}&download=true");
        Assert.Equal("approved", await (await Download("Reports files/Approved.zip")).Content.ReadAsStringAsync());
        await Refused(HttpStatusCode.NotFound, Download("Reports/Private.zip"));
        await Refused(HttpStatusCode.Forbidden, Download("Elsewhere.zip"));

        var loaded = await _sam.GetAsync($"/api/files/page?path={Query(address)}");
        var save = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Query(address)}")
        {
            Content = JsonContent.Create(new { content = "<h1>Reports</h1><p><a href=\"Reports/not-there.txt\">link</a></p>" })
        };
        save.Headers.IfMatch.Add(loaded.Headers.ETag!);
        await Read(await _sam.SendAsync(save));
        Assert.Contains("Reports/not-there.txt", File.ReadAllText(On("priya", page)));
        await Refused(HttpStatusCode.NotFound, Download("Reports/Private.zip"));
        await Read(await ShareAsync(_priya, "sam", "edit", page));
        await Refused(HttpStatusCode.NotFound, Download("Reports/Private.zip"));
        await Read(await ShareAsync(_priya, "theo", "edit", page));
        var theoAddress = Text(Assert.Single(await Shared(_theo)), "path");
        await Refused(HttpStatusCode.NotFound,
            _theo.GetAsync($"/api/files/page-file?page={Query(theoAddress)}&src=Reports/Private.zip&download=true"));
        Assert.Equal("approved", await _theo.GetStringAsync(
            $"/api/files/page-file?page={Query(theoAddress)}&src=Reports%20files/Approved.zip&download=true"));

        // An actual grant of the target works, and the original companions follow an owner-side move.
        await Read(await ShareAsync(_priya, "sam", "edit", "Home/Elsewhere.zip"));
        Assert.Equal("elsewhere", await (await Download("Elsewhere.zip")).Content.ReadAsStringAsync());
        await Read(await Do(_priya, "rename", new { path = "Home", name = "House" }));
        Assert.Equal("approved", await (await Download("Reports files/Approved.zip")).Content.ReadAsStringAsync());
        await Refused(HttpStatusCode.NotFound, Download("Reports/Private.zip"));

        // A page removed outside Uncloud no longer provides access to the folder it referred to.
        File.Delete(On("priya", "House/Reports.html"));
        await Refused(HttpStatusCode.NotFound, Download("Reports files/Approved.zip"));
    }

    [Fact]
    public async Task An_upload_waiting_for_the_owners_edit_turn_checks_access_again()
    {
        var address = await FamilyPhotos("edit");
        var id = await Upload(_sam, address, "Late.txt", "late", merge: true);
        var workspace = _host.Services.GetRequiredService<UserWorkspaces>().For(Id("priya"));
        var files = _host.Services.GetRequiredService<PeopleFiles>().For(_host.Services.GetRequiredService<UserStore>().Find(Id("sam"))!);
        // Hold the owner's ordinary library edit lock to make completion wait at the placement boundary.
        var edits = (SemaphoreSlim)typeof(LibraryService).GetField("_edits", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace.Library)!;
        await edits.WaitAsync();
        Task<FinishedUpload> finishing;
        try
        {
            finishing = files.FinishUploadAsync(id, address, merge: true, CancellationToken.None);
            Assert.False(finishing.IsCompleted);
            await Read(await ShareAsync(_priya, "sam", "view", "Home/Family photos"));
        }
        finally { edits.Release(); }

        var error = await Assert.ThrowsAsync<LibraryException>(() => finishing);
        Assert.Equal("forbidden", error.Code);
        Assert.False(Has("priya", "Home/Family photos/Late.txt"));
        await Read(await _sam.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "Papers" }));
        Assert.Equal("late", File.ReadAllText(On("sam", "Papers/Late.txt")));
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task Mixed_owner_batches_validate_every_path_before_doing_anything(string operation)
    {
        var address = await FamilyPhotos("edit");
        Directory.CreateDirectory(On("sam", "Copies"));
        await Refused(HttpStatusCode.NotFound, Do(_sam, operation, new
        {
            paths = new[] { "Papers/Lease.pdf", $"{address}/missing.txt" }, destination = "Copies"
        }));
        Assert.True(Has("sam", "Papers/Lease.pdf"));
        Assert.False(Has("sam", "Copies/Lease.pdf"));
        Assert.Empty(await Trash(_sam));
    }

    [Fact]
    public async Task The_number_on_the_icon_has_files_only_for_an_app_that_shows_them()
    {
        await FamilyPhotos("view");
        async Task<int> Files(string asked) => (await Read(await _sam.GetAsync($"/api/badge{asked}"))).GetProperty("files").GetInt32();
        Assert.Equal(0, await Files(""));
        Assert.Equal(1, await Files("?files=true"));
    }
}
