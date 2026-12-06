using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// Bringing pages home from the zips Notion's Export makes. What matters is that what arrives reads
/// the way it did in Notion — no ids on the end of every name — while every link between pages, and
/// to their pictures and files, still goes where it went; that a whole workspace, which comes as a
/// zip inside a zip, arrives as readily as one page; and that a newer export brings only what's new.
/// The layouts here are the ones real exports have: HTML from 2024, Markdown from 2024 and 2025, and
/// folders without ids since late 2025.
/// </summary>
public sealed class NotionTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly ImportLog _log = new();
    private readonly LibraryService _library;
    private readonly ImportService _imports;

    private const string HomeId = "1590080aa5a3802488c2e857dea7aa7d";
    private const string TripId = "15f0080aa5a380c6b16cfed449a03a8b";
    private const string NotesId = "1580080aa5a38194a9c0e77779ee82d5";

    public NotionTests()
    {
        _root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName);
        _library = new LibraryService(_root, new MetadataIndex());
        _library.Initialize();
        _imports = new ImportService(_library, _log, NullLogger<ImportService>.Instance);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private ExportSource Notion() => new(_root, _log, new NotionExport());

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] ZipOf(params (string Path, byte[] Data)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, data) in entries)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
                stream.Write(data);
            }
        return memory.ToArray();
    }

    private string Add(string name, byte[] zip, string folder = NotionExport.Folder)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, name);
        File.WriteAllBytes(path, zip);
        return path;
    }

    private string Local(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Read(string relative) => File.ReadAllText(Local(relative));

    /// <summary>A page as Notion's HTML export writes one: no doctype, everything in one line.</summary>
    private static byte[] Page(string title, string body) => Text(
        $"<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"/><title>{title}</title>"
        + $"<style>h1 > a {{ color: inherit; }}</style></head><body><article id=\"x\" class=\"page sans\"><header><h1 class=\"page-title\">{title}</h1></header>"
        + $"<div class=\"page-body\">{body}</div></article></body></html>");

    [Fact]
    public async Task A_page_and_what_is_inside_it_arrive_without_ids_and_every_link_still_goes_where_it_went()
    {
        Add("Export-6a1e.zip", ZipOf(
            ("index.html", Text("<html><body><ul><li><a href=\"Home 1590080aa5a3802488c2e857dea7aa7d.html\">Home</a></li></ul></body></html>")),
            ($"Home {HomeId}.html", Page("Home",
                $"<figure class=\"link-to-page\"><a href=\"Home%20{HomeId}/Trip%20planning%20{TripId}.html\">Trip planning</a></figure>"
                + "<p><a href=\"https://example.com/a?b=1&amp;c=2\">a site</a></p>")),
            ($"Home {HomeId}/Trip planning {TripId}.html", Page("Trip planning",
                $"<figure class=\"image\"><a href=\"Trip%20planning%20{TripId}/%25D0%25BA%25D0%25BE%25D1%2588%25D0%25BA%25D0%25B8.jpg\">"
                + $"<img src=\"Trip%20planning%20{TripId}/%25D0%25BA%25D0%25BE%25D1%2588%25D0%25BA%25D0%25B8.jpg\"/></a></figure>"
                + $"<p><a href=\"https://www.notion.so/Home-{HomeId}?pvs=21\">back home</a> and "
                + $"<a href=\"../Home%20{HomeId}.html#1580080a-a5a3-817b\">its first heading</a></p>"
                + "<script src=\"https://cdnjs.cloudflare.com/ajax/libs/prism/1.29.0/prism.min.js\"></script>")),
            ($"Home {HomeId}/Trip planning {TripId}/%D0%BA%D0%BE%D1%88%D0%BA%D0%B8.jpg", Text("a cat")),
            ("__MACOSX/._index.html", Text("resource fork"))));
        var source = Notion();

        var top = await source.ListFolderAsync("/", CancellationToken.None);
        Assert.Equal(["Home", "Home.html"], top.Select(entry => entry.Name));
        Assert.Equal("1 page", top[0].Detail);
        var result = await _imports.ImportAsync(source, "/", CancellationToken.None);
        Assert.Empty(result.Skipped);
        Assert.Equal(3, result.Imported.Count);

        var home = Read("Notion/Home.html");
        Assert.Contains("href=\"Home/Trip%20planning.html\"", home);
        Assert.Contains("href=\"https://example.com/a?b=1&amp;c=2\"", home);
        // Told never to run anything, before anything else the page says about itself.
        Assert.StartsWith("<html><head>\n<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none';", home);

        var trip = Read("Notion/Home/Trip planning.html");
        Assert.Equal("a cat", Read("Notion/Home/Trip planning/кошки.jpg"));
        Assert.Contains("src=\"Trip%20planning/%D0%BA%D0%BE%D1%88%D0%BA%D0%B8.jpg\"", trip);
        Assert.Contains("href=\"../Home.html\">back home", trip);
        Assert.Contains("href=\"../Home.html#1580080a-a5a3-817b\"", trip);
        Assert.False(File.Exists(Local("Notion/index.html")));
        Assert.False(Directory.Exists(Local("Notion/__MACOSX")));
    }

    [Fact]
    public async Task A_whole_workspace_comes_as_a_zip_inside_a_zip_and_arrives_all_the_same()
    {
        const string export = "Export-950ad927-7171-4abf-9001-821e5310d286";
        var workspace = ZipOf(($"{export}-Part-1.zip", ZipOf(
            ($"{export}/index.html", Text("<html></html>")),
            ($"{export}/Home {HomeId}.html", Page("Home", $"<a href=\"Home%20{HomeId}/Notes%20{NotesId}.html\">Notes</a>")),
            ($"{export}/Home {HomeId}/Notes {NotesId}.html", Page("Notes", "Buy milk")))));
        var outer = Add($"0b5c3a2e-61bd-4e7c-9b55-91a2c2d3f4a5_{export}.zip", workspace);
        var source = Notion();

        Assert.Equal(["Home", "Home.html"], await Names(source, "/"));
        await _imports.ImportAsync(source, "/", CancellationToken.None);
        Assert.Contains("href=\"Home/Notes.html\"", Read("Notion/Home.html"));
        Assert.Contains("Buy milk", Read("Notion/Home/Notes.html"));

        // Unpacked out of sight, and thrown away with the zip it came in.
        var unpacked = Path.Combine(_root, ".homebase", "exports", NotionExport.ProviderName);
        Assert.Single(Directory.GetFiles(unpacked, "*.zip"));
        File.Delete(outer);
        Assert.Empty(await source.ListFolderAsync("/", CancellationToken.None));
        Assert.Empty(Directory.GetFiles(unpacked, "*.zip"));

        // And when Uncloud starts, for a zip deleted by somebody who never came back to Notion.
        Add(Path.GetFileName(outer), workspace);
        await Notion().ListFolderAsync("/", CancellationToken.None);
        Assert.Single(Directory.GetFiles(unpacked, "*.zip"));
        File.Delete(outer);
        Notion().ForgetUnpacked();
        Assert.Empty(Directory.GetFiles(unpacked, "*.zip"));
    }

    [Fact]
    public async Task A_part_of_a_workspace_with_no_pages_in_it_still_arrives_and_links_reach_it()
    {
        const string export = "Export-950ad927-7171-4abf-9001-821e5310d286";
        const string tasks = "c86dcb5c74ae4e5399086dd0b8272e87";
        // The pages in one part, inside the zip Notion sends; only a page's file and a table in
        // another, added the way a Mac leaves it after opening that zip.
        Add($"x_{export}.zip", ZipOf(($"{export}-Part-1.zip", ZipOf(
            ($"{export}/Home {HomeId}.html", Page("Home",
                $"<a href=\"Home%20{HomeId}/plans.pdf\">plans</a> <a href=\"Home%20{HomeId}/Tasks%20{tasks}.csv\">tasks</a>"))))));
        Add($"{export}-Part-2.zip", ZipOf(
            ($"{export}/Home {HomeId}/plans.pdf", Text("%PDF-1.7 plans")),
            ($"{export}/Home {HomeId}/Tasks {tasks}.csv", Text("﻿Name\r\nWater plants\r\n")),
            ("__MACOSX/._x", Text("resource fork"))));
        var source = Notion();

        Assert.Equal(["Home", "Home.html"], await Names(source, "/"));
        var result = await _imports.ImportAsync(source, "/", CancellationToken.None);

        Assert.Empty(result.Skipped);
        Assert.Equal("%PDF-1.7 plans", Read("Notion/Home/plans.pdf"));
        Assert.True(File.Exists(Local("Notion/Home/Tasks.csv")));
        var home = Read("Notion/Home.html");
        Assert.Contains("href=\"Home/plans.pdf\"", home);
        Assert.Contains("href=\"Home/Tasks.csv\"", home);
    }

    [Fact]
    public async Task Pages_with_one_title_are_numbered_each_together_with_its_folder()
    {
        const string other = "2a889dba369b48709ec62508d5020d93";
        Add("Export-a.zip", ZipOf(
            ($"Notes {NotesId}.html", Page("Notes", $"<img src=\"Notes%20{NotesId}/image.png\"/>")),
            ($"Notes {NotesId}/image.png", Text("first")),
            ($"Notes {other}.html", Page("Notes", $"<img src=\"Notes%20{other}/image.png\"/>")),
            ($"Notes {other}/image.png", Text("second"))));

        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Contains("src=\"Notes/image.png\"", Read("Notion/Notes.html"));
        Assert.Equal("first", Read("Notion/Notes/image.png"));
        Assert.Contains("src=\"Notes%202/image.png\"", Read("Notion/Notes 2.html"));
        Assert.Equal("second", Read("Notion/Notes 2/image.png"));
    }

    [Fact]
    public async Task Since_late_2025_a_folder_is_named_by_its_page_s_title_alone_and_still_goes_with_it()
    {
        const string untitled = "ba969b930dec4f26b1d82ab1f6306d94";
        const string another = "c2ab2a001e964220aef9ec04059c4367";
        Add("Export-b.zip", ZipOf(
            ($"Trip planning {TripId}.html", Page("Trip planning", $"<a href=\"Trip%20planning/Untitled%20{untitled}.html\">one</a>")),
            ($"Trip planning/Untitled {untitled}.html", Page("Untitled", "<img src=\"Untitled/map.png\"/>")),
            ("Trip planning/Untitled/map.png", Text("a map")),
            ($"Trip planning/Untitled {another}.html", Page("Untitled", "two"))));

        var result = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Empty(result.Skipped);
        Assert.Contains("href=\"Trip%20planning/Untitled.html\"", Read("Notion/Trip planning.html"));
        Assert.Contains("src=\"Untitled/map.png\"", Read("Notion/Trip planning/Untitled.html"));
        Assert.Equal("a map", Read("Notion/Trip planning/Untitled/map.png"));
        Assert.Contains("two", Read("Notion/Trip planning/Untitled 2.html"));
    }

    [Fact]
    public async Task Markdown_links_follow_their_pages_brackets_and_all_and_a_missing_table_goes_to_its_database()
    {
        const string tasks = "c86dcb5c74ae4e5399086dd0b8272e87";
        const string row = "e1a475b3f3194db193aa755bce4ea9bf";
        Add("Export-c.zip", ZipOf(
            ($"Home {HomeId}.md", Text(
                $"# Home\n\n[Trip (draft)](Home%20{HomeId}/Trip%20(draft)%20{TripId}.md)\n"
                + $"[My tasks](Home%20{HomeId}/My%20tasks%20{tasks}.csv)\n"
                + "[Notion](https://www.notion.so/help) and [elsewhere](<https://example.com/a b>)\n")),
            ($"Home {HomeId}/Trip (draft) {TripId}.md", Text($"# Trip (draft)\n\n![map](Trip%20(draft)%20{TripId}/map.png)\n")),
            ($"Home {HomeId}/Trip (draft) {TripId}/map.png", Text("a map")),
            ($"Home {HomeId}/My tasks {tasks}.md", Text("# My tasks\n")),
            ($"Home {HomeId}/Tasks {row}.csv", Text("﻿Name,Done\r\nWater plants,No\r\n")),
            ($"Home {HomeId}/Tasks {row}_all.csv", Text("﻿Name,Done,Created\r\nWater plants,No,@December 1 2024\r\n"))));

        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        var home = Read("Notion/Home.md");
        Assert.Contains("[Trip (draft)](Home/Trip%20%28draft%29.md)", home);
        Assert.Contains("[My tasks](Home/My%20tasks.md)", home);
        Assert.Contains("[Notion](https://www.notion.so/help) and [elsewhere](<https://example.com/a b>)", home);
        Assert.Contains("![map](Trip%20%28draft%29/map.png)", Read("Notion/Home/Trip (draft).md"));
        Assert.Equal("a map", Read("Notion/Home/Trip (draft)/map.png"));
        // A database's tables keep Notion's "_all" for the one with every row and every column.
        Assert.True(File.Exists(Local("Notion/Home/Tasks.csv")));
        Assert.True(File.Exists(Local("Notion/Home/Tasks_all.csv")));
    }

    [Fact]
    public async Task Code_in_a_Markdown_page_is_kept_exactly_as_it_was_written()
    {
        var code =
            "````markdown\n"
            + $"[example](https://www.notion.so/Home-{HomeId})\n"
            + $"![map](Home%20{HomeId}/map.png) <img src=\"Home%20{HomeId}/map.png\">\n"
            + "```\n"
            + "still inside, as the fence above is shorter than the one that opened the block\n"
            + $"[x](Home%20{HomeId}.md)\n"
            + "````\n"
            + "~~~\n"
            + $"[y](Home%20{HomeId}.md)\n"
            + "~~~\n";
        Add("Export-d.zip", ZipOf(
            ($"Home {HomeId}.md", Text("# Home\n")),
            ($"Home {HomeId}/map.png", Text("a map")),
            ($"Notes {NotesId}.md", Text(
                $"# Notes\n\nSee [Home](Home%20{HomeId}.md), not `[Home](Home%20{HomeId}.md)` "
                + $"or ``a `tick` and [Home](Home%20{HomeId}.md)``.\n\n"
                + code
                + $"\nAnd ![the map](Home%20{HomeId}/map.png) after it.\n"))));

        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        var notes = Read("Notion/Notes.md");
        Assert.Contains("See [Home](Home.md), not ", notes);
        Assert.Contains($"`[Home](Home%20{HomeId}.md)`", notes);
        Assert.Contains($"``a `tick` and [Home](Home%20{HomeId}.md)``", notes);
        Assert.Contains(code, notes);
        Assert.Contains("And ![the map](Home/map.png) after it.", notes);
    }

    [Fact]
    public async Task A_newer_export_brings_only_new_pages_however_the_old_ones_were_moved_or_renamed()
    {
        Add("Export-1.zip", ZipOf(
            ($"Home {HomeId}.html", Page("Home", "")),
            ($"Home {HomeId}/Notes {NotesId}.html", Page("Notes", "<img src=\"Notes%201580080aa5a38194a9c0e77779ee82d5/a.png\"/>")),
            ($"Home {HomeId}/Notes {NotesId}/a.png", Text("a picture"))));
        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        // Months later: Notes renamed and moved to the top, and a new page beside it.
        Add("Export-2.zip", ZipOf(
            ($"Home {HomeId}.html", Page("Home", "")),
            ($"Shopping {NotesId}.html", Page("Shopping", "<img src=\"Shopping/a.png\"/>")),
            ("Shopping/a.png", Text("a picture")),
            ($"Trip planning {TripId}.html", Page("Trip planning", ""))));
        var again = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Equal(["Notion/Trip planning.html"], again.Imported.Select(item => item.LocalPath));
        Assert.True(File.Exists(Local("Notion/Home/Notes.html")));
        Assert.False(File.Exists(Local("Notion/Shopping.html")));
    }

    [Fact]
    public async Task What_was_deleted_to_start_again_comes_in_whole_from_a_newer_export_once_it_is_forgotten()
    {
        var first = Add("Export-1.zip", ZipOf(
            ($"Home {HomeId}.html", Page("Home", "First thoughts")),
            ($"Home {HomeId}/Notes {NotesId}.html", Page("Notes", "<img src=\"Notes%201580080aa5a38194a9c0e77779ee82d5/a.png\"/>")),
            ($"Home {HomeId}/Notes {NotesId}/a.png", Text("a picture"))));
        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);
        // Everything that came in goes into the bin, and a newer export takes the first one's place.
        await _library.DeleteAsync(["Notion/Home.html", "Notion/Home"], [], CancellationToken.None);
        File.Delete(first);
        Add("Export-2.zip", ZipOf(
            ($"Home {HomeId}.html", Page("Home", "Second thoughts")),
            ($"Home {HomeId}/Notes {NotesId}.html", Page("Notes", "<img src=\"Notes%201580080aa5a38194a9c0e77779ee82d5/a.png\"/>")),
            ($"Home {HomeId}/Notes {NotesId}/a.png", Text("a picture")),
            ($"Trip planning {TripId}.html", Page("Trip planning", ""))));
        var source = Notion();

        // Only what's new, as ever: the rest is remembered wherever it has gone.
        var partly = await _imports.ImportAsync(source, "/", CancellationToken.None);
        Assert.Equal(["Notion/Trip planning.html"], partly.Imported.Select(item => item.LocalPath));
        Assert.Equal(3, _imports.Gone(source).Files);

        Assert.Equal(3, (await _imports.ForgetGoneAsync(source, CancellationToken.None)).Files);
        var whole = await _imports.ImportAsync(source, "/", CancellationToken.None);

        Assert.Equal(["Notion/Home.html", "Notion/Home/Notes.html", "Notion/Home/Notes/a.png"],
            whole.Imported.Select(item => item.LocalPath).Order(StringComparer.Ordinal));
        Assert.Equal(1, whole.AlreadyHere);
        Assert.Contains("Second thoughts", Read("Notion/Home.html"));
        Assert.Contains("src=\"Notes/a.png\"", Read("Notion/Home/Notes.html"));
        Assert.Equal(0, _imports.Gone(source).Files);
    }

    [Fact]
    public async Task Add_files_says_what_was_deleted_after_it_came_in_and_forgets_it_when_asked()
    {
        var config = Path.Combine(_temporary, "Config");
        var host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        using var app = new TestHost(config, _ => new StubDropbox());
        using var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, host);
        var root = await TestHost.UserRootAsync(client);
        (await client.PostAsync("/api/imports/exports/notion/folder", null)).EnsureSuccessStatusCode();
        await File.WriteAllBytesAsync(Path.Combine(root, "Notion", "Export-1.zip"), ZipOf(
            ($"Home {HomeId}.html", Page("Home", "")),
            ($"Trip planning {TripId}.html", Page("Trip planning", ""))));
        Assert.Equal(2, await BringHomeAsync(client));

        File.Delete(Path.Combine(root, "Notion", "Home.html"));
        var gone = await client.GetFromJsonAsync<JsonElement>("/api/imports/sources/notion/gone");
        Assert.Equal(1, gone.GetProperty("files").GetInt32());
        Assert.True(gone.GetProperty("bytes").GetInt64() > 0);
        Assert.Equal(0, await BringHomeAsync(client));

        var forgotten = await client.PostAsync("/api/imports/sources/notion/gone/forget", null);
        forgotten.EnsureSuccessStatusCode();
        Assert.Equal(1, (await forgotten.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("files").GetInt32());
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/imports/sources/notion/gone"))
            .GetProperty("files").GetInt32());
        Assert.Equal(1, await BringHomeAsync(client));
        Assert.True(File.Exists(Path.Combine(root, "Notion", "Home.html")));
    }

    /// <summary>Brings everything in the Notion folder home through Add files, and says how many files came.</summary>
    private static async Task<int> BringHomeAsync(HttpClient client)
    {
        var started = await client.PostAsJsonAsync("/api/imports", new { remotePath = "/", source = NotionExport.ProviderName, label = "Notion" });
        started.EnsureSuccessStatusCode();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var job = (await client.GetFromJsonAsync<JsonElement>("/api/imports/job")).GetProperty("job");
            if (job.ValueKind != JsonValueKind.Null && !job.GetProperty("running").GetBoolean())
            {
                Assert.Equal("Done", job.GetProperty("stage").GetString());
                return job.GetProperty("result").GetProperty("importedCount").GetInt32();
            }
            await Task.Delay(15);
        }
        throw new TimeoutException("The import never finished.");
    }

    private const string Workspace = "Export-dd9ecc1f-4017-45b3-8fd6-028b7bc7ba58";
    private const string TeamspaceId = "2110080aa5a3813699ec00427135e661";
    private const string PackingFile = "5fc232ab-fd3e-4181-bb68-3e1c5ffb25e2";
    private const string MapFile = "adddc611-0275-4619-8f65-222e773eb0e0";
    private const string ExpensesId = "20cbb8ed8da28092bbc5f26d8f2fa5c7";

    /// <summary>A page as Notion's HTML export has written one since late 2026, with a doctype.</summary>
    private static byte[] NewPage(string title, string body) => Text(
        $"<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>{title}</title><style>summary h1 {{ margin-top: 0; }}</style></head>"
        + $"<body><article class=\"page sans\"><header><h1 class=\"page-title\" dir=\"auto\">{title}</h1></header>"
        + $"<div class=\"page-body\">{body}</div></article></body></html>");

    /// <summary>A link to one of the attachments kept apart at the top, as a page that far down writes one.</summary>
    private static string AttachmentLink(string up, string id, string file, string alias) =>
        $"<figure dir=\"ltr\"><div class=\"source\"><a href=\"{up}attachments/{id}/{file}\" data-notion-file=\"{up}attachments/{id}/{file}\" "
        + $"data-notion-file-alias=\"{alias}\">{alias}</a></div></figure>";

    [Fact]
    public async Task Since_late_2026_a_teamspace_s_id_folder_is_left_out_and_attachments_go_back_beside_their_pages()
    {
        Add("db16cb08_Export.zip", ZipOf(
            ($"{Workspace}/Home/{TeamspaceId}/Trip planning {TripId}.html", NewPage("Trip planning",
                $"<figure class=\"link-to-page\"><a href=\"Trip%20planning/Notes%20{NotesId}.html\">Notes</a></figure>"
                // A database Notion put in only as its table of every row.
                + $"<figure class=\"link-to-page\"><a href=\"Trip%20planning/Costs%20{ExpensesId}.html\">Costs</a></figure>"
                + AttachmentLink("../../", PackingFile, "Packing_list_%28final%29.pdf", "Packing list: final.pdf")
                + $"<figure class=\"image\" data-notion-image=\"../../attachments/{MapFile}/map.png\">"
                + $"<a href=\"../../attachments/{MapFile}/map.png\"><img src=\"../../attachments/{MapFile}/map.png\"/></a></figure>"
                // A picture named only where Notion writes down which file it is.
                + "<figure class=\"image\" data-notion-image=\"../../attachments/9b6c1f3e-2a47-4e1d-8c35-7d0a2b5e9f41/route.png\"></figure>")),
            ($"{Workspace}/Home/{TeamspaceId}/Trip planning/Notes {NotesId}.html", NewPage("Notes",
                $"<p><a href=\"../Trip%20planning%20{TripId}.html\">Back</a></p>"
                + AttachmentLink("../../../", PackingFile, "Packing_list_%28final%29.pdf", "Packing list: final.pdf"))),
            ($"{Workspace}/Home/{TeamspaceId}/Trip planning/Costs {ExpensesId}_all.csv", Text("Item,Cost\nTent,90\n")),
            ($"{Workspace}/Private & Shared/Diary {HomeId}.html", NewPage("Diary", "")),
            ($"{Workspace}/attachments/{PackingFile}/Packing_list_%28final%29.pdf", Text("a list")),
            ($"{Workspace}/attachments/{MapFile}/map.png", Text("a map")),
            ($"{Workspace}/attachments/9b6c1f3e-2a47-4e1d-8c35-7d0a2b5e9f41/route.png", Text("a route")),
            ($"{Workspace}/attachments/0e4dadf8-8765-41cd-bf4a-c8f3adf5df93/stray.txt", Text("linked from nowhere"))));

        var result = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Equal(
            [
                "Notion/Attachments/stray.txt",
                "Notion/Home/Trip planning.html",
                "Notion/Home/Trip planning/Costs_all.csv",
                "Notion/Home/Trip planning/Notes.html",
                "Notion/Home/Trip planning/Packing list final.pdf",
                "Notion/Home/Trip planning/map.png",
                "Notion/Home/Trip planning/route.png",
                "Notion/Private & Shared/Diary.html",
            ],
            result.Imported.Select(item => item.LocalPath).Order(StringComparer.Ordinal));
        Assert.Equal(["Attachments", "Home", "Private & Shared"],
            Directory.GetDirectories(Local("Notion")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Trip planning"], Directory.GetDirectories(Local("Notion/Home")).Select(Path.GetFileName));

        var trip = Read("Notion/Home/Trip planning.html");
        Assert.Contains("href=\"Trip%20planning/Notes.html\"", trip);
        Assert.Contains("href=\"Trip%20planning/Costs_all.csv\"", trip);
        Assert.Contains("href=\"Trip%20planning/Packing%20list%20final.pdf\" data-notion-file=\"Trip%20planning/Packing%20list%20final.pdf\"", trip);
        Assert.Contains("data-notion-image=\"Trip%20planning/map.png\"", trip);
        Assert.Contains("<img src=\"Trip%20planning/map.png\"/>", trip);
        var notes = Read("Notion/Home/Trip planning/Notes.html");
        Assert.Contains("href=\"../Trip%20planning.html\"", notes);
        Assert.Contains("href=\"Packing%20list%20final.pdf\"", notes);
    }

    [Fact]
    public async Task Pages_that_arrived_inside_a_teamspace_s_id_folder_have_newer_ones_join_them_there()
    {
        // Brought home before the id folder was left out, so it's where the teamspace's pages are.
        var before = $"Notion/Home/{TeamspaceId}/Trip planning.html";
        Directory.CreateDirectory(Path.GetDirectoryName(Local(before))!);
        File.WriteAllText(Local(before), "<html></html>");
        _log.Record(_root, new ImportedFile(NotionExport.ProviderName, $"/:{TripId}.html", "1", before, 13, "x", DateTimeOffset.UtcNow));

        Add("db16cb08_Export.zip", ZipOf(
            ($"{Workspace}/Home/{TeamspaceId}/Trip planning {TripId}.html", NewPage("Trip planning", "")),
            ($"{Workspace}/Home/{TeamspaceId}/Budget {NotesId}.html", NewPage("Budget",
                $"<p><a href=\"Trip%20planning%20{TripId}.html\">The trip</a></p>"))));
        var result = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Equal([$"Notion/Home/{TeamspaceId}/Budget.html"], result.Imported.Select(item => item.LocalPath));
        Assert.Contains("href=\"Trip%20planning.html\"", Read($"Notion/Home/{TeamspaceId}/Budget.html"));
    }

    [Fact]
    public async Task Once_what_was_in_a_teamspace_s_id_folder_is_deleted_and_forgotten_it_comes_in_without_one()
    {
        var before = $"Notion/Home/{TeamspaceId}/Trip planning.html";
        Directory.CreateDirectory(Path.GetDirectoryName(Local(before))!);
        File.WriteAllText(Local(before), "<html></html>");
        _log.Record(_root, new ImportedFile(NotionExport.ProviderName, $"/:{TripId}.html", "1", before, 13, "x", DateTimeOffset.UtcNow));
        Add("db16cb08_Export.zip", ZipOf(
            ($"{Workspace}/Home/{TeamspaceId}/Trip planning {TripId}.html", NewPage("Trip planning", "")),
            ($"{Workspace}/Home/{TeamspaceId}/Budget {NotesId}.html", NewPage("Budget",
                $"<p><a href=\"Trip%20planning%20{TripId}.html\">The trip</a></p>"))));
        // The same source throughout, so nothing it worked out before the forgetting is kept after it.
        var source = Notion();
        await _imports.ImportAsync(source, "/", CancellationToken.None);

        await _library.DeleteAsync(["Notion/Home"], [], CancellationToken.None);
        await _imports.ForgetGoneAsync(source, CancellationToken.None);
        var result = await _imports.ImportAsync(source, "/", CancellationToken.None);

        // Laid out as this export is now, the way it would have come in the first time.
        Assert.Equal(["Notion/Home/Budget.html", "Notion/Home/Trip planning.html"],
            result.Imported.Select(item => item.LocalPath).Order(StringComparer.Ordinal));
        Assert.Contains("href=\"Trip%20planning.html\"", Read("Notion/Home/Budget.html"));
        Assert.False(Directory.Exists(Local($"Notion/Home/{TeamspaceId}")));
    }

    [Fact]
    public async Task An_untitled_page_s_id_folder_belongs_to_that_page()
    {
        const string pageId = "ba969b930dec4f26b1d82ab1f6306d94";
        const string childId = "c2ab2a001e964220aef9ec04059c4367";
        Add("db16cb08_Export.zip", ZipOf(
            ($"{Workspace}/Home/{TeamspaceId}/Untitled {pageId}.html", NewPage("Untitled",
                $"<a href=\"{pageId}/Child%20{childId}.html\">Child</a><img src=\"{pageId}/picture.png\"/>")),
            ($"{Workspace}/Home/{TeamspaceId}/{pageId}/Child {childId}.html", NewPage("Child", "")),
            ($"{Workspace}/Home/{TeamspaceId}/{pageId}/picture.png", Text("a picture"))));

        await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Contains("href=\"Untitled/Child.html\"", Read("Notion/Home/Untitled.html"));
        Assert.Contains("src=\"Untitled/picture.png\"", Read("Notion/Home/Untitled.html"));
        Assert.Contains("Child", Read("Notion/Home/Untitled/Child.html"));
        Assert.Equal("a picture", Read("Notion/Home/Untitled/picture.png"));
        Assert.False(Directory.Exists(Local($"Notion/Home/{pageId}")));
    }

    [Fact]
    public async Task A_page_s_id_folder_that_already_arrived_is_kept_so_its_files_are_not_brought_again()
    {
        // Brought home before this folder was treated as the page's, when a file in it was known by
        // the whole path. A newer export has to keep both, or the picture arrives a second time.
        const string pageId = "ba969b930dec4f26b1d82ab1f6306d94";
        const string childId = "c2ab2a001e964220aef9ec04059c4367";
        const string newerId = "d3bc3b112fa75331bfa0fd1516ad5478";
        var child = $"Notion/Home/{TeamspaceId}/{pageId}/Child.html";
        var picture = $"Notion/Home/{TeamspaceId}/{pageId}/picture.png";
        Directory.CreateDirectory(Path.GetDirectoryName(Local(child))!);
        File.WriteAllText(Local(child), "<html></html>");
        File.WriteAllText(Local(picture), "a picture");
        _log.Record(_root, new ImportedFile(NotionExport.ProviderName, $"/:{childId}.html", "1", child, 13, "x", DateTimeOffset.UtcNow));
        _log.Record(_root, new ImportedFile(
            NotionExport.ProviderName, $"/:/Home/{TeamspaceId}/{pageId}/picture.png", "1", picture, 9, "x", DateTimeOffset.UtcNow));

        Add("db16cb08_Export.zip", ZipOf(
            ($"{Workspace}/Home/{TeamspaceId}/Untitled {pageId}.html", NewPage("Untitled",
                $"<a href=\"{pageId}/Child%20{childId}.html\">Child</a>"
                + $"<a href=\"{pageId}/New%20{newerId}.html\">New</a><img src=\"{pageId}/picture.png\"/>")),
            ($"{Workspace}/Home/{TeamspaceId}/{pageId}/Child {childId}.html", NewPage("Child", "")),
            ($"{Workspace}/Home/{TeamspaceId}/{pageId}/picture.png", Text("a picture")),
            ($"{Workspace}/Home/{TeamspaceId}/{pageId}/New {newerId}.html", NewPage("New", ""))));
        var result = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Equal(
            [$"Notion/Home/{TeamspaceId}/Untitled.html", $"Notion/Home/{TeamspaceId}/{pageId}/New.html"],
            result.Imported.Select(item => item.LocalPath).Order(StringComparer.Ordinal));
        var page = Read($"Notion/Home/{TeamspaceId}/Untitled.html");
        Assert.Contains($"href=\"{pageId}/Child.html\"", page);
        Assert.Contains($"href=\"{pageId}/New.html\"", page);
        Assert.Contains($"src=\"{pageId}/picture.png\"", page);
        Assert.Equal("a picture", Read(picture));
    }

    [Fact]
    public async Task A_zip_from_somewhere_else_says_where_it_goes_and_Notion_s_say_so_elsewhere()
    {
        Add("takeout-20260406T202814Z-001.zip", ZipOf(("Takeout/Drive/a.txt", Text("a"))));
        Add("photos.zip", ZipOf(("IMG_0001.HEIC", Text("a photo"))));
        var top = await Notion().ListFolderAsync("/", CancellationToken.None);
        Assert.Equal(["photos.zip", "takeout-20260406T202814Z-001.zip"], top.Select(entry => entry.Name));
        Assert.Equal("This isn’t a zip file from Notion.", top[0].Detail);
        Assert.Equal("This is from Google. Add it under Google instead.", top[1].Detail);

        const string export = "Export-950ad927-7171-4abf-9001-821e5310d286";
        Add($"x_{export}.zip", ZipOf(($"{export}-Part-1.zip", ZipOf(($"{export}/Home {HomeId}.html", Page("Home", ""))))),
            GoogleTakeout.Folder);
        var google = await new ExportSource(_root, _log, new GoogleTakeout()).ListFolderAsync("/", CancellationToken.None);
        Assert.Equal("This is from Notion. Add it under Notion instead.", Assert.Single(google).Detail);
    }

    [Fact]
    public async Task A_broken_percent_encoding_is_left_as_written_and_the_other_links_still_follow()
    {
        Add("Export-e.zip", ZipOf(
            ($"Home {HomeId}.html", Page("Home",
                $"<a href=\"100%\">half</a> <a href=\"Home%20{HomeId}/Notes%20{NotesId}.html\">Notes</a>")),
            ($"Home {HomeId}/Notes {NotesId}.html", Page("Notes", "Buy milk")),
            ($"Home {HomeId}/100%.png", Text("a picture")),
            ($"Trip planning {TripId}.md", Text(
                $"# Trip\n\n[Home](Home%20{HomeId}.html) and [half](50%) and [again](<Home%20{HomeId}.html>)\n"))));

        var result = await _imports.ImportAsync(Notion(), "/", CancellationToken.None);

        Assert.Empty(result.Skipped);
        var home = Read("Notion/Home.html");
        Assert.Contains("href=\"100%\"", home);
        Assert.Contains("href=\"Home/Notes.html\"", home);
        Assert.Contains("script-src 'none'", home);
        Assert.Equal("a picture", Read("Notion/Home/100%.png"));
        var trip = Read("Notion/Trip planning.md");
        Assert.Contains("[Home](Home.html)", trip);
        Assert.Contains("[half](50%)", trip);
        Assert.Contains("[again](<Home.html>)", trip);
    }

    [Fact]
    public async Task A_workspace_part_is_not_unpacked_when_the_allotment_has_no_room()
    {
        const string export = "Export-950ad927-7171-4abf-9001-821e5310d286";
        Add($"x_{export}.zip", ZipOf(($"{export}-Part-1.zip", ZipOf(
            ($"{export}/Home {HomeId}.html", Page("Home", "Hello"))))));
        var source = new ExportSource(_root, _log, new NotionExport(), _ => new StorageReport(0, 1_000_000, Capped: true));

        var entry = Assert.Single(await source.ListFolderAsync("/", CancellationToken.None));
        Assert.Equal($"x_{export}.zip", entry.Name);
        Assert.Contains("isn’t room", entry.Detail);
        var unpacked = Path.Combine(_root, ".homebase", ExportSource.UnpackedDirectory, NotionExport.ProviderName);
        Assert.False(Directory.Exists(unpacked) && Directory.EnumerateFiles(unpacked).Any());
    }

    [Fact]
    public async Task A_damaged_workspace_zip_says_so_rather_than_bringing_half_of_it()
    {
        const string export = "Export-950ad927-7171-4abf-9001-821e5310d286";
        var zip = ZipOf(($"{export}-Part-1.zip", ZipOf(($"{export}/Home {HomeId}.html", Page("Home", new string('x', 4000))))));
        // Spoil a byte of the part inside, which is checked against its checksum as it's unpacked.
        zip[200] ^= 0xFF;
        Add($"x_{export}.zip", zip);

        var entry = Assert.Single(await Notion().ListFolderAsync("/", CancellationToken.None));
        Assert.Equal($"x_{export}.zip", entry.Name);
        Assert.Equal(ZipIndex.DamagedMessage, entry.Detail);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, ".homebase", "exports", NotionExport.ProviderName), "*.zip"));
    }

    private static async Task<IReadOnlyList<string>> Names(IImportSource source, string folder) =>
        (await source.ListFolderAsync(folder, CancellationToken.None)).Select(entry => entry.Name).ToArray();
}
