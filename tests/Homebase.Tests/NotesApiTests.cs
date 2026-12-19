using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Homebase.Tests;

/// <summary>
/// /api/notes (docs/notes.md): what the apps ask of notes and to-dos, and what nobody else can. Each person's are their
/// own; a shared link reaches what it shares and lets an editor type in it, and nothing more; and links and comments stay
/// with a note wherever it goes.
/// </summary>
public sealed class NotesApiTests : IAsyncLifetime
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private TestHost _host = null!;
    private HttpClient _sam = null!;

    public async Task InitializeAsync()
    {
        _host = new TestHost(Path.Combine(_temporary, "config"));
        _sam = await _host.SignUpAsync("sam");
        await TestHost.SetHostRootAsync(_sam, Directory.CreateDirectory(Path.Combine(_temporary, "files")).FullName);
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

    private static string Query(string path) => Uri.EscapeDataString(path);

    private static string Line(string words, string? day = null) =>
        $"<li data-checked=\"false\"{(day is null ? "" : $" data-day=\"{day}\"")}><p>{words}</p></li>";

    private async Task<(string Path, string Tag)> Note(string content, string? notebook = null, string? sitting = null)
    {
        var made = await Read(await _sam.PostAsJsonAsync("/api/notes", new { notebook, content, sitting }));
        return (made.GetProperty("path").GetString()!, made.GetProperty("etag").GetString()!);
    }

    private static async Task<HttpResponseMessage> Save(HttpClient client, string address, string content, string tag, string? sitting, long number)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = JsonContent.Create(new { content, sitting, number }) };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        return await client.SendAsync(request);
    }

    private async Task<string> Share(string path, string access) =>
        (await Read(await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { path }, access }))).GetProperty("url").GetString()!.Split('/')[^1];

    private static HttpContent Picture()
    {
        var content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    [Fact]
    public async Task A_note_is_made_typed_in_listed_and_found()
    {
        var empty = await Read(await _sam.GetAsync("/api/notes"));
        Assert.Equal((0, JsonValueKind.Null, 0),
            (empty.GetProperty("notes").GetArrayLength(), empty.GetProperty("next").ValueKind, empty.GetProperty("reading").GetInt32()));

        await Read(await _sam.PostAsJsonAsync("/api/notes/notebooks", new { name = "Travel" }));
        var (path, tag) = await Note("<h1>L</h1>", "Notes/Travel", "laptop");
        Assert.Equal("Notes/Travel/L.html", path);
        var picture = await Read(await _sam.PostAsync($"/api/notes/pictures?path={Query(path)}&name=tram.jpg", Picture()));
        Assert.Equal(("Notes/Travel/L files/tram.jpg", "L%20files/tram.jpg"),
            (picture.GetProperty("path").GetString(), picture.GetProperty("src").GetString()));

        var saving = await Save(_sam, $"/api/files/page?path={Query(path)}",
            $"<h1>Lisbon in March</h1><p>Ana has the keys.<img src=\"{picture.GetProperty("src").GetString()}\"/></p>", tag, "laptop", 1);
        var saved = await Read(saving);
        Assert.False(saved.GetProperty("merged").GetBoolean());
        Assert.Equal(saving.Headers.ETag!.ToString(), saved.GetProperty("etag").GetString());

        // An editor left open asks whether it's still what it has.
        async Task<HttpResponseMessage> Look(string held)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/files/page?path={Query(path)}");
            request.Headers.TryAddWithoutValidation("If-None-Match", held);
            return await _sam.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.NotModified, (await Look(saved.GetProperty("etag").GetString()!)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Look(tag)).StatusCode);

        var named = await Read(await _sam.PostAsync($"/api/notes/name?path={Query(path)}", null));
        Assert.Equal("Notes/Travel/Lisbon in March.html", named.GetProperty("path").GetString());
        var found = (await Read(await _sam.GetAsync("/api/notes?q=keys&notebook=Notes%2FTravel"))).GetProperty("notes")[0];
        Assert.Equal(("Lisbon in March", "Ana has the keys.", "Notes/Travel", "uncloud", true, false, false),
            (found.GetProperty("title").GetString(), found.GetProperty("words").GetString(), found.GetProperty("notebook").GetString(),
                found.GetProperty("kind").GetString(), found.GetProperty("editable").GetBoolean(), found.GetProperty("shared").GetBoolean(),
                found.GetProperty("conflict").GetBoolean()));
        var books = await Read(await _sam.GetAsync("/api/notes/notebooks"));
        Assert.Equal(("Travel", "notes", 1), (books.GetProperty("notebooks")[0].GetProperty("name").GetString(),
            books.GetProperty("notebooks")[0].GetProperty("from").GetString(), books.GetProperty("notebooks")[0].GetProperty("notes").GetInt32()));

        Assert.Equal("Notes/Lisbon in March.html", (await Read(await _sam.PostAsJsonAsync(
            $"/api/notes/move?path={Query("Notes/Travel/Lisbon in March.html")}", new { notebook = (string?)null }))).GetProperty("path").GetString());
        await Read(await _sam.DeleteAsync($"/api/notes?path={Query("Notes/Lisbon in March.html")}"));
        Assert.Equal(0, (await Read(await _sam.GetAsync("/api/notes"))).GetProperty("notes").GetArrayLength());
        Assert.Equal(2, (await Read(await _sam.GetAsync("/api/bin"))).GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task To_dos_are_added_changed_ticked_and_deleted()
    {
        var house = await Read(await _sam.PostAsJsonAsync("/api/notes/lists", new { name = "House" }));
        var list = house.GetProperty("path").GetString()!;
        var plumber = await Read(await _sam.PostAsJsonAsync("/api/notes/todos", new { text = "Call the plumber", day = "2026-12-16", list }));
        Assert.Equal(("2026-12-16", "House", JsonValueKind.Null, false), (plumber.GetProperty("day").GetString(), plumber.GetProperty("list").GetString(),
            plumber.GetProperty("note").ValueKind, plumber.GetProperty("done").GetBoolean()));
        var id = plumber.GetProperty("id").GetString();
        // Sent twice, having never heard the first time.
        foreach (var _ in new[] { 1, 2 })
            await Read(await _sam.PostAsJsonAsync("/api/notes/todos", new { text = "Sand the door", list, adding = "once" }));
        var door = Assert.Single((await Read(await _sam.GetAsync("/api/notes/todos"))).GetProperty("todos").EnumerateArray(),
            todo => todo.GetProperty("text").GetString() == "Sand the door");
        await Read(await _sam.DeleteAsync($"/api/notes/todos/{door.GetProperty("id").GetString()}"));

        var changed = await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{id}", new { day = (string?)null }));
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("day").ValueKind);
        changed = await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{id}", new { done = true }));
        Assert.True(changed.GetProperty("done").GetBoolean());
        Assert.Equal("Call the plumber", changed.GetProperty("text").GetString());

        Assert.Equal(0, (await Read(await _sam.GetAsync("/api/notes/todos"))).GetProperty("todos").GetArrayLength());
        var today = await Read(await _sam.GetAsync($"/api/notes/todos?since={Query(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"))}"));
        Assert.Equal(1, today.GetProperty("todos").GetArrayLength());
        Assert.Equal((false, 0), (today.GetProperty("lists")[0].GetProperty("shared").GetBoolean(), today.GetProperty("lists")[0].GetProperty("open").GetInt32()));
        Assert.Equal(1, (await Read(await _sam.GetAsync("/api/notes/todos/done"))).GetProperty("todos").GetArrayLength());

        foreach (var unclear in new object[] { new { day = "someday" }, new { done = "yes" }, new { colour = "red" }, new[] { 1 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await _sam.PatchAsJsonAsync($"/api/notes/todos/{id}", unclear)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _sam.PostAsJsonAsync("/api/notes/todos", new { text = "x", day = "soon", list })).StatusCode);

        await Read(await _sam.DeleteAsync($"/api/notes/todos/{id}"));
        Assert.Equal(HttpStatusCode.NotFound, (await _sam.DeleteAsync($"/api/notes/todos/{id}")).StatusCode);
        Assert.Equal("To-dos/Home.html",
            (await Read(await _sam.PatchAsJsonAsync($"/api/notes/lists?path={Query(list)}", new { name = "Home" }))).GetProperty("path").GetString());
        await Read(await _sam.DeleteAsync($"/api/notes/lists?path={Query("To-dos/Home.html")}"));
        Assert.Equal(0, (await Read(await _sam.GetAsync("/api/notes/todos"))).GetProperty("lists").GetArrayLength());
    }

    [Fact]
    public async Task A_to_do_has_a_time_comes_back_and_is_put_in_order_and_a_list_is_put_away()
    {
        async Task<JsonElement> Post(string address, object body) => await Read(await _sam.PostAsJsonAsync(address, body));
        async Task<JsonElement> Todos() => await Read(await _sam.GetAsync("/api/notes/todos?since=2026-01-01T00:00:00Z&today=2026-12-16"));
        static string[] Words(JsonElement page) => page.GetProperty("todos").EnumerateArray().Select(todo => todo.GetProperty("text").GetString()!).ToArray();

        var bins = await Post("/api/notes/todos", new { text = "Bins", day = "2026-12-16", time = "19:00", repeat = "FREQ=WEEKLY;BYDAY=WE" });
        Assert.Equal(("19:00", "FREQ=WEEKLY;BYDAY=WE"), (bins.GetProperty("time").GetString(), bins.GetProperty("repeat").GetString()));
        await Post("/api/notes/todos", new { text = "Parcel", day = "2026-12-16" });
        Assert.Equal(["Bins", "Parcel"], Words(await Todos()));
        Assert.Equal("2026-12-23", (await Todos()).GetProperty("todos")[0].GetProperty("next").GetString());
        var id = (await Todos()).GetProperty("todos")[1].GetProperty("id").GetString();
        await Post($"/api/notes/todos/{id}/place", new { day = "2026-12-16", before = bins.GetProperty("id").GetString(), today = "2026-12-16" });
        Assert.Equal(["Parcel", "Bins"], Words(await Todos()));

        var ticked = await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{bins.GetProperty("id").GetString()}", new { done = true, today = "2026-12-16" }));
        Assert.Equal(JsonValueKind.Null, ticked.GetProperty("repeat").ValueKind);
        Assert.Equal(["Parcel", "Bins", "Bins"], Words(await Todos()));
        foreach (var wrong in new object[] { new { time = "7pm" }, new { repeat = "often" }, new { today = "now" }, new { order = 1 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await _sam.PatchAsJsonAsync($"/api/notes/todos/{id}", wrong)).StatusCode);

        // Moved by itself, which an app can tell the host can do, and then all of them.
        Assert.True((await Todos()).GetProperty("turns").GetBoolean());
        var rent = await Post("/api/notes/todos", new { text = "Rent", day = "2026-12-23", repeat = "FREQ=MONTHLY;BYMONTHDAY=23" });
        async Task<(string?, string?)> Moves(object change)
        {
            var now = await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{rent.GetProperty("id").GetString()}", change));
            return (now.GetProperty("turn").GetString(), now.GetProperty("next").GetString());
        }
        Assert.Equal(("2026-12-23", "2027-01-23"), await Moves(new { day = "2026-12-21", turn = "2026-12-23", today = "2026-12-16" }));
        Assert.Equal((null, "2027-01-21"), await Moves(new { repeat = "FREQ=MONTHLY;BYMONTHDAY=21", turn = (string?)null, today = "2026-12-16" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await _sam.PatchAsJsonAsync($"/api/notes/todos/{id}", new { turn = "then" })).StatusCode);
        await Read(await _sam.DeleteAsync($"/api/notes/todos/{rent.GetProperty("id").GetString()}"));

        var party = (await Post("/api/notes/lists", new { name = "Party" })).GetProperty("path").GetString()!;
        await Post("/api/notes/todos", new { text = "Cake", list = party });
        await Post($"/api/notes/lists/place?path={Query(party)}", new { after = (string?)null });
        await Post($"/api/notes/lists/archive?path={Query(party)}", new { archived = true });
        var page = await Todos();
        Assert.Equal(("To-dos", true), (page.GetProperty("lists")[0].GetProperty("name").GetString(), page.GetProperty("lists")[0].GetProperty("noList").GetBoolean()));
        Assert.Equal("Party", page.GetProperty("archived")[0].GetProperty("name").GetString());
        Assert.DoesNotContain("Cake", Words(page));
        Assert.Equal(["Cake"], Words(await Read(await _sam.GetAsync($"/api/notes/lists?path={Query(party)}"))));
        await Post($"/api/notes/lists/archive?path={Query(party)}", new { archived = false });
        Assert.Contains("Cake", Words(await Todos()));

        var (note, tag) = await Note("<h1>Boiler</h1>", sitting: "laptop");
        await Post($"/api/notes/favorite?path={Query(note)}", new { favorite = true });
        var favorite = Assert.Single((await Read(await _sam.GetAsync("/api/notes?favorites=true"))).GetProperty("notes").EnumerateArray());
        Assert.Equal((note, true), (favorite.GetProperty("path").GetString(), favorite.GetProperty("favorite").GetBoolean()));
        // Open in an editor all the while, which ticks one that repeats, where it's still Wednesday.
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Query(note)}")
        {
            Content = JsonContent.Create(new
            {
                content = "<h1>Boiler</h1><ul><li data-checked=\"true\" data-day=\"2026-12-16\" data-repeat=\"FREQ=DAILY\" data-done=\"2026-12-17T03:00:00Z\"><p>Check it</p></li></ul>",
                sitting = "laptop", number = 2, today = "2026-12-16"
            })
        };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.True((await Read(await _sam.SendAsync(request))).GetProperty("merged").GetBoolean());
        Assert.Equal("2026-12-17", (await Todos()).GetProperty("todos").EnumerateArray()
            .Single(todo => todo.GetProperty("text").GetString() == "Check it" && !todo.GetProperty("done").GetBoolean()).GetProperty("day").GetString());
    }

    [Fact]
    public async Task Nobody_reaches_anybody_elses_notes()
    {
        var (path, _) = await Note($"<h1>Trip</h1><ul>{Line("Pack", "2026-12-15")}</ul>");
        var todo = (await Read(await _sam.GetAsync("/api/notes/todos"))).GetProperty("todos")[0].GetProperty("id").GetString();
        var priya = await _host.AddUserAsync(_sam, "priya");
        Assert.Equal(0, (await Read(await priya.GetAsync("/api/notes"))).GetProperty("notes").GetArrayLength());
        Assert.Equal(0, (await Read(await priya.GetAsync("/api/notes/todos"))).GetProperty("todos").GetArrayLength());
        var samId = Path.GetFileName(await TestHost.UserRootAsync(_sam));
        foreach (var reach in new[] { path, $"../{samId}/{path}", $"/{samId}/{path}" })
        {
            Assert.False((await priya.DeleteAsync($"/api/notes?path={Query(reach)}")).IsSuccessStatusCode);
            Assert.False((await priya.PostAsync($"/api/notes/name?path={Query(reach)}", null)).IsSuccessStatusCode);
            Assert.False((await priya.PostAsJsonAsync($"/api/notes/favorite?path={Query(reach)}", new { favorite = true })).IsSuccessStatusCode);
            Assert.False((await priya.PostAsJsonAsync($"/api/notes/lists/archive?path={Query(reach)}", new { archived = true })).IsSuccessStatusCode);
            Assert.False((await priya.PostAsJsonAsync($"/api/notes/lists/place?path={Query(reach)}", new { after = (string?)null })).IsSuccessStatusCode);
            Assert.Equal(0, (await Read(await priya.GetAsync($"/api/notes/lists?path={Query(reach)}"))).GetProperty("todos").GetArrayLength());
            Assert.False((await priya.PostAsync($"/api/notes/pictures?path={Query(reach)}&name=a.jpg", Picture())).IsSuccessStatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await priya.PatchAsJsonAsync($"/api/notes/todos/{todo}", new { done = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await priya.PostAsJsonAsync($"/api/notes/todos/{todo}/place", new { day = "2026-12-15" })).StatusCode);

        // Signed in as somebody else since by another tab, a page still saving as the one before is told so.
        var late = new HttpRequestMessage(HttpMethod.Post, "/api/notes") { Content = JsonContent.Create(new { content = "<h1>Sam’s</h1>" }) };
        late.Headers.Add("X-Homebase-User", "sam");
        Assert.Equal(HttpStatusCode.Unauthorized, (await priya.SendAsync(late)).StatusCode);
        Assert.Empty((await Read(await priya.GetAsync("/api/notes"))).GetProperty("notes").EnumerateArray());

        var nobody = _host.Anonymous();
        foreach (var address in new[] { "/api/notes", "/api/notes/notebooks", "/api/notes/todos", "/api/notes/todos/done" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.PostAsJsonAsync("/api/notes", new { content = "" })).StatusCode);
        // A change another website had a browser make doesn't carry the header Uncloud's own pages do.
        var elsewhere = new HttpRequestMessage(HttpMethod.Post, "/api/notes") { Content = JsonContent.Create(new { content = "" }) };
        elsewhere.Headers.Add("X-Homebase-Request", "0");
        _sam.DefaultRequestHeaders.Remove("X-Homebase-Request");
        Assert.Equal(HttpStatusCode.Forbidden, (await _sam.SendAsync(elsewhere)).StatusCode);
        Assert.Single((await Read(await _sam.GetAsync("/api/notes"))).GetProperty("notes").EnumerateArray());
    }

    private static HttpContent Pdf() => new ByteArrayContent("%PDF-1.7"u8.ToArray());

    [Fact]
    public async Task Files_are_attached_to_a_note_from_a_computer_or_out_of_My_files()
    {
        var (path, tag) = await Note("<h1>Trip</h1>");
        var added = await Read(await _sam.PostAsync($"/api/notes/files?path={Query(path)}&name={Query("Boarding passes.pdf")}", Pdf()));
        Assert.Equal(("Notes/Trip files/Boarding passes.pdf", "Trip%20files/Boarding%20passes.pdf", 8),
            (added.GetProperty("path").GetString(), added.GetProperty("src").GetString(), added.GetProperty("size").GetInt64()));
        var page = $"/api/files/page?path={Query(path)}";
        Assert.Empty((await Read(await _sam.GetAsync(page))).GetProperty("files").EnumerateArray());
        await Read(await Save(_sam, page, $"<h1>Trip</h1><p><a href=\"{added.GetProperty("src").GetString()}\">Boarding passes.pdf</a></p>", tag, "laptop", 1));
        var file = Assert.Single((await Read(await _sam.GetAsync(page))).GetProperty("files").EnumerateArray());
        Assert.Equal((added.GetProperty("src").GetString(), 8), (file.GetProperty("href").GetString(), file.GetProperty("size").GetInt64()));

        // One that's here already is copied, so the note has its own whatever becomes of the other.
        var (other, _) = await Note("<h1>Packing</h1>");
        await Read(await _sam.PostAsync($"/api/notes/pictures?path={Query(path)}&name=tram.jpg", Picture()));
        var copyPicture = $"/api/notes/pictures?path={Query(other)}&from={Query("Notes/Trip files/tram.jpg")}&uploadId={Guid.NewGuid()}";
        var copiedPicture = await Read(await _sam.PostAsync(copyPicture, null));
        var copy = $"/api/notes/files?path={Query(other)}&from={Query("Notes/Trip files/Boarding passes.pdf")}&uploadId={Guid.NewGuid()}";
        var copied = await Read(await _sam.PostAsync(copy, null));
        Assert.Equal("Notes/Packing files/Boarding passes.pdf", copied.GetProperty("path").GetString());
        await Read(await _sam.DeleteAsync($"/api/notes?path={Query(path)}"));
        // If the copy arrived but its response did not, the original no longer needs to exist.
        Assert.Equal(copied.GetProperty("src").GetString(), (await Read(await _sam.PostAsync(copy, null))).GetProperty("src").GetString());
        Assert.Equal(copiedPicture.GetProperty("src").GetString(), (await Read(await _sam.PostAsync(copyPicture, null))).GetProperty("src").GetString());
        Assert.Equal("%PDF-1.7", await _sam.GetStringAsync($"/api/files/download?path={Query("Notes/Packing files/Boarding passes.pdf")}"));

        foreach (var from in new[] { "Notes/Gone.pdf", "Notes", "../other/secret.pdf", ".homebase/index.db" })
            Assert.False((await _sam.PostAsync($"/api/notes/files?path={Query(other)}&from={Query(from)}", null)).IsSuccessStatusCode);
        // A web page, and a picture that isn't one.
        Assert.False((await _sam.PostAsync($"/api/notes/files?path={Query(other)}&from={Query(other)}", null)).IsSuccessStatusCode);
        Assert.False((await _sam.PostAsync($"/api/notes/pictures?path={Query(other)}&from={Query("Notes/Packing files/Boarding passes.pdf")}", null)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.Anonymous().PostAsync($"/api/notes/files?path={Query(other)}&name=a.pdf", Pdf())).StatusCode);
    }

    [Fact]
    public async Task Attachment_metadata_has_its_own_version_and_does_not_conflict_with_page_saves()
    {
        var (path, tag) = await Note("<h1>Trip</h1>");
        var added = await Read(await _sam.PostAsync($"/api/notes/files?path={Query(path)}&name=a.pdf", Pdf()));
        var content = $"<h1>Trip</h1><p><a href=\"{added.GetProperty("src").GetString()}\">a.pdf</a></p>";
        var own = $"/api/files/page?path={Query(path)}";
        await Read(await Save(_sam, own, content, tag, "laptop", 1));
        var link = await Share(path, "edit");
        var guest = _host.Anonymous();
        var shared = $"/api/shared/{link}/page?path=Trip.html";
        var local = Path.Combine(await TestHost.UserRootAsync(_sam), "Notes", "Trip files", "a.pdf");

        async Task<HttpResponseMessage> Since(HttpClient client, string address, string version)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("If-None-Match", version);
            return await client.SendAsync(request);
        }

        var opened = await _sam.GetAsync(own);
        var before = opened.Headers.ETag!.ToString();
        Assert.Equal("Trip files", (await Read(opened)).GetProperty("attachmentFolder").GetString());
        var originalShared = (await guest.GetAsync(shared)).Headers.ETag!.ToString();
        Assert.Equal(HttpStatusCode.NotModified, (await Since(_sam, own, before)).StatusCode);
        await File.WriteAllTextAsync(local, "replacement");
        var changed = await Since(_sam, own, before);
        Assert.Equal(11, Assert.Single((await Read(changed)).GetProperty("files").EnumerateArray()).GetProperty("size").GetInt64());
        var changedShared = await Since(guest, shared, originalShared);
        Assert.Equal(11, Assert.Single((await Read(changedShared)).GetProperty("files").EnumerateArray()).GetProperty("size").GetInt64());
        File.Delete(local);
        var gone = await Since(_sam, own, changed.Headers.ETag!.ToString());
        Assert.Empty((await Read(gone)).GetProperty("files").EnumerateArray());
        var goneShared = await Since(guest, shared, changedShared.Headers.ETag!.ToString());
        Assert.Empty((await Read(goneShared)).GetProperty("files").EnumerateArray());
        // The earlier representation is still a valid version of the page's unchanged text.
        await Read(await Save(guest, shared, content + "<p>New words</p>", originalShared, "guest", 1));
    }

    [Fact]
    public async Task Somebody_with_an_editor_link_types_in_a_note_as_its_owner_does_while_its_to_dos_are_ticked()
    {
        var (path, _) = await Note($"<h1>Trip</h1><ul>{Line("Renew passport", "2026-12-15")}</ul>");
        var picture = await Read(await _sam.PostAsync($"/api/notes/pictures?path={Query(path)}&name=tram.jpg", Picture()));
        var editor = await Share(path, "edit");
        var guest = _host.Anonymous();
        var address = $"/api/shared/{editor}/page?path=Trip.html";

        var opened = await guest.GetAsync(address);
        Assert.Contains("data-day=\"2026-12-15\"", (await Read(opened)).GetProperty("html").GetString());
        var tag = opened.Headers.ETag!.ToString();
        var again = new HttpRequestMessage(HttpMethod.Get, address);
        again.Headers.TryAddWithoutValidation("If-None-Match", tag);
        Assert.Equal(HttpStatusCode.NotModified, (await guest.SendAsync(again)).StatusCode);

        var todo = (await Read(await _sam.GetAsync("/api/notes/todos"))).GetProperty("todos")[0].GetProperty("id").GetString();
        await Read(await _sam.PatchAsJsonAsync($"/api/notes/todos/{todo}", new { done = true }));
        var saved = await Read(await Save(guest, address,
            $"<h1>Trip</h1><p>Typed by a guest <img src=\"{picture.GetProperty("src").GetString()}\"/></p><ul>{Line("Renew passport", "2026-12-15")}</ul>",
            tag, "guest", 1));
        Assert.True(saved.GetProperty("merged").GetBoolean());
        // What a save says the page is now is what it's asked about by, as for its owner.
        var since = new HttpRequestMessage(HttpMethod.Get, address);
        since.Headers.TryAddWithoutValidation("If-None-Match", saved.GetProperty("etag").GetString());
        Assert.Equal(HttpStatusCode.NotModified, (await guest.SendAsync(since)).StatusCode);
        var html = (await Read(await _sam.GetAsync($"/api/files/page?path={Query(path)}"))).GetProperty("html").GetString()!;
        Assert.Contains("Typed by a guest", html);
        Assert.Contains("disabled checked", html);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync($"/api/shared/{editor}/page-file?page=Trip.html&src=Trip%2520files/tram.jpg")).StatusCode);
        Assert.True((await Read(await _sam.GetAsync("/api/notes"))).GetProperty("notes")[0].GetProperty("shared").GetBoolean());

        // The link goes where the note goes, and lets its visitors do no more than type.
        var mine = (await _sam.GetAsync($"/api/files/page?path={Query(path)}")).Headers.ETag!.ToString();
        await Read(await Save(_sam, $"/api/files/page?path={Query(path)}", "<h1>Lisbon</h1>", mine, "laptop", 1));
        await Read(await _sam.PostAsync($"/api/notes/name?path={Query(path)}", null));
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync($"/api/shared/{editor}/page?path=Lisbon.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsync("/api/notes/pictures?path=Notes%2FLisbon.html&name=a.jpg", Picture())).StatusCode);

        // Only to look at, it saves nothing; and once the note's deleted, the link leads nowhere.
        var link = (await Read(await _sam.GetAsync("/api/shares"))).GetProperty("links").EnumerateArray().Single().GetProperty("id").GetString();
        await Read(await _sam.PatchAsJsonAsync($"/api/shares/{link}", new { access = "view" }));
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(guest, $"/api/shared/{editor}/page?path=Lisbon.html", "<p>x</p>", tag, "guest", 2)).StatusCode);
        await Read(await _sam.DeleteAsync("/api/notes?path=Notes%2FLisbon.html"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/shared/{editor}")).StatusCode);
    }
}
