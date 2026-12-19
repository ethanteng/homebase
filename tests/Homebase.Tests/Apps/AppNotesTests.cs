using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Apps;
using Homebase.Core.Pages;
using ModelContextProtocol.Client;

namespace Homebase.Tests.Apps;

/// <summary>An app with somebody's notes: finding, reading, making, changing and deleting them, and its person seeing that and undoing it.</summary>
public sealed class AppNotesTests : AppTestBase
{
    private const string Lisbon = "<h1>Lisbon in March</h1><p>We land at 10:40 and take the metro.</p><h2>The flat</h2><p>Keys are downstairs.</p>"
        + "<ul><li data-checked=\"true\" data-done=\"2026-12-01T10:00:00Z\"><p>Print passes</p></li><li data-checked=\"false\" data-day=\"2027-03-01\" data-order=\"2027-03-01/4\"><p>Sign</p></li></ul>"
        + "<table><tbody><tr><th colspan=\"2\"><p>Costs</p></th></tr><tr><td><p>Tram</p></td><td><p>3</p></td></tr></tbody></table>";

    private static async Task<string> WriteAsync(HttpClient person, string content, string? notebook = null) =>
        (await SendAsync(person, HttpMethod.Post, "/api/notes", new { content, notebook })).GetProperty("path").GetString()!;

    private static async Task<string> BookAsync(HttpClient person, string name) =>
        (await SendAsync(person, HttpMethod.Post, "/api/notes/notebooks", new { name })).GetProperty("path").GetString()!;

    private static async Task<string> PageAsync(HttpClient person, string path) =>
        NoteBody((await ReadAsync(person, $"/api/files/page?path={Uri.EscapeDataString(path)}")).GetProperty("html").GetString()!);

    private static string NoteBody(string html) => Homebase.Core.Notes.NoteMarkdown.Body(html) ?? html;

    private static async Task<List<string>> TitlesAsync(HttpClient person) =>
        (await ReadAsync(person, "/api/notes?people=true")).GetProperty("notes").EnumerateArray().Select(note => note.GetProperty("title").GetString()!).Order().ToList();

    private static async Task<JsonElement> ActivityAsync(HttpClient person)
    {
        var app = (await ReadAsync(person, "/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        return (await ReadAsync(person, $"/api/apps/{app}")).GetProperty("activity");
    }

    private static string Of(JsonElement found, string name) => found.GetProperty(name).GetString()!;

    [Fact]
    public async Task An_app_finds_and_reads_notes_as_Markdown()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var travel = await BookAsync(ada, "Travel");
        var path = await WriteAsync(ada, Lisbon, travel);
        await WriteAsync(ada, "<h1>Granola</h1><p>Oats.</p>");
        await using var app = await UsingAsync(host, ada, notes: "read");

        var found = await CallAsync(app, "search_notes", ("query", "metro"));
        var note = Assert.Single(found.GetProperty("notes").EnumerateArray());
        Assert.Equal(("Lisbon in March", path, travel), (Of(note, "title"), Of(note, "id"), Of(note, "notebook")));
        Assert.Equal(2, (await CallAsync(app, "search_notes")).GetProperty("notes").GetArrayLength());
        Assert.Single((await CallAsync(app, "search_notes", ("notebook", "travel"))).GetProperty("notes").EnumerateArray());
        Assert.Contains("no notebook", await ProblemAsync(app, "search_notes", ("notebook", "Nowhere")));

        var read = await CallAsync(app, "read_note", ("id", path));
        Assert.StartsWith("# Lisbon in March\n\nWe land at 10:40 and take the metro.\n\n## The flat\n\nKeys are downstairs.\n\n- [x] Print passes\n- [ ] Sign {2027-03-01}\n\n", Of(read, "text"));
        Assert.Equal("This app is only allowed to read notes.", Of(read, "cantChange"));

        // Only what it was let do, whatever it calls.
        Assert.Contains("only allowed to read notes", await ProblemAsync(app, "create_note", ("title", "x")));
        Assert.Contains("only allowed to read notes", await ProblemAsync(app, "delete_note", ("id", path)));
        Assert.Contains("isn’t allowed to read any mail account", (await ProblemAsync(app, "search_mail")).Replace("Mail is turned off for this person on their Uncloud.", "isn’t allowed to read any mail account"));

        var did = await ActivityAsync(ada);
        Assert.Equal(["read notes Lisbon in March Travel", "search notes the notebook Travel 1 note", "search notes all notes 2 notes", "search notes “metro” 1 note"],
            did.EnumerateArray().Select(one => $"{Of(one, "kind")} {Of(one, "area")} {Of(one, "what")} {Of(one, "detail")}"));
    }

    [Fact]
    public async Task An_app_let_at_nothing_but_files_has_no_notes()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, Lisbon);
        await using var app = await UsingAsync(host, ada, files: "names");
        foreach (var (tool, arguments) in new (string, (string, object?)[])[]
                 { ("search_notes", []), ("read_note", [("id", path)]), ("list_notebooks", []), ("edit_note", [("id", path), ("add", "x")]), ("create_notebook", [("name", "x")]) })
            Assert.Contains("isn’t allowed to use notes", await ProblemAsync(app, tool, arguments));

