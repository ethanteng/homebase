using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;

namespace Homebase.Tests;

/// <summary>
/// Searching My files: the folder on screen and every folder under it, for names like what was
/// typed, and nothing browsing wouldn't show.
/// </summary>
public sealed class SearchTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public SearchTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _config = Path.Combine(_temporary, "Config");
    }

    private async Task<(TestHost App, HttpClient Client, string Root)> StartAsync()
    {
        var app = new TestHost(_config);
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, _host);
        return (app, client, await TestHost.UserRootAsync(client));
    }

    private static void Write(string root, string relative, string contents = "x")
    {
        var full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, contents);
    }

    private static async Task<JsonElement> SearchAsync(HttpClient client, string path, string query)
    {
        var response = await client.GetAsync($"/api/files/search?path={Uri.EscapeDataString(path)}&q={Uri.EscapeDataString(query)}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Paths(JsonElement results) =>
        results.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("path").GetString()!).Order().ToArray();

    [Fact]
    public async Task Finds_names_in_the_folder_and_every_folder_under_it()
    {
        var (app, client, root) = await StartAsync();
        using var _ = app;
        using var __ = client;
        Write(root, "Taxes 2024.pdf", "12345");
        Write(root, "Work/Report.docx");
        Write(root, "Work/2024/Q1/tax return.PDF");
        Write(root, "Work/2024/Q1/receipts.txt");
        Write(root, "Work/Résumé.pdf");
        Directory.CreateDirectory(Path.Combine(root, "Work", "Old taxes"));
        // Left out, as browsing leaves them out.
        Write(root, "Work/.tax-cache");
        Write(root, "Work/.stversions/tax old.pdf");
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "tax secrets.pdf"), "elsewhere");
        Directory.CreateSymbolicLink(Path.Combine(root, "Work", "linked"), outside);
        File.CreateSymbolicLink(Path.Combine(root, "Work", "tax link.pdf"), Path.Combine(outside, "tax secrets.pdf"));

        // Any case, anywhere in the name, and as deep as it goes.
        Assert.Equal(["Taxes 2024.pdf", "Work/2024/Q1/tax return.PDF", "Work/Old taxes"], Paths(await SearchAsync(client, "", "TAX")));
        // Only what's under the folder searched, which isn't itself a result.
        var inWork = await SearchAsync(client, "Work", "tax");
        Assert.Equal("Work", inWork.GetProperty("path").GetString());
        Assert.True(inWork.GetProperty("complete").GetBoolean());
        Assert.Equal(["Work/2024/Q1/tax return.PDF", "Work/Old taxes"], Paths(inWork));
        Assert.Empty(Paths(await SearchAsync(client, "Work/2024", "work")));
        // Every word, in any order; accents optional, either way they're written.
        Assert.Equal(["Taxes 2024.pdf"], Paths(await SearchAsync(client, "", "2024 taxes")));
        Assert.Equal(["Work/Résumé.pdf"], Paths(await SearchAsync(client, "", "resume")));
        Assert.Equal(["Work/Résumé.pdf"], Paths(await SearchAsync(client, "", "résumé")));

        // Each says what it is, as a folder's listing does.
        var found = (await SearchAsync(client, "", "taxes")).GetProperty("entries").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("path").GetString()!);
        Assert.False(found["Taxes 2024.pdf"].GetProperty("isDirectory").GetBoolean());
        Assert.Equal(5, found["Taxes 2024.pdf"].GetProperty("size").GetInt64());
        Assert.Equal("Taxes 2024.pdf", found["Taxes 2024.pdf"].GetProperty("name").GetString());
        Assert.Equal("pdf", found["Taxes 2024.pdf"].GetProperty("preview").GetString());
        Assert.True(found["Work/Old taxes"].GetProperty("isDirectory").GetBoolean());
        Assert.Equal(JsonValueKind.Null, found["Work/Old taxes"].GetProperty("size").ValueKind);
    }

    [Fact]
    public async Task Stops_at_the_limit_and_says_so_keeping_the_nearest()
    {
        var (app, client, root) = await StartAsync();
        using var _ = app;
        using var __ = client;
        Write(root, "photo top.jpg");
        for (var number = 0; number < LibraryService.SearchLimit; number++)
            Write(root, $"Camera/Deep/photo {number:D3}.jpg");

        var results = await SearchAsync(client, "", "photo");
        Assert.False(results.GetProperty("complete").GetBoolean());
        var paths = Paths(results);
        Assert.Equal(LibraryService.SearchLimit, paths.Length);
        Assert.Contains("photo top.jpg", paths);

        Assert.True((await SearchAsync(client, "Camera", "photo")).GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task Refuses_what_isnt_a_folder_it_can_search()
    {
        var (app, client, root) = await StartAsync();
        using var _ = app;
        using var __ = client;
        Write(root, "Work/notes.txt");
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);

        foreach (var query in new[] { "", "   " })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/files/search?path=Work&q={Uri.EscapeDataString(query)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/files/search?path=Work")).StatusCode);
        foreach (var refused in new[] { "../Config", ".homebase", "linked", "Work/notes.txt" })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.GetAsync($"/api/files/search?path={Uri.EscapeDataString(refused)}&q=notes")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/files/search?path=Gone&q=notes")).StatusCode);
    }

    public void Dispose() => Directory.Delete(_temporary, recursive: true);
}
