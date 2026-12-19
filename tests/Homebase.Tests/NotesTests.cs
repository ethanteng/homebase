using System.Text;
using Homebase.Core;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Providers;

namespace Homebase.Tests;

/// <summary>
/// Notes and to-dos (docs/notes.md), which are only ever pages in somebody's files. What matters is that what's listed is
/// what the files say, however they came to say it; that typing is never lost, nor anything typed over, whoever else has
/// the note open; that ticking something changes that line and nothing else, even while its note is being written; and
/// that naming and moving a note never leaves it without its pictures.
/// </summary>
public sealed class NotesTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 16, 17, 42, 5, TimeSpan.Zero));
    private readonly LibraryService _library;
    private readonly NotesService _notes;
    private static readonly CancellationToken None = CancellationToken.None;

    public NotesTests()
    {
        _root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName);
        _library = new LibraryService(_root, new MetadataIndex()) { Clock = _clock };
        _library.Initialize();
        _notes = new NotesService(_library) { ReadFor = TimeSpan.FromSeconds(30) };
    }

    public void Dispose()
    {
        _notes.Dispose();
        _library.Dispose();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Local(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    private string Text(string relative) => File.ReadAllText(Local(relative));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Local(relative))!);
        File.WriteAllText(Local(relative), text);
    }

    private static string Evernote(string title, string notebook, string body, DateTimeOffset? created = null, DateTimeOffset? updated = null) =>
        EvernotePage.Render(new EnexNote(title, created, updated, ["food"], null, null, $"<en-note>{body}</en-note>", [], []),
            notebook, notebook + ".enex", []);

    private static string Notion(string title, string body) =>
        $"<html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"><title>{title}</title></head>"
        + $"<body><article><header><h1 class=\"page-title\">{title}</h1></header><div class=\"page-body\">{body}</div></article></body></html>";

    private static string Line(string words, string? day = null, bool done = false) =>
        $"<li data-checked=\"{(done ? "true" : "false")}\"{(day is null ? "" : $" data-day=\"{day}\"")}><p>{words}</p></li>";

    private const string Trip = "<h1>Lisbon in March</h1><p>March 11 to 16.</p>";

    private async Task<IReadOnlyList<Note>> Notes(string? notebook = null, string? query = null) =>
        (await _notes.NotesAsync(notebook, query, null, null, None)).Notes;

    private async Task<IReadOnlyList<Todo>> Todos(DateTimeOffset? since = null) => (await _notes.TodosAsync(since, None)).Todos;

    private Task<SavedPage> Save(string path, string content, string expected, string? sitting = "laptop", long number = 1) =>
        _library.SavePageAsync(path, content, expected, sitting, number, None);

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<LibraryException>(action)).Code;

    // ───────────────────────────── Listing ─────────────────────────────

    [Fact]
    public async Task Notes_are_the_pages_in_Notes_Evernote_and_Notion_by_the_date_they_say()
    {
        var made = await _notes.CreateAsync(null, Trip, null, 0, None);
        Write("Evernote/Recipes/Pad thai.html", Evernote("Pad thai", "Recipes", "<div>8 oz rice noodles</div><div>Tamarind</div>",
            new DateTimeOffset(2019, 1, 2, 3, 4, 5, TimeSpan.Zero), new DateTimeOffset(2021, 5, 6, 0, 0, 0, TimeSpan.Zero)));
        Write("Evernote/Recipes.enex", "<en-export/>");
        Write("Notion/Home/Trip.html", Notion("Trip", "<p>Pack light</p>"));
        File.SetLastWriteTimeUtc(Local("Notion/Home/Trip.html"), new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Write("Notes/Saved.html", "<html><head><title>A recipe</title></head><body><h2>Menu</h2><p>Soup of the day</p><script>steal()</script></body></html>");
        File.SetLastWriteTimeUtc(Local("Notes/Saved.html"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        // Not notes: elsewhere, hidden, a list, or no page at all.
        Write("Documents/Page.html", "<p>Hello</p>");
        Write("Notes/.hidden.html", "<p>Hello</p>");
        Write("Notes/plain.txt", "Hello");
        Write("To-dos/House.html", PageDocument.Write("<p>House</p>", "", "House.html", DateTimeOffset.UtcNow));

        var notes = await Notes();
        Assert.Equal(["Notes/Lisbon in March.html", "Notion/Home/Trip.html", "Evernote/Recipes/Pad thai.html", "Notes/Saved.html"],
            notes.Select(note => note.Path));
        Assert.Equal(made.Path, notes[0].Path);
        Assert.Equal(("Lisbon in March", "March 11 to 16.", null, "uncloud", true),
            (notes[0].Title, notes[0].Words, notes[0].Notebook, notes[0].Kind, notes[0].Editable));
        Assert.Equal(_clock.GetUtcNow(), notes[0].Changed);
        // The lines Uncloud wrote about an Evernote note aren't how it starts, and its date isn't the day it was imported.
        Assert.Equal(("Pad thai", "8 oz rice noodles Tamarind", "Evernote/Recipes"), (notes[2].Title, notes[2].Words, notes[2].Notebook));
        Assert.Equal(new DateTimeOffset(2021, 5, 6, 0, 0, 0, TimeSpan.Zero), notes[2].Changed);
        Assert.Equal(("Trip", "Pack light", "Notion/Home"), (notes[1].Title, notes[1].Words, notes[1].Notebook));
        // One from elsewhere is listed to read.
        Assert.Equal(("A recipe", "Menu Soup of the day", false), (notes[3].Title, notes[3].Words, notes[3].Editable));
    }

    [Fact]
    public async Task A_note_with_no_heading_goes_by_its_first_line_and_one_with_nothing_is_untitled()
    {
        await _notes.CreateAsync(null, "<p>Call  Lee\nabout the <strong>lobby</strong></p><p>By Friday</p>", null, 0, None);
        await _notes.CreateAsync(null, "", null, 0, None);
        var longLine = string.Join(' ', Enumerable.Repeat("word", 60));
        await _notes.CreateAsync(null, $"<p>{longLine} mountain</p>", null, 0, None);

        var notes = await Notes();
        Assert.Contains(notes, note => note is { Title: "Call Lee about the lobby", Words: "By Friday", Path: "Notes/Call Lee about the lobby.html" });
        Assert.Contains(notes, note => note is { Title: "Untitled note", Words: "", Path: "Notes/Untitled note.html" });
        var paragraph = Assert.Single(notes, note => note.Title.StartsWith("word", StringComparison.Ordinal));
        Assert.InRange(paragraph.Title.Length, 60, 100);
        // What didn't fit in its title is how it goes on, and is found.
        Assert.StartsWith("word", paragraph.Words);
        Assert.Equal(paragraph.Path, Assert.Single(await Notes(query: "mountain")).Path);
    }

    [Fact]
    public async Task Notebooks_are_folders_with_notes_in_them_and_empty_ones_in_Notes()
    {
        await _notes.CreateNotebookAsync("Travel", None);
        await _notes.CreateNotebookAsync("Home", None);
        var trip = await _notes.CreateAsync("Notes/Travel", Trip, null, 0, None);
        await _notes.CreateAsync(null, "<p>Loose</p>", null, 0, None);
        Write("Evernote/Recipes/Soup.html", Evernote("Soup", "Recipes", "<div>Leeks</div>"));
        Write("Evernote/Recipes/Soup files/leeks.jpg", "picture");
        Write("Notion/Home.html", Notion("Home", "<p>Top</p>"));
        Write("Notion/Home/Inside/Deeper.html", Notion("Deeper", "<p>Down</p>"));
        // Pictures and other files aren't a notebook, wherever they are.
        Write("Notes/Loose files/cat.jpg", "picture");
        Write("Notes/Scans/one.pdf", "pdf");
        Directory.CreateDirectory(Local("Evernote/Empty"));

        var list = await _notes.NotebooksAsync(None);
        Assert.Equal(
            [("Notes/Home", "Home", "notes", 0), ("Notes/Travel", "Travel", "notes", 1), ("Evernote/Recipes", "Recipes", "evernote", 1),
             ("Notion/Home", "Home", "notion", 1), ("Notion", "Notion", "notion", 1)],
            list.Notebooks.Select(one => (one.Path, one.Name, one.From, one.Notes)));
        Assert.Equal(5, list.Notes);

        Assert.Equal(trip.Path, Assert.Single(await Notes("Notes/Travel")).Path);
        Assert.Equal("Notes/Loose.html", Assert.Single(await Notes("Notes")).Path);
        Assert.Equal("Notion/Home/Inside/Deeper.html", Assert.Single(await Notes("Notion/Home")).Path);
        Assert.Empty(await Notes("Notes/Home"));
        foreach (var nowhere in new[] { "Notes/Gone", "Notes/Scans", "Documents", "../Travel", "To-dos", "Notes/Travel/.." })
            Assert.Equal("not_found", await Refused(() => Notes(nowhere)));
        Assert.Equal("conflict", await Refused(() => _notes.CreateNotebookAsync("Travel", None)));
        // A folder by this name would be taken for the note's pictures.
        Assert.Equal("conflict", await Refused(() => _notes.CreateNotebookAsync("Loose files", None)));
    }

    [Fact]
    public async Task Notes_come_a_page_at_a_time_and_are_searched_whole()
    {
        for (var number = 0; number < 7; number++)
        {
            await _notes.CreateAsync(null, $"<h1>Note {number}</h1><p>Résumé of {number}</p>", null, 0, None);
            if (number % 2 == 0) _clock.Advance(TimeSpan.FromMinutes(1));
        }
        var seen = new List<string>();
        string? before = null;
        do
        {
            var page = await _notes.NotesAsync(null, null, before, 3, None);
            seen.AddRange(page.Notes.Select(note => note.Title));
            before = page.Next;
        }
        while (before is not null);
        Assert.Equal(7, seen.Count);
        Assert.Equal(7, seen.Distinct().Count());
        // Two made in the same second are either way round.
        Assert.Equal(["Note 5", "Note 6"], seen.Take(2).Order());
        Assert.Equal("Note 0", seen[^1]);

        Assert.Equal(7, (await Notes(query: "resu")).Count);
        Assert.Equal("Note 3", Assert.Single(await Notes(query: "resume 3")).Title);
        Assert.Empty(await Notes(query: "nowhere"));
        // Nothing in a search is taken for the index's own syntax.
        Assert.Empty(await Notes(query: "\" OR ("));
        Assert.Empty(await Notes(query: "***"));
        Assert.Equal("invalid_path", await Refused(() => _notes.NotesAsync(null, null, "nonsense", null, None)));
    }

    [Fact]
    public async Task The_list_follows_whatever_happens_to_the_files()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        Assert.Single(await Notes());

        // Changed by something else to exactly as many bytes, as ticking a day along does, at an earlier time.
        Write(note.Path, Text(note.Path).Replace("Lisbon in March", "Madrid in March"));
        File.SetLastWriteTimeUtc(Local(note.Path), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Madrid in March", Assert.Single(await Notes()).Title);
        Assert.Empty(await Notes(query: "Lisbon"));

        // Moved, copied and deleted from outside.
        Directory.CreateDirectory(Local("Notes/Trips"));
        File.Move(Local(note.Path), Local("Notes/Trips/Trip.html"));
        Assert.Equal(("Notes/Trips/Trip.html", "Notes/Trips"), (await Notes()).Select(one => (one.Path, one.Notebook)).Single());
        File.Copy(Local("Notes/Trips/Trip.html"), Local("Notes/Another.html"));
        Assert.Equal(2, (await Notes()).Count);
        Directory.Delete(Local("Notes/Trips"), recursive: true);
        Assert.Equal("Notes/Another.html", Assert.Single(await Notes()).Path);

        // Thrown away, the index is only made again.
        foreach (var file in Directory.GetFiles(Local(".homebase"), "index.db*")) File.Delete(file);
        Assert.Equal("Madrid in March", Assert.Single(await Notes()).Title);

        // A drive that's gone isn't everything having been deleted.
        var away = _root + "-away";
        Directory.Move(_root, away);
        Assert.Equal("unavailable", await Refused(() => Notes()));
        Directory.Move(away, _root);
        Assert.Single(await Notes());
    }

    [Fact]
    public async Task Links_and_pages_that_cannot_be_read_never_stop_the_rest()
    {
        await _notes.CreateAsync(null, Trip, null, 0, None);
        File.WriteAllBytes(Local("Notes/Latin.html"), [(byte)'<', (byte)'p', (byte)'>', 0xE9, 0xFF]);
        File.WriteAllText(Local("Notes/Long.html"), "<p>" + new string('x', (int)PageSource.Largest) + "</p>");
        Write("Outside/Secret.html", "<h1>Secret</h1>");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Local("Notes/Linked.html"), Local("Outside/Secret.html"));
            Directory.CreateSymbolicLink(Local("Notes/Linked"), Local("Outside"));
            Directory.CreateSymbolicLink(Local("Evernote"), Local("Outside"));
        }
        Assert.Equal(["Latin", "Lisbon in March", "Long"], (await Notes()).Select(note => note.Title).Order());
        Assert.DoesNotContain((await _notes.NotebooksAsync(None)).Notebooks, one => one.Name == "Linked");
        // Markup that never ends, or only seems to, is read once through, and so is a tag with no end of attributes.
        Write("Notes/Broken.html", "<h1>Broken</h1><p>a < b <!-- " + string.Concat(Enumerable.Repeat("<script", 20_000)));
        Write("Notes/Wide.html", PageDocument.Write("<h1>Wide</h1><ul><li " + string.Join(' ', Enumerable.Range(0, 400_000).Select(number => $"a{number}"))
            + "></li></ul>" + string.Concat(Enumerable.Repeat("<li>", 400_000)), "", "Wide.html", _clock.GetUtcNow()));
        var read = Notes();
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.Contains(await read, note => note is { Title: "Broken", Words: "a < b" });
        Assert.Contains(await read, note => note.Title == "Wide");
    }

    [Fact]
    public async Task A_page_that_cannot_be_opened_just_then_keeps_what_was_known_of_it_and_is_tried_again()
    {
        if (OperatingSystem.IsWindows()) return;
        var note = await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Pack", "2026-12-15")}</ul>", null, 0, None);
        Assert.Single(await Todos());
        var later = Text(note.Path).Replace("Trip", "Lisbon");
        Write(note.Path, later);
        File.SetUnixFileMode(Local(note.Path), UnixFileMode.None);
        Assert.Equal("Trip", Assert.Single(await Notes()).Title);
        Assert.Single(await Todos());
        File.SetUnixFileMode(Local(note.Path), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        _notes.TryAgainAfter = TimeSpan.Zero;
        Assert.Equal("Lisbon", Assert.Single(await Notes()).Title);
    }

    [Fact]
    public async Task A_first_look_at_many_notes_answers_at_once_and_reads_the_rest_after()
    {
        for (var number = 0; number < 120; number++)
            Write($"Evernote/Old/File {number}.html", Evernote($"Title {number}", "Old", "<div>Words</div>", new DateTimeOffset(2015, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        using var notes = new NotesService(_library) { ReadFor = TimeSpan.Zero };
        var first = await notes.NotesAsync(null, null, null, 500, None);
        Assert.Equal(120, first.Notes.Count);
        Assert.True(first.Reading > 0);
        // One not read yet goes by its file's name.
        Assert.Contains(first.Notes, note => note.Title.StartsWith("File ", StringComparison.Ordinal));
        var page = first;
        for (var tries = 0; page.Reading > 0 && tries < 200; tries++)
        {
            await Task.Delay(25);
            page = await notes.NotesAsync(null, null, null, 500, None);
        }
        Assert.Equal(0, page.Reading);
        Assert.All(page.Notes, note => Assert.StartsWith("Title ", note.Title));
    }

    // ───────────────────────────── Making, naming and moving ─────────────────────────────

    [Fact]
    public async Task A_note_is_named_for_its_title_once_it_is_left_and_takes_its_pictures_along()
    {
        var note = await _notes.CreateAsync(null, "<h1>L</h1>", "laptop", 0, None);
        Assert.Equal("Notes/L.html", note.Path);
        var picture = await AddPicture(note.Path, "tram 28.jpg");
        Assert.Equal(("Notes/L files/tram 28.jpg", "L%20files/tram%2028.jpg"), (picture.Path, picture.Src));
        var saved = await Save(note.Path, $"<h1>Lisbon: \"March\"/April</h1><p><img src=\"{picture.Src}\"/><a href=\"./L%20files/tram%2028.jpg\">it</a></p>", note.Tag);
        // Typing never renames.
        Assert.True(File.Exists(Local("Notes/L.html")));

        var named = await _notes.NameAsync(note.Path, [], None);
        Assert.Equal("Notes/Lisbon March April.html", named.Path);
        Assert.Equal([("Notes/L.html", "Notes/Lisbon March April.html"), ("Notes/L files", "Notes/Lisbon March April files")],
            named.Moved.Select(move => (move.From, move.To)));
        Assert.NotEqual(saved.Tag, named.Tag);
        Assert.Equal(PageSource.Tag(File.ReadAllBytes(Local(named.Path))), named.Tag);
        Assert.Contains("<img src=\"Lisbon%20March%20April%20files/tram%2028.jpg\">", Text(named.Path));
        Assert.Contains("<a href=\"Lisbon%20March%20April%20files/tram%2028.jpg\">", Text(named.Path));
        Assert.True(File.Exists(Local("Notes/Lisbon March April files/tram 28.jpg")));
        Assert.False(File.Exists(Local("Notes/L.html")) || Directory.Exists(Local("Notes/L files")));
        // It's the same note, so it isn't in Trash, and asking again changes nothing.
        Assert.Empty((await _library.BinAsync(None)).Entries);
        Assert.Empty((await _notes.NameAsync(named.Path, [], None)).Moved);
        // And the editor that had it open goes on from there.
        await Save(named.Path, "<h1>Lisbon March April</h1><p>More</p>", named.Tag, number: 2);
    }

    [Fact]
    public async Task Only_names_Uncloud_gave_are_changed_and_never_to_one_that_is_taken()
    {
        var first = await _notes.CreateAsync(null, "<h1>Tax</h1>", null, 0, None);
        var second = await _notes.CreateAsync(null, "<h1>Tax</h1>", null, 0, None);
        Assert.Equal(("Notes/Tax.html", "Notes/Tax 2.html"), (first.Path, second.Path));
        // It's named for its title already, with a number.
        Assert.Equal("Notes/Tax 2.html", (await _notes.NameAsync(second.Path, [], None)).Path);

        // A notebook whose name is where a note's pictures would go.
        await _notes.CreateNotebookAsync("Bills files", None);
        Assert.Equal("Notes/Bills 2.html", (await _notes.CreateAsync(null, "<h1>Bills</h1>", null, 0, None)).Path);

        // Somebody's own name for it is left alone, and so is the one an import gave.
        await _library.RenameAsync(first.Path, "My own name.html", [], None);
        var mine = await _library.ReadPageAsync("Notes/My own name.html", None);
        await Save("Notes/My own name.html", "<h1>Something else</h1>", mine.Tag);
        Assert.Equal("Notes/My own name.html", (await _notes.NameAsync("Notes/My own name.html", [], None)).Path);
        Write("Evernote/Recipes/Soup.html", Evernote("Soup", "Recipes", "<div>Leeks</div>"));
        await Save("Evernote/Recipes/Soup.html", "<h1>Leek soup</h1>", (await _library.ReadPageAsync("Evernote/Recipes/Soup.html", None)).Tag);
        Assert.Equal("Evernote/Recipes/Soup.html", (await _notes.NameAsync("Evernote/Recipes/Soup.html", [], None)).Path);

        // Only its capitals change.
        var lower = await _notes.CreateAsync(null, "<h1>rome</h1>", null, 0, None);
        await Save(lower.Path, "<h1>Rome</h1>", lower.Tag);
        Assert.Equal("Notes/Rome.html", (await _notes.NameAsync(lower.Path, [], None)).Path);
        Assert.Contains("Rome.html", Directory.GetFiles(Local("Notes")).Select(Path.GetFileName));

        // One that differs only in its capitals would be the same file on a computer it syncs to.
        Assert.Equal("Notes/ROME 2.html", (await _notes.CreateAsync(null, "<h1>ROME</h1>", null, 0, None)).Path);

        // A name already as long as a drive takes still gets its number, in a folder that has one like it.
        var long1 = new string('n', 250);
        Write($"Evernote/Old/{long1}.html", Evernote("Long", "Old", "<div>Old</div>"));
        Write($"Evernote/Older/{long1}.html", Evernote("Long", "Older", "<div>Older</div>"));
        var shorter = await _notes.MoveAsync($"Evernote/Older/{long1}.html", "Evernote/Old", [], None);
        Assert.EndsWith(" 2.html", shorter.Path);
        Assert.InRange(Path.GetFileName(shorter.Path).Length, 200, 255);

        // As long as a title can be, it's still a name a drive takes, with room for its pictures.
        var endless = await _notes.CreateAsync(null, $"<h1>{string.Concat(Enumerable.Repeat("長い名前", 100))}</h1>", null, 0, None);
        Assert.InRange(Encoding.UTF8.GetByteCount(Path.GetFileName(endless.Path)), 100, 200);
        await AddPicture(endless.Path, "a.png");
    }

    [Fact]
    public async Task A_naming_that_fails_partway_leaves_everything_as_it_was()
    {
        if (OperatingSystem.IsWindows()) return;
        var note = await _notes.CreateAsync(null, "<h1>L</h1>", null, 0, None);
        var picture = await AddPicture(note.Path, "tram.jpg");
        await Save(note.Path, $"<h1>Lisbon</h1><p><img src=\"{picture.Src}\"/></p>", note.Tag);
        var before = Text(note.Path);
        // Nothing can be renamed in a folder that can't be written to.
        var mode = File.GetUnixFileMode(Local("Notes"));
        File.SetUnixFileMode(Local("Notes"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { await Assert.ThrowsAnyAsync<Exception>(() => _notes.NameAsync(note.Path, [], None)); }
        finally { File.SetUnixFileMode(Local("Notes"), mode); }
        Assert.Equal(before, Text(note.Path));
        Assert.True(File.Exists(Local("Notes/L files/tram.jpg")));
        Assert.Empty(Directory.GetFiles(Local(".homebase"), "*.tmp"));

        // And its pictures go back when it's only the page that can't be moved: locked, as Finder locks one.
        if (OperatingSystem.IsMacOS())
        {
            Lock(note.Path, on: true);
            try { await Assert.ThrowsAnyAsync<Exception>(() => _notes.NameAsync(note.Path, [], None)); }
            finally { Lock(note.Path, on: false); }
            Assert.Equal(["L files", "L.html"], Directory.GetFileSystemEntries(Local("Notes")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.True(File.Exists(Local("Notes/L files/tram.jpg")));
        }
        // A folder that syncs by itself is Syncthing's to keep where it is.
        Assert.Equal("conflict", await Refused(() => _notes.NameAsync(note.Path, ["Notes/L files"], None)));
        Assert.True(File.Exists(Local("Notes/L files/tram.jpg")));
        Assert.Equal("Notes/Lisbon.html", (await _notes.NameAsync(note.Path, [], None)).Path);
    }

    private void Lock(string path, bool on)
    {
        using var locking = System.Diagnostics.Process.Start("/usr/bin/chflags", [on ? "uchg" : "nouchg", Local(path)]);
        locking.WaitForExit();
        Assert.Equal(0, locking.ExitCode);
    }

    [Fact]
    public async Task Moving_a_note_takes_what_is_its_own_and_nothing_else()
    {
        await _notes.CreateNotebookAsync("Travel", None);
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        var picture = await AddPicture(note.Path, "tram.jpg");
        await Save(note.Path, $"<h1>Lisbon in March</h1><p><img src=\"{picture.Src}\"/></p>", note.Tag);
        // Both its name and its pictures' are taken where it's going.
        Write("Notes/Travel/Lisbon in March.html", PageDocument.Write(Trip, "", "Lisbon in March.html", _clock.GetUtcNow()));

        var moved = await _notes.MoveAsync(note.Path, "Notes/Travel", [], None);
        Assert.Equal("Notes/Travel/Lisbon in March 2.html", moved.Path);
        Assert.Contains("<img src=\"Lisbon%20in%20March%202%20files/tram.jpg\">", Text(moved.Path));
        Assert.True(File.Exists(Local("Notes/Travel/Lisbon in March 2 files/tram.jpg")));
        Assert.Empty((await _notes.MoveAsync(moved.Path, "Notes/Travel", [], None)).Moved);
        Assert.Equal("Notes/Lisbon in March 2.html", (await _notes.MoveAsync(moved.Path, null, [], None)).Path);

        // A page from Notion has its pictures in with the pages inside it, and takes the lot.
        Write("Notion/Trip.html", Notion("Trip", "<img src=\"Trip/map.png\"><a href=\"Trip/Packing.html\">Packing</a>"));
        Write("Notion/Trip/map.png", "picture");
        Write("Notion/Trip/Packing.html", Notion("Packing", "<p>Socks</p>"));
        Assert.Equal("Notes/Travel/Trip.html", (await _notes.MoveAsync("Notion/Trip.html", "Notes/Travel", [], None)).Path);
        Assert.True(File.Exists(Local("Notes/Travel/Trip/map.png")) && File.Exists(Local("Notes/Travel/Trip/Packing.html")));

        // A note that happens to be called what a notebook is, and links into it, doesn't take the notebook.
        var travel = await _notes.CreateAsync(null, "<h1>Travel</h1><p><a href=\"Travel/Trip.html\">Trip</a></p>", null, 0, None);
        Assert.Equal("Notes/Travel.html", travel.Path);
        await _notes.CreateNotebookAsync("Old", None);
        Assert.Single((await _notes.MoveAsync(travel.Path, "Notes/Old", [], None)).Moved);
        Assert.True(Directory.Exists(Local("Notes/Travel/Trip")));
    }

    [Fact]
    public async Task A_notebook_is_renamed_with_everything_in_it()
    {
        await _notes.CreateNotebookAsync("Travel", None);
        var note = await _notes.CreateAsync("Notes/Travel", Trip, "laptop", 1, None);
        var picture = await AddPicture(note.Path, "tram.jpg");
        await Save(note.Path, $"<h1>Lisbon in March</h1><p><img src=\"{picture.Src}\"/></p>", note.Tag, number: 2);
        await _notes.FavoriteAsync(note.Path, true, None);
        var date = Assert.Single(await Notes()).Changed;

        var (book, moved) = await _notes.RenameNotebookAsync("Notes/Travel", " Trips ", [], None);
        Assert.Equal(("Notes/Trips", "Trips", "notes", 1), (book.Path, book.Name, book.From, book.Notes));
        Assert.Equal(new EditedEntry("Notes/Travel", "Notes/Trips"), Assert.Single(moved));
        var now = Assert.Single(await Notes("Notes/Trips"));
        Assert.Equal(("Notes/Trips/Lisbon in March.html", true, date), (now.Path, now.Favorite, now.Changed));
        Assert.True(File.Exists(Local("Notes/Trips/Lisbon in March files/tram.jpg")));
        Assert.Equal(["Trips"], (await _notes.NotebooksAsync(None)).Notebooks.Select(one => one.Name));
        // The editor it was open in is known by its last save still, though it never heard that was made.
        Assert.Equal("stale", await Refused(() => Save(now.Path, Trip, note.Tag, number: 1)));
        await Save(now.Path, "<h1>Lisbon in March</h1><p>Again.</p>", note.Tag, number: 3);

        // The same name is no change, and one that differs in capitals is.
        Assert.Equal("Notes/Trips", (await _notes.RenameNotebookAsync("Notes/Trips", "Trips", [], None)).Notebook.Path);
        Assert.Equal("Notes/trips", (await _notes.RenameNotebookAsync("Notes/Trips", "trips", [], None)).Notebook.Path);
        await _notes.CreateNotebookAsync("Home", None);
        await _notes.CreateAsync(null, "<h1>Boiler</h1>", null, 0, None);
        Assert.Equal("conflict", await Refused(() => _notes.RenameNotebookAsync("Notes/trips", "Home", [], None)));
        // Where that note's pictures would go.
        Assert.Equal("conflict", await Refused(() => _notes.RenameNotebookAsync("Notes/trips", "Boiler files", [], None)));
        Assert.Equal("invalid_path", await Refused(() => _notes.RenameNotebookAsync("Notes/trips", "a/b", [], None)));
        Assert.Equal("not_found", await Refused(() => _notes.RenameNotebookAsync("Notes/Travel", "Else", [], None)));
        Assert.Equal("not_found", await Refused(() => _notes.RenameNotebookAsync("Notes", "Else", [], None)));
        Assert.True(File.Exists(Local("Notes/trips/Lisbon in March.html")));
    }

    [Fact]
    public async Task A_notebook_is_not_renamed_if_its_possible_parent_page_is_too_large_to_read()
    {
        Write("Notion/Trip.html", Notion("Trip", "<a href=\"Trip/Packing.html\">Packing</a>"));
        using (var file = File.OpenWrite(Local("Notion/Trip.html"))) file.SetLength(PageSource.Largest + 1);
        Write("Notion/Trip/Packing.html", Notion("Packing", "<p>Socks</p>"));

        Assert.Equal("too_large", await Refused(() => _notes.RenameNotebookAsync("Notion/Trip", "Lisbon", [], None)));
        Assert.True(File.Exists(Local("Notion/Trip.html")));
        Assert.True(File.Exists(Local("Notion/Trip/Packing.html")));
        Assert.False(Directory.Exists(Local("Notion/Lisbon")));
    }

    [Fact]
    public async Task A_notebook_from_Notion_takes_the_page_its_the_folder_of_along()
    {
        Write("Notion/Trip.html", Notion("Trip", "<img src=\"Trip/map.png\"><a href=\"Trip/Packing.html\">Packing</a>"));
        Write("Notion/Trip/map.png", "picture");
        Write("Notion/Trip/Packing.html", Notion("Packing", "<p>Socks</p>"));
        // Beside one that's only called the same, which has nothing to do with it.
        Write("Notion/Home.html", Notion("Home", "<p>Top</p>"));
        Write("Notion/Home/Rent.html", Notion("Rent", "<p>First of the month</p>"));

        var (book, moved) = await _notes.RenameNotebookAsync("Notion/Trip", "Lisbon", [], None);
        Assert.Equal("Notion/Lisbon", book.Path);
        Assert.Equal(["Notion/Lisbon.html", "Notion/Lisbon"], moved.Select(one => one.To));
        Assert.Contains("<img src=\"Lisbon/map.png\">", Text("Notion/Lisbon.html"));
        Assert.Contains("href=\"Lisbon/Packing.html\"", Text("Notion/Lisbon.html"));
        Assert.Equal("Packing", Assert.Single(await Notes("Notion/Lisbon")).Title);

        Assert.Equal(new EditedEntry("Notion/Home", "Notion/House"), Assert.Single((await _notes.RenameNotebookAsync("Notion/Home", "House", [], None)).Moved));
        Assert.True(File.Exists(Local("Notion/Home.html")) && File.Exists(Local("Notion/House/Rent.html")));
        // What's in no notebook of Notion's is where more from there is added.
        Assert.Equal("conflict", await Refused(() => _notes.RenameNotebookAsync("Notion", "Else", [], None)));
    }

    [Fact]
    public async Task Deleting_a_note_puts_its_pictures_in_Trash_too_but_never_other_notes()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        await AddPicture(note.Path, "tram.jpg");
        Write("Notion/Trip.html", Notion("Trip", "<img src=\"Trip/map.png\">"));
        Write("Notion/Trip/map.png", "picture");
        Write("Notion/Trip/Packing.html", Notion("Packing", "<p>Socks</p>"));

        var gone = new List<string>();
        await _notes.DeleteAsync(note.Path, [], gone.Add, None);
        Assert.Equal(["Notes/Lisbon in March.html", "Notes/Lisbon in March files"], gone);
        await _notes.DeleteAsync("Notion/Trip.html", [], gone.Add, None);
        Assert.True(File.Exists(Local("Notion/Trip/Packing.html")));
        Assert.Equal("Packing", Assert.Single(await Notes()).Title);
        Assert.Equal(3, (await _library.BinAsync(None)).Entries.Count);
        Assert.Equal("not_found", await Refused(() => _notes.DeleteAsync(note.Path, [], gone.Add, None)));
    }

    [Fact]
    public async Task A_notebook_called_what_a_notes_pictures_would_be_is_still_a_notebook()
    {
        await _notes.CreateNotebookAsync("Tax files", None);
        await _notes.CreateAsync("Notes/Tax files", "<h1>Receipts</h1>", null, 0, None);
        // Uncloud wouldn't name a note this, but My files lets somebody.
        Write("Notes/Tax.html", PageDocument.Write("<h1>Tax</h1><p><a href=\"Tax%20files/Receipts.html\">Receipts</a></p>",
            "", "Tax.html", _clock.GetUtcNow()));
        Assert.Equal(["Receipts", "Tax"], (await Notes()).Select(note => note.Title).Order());
        Assert.Equal("Tax files", Assert.Single((await _notes.NotebooksAsync(None)).Notebooks).Name);
        Assert.Equal("conflict", await Refused(() => AddPicture("Notes/Tax.html", "receipt.jpg")));
        Assert.False(File.Exists(Local("Notes/Tax files/receipt.jpg")));
        var trashed = new List<string>();
        await _notes.DeleteAsync("Notes/Tax.html", [], trashed.Add, None);
        Assert.Equal(["Notes/Tax.html"], trashed);
        Assert.Equal("Receipts", Assert.Single(await Notes()).Title);

        // A web page attached to an Evernote note is the note's, and no note.
        Write("Evernote/Work/Brief.html", EvernotePage.Render(new EnexNote("Brief", null, null, [], null, null, "<en-note/>",
                [new EnexResource("page.html", "text/html", 5, "00", null)], []), "Work", "Work.enex",
            [new EvernotePage.Attachment("Brief%20files/page.html", "page.html", "text/html", 5)]));
        Write("Evernote/Work/Brief files/page.html", "<p>hi</p>");
        Assert.Equal("Brief", Assert.Single(await Notes("Evernote/Work")).Title);
        var gone = new List<string>();
        await _notes.DeleteAsync("Evernote/Work/Brief.html", [], gone.Add, None);
        Assert.Equal(2, gone.Count);
    }

    /// <summary>A note from Evernote with a picture and a web page attached, moved out of where Evernote's notes land.</summary>
    private async Task<string> MovedBrief(string to = "Notes/One")
    {
        Write("Evernote/Work/Brief.html", EvernotePage.Render(new EnexNote("Brief", null, null, [], null, null, "<en-note>The lobby</en-note>",
                [new EnexResource("page.html", "text/html", 5, "00", null), new EnexResource("photo.jpg", "image/jpeg", 5, "01", null)], []),
            "Work", "Work.enex",
            [new EvernotePage.Attachment("Brief%20files/page.html", "page.html", "text/html", 5),
             new EvernotePage.Attachment("Brief%20files/photo.jpg", "photo.jpg", "image/jpeg", 5)]));
        Write("Evernote/Work/Brief files/page.html", "<html><head><title>Saved</title></head><body><p>A page from the web</p></body></html>");
        Write("Evernote/Work/Brief files/photo.jpg", "picture");
        foreach (var name in new[] { "One", "Two" })
            if (!Directory.Exists(Local($"Notes/{name}"))) await _notes.CreateNotebookAsync(name, None);
        return (await _notes.MoveAsync("Evernote/Work/Brief.html", to, [], None)).Path;
    }

    [Fact]
    public async Task A_note_from_Evernote_keeps_what_was_attached_to_it_however_often_it_is_moved()
    {
        var path = await MovedBrief();
        Assert.Equal("Notes/One/Brief.html", path);
        // Wherever it is, what's attached is the note's: no note, nor a notebook, of its own.
        Assert.Equal("Brief", Assert.Single(await Notes()).Title);
        Assert.Empty(await Notes(query: "web"));
        Assert.Equal("not_found", await Refused(() => _notes.DeleteAsync("Notes/One/Brief files/page.html", [], _ => { }, None)));

        var moved = await _notes.MoveAsync(path, "Notes/Two", [], None);
        Assert.Equal(["Notes/Two/Brief.html", "Notes/Two/Brief files"], moved.Moved.Select(move => move.To));
        Assert.Empty(Directory.GetFileSystemEntries(Local("Notes/One")));

        // Changed here, it's Uncloud's page and not Evernote's any more, and they're still attached to it.
        var tag = (await _library.ReadPageAsync(moved.Path, None)).Tag;
        await Save(moved.Path, "<h1>Brief</h1><p>The lobby <a href=\"Brief%20files/page.html\">page.html</a></p>", tag);
        await _library.RenameAsync("Notes/Two", "Three", [], None);
        var top = await _notes.MoveAsync("Notes/Three/Brief.html", null, [], None);
        Assert.True(File.Exists(Local("Notes/Brief files/page.html")) && File.Exists(Local("Notes/Brief files/photo.jpg")));
        Assert.Equal("Brief", Assert.Single(await Notes()).Title);
        Assert.Equal(["One", "Three"], (await _notes.NotebooksAsync(None)).Notebooks.Select(one => one.Name));
        Assert.Equal(1, (await _notes.NotebooksAsync(None)).Notes);

        // A name already taken where it goes is changed for both, and its links with it.
        Write("Notes/One/Brief.html", PageDocument.Write("<h1>Another</h1>", "", "Brief.html", _clock.GetUtcNow()));
        var numbered = await _notes.MoveAsync(top.Path, "Notes/One", [], None);
        Assert.Equal("Notes/One/Brief 2.html", numbered.Path);
        Assert.Contains("href=\"Brief%202%20files/page.html\"", Text(numbered.Path));
        Assert.True(File.Exists(Local("Notes/One/Brief 2 files/page.html")));
    }

    [Fact]
    public async Task A_moved_note_from_Evernote_takes_pictures_and_goes_to_Trash_with_what_was_attached()
    {
        var path = await MovedBrief();
        Assert.Equal("Notes/One/Brief files/tram.jpg", (await AddPicture(path, "tram.jpg")).Path);
        var gone = new List<string>();
        await _notes.DeleteAsync(path, [], gone.Add, None);
        Assert.Equal(["Notes/One/Brief.html", "Notes/One/Brief files"], gone);
        Assert.Empty(await Notes());
        Assert.Equal(2, (await _library.BinAsync(None)).Entries.Count);
    }

    [Fact]
    public async Task A_folder_with_a_note_in_it_is_never_taken_for_what_was_attached()
    {
        // Each of these is somebody's note: written here, from Evernote, or from Notion.
        foreach (var (name, page) in new[]
                 {
                     ("Uncloud", PageDocument.Write("<h1>Receipts</h1>", "", "Receipts.html", _clock.GetUtcNow())),
                     ("Evernote", Evernote("Receipts", "Tax", "<div>Receipts</div>")), ("Notion", Notion("Receipts", "<p>Receipts</p>"))
                 })
        {
            var path = await MovedBrief($"Notes/{(name == "Uncloud" ? "One" : "Two")}");
            var files = path.Replace(".html", " files");
            Write($"{files}/Receipts.html", page);
            Assert.Contains(await Notes(), note => note.Path == $"{files}/Receipts.html");
            Assert.Equal("conflict", await Refused(() => AddPicture(path, "tram.jpg")));
            Assert.Single((await _notes.MoveAsync(path, null, [], None)).Moved);
            var gone = new List<string>();
            await _notes.DeleteAsync("Notes/Brief.html", [], gone.Add, None);
            Assert.Equal(["Notes/Brief.html"], gone);
            Assert.True(File.Exists(Local($"{files}/Receipts.html")));
            Directory.Delete(Local(files), recursive: true);
        }

        // Nor one with web pages somebody saved, beside a note made here, which only ever has pictures put beside it.
        var tax = await _notes.CreateAsync(null, "<h1>Tax</h1><p><a href=\"Tax%20files/Rates.html\">Rates</a></p>", null, 0, None);
        Write("Notes/Tax files/Rates.html", "<html><head><title>Rates</title></head><body><p>20%</p></body></html>");
        Assert.Equal(["Rates", "Tax"], (await Notes()).Select(note => note.Title).Order());
        Assert.Contains((await _notes.NotebooksAsync(None)).Notebooks, one => one.Name == "Tax files");
        Assert.Equal("conflict", await Refused(() => AddPicture(tax.Path, "receipt.jpg")));
        await _notes.DeleteAsync(tax.Path, [], _ => { }, None);
        Assert.Equal("Rates", Assert.Single(await Notes()).Title);
    }

    [Fact]
    public async Task Only_notes_and_lists_are_reached_and_only_as_the_drive_spells_them()
    {
        Write("Documents/Page.html", PageDocument.Write("<p>Hi</p>", "", "Page.html", _clock.GetUtcNow()));
        Write(".mail/Secret.html", "<p>Hi</p>");
        await _notes.CreateAsync(null, Trip, null, 0, None);
        await _notes.CreateListAsync("House", None);
        foreach (var path in new[] { "Documents/Page.html", ".mail/Secret.html", "../x.html", "", "To-dos/House.html", "Notes", "notes/lisbon in march.html" })
        {
            Assert.Equal("not_found", await Refused(() => _notes.DeleteAsync(path, [], _ => { }, None)));
            Assert.Equal("not_found", await Refused(() => _notes.NameAsync(path, [], None)));
            Assert.Equal("not_found", await Refused(() => _notes.MoveAsync(path, null, [], None)));
            Assert.Equal("not_found", await Refused(() => AddPicture(path, "a.jpg")));
        }
        Assert.Equal("not_found", await Refused(() => _notes.DeleteListAsync("Notes/Lisbon in March.html", [], _ => { }, None)));
        Assert.Equal("not_found", await Refused(() => _notes.AddAsync("Milk", null, "Notes/Lisbon in March.html", None)));
        Assert.Equal("not_found", await Refused(() => _notes.CreateAsync("Documents", "", null, 0, None)));
    }

    [Fact]
    public async Task The_Notes_folder_is_made_when_it_is_needed_and_not_left_behind_for_nothing()
    {
        Assert.Empty(await Notes());
        Assert.False(Directory.Exists(Local("Notes")));
        using var full = new LibraryService(_root, new MetadataIndex()) { Space = _ => new StorageReport(0, 1000) };
        using var notes = new NotesService(full);
        Assert.Equal("unavailable", await Refused(() => notes.CreateAsync(null, Trip, null, 0, None)));
        Assert.False(Directory.Exists(Local("Notes")));
        Assert.Empty(Directory.GetFiles(Local(".homebase"), "*.tmp"));

        File.WriteAllText(Local("Notes"), "a file by that name");
        Assert.Equal("conflict", await Refused(() => _notes.CreateAsync(null, Trip, null, 0, None)));
        Assert.Equal("conflict", await Refused(() => _notes.CreateNotebookAsync("Travel", None)));
        File.Delete(Local("Notes"));

        // While an import is writing there, nothing is added under it.
        await _library.BeginImportAsync("Evernote", None);
        Write("Evernote/Recipes/Soup.html", Evernote("Soup", "Recipes", "<div>Leeks</div>"));
        Assert.Equal("busy", await Refused(() => _notes.CreateAsync("Evernote/Recipes", Trip, null, 0, None)));
        Assert.Equal("busy", await Refused(() => _notes.MoveAsync("Evernote/Recipes/Soup.html", null, [], None)));
        Assert.False(Directory.Exists(Local("Notes")));
        _library.EndImport();
        Assert.Equal("Evernote/Recipes/Lisbon in March.html", (await _notes.CreateAsync("Evernote/Recipes", Trip, null, 0, None)).Path);
    }

    // ───────────────────────────── Saving as it's typed ─────────────────────────────

    [Fact]
    public async Task A_sitting_puts_the_version_before_it_in_Trash_and_then_one_an_hour()
    {
        Write("Evernote/Recipes/Soup.html", Evernote("Soup", "Recipes", "<div>Leeks</div>"));
        const string path = "Evernote/Recipes/Soup.html";
        var tag = (await _library.ReadPageAsync(path, None)).Tag;
        async Task<int> Kept() => (await _library.BinAsync(None)).Entries.Count(entry => entry.Path == path);

        for (var number = 1; number <= 30; number++)
        {
            tag = (await Save(path, $"<h1>Soup</h1><p>{number}</p>", tag, number: number)).Tag;
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(1, await Kept());
        for (var number = 31; number <= 65; number++)
        {
            tag = (await Save(path, $"<h1>Soup</h1><p>{number}</p>", tag, number: number)).Tag;
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(2, await Kept());

        // Somebody else sitting down to it: what it said before they did is kept.
        _clock.Advance(TimeSpan.FromMinutes(10));
        tag = (await Save(path, "<h1>Soup</h1><p>Phone</p>", tag, sitting: "phone")).Tag;
        Assert.Equal(3, await Kept());
        // But never more than one in ten minutes.
        tag = (await Save(path, "<h1>Soup</h1><p>Back</p>", tag, sitting: "laptop", number: 66)).Tag;
        Assert.Equal(3, await Kept());

        // A version a laptop sent is nobody's typing here, so it's kept however lately this sitting saved.
        _clock.Advance(TimeSpan.FromMinutes(11));
        Write(path, Text(path).Replace("Back", "From a laptop"));
        tag = (await _library.ReadPageAsync(path, None)).Tag;
        await Save(path, "<h1>Soup</h1><p>Over it</p>", tag, number: 67);
        Assert.Equal(4, await Kept());
    }

    [Fact]
    public async Task A_new_note_being_typed_leaves_nothing_in_Trash()
    {
        var note = await _notes.CreateAsync(null, "<h1>L</h1>", "laptop", 0, None);
        var tag = note.Tag;
        foreach (var number in Enumerable.Range(1, 10))
            tag = (await Save(note.Path, $"<h1>L{number}</h1>", tag, number: number)).Tag;
        Assert.Empty((await _library.BinAsync(None)).Entries);
    }

    [Fact]
    public async Task A_save_whose_answer_was_lost_is_not_a_conflict_and_a_late_one_undoes_nothing()
    {
        var note = await _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None);
        // Written, but the answer never came: the editor still has the version before.
        await Save(note.Path, "<h1>Trip</h1><p>One</p>", note.Tag, number: 1);
        var second = await Save(note.Path, "<h1>Trip</h1><p>One two</p>", note.Tag, number: 2);
        Assert.Contains("One two", Text(note.Path));
        Assert.False(second.Merged);

        // A save it gave up on, arriving after the ones that followed.
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1>", note.Tag, number: 1)));
        Assert.Contains("One two", Text(note.Path));

        // The same one again, sent by a phone by itself, is already there.
        Assert.Equal(second.Tag, (await Save(note.Path, "<h1>Trip</h1><p>One two</p>", note.Tag, number: 2)).Tag);
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1><p>Other</p>", note.Tag, number: 2)));

        // Nobody else's save is taken from a version that's gone, nor one that doesn't say whose it is.
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Mine</h1>", note.Tag, sitting: "phone", number: 9)));
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Mine</h1>", note.Tag, sitting: null)));
        await Save(note.Path, "<h1>Trip</h1><p>Phone</p>", second.Tag, sitting: "phone");
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1><p>One two three</p>", second.Tag, number: 3)));
        Assert.Contains("Phone", Text(note.Path));
    }

    [Fact]
    public async Task A_late_save_cannot_undo_a_newer_save_with_the_same_tag()
    {
        var note = await _notes.CreateAsync(null, Trip, "laptop", 0, None);
        var newest = await Save(note.Path, Trip, note.Tag, number: 2);
        Assert.Equal(note.Tag, newest.Tag);
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Earlier draft</h1>", note.Tag, number: 1)));
        Assert.Equal(newest.Tag, (await Save(note.Path, Trip, note.Tag, number: 2)).Tag);
        Assert.Contains("Lisbon in March", Text(note.Path));
    }

    [Fact]
    public async Task An_editor_that_never_heard_its_note_was_made_gets_that_one_and_not_a_second()
    {
        var first = await _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None);
        var again = await _notes.CreateAsync(null, "<h1>Trip</h1><p>More</p>", "laptop", 1, None);
        Assert.Equal(first.Path, again.Path);
        Assert.Contains("More", Text(first.Path));
        Assert.Equal(first.Path, (await _notes.CreateAsync(null, "<h1>Trip</h1><p>More still</p>", "laptop", 2, None)).Path);
        Assert.Single(await Notes());

        // Once it has saved its note it knows which it is, so a first try arriving only now makes no second, and another is another.
        var tag = (await _library.ReadPageAsync(first.Path, None)).Tag;
        await Save(first.Path, "<h1>Trip</h1><p>Saved</p>", tag, number: 3);
        Assert.Equal("conflict", await Refused(() => _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None)));
        Assert.Single(await Notes());
        Assert.Equal("Notes/Other.html", (await _notes.CreateAsync(null, "<h1>Other</h1>", "laptop", 4, None)).Path);
        // And one changed by something else since isn't written over.
        var third = await _notes.CreateAsync(null, "<h1>Third</h1>", "phone", 0, None);
        Write(third.Path, Text(third.Path).Replace("Third", "Synced"));
        Assert.Equal("Notes/Third 2.html", (await _notes.CreateAsync(null, "<h1>Third</h1>", "phone", 1, None)).Path);
        Assert.Contains("Synced", Text(third.Path));
    }

    [Fact]
    public async Task Overlapping_requests_for_the_same_new_note_create_it_once()
    {
        var notebook = await _notes.CreateNotebookAsync("Travel", None);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            return await _notes.CreateAsync(notebook.Path, Trip, "laptop", 0, None);
        }).ToArray();

        start.SetResult();
        var responses = await Task.WhenAll(requests);
        Assert.All(responses, note => Assert.Equal("Notes/Travel/Lisbon in March.html", note.Path));
        Assert.Single(await Notes(notebook.Path));
    }

    [Fact]
    public async Task Asking_again_for_a_new_note_undoes_nothing_done_to_it_since()
    {
        // A try it gave up on, arriving after the one that followed, whichever of them made the note.
        await _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None);
        await _notes.CreateAsync(null, "<h1>Trip</h1><p>Newer</p>", "laptop", 1, None);
        Assert.Equal("conflict", await Refused(() => _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None)));
        await _notes.CreateAsync(null, "<h1>Pack</h1><p>Newer</p>", "phone", 1, None);
        Assert.Equal("conflict", await Refused(() => _notes.CreateAsync(null, "<h1>Pack</h1>", "phone", 0, None)));
        Assert.Equal(["Pack", "Trip"], (await Notes()).Select(note => note.Title).Order());
        Assert.All(await Notes(), note => Assert.Equal("Newer", note.Words));
        // The very same one twice is only that one.
        await _notes.CreateAsync(null, "<h1>Pack</h1><p>Newer</p>", "phone", 1, None);
        Assert.Equal(2, (await Notes()).Count);

        // Ticked elsewhere before the editor has heard there's a note at all, it's still ticked, and the editor is told.
        string Shop(string more) => $"<h1>Shop</h1><ul>{Line("Limes", "2026-12-16")}</ul><p>{more}</p>";
        var shop = await _notes.CreateAsync(null, Shop("a"), "tablet", 0, None);
        Assert.False(shop.Merged);
        await _notes.ChangeAsync(Assert.Single(await Todos()).Id, new TodoChange(true, false, null, null, null), None);
        var again = await _notes.CreateAsync(null, Shop("ab"), "tablet", 1, None);
        Assert.Equal((shop.Path, true), (again.Path, again.Merged));
        Assert.True((await _notes.CreateAsync(null, Shop("abc"), "tablet", 2, None)).Merged);
        Assert.True(Assert.Single(TaskLines.Read(Text(shop.Path))).Done);
        Assert.Contains("<p>abc</p>", Text(shop.Path));
    }

    [Fact]
    public async Task A_page_that_would_be_too_long_to_open_again_is_not_saved()
    {
        var note = await _notes.CreateAsync(null, "<h1>Long</h1>", "laptop", 0, None);
        var nearly = "<p>" + new string('x', (int)PageSource.Largest - 500) + "</p>";
        Assert.Equal("too_large", await Refused(() => Save(note.Path, nearly, note.Tag)));
        Assert.Equal("too_large", await Refused(() => _notes.CreateAsync(null, nearly, null, 0, None)));
        Assert.Equal("too_large", await Refused(() => _library.SavePageCopyAsync(note.Path, nearly, None)));
        await Save(note.Path, "<h1>Short</h1>", note.Tag, number: 2);
    }

    [Fact]
    public async Task A_version_from_anywhere_else_is_never_written_over()
    {
        var note = await _notes.CreateAsync(null, "<h1>Trip</h1>", "laptop", 0, None);
        var saved = await Save(note.Path, "<h1>Trip</h1><p>One</p>", note.Tag, number: 1);
        Write(note.Path, Text(note.Path).Replace("One", "Synced"));
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1><p>Two</p>", saved.Tag, number: 2)));
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1><p>Two</p>", note.Tag, number: 3)));
        Assert.Contains("Synced", Text(note.Path));
    }

    // ───────────────────────────── To-dos ─────────────────────────────

    [Fact]
    public async Task In_a_note_only_a_line_with_a_day_is_a_to_do_and_in_a_list_every_line_is()
    {
        await _notes.CreateAsync(null, $"<h1>Lisbon in March</h1><ul>{Line("Ask Ana about the keys")}{Line("Renew <strong>passport</strong>", "2026-12-14")}"
            + $"{Line("Book flights", "2026-12-17")}</ul>", null, 0, None);
        var house = await _notes.CreateListAsync("House", None);
        await _notes.AddAsync("Fix the  gate\nlatch", null, house.Path, None);
        await _notes.AddAsync("Call the plumber", new DateOnly(2026, 12, 16), house.Path, None);
        // An Evernote note's checklist has no days until it's been saved here, whatever it says.
        Write("Evernote/Old/Jobs.html", Evernote("Jobs", "Old", "<div><en-todo/>Sand the door</div>"));

        var page = await _notes.TodosAsync(null, None);
        Assert.Equal(
            [("Renew passport", "2026-12-14", null, "Lisbon in March"), ("Call the plumber", "2026-12-16", "House", null),
             ("Book flights", "2026-12-17", null, "Lisbon in March"), ("Fix the gate latch", null, "House", null)],
            page.Todos.Select(todo => (todo.Text, todo.Day?.ToString("yyyy-MM-dd"), todo.List, todo.Note)));
        Assert.Equal(("To-dos/House.html", "House", 2), page.Lists.Select(list => (list.Path, list.Name, list.Open)).Single());
        Assert.Contains("<li class=\"task\" data-day=\"2026-12-14\"><input type=\"checkbox\" disabled> <p>Renew <strong>passport</strong></p></li>",
            Text("Notes/Lisbon in March.html"));
        // A list isn't a note, nor one of the notebooks.
        Assert.DoesNotContain(await Notes(), note => note.Path.StartsWith("To-dos/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ticking_changes_one_line_and_not_the_notes_date_and_is_not_in_Trash()
    {
        var note = await _notes.CreateAsync(null,
            $"<h1>Trip</h1><ul>{Line("Renew passport", "2026-12-14")}{Line("Book flights", "2026-12-17")}</ul><p>Days &amp; nights</p>", null, 0, None);
        var before = Text(note.Path);
        var made = Assert.Single(await Notes()).Changed;
        _clock.Advance(TimeSpan.FromHours(3));
        var passport = (await Todos())[0];

        var done = await _notes.ChangeAsync(passport.Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal((true, _clock.GetUtcNow(), passport.Id), (done.Done, done.DoneAt, done.Id));
        Assert.Equal(before.Replace(
                "<li class=\"task\" data-day=\"2026-12-14\"><input type=\"checkbox\" disabled>",
                "<li class=\"task\" data-day=\"2026-12-14\" data-done=\"2026-12-16T20:42:05Z\"><input type=\"checkbox\" disabled checked>"),
            Text(note.Path));
        Assert.Equal(made, Assert.Single(await Notes()).Changed);
        Assert.Empty((await _library.BinAsync(None)).Entries);

        // It's out of what's to do, in today's done, and in Done.
        Assert.Equal("Book flights", Assert.Single(await Todos()).Text);
        Assert.Equal(2, (await Todos(_clock.GetUtcNow().AddHours(-1))).Count);
        Assert.Equal("Renew passport", Assert.Single((await _notes.DoneAsync(null, null, None)).Todos).Text);

        // Ticked again elsewhere, when it was done stays; unticked, the page is as it was.
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(done.DoneAt, (await _notes.ChangeAsync(passport.Id, new TodoChange(true, false, null, null, null), None)).DoneAt);
        await _notes.ChangeAsync(passport.Id, new TodoChange(false, false, null, null, null), None);
        Assert.Equal(before, Text(note.Path));
    }

    [Fact]
    public async Task A_to_do_in_a_note_keeps_its_words_there_and_one_in_a_list_can_be_changed_moved_and_deleted()
    {
        await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Book flights", "2026-12-17")}</ul>", null, 0, None);
        var flights = Assert.Single(await Todos());
        Assert.Equal("conflict", await Refused(() => _notes.ChangeAsync(flights.Id, new TodoChange(null, false, null, "Book trains", null), None)));
        Assert.Equal("conflict", await Refused(() => _notes.RemoveAsync(flights.Id, None)));
        Assert.Equal(new DateOnly(2026, 12, 20),
            (await _notes.ChangeAsync(flights.Id, new TodoChange(null, true, new DateOnly(2026, 12, 20), null, null), None)).Day);
        // Without its day it's only a line of the note again.
        await _notes.ChangeAsync(flights.Id, new TodoChange(null, true, null, null, null), None);
        Assert.Empty(await Todos());
        Assert.Contains("Book flights", Text("Notes/Trip.html"));

        var milk = await _notes.AddAsync("Milk", null, null, None);
        Assert.Equal(("To-dos/To-dos.html", "To-dos"), (milk.Path, milk.List));
        var house = await _notes.CreateListAsync("House", None);
        var oat = await _notes.ChangeAsync(milk.Id, new TodoChange(null, false, null, "Oat <milk> & \"tea\"", null), None);
        Assert.Equal("Oat <milk> & \"tea\"", oat.Text);
        Assert.NotEqual(milk.Id, oat.Id);
        Assert.Equal("not_found", await Refused(() => _notes.ChangeAsync(milk.Id, new TodoChange(true, false, null, null, null), None)));

        var moved = await _notes.ChangeAsync(oat.Id, new TodoChange(true, true, new DateOnly(2026, 12, 18), null, house.Path), None);
        Assert.Equal(("House", true, new DateOnly(2026, 12, 18), "Oat <milk> & \"tea\""), (moved.List, moved.Done, moved.Day!.Value, moved.Text));
        Assert.DoesNotContain("milk", Text("To-dos/To-dos.html"));
        Assert.DoesNotContain("<ul>", Text("To-dos/To-dos.html"));

        await _notes.RemoveAsync(moved.Id, None);
        Assert.Empty((await _notes.DoneAsync(null, null, None)).Todos);
        // What a list said before something was deleted from it is in Trash.
        Assert.Contains((await _library.BinAsync(None)).Entries, entry => entry.Path == house.Path);
        Assert.Equal("invalid_path", await Refused(() => _notes.AddAsync("  \n ", null, house.Path, None)));
        Assert.Equal("invalid_path", await Refused(() => _notes.AddAsync(new string('x', 1001), null, house.Path, None)));
    }

    [Fact]
    public async Task Lines_that_say_the_same_and_lines_under_lines_are_told_apart()
    {
        var list = await _notes.CreateListAsync("House", None);
        var page = await _library.ReadPageAsync(list.Path, None);
        await Save(list.Path, $"<ul>{Line("Paint")}<li data-checked=\"false\"><p>Kitchen</p><ul>{Line("Paint")}{Line("Floor")}</ul></li>{Line("Paint")}</ul>", page.Tag);
        var todos = await Todos();
        Assert.Equal(["Paint", "Kitchen", "Paint", "Floor", "Paint"], todos.Select(todo => todo.Text));
        Assert.Equal(5, todos.Select(todo => todo.Id).Distinct().Count());

        await _notes.ChangeAsync(todos[2].Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal([false, false, true, false, false], TaskLines.Read(Text(list.Path)).Select(line => line.Done));
        // One added goes after the rest, not under the last of them, and one deleted leaves what was under it.
        await _notes.AddAsync("Windows", null, list.Path, None);
        await _notes.RemoveAsync((await Todos()).Single(todo => todo.Text == "Kitchen").Id, None);
        Assert.Equal([("Paint", 0), ("Paint", 0), ("Floor", 0), ("Paint", 0), ("Windows", 0)],
            TaskLines.Read(Text(list.Path)).Select(line => (line.Words, line.Depth)));
    }

    [Fact]
    public async Task Of_lines_that_say_the_same_one_is_never_taken_for_another()
    {
        var content = $"<h1>Shop</h1><ul>{Line("Buy milk", "2026-12-14")}{Line("Buy milk", "2026-12-17")}</ul>";
        var note = await _notes.CreateAsync(null, content, "laptop", 0, None);
        var (monday, thursday) = ((await Todos())[0], (await Todos())[1]);
        // Monday's goes, in the note. A tick for it, from a phone that hasn't heard, isn't one for Thursday's.
        var left = await Save(note.Path, $"<h1>Shop</h1><ul>{Line("Buy milk", "2026-12-17")}</ul>", note.Tag);
        Assert.Equal("not_found", await Refused(() => _notes.ChangeAsync(monday.Id, new TodoChange(true, false, null, null, null), None)));
        Assert.Equal("not_found", await Refused(() => _notes.ChangeAsync(thursday.Id, new TodoChange(true, false, null, null, null), None)));
        Assert.False(Assert.Single(await Todos()).Done);

        // The other way round: Monday's is ticked while the note it's open in has lost it, and then while it hasn't.
        var both = await Save(note.Path, content, left.Tag, number: 2);
        await _notes.ChangeAsync((await Todos())[0].Id, new TodoChange(true, false, null, null, null), None);
        Assert.False((await Save(note.Path, $"<h1>Shop</h1><ul>{Line("Buy milk", "2026-12-17")}</ul>", both.Tag, number: 3)).Merged);
        Assert.False(Assert.Single(TaskLines.Read(Text(note.Path))).Done);
        both = await Save(note.Path, content, (await _library.ReadPageAsync(note.Path, None)).Tag, number: 4);
        await _notes.ChangeAsync((await Todos())[0].Id, new TodoChange(true, false, null, null, null), None);
        await Save(note.Path, content.Replace("Shop", "Shopping"), both.Tag, number: 5);
        Assert.Equal([true, false], TaskLines.Read(Text(note.Path)).Select(line => line.Done));
        // With another like them typed above, Monday's is still told by its day.
        await Save(note.Path, content, (await _library.ReadPageAsync(note.Path, None)).Tag, number: 6);
        both = new SavedPage((await _library.ReadPageAsync(note.Path, None)).Tag, false);
        await _notes.ChangeAsync((await Todos())[0].Id, new TodoChange(true, false, null, null, null), None);
        await Save(note.Path, content.Replace("<ul>", $"<ul>{Line("Buy milk", "2026-12-20")}"), both.Tag, number: 7);
        Assert.Equal([false, true, false], TaskLines.Read(Text(note.Path)).Select(line => line.Done));
    }

    [Fact]
    public async Task A_tick_follows_the_date_when_identical_checklist_lines_are_reordered()
    {
        var monday = Line("Buy milk", "2026-12-14");
        var thursday = Line("Buy milk", "2026-12-17");
        var note = await _notes.CreateAsync(null, $"<ul>{monday}{thursday}</ul>", "laptop", 0, None);
        await _notes.ChangeAsync((await Todos()).Single(todo => todo.Day == new DateOnly(2026, 12, 14)).Id,
            new TodoChange(true, false, null, null, null), None);

        var saved = await Save(note.Path, $"<ul>{thursday}{monday}</ul>", note.Tag);
        Assert.True(saved.Merged);
        Assert.Equal([false, true], TaskLines.Read(Text(note.Path)).Select(line => line.Done));
    }

    [Fact]
    public async Task A_tick_does_not_follow_the_position_of_a_dated_duplicate_that_was_replaced()
    {
        var thursday = Line("Buy milk", "2026-12-17");
        var note = await _notes.CreateAsync(null, $"<ul>{Line("Buy milk", "2026-12-14")}{thursday}</ul>", "laptop", 0, None);
        await _notes.ChangeAsync((await Todos()).Single(todo => todo.Day == new DateOnly(2026, 12, 14)).Id,
            new TodoChange(true, false, null, null, null), None);

        var saved = await Save(note.Path, $"<ul>{Line("Buy eggs", "2026-12-16")}{thursday}</ul>", note.Tag);
        Assert.False(saved.Merged);
        Assert.All(TaskLines.Read(Text(note.Path)), line => Assert.False(line.Done));
    }

    [Fact]
    public async Task A_tick_and_a_note_half_typed_elsewhere_are_both_kept()
    {
        var note = await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Renew passport", "2026-12-14")}{Line("Book flights", "2026-12-17")}</ul>", "laptop", 0, None);
        var todos = await Todos();
        await _notes.ChangeAsync(todos[0].Id, new TodoChange(true, false, null, null, null), None);
        await _notes.ChangeAsync(todos[1].Id, new TodoChange(null, true, new DateOnly(2026, 12, 19), null, null), None);

        // The laptop knows nothing of it, has added a line above, and is rewording the second.
        string Typed(string second) => $"<h1>Trip to Lisbon</h1><p>Ana has the keys.</p><ul>{Line("Renew passport", "2026-12-14")}{Line(second, "2026-12-17")}</ul>";
        var saved = await Save(note.Path, Typed("Book flights to Lis"), note.Tag, number: 1);
        Assert.True(saved.Merged);
        var lines = TaskLines.Read(Text(note.Path));
        Assert.Equal([("Renew passport", true, new DateOnly(2026, 12, 14)), ("Book flights to Lis", false, new DateOnly(2026, 12, 19))],
            lines.Select(line => (line.Words, line.Done, line.Day!.Value)));
        Assert.Contains("Ana has the keys.", Text(note.Path));
        Assert.Contains("data-done=\"2026-12-16T17:42:05Z\"", Text(note.Path));

        // That answer is lost as well, so the next save starts from before the tick too.
        Assert.True((await Save(note.Path, Typed("Book flights to Lisbon"), note.Tag, number: 2)).Merged);
        Assert.True(TaskLines.Read(Text(note.Path))[0].Done);

        // One that has read the note since is saved as it is: unticked here is unticked.
        var now = await _library.ReadPageAsync(note.Path, None);
        Assert.False((await Save(note.Path, Typed("Book flights to Lisbon"), now.Tag, number: 3)).Merged);
        Assert.False(TaskLines.Read(Text(note.Path))[0].Done);
    }

    [Fact]
    public async Task Where_a_tick_and_the_typing_cannot_both_be_the_typing_wins_and_an_editor_that_cannot_tell_is_refused()
    {
        var note = await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Renew passport", "2026-12-14")}{Line("Pack", "2026-12-15")}</ul>", "laptop", 0, None);
        await _notes.ChangeAsync((await Todos())[0].Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal("stale", await Refused(() => Save(note.Path, "<h1>Trip</h1>", note.Tag, sitting: null)));

        // The line has been deleted in what was typed.
        var saved = await Save(note.Path, $"<h1>Trip</h1><ul>{Line("Pack", "2026-12-15")}</ul>", note.Tag, number: 1);
        Assert.False(saved.Merged);
        Assert.Equal(["Pack"], TaskLines.Read(Text(note.Path)).Select(line => line.Words));
    }

    [Fact]
    public async Task What_was_done_to_a_line_is_never_done_to_another_that_took_its_place()
    {
        var list = await _notes.CreateListAsync("Groceries", None);
        async Task<(string Tag, IReadOnlyList<Todo> Todos)> Start()
        {
            var tag = (await _library.ReadPageAsync(list.Path, None)).Tag;
            var saved = await Save(list.Path, $"<ul>{Line("Limes")}{Line("Milk")}{Line("Rice")}</ul>", tag, sitting: Guid.NewGuid().ToString("N"));
            return (saved.Tag, await Todos());
        }
        // Milk is gone from what's typed and Eggs is new, so there are as many lines as before.
        var typed = $"<ul>{Line("Limes")}{Line("Rice")}{Line("Eggs")}</ul>";
        var reworded = $"<ul>{Line("Limes")}{Line("Oat mil")}{Line("Rice")}</ul>";
        async Task<string> After(string content, string from)
        {
            await Save(list.Path, content, from);
            return string.Join(", ", TaskLines.Read(Text(list.Path)).Select(line => line.Words + (line.Done ? " done" : "")));
        }

        var (tag, todos) = await Start();
        await _notes.ChangeAsync(todos[1].Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal("Limes, Rice, Eggs", await After(typed, tag));
        (tag, todos) = await Start();
        await _notes.RemoveAsync(todos[1].Id, None);
        Assert.Equal("Limes, Rice, Eggs", await After(typed, tag));
        (tag, todos) = await Start();
        await _notes.ChangeAsync(todos[1].Id, new TodoChange(null, false, null, "Soy milk", null), None);
        Assert.Equal("Limes, Rice, Eggs", await After(typed, tag));

        // Being reworded, it's still ticked; but what's being typed in it is never deleted or written over.
        (tag, todos) = await Start();
        await _notes.ChangeAsync(todos[1].Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal("Limes, Oat mil done, Rice", await After(reworded, tag));
        (tag, todos) = await Start();
        await _notes.RemoveAsync(todos[1].Id, None);
        Assert.Equal("Limes, Oat mil, Rice", await After(reworded, tag));
        (tag, todos) = await Start();
        await _notes.ChangeAsync(todos[1].Id, new TodoChange(null, false, null, "Soy milk", null), None);
        Assert.Equal("Limes, Oat mil, Rice", await After(reworded, tag));
    }

    [Fact]
    public async Task Deleting_a_duplicate_gives_the_survivors_new_ids_for_queued_changes()
    {
        var list = await _notes.CreateListAsync("Groceries", None);
        var tag = (await _library.ReadPageAsync(list.Path, None)).Tag;
        await Save(list.Path, $"<ul>{Line("Milk", "2026-12-18")}{Line("Eggs")}{Line("Milk", "2026-12-16")}{Line("Milk", "2026-12-17")}</ul>", tag);

        var before = await Todos();
        var removed = before.Single(todo => todo.Day == new DateOnly(2026, 12, 16));
        var first = before.Single(todo => todo.Day == new DateOnly(2026, 12, 18));
        var last = before.Single(todo => todo.Day == new DateOnly(2026, 12, 17));
        var remapped = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(await _notes.RemoveAsync(removed.Id, None));

        Assert.Equal(2, remapped.Count);
        Assert.DoesNotContain(removed.Id, remapped.Keys);
        Assert.DoesNotContain(before.Single(todo => todo.Text == "Eggs").Id, remapped.Keys);
        var ticked = await _notes.ChangeAsync(remapped[last.Id], new TodoChange(true, false, null, null, null), None);
        Assert.True(ticked.Done);
        Assert.Equal(last.Day, ticked.Day);
        Assert.False((await Todos()).Single(todo => todo.Id == remapped[first.Id]).Done);
    }

    [Fact]
    public async Task A_to_do_moved_to_another_list_takes_all_it_holds_but_the_lines_under_it()
    {
        var from = await _notes.CreateListAsync("House", None);
        var to = await _notes.CreateListAsync("Studio", None);
        var tag = (await _library.ReadPageAsync(from.Path, None)).Tag;
        await Save(from.Path, $"<ul><li data-checked=\"false\"><p>Order <strong>shelves</strong></p><p>The <a href=\"https://example.com/\">long</a> ones</p>"
            + $"<ul>{Line("Measure")}</ul><p>Not urgent</p></li></ul>", tag);
        var shelves = (await Todos()).Single(todo => todo.Text == "Order shelves");
        await _notes.ChangeAsync(shelves.Id, new TodoChange(null, false, null, null, to.Path), None);
        Assert.Contains("<li class=\"task\"><input type=\"checkbox\" disabled> <p>Order <strong>shelves</strong></p><p>The <a href=\"https://example.com/\" "
            + "rel=\"noopener noreferrer\">long</a> ones</p><p>Not urgent</p></li>", Text(to.Path));
        Assert.Equal("Measure", Assert.Single(TaskLines.Read(Text(from.Path))).Words);
        // Reworded as it goes, the rest of it goes too.
        var again = (await Todos()).Single(todo => todo.Text == "Order shelves");
        await _notes.ChangeAsync(again.Id, new TodoChange(null, false, null, "Buy shelves", from.Path), None);
        Assert.Contains("<p>Buy shelves</p><p>The ", Text(from.Path));
        Assert.DoesNotContain("shelves", Text(to.Path));
    }

    [Fact]
    public async Task A_to_do_asked_for_again_by_somebody_who_never_heard_is_added_once()
    {
        var list = await _notes.CreateListAsync("Groceries", None);
        Task<Todo> Rice(string? adding) => _notes.AddAsync("Rice", null, list.Path, None, adding);
        async Task<int> Rices() => (await Todos()).Count(todo => todo.Text == "Rice");

        // At the same moment too, which is what giving up on a slow one and trying again can be.
        var first = await Task.WhenAll(Rice("one"), Rice("one"));
        Assert.Equal(first[0], first[1]);
        Assert.Equal(1, await Rices());
        // Saying the same is another, and so is one that doesn't say what it's asked for as.
        await Rice("two");
        await Rice(null);
        await Rice(null);
        Assert.Equal(4, await Rices());

        // It isn't added again for having been taken out since, nor for its list having gone.
        await _notes.AddAsync("Salt", null, list.Path, None, "salt");
        await _notes.RemoveAsync((await Todos()).Single(todo => todo.Text == "Salt").Id, None);
        Assert.Equal("Salt", (await _notes.AddAsync("Salt", null, list.Path, None, "salt")).Text);
        Assert.DoesNotContain(await Todos(), todo => todo.Text == "Salt");
        await _notes.DeleteListAsync(list.Path, [], _ => { }, None);
        Assert.Equal(first[0], await Rice("one"));
        // One that couldn't be added isn't remembered as though it had been.
        Assert.Equal("not_found", await Refused(() => Rice("three")));
        Assert.Equal("not_found", await Refused(() => Rice("three")));
        Assert.Equal("invalid_path", await Refused(() => Rice(new string('x', 65))));
    }

    [Fact]
    public async Task Two_to_dos_added_at_once_before_there_is_a_list_are_both_in_it()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(number => _notes.AddAsync($"Job {number}", null, null, None)));
        Assert.Equal(8, (await Todos()).Count);
        Assert.Single((await _notes.TodosAsync(null, None)).Lists);
    }

    [Fact]
    public async Task Something_added_to_a_list_that_is_open_elsewhere_is_in_what_that_saves()
    {
        var list = await _notes.CreateListAsync("Groceries", None);
        var open = await _library.ReadPageAsync(list.Path, None);
        await _notes.AddAsync("Limes", null, list.Path, None);
        await _notes.AddAsync("Coffee", new DateOnly(2026, 12, 18), list.Path, None);
        await _notes.ChangeAsync((await Todos()).Single(todo => todo.Text == "Limes").Id, new TodoChange(true, false, null, null, null), None);

        Assert.True((await Save(list.Path, $"<ul>{Line("Oat milk")}</ul><p></p>", open.Tag)).Merged);
        Assert.Equal([("Oat milk", false), ("Limes", true), ("Coffee", false)], TaskLines.Read(Text(list.Path)).Select(line => (line.Words, line.Done)));
    }

    [Fact]
    public async Task A_copy_Syncthing_kept_is_listed_and_its_dated_lines_are_not_there_twice()
    {
        var note = await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Pack", "2026-12-15")}</ul>", null, 0, None);
        File.Copy(Local(note.Path), Local("Notes/Trip.sync-conflict-20261216-101500-ABCDEFG.html"));
        Assert.Equal([false, true], (await Notes()).Select(one => one.Conflict).Order());
        Assert.Equal("Notes/Trip.html", Assert.Single(await Todos()).Path);
    }

    [Fact]
    public async Task A_list_is_called_what_its_file_is_and_is_renamed_and_deleted_as_one()
    {
        var list = await _notes.CreateListAsync("Grocery", None);
        await _notes.AddAsync("Limes", null, list.Path, None);
        Assert.Equal("conflict", await Refused(() => _notes.CreateListAsync("Grocery", None)));
        Assert.Equal("invalid_path", await Refused(() => _notes.CreateListAsync("a/b", None)));
        Assert.Equal("invalid_path", await Refused(() => _notes.CreateListAsync(".hidden", None)));
        await _notes.CreateListAsync("House", None);
        Assert.Equal("conflict", await Refused(() => _notes.RenameListAsync(list.Path, "House", [], None)));
        var renamed = await _notes.RenameListAsync(list.Path, "Groceries", [], None);
        Assert.Equal("To-dos/Groceries.html", renamed.Path);
        // Renamed in My files, it's renamed here too.
        await _library.RenameAsync("To-dos/House.html", "Home.html", [], None);
        Assert.Equal(["Groceries", "Home"], (await _notes.TodosAsync(null, None)).Lists.Select(one => one.Name));

        await _notes.DeleteListAsync(renamed.Path, [], _ => { }, None);
        Assert.Empty(await Todos());
        Assert.Contains((await _library.BinAsync(None)).Entries, entry => entry.Path == "To-dos/Groceries.html");
    }

    /// <summary>Which is how the iPhone app tells which is which by then, for a tick made while the list was being renamed.</summary>
    [Fact]
    public async Task A_renamed_list_has_the_same_to_dos_in_the_same_order_by_other_ids_at_once()
    {
        var list = await _notes.CreateListAsync("House", None);
        foreach (var (words, day) in new (string, DateOnly?)[] { ("Milk", null), ("Eggs", new(2026, 12, 18)), ("Milk", new(2026, 12, 17)), ("Milk", null) })
            await _notes.AddAsync(words, day, list.Path, None);
        var before = await Todos();
        var renamed = await _notes.RenameListAsync(list.Path, "Aardvark", [], None);
        var after = await Todos();

        Assert.Equal(4, after.Count());
        Assert.Equal(before.Select(todo => (todo.Text, todo.Day)), after.Select(todo => (todo.Text, todo.Day)));
        Assert.Empty(before.Select(todo => todo.Id).Intersect(after.Select(todo => todo.Id)));
        // Each is the one its id says: the last of three that say the same.
        await _notes.ChangeAsync(after.Last().Id, new TodoChange(true, false, null, null, null), None);
        Assert.Equal([false, false, false, true], TaskLines.Read(Text(renamed.Path)).Select(line => line.Done));
    }

    [Fact]
    public async Task Done_is_the_last_done_first_a_page_at_a_time()
    {
        var list = await _notes.CreateListAsync("House", None);
        foreach (var number in Enumerable.Range(1, 5))
        {
            var todo = await _notes.AddAsync($"Job {number}", null, list.Path, None);
            _clock.Advance(TimeSpan.FromMinutes(1));
            await _notes.ChangeAsync(todo.Id, new TodoChange(true, false, null, null, null), None);
        }
        // One ticked by something that didn't say when.
        Write(list.Path, Text(list.Path).Replace("</ul>", "<li class=\"task\"><input type=\"checkbox\" disabled checked> <p>Long ago</p></li></ul>"));
        var seen = new List<string>();
        string? before = null;
        do
        {
            var page = await _notes.DoneAsync(before, 2, None);
            seen.AddRange(page.Todos.Select(todo => todo.Text));
            before = page.Next;
        }
        while (before is not null);
        Assert.Equal(["Job 5", "Job 4", "Job 3", "Job 2", "Job 1", "Long ago"], seen);
    }

    // ───────────────────────────── What a page can hold ─────────────────────────────

    [Fact]
    public void A_day_and_when_it_was_done_are_kept_only_where_they_mean_something_and_only_as_what_they_are()
    {
        Assert.Equal("<ul><li class=\"task\" data-day=\"2026-12-18\" data-done=\"2026-12-16T17:42:05Z\"><input type=\"checkbox\" disabled checked> <p>a</p></li>"
            + "<li class=\"task\" data-day=\"2026-12-18\"><input type=\"checkbox\" disabled> <p>b</p></li><li><p>c</p></li></ul>",
            PageMarkup.Render("<ul><li data-checked=\"true\" data-day=\"2026-12-18\" data-done=\"2026-12-16T17:42:05.123Z\"><p>a</p></li>"
                + "<li data-checked=\"false\" data-day=\"2026-12-18\" data-done=\"2026-12-16T17:42:05Z\"><p>b</p></li>"
                + "<li data-day=\"2026-12-18\"><p>c</p></li></ul>"));
        foreach (var day in new[] { "2026-13-01", "2026-02-30", "tomorrow", "", "2026-12-18\" onclick=\"x", "18/12/2026" })
            Assert.Throws<LibraryException>(() => PageMarkup.Render($"<ul><li data-checked=\"false\" data-day=\"{day.Replace("\"", "&quot;")}\"><p>a</p></li></ul>"));
        Assert.Throws<LibraryException>(() => PageMarkup.Render("<ul><li data-checked=\"true\" data-done=\"now\"><p>a</p></li></ul>"));
    }

    // ───────────────────────────── Pictures ─────────────────────────────

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0];

    private Task<NotePicture> AddPicture(string path, string? name, byte[]? bytes = null) =>
        _notes.AddPictureAsync(path, name, new MemoryStream(bytes ?? (name?.EndsWith(".png", StringComparison.Ordinal) == true ? Png : Jpeg)), null, None);

    [Fact]
    public async Task A_picture_is_kept_beside_its_note_as_what_it_really_is()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        Assert.Equal("Notes/Lisbon in March files/tram.jpg", (await AddPicture(note.Path, "tram.jpg")).Path);
        Assert.Equal("Notes/Lisbon in March files/tram 2.jpg", (await AddPicture(note.Path, "tram.jpg")).Path);
        // Its ending is what it is, whatever it was called, and a name is only ever a name.
        Assert.Equal("Notes/Lisbon in March files/image.png", (await AddPicture(note.Path, "image.jpg", Png)).Path);
        Assert.Equal("Notes/Lisbon in March files/Picture.jpg", (await AddPicture(note.Path, null)).Path);
        Assert.Equal("Notes/Lisbon in March files/passwd.jpg", (await AddPicture(note.Path, "../../etc/passwd")).Path);
        Assert.Equal("Notes/Lisbon in March files/IMG_1.heic",
            (await AddPicture(note.Path, "IMG_1.HEIC", [0, 0, 0, 24, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8])).Path);

        foreach (var other in new[] { "<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "<html><script>x()</script></html>", "" })
            Assert.Equal("unreadable", await Refused(() => AddPicture(note.Path, "cat.jpg", Encoding.UTF8.GetBytes(other))));
        Assert.Equal("too_large", await Refused(() => _notes.AddPictureAsync(note.Path, "big.jpg", new MemoryStream(Jpeg), LibraryService.LargestPicture + 1, None)));
        Assert.Equal("too_large", await Refused(() => _notes.AddPictureAsync(note.Path, "big.jpg", new Endless(), null, None)));
        // Only part of it came.
        Assert.Equal("unavailable", await Refused(() => _notes.AddPictureAsync(note.Path, "cut.jpg", new MemoryStream(Jpeg), 100, None)));
        Assert.Equal(6, Directory.GetFiles(Local("Notes/Lisbon in March files")).Length);
        Assert.Empty(Directory.GetFileSystemEntries(Local(".homebase/uploads")));
    }

    private Task<NoteFile> Attach(string path, string? name, byte[]? bytes = null, Guid? id = null) =>
        _notes.AttachFileAsync(path, name, new MemoryStream(bytes ?? "%PDF-1.7"u8.ToArray()), null, None, id);

    [Fact]
    public async Task A_file_of_any_kind_but_a_web_page_is_kept_beside_its_note_under_its_own_name()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        Assert.Equal(new NoteFile("Notes/Lisbon in March files/Boarding passes.pdf", "Lisbon%20in%20March%20files/Boarding%20passes.pdf", 8),
            await Attach(note.Path, "Boarding passes.pdf"));
        Assert.Equal("Notes/Lisbon in March files/Boarding passes 2.pdf", (await Attach(note.Path, "Boarding passes.pdf")).Path);
        // A name is only ever a name, one every computer it syncs to can have.
        Assert.Equal("Notes/Lisbon in March files/passwd", (await Attach(note.Path, "../../etc/passwd")).Path);
        Assert.Equal("Notes/Lisbon in March files/a b.tar.gz", (await Attach(note.Path, "a:b.tar.gz")).Path);
        Assert.Equal("Notes/Lisbon in March files/env", (await Attach(note.Path, ".env")).Path);
        Assert.Equal("Notes/Lisbon in March files/File", (await Attach(note.Path, null)).Path);
        // What can carry scripts is a file like any other: nothing here ever shows it as a page.
        Assert.Equal("Notes/Lisbon in March files/logo.svg", (await Attach(note.Path, "logo.svg", "<svg/>"u8.ToArray())).Path);
        var endless = await Attach(note.Path, new string('é', 300) + ".pdf");
        Assert.EndsWith(".pdf", endless.Path);
        Assert.InRange(Encoding.UTF8.GetByteCount(Path.GetFileName(endless.Path)), 100, 255);

        foreach (var page in new[] { "Report.html", "Report.HTM", "a.b.html" })
            Assert.Equal("unreadable", await Refused(() => Attach(note.Path, page)));
        Assert.Equal("too_large", await Refused(() => _notes.AttachFileAsync(note.Path, "big.zip", new MemoryStream(), LibraryService.LargestAttached + 1, None)));
        Assert.Equal("not_found", await Refused(() => Attach("Notes/Gone.html", "a.pdf")));
        Assert.Empty(Directory.GetFileSystemEntries(Local(".homebase/uploads")));
    }

    [Fact]
    public async Task A_file_sent_again_is_the_one_that_is_there()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        var id = Guid.NewGuid();
        var first = await Attach(note.Path, "a.pdf", id: id);
        Assert.Equal(first, await _notes.AttachFileAsync(note.Path, "a.pdf", new Endless(), null, None, id));
        Assert.Single(Directory.GetFiles(Local("Notes/Lisbon in March files")));
    }

    [Fact]
    public async Task What_is_attached_goes_wherever_the_note_does_and_the_note_still_finds_it()
    {
        var note = await _notes.CreateAsync(null, "<h1>Trip</h1>", null, 0, None);
        var file = await Attach(note.Path, "Boarding passes.pdf");
        var gone = await Attach(note.Path, "gone.pdf");
        var saved = await _library.SavePageAsync(note.Path,
            $"<h1>Lisbon &amp; Porto</h1><p>Print <a href=\"{file.Src}\">Boarding passes.pdf</a> and <a href=\"{gone.Src}\">gone.pdf</a>, " +
            $"<a href=\"{file.Src}\">again</a>. <a href=\"../secret.pdf\">No</a> <a href=\"https://example.com/x%20files/y.pdf\">no</a></p>", note.Tag, null, 1, None);
        File.Delete(Local(gone.Path));
        var html = await File.ReadAllTextAsync(Local(note.Path));
        Assert.Equal([new AttachedFile("Trip%20files/Boarding%20passes.pdf", 8)], _library.AttachedTo(note.Path, html));

        var named = await _notes.NameAsync(note.Path, [], None);
        Assert.Equal("Notes/Lisbon & Porto.html", named.Path);
        Assert.Equal([new AttachedFile("Lisbon%20%26%20Porto%20files/Boarding%20passes.pdf", 8)],
            _library.AttachedTo(named.Path, await File.ReadAllTextAsync(Local(named.Path))));
        Assert.True(File.Exists(Local("Notes/Lisbon & Porto files/Boarding passes.pdf")));
        // Nor is it ever listed as a note.
        Assert.Equal(["Lisbon & Porto"], (await _notes.NotesAsync(null, null, null, 10, None)).Notes.Select(one => one.Title));
    }

    [Fact]
    public async Task Nothing_is_told_of_files_in_a_notebook_that_only_has_the_name_a_notes_folder_would()
    {
        var note = await _notes.CreateAsync(null, "<h1>Tax</h1>", null, 0, None);
        var other = await _notes.CreateAsync(null, "<h1>Return</h1>", null, 0, None);
        const string html = "<p><a href=\"Tax%20files/return.pdf\">return.pdf</a></p>";
        Directory.CreateDirectory(Local("Notes/Tax files"));
        await File.WriteAllTextAsync(Local("Notes/Tax files/return.pdf"), "%PDF");
        Assert.Single(_library.AttachedTo(note.Path, html));
        File.Move(Local(other.Path), Local("Notes/Tax files/Return.html"));
        Assert.Empty(_library.AttachedTo(note.Path, html));
    }

    [Fact]
    public async Task A_picture_retry_returns_its_existing_placement_without_reading_the_body()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        var id = Guid.NewGuid();
        Task<NotePicture> Add(byte[] bytes) =>
            _notes.AddPictureAsync(note.Path, "tram.jpg", new MemoryStream(bytes), bytes.LongLength, None, id);

        var duplicates = await Task.WhenAll(Add(Jpeg), Add(Jpeg));
        Assert.Equal(duplicates[0], duplicates[1]);
        Assert.Equal(duplicates[0], await Add([]));
        Assert.Equal("Notes/Lisbon in March files/tram.jpg", duplicates[0].Path);
        Assert.Equal(Local(duplicates[0].Path), Assert.Single(Directory.GetFiles(Local("Notes/Lisbon in March files"))));
        Assert.Equal(Jpeg, File.ReadAllBytes(Local(duplicates[0].Path)));

        // Another called the same is another, and the same id for another note is that note's.
        var another = await _notes.AddPictureAsync(note.Path, "tram.jpg", new MemoryStream(Jpeg), Jpeg.Length, None, Guid.NewGuid());
        Assert.Equal("Notes/Lisbon in March files/tram 2.jpg", another.Path);
        var other = await _notes.CreateAsync(null, "<h1>Porto</h1>", null, 0, None);
        Assert.Equal("Notes/Porto files/tram.jpg",
            (await _notes.AddPictureAsync(other.Path, "tram.jpg", new MemoryStream(Jpeg), Jpeg.Length, None, id)).Path);
        // One that's been deleted since is added again.
        File.Delete(Local(duplicates[0].Path));
        Assert.Equal(duplicates[0], await Add(Jpeg));
        Assert.Equal(2, Directory.GetFiles(Local("Notes/Lisbon in March files")).Length);
    }

    [Fact]
    public async Task A_picture_that_cannot_be_kept_leaves_no_folder_behind()
    {
        var note = await _notes.CreateAsync(null, Trip, null, 0, None);
        Assert.Equal("unreadable", await Refused(() => AddPicture(note.Path, "x.jpg", [1, 2, 3])));
        Assert.False(Directory.Exists(Local("Notes/Lisbon in March files")));
        Write("Notes/Web.html", "<html><body><p>From the web</p></body></html>");
        Assert.Equal("forbidden", await Refused(() => AddPicture("Notes/Web.html", "a.jpg")));
        Assert.False(Directory.Exists(Local("Notes/Web files")));
        File.WriteAllText(Local("Notes/Lisbon in March files"), "in the way");
        Assert.Equal("conflict", await Refused(() => AddPicture(note.Path, "a.jpg")));
    }

    /// <summary>A clock that goes on only when it's told to.</summary>
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    /// <summary>A picture that never stops arriving.</summary>
    private sealed class Endless : Stream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill(0xFF);
            return ValueTask.FromResult(buffer.Length);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
