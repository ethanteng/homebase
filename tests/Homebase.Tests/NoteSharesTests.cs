using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Pages;
using Homebase.Core.Sharing;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Notes, notebooks and to-do lists shared with other people here (docs/notes.md, Sharing with people): that they're among
/// the person's own, that each can do what they were given of them and no more, that nothing says where they are in their
/// owner's files, and that what somebody makes of them is theirs alone.
/// </summary>
public sealed class NoteSharesTests : IAsyncLifetime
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
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Query(string? path) => Uri.EscapeDataString(path ?? "");

    private string Id(string name) => _host.Services.GetRequiredService<UserStore>().List().Single(user => user.Username == name).Id;

    private static async Task<string> Note(HttpClient client, string title, string? notebook = null, string rest = "") =>
        (await Read(await client.PostAsJsonAsync("/api/notes", new { notebook, content = $"<h1>{title}</h1>{rest}" }))).GetProperty("path").GetString()!;

    private Task<HttpResponseMessage> Share(HttpClient client, string path, string with, string? access) =>
        client.PutAsJsonAsync($"/api/notes/people?path={Query(path)}", new { person = Id(with), access });

    private static async Task<JsonElement[]> Notes(HttpClient client, string asked = "") =>
        (await Read(await client.GetAsync($"/api/notes?people=true{asked}"))).GetProperty("notes").EnumerateArray().ToArray();

    private static string Text(JsonElement one, string name) => one.GetProperty(name).GetString()!;
    private static string[] Titles(IEnumerable<JsonElement> notes) => notes.Select(note => Text(note, "title")).ToArray();

    private static Task<JsonElement> Todos(HttpClient client, string asked = "") => Task.Run(async () =>
        await Read(await client.GetAsync($"/api/notes/todos?people=true{asked}")));
    private static string[] Words(JsonElement page) => page.GetProperty("todos").EnumerateArray().Select(todo => Text(todo, "text")).ToArray();
    private static string[] Names(JsonElement page, string which = "lists") => page.GetProperty(which).EnumerateArray().Select(list => Text(list, "name")).ToArray();
    private static JsonElement One(JsonElement page, string words) => page.GetProperty("todos").EnumerateArray().Single(todo => Text(todo, "text") == words);

    private static async Task<HttpResponseMessage> Save(HttpClient client, string address, string content, string tag, string sitting = "laptop", long number = 1)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = JsonContent.Create(new { content, sitting, number, supportsTaskPlans = true }) };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        return await client.SendAsync(request);
    }

    private static async Task<(string Html, string Tag, JsonElement Page)> Open(HttpClient client, string address)
    {
        var response = await client.GetAsync($"/api/notes/shared/page?path={Query(address)}");
        var page = await Read(response);
        return (Text(page, "html"), response.Headers.ETag!.ToString(), page);
    }

    private static HttpContent Picture()
    {
        var content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    [Fact]
    public async Task A_note_somebody_shares_is_among_the_persons_own_and_says_whose_it_is()
    {
        await Note(_priya, "Boiler");
        var maine = await Note(_sam, "Summer in Maine", rest: "<p>Theo wants the top bunk.</p>");
        await Note(_sam, "Gifts");
        Assert.Equal(["Boiler"], Titles(await Notes(_priya)));

        var people = (await Read(await _sam.GetAsync($"/api/notes/people?path={Query(maine)}"))).GetProperty("people").EnumerateArray().ToArray();
        Assert.Equal([Id("priya"), Id("theo")], people.Select(one => Text(one, "id")).ToArray());
        Assert.All(people, one => Assert.Equal(JsonValueKind.Null, one.GetProperty("access").ValueKind));
        people = (await Read(await Share(_sam, maine, "priya", "edit"))).GetProperty("people").EnumerateArray().ToArray();
        Assert.Equal("edit", Text(people.Single(one => Text(one, "id") == Id("priya")), "access"));

        // Among them all, and by itself with what else is shared; found by what it says; and no one else has it.
        Assert.Equal(["Boiler", "Summer in Maine"], Titles(await Notes(_priya)).Order());
        var note = Assert.Single(await Notes(_priya, "&shared=true"));
        Assert.Equal(("sam", "edit", true, true, true), (Text(note.GetProperty("owner"), "name"), Text(note, "access"),
            note.GetProperty("isNew").GetBoolean(), note.GetProperty("leaves").GetBoolean(), note.GetProperty("editable").GetBoolean()));
        Assert.Equal(["Summer in Maine"], Titles(await Notes(_priya, "&q=bunk")));
        Assert.Empty(await Notes(_theo));
        // Its address says nothing of where it is.
        var address = Text(note, "path");
        Assert.Matches("^\\.shared/[0-9a-f]{32}\\.html$", address);
        Assert.DoesNotContain("Notes", (await _priya.GetStringAsync("/api/notes?people=true&shared=true")));
        // An app that doesn't know of sharing isn't given any.
        Assert.Equal(1, (await Read(await _priya.GetAsync("/api/notes"))).GetProperty("notes").GetArrayLength());

        // Its owner can tell it's shared, and it isn't by link.
        var own = (await Notes(_sam)).Single(one => Text(one, "path") == maine);
        Assert.Equal((false, true), (own.GetProperty("shared").GetBoolean(), own.GetProperty("withPeople").GetBoolean()));

        // New until it's looked at.
        async Task<int> News() => (await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32();
        Assert.Equal(1, await News());
        await Read(await _priya.PostAsync($"/api/notes/shared/seen?path={Query(address)}", null));
        Assert.Equal(0, await News());
        Assert.False((await Notes(_priya, "&shared=true"))[0].GetProperty("isNew").GetBoolean());
        // Being able to do less with it doesn't make it another.
        await Read(await Share(_sam, maine, "priya", "view"));
        Assert.Equal(0, await News());

        // Off her list, it's as though it had never been shared; he has it still.
        await Read(await _priya.DeleteAsync($"/api/notes/shared?path={Query(address)}"));
        Assert.Equal(["Boiler"], Titles(await Notes(_priya)));
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page?path={Query(address)}")).StatusCode);
        Assert.Equal(2, (await Notes(_sam)).Length);
        Assert.False((await Notes(_sam)).Single(one => Text(one, "path") == maine).GetProperty("withPeople").GetBoolean());
    }

    [Fact]
    public async Task A_favorite_is_only_whoever_made_it_one()
    {
        var path = await Note(_sam, "Recipes");
        await Note(_priya, "Mine");
        await Read(await Share(_sam, path, "priya", "view"));
        await Read(await Share(_sam, path, "theo", "edit"));
        await Read(await _sam.PostAsJsonAsync($"/api/notes/favorite?path={Query(path)}", new { favorite = true }));
        var shared = (await Notes(_priya, "&shared=true"))[0];
        Assert.False(shared.GetProperty("favorite").GetBoolean());
        var address = Text(shared, "path");
        // Nor is it told that its owner has.
        var (html, _, page) = await Open(_priya, address);
        Assert.DoesNotContain("favorite", html);
        Assert.False(page.GetProperty("favorite").GetBoolean());

        // Only looking at it is enough to have it for a favorite, and the note is as it was.
        var before = await _sam.GetStringAsync($"/api/files/page?path={Query(path)}");
        await Read(await _priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(address)}", new { favorite = true }));
        Assert.Equal(["Recipes"], Titles(await Notes(_priya, "&favorites=true")));
        Assert.True((await Open(_priya, address)).Page.GetProperty("favorite").GetBoolean());
        Assert.Equal(before, await _sam.GetStringAsync($"/api/files/page?path={Query(path)}"));
        Assert.Empty(await Notes(_theo, "&favorites=true"));

        // It stays one when the note is given another name, and until it's not one.
        var tag = (await _sam.GetAsync($"/api/files/page?path={Query(path)}")).Headers.ETag!.ToString();
        await Read(await Save(_sam, $"/api/files/page?path={Query(path)}", "<h1>What we cook</h1>", tag));
        await Read(await _sam.PostAsync($"/api/notes/name?path={Query(path)}", null));
        var now = Assert.Single(await Notes(_priya, "&favorites=true"));
        Assert.Equal(("What we cook", address), (Text(now, "title"), Text(now, "path")));
        await Read(await _priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(address)}", new { favorite = false }));
        Assert.Empty(await Notes(_priya, "&favorites=true"));
        Assert.Equal(["What we cook"], Titles(await Notes(_sam, "&favorites=true")));
    }

    [Fact]
    public async Task Conditional_reads_of_a_shared_page_include_the_readers_favorite_and_its_tag_allows_saves()
    {
        var path = await Note(_sam, "Trip");
        await Read(await Share(_sam, path, "priya", "edit"));
        var address = Text(Assert.Single(await Notes(_priya)), "path");
        var at = $"/api/notes/shared/page?path={Query(address)}";
        var (_, tag, page) = await Open(_priya, address);
        Assert.False(page.GetProperty("favorite").GetBoolean());

        async Task<HttpResponseMessage> Look(string known)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, at);
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(known));
            return await _priya.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.NotModified, (await Look(tag)).StatusCode);
        await Read(await _priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(address)}", new { favorite = true }));
        var changed = await Look(tag);
        Assert.True((await Read(changed)).GetProperty("favorite").GetBoolean());
        var marked = changed.Headers.ETag!.ToString();
        Assert.NotEqual(tag, marked);
        Assert.Equal(HttpStatusCode.NotModified, (await Look(marked)).StatusCode);

        var saved = await Read(await Save(_priya, at, "<h1>Trip</h1><p>New plans</p>", marked));
        await Read(await _priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(address)}", new { favorite = false }));
        Assert.False((await Read(await Look(Text(saved, "etag")))).GetProperty("favorite").GetBoolean());
        Assert.Contains("New plans", (await Open(_priya, address)).Html);
    }

    [Fact]
    public async Task An_editor_attaches_files_of_their_own_and_a_viewer_only_sees_what_is_there()
    {
        var path = await Note(_sam, "Trip");
        static HttpContent Pdf() => new ByteArrayContent("%PDF-1.7"u8.ToArray());
        await Read(await Share(_sam, path, "priya", "view"));
        var address = Text((await Notes(_priya, "&shared=true"))[0], "path");
        Assert.Equal(HttpStatusCode.Forbidden, (await _priya.PostAsync($"/api/notes/files?path={Query(address)}&name=a.pdf", Pdf())).StatusCode);

        // Out of her own files and into his, where her own are never reached by what's his.
        await Read(await Share(_sam, path, "priya", "edit"));
        var hers = await Note(_priya, "Tickets");
        await Read(await _priya.PostAsync($"/api/notes/files?path={Query(hers)}&name=ferry.docx", Pdf()));
        var copy = $"/api/notes/files?path={Query(address)}&from={Query("Notes/Tickets files/ferry.docx")}&uploadId={Guid.NewGuid()}";
        var added = await Read(await _priya.PostAsync(copy, null));
        await Read(await _priya.DeleteAsync($"/api/notes?path={Query(hers)}"));
        Assert.Equal(Text(added, "src"), Text(await Read(await _priya.PostAsync(copy, null)), "src"));
        Assert.Equal(["src", "size"], added.EnumerateObject().Select(one => one.Name));
        Assert.False((await _priya.PostAsync($"/api/notes/files?path={Query(address)}&from={Query("Notes/Trip files/ferry.docx")}", null)).IsSuccessStatusCode);

        var (_, tag, _) = await Open(_priya, address);
        await Read(await Save(_priya, $"/api/notes/shared/page?path={Query(address)}", $"<h1>Trip</h1><p><a href=\"{Text(added, "src")}\">ferry.docx</a></p>", tag));
        var (_, withFiles, opened) = await Open(_priya, address);
        var file = Assert.Single(opened.GetProperty("files").EnumerateArray());
        Assert.Equal((Text(added, "src"), 8), (Text(file, "href"), file.GetProperty("size").GetInt64()));
        Assert.Equal("Trip files", Text(opened, "attachmentFolder"));
        await File.WriteAllTextAsync(Path.Combine(await TestHost.UserRootAsync(_sam), "Notes", "Trip files", "ferry.docx"), "%PDF-1.7 revised");
        using var look = new HttpRequestMessage(HttpMethod.Get, $"/api/notes/shared/page?path={Query(address)}");
        look.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(withFiles));
        var refreshed = await Read(await _priya.SendAsync(look));
        Assert.Equal(16, Assert.Single(refreshed.GetProperty("files").EnumerateArray()).GetProperty("size").GetInt64());
        await File.WriteAllTextAsync(Path.Combine(await TestHost.UserRootAsync(_sam), "Notes", "Trip files", "ferry.docx"), "%PDF-1.7");
        var download = $"/api/notes/shared/page-file?page={Query(address)}&src={Query(Text(added, "src"))}&download=true";
        Assert.Equal("%PDF-1.7", await _priya.GetStringAsync(download));
        await Read(await Share(_sam, path, "priya", "view"));
        Assert.Equal(HttpStatusCode.Forbidden, (await _priya.GetAsync(download)).StatusCode);
    }

    [Fact]
    public async Task Each_can_do_what_they_were_given_and_no_more()
    {
        var path = await Note(_sam, "Trip");
        var picture = await Read(await _sam.PostAsync($"/api/notes/pictures?path={Query(path)}&name=tram.jpg", Picture()));
        await Read(await Share(_sam, path, "priya", "view"));
        var address = Text((await Notes(_priya, "&shared=true"))[0], "path");
        var at = $"/api/notes/shared/page?path={Query(address)}";
        var file = $"/api/notes/shared/page-file?page={Query(address)}&src={Query(Text(picture, "src"))}";

        // Viewer: looks, and that's all.
        var (_, tag, page) = await Open(_priya, address);
        Assert.False(page.GetProperty("editable").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await _priya.GetAsync(file)).StatusCode);
        foreach (var refused in new[]
                 {
                     await Save(_priya, at, "<h1>Mine now</h1>", tag), await _priya.GetAsync($"/api/notes/shared/download?path={Query(address)}"),
                     await _priya.GetAsync($"{file}&download=true"), await _priya.GetAsync($"/api/notes/shared/comments?path={Query(address)}"),
                     await _priya.PostAsJsonAsync($"/api/notes/shared/page/copy?path={Query(address)}", new { content = "<p>x</p>" }),
                     await _priya.PostAsync($"/api/notes/name?path={Query(address)}", null),
                     await _priya.PostAsync($"/api/notes/pictures?path={Query(address)}&name=a.jpg", Picture())
                 })
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        // Commenter: says something under her own name, which he reads where he reads any.
        await Read(await Share(_sam, path, "priya", "comment"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(_priya, at, "<h1>Mine now</h1>", tag)).StatusCode);
        Assert.True((await Read(await _sam.GetAsync($"/api/files/comments?path={Query(path)}"))).GetProperty("commenting").GetBoolean());
        var said = await Read(await _priya.PostAsJsonAsync($"/api/notes/shared/comments?path={Query(address)}", new { body = "Earlier?", author = "Somebody else" }));
        Assert.Equal(("priya", false, true, true), (Text(said, "author"), said.GetProperty("byOwner").GetBoolean(),
            said.GetProperty("byPerson").GetBoolean(), said.GetProperty("mine").GetBoolean()));
        var his = (await Read(await _sam.PostAsJsonAsync($"/api/files/comments?path={Query(path)}", new { body = "No." }))).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await _priya.DeleteAsync($"/api/notes/shared/comments/{his}?path={Query(address)}")).StatusCode);
        Assert.Equal(2, (await Read(await _priya.GetAsync($"/api/notes/shared/comments?path={Query(address)}"))).GetProperty("comments").GetArrayLength());
        await Read(await _priya.DeleteAsync($"/api/notes/shared/comments/{Text(said, "id")}?path={Query(address)}"));

        // Editor: types in it as he does, adds a picture, and leaves it named for its title under the address she has.
        await Read(await Share(_sam, path, "priya", "edit"));
        // That she can is another version of it to her, though not a word is different.
        var look = new HttpRequestMessage(HttpMethod.Get, at);
        look.Headers.TryAddWithoutValidation("If-None-Match", tag);
        tag = (await _priya.SendAsync(look)).Headers.ETag!.ToString();
        var added = await Read(await _priya.PostAsync($"/api/notes/pictures?path={Query(address)}&name=b.jpg", Picture()));
        Assert.Equal("src", Assert.Single(added.EnumerateObject()).Name);
        var saved = await Read(await Save(_priya, at, $"<h1>Lisbon</h1><p>With Priya <img src=\"{Text(added, "src")}\"/></p>", tag, "hers"));
        var named = await Read(await _priya.PostAsync($"/api/notes/name?path={Query(address)}", null));
        Assert.Equal(address, Text(named, "path"));
        Assert.Equal("Notes/Lisbon.html", Text((await Notes(_sam))[0], "path"));
        Assert.Contains("With Priya", await _sam.GetStringAsync("/api/files/page?path=Notes%2FLisbon.html"));
        Assert.Equal(HttpStatusCode.OK, (await _priya.GetAsync($"/api/notes/shared/download?path={Query(address)}")).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Save(_priya, at, "<p>Old</p>", tag, "other")).StatusCode);

        // What she was typing when it changed is kept beside it, where they both have it.
        var copy = await Read(await _priya.PostAsJsonAsync($"/api/notes/shared/page/copy?path={Query(address)}", new { content = "<h1>Lisbon</h1><p>Hers</p>", sitting = "other" }));
        Assert.Contains("Hers", (await Open(_priya, Text(copy, "path"))).Html);
        Assert.Equal(2, (await Notes(_sam)).Length);
        Assert.Equal(2, (await Notes(_priya, "&shared=true")).Length);
        // The note itself was never looked at by an app that says so; the copy she knows of.
        Assert.Equal(1, (await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32());
    }

    [Theory]
    [InlineData("view")]
    [InlineData("edit")]
    public async Task A_note_does_not_share_a_separate_notebook_with_the_same_name(string access)
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Private" }));
        var path = await Note(_sam, "Private", rest: "<p><a href=\"Private/Secret.html\">A link</a></p>");
        await Note(_sam, "Secret", "Notes/Private");
        var root = await TestHost.UserRootAsync(_sam);
        File.WriteAllBytes(Path.Combine(root, "Notes", "Private", "secret.jpg"), [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        var picture = await Read(await _sam.PostAsync($"/api/notes/pictures?path={Query(path)}&name=tram.jpg", Picture()));
        await Read(await Share(_sam, path, "priya", access));
        var address = Text(Assert.Single(await Notes(_priya)), "path");
        var files = $"/api/notes/shared/page-file?page={Query(address)}&src=";

        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync(files + Query("Private/secret.jpg"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync(files + Query("Private/Secret.html") + "&download=true")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _priya.GetAsync(files + Query(Text(picture, "src")))).StatusCode);
    }

    [Fact]
    public async Task A_notebook_is_looked_at_once_any_note_in_it_is()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        var boiler = await Note(_sam, "Boiler", "Notes/Home");
        await Note(_sam, "Paint", "Notes/Home");
        await Read(await Share(_sam, "Notes/Home", "priya", "view"));
        async Task<int> New() => (await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32();
        Assert.Equal(1, await New());
        // Among all of hers, each says that it's new, or nothing there would say what the number is of.
        var notes = await Notes(_priya);
        Assert.All(notes, one => Assert.True(one.GetProperty("isNew").GetBoolean()));
        await Read(await _priya.PostAsync($"/api/notes/shared/seen?path={Query(Text(notes[1], "path"))}", null));
        Assert.Equal(0, await New());
        Assert.All(await Notes(_priya), one => Assert.False(one.GetProperty("isNew").GetBoolean()));

        // Shared by itself too, opening it is looking at both.
        await Read(await Share(_sam, "Notes/Home", "theo", "view"));
        await Read(await Share(_sam, boiler, "theo", "edit"));
        var note = (await Notes(_theo)).Single(one => Text(one, "title") == "Boiler");
        await Read(await _theo.PostAsync($"/api/notes/shared/seen?path={Query(Text(note, "path"))}", null));
        Assert.Equal(0, (await Read(await _theo.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32());
    }

    /// <summary>Puts something in Sam's files as though it came from a computer that syncs them.</summary>
    private async Task<string> Put(string path, string text)
    {
        var at = Path.Combine(await TestHost.UserRootAsync(_sam), path);
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        await File.WriteAllTextAsync(at, text);
        return path;
    }

    private async Task<bool> Has(string path) => File.Exists(Path.Combine(await TestHost.UserRootAsync(_sam), path));

    private static Task<HttpResponseMessage> Beside(HttpClient client, string address, string file, bool download = true) =>
        client.GetAsync($"/api/notes/shared/page-file?page={Query(address)}&src={Query(file)}{(download ? "&download=true" : "")}");

    private static async Task Gives(string text, Task<HttpResponseMessage> asking)
    {
        var response = await asking;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        Assert.Equal(text, body);
    }

    private static async Task Refuses(HttpStatusCode status, Task<HttpResponseMessage> asking)
    {
        var response = await asking;
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>A page as Notion's export has it, which nobody has changed here.</summary>
    private static string FromNotion(string title, string rest) =>
        $"<html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"><title>{title}</title></head><body><h1>{title}</h1>{rest}</body></html>";

    [Fact]
    public async Task An_editor_of_one_note_downloads_only_its_files_from_a_notebook_to_look_at()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        var plan = await Note(_sam, "Plan", "Notes/Home");
        await Put("Notes/Home/Plan files/map.txt", "map");
        await Put("Notes/Home/Other files/bill.txt", "bill");
        await Read(await Share(_sam, "Notes/Home", "priya", "view"));
        await Read(await Share(_sam, plan, "priya", "edit"));
        var address = Text(Assert.Single(await Notes(_priya)), "path");

        await Gives("map", Beside(_priya, address, "Plan files/map.txt"));
        Assert.True((await Beside(_priya, address, "Other files/bill.txt", download: false)).IsSuccessStatusCode);
        await Refuses(HttpStatusCode.Forbidden, Beside(_priya, address, "Other files/bill.txt"));
        await Read(await Share(_sam, "Notes/Home", "priya", "edit"));
        await Gives("bill", Beside(_priya, address, "Other files/bill.txt"));
    }

    [Fact]
    public async Task A_link_somebody_else_types_gives_nobody_the_folder_it_leads_to_nor_moves_it()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        var plan = await Note(_sam, "Plan", "Notes/Home");
        await Put("Notes/Home/Plan/pay.txt", "pay");
        await Put("Notes/Home/Taxes/owed.txt", "owed");
        await Read(await Share(_sam, plan, "priya", "edit"));
        var address = Text(Assert.Single(await Notes(_priya)), "path");
        var at = $"/api/notes/shared/page?path={Query(address)}";
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Plan/pay.txt"));

        var (_, tag, _) = await Open(_priya, address);
        await Read(await Save(_priya, at, "<h1>Plan</h1><p><a href=\"Plan/x\">x</a></p>", tag));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Plan/pay.txt"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Plan/pay.txt", download: false));
        // Shared again, with her or with somebody else, it's still her link and not his.
        await Read(await Share(_sam, plan, "priya", "view"));
        await Read(await Share(_sam, plan, "priya", "edit"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Plan/pay.txt"));
        await Read(await Share(_sam, plan, "priya", "comment"));
        await Read(await Share(_sam, plan, "theo", "edit"));
        await Read(await Share(_sam, "Notes/Home", "theo", "view"));
        await Read(await Share(_sam, "Notes/Home", "theo", null));
        await Read(await Share(_sam, plan, "priya", "edit"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Plan/pay.txt"));
        await Refuses(HttpStatusCode.NotFound, Beside(_theo, Text(Assert.Single(await Notes(_theo)), "path"), "Plan/pay.txt"));

        // Called something else, the note is, and the folder stays where he has it; and the one of that name isn't the note's.
        (_, tag, _) = await Open(_priya, address);
        await Read(await Save(_priya, at, "<h1>Taxes</h1><p><a href=\"Plan/x\">x</a> <a href=\"Taxes/x\">y</a></p>", tag, number: 2));
        await Read(await _priya.PostAsync($"/api/notes/name?path={Query(address)}", null));
        Assert.True(await Has("Notes/Home/Taxes.html") && await Has("Notes/Home/Plan/pay.txt") && await Has("Notes/Home/Taxes/owed.txt"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, address, "Taxes/owed.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_page_from_Notion_keeps_what_is_its_own_whoever_changes_it(bool changedFirst)
    {
        var plan = await Put("Notion/Home/Plan.html", FromNotion("Plan", "<p><a href=\"Plan/map.txt\">map</a></p>"));
        await Put("Notion/Home/Plan/map.txt", "map");
        Assert.Single(await Notes(_sam));
        if (changedFirst)
        {
            // By its owner, before anybody else could.
            var own = await _sam.GetAsync($"/api/files/page?path={Query(plan)}");
            await Read(await Save(_sam, $"/api/files/page?path={Query(plan)}", "<h1>Plan</h1><p>His <a href=\"Plan/map.txt\">map</a></p>", own.Headers.ETag!.ToString()));
        }
        // As one was shared before this was kept, when it hasn't been changed.
        if (changedFirst) await Read(await Share(_sam, plan, "priya", "edit"));
        else _host.Services.GetRequiredService<NoteShares>().Share(Id("sam"), Id("priya"), plan, NoteShareKind.Note, ShareAccess.Edit);
        var address = Text(Assert.Single(await Notes(_priya)), "path");
        var (_, tag, _) = await Open(_priya, address);
        await Gives("map", Beside(_priya, address, "Plan/map.txt"));

        var at = $"/api/notes/shared/page?path={Query(address)}";
        tag = Text(await Read(await Save(_priya, at, "<h1>Plan</h1><p>Nothing</p>", tag, number: 3)), "etag");
        await Read(await Save(_priya, at, "<h1>Plan</h1><p>Hers <a href=\"Plan/map.txt\">map</a></p>", tag, number: 4));
        await Gives("map", Beside(_priya, address, "Plan/map.txt"));
        // It goes along when its owner moves the note, and is the note's there too.
        await Read(await _sam.PostAsJsonAsync("/api/files/rename", new { path = "Notion/Home", name = "House" }));
        await Gives("map", Beside(_priya, address, "Plan/map.txt"));
        // Only to look at, it's only looked at.
        await Read(await Share(_sam, "Notion/House/Plan.html", "priya", "view"));
        Assert.True((await Beside(_priya, address, "Plan/map.txt", download: false)).IsSuccessStatusCode);
        await Refuses(HttpStatusCode.Forbidden, Beside(_priya, address, "Plan/map.txt"));
    }

    [Fact]
    public async Task Sharing_the_notes_straight_in_Notions_folder_gives_none_of_its_notebooks_to_whoever_links_to_them()
    {
        await Put("Notion/Plan.html", FromNotion("Plan", "<p><a href=\"Plan/map.txt\">map</a></p>"));
        await Put("Notion/Plan/map.txt", "map");
        await Put("Notion/Diary/Secret.html", FromNotion("Secret", ""));
        await Put("Notion/Diary/secret.txt", "secret");
        Assert.Equal(2, (await Notes(_sam)).Length);
        await Read(await Share(_sam, "Notion", "priya", "edit"));
        var plan = Assert.Single(await Notes(_priya));
        await Gives("map", Beside(_priya, Text(plan, "path"), "Plan/map.txt"));

        var made = await Read(await _priya.PostAsJsonAsync("/api/notes", new
        {
            notebook = Text(plan, "notebook"), content = "<h1>Diary</h1><p><a href=\"Diary/x\">x</a></p>", sitting = "hers"
        }));
        Assert.True(await Has("Notion/Diary.html"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, Text(made, "path"), "Diary/secret.txt"));
        await Refuses(HttpStatusCode.NotFound, Beside(_priya, Text(made, "path"), "Diary/Secret.html"));
        await Read(await Share(_sam, "Notion", "theo", "view"));
        await Refuses(HttpStatusCode.NotFound, Beside(_theo,
            Text((await Notes(_theo)).Single(one => Text(one, "title") == "Diary"), "path"), "Diary/secret.txt", download: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_shared_notes_list_reports_only_the_shared_pages_still_being_read(bool inNotebook)
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Shared" }));
        await Read(await Share(_sam, "Notes/Shared", "priya", "view"));
        var books = await Read(await _priya.GetAsync("/api/notes/notebooks"));
        var address = Text(books.GetProperty("sharedNotebooks")[0], "path");

        var root = await TestHost.UserRootAsync(_sam);
        _host.Services.GetRequiredService<UserWorkspaces>().For(Id("sam")).Notes.ReadFor = TimeSpan.Zero;
        const int shared = 40;
        for (var number = 0; number < 120; number++)
        {
            var folder = number < shared ? "Notes/Shared" : "Notes";
            File.WriteAllText(Path.Combine(root, folder, $"Note {number}.html"), $"<h1>Title {number}</h1>");
        }

        var query = inNotebook ? $"notebook={Query(address)}" : "shared=true";
        var page = await Read(await _priya.GetAsync($"/api/notes?people=true&{query}"));
        Assert.Equal(shared, page.GetProperty("notes").GetArrayLength());
        Assert.InRange(page.GetProperty("reading").GetInt32(), 1, shared);
    }

    [Fact]
    public async Task A_notebook_is_shared_with_all_thats_in_it_and_nothing_thats_not()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Work" }));
        var boiler = await Note(_sam, "Boiler", "Notes/Home");
        await Note(_sam, "Payroll", "Notes/Work");
        await Note(_sam, "Loose");
        await Read(await Share(_sam, "Notes/Home", "priya", "edit"));

        var books = await Read(await _priya.GetAsync("/api/notes/notebooks"));
        var home = Assert.Single(books.GetProperty("sharedNotebooks").EnumerateArray());
        Assert.Equal(("Home", "sam", "edit", true), (Text(home, "name"), Text(home.GetProperty("owner"), "name"), Text(home, "access"), home.GetProperty("isNew").GetBoolean()));
        Assert.Equal((true, true, 0), (books.GetProperty("anyShared").GetBoolean(), books.GetProperty("others").GetBoolean(), books.GetProperty("notes").GetInt32()));
        var notebook = Text(home, "path");
        var note = Assert.Single(await Notes(_priya, $"&notebook={Query(notebook)}"));
        // One in a notebook is new as that is, and goes with the notebook.
        Assert.Equal(("Boiler", $"{notebook}/Boiler.html", notebook, true, false), (Text(note, "title"), Text(note, "path"), Text(note, "notebook"),
            note.GetProperty("isNew").GetBoolean(), note.GetProperty("leaves").GetBoolean()));
        Assert.Equal(["Boiler"], Titles(await Notes(_priya)));
        Assert.Equal(HttpStatusCode.Conflict, (await _priya.DeleteAsync($"/api/notes/shared?path={Query(Text(note, "path"))}")).StatusCode);

        // What she can do with it because of its notebook is said where he shares the note by itself.
        var people = (await Read(await _sam.GetAsync($"/api/notes/people?path={Query(boiler)}"))).GetProperty("people").EnumerateArray();
        var her = people.Single(one => Text(one, "id") == Id("priya"));
        Assert.Equal((JsonValueKind.Null, "edit"), (her.GetProperty("access").ValueKind, Text(her, "notebook")));
        // Given less of the note than of its notebook, she still has what the notebook gives her, once, and can be rid of it alone.
        await Read(await Share(_sam, boiler, "priya", "view"));
        note = Assert.Single(await Notes(_priya));
        Assert.Equal(("edit", true, notebook), (Text(note, "access"), note.GetProperty("leaves").GetBoolean(), Text(note, "notebook")));
        await Read(await Share(_sam, boiler, "priya", null));

        // A note of hers in it is his, in that notebook, and both have it.
        var made = await Read(await _priya.PostAsJsonAsync("/api/notes", new { notebook, content = "<h1>P</h1>", sitting = "hers" }));
        Assert.Equal($"{notebook}/P.html", Text(made, "path"));
        var saved = await Read(await Save(_priya, $"/api/notes/shared/page?path={Query(Text(made, "path"))}", "<h1>Paint</h1>", Text(made, "etag"), "hers", 2));
        Assert.False(saved.GetProperty("merged").GetBoolean());
        Assert.Equal($"{notebook}/Paint.html", Text(await Read(await _priya.PostAsync($"/api/notes/name?path={Query(Text(made, "path"))}", null)), "path"));
        Assert.Contains("Notes/Home/Paint.html", (await Notes(_sam)).Select(one => Text(one, "path")));
        // Open in another window under the name it had, it's still that note.
        Assert.Contains("Paint", (await Open(_priya, Text(made, "path"))).Html);

        // Nothing beside the notebook, above it, or hidden in it is reached through it.
        var id = notebook[".shared/".Length..];
        foreach (var reach in new[]
                 {
                     $"{notebook}/../Work/Payroll.html", $"{notebook}/../Loose.html", $"{notebook}/../../Notes/Loose.html", ".shared/Loose.html",
                     $".shared/{id}.html", $"{notebook}/", "Notes/Loose.html", ".shared/../Notes/Loose.html", $"{notebook}//Boiler.html"
                 })
            Assert.True((await _priya.GetAsync($"/api/notes/shared/page?path={Query(reach)}")).StatusCode == HttpStatusCode.NotFound, reach);
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync(
            $"/api/notes/shared/page-file?page={Query($"{notebook}/Boiler.html")}&src={Query("../Loose.html")}")).StatusCode);

        // Out of the notebook, a note is out of what's shared; and the notebook goes by its new name.
        await Read(await _sam.PostAsJsonAsync($"/api/notes/move?path={Query(boiler)}", new { notebook = "Notes/Work" }));
        Assert.Equal(["Paint"], Titles(await Notes(_priya)));
        await Read(await _sam.PostAsJsonAsync("/api/files/rename", new { path = "Notes/Home", name = "House" }));
        books = await Read(await _priya.GetAsync("/api/notes/notebooks"));
        Assert.Equal(("House", notebook), (Text(books.GetProperty("sharedNotebooks")[0], "name"), Text(books.GetProperty("sharedNotebooks")[0], "path")));
        Assert.Equal(["Paint"], Titles(await Notes(_priya, $"&notebook={Query(notebook)}")));

        // Only to look at, nothing can be made in it.
        await Read(await Share(_sam, "Notes/House", "priya", "view"));
        Assert.Equal(HttpStatusCode.Forbidden, (await _priya.PostAsJsonAsync("/api/notes", new { notebook, content = "<h1>Q</h1>" })).StatusCode);
        await Read(await _priya.DeleteAsync($"/api/notes/shared?path={Query(notebook)}"));
        Assert.Empty(await Notes(_priya));
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes?people=true&notebook={Query(notebook)}")).StatusCode);
    }

    [Fact]
    public async Task Notes_straight_in_Evernotes_folder_dont_bring_its_notebooks_with_them()
    {
        var root = await TestHost.UserRootAsync(_sam);
        Directory.CreateDirectory(Path.Combine(root, "Evernote", "Diary"));
        const string page = "<html><head><meta name=\"generator\" content=\"Uncloud, from Evernote\"><title>{0}</title></head><body><h1>{0}</h1></body></html>";
        File.WriteAllText(Path.Combine(root, "Evernote", "Loose.html"), string.Format(page, "Loose"));
        File.WriteAllText(Path.Combine(root, "Evernote", "Diary", "Secret.html"), string.Format(page, "Secret"));
        File.WriteAllBytes(Path.Combine(root, "Evernote", "Diary", "secret.jpg"), [0xFF, 0xD8, 0xFF]);
        await Read(await Share(_sam, "Evernote", "priya", "edit"));
        var note = Assert.Single(await Notes(_priya));
        Assert.Equal("Loose", Text(note, "title"));
        var notebook = Text(note, "notebook");
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page?path={Query($"{notebook}/Diary/Secret.html")}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page-file?page={Query(Text(note, "path"))}&src=Diary/secret.jpg")).StatusCode);
    }

    private static async Task<string> List(HttpClient client, string name, params string[] todos)
    {
        var path = Text(await Read(await client.PostAsJsonAsync("/api/notes/lists", new { name })), "path");
        foreach (var text in todos) await Read(await client.PostAsJsonAsync("/api/notes/todos", new { text, list = path }));
        return path;
    }

    [Fact]
    public async Task A_shared_list_is_in_both_peoples_to_dos_and_either_ticks_it()
    {
        var groceries = await List(_sam, "Groceries", "Milk", "Eggs", "Milk");
        await List(_priya, "House", "Paint");
        await Read(await Share(_sam, groceries, "priya", "edit"));
        Assert.Equal(1, (await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("lists").GetInt32());

        var page = await Todos(_priya);
        Assert.Equal(["Groceries", "House"], Names(page));
        Assert.Equal(["Paint", "Milk", "Eggs", "Milk"], Words(page));
        var list = page.GetProperty("lists")[0];
        Assert.Equal(("sam", "edit", 3, true), (Text(list.GetProperty("owner"), "name"), Text(list, "access"), list.GetProperty("open").GetInt32(), list.GetProperty("isNew").GetBoolean()));
        var theirs = Text(list, "path");
        Assert.DoesNotContain("To-dos/", (await _priya.GetStringAsync("/api/notes/todos?people=true")).Replace("To-dos/House", ""));
        Assert.Equal(["House"], Names(await Read(await _priya.GetAsync("/api/notes/todos"))));

        // Ticked, added to, reworded and given a day by her, as he'd do it.
        var eggs = await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(One(page, "Eggs"), "id")}", new { done = true }));
        Assert.Equal((true, theirs), (eggs.GetProperty("done").GetBoolean(), Text(eggs, "path")));
        var bread = await Read(await _priya.PostAsJsonAsync("/api/notes/todos", new { text = "Bread", list = theirs, day = "2026-12-20", adding = "once" }));
        Assert.Equal(Text(bread, "id"), Text(await Read(await _priya.PostAsJsonAsync("/api/notes/todos", new { text = "Bread", list = theirs, day = "2026-12-20", adding = "once" })), "id"));
        bread = await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(bread, "id")}", new { text = "Rye bread" }));
        Assert.Equal(["Rye bread", "Milk", "Milk"], Words(await Todos(_sam)));
        Assert.Equal(["Rye bread", "Paint", "Milk", "Milk"], Words(await Todos(_priya)));
        Assert.Equal(["Eggs"], Words(await Read(await _priya.GetAsync($"/api/notes/todos/done?people=true&list={Query(theirs)}"))));
        Assert.Equal(["Eggs"], Words(await Read(await _priya.GetAsync("/api/notes/todos/done?people=true"))));

        // One of two alike taken out: the other is known by another id, and hers says whose it is.
        var milk = (await Todos(_priya)).GetProperty("todos").EnumerateArray().First(todo => Text(todo, "text") == "Milk");
        var updated = (await Read(await _priya.DeleteAsync($"/api/notes/todos/{Text(milk, "id")}"))).GetProperty("updatedIds").EnumerateObject().Single();
        Assert.Equal(updated.Value.GetString(), Text(One(await Todos(_priya), "Milk"), "id"));

        // From his list to hers, with its day, and back beside another.
        var moved = await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(bread, "id")}", new { list = "To-dos/House.html" }));
        Assert.Equal(("To-dos/House.html", "2026-12-20", "House"), (Text(moved, "path"), Text(moved, "day"), Text(moved, "list")));
        Assert.Equal(["Milk"], Words(await Todos(_sam)));
        var back = await Read(await _priya.PostAsJsonAsync($"/api/notes/todos/{Text(moved, "id")}/place",
            new { list = theirs, before = Text(One(await Todos(_priya), "Milk"), "id") }));
        Assert.Equal(theirs, Text(back, "path"));
        Assert.Equal(["Rye bread", "Milk"], Words(await Read(await _sam.GetAsync($"/api/notes/lists?path={Query(groceries)}"))));
        Assert.Equal(["Rye bread", "Milk"], Words(await Read(await _priya.GetAsync($"/api/notes/lists?path={Query(theirs)}"))));

        // Renamed by him, it's the same list to her. She can't rename it, delete it, or share it on.
        await Read(await _sam.PatchAsJsonAsync($"/api/notes/lists?path={Query(groceries)}", new { name = "Food" }));
        Assert.Equal((theirs, "Food"), (Text((await Todos(_priya)).GetProperty("lists")[0], "path"), Names(await Todos(_priya))[0]));
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.PatchAsJsonAsync($"/api/notes/lists?path={Query(theirs)}", new { name = "Hers" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.DeleteAsync($"/api/notes/lists?path={Query(theirs)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Share(_priya, theirs, "theo", "edit")).StatusCode);

        // Deleted, it's nobody's, and putting it back doesn't share it again.
        await Read(await _sam.DeleteAsync("/api/notes/lists?path=To-dos%2FFood.html"));
        Assert.Equal(["House"], Names(await Todos(_priya)));
        var entry = (await Read(await _sam.GetAsync("/api/bin"))).GetProperty("entries").EnumerateArray().First(one => Text(one, "path") == "To-dos/Food.html");
        await Read(await _sam.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { Text(entry, "id") } }));
        Assert.Equal(["House"], Names(await Todos(_priya)));
    }

    [Fact]
    public async Task A_list_only_to_look_at_is_left_as_it_is()
    {
        var chores = await List(_sam, "Chores", "Sweep", "Mop");
        await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{Text(One(await Todos(_sam), "Mop"), "id")}", new { day = "2026-12-20" }));
        await List(_priya, "House", "Paint");
        await Read(await Share(_sam, chores, "priya", "view"));
        var page = await Todos(_priya);
        var (sweep, paint, theirs) = (Text(One(page, "Sweep"), "id"), Text(One(page, "Paint"), "id"), Text(page.GetProperty("lists")[0], "path"));
        foreach (var refused in new[]
                 {
                     await _priya.PatchAsJsonAsync($"/api/notes/todos/{sweep}", new { done = true }),
                     await _priya.PatchAsJsonAsync($"/api/notes/todos/{sweep}", new { list = "To-dos/House.html" }),
                     await _priya.PatchAsJsonAsync($"/api/notes/todos/{paint}", new { list = theirs }),
                     await _priya.PostAsJsonAsync($"/api/notes/todos/{sweep}/place", new { day = "2026-12-20" }),
                     await _priya.PostAsJsonAsync($"/api/notes/todos/{paint}/place", new { list = theirs }),
                     await _priya.PostAsJsonAsync("/api/notes/todos", new { text = "Dust", list = theirs }),
                     await _priya.DeleteAsync($"/api/notes/todos/{sweep}")
                 })
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(["Mop", "Sweep"], Words(await Todos(_sam)));
        Assert.Equal(["Mop", "Paint", "Sweep"], Words(await Todos(_priya)));

        // Hers goes ahead of it or after it on its day, and his is as it was.
        var before = await _sam.GetStringAsync($"/api/files/page?path={Query(chores)}");
        var mop = Text(One(page, "Mop"), "id");
        paint = Text(await Read(await _priya.PostAsJsonAsync($"/api/notes/todos/{paint}/place", new { day = "2026-12-20", after = mop })), "id");
        Assert.Equal(before, await _sam.GetStringAsync($"/api/files/page?path={Query(chores)}"));
        // To-dos with no list are no list to share.
        await Read(await _sam.PostAsJsonAsync("/api/notes/todos", new { text = "Loose" }));
        Assert.Equal(HttpStatusCode.NotFound, (await Share(_sam, "To-dos/To-dos.html", "priya", "view")).StatusCode);
    }

    [Fact]
    public async Task An_id_from_one_list_isnt_taken_for_one_in_another()
    {
        var groceries = await List(_sam, "Groceries", "Milk");
        var chores = await List(_sam, "Chores", "Sweep");
        var secret = await List(_sam, "Gifts", "A kite");
        await Read(await Share(_sam, groceries, "priya", "edit"));
        await Read(await Share(_sam, chores, "priya", "view"));
        await List(_priya, "House", "Paint");
        var page = await Todos(_priya);
        var (milk, paint) = (Text(One(page, "Milk"), "id"), Text(One(page, "Paint"), "id"));
        var lists = page.GetProperty("lists").EnumerateArray().ToDictionary(list => Text(list, "name"), list => Text(list, "path"));
        async Task<string[]> Files() => await Task.WhenAll(new[] { groceries, chores, secret }.Select(path => _sam.GetStringAsync($"/api/files/page?path={Query(path)}")));
        var before = await Files();

        // One only to look at, and one in a list that isn't shared at all, each said to be in the one that can be changed.
        var mine = milk[..(milk.IndexOf('.') + 1)];
        var kite = Text(One(await Todos(_sam), "A kite"), "id");
        foreach (var forged in new[] { mine + Text(One(page, "Sweep"), "id").Split('.')[1], mine + kite })
        {
            foreach (var refused in new[]
                     {
                         await _priya.PatchAsJsonAsync($"/api/notes/todos/{forged}", new { done = true }),
                         await _priya.PatchAsJsonAsync($"/api/notes/todos/{forged}", new { text = "Priya’s now" }),
                         await _priya.PatchAsJsonAsync($"/api/notes/todos/{forged}", new { list = "To-dos/House.html" }),
                         await _priya.PatchAsJsonAsync($"/api/notes/todos/{forged}", new { list = lists["Groceries"] }),
                         await _priya.PostAsJsonAsync($"/api/notes/todos/{forged}/place", new { day = "2026-12-20" }),
                         await _priya.PostAsJsonAsync($"/api/notes/todos/{forged}/place", new { list = lists["Groceries"] }),
                         await _priya.DeleteAsync($"/api/notes/todos/{forged}"),
                         // Nor does what's put beside one say whether there is such a one.
                         await _priya.PostAsJsonAsync($"/api/notes/todos/{milk}/place", new { after = forged })
                     })
                Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _priya.PostAsJsonAsync($"/api/notes/todos/{milk}/place", new { after = forged.Split('.')[1] })).StatusCode);
        }
        Assert.Equal(before, await Files());
        Assert.Equal(["Paint"], Words(await Read(await _priya.GetAsync("/api/notes/todos"))));

        // Moved beside what's gone from there meanwhile, it's in the list all the same.
        Assert.Equal(lists["Groceries"], Text(await Read(await _priya.PostAsJsonAsync($"/api/notes/todos/{paint}/place",
            new { list = lists["Groceries"], after = mine + kite })), "path"));
        Assert.Equal(["Milk", "Paint"], Words(await Read(await _sam.GetAsync($"/api/notes/lists?path={Query(groceries)}"))));
        // The one it can be, still can.
        Assert.True((await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{milk}", new { done = true }))).GetProperty("done").GetBoolean());
    }

    [Fact]
    public async Task Asking_again_doesnt_bring_back_what_stopped_being_shared()
    {
        // A copy kept beside a note, which Sam then keeps to himself.
        var path = await Note(_sam, "Trip");
        await Read(await Share(_sam, path, "priya", "edit"));
        var address = Text((await Notes(_priya))[0], "path");
        Task<HttpResponseMessage> Copy() => _priya.PostAsJsonAsync($"/api/notes/shared/page/copy?path={Query(address)}", new { content = "<h1>Trip</h1><p>Mine</p>", sitting = "laptop" });
        var copy = await Read(await Copy());
        Assert.Equal(Text(copy, "path"), Text(await Read(await Copy()), "path"));
        var kept = $"Notes/{Text(copy, "name")}";
        await Read(await Share(_sam, kept, "priya", null));
        var again = await Read(await Copy());
        Assert.Equal((JsonValueKind.Null, Text(copy, "name")), (again.GetProperty("path").ValueKind, Text(again, "name")));
        Assert.Equal(["Trip"], Titles(await Notes(_priya)));
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page?path={Query(Text(copy, "path"))}")).StatusCode);

        // A note made in one notebook, asked for again in another once the first isn't shared any more.
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Work" }));
        await Read(await Share(_sam, "Notes/Home", "priya", "edit"));
        await Read(await Share(_sam, "Notes/Work", "priya", "edit"));
        var books = (await Read(await _priya.GetAsync("/api/notes/notebooks?people=true"))).GetProperty("sharedNotebooks").EnumerateArray()
            .ToDictionary(book => Text(book, "name"), book => Text(book, "path"));
        Task<HttpResponseMessage> Make(string notebook, string words, long number) =>
            _priya.PostAsJsonAsync("/api/notes", new { notebook, content = $"<h1>Plan</h1><p>{words}</p>", sitting = "phone", number });
        var plan = Text(await Read(await Make(books["Home"], "One", 1)), "path");
        Assert.Equal(plan, Text(await Read(await Make(books["Home"], "Two", 2)), "path"));
        await Read(await Share(_sam, "Notes/Home", "priya", null));
        Assert.StartsWith(books["Work"], Text(await Read(await Make(books["Work"], "Three", 3)), "path"));
        Assert.Contains("Two", await _sam.GetStringAsync("/api/files/page?path=Notes%2FHome%2FPlan.html"));
        Assert.Contains("Three", await _sam.GetStringAsync("/api/files/page?path=Notes%2FWork%2FPlan.html"));
    }

    [Fact]
    public async Task A_day_is_in_whatever_order_its_put_in_across_peoples_lists()
    {
        var groceries = await List(_sam, "Groceries");
        await Read(await Share(_sam, groceries, "priya", "edit"));
        var theirs = Text((await Todos(_priya)).GetProperty("lists")[0], "path");
        foreach (var (text, list) in new[] { ("A", (string?)null), ("B", theirs), ("C", null), ("D", theirs) })
            await Read(await _priya.PostAsJsonAsync("/api/notes/todos", new { text, list, day = "2026-12-20" }));
        async Task Put(string text, string after) => await Read(await _priya.PostAsJsonAsync(
            $"/api/notes/todos/{Text(One(await Todos(_priya), text), "id")}/place", new { day = "2026-12-20", after = Text(One(await Todos(_priya), after), "id") }));
        await Put("A", "D");
        await Put("C", "B");
        var order = Words(await Todos(_priya));
        Assert.Equal("B C D A", string.Join(' ', order));
        Assert.Equal("B D", string.Join(' ', Words(await Todos(_sam))));
        // Given a day by being put on it.
        await Read(await _priya.PostAsJsonAsync("/api/notes/todos", new { text = "E", list = theirs }));
        await Put("E", "B");
        Assert.Equal("B E C D A", string.Join(' ', Words(await Todos(_priya))));
        Assert.Equal("2026-12-20", Text(One(await Todos(_sam), "E"), "day"));
    }

    [Fact]
    public async Task One_of_a_repeating_to_do_in_a_shared_list_is_moved_by_itself()
    {
        var house = await List(_sam, "House");
        await Read(await _sam.PostAsJsonAsync("/api/notes/todos", new { text = "Bins", list = house, day = "2026-12-16", repeat = "FREQ=WEEKLY;BYDAY=WE" }));
        await List(_priya, "Mine", "Paint");
        await Read(await Share(_sam, house, "priya", "edit"));
        var page = await Todos(_priya, "&today=2026-12-16");
        Assert.True(page.GetProperty("turns").GetBoolean());

        // Dragged to the Friday by Priya, it's only this one that's then, for both of them.
        var moved = await Read(await _priya.PostAsJsonAsync($"/api/notes/todos/{Text(One(page, "Bins"), "id")}/place", new { day = "2026-12-18", today = "2026-12-16" }));
        Assert.Equal(("2026-12-18", "2026-12-16", "2026-12-23"), (Text(moved, "day"), Text(moved, "turn"), Text(moved, "next")));
        var his = One(await Todos(_sam, "&today=2026-12-16"), "Bins");
        Assert.Equal(("2026-12-18", "2026-12-16"), (Text(his, "day"), Text(his, "turn")));

        // In another person's list it's still that one's turn, and it comes back when it would have.
        moved = await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(moved, "id")}", new { list = "To-dos/Mine.html", today = "2026-12-16" }));
        Assert.Equal(("2026-12-18", "2026-12-16", "To-dos/Mine.html"), (Text(moved, "day"), Text(moved, "turn"), Text(moved, "path")));
        moved = await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(moved, "id")}", new { list = Text(page.GetProperty("lists")[0], "path"), today = "2026-12-16" }));
        await Read(await _priya.PatchAsJsonAsync($"/api/notes/todos/{Text(moved, "id")}", new { done = true, today = "2026-12-18" }));
        Assert.Equal("2026-12-23", Text(One(await Todos(_sam, "&today=2026-12-18"), "Bins"), "day"));
    }

    [Fact]
    public async Task An_older_editor_of_a_shared_note_keeps_whose_turn_a_to_do_is()
    {
        const string line = "<ul><li data-checked=\"false\" data-day=\"2026-12-18\" data-repeat=\"FREQ=WEEKLY;BYDAY=WE\"{0}><p>Bins</p></li></ul>";
        var path = (await Read(await _sam.PostAsJsonAsync("/api/notes", new
            { content = "<h1>House</h1>" + string.Format(line, " data-turn=\"2026-12-16\""), supportsTaskPlans = true, supportsTaskTurns = true }))).GetProperty("path").GetString()!;
        await Read(await Share(_sam, path, "priya", "edit"));
        var address = Text((await Notes(_priya))[0], "path");
        var (html, tag, _) = await Open(_priya, address);
        Assert.Contains("data-turn=\"2026-12-16\"", html);
        // It doesn't say it knows of them, and what it sends has lost it.
        await Read(await Save(_priya, $"/api/notes/shared/page?path={Query(address)}", "<h1>House</h1>" + string.Format(line, "") + "<p>More</p>", tag));
        var now = await _sam.GetStringAsync($"/api/files/page?path={Query(path)}");
        Assert.Contains("More", now);
        Assert.Contains("data-turn", now);
    }

    [Fact]
    public async Task An_older_editor_of_a_shared_note_cannot_strip_table_widths()
    {
        const string sized = "<table><tbody><tr><td data-colwidth=\"120\"><p>Cost</p></td></tr></tbody></table>";
        var path = await Note(_sam, "Table", rest: sized);
        await Read(await Share(_sam, path, "priya", "edit"));
        var address = Text((await Notes(_priya))[0], "path");
        var (html, tag, page) = await Open(_priya, address);
        Assert.True(page.GetProperty("supportsColumnWidths").GetBoolean());
        var content = "<h1>Table</h1>" + sized.Replace(" data-colwidth=\"120\"", "") + "<p>More</p>";
        var refused = await Save(_priya, $"/api/notes/shared/page?path={Query(address)}", content, tag);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(html, (await Open(_priya, address)).Html);
    }

    [Fact]
    public async Task Lists_are_put_away_and_in_order_by_each_for_themselves()
    {
        var food = await List(_sam, "Food", "Milk");
        await List(_sam, "Garden");
        await List(_priya, "Alps", "Boots");
        await List(_priya, "Zoo");
        await Read(await Share(_sam, food, "priya", "edit"));
        var theirs = Text((await Todos(_priya)).GetProperty("lists").EnumerateArray().Single(list => list.GetProperty("owner").ValueKind != JsonValueKind.Null), "path");
        Assert.Equal(["Alps", "Food", "Zoo"], Names(await Todos(_priya)));
        await Read(await _priya.PostAsJsonAsync($"/api/notes/lists/place?path={Query(theirs)}", new { after = "To-dos/Zoo.html" }));
        Assert.Equal(["Alps", "Zoo", "Food"], Names(await Todos(_priya)));
        await Read(await _priya.PostAsJsonAsync("/api/notes/lists/place?path=To-dos%2FAlps.html", new { after = theirs }));
        Assert.Equal(["Zoo", "Food", "Alps"], Names(await Todos(_priya)));
        Assert.Equal(["Food", "Garden"], Names(await Todos(_sam)));

        await Read(await _priya.PostAsJsonAsync($"/api/notes/lists/archive?path={Query(theirs)}", new { archived = true }));
        var page = await Todos(_priya);
        Assert.Equal((2, "Food", "Boots"), (Names(page).Length, Names(page, "archived").Single(), Words(page).Single()));
        Assert.Equal(["Food", "Garden"], Names(await Todos(_sam)));
        Assert.Equal(["Milk"], Words(await Read(await _priya.GetAsync($"/api/notes/lists?path={Query(theirs)}"))));
        await Read(await _priya.PostAsJsonAsync($"/api/notes/lists/archive?path={Query(theirs)}", new { archived = false }));

        // Put away by whoever's it is, she has it out still, and can go on adding to it.
        await Read(await _sam.PostAsJsonAsync($"/api/notes/lists/archive?path={Query(food)}", new { archived = true }));
        Assert.Equal(["Zoo", "Food", "Alps"], Names(await Todos(_priya)));
        await Read(await _priya.PostAsJsonAsync("/api/notes/todos", new { text = "Eggs", list = theirs }));
        Assert.Equal(["Milk", "Eggs"], Words(await Read(await _sam.GetAsync($"/api/notes/lists?path={Query(food)}"))));
        Assert.Empty(Words(await Todos(_sam)));
    }

    [Fact]
    public async Task Everybodys_come_a_page_at_a_time_with_none_left_out_or_twice()
    {
        var at = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        async Task Make(HttpClient client, string name, int minutes)
        {
            var root = Path.Combine(await TestHost.UserRootAsync(client), "Notes");
            Directory.CreateDirectory(root);
            var file = Path.Combine(root, name + ".html");
            File.WriteAllText(file, $"<html><head><title>{name}</title></head><body><p>{name}</p></body></html>");
            File.SetLastWriteTimeUtc(file, at.AddMinutes(minutes));
        }
        // Several from the same moment, of three people's.
        foreach (var (client, name) in new[] { (_sam, "S"), (_theo, "T"), (_priya, "P") })
            for (var index = 0; index < 6; index++) await Make(client, $"{name}{index}", index / 3);
        for (var index = 0; index < 6; index++)
        {
            await Read(await Share(_sam, $"Notes/S{index}.html", "priya", "view"));
            await Read(await Share(_theo, $"Notes/T{index}.html", "priya", "view"));
        }
        var whole = Titles(await Notes(_priya));
        Assert.Equal(18, whole.Distinct().Count());
        foreach (var limit in new[] { 1, 4, 5, 17 })
        {
            var seen = new List<string>();
            string? next = null;
            do
            {
                var page = await Read(await _priya.GetAsync($"/api/notes?people=true&limit={limit}{(next is null ? "" : $"&before={Query(next)}")}"));
                seen.AddRange(Titles(page.GetProperty("notes").EnumerateArray()));
                next = page.GetProperty("next").GetString();
            } while (next is not null && seen.Count < 40);
            Assert.Equal(whole, seen);
        }
    }

    [Fact]
    public async Task Nothing_is_shared_by_or_with_somebody_whos_turned_off_or_gone()
    {
        var path = await Note(_theo, "Band");
        await Read(await Share(_theo, path, "priya", "edit"));
        await Read(await Share(_theo, path, "sam", "view"));
        var address = Text((await Notes(_priya))[0], "path");
        // That address is Priya's, and nobody else's.
        Assert.Equal(HttpStatusCode.NotFound, (await _sam.GetAsync($"/api/notes/shared/page?path={Query(address)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _sam.DeleteAsync($"/api/notes/shared?path={Query(address)}")).StatusCode);
        Assert.Single(await Notes(_priya));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.Anonymous().GetAsync($"/api/notes/shared/page?path={Query(address)}")).StatusCode);
        // Nor can anybody share what isn't theirs, or with themselves.
        Assert.Equal(HttpStatusCode.NotFound, (await Share(_priya, path, "sam", "view")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Share(_theo, path, "theo", "view")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Share(_theo, path, "priya", "own")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Share(_theo, "Notes", "priya", "view")).StatusCode);

        await Read(await _sam.PatchAsJsonAsync($"/api/users/{Id("theo")}", new { disabled = true }));
        Assert.Empty(await Notes(_priya));
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page?path={Query(address)}")).StatusCode);
        Assert.Equal(0, (await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32());
        await Read(await _sam.PatchAsJsonAsync($"/api/users/{Id("theo")}", new { disabled = false }));
        Assert.Single(await Notes(_priya));
        var gone = Id("theo");
        await Read(await _sam.DeleteAsync($"/api/users/{gone}"));
        Assert.Empty(await Notes(_priya));
        Assert.Empty(_host.Services.GetRequiredService<NoteShares>().By(gone));
    }

    [Fact]
    public async Task A_notebook_is_renamed_for_everybody_who_has_it_and_only_by_its_owner()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        var boiler = await Note(_sam, "Boiler", "Notes/Home");
        await Read(await Share(_sam, "Notes/Home", "priya", "edit"));
        await Read(await Share(_sam, boiler, "theo", "view"));
        var link = await Read(await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { "Notes/Home" }, access = "view" }));
        var address = Text(Assert.Single(await Notes(_priya)), "path");
        await Read(await _priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(address)}", new { favorite = true }));
        var (_, tag, _) = await Open(_priya, address);

        var book = await Read(await _sam.PatchAsJsonAsync($"/api/notes/notebooks?path={Query("Notes/Home")}", new { name = "House" }));
        Assert.Equal(("Notes/House", "House", true, true), (Text(book, "path"), Text(book, "name"),
            book.GetProperty("shared").GetBoolean(), book.GetProperty("withPeople").GetBoolean()));

        // It's the same one to Priya, at the same address, under its new name; and what's open there goes on being saved.
        var theirs = (await Read(await _priya.GetAsync("/api/notes/notebooks?people=true"))).GetProperty("sharedNotebooks")[0];
        Assert.Equal("House", Text(theirs, "name"));
        var note = Assert.Single(await Notes(_priya));
        Assert.Equal((address, true), (Text(note, "path"), note.GetProperty("favorite").GetBoolean()));
        await Read(await Save(_priya, $"/api/notes/shared/page?path={Query(address)}", "<h1>Boiler</h1><p>Serviced.</p>", tag));
        Assert.Equal("Serviced.", Text(Assert.Single(await Notes(_theo)), "words"));
        Assert.Equal("Notes/House", Assert.Single(_host.Services.GetRequiredService<ShareLinks>().List(Id("sam"))).Paths.Single());

        foreach (var path in new[] { Text(theirs, "path"), "Notes/House" })
            Assert.Equal(HttpStatusCode.NotFound, (await _priya.PatchAsJsonAsync($"/api/notes/notebooks?path={Query(path)}", new { name = "Mine" })).StatusCode);
        Assert.Equal("House", Text((await Read(await _sam.GetAsync("/api/notes/notebooks"))).GetProperty("notebooks")[0], "name"));
    }

    [Fact]
    public async Task What_its_owner_moves_out_of_Notes_isnt_there_until_its_back()
    {
        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Home" }));
        await Note(_sam, "Boiler", "Notes/Home");
        var maine = await Note(_sam, "Summer in Maine");
        await Read(await Share(_sam, "Notes/Home", "priya", "view"));
        await Read(await Share(_sam, maine, "priya", "edit"));
        async Task<(int New, string[] Notes, int Books, bool Any)> Has()
        {
            var books = await Read(await _priya.GetAsync("/api/notes/notebooks?people=true"));
            return ((await Read(await _priya.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32(),
                Titles(await Notes(_priya)).Order().ToArray(), books.GetProperty("sharedNotebooks").GetArrayLength(), books.GetProperty("anyShared").GetBoolean());
        }
        var before = await Has();
        Assert.Equal((2, 1, true), (before.New, before.Books, before.Any));
        Assert.Equal(["Boiler", "Summer in Maine"], before.Notes);
        var address = Text((await Notes(_priya)).Single(note => Text(note, "title") == "Summer in Maine"), "path");

        // A count of something new that's nowhere to be looked at could never be cleared.
        await Read(await _sam.PostAsJsonAsync("/api/files/folder", new { path = "", name = "Old" }));
        await Read(await _sam.PostAsJsonAsync("/api/files/move", new { paths = new[] { "Notes/Home", maine }, destination = "Old" }));
        var moved = await Has();
        Assert.Equal((0, 0, false), (moved.New, moved.Books, moved.Any));
        Assert.Empty(moved.Notes);
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/notes/shared/page?path={Query(address)}")).StatusCode);

        await Read(await _sam.PostAsJsonAsync("/api/files/move", new { paths = new[] { "Old/Home", "Old/Summer in Maine.html" }, destination = "Notes" }));
        var back = await Has();
        Assert.Equal((2, 1, true), (back.New, back.Books, back.Any));
        Assert.Equal(before.Notes, back.Notes);
    }

    [Fact]
    public void A_notebook_shared_before_it_was_kept_where_from_is_in_files_too()
    {
        var config = Directory.CreateDirectory(Path.Combine(_temporary, "Before")).FullName;
        using (var connection = new ControlDatabase(config).Open())
        using (var command = connection.CreateCommand())
        {
            // As version 21 had it.
            command.CommandText = """
                ALTER TABLE note_shares DROP COLUMN in_files;
                INSERT INTO users(id, username, display_name, password_hash, is_admin, created_at) VALUES
                    ('ada', 'ada', 'Ada', 'x', 1, '2026-12-01T00:00:00+00:00'), ('bo', 'bo', 'Bo', 'x', 0, '2026-12-01T00:00:00+00:00');
                INSERT INTO note_shares(id, owner_id, person_id, path, kind, access, created_at) VALUES
                    ('a', 'ada', 'bo', 'Notion/Uncloud', 'notebook', 'edit', '2026-12-19T00:00:00+00:00'),
                    ('b', 'ada', 'bo', 'Notion', 'notebook', 'view', '2026-12-19T00:00:01+00:00'),
                    ('c', 'ada', 'bo', 'Notes/Gifts.html', 'note', 'view', '2026-12-19T00:00:02+00:00');
                PRAGMA user_version = 21;
                """;
            command.ExecuteNonQuery();
        }
        var shares = new NoteShares(new ControlDatabase(config));
        Assert.Equal([("Notion/Uncloud", true), ("Notion", false), ("Notes/Gifts.html", false)],
            shares.With("bo").Select(share => (share.Path, share.InFiles is not null)).ToArray());
        // Changed from Notes it stays there, and from My files it comes to be.
        Assert.NotNull(shares.Share("ada", "bo", "Notion/Uncloud", NoteShareKind.Notebook, ShareAccess.View).InFiles);
        Assert.NotNull(shares.Share("ada", "bo", "Notes/Gifts.html", NoteShareKind.Note, ShareAccess.View, files: true).InFiles);
        // Moving the legacy import root must not turn its notes-only permission into access to all the files in it.
        shares.Follow("ada", [new EditedEntry("Notion", "Old import"), new EditedEntry("Old import/Uncloud", "Uncloud")]);
        Assert.Null(Assert.Single(shares.With("bo"), share => share.Path == "Old import").InFiles);
        Assert.NotNull(Assert.Single(shares.With("bo"), share => share.Path == "Uncloud").InFiles);
    }

    [Fact]
    public void Shares_go_with_what_they_are_of()
    {
        var shares = _host.Services.GetRequiredService<NoteShares>();
        var (sam, priya) = (Id("sam"), Id("priya"));
        shares.Share(sam, priya, "Notes/Home", NoteShareKind.Notebook, ShareAccess.View);
        shares.Share(sam, priya, "Notes/Home 2/a.html", NoteShareKind.Note, ShareAccess.View);
        shares.Share(sam, priya, "Notes/Away/b.html", NoteShareKind.Note, ShareAccess.Edit);
        shares.Mark(priya, sam, "Notes/Home/c.html", favorite: true);
        // Onto the name of one that's still said to be shared, though nothing's there any more.
        shares.Follow(sam, [new EditedEntry("Notes/Home", "Notes/House"), new EditedEntry("Notes/Away/b.html", "Notes/Home 2/a.html")]);
        Assert.Equal([("Notes/Home 2/a.html", ShareAccess.Edit), ("Notes/House", ShareAccess.View)],
            shares.With(priya).Select(share => (share.Path, share.Access)).Order());
        Assert.Equal("Notes/House/c.html", Assert.Single(shares.Marks(priya)).Path);
        Assert.Equal("Notes/House/c.html", shares.Moved(sam, "Notes/Home/c.html"));
        Assert.Null(shares.Moved(sam, "Notes/Home 2/c.html"));
        shares.Forget(sam, ["Notes/House"]);
        Assert.Equal("Notes/Home 2/a.html", Assert.Single(shares.With(priya)).Path);
        Assert.Empty(shares.Marks(priya));

        // A note's own folder goes with it, and isn't that of another note called the same once it's gone.
        shares.Own(sam, ["Notion/Home/Plan", "Notion/Home/Trip"]);
        shares.Follow(sam, [new EditedEntry("Notion/Home", "Notion/House")]);
        Assert.True(shares.Owns(sam, "Notion/House/Plan") && !shares.Owns(sam, "Notion/Home/Plan") && !shares.Owns(priya, "Notion/House/Plan"));
        shares.Forget(sam, ["Notion/House/Plan.html"]);
        Assert.True(!shares.Owns(sam, "Notion/House/Plan") && shares.Owns(sam, "Notion/House/Trip"));
    }
}
