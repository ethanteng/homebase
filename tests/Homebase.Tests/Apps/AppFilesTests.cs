using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Apps;
using Homebase.Core.Files;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace Homebase.Tests.Apps;

/// <summary>An app looking through somebody's files: by name, by what's in them, and never where it's kept out.</summary>
public sealed class AppFilesTests : AppTestBase
{
    private static string Of(JsonElement found, string name) => found.GetProperty(name).GetString()!;
    private static List<string> Names(JsonElement found) => found.GetProperty("files").EnumerateArray().Select(file => Of(file, "name")).ToList();

    private static async Task<(HttpClient Ada, string Root)> FilesAsync(AppFilesTests test, TestHost host)
    {
        var ada = await test.SignUpAsync(host);
        var root = await TestHost.UserRootAsync(ada);
        async Task Put(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            await File.WriteAllBytesAsync(Path.Combine(root, path), bytes);
            // Long enough ago that nobody could be in the middle of writing it.
            File.SetLastWriteTimeUtc(Path.Combine(root, path), new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        await Put("House/Roof/Roof warranty.docx", FileWordsTests.Word("Harbor Roofing", "Leaks are covered for twenty years from May 14, 2024."));
        await Put("House/Quote.txt", "Harbor can do the roof for $14,820."u8.ToArray());
        await Put("Medical/Results.txt", "Harbor Clinic: the roof of the mouth is fine."u8.ToArray());
        await Put("codes.txt", "Harbor recovery codes\n1a2b3-c4d5e\n2b3c4-d5e6f\n3c4d5-e6f7a\n4d5e6-f7a8b"u8.ToArray());
        await Put("Notes/Travel/Harbor.html", "<html><body><h1>Harbor</h1><p>harbor note</p></body></html>"u8.ToArray());
        await Put("Notes/Travel/Harbor files/Harbor map.txt", "Where the harbor is"u8.ToArray());
        await Put("photo.jpg", [0xFF, 0xD8]);
        return (ada, root);
    }

    private static async Task<JsonElement> UntilReadAsync(McpClient app, string query, params (string, object?)[] more)
    {
        for (var tries = 0; ; tries++)
        {
            var found = await CallAsync(app, "search_files", [("query", query), .. more]);
            if (found.GetProperty("stillReading").GetInt32() == 0) return found;
            Assert.InRange(tries, 0, 50);
            await Task.Delay(200);
        }
    }

    private static async Task<string> AppAsync(HttpClient person) => (await ReadAsync(person, "/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString()!;

    [Fact]
    public async Task An_app_finds_files_by_whats_in_them_and_sees_only_what_matched()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        await using var app = await UsingAsync(host, ada, files: "contents", leftOut: "Medical");

        var found = await UntilReadAsync(app, "harbor");
        // Held back by what's in it, it isn't found by that either; the left out folder and the note aren't here at all.
        Assert.Equal(["Quote.txt", "Roof warranty.docx"], Names(found).Order());
        found = await UntilReadAsync(app, "leaks covered");
        var file = Assert.Single(found.GetProperty("files").EnumerateArray());
        Assert.Equal(("Roof warranty.docx", "House/Roof"), (Of(file, "name"), Of(file, "folder")));
        Assert.Contains("Leaks are covered for twenty years", Of(file.GetProperty("excerpts")[0], "text"));
        Assert.Equal("http://localhost/#House%2FRoof", Of(file, "link"));

        // By name it's there, with nothing of what it says.
        var codes = Assert.Single((await UntilReadAsync(app, "codes")).GetProperty("files").EnumerateArray());
        Assert.Contains("recovery codes", Of(codes, "heldBack"));
        Assert.Equal(0, codes.GetProperty("excerpts").GetArrayLength());

        // A folder is found by its name, and can be looked in by itself.
        Assert.Contains("Roof", Names(await UntilReadAsync(app, "roof")));
        Assert.Equal(["Roof warranty.docx"], Names(await UntilReadAsync(app, "harbor", ("folder", "House/Roof"))));
        foreach (var folder in new[] { "Medical", "medical", "Nowhere", "..", ".homebase" })
            await ProblemAsync(app, "search_files", ("query", "roof"), ("folder", folder));
        Assert.Equal(["photo.jpg"], Names(await UntilReadAsync(app, "photo")));

        var did = (await ReadAsync(ada, $"/api/apps/{await AppAsync(ada)}")).GetProperty("activity").EnumerateArray().ToList();
        Assert.Contains(did, one => Of(one, "what") == "“leaks covered”" && Of(one, "detail") == "Saw parts of Roof warranty.docx" && Of(one, "area") == "files");
        Assert.Single(did, one => Of(one, "kind") == "held" && Of(one, "what") == "codes.txt");

        // New, changed and gone are each known the next time.
        await File.WriteAllTextAsync(Path.Combine(root, "House", "Gutters.txt"), "Harbor cleans the gutters.");
        File.Delete(Path.Combine(root, "House", "Quote.txt"));
        host.Services.GetRequiredService<FilesForApps>().WaitForNew = TimeSpan.FromSeconds(10);
        await Task.Delay(1100);
        await LookAgainAsync(host);
        Assert.Equal(["Gutters.txt", "Roof warranty.docx"], Names(await UntilReadAsync(app, "harbor")).Order());
    }

    /// <summary>Has the files looked through now, rather than once the last look is a while ago.</summary>
    private static async Task LookAgainAsync(TestHost host)
    {
        var field = typeof(FilesForApps).GetField("_indexes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var index in ((System.Collections.Concurrent.ConcurrentDictionary<string, FilesIndex>)field.GetValue(host.Services.GetRequiredService<FilesForApps>())!).Values)
        {
            index.LookEvery = TimeSpan.Zero;
            await index.LookAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task With_names_only_nothing_is_said_of_whats_in_them_and_nothing_is_kept()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        await using var app = await UsingAsync(host, ada, files: "names");
        Assert.Empty(Names(await CallAsync(app, "search_files", ("query", "harbor"))));
        var found = (await CallAsync(app, "search_files", ("query", "warranty"))).GetProperty("files")[0];
        Assert.Equal(0, found.GetProperty("excerpts").GetArrayLength());
        Assert.False(File.Exists(Path.Combine(root, ".homebase", FilesIndex.FileName)));
        Assert.Contains("isn’t allowed to use notes", await ProblemAsync(app, "search_notes"));

        // Let look inside, what they say is read; and when it may no longer, that's deleted.
        var id = await AppAsync(ada);
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{id}", new { files = "contents" });
        Assert.Equal(3, Names(await UntilReadAsync(app, "harbor")).Count);
        Assert.True(File.Exists(Path.Combine(root, ".homebase", FilesIndex.FileName)));
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{id}", new { files = "names" });
        for (var tries = 0; File.Exists(Path.Combine(root, ".homebase", FilesIndex.FileName)); tries++)
        {
            Assert.InRange(tries, 0, 50);
            await Task.Delay(100);
        }
        Assert.Empty(Names(await CallAsync(app, "search_files", ("query", "harbor"))));
    }

    [Fact]
    public async Task A_folder_left_out_stays_so_wherever_its_moved_and_whats_attached_to_notes_goes_with_notes()
    {
        await using var host = CreateApp();
        var (ada, _) = await FilesAsync(this, host);
        await using var app = await UsingAsync(host, ada, notes: "read", files: "contents", leftOut: "Medical");
        var id = await AppAsync(ada);
        Assert.Contains("Harbor map.txt", Names(await UntilReadAsync(app, "harbor")));
        Assert.DoesNotContain("Harbor.html", Names(await UntilReadAsync(app, "harbor")));

        await SendAsync(ada, HttpMethod.Post, "/api/files/rename", new { path = "Medical", name = "Health" });
        Assert.Equal("Health", (await ReadAsync(ada, $"/api/apps/{id}")).GetProperty("leftOut")[0].GetString());
        await SendAsync(ada, HttpMethod.Post, "/api/files/move", new { paths = new[] { "Health" }, destination = "House" });
        await LookAgainAsync(host);
        Assert.DoesNotContain("Results.txt", Names(await UntilReadAsync(app, "harbor clinic")));
        Assert.DoesNotContain("Results.txt", Names(await UntilReadAsync(app, "results")));
        Assert.DoesNotContain("Health", Names(await UntilReadAsync(app, "health")));

        // Deleted, and the app let in again meanwhile, it's still left out once it's put back.
        await SendAsync(ada, HttpMethod.Post, "/api/files/delete", new { paths = new[] { "House/Health" } });
        await using var again = await UsingAsync(host, ada, notes: "read", files: "contents", leftOut: "House/Health");
        var binned = (await ReadAsync(ada, "/api/bin")).GetProperty("entries")[0].GetProperty("id").GetString();
        await SendAsync(ada, HttpMethod.Post, "/api/bin/restore", new { ids = new[] { binned } });
        await LookAgainAsync(host);
        Assert.DoesNotContain("Health", Names(await UntilReadAsync(again, "health")));
        Assert.DoesNotContain("Results.txt", Names(await UntilReadAsync(again, "harbor clinic")));

        // Let in again, it's there. And a folder that isn't can't be left out.
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{id}", new { folder = "House/Health", leftOut = false });
        Assert.Contains("Results.txt", Names(await UntilReadAsync(app, "harbor clinic")));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { folder = "Nowhere", leftOut = true })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { files = "everything" })).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { notes = "2" })).StatusCode);
    }

    [Fact]
    public async Task An_exclusion_follows_a_rename_using_another_spelling_on_an_insensitive_drive()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        if (!Directory.Exists(Path.Combine(root, "medical"))) return;
        await using var app = await UsingAsync(host, ada, files: "names", leftOut: "Medical");
        await SendAsync(ada, HttpMethod.Post, "/api/files/rename", new { path = "medical", name = "Health" });
        var detail = await ReadAsync(ada, $"/api/apps/{await AppAsync(ada)}");
        Assert.Equal("Health", detail.GetProperty("leftOut")[0].GetString());
        Assert.DoesNotContain("Results.txt", Names(await CallAsync(app, "search_files", ("query", "results"))));
    }

    [Fact]
    public async Task An_exclusion_follows_however_the_folder_was_spelled_when_it_was_left_out()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        if (!Directory.Exists(Path.Combine(root, "medical"))) return;
        // Kept as it's really called, whatever was sent.
        await using var app = await UsingAsync(host, ada, files: "names", leftOut: "medical");
        var id = await AppAsync(ada);
        Assert.Equal("Medical", (await ReadAsync(ada, $"/api/apps/{id}")).GetProperty("leftOut")[0].GetString());

        // Given capitals in the Finder, it's the same folder, and still is once it's renamed here.
        Directory.Move(Path.Combine(root, "Medical"), Path.Combine(root, "MEDICAL"));
        Assert.DoesNotContain("Results.txt", Names(await CallAsync(app, "search_files", ("query", "results"))));
        await SendAsync(ada, HttpMethod.Post, "/api/files/rename", new { path = "MEDICAL", name = "Health" });
        Assert.Contains("Health", (await ReadAsync(ada, $"/api/apps/{id}")).GetProperty("leftOut").EnumerateArray().Select(folder => folder.GetString()));
        Assert.DoesNotContain("Results.txt", Names(await CallAsync(app, "search_files", ("query", "results"))));
    }

    [Fact]
    public async Task New_paths_and_redacted_files_never_inherit_cached_words()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        var excluded = Path.Combine(root, "Medical", "Results.txt");
        var allowed = Path.Combine(root, "House", "Results.txt");
        await using var app = await UsingAsync(host, ada, files: "contents");
        Assert.Contains("Results.txt", Names(await UntilReadAsync(app, "clinic")));
        Assert.Contains("Quote.txt", Names(await UntilReadAsync(app, "roof")));
        await SendAsync(ada, HttpMethod.Patch, $"/api/apps/{await AppAsync(ada)}", new { folder = "Medical", leftOut = true });
        host.Services.GetRequiredService<FilesForApps>().WaitForNew = TimeSpan.Zero;
        foreach (var hosted in host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Where(one => one.GetType().Name == "FilesHost"))
            await hosted.StopAsync(CancellationToken.None);
        var changed = File.GetLastWriteTimeUtc(excluded);
        var size = new FileInfo(excluded).Length;
        File.Delete(excluded);
        await File.WriteAllTextAsync(allowed, new string('x', (int)size));
        File.SetLastWriteTimeUtc(allowed, changed);
        await LookAgainAsync(host);
        Assert.Empty(Names(await CallAsync(app, "search_files", ("query", "clinic"))));

        var quote = Path.Combine(root, "House", "Quote.txt");
        await File.WriteAllTextAsync(quote, "redacted");
        await LookAgainAsync(host);
        Assert.DoesNotContain("Quote.txt", Names(await CallAsync(app, "search_files", ("query", "roof"))));
    }

    [Fact]
    public async Task Nothing_is_told_of_a_folder_thats_left_out_not_even_that_theres_more_in_it()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        // More than a search by name gives, and all nearer the top than what the app may find.
        for (var at = 0; at <= LibraryService.SearchLimit; at++) await File.WriteAllTextAsync(Path.Combine(root, "Medical", $"Warranty {at}.txt"), "x");
        await using (var byName = await UsingAsync(host, ada, files: "names", leftOut: "Medical"))
            Assert.Equal(["Roof warranty.docx"], Names(await CallAsync(byName, "search_files", ("query", "warranty"))));
        await using var app = await UsingAsync(host, ada, files: "contents", leftOut: "Medical");
        await UntilReadAsync(app, "harbor");

        // Read by nothing, so whatever's new stays to be read: the app hears of its own, and not of the rest.
        var files = host.Services.GetRequiredService<FilesForApps>();
        files.WaitForNew = TimeSpan.Zero;
        foreach (var hosted in host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Where(one => one.GetType().Name == "FilesHost"))
            await hosted.StopAsync(CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(root, "Medical", "New results.txt"), "Harbor Clinic again");
        await LookAgainAsync(host);
        Assert.Equal(0, (await CallAsync(app, "search_files", ("query", "harbor"))).GetProperty("stillReading").GetInt32());
        await File.WriteAllTextAsync(Path.Combine(root, "House", "New quote.txt"), "Harbor again");
        await LookAgainAsync(host);
        Assert.Equal(1, (await CallAsync(app, "search_files", ("query", "harbor"))).GetProperty("stillReading").GetInt32());
    }

    [Fact]
    public async Task Pages_of_files_go_on_from_one_another()
    {
        await using var host = CreateApp();
        var (ada, root) = await FilesAsync(this, host);
        for (var at = 0; at < 45; at++) await File.WriteAllTextAsync(Path.Combine(root, $"Receipt {at:00}.txt"), $"Paid at the ironmonger, {at}");
        await using var app = await UsingAsync(host, ada, files: "contents");
        var all = new List<string>();
        string? next = null;
        do
        {
            var found = await UntilReadAsync(app, "ironmonger", ("next", next));
            all.AddRange(Names(found));
            next = found.GetProperty("next").GetString();
        }
        while (next is not null);
        Assert.Equal(45, all.Distinct().Count());
        Assert.Equal(45, all.Count);
    }

    [Fact]
    public async Task Nobody_finds_anybody_elses()
    {
        await using var host = CreateApp();
        var (ada, _) = await FilesAsync(this, host);
        var bo = await host.AddUserAsync(ada, "bo");
        await File.WriteAllTextAsync(Path.Combine(await TestHost.UserRootAsync(bo), "Bo.txt"), "Bo's harbor");
        await using var app = await UsingAsync(host, bo, files: "contents");
        Assert.Equal(["Bo.txt"], Names(await UntilReadAsync(app, "harbor")));
    }

    /// <summary>With the program the Mac app brings, built as it's built for that. Only a Mac can build or run it.</summary>
    [Fact]
    public async Task On_a_Mac_PDFs_and_pictures_are_read_too()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var source = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(source, "tools", "uncloud-reader", "main.swift"))) source = Path.GetDirectoryName(source)!;
        using var build = Process.Start(new ProcessStartInfo(Path.Combine(source, "scripts", "build-reader.sh"), [Path.Combine(_temporary, "reader")]) { RedirectStandardOutput = true })!;
        await build.WaitForExitAsync();
        Assert.Equal(0, build.ExitCode);

        using var reader = new FileReader(new FileReaderPrograms(Path.Combine(_temporary, "reader", "uncloud-reader"), Path.Combine(_temporary, "home"), null),
            NullLogger<FileReader>.Instance);
        var pdf = Path.Combine(_temporary, "words.pdf");
        await File.WriteAllBytesAsync(pdf, Pdf("Covered for twenty years", "And this is the second page"));
        Assert.Equal(["Covered for twenty years", "And this is the second page"], (await reader.ReadAsync(pdf, CancellationToken.None)).Text!.Split('\f').Select(page => page.Trim()));
        // What isn't one breaks nothing, and the next is read all the same.
        var broken = Path.Combine(_temporary, "broken.pdf");
        await File.WriteAllTextAsync(broken, "%PDF-1.4 nothing");
        Assert.Null((await reader.ReadAsync(broken, CancellationToken.None)).Text);
        Assert.NotNull((await reader.ReadAsync(pdf, CancellationToken.None)).Text);
        Assert.True(reader.Reads("a.heic"));
    }

    /// <summary>A PDF with these pages, each a line of text.</summary>
    private static byte[] Pdf(params string[] pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, at) => $"{4 + at * 2} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        foreach (var (page, at) in pages.Select((page, at) => (page, at)))
        {
            var content = $"BT /F1 18 Tf 72 700 Td ({page}) Tj ET";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + at * 2} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        var pdf = new System.Text.StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        foreach (var (one, at) in objects.Select((one, at) => (one, at)))
        {
            places.Add(pdf.Length);
            pdf.Append($"{at + 1} 0 obj\n{one}\nendobj\n");
        }
        var table = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n").Append(string.Concat(places.Select(place => $"{place:0000000000} 00000 n \n")))
            .Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
