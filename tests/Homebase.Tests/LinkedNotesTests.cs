using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Pages;
using Homebase.Core.Sharing;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// What a shared note links to (docs/notes.md, What a note links to): that a link leads whoever's reading to what they have
/// of it, that it gives nobody anything by itself, and that what it leads to can be shared along with the note, with people
/// here and by link.
/// </summary>
public sealed class LinkedNotesTests : IAsyncLifetime
{
    private const string Here = "http://localhost";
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
    private static string Text(JsonElement one, string name) => one.GetProperty(name).GetString()!;
    private string Id(string name) => _host.Services.GetRequiredService<UserStore>().List().Single(user => user.Username == name).Id;

    private static async Task Put(HttpClient whose, string path, string content)
    {
        var full = Path.Combine(await TestHost.UserRootAsync(whose), path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content);
    }

    private static string FromNotion(string title, string body = "") =>
        $"<!DOCTYPE html><html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"><title>{title}</title></head>"
        + $"<body><article><h1 class=\"page-title\">{title}</h1><div class=\"page-body\">{body}</div></article></body></html>";

    /// <summary>The address something opens at in the web app, as a connected app gives one.</summary>
    private static string NoteLink(string path) => $"{Here}/?note#{Uri.EscapeDataString(path)}";
    private static string Link(string href, string words = "here") => $"<p><a href=\"{WebUtility.HtmlEncode(href)}\">{words}</a></p>";

    private static async Task<string> Note(HttpClient client, string title, string rest = "") =>
        Text(await Read(await client.PostAsJsonAsync("/api/notes", new { content = $"<h1>{title}</h1>{rest}" })), "path");

    private async Task Share(HttpClient client, string path, string with, string? access) =>
        await Read(await client.PutAsJsonAsync($"/api/notes/people?path={Query(path)}", new { person = Id(with), access }));

    private Task<HttpResponseMessage> ShareFiles(HttpClient client, string with, string? access, bool fromNotes, params string[] paths) =>
        client.PutAsJsonAsync("/api/files/people", new { paths, person = Id(with), access, fromNotes });

    /// <summary>What somebody has in Notes that isn't theirs, by what it's called, with what they know it by.</summary>
    private static async Task<Dictionary<string, string>> Shared(HttpClient client) =>
        (await Read(await client.GetAsync("/api/notes?people=true&shared=true"))).GetProperty("notes").EnumerateArray()
        .ToDictionary(note => Text(note, "title"), note => Text(note, "path"));

    private static Task<HttpResponseMessage> Follow(HttpClient client, string page, string href, bool notes = true) =>
        client.GetAsync($"/api/files/link?page={Query(page)}&href={Query(href)}&notes={notes.ToString().ToLowerInvariant()}");

    private static async Task<(string Place, string Path)> Leads(HttpClient client, string page, string href, bool notes = true)
    {
        var lead = await Read(await Follow(client, page, href, notes));
        return (Text(lead, "place"), Text(lead, "path"));
    }

    private static async Task<JsonElement[]> Linked(HttpClient client, string path) =>
        (await Read(await client.GetAsync($"/api/files/linked?path={Query(path)}"))).GetProperty("linked").EnumerateArray().ToArray();

