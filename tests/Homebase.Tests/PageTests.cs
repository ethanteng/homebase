using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Pages;
using Homebase.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// Pages: the notes and pages Uncloud brings in from Evernote and Notion, opened in the app and
/// changed there. What matters is that a page is only ever handed to the app as text — never served
/// as a page that could run on Uncloud's address, whatever it holds or claims to be; that only what
/// the editor makes is ever saved, with nothing that can run; that a save never loses anything — not
/// a change made elsewhere since, not the version before it, not the page's place, its links or what
/// a later import does; and that a shared page shows its own pictures and nothing else.
/// </summary>
public sealed class PageTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly LibraryService _library;
    private readonly ImportLog _log = new();
    private readonly ImportService _imports;

    private const string NotesId = "1580080aa5a38194a9c0e77779ee82d5";
    private const string TripId = "15f0080aa5a380c6b16cfed449a03a8b";

    public PageTests()
    {
        _root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName);
        _library = new LibraryService(_root, new MetadataIndex());
        _library.Initialize();
        _imports = new ImportService(_library, _log, NullLogger<ImportService>.Instance);
    }

    public void Dispose()
    {
        _library.Dispose();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Local(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Local(relative))!);
        File.WriteAllText(Local(relative), text);
    }

    /// <summary>A note as Uncloud makes one from an Evernote export, with a ticked to-do and a tag.</summary>
    private static string Note() => EvernotePage.Render(
        new EnexNote("Soup", new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.Zero), null, ["food"], null, null,
            "<en-note><div><en-todo checked=\"true\"/>Buy leeks</div><div>Simmer</div></en-note>", [], []),
        "Recipes", "Recipes.enex", []);

    /// <summary>A page as Notion's HTML export writes one.</summary>
    private static string NotionPage(string title, string body) =>
        $"<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"/><title>{title}</title>"
        + $"<style>h1 {{ color: red; }}</style></head><body><article class=\"page sans\"><header><h1 class=\"page-title\">{title}</h1></header>"
        + $"<div class=\"page-body\">{body}</div></article></body></html>";

    private static byte[] ZipOf(params (string Path, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, text) in entries)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        return memory.ToArray();
    }

    private const string Edit = "<h1>Leek soup</h1><ul><li data-checked=\"true\"><p>Buy leeks</p></li>"
        + "<li data-checked=\"false\"><p>Buy bread</p></li></ul><p>Simmer, then <a href=\"Soup%20files/recipe.pdf\">see the recipe</a>.</p>";

    [Fact]
    public void What_a_page_says_it_is_decides_only_whether_it_can_be_changed()
    {
        Assert.Equal(PageKind.Evernote, PageSource.KindOf(Note()));
        Assert.Equal(PageKind.Uncloud, PageSource.KindOf(PageDocument.Write("<p>Hi</p>", "", "Hi.html", DateTimeOffset.UtcNow)));
        // Notion's pages say nothing about themselves; Uncloud's policy, added as they arrive, is what marks them.
        Assert.Equal(PageKind.Notion, PageSource.KindOf(
            $"<html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"></head><body></body></html>"));
        // An album is rewritten by the next export, so it's never one somebody changes.
        Assert.Equal(PageKind.Album, PageSource.KindOf(
            "<html><head><meta name=\"generator\" content=\"Uncloud, from an export of Google Photos\"></head></html>"));
        Assert.Equal(PageKind.Other, PageSource.KindOf("<html><head><title>Saved from the web</title></head><body><script>x()</script></body></html>"));
        // Uncloud's policy under somebody else's name is somebody else's page.
        Assert.Equal(PageKind.Other, PageSource.KindOf(
            $"<head><meta name=\"generator\" content=\"Word\"><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"></head>"));

        var other = PageSource.Read(Encoding.UTF8.GetBytes("<p>hello</p>"));
        Assert.False(other.Editable);
        Assert.Equal("<p>hello</p>", other.Html);
        Assert.True(PageSource.Read(Encoding.UTF8.GetBytes(Note())).Editable);
    }

    [Fact]
    public async Task Saving_replaces_the_page_where_it_is_and_keeps_the_version_before_in_the_bin()
    {
        var note = Note();
        Write("Evernote/Recipes/Soup.html", note);
        var opened = await _library.ReadPageAsync("Evernote/Recipes/Soup.html", CancellationToken.None);
        Assert.Equal(PageKind.Evernote, opened.Kind);

        var tag = await _library.SavePageAsync("Evernote/Recipes/Soup.html", Edit, opened.Tag, CancellationToken.None);
        var saved = File.ReadAllText(Local("Evernote/Recipes/Soup.html"));
        Assert.Equal(PageSource.Tag(File.ReadAllBytes(Local("Evernote/Recipes/Soup.html"))), tag);
        Assert.Contains($"<meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\">", saved);
        Assert.Contains("<meta name=\"generator\" content=\"Uncloud\">", saved);
        // When it was made and how it was tagged stay with it.
        Assert.Contains("<meta name=\"created\" content=\"2021-03-04T05:06:07Z\">", saved);
        Assert.Contains("<meta name=\"keywords\" content=\"food\">", saved);
        Assert.Contains("<title>Leek soup</title>", saved);
        Assert.Contains("<li class=\"task\"><input type=\"checkbox\" disabled checked> <p>Buy leeks</p></li>", saved);
        Assert.Contains("<li class=\"task\"><input type=\"checkbox\" disabled> <p>Buy bread</p></li>", saved);
        Assert.Contains("<a href=\"Soup%20files/recipe.pdf\">see the recipe</a>", saved);
        Assert.Equal(PageKind.Uncloud, (await _library.ReadPageAsync("Evernote/Recipes/Soup.html", CancellationToken.None)).Kind);

        var bin = await _library.BinAsync(CancellationToken.None);
        var before = Assert.Single(bin.Entries);
        Assert.Equal("Evernote/Recipes/Soup.html", before.Path);
        var restored = await _library.RestoreAsync([before.Id], CancellationToken.None);
        // It comes back beside the page, which keeps its place.
        Assert.Equal("Evernote/Recipes/Soup 2.html", Assert.Single(restored).To);
        Assert.Equal(note, File.ReadAllText(Local("Evernote/Recipes/Soup 2.html")));

        // Saved again soon after: the bin already has a version from before this sitting.
        Write("Evernote/Recipes/Bread.html", note);
        var bread = await _library.ReadPageAsync("Evernote/Recipes/Bread.html", CancellationToken.None);
        var first = await _library.SavePageAsync("Evernote/Recipes/Bread.html", "<p>One</p>", bread.Tag, CancellationToken.None);
        await _library.SavePageAsync("Evernote/Recipes/Bread.html", "<p>Two</p>", first, CancellationToken.None);
        Assert.Single((await _library.BinAsync(CancellationToken.None)).Entries, entry => entry.Path == "Evernote/Recipes/Bread.html");
        Assert.Contains("<p>Two</p>", File.ReadAllText(Local("Evernote/Recipes/Bread.html")));
    }

    [Fact]
    public async Task A_page_changed_since_it_was_opened_is_left_as_it_is()
    {
        Write("Soup.html", Note());
        var opened = await _library.ReadPageAsync("Soup.html", CancellationToken.None);
        // A laptop it syncs with sent a newer one meanwhile.
        var newer = Note().Replace("Simmer", "Simmer for an hour");
        Write("Soup.html", newer);

        var stale = await Assert.ThrowsAsync<LibraryException>(() =>
            _library.SavePageAsync("Soup.html", Edit, opened.Tag, CancellationToken.None));
        Assert.Equal("stale", stale.Code);
        var unsaid = await Assert.ThrowsAsync<LibraryException>(() =>
            _library.SavePageAsync("Soup.html", Edit, null, CancellationToken.None));
        Assert.Equal("stale", unsaid.Code);
        Assert.Equal(newer, File.ReadAllText(Local("Soup.html")));
        Assert.Empty((await _library.BinAsync(CancellationToken.None)).Entries);

        // What was typed can still be kept, as a page of its own beside the newer one.
        Assert.Equal("Soup copy.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None));
        Assert.Contains("<title>Leek soup</title>", File.ReadAllText(Local("Soup copy.html")));
        Assert.Equal("Soup copy 2.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None));

        // An editor that never heard its copy was kept asks again, and is told where it is, even once the page has gone.
        Assert.Equal("Soup copy 3.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None, "laptop"));
        Assert.Equal("Soup copy 3.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None, "laptop"));
        // Another editor, or something else to keep, is another copy; and so is one whose copy has been deleted.
        Assert.Equal("Soup copy 4.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None, "phone"));
        Assert.Equal("Soup copy 5.html", await _library.SavePageCopyAsync("Soup.html", "<p>More</p>", CancellationToken.None, "laptop"));
        File.Delete(Path.Combine(_root, "Soup copy 3.html"));
        Assert.Equal("Soup copy 3.html", await _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None, "laptop"));
        Assert.Equal(newer, File.ReadAllText(Local("Soup.html")));
    }

    [Fact]
    public async Task A_copy_retry_is_for_the_same_source_and_edit_link()
    {
        Write("Recipes/Soup.html", Note());
        Write("Trips/Soup.html", Note());

        Assert.Equal("Recipes/Soup copy.html",
            await _library.SavePageCopyAsync("Recipes/Soup.html", Edit, CancellationToken.None, "laptop", "link1"));
        Assert.Equal("Trips/Soup copy.html",
            await _library.SavePageCopyAsync("Trips/Soup.html", Edit, CancellationToken.None, "laptop", "link1"));
        Assert.Equal("Recipes/Soup copy 2.html",
            await _library.SavePageCopyAsync("Recipes/Soup.html", Edit, CancellationToken.None, "laptop", "link2"));
        Assert.Equal("Recipes/Soup copy 3.html",
            await _library.SavePageCopyAsync("Recipes/Soup.html", Edit, CancellationToken.None, "laptop"));
        File.Delete(Local("Recipes/Soup.html"));
        Assert.Equal("Recipes/Soup copy.html",
            await _library.SavePageCopyAsync("Recipes//Soup.html", Edit, CancellationToken.None, "laptop", "link1"));
    }

    [Fact]
    public async Task Notes_and_pages_brought_in_before_now_open_and_can_be_changed_as_they_are()
    {
        // The head of every note Uncloud has written from an Evernote export, since its first.
        Write("Evernote/Groceries/Shopping.html",
            "<!doctype html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n"
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'\">\n"
            + "<meta name=\"referrer\" content=\"no-referrer\">\n<meta name=\"generator\" content=\"Uncloud, from an Evernote export\">\n"
            + "<meta name=\"created\" content=\"2019-01-02T03:04:05Z\">\n<title>Shopping</title>\n<style>body{margin:0}</style>\n</head>\n"
            + "<body>\n<article class=\"page\">\n<header>\n<h1>Shopping</h1>\n<p class=\"about\">Groceries · Created 2 January 2019</p>\n</header>\n"
            + "<main>\n<div><input type=\"checkbox\" disabled checked> Milk</div>\n</main>\n</article>\n</body>\n</html>\n");
        // A page from Notion's HTML export, as Uncloud adds its policy to it on the way in.
        Write("Notion/Trip.html",
            "<html><head>\n<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'\">\n"
            + "<meta name=\"referrer\" content=\"no-referrer\">\n<meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"/><title>Trip</title>"
            + "<script src=\"https://cdnjs.cloudflare.com/ajax/libs/prism/1.29.0/prism.min.js\"></script></head>"
            + "<body><article class=\"page sans\"><header><h1 class=\"page-title\">Trip</h1></header><div class=\"page-body\"><p>Pack</p></div></article></body></html>");

        var shopping = await _library.ReadPageAsync("Evernote/Groceries/Shopping.html", CancellationToken.None);
        var trip = await _library.ReadPageAsync("Notion/Trip.html", CancellationToken.None);
        Assert.Equal((PageKind.Evernote, true), (shopping.Kind, shopping.Editable));
        Assert.Equal((PageKind.Notion, true), (trip.Kind, trip.Editable));

        await _library.SavePageAsync("Evernote/Groceries/Shopping.html", "<h1>Shopping</h1><ul><li data-checked=\"true\"><p>Milk</p></li></ul>",
            shopping.Tag, CancellationToken.None);
        await _library.SavePageAsync("Notion/Trip.html", "<h1>Trip</h1><p>Pack light</p>", trip.Tag, CancellationToken.None);
        Assert.Contains("<meta name=\"created\" content=\"2019-01-02T03:04:05Z\">", File.ReadAllText(Local("Evernote/Groceries/Shopping.html")));
        Assert.DoesNotContain("<script", File.ReadAllText(Local("Notion/Trip.html")));
        Assert.Equal(2, (await _library.BinAsync(CancellationToken.None)).Entries.Count);
    }

    [Fact]
    public async Task A_drive_gone_while_a_page_is_open_lets_saving_go_ahead_once_it_is_back()
    {
        Write("Soup.html", Note());
        var opened = await _library.ReadPageAsync("Soup.html", CancellationToken.None);
        var away = _root + "-away";
        Directory.Move(_root, away);
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() =>
            _library.SavePageAsync("Soup.html", Edit, opened.Tag, CancellationToken.None))).Code);
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() =>
            _library.SavePageCopyAsync("Soup.html", Edit, CancellationToken.None))).Code);
        Directory.Move(away, _root);

        // Neither held on to its turn, so this goes ahead rather than waiting for ever.
        await _library.SavePageAsync("Soup.html", Edit, opened.Tag, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("<title>Leek soup</title>", File.ReadAllText(Local("Soup.html")));
    }

    [Fact]
    public async Task Only_pages_Uncloud_brought_in_or_saved_can_be_changed()
    {
        Write("Saved from the web.html", "<html><head><title>A recipe</title></head><body><p>Soup</p></body></html>");
        Write("Photos/2021.html", "<html><head><meta name=\"generator\" content=\"Uncloud, from an export of Google Photos\"></head><body></body></html>");
        Write("notes.txt", "hello");
        foreach (var path in new[] { "Saved from the web.html", "Photos/2021.html" })
        {
            var page = await _library.ReadPageAsync(path, CancellationToken.None);
            Assert.False(page.Editable);
            var refused = await Assert.ThrowsAsync<LibraryException>(() =>
                _library.SavePageAsync(path, "<p>Changed</p>", page.Tag, CancellationToken.None));
            Assert.Equal("forbidden", refused.Code);
        }
        var text = await Assert.ThrowsAsync<LibraryException>(() => _library.ReadPageAsync("notes.txt", CancellationToken.None));
        Assert.Equal("unreadable", text.Code);
        Assert.Equal("hello", File.ReadAllText(Local("notes.txt")));
    }

    [Fact]
    public void Only_what_the_editor_makes_is_saved_and_nothing_in_it_can_run()
    {
        var body = PageMarkup.Render(
            "<p onclick=\"steal()\" style=\"color:red\" class=\"button primary\" id=\"root\">Hello "
            + "<a href=\"javascript:steal()\">one</a> <a href=\"java&#10;script:steal()\">two</a> "
            + "<a href=\"//elsewhere.example/x\">three</a> <a href=\"/api/files/download?path=x\">four</a> "
            + "<a href=\"https://example.com/a?b=1&amp;c=2\">five</a> <a href=\"Other%20page.html#top\">six</a>"
            + "<img src=\"data:image/svg+xml;base64,PHN2Zz4=\" alt=\"bad\"/><img src=\"data:image/png;base64,iVBORw0=\" alt=\"dot\"/>"
            + "<img src=\"https://example.com/cat.jpg\"/><img src=\"Hello files/cat.jpg\" alt=\"&quot;cat&quot;\"/></p>"
            + "<ol start=\"3\"><li><p>Three</p></li></ol><table><tbody><tr><th colspan=\"2\">Wide</th></tr></tbody></table>"
            + "<pre><code>if (a &lt; b) {}</code></pre>");
        Assert.Equal(
            "<p>Hello one two three four <a href=\"https://example.com/a?b=1&amp;c=2\" rel=\"noopener noreferrer\">five</a> "
            + "<a href=\"Other%20page.html#top\">six</a><img src=\"data:image/png;base64,iVBORw0=\" alt=\"dot\">"
            + "<img src=\"https://example.com/cat.jpg\"><img src=\"Hello files/cat.jpg\" alt=\"&quot;cat&quot;\"></p>"
            + "<ol start=\"3\"><li><p>Three</p></li></ol><table><tbody><tr><th colspan=\"2\">Wide</th></tr></tbody></table>"
            + "<pre><code>if (a &lt; b) {}</code></pre>",
            body);

        // Anything the editor never makes isn't saved at all, rather than saved without it.
        foreach (var made in new[] { "<p>Hi</p><script>steal()</script>", "<style>p{}</style>", "<iframe src=\"x\"></iframe>",
                     "<li data-checked=\"maybe\">x</li>", "<p>unclosed", "<!DOCTYPE p [<!ENTITY a \"b\">]><p>&a;</p>" })
            Assert.Throws<LibraryException>(() => PageMarkup.Render(made));
    }

    [Theory]
    [InlineData("<th data-colwidth=\"120\">", "<th data-colwidth=\"120\" width=\"120\">")]
    [InlineData("<th colspan=\"2\" data-colwidth=\"120,80\">", "<th colspan=\"2\" data-colwidth=\"120,80\" width=\"200\">")]
    // One for each column it's over, each a width a column can have. Anything else isn't said at all.
    [InlineData("<th data-colwidth=\"120,80\">", "<th>")]
    [InlineData("<th colspan=\"2\" data-colwidth=\"120\">", "<th colspan=\"2\">")]
    [InlineData("<th data-colwidth=\"0\">", "<th>")]
    [InlineData("<th data-colwidth=\"2001\">", "<th>")]
    [InlineData("<th data-colwidth=\"-5\">", "<th>")]
    [InlineData("<th data-colwidth=\"\">", "<th>")]
    [InlineData("<th data-colwidth=\"1&quot; onclick=&quot;steal()\">", "<th>")]
    [InlineData("<th width=\"50\">", "<th>")]
    public void How_wide_a_tables_columns_have_been_made_is_kept(string sent, string saved) =>
        Assert.Equal($"<table><tbody><tr>{saved}Cost</th></tr></tbody></table>",
            PageMarkup.Render($"<table><tbody><tr>{sent}Cost</th></tr></tbody></table>"));

    [Fact]
    public async Task A_page_too_long_or_not_in_UTF_8_is_only_downloaded()
    {
        Write("Long.html", new string('a', (int)PageSource.Largest + 1));
        File.WriteAllBytes(Local("Latin.html"), [0x3C, 0x70, 0x3E, 0xE9, 0x3C, 0x2F, 0x70, 0x3E]);
        Assert.Equal("too_large", (await Assert.ThrowsAsync<LibraryException>(() => _library.ReadPageAsync("Long.html", CancellationToken.None))).Code);
        Assert.Equal("unreadable", (await Assert.ThrowsAsync<LibraryException>(() => _library.ReadPageAsync("Latin.html", CancellationToken.None))).Code);
    }

    [Fact]
    public async Task A_page_changed_here_stays_as_it_is_when_a_newer_export_is_added()
    {
        var folder = Directory.CreateDirectory(Local(NotionExport.Folder)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Export-1.zip"), ZipOf(($"Notes {NotesId}.html", NotionPage("Notes", "<p>Old</p>"))));
        await _imports.ImportAsync(new ExportSource(_root, _log, new NotionExport()), "/", CancellationToken.None);
        var opened = await _library.ReadPageAsync("Notion/Notes.html", CancellationToken.None);
        Assert.Equal(PageKind.Notion, opened.Kind);
        await _library.SavePageAsync("Notion/Notes.html", "<h1>Notes</h1><p>Changed here</p>", opened.Tag, CancellationToken.None);

        File.WriteAllBytes(Path.Combine(folder, "Export-2.zip"), ZipOf(
            ($"Notes {NotesId}.html", NotionPage("Notes", "<p>Changed in Notion</p>")),
            ($"Trip {TripId}.html", NotionPage("Trip", ""))));
        var again = await _imports.ImportAsync(new ExportSource(_root, _log, new NotionExport()), "/", CancellationToken.None);

        Assert.Equal(["Notion/Trip.html"], again.Imported.Select(item => item.LocalPath));
        Assert.Contains("<p>Changed here</p>", File.ReadAllText(Local("Notion/Notes.html")));
    }

    [Fact]
    public void A_link_in_a_page_reaches_only_what_is_beside_it()
    {
        Assert.Equal("Notion/Home/Notes.html", PageSource.Resolve("Notion/Home.html", "Home/Notes.html"));
        Assert.Equal("Evernote/Recipes/Soup files/a b.png", PageSource.Resolve("Evernote/Recipes/Soup.html", "Soup%20files/a%20b.png"));
        // Decoded once, as a browser would: Notion writes some names encoded twice.
        Assert.Equal("Notion/a%20b.png", PageSource.Resolve("Notion/Home.html", "a%2520b.png"));
        Assert.Equal("Notion/Trip.html", PageSource.Resolve("Notion/Home/Notes.html", "../Trip.html#top"));
        foreach (var nowhere in new[] { "../../x.png", "/etc/passwd", "https://example.com/x", "javascript:x", "a\\b.png",
                     ".homebase/index.db", "x/%2e%2e%2f..%2f..%2fy", "#top", "", "a%2Fb", "mailto:me@example.com" })
            Assert.Null(PageSource.Resolve("Notion/Home.html", nowhere));
        Assert.Equal(["Notion/Notes 2", "Notion/Notes 2 files"], PageSource.Companions("Notion/Notes 2.html"));
    }

    // Through the app itself.

    private async Task<(TestHost App, HttpClient Owner, string Root)> StartAsync()
    {
        var app = new TestHost(Path.Combine(_temporary, "Config"));
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        return (app, owner, await TestHost.UserRootAsync(owner));
    }

    private static void WriteIn(string root, string relative, string text)
    {
        var full = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static HttpRequestMessage Save(string path, string content, string? tag, bool supportsColumnWidths = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/files/page?path={Uri.EscapeDataString(path)}")
        {
            Content = JsonContent.Create(new { content, supportsColumnWidths })
        };
        if (tag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(tag));
        return request;
    }

    [Fact]
    public async Task A_page_reaches_the_app_as_text_and_is_never_served_as_a_page()
    {
        var (app, owner, root) = await StartAsync();
        using var _ = app;
        WriteIn(root, "Evernote/Soup.html", Note());

        var listing = await owner.GetFromJsonAsync<JsonElement>("/api/files?path=Evernote");
        Assert.Equal("page", listing.GetProperty("entries")[0].GetProperty("preview").GetString());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await owner.GetAsync("/api/files/file?path=Evernote/Soup.html")).StatusCode);

        var page = await owner.GetAsync("/api/files/page?path=Evernote/Soup.html");
        page.EnsureSuccessStatusCode();
        Assert.Equal("application/json", page.Content.Headers.ContentType?.MediaType);
        var tag = page.Headers.ETag!.ToString();
        var body = await page.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Note(), body.GetProperty("html").GetString());
        Assert.Equal("evernote", body.GetProperty("kind").GetString());
        Assert.True(body.GetProperty("editable").GetBoolean());

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await owner.SendAsync(Save("Evernote/Soup.html", Edit, null))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed,
            (await owner.SendAsync(Save("Evernote/Soup.html", Edit, "\"0000\""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.SendAsync(Save("Evernote/Soup.html", "<script>steal()</script>", tag))).StatusCode);
        Assert.Equal(Note(), File.ReadAllText(Path.Combine(root, "Evernote/Soup.html")));

        var saved = await owner.SendAsync(Save("Evernote/Soup.html", Edit, tag));
        saved.EnsureSuccessStatusCode();
        var newTag = saved.Headers.ETag!.ToString();
        Assert.Equal(newTag, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("etag").GetString());
        Assert.Equal(newTag, (await owner.GetAsync("/api/files/page?path=Evernote/Soup.html")).Headers.ETag!.ToString());
        Assert.Contains("<title>Leek soup</title>", File.ReadAllText(Path.Combine(root, "Evernote/Soup.html")));

        // Somebody else's account has its own folder: the same path there is nothing of this one's.
        var other = await app.AddUserAsync(owner, "sam");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/files/page?path=Evernote/Soup.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(Save("Evernote/Soup.html", Edit, newTag))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().GetAsync("/api/files/page?path=Evernote/Soup.html")).StatusCode);
    }

    [Fact]
    public async Task Older_editors_cannot_strip_saved_column_widths()
    {
        var (app, owner, root) = await StartAsync();
        using var _ = app;
        const string path = "Notes/Table.html";
        const string sized = "<table><tbody><tr><th data-colwidth=\"120\"><p>Cost</p></th></tr></tbody></table>";
        const string plain = "<table><tbody><tr><th><p>Cost</p></th></tr></tbody></table>";
        var before = PageDocument.Write(PageMarkup.Render(sized), "", "Table.html", DateTimeOffset.UtcNow);
        WriteIn(root, path, before);
        var page = await owner.GetAsync("/api/files/page?path=Notes/Table.html");
        var tag = page.Headers.ETag!.ToString();
        Assert.True((await page.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supportsColumnWidths").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.SendAsync(Save(path, plain + "<p>More</p>", tag))).StatusCode);
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, path)));

        var link = await owner.PostAsJsonAsync("/api/shares", new { paths = new[] { path }, access = "edit" });
        link.EnsureSuccessStatusCode();
        var url = (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
        var token = url[(url.IndexOf("/s/", StringComparison.Ordinal) + 3)..];
        var address = $"/api/shared/{token}/page?path=Table.html";
        using var visitor = app.Anonymous();
        var shared = await visitor.GetAsync(address);
        Assert.True((await shared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supportsColumnWidths").GetBoolean());
        using var old = new HttpRequestMessage(HttpMethod.Put, address) { Content = JsonContent.Create(new { content = plain }) };
        old.Headers.IfMatch.Add(shared.Headers.ETag!);
        Assert.Equal(HttpStatusCode.Conflict, (await visitor.SendAsync(old)).StatusCode);
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, path)));

        // A current editor can intentionally reset widths, and then either version can edit it again.
        var reset = await owner.SendAsync(Save(path, plain, tag, supportsColumnWidths: true));
        reset.EnsureSuccessStatusCode();
        Assert.True((await reset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supportsColumnWidths").GetBoolean());
        var saved = await owner.SendAsync(Save(path, plain + "<p>More</p>", reset.Headers.ETag!.ToString()));
        saved.EnsureSuccessStatusCode();
        Assert.Contains("More", File.ReadAllText(Path.Combine(root, path)));
    }

    [Fact]
    public async Task An_older_creator_cannot_strip_widths_when_retrying_a_note_creation()
    {
        var (app, owner, root) = await StartAsync();
        using var _ = app;
        const string sized = "<h1>Table</h1><table><tbody><tr><td data-colwidth=\"120\"><p>Cost</p></td></tr></tbody></table>";
        var made = await owner.PostAsJsonAsync("/api/notes", new { content = sized, sitting = "same-editor", number = 1, supportsColumnWidths = true });
        made.EnsureSuccessStatusCode();
        var data = await made.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(data.GetProperty("supportsColumnWidths").GetBoolean());
        var path = data.GetProperty("path").GetString()!;
        var before = File.ReadAllText(Path.Combine(root, path));
        var retry = await owner.PostAsJsonAsync("/api/notes", new { content = sized.Replace(" data-colwidth=\"120\"", ""), sitting = "same-editor", number = 2 });
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, path)));
    }

    [Fact]
    public async Task A_shared_page_shows_its_own_pictures_and_nothing_else_the_link_does_not_share()
    {
        var (app, owner, root) = await StartAsync();
        using var _ = app;
        WriteIn(root, "Evernote/Soup.html", Note());
        WriteIn(root, "Evernote/Soup files/notes.txt", "stir");
        File.WriteAllBytes(Path.Combine(root, "Evernote/Soup files/leeks.png"), [0x89, 0x50, 0x4E, 0x47]);
        WriteIn(root, "Evernote/Bread files/secret.txt", "not shared");
        WriteIn(root, "Evernote/Bread.html", Note());

        var created = await owner.PostAsJsonAsync("/api/shares", new { paths = new[] { "Evernote/Soup.html" }, access = "view" });
        created.EnsureSuccessStatusCode();
        var url = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
        var token = url[(url.IndexOf("/s/", StringComparison.Ordinal) + 3)..];
        using var visitor = app.Anonymous();

        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/shared/{token}/page?path=Soup.html");
        Assert.Equal(Note(), page.GetProperty("html").GetString());
        Assert.False(page.GetProperty("editable").GetBoolean());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await visitor.GetAsync($"/api/shared/{token}/file?path=Soup.html")).StatusCode);

        var picture = await visitor.GetAsync($"/api/shared/{token}/page-file?page=Soup.html&src={Uri.EscapeDataString("Soup%20files/leeks.png")}");
        picture.EnsureSuccessStatusCode();
        Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType);
        Assert.Contains("sandbox", picture.Headers.GetValues("Content-Security-Policy").Single());
        // Looked at, not downloaded, on a link that only lets people look.
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync(
            $"/api/shared/{token}/page-file?page=Soup.html&src={Uri.EscapeDataString("Soup%20files/notes.txt")}&download=true")).StatusCode);
        // The page itself is shared, but as text for the app, never as a page.
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await visitor.GetAsync($"/api/shared/{token}/page-file?page=Soup.html&src=Soup.html")).StatusCode);
        foreach (var elsewhere in new[] { "Bread%20files/secret.txt", "Bread.html", "../Evernote/Bread%20files/secret.txt",
                     "Soup%20files/../Bread%20files/secret.txt", "https://example.com/x.png" })
            Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(
                $"/api/shared/{token}/page-file?page=Soup.html&src={Uri.EscapeDataString(elsewhere)}")).StatusCode);
        // Capitals count, as they do on a drive that tells “Soup files” from “soup files”: written
        // differently, a path is turned away rather than taken for the folder that's shared.
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(
            $"/api/shared/{token}/page-file?page=Soup.html&src={Uri.EscapeDataString("soup%20files/leeks.png")}")).StatusCode);
        Assert.False(PageSource.Inside("Evernote/recipes/secret.txt", "Evernote/Recipes"));
        // A visitor can only ever look.
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(Save("Evernote/Soup.html", Edit, "\"x\""))).StatusCode);
    }
}