        // Let in later, it needn't connect again; and kept out again, it's out at once.
        var id = (await ReadAsync(ada, "/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{id}", new { notes = "read" });
        Assert.Single((await CallAsync(app, "search_notes")).GetProperty("notes").EnumerateArray());
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{id}", new { notes = "none" });
        await ProblemAsync(app, "search_notes");
    }

    [Fact]
    public async Task An_app_changes_only_the_words_it_says_and_its_person_sees_what_and_undoes_it()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, Lisbon);
        await SendAsync(ada, HttpMethod.Post, $"/api/notes/favorite?path={Uri.EscapeDataString(path)}", new { favorite = true });
        var before = await PageAsync(ada, path);
        await using var app = await UsingAsync(host, ada, notes: "change");

        var done = await CallAsync(app, "edit_note", ("id", path),
            ("edits", new[] { new { find = "10:40", replace = "11:25" }, new { find = "- [ ] Sign {2027-03-01}", replace = "- [ ] Sign {2027-03-01}\n- [ ] Check in" } }),
            ("add", "The address is **Rua das Flores 18**."));
        Assert.Equal(path, Of(done, "id"));
        var after = await PageAsync(ada, path);
        Assert.Contains("<p>We land at 11:25 and take the metro.</p>", after);
        // The line beside the new one keeps where it is among its day's, and when the other was ticked; the table is as it was.
        Assert.Contains("data-day=\"2027-03-01\" data-order=\"2027-03-01/4\"", after);
        Assert.Contains("data-done=\"2026-12-01T10:00:00Z\"", after);
        Assert.Contains("<th colspan=\"2\">", after);
        Assert.EndsWith("<p>The address is <strong>Rua das Flores 18</strong>.</p>", after);

        var listed = (await ReadAsync(ada, "/api/notes?people=true")).GetProperty("notes")[0];
        Assert.Equal("Claude", Of(listed.GetProperty("by"), "name"));
        Assert.True(listed.GetProperty("favorite").GetBoolean());
        var change = (await ReadAsync(ada, $"/api/apps/changes?path={Uri.EscapeDataString(path)}")).GetProperty("change");
        Assert.Equal(("Claude", "claude.ai", "changed"), (Of(change, "name"), Of(change, "host"), Of(change, "kind")));
        var lines = change.GetProperty("diff").GetProperty("lines");
        Assert.Equal([1, 6, 10], lines.EnumerateArray().Select(line => line.GetProperty("at").GetInt32()));
        Assert.Equal("10:40", Of(lines[0].GetProperty("words")[1], "text"));

        var id = Of(change, "id");
        var undone = await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{id}/undo");
        Assert.Equal(path, Of(undone, "path"));
        Assert.Equal(before, await PageAsync(ada, path));
        listed = (await ReadAsync(ada, "/api/notes?people=true")).GetProperty("notes")[0];
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("by").ValueKind);
        Assert.True(listed.GetProperty("favorite").GetBoolean());
        Assert.True((await ActivityAsync(ada))[0].GetProperty("change").GetProperty("undone").GetBoolean());

        // And done again, and undone once more.
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{id}/redo");
        Assert.Equal(after, await PageAsync(ada, path));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{id}/undo");
        Assert.Equal(before, await PageAsync(ada, path));
    }

    [Fact]
    public async Task Several_goes_at_one_note_are_one_change_until_somebody_else_is_at_it()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>List</h1><p>One</p>");
        var before = await PageAsync(ada, path);
        await using var app = await UsingAsync(host, ada, notes: "change");
        foreach (var word in new[] { "Two", "Three", "Four" }) await CallAsync(app, "edit_note", ("id", path), ("add", word));
        var did = await ActivityAsync(ada);
        Assert.Equal(1, did.GetArrayLength());
        Assert.Equal(3, did[0].GetProperty("change").GetProperty("diff").GetProperty("lines").GetArrayLength());

        // Its person writes something, and then the app does: that's another change, which undone leaves what they wrote.
        var page = await ada.GetAsync($"/api/files/page?path={Uri.EscapeDataString(path)}");
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Uri.EscapeDataString(path)}")
        { Content = JsonContent.Create(new { content = "<h1>List</h1><p>One</p><p>Mine</p>", sitting = "s1", number = 1 }) };
        put.Headers.TryAddWithoutValidation("If-Match", page.Headers.ETag!.ToString());
        Assert.True((await ada.SendAsync(put)).IsSuccessStatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(ada, $"/api/apps/changes?path={Uri.EscapeDataString(path)}")).GetProperty("change").ValueKind);
        var first = Of((await ActivityAsync(ada))[0].GetProperty("change"), "id");
        var refused = await ada.PostAsJsonAsync($"/api/apps/changes/{first}/undo", new { });
        Assert.Equal(HttpStatusCode.PreconditionFailed, refused.StatusCode);
        Assert.Contains("changed since", await refused.Content.ReadAsStringAsync());

        await CallAsync(app, "edit_note", ("id", path), ("add", "Five"));
        did = await ActivityAsync(ada);
        Assert.Equal(2, did.GetArrayLength());
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of(did[0].GetProperty("change"), "id")}/undo");
        Assert.EndsWith("<p>Mine</p>", await PageAsync(ada, path));
        Assert.NotEqual(before, await PageAsync(ada, path));
    }

    [Fact]
    public async Task Words_that_arent_there_or_are_twice_change_nothing_and_say_why()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>It’s here</h1><p>One and one.</p>" + Lisbon[Lisbon.IndexOf("<table>", StringComparison.Ordinal)..]);
        var before = await PageAsync(ada, path);
        await using var app = await UsingAsync(host, ada, notes: "change");
        async Task<string> Edit(string find, string replace = "x") => await ProblemAsync(app, "edit_note", ("id", path), ("edits", new[] { new { find, replace } }));
        Assert.Contains("isn’t in the note exactly", await Edit("two"));
        Assert.Contains("more than once", await Edit("ne"));
        Assert.Contains("merged cells", await Edit("Tram"));
        Assert.Contains("Say what to change", await ProblemAsync(app, "edit_note", ("id", path)));
        // A change that's refused halfway through several leaves the first of them undone too.
        Assert.Contains("isn’t in the note exactly", await ProblemAsync(app, "edit_note", ("id", path),
            ("edits", new[] { new { find = "One and one.", replace = "Two" }, new { find = "nope", replace = "x" } })));
        Assert.Equal(before, await PageAsync(ada, path));

        // Plain quotes for curly ones, as an AI writes them.
        var named = await CallAsync(app, "edit_note", ("id", path), ("edits", new[] { new { find = "# It's here", replace = "# It’s there" } }));
        Assert.Equal("Notes/It’s there.html", Of(named, "id"));
        Assert.Equal("It’s there", Of(named, "title"));
        var undone = await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of((await ActivityAsync(ada))[0].GetProperty("change"), "id")}/undo");
        Assert.Equal(path, Of(undone, "path"));
        Assert.Equal(before, await PageAsync(ada, path));
    }

    [Fact]
    public async Task A_note_made_moved_and_deleted_can_each_be_taken_back()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        await using var app = await UsingAsync(host, ada, notes: "change");
        var travel = Of(await CallAsync(app, "create_notebook", ("name", "Travel")), "id");
        var made = await CallAsync(app, "create_note", ("title", "Flights"), ("text", "# Flights\n\nTP 202, *window*\n\n- [ ] Pack"), ("notebook", "Travel"));
        Assert.Equal("Notes/Travel/Flights.html", Of(made, "id"));
        Assert.StartsWith("<h1>Flights</h1><p>TP 202, <em>window</em></p><ul>", await PageAsync(ada, Of(made, "id")));
        Assert.Equal("made", Of((await ReadAsync(ada, "/api/apps/changes?path=Notes%2FTravel%2FFlights.html")).GetProperty("change"), "kind"));

        // A second go at what it made is still what it made.
        await CallAsync(app, "edit_note", ("id", Of(made, "id")), ("add", "More"));
        var did = await ActivityAsync(ada);
        Assert.Equal(["made Flights", "book-made Travel"], did.EnumerateArray().Select(one => $"{Of(one, "kind")} {Of(one, "what")}"));
        var making = Of(did[0].GetProperty("change"), "id");

        var moved = await CallAsync(app, "move_note", ("id", Of(made, "id")));
        Assert.Equal("Notes/Flights.html", Of(moved, "id"));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of((await ActivityAsync(ada))[0].GetProperty("change"), "id")}/undo");
        Assert.Contains("Flights", await PageAsync(ada, "Notes/Travel/Flights.html"));

        // Made undone is in Trash, and done again is back.
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{making}/undo");
        Assert.Empty(await TitlesAsync(ada));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{making}/redo");
        Assert.Equal(["Flights"], await TitlesAsync(ada));

        var gone = await app.CallToolAsync("delete_note", new Dictionary<string, object?> { ["id"] = "Notes/Travel/Flights.html" });
        Assert.Contains("“Flights” is in Trash", Said(gone));
        Assert.Empty(await TitlesAsync(ada));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of((await ActivityAsync(ada))[0].GetProperty("change"), "id")}/undo");
        Assert.Equal(["Flights"], await TitlesAsync(ada));

        var renamed = await CallAsync(app, "rename_notebook", ("notebook", travel), ("name", "Trips"));
        Assert.Equal("Notes/Trips", Of(renamed, "id"));
        await app.CallToolAsync("delete_notebook", new Dictionary<string, object?> { ["notebook"] = "Trips" });
        Assert.Empty(await TitlesAsync(ada));
        did = await ActivityAsync(ada);
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of(did[0].GetProperty("change"), "id")}/undo");
        Assert.Equal(["Flights"], await TitlesAsync(ada));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of(did[1].GetProperty("change"), "id")}/undo");
        Assert.Contains("Flights", await PageAsync(ada, "Notes/Travel/Flights.html"));
        // There's a note in the notebook it made, so that stays.
        var bookMade = did.EnumerateArray().Single(one => Of(one, "kind") == "book-made").GetProperty("change");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await ada.PostAsJsonAsync($"/api/apps/changes/{Of(bookMade, "id")}/undo", new { })).StatusCode);
    }

    [Fact]
    public async Task Undoing_what_an_app_made_never_loses_who_its_shared_with()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        await host.AddUserAsync(ada, "bo");
        await using var app = await UsingAsync(host, ada, notes: "change");
        async Task<string> ChangeAsync(string kind, string what) =>
            Of((await ActivityAsync(ada)).EnumerateArray().Single(one => Of(one, "kind") == kind && Of(one, "what") == what).GetProperty("change"), "id");
        async Task ShareAsync(string path)
        {
            var people = $"/api/notes/people?path={Uri.EscapeDataString(path)}";
            var bo = (await ReadAsync(ada, people)).GetProperty("people")[0].GetProperty("id").GetString();
            await SendAsync(ada, HttpMethod.Put, people, new { person = bo, access = "view" });
        }
        async Task StaysAsync(string kind, string what)
        {
            var refused = await ada.PostAsJsonAsync($"/api/apps/changes/{await ChangeAsync(kind, what)}/undo", new { });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("still here", await refused.Content.ReadAsStringAsync());
        }

        // Made by the app, and then shared by its person: putting it in Trash would lose that for good.
        var trip = Of(await CallAsync(app, "create_note", ("title", "Trip")), "id");
        await ShareAsync(trip);
        await StaysAsync("made", "Trip");
        var linked = Of(await CallAsync(app, "create_note", ("title", "Linked")), "id");
        await SendAsync(ada, HttpMethod.Post, "/api/shares", new { paths = new[] { linked }, access = "view" });
        await StaysAsync("made", "Linked");
        var family = Of(await CallAsync(app, "create_notebook", ("name", "Family")), "id");
        await ShareAsync(family);
        await StaysAsync("book-made", "Family");
        Assert.Equal(["Linked", "Trip"], await TitlesAsync(ada));

        // One made in a notebook that's shared has nothing of its own to lose.
        await CallAsync(app, "create_note", ("title", "Inside"), ("notebook", family));
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{await ChangeAsync("made", "Inside")}/undo");
        Assert.Equal(["Linked", "Trip"], await TitlesAsync(ada));
    }

    [Fact]
    public async Task Whats_undone_goes_to_where_its_notebook_is_now()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var travel = await BookAsync(ada, "Travel");
        var lisbon = await WriteAsync(ada, "<h1>Lisbon</h1><p>x</p>", travel);
        var packing = await WriteAsync(ada, "<h1>Packing</h1><p>y</p>", travel);
        await using var app = await UsingAsync(host, ada, notes: "change");
        await CallAsync(app, "move_note", ("id", lisbon));
        await app.CallToolAsync("delete_note", new Dictionary<string, object?> { ["id"] = packing });
        var did = await ActivityAsync(ada);

        await SendAsync(ada, HttpMethod.Patch, $"/api/notes/notebooks?path={Uri.EscapeDataString(travel)}", new { name = "Trips" });
        var back = await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of(did[1].GetProperty("change"), "id")}/undo");
        Assert.Equal("Notes/Trips/Lisbon.html", Of(back, "path"));
        Assert.Contains("Lisbon", await PageAsync(ada, "Notes/Trips/Lisbon.html"));

        // What's in Trash goes back to where it was, which hasn't moved, and that's where it says it is.
        back = await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{Of(did[0].GetProperty("change"), "id")}/undo");
        Assert.Contains("Packing", await PageAsync(ada, Of(back, "path")));
    }

    [Fact]
    public async Task What_shares_a_note_is_never_lost_to_an_app_nor_made_by_one()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var bo = await host.AddUserAsync(ada, "bo");
        var shared = await BookAsync(ada, "Shared");
        var inside = await WriteAsync(ada, "<h1>Inside</h1><p>x</p>", shared);
        var alone = await WriteAsync(ada, "<h1>Alone</h1><p>secret</p>");
        var boId = (await ReadAsync(ada, $"/api/notes/people?path={Uri.EscapeDataString(shared)}")).GetProperty("people")[0].GetProperty("id").GetString();
        await SendAsync(ada, HttpMethod.Put, $"/api/notes/people?path={Uri.EscapeDataString(shared)}", new { person = boId, access = "edit" });
        await using var app = await UsingAsync(host, ada, notes: "change");

        Assert.Contains("is shared", await ProblemAsync(app, "delete_note", ("id", inside)));
        Assert.Contains("is shared", await ProblemAsync(app, "delete_notebook", ("notebook", shared)));
        Assert.Contains("Other people can see Shared", await ProblemAsync(app, "move_note", ("id", alone), ("notebook", shared)));
        // Changing one, and making one there, are what its person let it do.
        await CallAsync(app, "edit_note", ("id", inside), ("add", "y"));
        await CallAsync(app, "create_note", ("title", "New"), ("notebook", shared));

        // Bo's app reads what's shared with Bo, and nothing else of Ada's, and changes none of it though Bo could.
        await using var bos = await UsingAsync(host, bo, notes: "change");
        var found = (await CallAsync(bos, "search_notes")).GetProperty("notes").EnumerateArray().ToList();
        Assert.Equal(["Inside", "New"], found.Select(note => Of(note, "title")).Order());
        Assert.All(found, note => Assert.StartsWith(".shared/", Of(note, "id")));
        var theirs = Of(found.Single(note => Of(note, "title") == "Inside"), "id");
        Assert.Contains("Only they can change it", Of(await CallAsync(bos, "read_note", ("id", theirs)), "cantChange"));
        Assert.Contains("somebody else’s", await ProblemAsync(bos, "edit_note", ("id", theirs), ("add", "z")));
        Assert.Contains("somebody else’s", await ProblemAsync(bos, "delete_note", ("id", theirs)));
        Assert.Contains("only shared with this person", await ProblemAsync(bos, "create_note", ("title", "z"), ("notebook", "Shared")));
        await ProblemAsync(bos, "read_note", ("id", alone));

        // A link shares as well, and a comment would be lost with the note.
        await SendAsync(ada, HttpMethod.Post, "/api/shares", new { paths = new[] { alone }, access = "comment" });
        Assert.Contains("is shared", await ProblemAsync(app, "delete_note", ("id", alone)));
    }

    [Fact]
    public async Task Deleting_a_note_with_a_separately_shared_attachment_is_refused()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>Report</h1><p>Research</p>");
        var root = await TestHost.UserRootAsync(ada);
        var companion = path[..^5] + " files";
        Directory.CreateDirectory(Path.Combine(root, companion));
        var attachment = companion + "/results.txt";
        await File.WriteAllTextAsync(Path.Combine(root, attachment), "Results");
        await SendAsync(ada, HttpMethod.Post, "/api/shares", new { paths = new[] { attachment }, access = "comment" });
        await using var app = await UsingAsync(host, ada, notes: "change");
        Assert.Contains("is shared", await ProblemAsync(app, "delete_note", ("id", path)));
        Assert.True(File.Exists(Path.Combine(root, path)));
        Assert.True(File.Exists(Path.Combine(root, attachment)));
    }

    [Fact]
    public async Task Nothing_but_a_note_is_reached_and_one_Uncloud_didnt_write_isnt_changed()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var root = await TestHost.UserRootAsync(ada);
        Directory.CreateDirectory(Path.Combine(root, "Notes"));
        Directory.CreateDirectory(Path.Combine(root, "Evernote", "Recipes"));
        await File.WriteAllTextAsync(Path.Combine(root, "secret.html"), "<p>secret</p>");
        await File.WriteAllTextAsync(Path.Combine(root, "Notes", "web.html"), "<html><body><h1>From the web</h1><p>Words</p></body></html>");
        await File.WriteAllTextAsync(Path.Combine(root, "Evernote", "Recipes", "Pad thai.html"),
            "<html><head><meta name=\"generator\" content=\"Uncloud, from an Evernote export\"></head><body><header><h1>Pad thai</h1></header><p>Noodles</p></body></html>");
        await using var app = await UsingAsync(host, ada, notes: "change");
        foreach (var path in new[] { "secret.html", "Notes/../secret.html", "/etc/hosts", "To-dos/To-dos.html", ".shared/x.html", ".homebase/index.db" })
            await ProblemAsync(app, "read_note", ("id", path));
        Assert.Contains("can only be read", await ProblemAsync(app, "edit_note", ("id", "Notes/web.html"), ("add", "x")));
        Assert.Contains("as Evernote left it", await ProblemAsync(app, "edit_note", ("id", "Evernote/Recipes/Pad thai.html"), ("add", "x")));
        Assert.Contains("# Pad thai", Of(await CallAsync(app, "read_note", ("id", "Evernote/Recipes/Pad thai.html")), "text"));
        var moved = await CallAsync(app, "move_note", ("id", "Evernote/Recipes/Pad thai.html"));
        Assert.Equal("Notes/Pad thai.html", Of(moved, "id"));
    }

    [Fact]
    public async Task A_long_note_comes_a_part_at_a_time_and_nothing_of_it_is_missed()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>Long</h1>" + string.Concat(Enumerable.Range(0, 3000).Select(at => $"<p>Line {at} of a long note 🚋</p>")));
        await using var app = await UsingAsync(host, ada, notes: "read");
        var text = "";
        string? next = null;
        for (var goes = 0; goes == 0 || next is not null; goes++)
        {
            Assert.InRange(goes, 0, 9);
            var read = await CallAsync(app, "read_note", ("id", path), ("next", next));
            Assert.InRange(Of(read, "text").Length, 1, NotesForApps.LongestAnswer);
            text += Of(read, "text");
            next = read.GetProperty("next").GetString();
        }
        Assert.Equal("# Long\n\n" + string.Join("\n\n", Enumerable.Range(0, 3000).Select(at => $"Line {at} of a long note 🚋")), text);
    }

    [Fact]
    public async Task Editing_again_after_Trash_is_emptied_keeps_a_fresh_undo_version()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>A</h1><p>b</p>");
        await using var app = await UsingAsync(host, ada, notes: "change");
        await CallAsync(app, "edit_note", ("id", path), ("add", "c"));
        await SendAsync(ada, HttpMethod.Post, "/api/bin/empty");
        var previous = await PageAsync(ada, path);
        await CallAsync(app, "edit_note", ("id", path), ("add", "d"));
        var change = Of((await ActivityAsync(ada))[0].GetProperty("change"), "id");
        await SendAsync(ada, HttpMethod.Post, $"/api/apps/changes/{change}/undo", new { });
        Assert.Equal(previous, await PageAsync(ada, path));
    }

    [Fact]
    public async Task Undoing_when_Trash_has_been_emptied_says_so_and_changes_nothing()
    {
        await using var host = CreateApp();
        var ada = await SignUpAsync(host);
        var path = await WriteAsync(ada, "<h1>A</h1><p>b</p>");
        await using var app = await UsingAsync(host, ada, notes: "change");
        await CallAsync(app, "edit_note", ("id", path), ("add", "c"));
        await SendAsync(ada, HttpMethod.Post, "/api/bin/empty");
        var after = await PageAsync(ada, path);
        var refused = await ada.PostAsJsonAsync($"/api/apps/changes/{Of((await ActivityAsync(ada))[0].GetProperty("change"), "id")}/undo", new { });
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Contains("isn’t in Trash any more", await refused.Content.ReadAsStringAsync());
        Assert.Equal(after, await PageAsync(ada, path));
        // Nobody else's to undo, or to see.
        var bo = await host.AddUserAsync(ada, "bo");
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsJsonAsync($"/api/apps/changes/{Of((await ActivityAsync(ada))[0].GetProperty("change"), "id")}/undo", new { })).StatusCode);
    }
}