    [Fact]
    public async Task A_link_in_a_shared_note_leads_to_what_whoever_reads_it_has_of_that()
    {
        // As somebody has it who brought pages over from Notion, and had an app write about them.
        const string soFar = "Notion/Uncloud/Uncloud — Marketing So Far.html";
        await Put(_sam, soFar, FromNotion("Uncloud — Marketing So Far", "<p>Waitlist</p>"));
        await Put(_sam, "Notion/Uncloud/Plans/Launch.html", FromNotion("Launch"));
        var timeline = await Note(_sam, "Timeline", Link(NoteLink(soFar)) + Link(NoteLink("Notion/Uncloud/Plans/Launch.html")));
        await Share(_sam, timeline, "priya", "view");
        var address = (await Shared(_priya))["Timeline"];

        // It's a path in his files, which says nothing in hers; and being linked to isn't being shared.
        var refused = await Follow(_priya, address, NoteLink(soFar));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Contains("Ask sam to share it", Text(await refused.Content.ReadFromJsonAsync<JsonElement>(), "detail"));

        // The folder they're in shared from My files, it leads to each as she has it there.
        await Read(await ShareFiles(_sam, "priya", "view", false, "Notion/Uncloud"));
        var (place, path) = await Leads(_priya, address, NoteLink(soFar));
        Assert.Equal(("note", (await Shared(_priya))["Uncloud — Marketing So Far"]), (place, path));
        Assert.Contains("Waitlist", Text(await Read(await _priya.GetAsync($"/api/notes/shared/page?path={Query(path)}")), "html"));
        Assert.Equal("note", (await Leads(_priya, address, NoteLink("Notion/Uncloud/Plans/Launch.html"))).Place);

        // Open among files, the same link leads to the page there.
        await Read(await ShareFiles(_sam, "priya", "view", false, timeline));
        var shared = (await Read(await _priya.GetAsync("/api/files/shared"))).GetProperty("entries").EnumerateArray().ToArray();
        var file = Text(shared.Single(one => Text(one, "name") == "Timeline.html"), "path");
        (place, path) = await Leads(_priya, file, NoteLink(soFar), notes: false);
        Assert.Equal("page", place);
        Assert.EndsWith("/Uncloud/Uncloud — Marketing So Far.html", path);
        Assert.Contains("Waitlist", Text(await Read(await _priya.GetAsync($"/api/files/page?path={Query(path)}")), "html"));

        // Nobody else is led anywhere, and its owner is led to his own.
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(_theo, address, NoteLink(soFar))).StatusCode);
        Assert.Equal(("note", soFar), await Leads(_sam, timeline, NoteLink(soFar)));

        // It's as it was once it stops being shared.
        await Read(await ShareFiles(_sam, "priya", null, false, "Notion/Uncloud"));
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(_priya, address, NoteLink(soFar))).StatusCode);
    }

    [Fact]
    public async Task Any_way_a_note_names_something_of_its_owners_leads_to_it()
    {
        await Put(_sam, "House/Roof/Quote.pdf", "%PDF");
        await Put(_sam, "House/Saved.html", "<h1>Saved</h1>");
        var boiler = await Note(_sam, "Boiler");
        var plan = await Note(_sam, "Plan");
        foreach (var path in new[] { plan, boiler }) await Share(_sam, path, "priya", "comment");
        await Read(await ShareFiles(_sam, "priya", "view", false, "House"));
        var notes = await Shared(_priya);
        var page = notes["Plan"];

        // Beside the note, by where it opens in the web app, and by the file's own address.
        Assert.Equal(("note", notes["Boiler"]), await Leads(_priya, page, "Boiler.html"));
        Assert.Equal(("note", notes["Boiler"]), await Leads(_priya, page, NoteLink(boiler)));
        foreach (var href in new[] { "../House/Roof/Quote.pdf", $"{Here}/?file#House%2FRoof%2FQuote.pdf", $"{Here}/api/files/file?path=House%2FRoof%2FQuote.pdf" })
        {
            var (place, path) = await Leads(_priya, page, href);
            Assert.Equal("file", place);
            Assert.Matches("^\\.shared/[0-9a-f]{32}/House/Roof/Quote\\.pdf$", path);
            Assert.True((await _priya.GetAsync($"/api/files/file?path={Query(path)}")).IsSuccessStatusCode);
        }
        Assert.Equal("folder", (await Leads(_priya, page, $"{Here}/#House%2FRoof")).Place);
        // A web page that's no note is only among files.
        Assert.Equal("page", (await Leads(_priya, page, "../House/Saved.html")).Place);

        // Anywhere else isn't here: another Uncloud, what's hidden, what's above, and what somebody else shares with him.
        foreach (var href in new[]
                 {
                     $"{Here}/?note#.shared%2Fabc.html", $"{Here}/?note#Notes%2F..%2FNotes%2FBoiler.html",
                     $"{Here}/settings#Notes%2FBoiler.html", "../../Boiler.html", "#top", ""
                 })
            Assert.Equal(HttpStatusCode.NotFound, (await Follow(_priya, page, href)).StatusCode);
        foreach (var href in new[] { "http://other.example/?note#Notes%2FBoiler.html", "https://uncloud.life/#pricing", "mailto:sam@example.com" })
            Assert.Equal(("web", ""), await Leads(_priya, page, href));
        // To her, in a note of her own, what he shares opens by the address she has for it.
        Assert.Equal(("web", ""), await Leads(_priya, await Note(_priya, "Hers"), NoteLink(page)));
    }

    [Fact]
    public async Task A_link_an_editor_types_gives_nobody_what_it_leads_to()
    {
        var diary = await Note(_sam, "Diary", "<p>secret</p>");
        var plan = await Note(_sam, "Plan");
        await Share(_sam, plan, "priya", "edit");
        await Share(_sam, plan, "theo", "view");
        var address = (await Shared(_priya))["Plan"];
        var opened = await _priya.GetAsync($"/api/notes/shared/page?path={Query(address)}");
        var save = new HttpRequestMessage(HttpMethod.Put, $"/api/notes/shared/page?path={Query(address)}")
        {
            Content = JsonContent.Create(new { content = $"<h1>Plan</h1>{Link(NoteLink(diary))}{Link("Diary.html")}", sitting = "hers", number = 1 })
        };
        save.Headers.TryAddWithoutValidation("If-Match", opened.Headers.ETag!.ToString());
        await Read(await _priya.SendAsync(save));

        foreach (var href in new[] { NoteLink(diary), "Diary.html" })
        {
            var answer = await Follow(_priya, address, href);
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
            // Whether there's anything there isn't said either.
            var none = await Follow(_priya, address, NoteLink("Notes/Nothing.html"));
            Assert.Equal(await none.Content.ReadAsStringAsync(), await answer.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await Follow(_theo, (await Shared(_theo))["Plan"], href)).StatusCode);
        }
        // It's for its owner to share, who's told the note links to it.
        Assert.Equal("Diary", Text(Assert.Single(await Linked(_sam, plan)), "name"));
    }

    [Fact]
    public async Task What_a_note_links_to_is_shared_along_with_it()
    {
        await Put(_sam, "Notion/Uncloud/Tracker.html", FromNotion("Partnerships & Outreach Tracker"));
        await Put(_sam, "House/Quote.pdf", "%PDF");
        await Put(_sam, "Notion/Loose.html", FromNotion("Loose"));
        var boiler = await Note(_sam, "Boiler");
        var note = await Note(_sam, "Plan");
        await Put(_sam, "Notes/Plan files/map.txt", "map");
        var opened = await _sam.GetAsync($"/api/files/page?path={Query(note)}");
        var save = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Query(note)}")
        {
            Content = JsonContent.Create(new
            {
                // Twice, itself, what's its own, all of Notion, the web, and what isn't there are none of them anything to share.
                content = "<h1>Plan</h1>" + Link(NoteLink("Notion/Uncloud/Tracker.html")) + Link("../Notion/Uncloud/Tracker.html") + Link("Boiler.html")
                    + Link($"{Here}/api/files/file?path=House%2FQuote.pdf") + Link($"{Here}/#House") + Link(NoteLink(note)) + Link("Plan%20files/map.txt")
                    + Link($"{Here}/#Notion") + Link("https://uncloud.life/") + Link("Gone.html"),
                sitting = "his", number = 1
            })
        };
        save.Headers.TryAddWithoutValidation("If-Match", opened.Headers.ETag!.ToString());
        await Read(await _sam.SendAsync(save));

        var linked = await Linked(_sam, note);
        Assert.Equal([("Notion/Uncloud/Tracker.html", "Partnerships & Outreach Tracker", false), (boiler, "Boiler", false), ("House/Quote.pdf", "Quote.pdf", false), ("House", "House", true)],
            linked.Select(one => (Text(one, "path"), Text(one, "name"), one.GetProperty("isDirectory").GetBoolean())).ToArray());
        Assert.All(linked, one => Assert.Equal(0, one.GetProperty("people").GetArrayLength()));

        // From Notes, notes are only in Notes, as the one they're linked from is, and files are among files.
        await Share(_sam, note, "priya", "view");
        await Read(await ShareFiles(_sam, "priya", "view", true, "Notion/Uncloud/Tracker.html", "House/Quote.pdf"));
        Assert.Equal(["Partnerships & Outreach Tracker", "Plan"], (await Shared(_priya)).Keys.Order().ToArray());
        Assert.Equal(["Quote.pdf"], (await Read(await _priya.GetAsync("/api/files/shared"))).GetProperty("entries").EnumerateArray().Select(one => Text(one, "name")).ToArray());
        var page = (await Shared(_priya))["Plan"];
        Assert.Equal(("note", (await Shared(_priya))["Partnerships & Outreach Tracker"]), await Leads(_priya, page, NoteLink("Notion/Uncloud/Tracker.html")));
        Assert.Equal("file", (await Leads(_priya, page, $"{Here}/api/files/file?path=House%2FQuote.pdf")).Place);

        // Who has each is said, whichever way they have it.
        await Read(await ShareFiles(_sam, "theo", "view", false, "House"));
        await Share(_sam, "Notion/Uncloud", "theo", "view");
        linked = await Linked(_sam, note);
        string[] Has(string path) => linked.Single(one => Text(one, "path") == path).GetProperty("people").EnumerateArray().Select(one => one.GetString()!).Order().ToArray();
        Assert.Equal(new[] { Id("priya"), Id("theo") }.Order(), Has("Notion/Uncloud/Tracker.html"));
        Assert.Equal(new[] { Id("priya"), Id("theo") }.Order(), Has("House/Quote.pdf"));
        Assert.Equal([Id("theo")], Has("House"));
        Assert.Empty(Has(boiler));
        // It's nobody's to ask but its owner's.
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.GetAsync($"/api/files/linked?path={Query(note)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _priya.GetAsync($"/api/files/linked?path={Query(page)}")).StatusCode);
    }

    [Fact]
    public async Task A_page_under_one_from_Notion_is_offered_and_its_pictures_go_along()
    {
        await Put(_sam, "Notion/Home/Plan.html", FromNotion("Plan", Link("Plan/Costs.html") + Link("Plan/map.txt")));
        await Put(_sam, "Notion/Home/Plan/Costs.html", FromNotion("Costs"));
        await Put(_sam, "Notion/Home/Plan/map.txt", "map");
        Assert.Equal(["Costs"], (await Linked(_sam, "Notion/Home/Plan.html")).Select(one => Text(one, "name")).ToArray());
        await Share(_sam, "Notion/Home/Plan.html", "priya", "view");
        var page = (await Shared(_priya))["Plan"];
        Assert.Equal(("beside", ""), await Leads(_priya, page, "Plan/map.txt"));
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(_priya, page, "Plan/Costs.html")).StatusCode);
        await Read(await ShareFiles(_sam, "priya", "view", true, "Notion/Home/Plan/Costs.html"));
        Assert.Equal(("note", (await Shared(_priya))["Costs"]), await Leads(_priya, page, "Plan/Costs.html"));
    }

    [Fact]
    public async Task A_new_companion_link_is_offered_when_it_was_not_approved_for_the_shared_note()
    {
        const string note = "Notion/Home/Plan.html";
        const string quote = "Notion/Home/Plan/quote.pdf";
        await Put(_sam, note, FromNotion("Plan"));
        await Put(_sam, quote, "%PDF");
        await Share(_sam, note, "priya", "view");
        await Share(_sam, note, "theo", "view");
        await Read(await ShareFiles(_sam, "theo", "view", true, quote));

        var opened = await _sam.GetAsync($"/api/files/page?path={Query(note)}");
        var save = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Query(note)}")
        {
            Content = JsonContent.Create(new { content = "<h1>Plan</h1>" + Link("Plan/quote.pdf"), sitting = "his", number = 1 })
        };
        save.Headers.TryAddWithoutValidation("If-Match", opened.Headers.ETag!.ToString());
        await Read(await _sam.SendAsync(save));
        var page = (await Shared(_priya))["Plan"];
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(_priya, page, "Plan/quote.pdf")).StatusCode);

        var suggestion = Assert.Single(await Linked(_sam, note));
        Assert.Equal(quote, Text(suggestion, "path"));
        Assert.Equal([Id("theo")], suggestion.GetProperty("people").EnumerateArray().Select(one => one.GetString()!).ToArray());
        Assert.True(suggestion.GetProperty("withLink").GetBoolean());
        await Read(await ShareFiles(_sam, "priya", "view", true, quote));
        Assert.Equal("file", (await Leads(_priya, page, "Plan/quote.pdf")).Place);
    }

    [Fact]
    public async Task The_linked_limit_counts_real_targets_and_reports_when_there_are_more()
    {
        var root = await TestHost.UserRootAsync(_sam);
        Directory.CreateDirectory(Path.Combine(root, "House"));
        for (var i = 0; i <= 500; i++)
            await File.WriteAllTextAsync(Path.Combine(root, "House", $"Quote{i}.pdf"), "%PDF");
        var missing = string.Concat(Enumerable.Range(0, 500).Select(i => Link($"../House/Missing{i}.pdf")));
        var note = await Note(_sam, "Plan", missing + Link("../House/Quote0.pdf"));
        var listing = await Read(await _sam.GetAsync($"/api/files/linked?path={Query(note)}"));
        Assert.Equal("House/Quote0.pdf", Text(Assert.Single(listing.GetProperty("linked").EnumerateArray()), "path"));
        Assert.False(listing.GetProperty("truncated").GetBoolean());

        var many = await Note(_sam, "Many", missing + string.Concat(Enumerable.Range(0, 501).Select(i => Link($"../House/Quote{i}.pdf"))));
        listing = await Read(await _sam.GetAsync($"/api/files/linked?path={Query(many)}"));
        Assert.Equal(500, listing.GetProperty("linked").GetArrayLength());
        Assert.True(listing.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task A_link_to_a_note_can_lead_to_what_it_links_to()
    {
        var anybody = _host.Anonymous();
        await Put(_sam, "House/Quote.pdf", "%PDF");
        await Put(_sam, "Notion/Uncloud/Plan.html", FromNotion("The other plan", "<p>Waitlist</p>"));
        const string quote = Here + "/api/files/file?path=House%2FQuote.pdf";
        var note = await Note(_sam, "Plan", Link(NoteLink("Notion/Uncloud/Plan.html")) + Link(quote));
        var link = await Read(await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { note }, access = "view" }));
        var (id, token) = (Text(link, "id"), Text(link, "url")[(Text(link, "url").LastIndexOf('/') + 1)..]);
        Assert.Equal(0, link.GetProperty("linked").GetArrayLength());

        Task<HttpResponseMessage> Visit(string href) => anybody.GetAsync($"/api/shared/{token}/link?page=Plan.html&href={Query(href)}");
        Task<HttpResponseMessage> Change(object to) => _sam.PatchAsJsonAsync($"/api/shares/{id}", to);
        Assert.Equal(HttpStatusCode.NotFound, (await Visit(NoteLink("Notion/Uncloud/Plan.html"))).StatusCode);

        link = await Read(await Change(new { linked = new[] { "Notion/Uncloud/Plan.html", "House/Quote.pdf", note } }));
        // The same link to the same note, for as much.
        Assert.Equal(("view", token), (Text(link, "access"), Text(link, "url")[^token.Length..]));
        Assert.Equal([note], link.GetProperty("items").EnumerateArray().Select(one => Text(one, "path")).ToArray());
        Assert.Equal(["Notion/Uncloud/Plan.html", "House/Quote.pdf"], link.GetProperty("linked").EnumerateArray().Select(one => Text(one, "path")).ToArray());
        Assert.Equal(id, Text(await Read(await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { note }, access = "view" })), "id"));

        // It still shares the one note, and leads on from there by names that say nothing of where things are.
        Assert.Equal(["Plan.html"], (await Read(await anybody.GetAsync($"/api/shared/{token}"))).GetProperty("items").EnumerateArray().Select(one => Text(one, "name")).ToArray());
        var lead = await Read(await Visit(NoteLink("Notion/Uncloud/Plan.html")));
        Assert.Equal(("page", "Plan.html (2)"), (Text(lead, "place"), Text(lead, "path")));
        Assert.Contains("Waitlist", Text(await Read(await anybody.GetAsync($"/api/shared/{token}/page?path={Query(Text(lead, "path"))}")), "html"));
        lead = await Read(await Visit(quote));
        Assert.Equal(("file", "Quote.pdf"), (Text(lead, "place"), Text(lead, "path")));
        Assert.Equal("web", Text(await Read(await Visit("https://uncloud.life/#pricing")), "place"));
        Assert.True((await anybody.GetAsync($"/api/shared/{token}/file?path=Quote.pdf")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anybody.GetAsync($"/api/shared/{token}/download?path=Quote.pdf")).StatusCode);

        // What it lets people do is changed apart from what it leads to, and is the same for all of it.
        link = await Read(await Change(new { access = "edit" }));
        Assert.Equal(2, link.GetProperty("linked").GetArrayLength());
        Assert.True((await anybody.GetAsync($"/api/shared/{token}/download?path=Quote.pdf")).IsSuccessStatusCode);

        // Both go with what's moved, and what's deleted is let go of.
        await Read(await _sam.PostAsJsonAsync("/api/files/rename", new { path = "House", name = "Home" }));
        await Read(await _sam.PostAsJsonAsync("/api/files/delete", new { paths = new[] { "Notion/Uncloud/Plan.html" } }));
        Assert.Equal(["Home/Quote.pdf"], Assert.Single(_host.Services.GetRequiredService<ShareLinks>().List(Id("sam"))).Linked);
        Assert.True((await anybody.GetAsync($"/api/shared/{token}/file?path=Quote.pdf")).IsSuccessStatusCode);

        // One that's gone without Uncloud knowing doesn't keep another from being added.
        File.Delete(Path.Combine(await TestHost.UserRootAsync(_sam), "Home/Quote.pdf"));
        await Put(_sam, "Home/Other.pdf", "%PDF");
        link = await Read(await Change(new { linked = new[] { "Home/Quote.pdf", "Home/Other.pdf" } }));
        Assert.Equal([false, true], link.GetProperty("linked").EnumerateArray().Select(one => one.GetProperty("here").GetBoolean()).ToArray());

        // Left out again, the note is all there is.
        await Read(await Change(new { linked = Array.Empty<string>() }));
        Assert.Equal(HttpStatusCode.NotFound, (await anybody.GetAsync($"/api/shared/{token}/file?path=Other.pdf")).StatusCode);
        Assert.True((await anybody.GetAsync($"/api/shared/{token}/page?path=Plan.html")).IsSuccessStatusCode);
        // Nobody else's link is anybody's to change, and only what's there can be shared.
        Assert.Equal(HttpStatusCode.NotFound, (await _priya.PatchAsJsonAsync($"/api/shares/{id}", new { linked = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Change(new { linked = new[] { "Nothing.pdf" } })).StatusCode);
    }

    [Fact]
    public async Task Changing_linked_files_and_access_is_all_or_nothing()
    {
        var anybody = _host.Anonymous();
        var note = await Note(_sam, "Plan");
        await Put(_sam, "House/Quote.pdf", "%PDF");
        var link = await Read(await _sam.PostAsJsonAsync("/api/shares", new { paths = new[] { note }, access = "edit" }));
        var id = Text(link, "id");
        var token = Text(link, "url").Split('/').Last();
        Task<HttpResponseMessage> Change(object to) => _sam.PatchAsJsonAsync($"/api/shares/{id}", to);
        Task<HttpResponseMessage> Download() => anybody.GetAsync($"/api/shared/{token}/download?path=Quote.pdf");

        Assert.Equal(HttpStatusCode.BadRequest, (await Change(new { linked = new[] { "House/Quote.pdf" }, access = "invalid" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Download()).StatusCode);
        Assert.Empty(_host.Services.GetRequiredService<ShareLinks>().Find(token)!.Linked);
        Assert.Equal(HttpStatusCode.NotFound, (await Change(new { linked = new[] { "Missing.pdf" }, access = "view" })).StatusCode);
        Assert.Equal(ShareAccess.Edit, _host.Services.GetRequiredService<ShareLinks>().Find(token)!.Access);

        link = await Read(await Change(new { linked = new[] { "House/Quote.pdf" }, access = "view" }));
        Assert.Equal("view", Text(link, "access"));
        Assert.Equal("House/Quote.pdf", Text(Assert.Single(link.GetProperty("linked").EnumerateArray()), "path"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Download()).StatusCode);
        Assert.True((await anybody.GetAsync($"/api/shared/{token}/file?path=Quote.pdf")).IsSuccessStatusCode);
    }

    [Fact]
    public void A_link_from_before_shares_only_what_it_did()
    {
        var config = Directory.CreateDirectory(Path.Combine(_temporary, "Before")).FullName;
        var secrets = new SecretProtector(config);
        string token;
        {
            var database = new ControlDatabase(config);
            using var connection = database.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO users(id, username, display_name, password_hash, is_admin, created_at) VALUES ('ada', 'ada', 'Ada', 'x', 1, '2026-12-01T00:00:00+00:00');
                """;
            command.ExecuteNonQuery();
            token = new ShareLinks(database, secrets).Create("ada", ["Notes/Plan.html"], ShareAccess.Comment).Token!;
            // As version 22 had it.
            command.CommandText = "ALTER TABLE share_links DROP COLUMN linked; PRAGMA user_version = 22;";
            command.ExecuteNonQuery();
        }
        var links = new ShareLinks(new ControlDatabase(config), secrets);
        var link = links.Find(token)!;
        Assert.Equal((ShareAccess.Comment, "Notes/Plan.html"), (link.Access, Assert.Single(link.AllPaths)));
        links.SetLinked("ada", link.Id, ["Notes/Other.html"]);
        Assert.True(links.Find(token)!.Reaches("Notes/Other.html"));
        // The note gone, so is the link, whatever else it led to.
        links.Forget("ada", ["Notes/Plan.html"]);
        Assert.Null(links.Find(token));
    }
}
