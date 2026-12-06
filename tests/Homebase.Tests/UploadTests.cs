using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Files sent from the browser. Every account can do it, administrator or not, so the rules that keep
/// one account out of another's folder have to hold for a path the browser chose as much as for one
/// it picked from a listing — and an upload that never finishes must leave nothing in My files.
/// </summary>
public sealed class UploadTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public UploadTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(
            Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _config = Path.Combine(_temporary, "Config");
    }

    /// <summary>An administrator and an ordinary member, the member being who most of these are about.</summary>
    private async Task<(TestHost App, HttpClient Admin, string AdminRoot, HttpClient Member, string MemberRoot)> StartAsync()
    {
        var app = new TestHost(_config);
        var admin = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(admin, _host);
        var member = await app.AddUserAsync(admin, "bo");
        return (app, admin, await TestHost.UserRootAsync(admin), member, await TestHost.UserRootAsync(member));
    }

    private static async Task<string> BeginAsync(HttpClient client, string destination = "", long bytes = 0)
    {
        var response = await client.PostAsJsonAsync("/api/uploads", new { destination, bytes });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string id, string path, string content, long? modified = null)
    {
        var query = $"path={Uri.EscapeDataString(path)}" + (modified is { } ms ? $"&modified={ms}" : "");
        var body = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync($"/api/uploads/{id}?{query}", body);
    }

    private static async Task<(string From, string To)[]> FinishAsync(HttpClient client, string id, string destination = "")
    {
        var response = await client.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("from").GetString()!, item.GetProperty("to").GetString()!)).ToArray();
    }

    /// <summary>The file about to be sent, as the browser describes it: where it sits, how big, and when last changed.</summary>
    private static object Described(string path, string content, DateTimeOffset modified) =>
        new { path, bytes = Encoding.UTF8.GetByteCount(content), modified = modified.ToUnixTimeMilliseconds() };

    private static async Task<(string[] Same, string[] Changed, string[] Newer, string[] Folders)> CompareAsync(
        HttpClient client, string destination, params object[] files)
    {
        var response = await client.PostAsJsonAsync("/api/uploads/compare", new { destination, files });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        string[] Paths(string name) => body.GetProperty(name).EnumerateArray().Select(path => path.GetString()!).ToArray();
        return (Paths("same"), Paths("changed"), Paths("newer"), Paths("folders"));
    }

    private static async Task WriteAsync(string root, string path, string content, DateTimeOffset modified)
    {
        var fullPath = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllTextAsync(fullPath, content);
        File.SetLastWriteTimeUtc(fullPath, modified.UtcDateTime);
    }

    private static string Uploads(string root) => Path.Combine(root, ".homebase", "uploads");

    /// <summary>Begins an upload the way the page does, saying what it's about to send.</summary>
    private static async Task<(string Id, string[] Arrived)> BeginSendingAsync(
        HttpClient client, string destination, object[] files, bool merge = false)
    {
        var response = await client.PostAsJsonAsync("/api/uploads", new { destination, bytes = 0, merge, files });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("id").GetString()!,
            body.GetProperty("arrived").EnumerateArray().Select(path => path.GetString()!).ToArray());
    }

    private static async Task<JsonElement[]> UnfinishedAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/uploads")).EnumerateArray().ToArray();

    [Fact]
    public async Task A_member_uploads_files_and_folders_into_their_own_files()
    {
        var (app, admin, adminRoot, member, root) = await StartAsync();
        using var _ = app;
        using var __ = admin;
        using var ___ = member;
        Directory.CreateDirectory(Path.Combine(root, "Archive"));
        await File.WriteAllTextAsync(Path.Combine(root, "Archive", "Notes.txt"), "already there");
        var lastChanged = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var id = await BeginAsync(member, "Archive", bytes: 20);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(member, id, "Notes.txt", "notes", lastChanged.ToUnixTimeMilliseconds())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(member, id, "Photos/beach.jpg", "beach")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(member, id, "Photos/Trips/day.jpg", "day")).StatusCode);
        // Nothing is in My files until the upload is finished.
        Assert.False(Directory.Exists(Path.Combine(root, "Archive", "Photos")));

        var placed = await FinishAsync(member, id, "Archive");

        // A name already taken is kept, and the arrival becomes “name 2”.
        Assert.Equal([("Notes.txt", "Archive/Notes 2.txt"), ("Photos", "Archive/Photos")], placed);
        Assert.Equal("already there", await File.ReadAllTextAsync(Path.Combine(root, "Archive", "Notes.txt")));
        Assert.Equal("notes", await File.ReadAllTextAsync(Path.Combine(root, "Archive", "Notes 2.txt")));
        Assert.Equal(lastChanged.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(root, "Archive", "Notes 2.txt")));
        Assert.Equal("day", await File.ReadAllTextAsync(Path.Combine(root, "Archive", "Photos", "Trips", "day.jpg")));
        // The folder it was gathered in is gone, and nothing reached anybody else.
        Assert.Empty(Directory.EnumerateFileSystemEntries(Uploads(root)));
        Assert.False(Path.Exists(Path.Combine(adminRoot, "Archive")));

        // A folder whose name is taken arrives beside it whole, rather than merged into it.
        var again = await BeginAsync(member, "Archive");
        (await SendAsync(member, again, "Photos/beach.jpg", "beach again")).EnsureSuccessStatusCode();
        Assert.Equal([("Photos", "Archive/Photos 2")], await FinishAsync(member, again, "Archive"));
        Assert.Equal("beach", await File.ReadAllTextAsync(Path.Combine(root, "Archive", "Photos", "beach.jpg")));
        Assert.Equal("beach again", await File.ReadAllTextAsync(Path.Combine(root, "Archive", "Photos 2", "beach.jpg")));
    }

    [Fact]
    public async Task Adding_a_folder_again_finds_what_of_it_is_already_there_and_unchanged()
    {
        var (app, admin, adminRoot, member, root) = await StartAsync();
        using var _ = app;
        using var __ = admin;
        using var ___ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var later = then.AddDays(3);
        await WriteAsync(root, "Archive/Photos/beach.jpg", "beach", then);
        await WriteAsync(root, "Archive/Photos/Trips/day.jpg", "day", then);
        await WriteAsync(root, "Archive/Photos/edited.jpg", "old", then);
        await WriteAsync(root, "Archive/Photos/touched.jpg", "abc", then);
        await WriteAsync(root, "Archive/Photos/kept here.jpg", "kept", later);
        await WriteAsync(root, "Archive/Photos/undated.jpg", "abc", then);
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        await WriteAsync(outside, "secret.txt", "secret", then);
        Directory.CreateSymbolicLink(Path.Combine(root, "Archive", "Linked"), outside);
        // Another account's identical folder is nothing to do with this one.
        await WriteAsync(adminRoot, "Archive/Photos/new.jpg", "new", then);

        var (same, changed, newer, folders) = await CompareAsync(member, "Archive",
            Described("Photos/beach.jpg", "beach", then),
            // A drive formatted for Windows keeps times to two seconds, so a second out is the same time.
            Described("Photos/Trips/day.jpg", "day", then.AddSeconds(1)),
            Described("Photos/edited.jpg", "new and longer", later),
            Described("Photos/touched.jpg", "abc", later),
            // Changed here since this copy was: sending it would undo that.
            Described("Photos/kept here.jpg", "kept", then),
            // The same size, but with no time there's no telling it's the same.
            new { path = "Photos/undated.jpg", bytes = 3 },
            Described("Photos/new.jpg", "new", then),
            Described("Photos/.DS_Store", "finder", then),
            Described("Linked/secret.txt", "secret", then),
            Described("../escaped.txt", "x", then),
            Described("Elsewhere/note.txt", "note", then));

        Assert.Equal(["Photos/beach.jpg", "Photos/Trips/day.jpg"], same);
        Assert.Equal(["Photos/edited.jpg", "Photos/touched.jpg", "Photos/undated.jpg"], changed);
        Assert.Equal(["Photos/kept here.jpg"], newer);
        // A link is somewhere else, so it's never a folder to add to.
        Assert.Equal(["Photos"], folders);

        // Asking changes nothing, and asking about somewhere that isn't there says so.
        Assert.False(File.Exists(Path.Combine(root, "Archive", "Photos", "new.jpg")));
        Assert.False(Directory.Exists(Uploads(root)) && Directory.EnumerateFileSystemEntries(Uploads(root)).Any());
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync("/api/uploads/compare", new { destination = "Nowhere", files = Array.Empty<object>() })).StatusCode);
    }

    [Fact]
    public async Task A_folder_added_again_brings_in_only_what_was_sent_and_puts_what_it_replaces_in_the_bin()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        await WriteAsync(root, "Archive/Notes.txt", "old notes", then);
        await WriteAsync(root, "Archive/Photos/beach.jpg", "beach", then);
        await WriteAsync(root, "Archive/Photos/edited.jpg", "old", then);
        await WriteAsync(root, "Archive/Photos/only here.jpg", "only here", then);
        await WriteAsync(root, "Archive/Photos/Trips/day.jpg", "day", then);
        await WriteAsync(root, "Archive/Photos/clash", "a file, not a folder", then);
        var outside = Directory.CreateDirectory(Path.Combine(_temporary, "Outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, "Archive", "Linked"), outside);

        var id = await BeginAsync(member, "Archive");
        // Older than what was there when the upload was compared, which was older still. Changed
        // there since, on a laptop say, the one there is now the newer of the two.
        (await SendAsync(member, id, "Photos/changed since.jpg", "this device's", then.AddDays(1).ToUnixTimeMilliseconds()))
            .EnsureSuccessStatusCode();
        await WriteAsync(root, "Archive/Photos/changed since.jpg", "changed in Uncloud meanwhile", then.AddDays(2));
        foreach (var (path, content) in new[]
                 {
                     ("Notes.txt", "new notes"),
                     ("Photos/edited.jpg", "edited"),
                     ("Photos/Trips/night.jpg", "night"),
                     ("Photos/New/one.jpg", "one"),
                     ("Photos/clash/inside.jpg", "inside"),
                     ("Linked/planted.txt", "planted")
                 })
            (await SendAsync(member, id, path, content)).EnsureSuccessStatusCode();
        var response = await member.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "Archive", merge = true });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        // Folders already there are added to rather than arriving beside them, and a file already
        // there is replaced. Only the other kind of thing, or a link, still makes it keep both.
        Assert.Equal(
            [
                ("Linked", "Archive/Linked 2"),
                ("Notes.txt", "Archive/Notes.txt"),
                ("Photos", "Archive/Photos"),
                ("Photos/changed since.jpg", "Archive/Photos/changed since 2.jpg"),
                ("Photos/clash", "Archive/Photos/clash 2")
            ],
            body.GetProperty("items").EnumerateArray()
                .Select(item => (item.GetProperty("from").GetString()!, item.GetProperty("to").GetString()!)));
        Assert.Equal(2, body.GetProperty("replaced").GetInt32());
        string Read(string path) => File.ReadAllText(Path.Combine(root, "Archive", path));
        Assert.Equal("new notes", Read("Notes.txt"));
        Assert.Equal("edited", Read("Photos/edited.jpg"));
        Assert.Equal("night", Read("Photos/Trips/night.jpg"));
        Assert.Equal("one", Read("Photos/New/one.jpg"));
        Assert.Equal("inside", Read("Photos/clash 2/inside.jpg"));
        Assert.Equal("planted", Read("Linked 2/planted.txt"));
        // What wasn't sent is left exactly as it was, even what's no longer where the upload came from.
        Assert.Equal("beach", Read("Photos/beach.jpg"));
        Assert.Equal("day", Read("Photos/Trips/day.jpg"));
        Assert.Equal("only here", Read("Photos/only here.jpg"));
        Assert.Equal("a file, not a folder", Read("Photos/clash"));
        // A file changed there since the upload was compared is kept, and what arrived goes beside it.
        Assert.Equal("changed in Uncloud meanwhile", Read("Photos/changed since.jpg"));
        Assert.Equal("this device's", Read("Photos/changed since 2.jpg"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Uploads(root)));

        // What was replaced is in the bin, and comes back beside what replaced it.
        var bin = (await member.GetFromJsonAsync<BinListing>("/api/bin"))!;
        Assert.Equal(["Archive/Notes.txt", "Archive/Photos/edited.jpg"], bin.Entries.Select(entry => entry.Path).Order());
        var edited = bin.Entries.Single(entry => entry.Name == "edited.jpg");
        (await member.PostAsJsonAsync("/api/bin/restore", new { ids = new[] { edited.Id } })).EnsureSuccessStatusCode();
        Assert.Equal("old", Read("Photos/edited 2.jpg"));
        Assert.Equal("edited", Read("Photos/edited.jpg"));
    }

    [Fact]
    public async Task A_path_in_an_upload_cannot_reach_outside_it_or_be_hidden()
    {
        var (app, admin, adminRoot, member, root) = await StartAsync();
        using var _ = app;
        using var __ = admin;
        using var ___ = member;
        var adminId = Path.GetFileName(adminRoot);
        var id = await BeginAsync(member);

        string[] attempts =
        [
            "",
            "../escaped.txt",
            $"../../{adminId}/planted.txt",
            $"../../../users/{adminId}/planted.txt",
            Path.Combine(adminRoot, "planted.txt"),
            "/etc/planted.txt",
            "Photos\\..\\..\\planted.txt",
            ".DS_Store",
            "Photos/.hidden/planted.txt",
            "Photos/./planted.txt",
            "with\0nul.txt"
        ];
        foreach (var attempt in attempts)
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(member, id, attempt, "planted")).StatusCode);

        Assert.Empty(await FinishAsync(member, id));
        Assert.Empty(Directory.EnumerateFiles(_host, "planted.txt", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(_temporary, "escaped.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task One_account_cannot_send_to_finish_or_stop_another_accounts_upload()
    {
        var (app, admin, adminRoot, member, root) = await StartAsync();
        using var _ = app;
        using var __ = admin;
        using var ___ = member;
        var adminsUpload = await BeginAsync(admin);
        (await SendAsync(admin, adminsUpload, "diary.txt", "Ada's diary.")).EnsureSuccessStatusCode();

        // An upload id belongs to the account that started it; to anybody else it isn't there.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(member, adminsUpload, "planted.txt", "planted")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync($"/api/uploads/{adminsUpload}/finish", new { destination = "" })).StatusCode);
        (await member.DeleteAsync($"/api/uploads/{adminsUpload}")).EnsureSuccessStatusCode();
        // Nor can an id be anything but an id.
        foreach (var crafted in new[] { "..", "..%2F..%2F" + Path.GetFileName(adminRoot), "not-an-id" })
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(member, crafted, "planted.txt", "planted")).StatusCode);

        Assert.Equal([("diary.txt", "diary.txt")], await FinishAsync(admin, adminsUpload));
        Assert.Equal("Ada's diary.", await File.ReadAllTextAsync(Path.Combine(adminRoot, "diary.txt")));
        Assert.False(File.Exists(Path.Combine(adminRoot, "planted.txt")));
        Assert.False(File.Exists(Path.Combine(root, "diary.txt")));
    }

    [Fact]
    public async Task A_stopped_upload_leaves_nothing_behind()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var id = await BeginAsync(member);
        (await SendAsync(member, id, "Photos/beach.jpg", "beach")).EnsureSuccessStatusCode();

        (await member.DeleteAsync($"/api/uploads/{id}")).EnsureSuccessStatusCode();

        Assert.Empty(Directory.EnumerateFileSystemEntries(Uploads(root)));
        Assert.False(Path.Exists(Path.Combine(root, "Photos")));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(member, id, "late.jpg", "late")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "" })).StatusCode);
        // Stopping twice is no different from stopping once.
        (await member.DeleteAsync($"/api/uploads/{id}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_upload_the_drive_has_no_room_for_or_with_nowhere_to_go_is_refused_before_anything_is_sent()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;

        var tooBig = await member.PostAsJsonAsync("/api/uploads", new { destination = "", bytes = long.MaxValue / 2 });
        Assert.Equal(HttpStatusCode.Conflict, tooBig.StatusCode);
        Assert.Contains("is free on your Uncloud drive", (await tooBig.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());

        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync("/api/uploads", new { destination = "Nowhere", bytes = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await member.PostAsJsonAsync("/api/uploads", new { destination = "../..", bytes = 1 })).StatusCode);
        Assert.False(Directory.Exists(Uploads(root)) && Directory.EnumerateFileSystemEntries(Uploads(root)).Any());

        // The folder is checked again at the end: one removed while files were on their way stops
        // the upload there, with everything still waiting to be put somewhere else.
        Directory.CreateDirectory(Path.Combine(root, "Gone soon"));
        var id = await BeginAsync(member, "Gone soon");
        (await SendAsync(member, id, "a.txt", "a")).EnsureSuccessStatusCode();
        Directory.Delete(Path.Combine(root, "Gone soon"));
        Assert.Equal(HttpStatusCode.NotFound,
            (await member.PostAsJsonAsync($"/api/uploads/{id}/finish", new { destination = "Gone soon" })).StatusCode);
        Assert.Equal([("a.txt", "a.txt")], await FinishAsync(member, id, ""));
    }

    [Fact]
    public async Task A_file_larger_than_an_ordinary_request_arrives_whole()
    {
        using var host = new TestHost(_config);
        // The test server sets no limit on a request's size, so this stands in for the one Kestrel
        // sets: anything else reading past it fails, the way a real host would refuse it.
        using var app = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new SizeLimit(Limit))));
        using var admin = await SignUpAsync(app);
        using var member = await AddUserAsync(app, admin);
        var root = await TestHost.UserRootAsync(member);
        var id = await BeginAsync(member);
        var video = new byte[Limit * 4];
        Random.Shared.NextBytes(video);

        var response = await member.PutAsync($"/api/uploads/{id}?path=video.mov", new ByteArrayContent(video));

        response.EnsureSuccessStatusCode();
        Assert.Equal(video.Length, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());
        await FinishAsync(member, id);
        Assert.Equal(video, await File.ReadAllBytesAsync(Path.Combine(root, "video.mov")));
        // And the stand-in does refuse a request that nothing lifted it for.
        var tooLong = new string('x', Limit * 2);
        Assert.NotEqual(HttpStatusCode.OK,
            (await member.PostAsJsonAsync("/api/files/rename", new { path = "video.mov", name = tooLong })).StatusCode);
    }

    private const int Limit = 64 * 1024;

    private static async Task<HttpClient> SignUpAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Homebase-Request", "1");
        (await client.PostAsJsonAsync("/api/setup", new { username = "ada", displayName = "ada", password = TestHost.Password }))
            .EnsureSuccessStatusCode();
        return client;
    }

    private async Task<HttpClient> AddUserAsync(WebApplicationFactory<Program> app, HttpClient admin)
    {
        await TestHost.SetHostRootAsync(admin, _host);
        (await admin.PostAsJsonAsync("/api/users", new { username = "bo", displayName = "bo", password = TestHost.Password }))
            .EnsureSuccessStatusCode();
        var member = app.CreateClient();
        member.DefaultRequestHeaders.Add("X-Homebase-Request", "1");
        (await member.PostAsJsonAsync("/api/session", new { username = "bo", password = TestHost.Password })).EnsureSuccessStatusCode();
        return member;
    }

    /// <summary>Kestrel's limit on how much of a request is read, which the test server doesn't have.</summary>
    private sealed class SizeLimit(long bytes) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use(async (context, proceed) =>
            {
                var limit = new Limited { MaxRequestBodySize = bytes };
                context.Features.Set<IHttpMaxRequestBodySizeFeature>(limit);
                context.Request.Body = new LimitedStream(context.Request.Body, limit);
                await proceed(context);
            });
            next(builder);
        };
    }

    private sealed class Limited : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; }
    }

    /// <summary>Asks the limit as it reads, as Kestrel does, so lifting it before reading is what counts.</summary>
    private sealed class LimitedStream(Stream inner, Limited limit) : Stream
    {
        private long _read;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer, cancellationToken);
            return Count(count);
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        private int Count(int count)
        {
            _read += count;
            if (limit.MaxRequestBodySize is { } most && _read > most) throw new IOException("Request body too large.");
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_file_that_doesnt_say_how_big_it_is_still_stops_short_of_filling_the_drive()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        // 1,000 bytes free, a tenth of it held back: 900 is all a file can take.
        using var library = new LibraryService(root, new MetadataIndex())
        {
            Space = _ => new StorageReport(FreeBytes: 1000, TotalBytes: 8192)
        };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        var gathered = Path.Combine(Uploads(root), id);

        // Sent without a length, the way a chunked request comes: stopped once it passes the room left.
        var unsaid = await Assert.ThrowsAsync<LibraryException>(() =>
            library.ReceiveAsync(id, "big.bin", new MemoryStream(new byte[2000]), null, null, CancellationToken.None));
        Assert.Equal("unavailable", unsaid.Code);
        Assert.False(File.Exists(Path.Combine(gathered, "big.bin")));
        // Sent with one, refused before any of it is read.
        var said = await Assert.ThrowsAsync<LibraryException>(() =>
            library.ReceiveAsync(id, "big.bin", new MemoryStream(new byte[2000]), 2000, null, CancellationToken.None));
        Assert.Equal("unavailable", said.Code);
        Assert.False(File.Exists(Path.Combine(gathered, "big.bin")));

        // Within the room left, either way is fine.
        Assert.Equal(800, await library.ReceiveAsync(id, "fits.bin", new MemoryStream(new byte[800]), null, null, CancellationToken.None));
        Assert.Equal([new EditedEntry("fits.bin", "fits.bin")], (await library.FinishUploadAsync(id, "", merge: false, CancellationToken.None)).Items);
        Assert.Equal(800, new FileInfo(Path.Combine(root, "fits.bin")).Length);
    }

    [Fact]
    public async Task Files_arriving_side_by_side_stop_short_of_the_room_held_back_between_them()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        const long capacity = 20 * 1024 * 1024;
        // A drive that fills as files arrive in it, the way a real one does: 18 MB of it can be
        // written, and the last 2 MB is held back. The drive is asked again every megabyte, so the
        // room held back has to be more than that for there to be a moment to notice in.
        using var library = new LibraryService(root, new MetadataIndex())
        {
            Space = _ => new StorageReport(capacity - Arrived(root), capacity)
        };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        // Neither starts writing until both have looked at how much is free, so each sees room for its
        // own 12 MB — and together they're 24 MB.
        var looked = 0;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Stream Sending() => new Trickle(12 * 1024 * 1024, async sent =>
        {
            if (sent > 0) return;
            if (Interlocked.Increment(ref looked) == 2) go.SetResult();
            await go.Task;
        });
        async Task<bool> Arrives(string name)
        {
            try
            {
                await library.ReceiveAsync(id, name, Sending(), null, null, CancellationToken.None);
                return true;
            }
            catch (LibraryException refused) when (refused.Code == "unavailable") { return false; }
        }

        var arrived = await Task.WhenAll(Arrives("a.bin"), Arrives("b.bin"));

        Assert.Contains(false, arrived);
        Assert.True(Arrived(root) <= capacity - capacity / 10, $"{Arrived(root)} bytes went into the room held back");
    }

    [Fact]
    public async Task A_name_longer_than_the_drive_takes_is_refused_on_its_own()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var id = await BeginAsync(member);
        // Three bytes a character: 85 of them is as long as a name can be, and 100 is too long.
        var longest = new string('日', 85);
        var tooLong = new string('日', 100);

        (await SendAsync(member, id, longest, "fits")).EnsureSuccessStatusCode();
        var refused = await SendAsync(member, id, tooLong, "doesn't");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("too long", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(member, id, $"Photos/{tooLong}/a.jpg", "doesn't")).StatusCode);

        Assert.Equal([(longest, longest)], await FinishAsync(member, id));
        Assert.Equal("fits", await File.ReadAllTextAsync(Path.Combine(root, longest)));
    }

    [Fact]
    public async Task A_retry_counts_the_room_given_back_by_what_it_replaces()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        const long capacity = 1000;
        using var library = new LibraryService(root, new MetadataIndex())
        {
            Space = _ => new StorageReport(capacity - Arrived(root), capacity)
        };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        await library.ReceiveAsync(id, "video.mov", new MemoryStream(new byte[800]), 800, null, CancellationToken.None);

        // Its answer was lost, so the browser sends it again. Only 200 bytes are free now, but the 800
        // already here are what the retry replaces.
        Assert.Equal(800, await library.ReceiveAsync(id, "video.mov", new MemoryStream(new byte[800]), 800, null, CancellationToken.None));
        Assert.Equal(800, await library.ReceiveAsync(id, "video.mov", new MemoryStream(new byte[800]), null, null, CancellationToken.None));
        // Something new still has to fit in what's left.
        await Assert.ThrowsAsync<LibraryException>(() =>
            library.ReceiveAsync(id, "other.mov", new MemoryStream(new byte[800]), 800, null, CancellationToken.None));
    }

    [Fact]
    public async Task Two_names_the_drive_cant_tell_apart_keep_the_first_and_refuse_the_second()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        // A Mac's drive usually ignores capitals; Linux's doesn't. Either way nothing is written over.
        var probe = Path.Combine(_temporary, "probe");
        await File.WriteAllTextAsync(probe, "");
        var ignoresCapitals = File.Exists(Path.Combine(_temporary, "PROBE"));
        var id = await BeginAsync(member);

        (await SendAsync(member, id, "Photos/photo.jpg", "lower")).EnsureSuccessStatusCode();
        var second = await SendAsync(member, id, "Photos/Photo.jpg", "upper");
        // The same name again is a retry, wherever it lands.
        (await SendAsync(member, id, "Photos/photo.jpg", "lower again")).EnsureSuccessStatusCode();
        await FinishAsync(member, id);

        var photos = Path.Combine(root, "Photos");
        Assert.Equal("lower again", await File.ReadAllTextAsync(Path.Combine(photos, "photo.jpg")));
        if (ignoresCapitals)
        {
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
            Assert.Contains("apart from capital letters", (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
            Assert.Equal(["photo.jpg"], Directory.EnumerateFiles(photos).Select(Path.GetFileName));
        }
        else
        {
            second.EnsureSuccessStatusCode();
            Assert.Equal("upper", await File.ReadAllTextAsync(Path.Combine(photos, "Photo.jpg")));
        }
    }

    [Fact]
    public async Task No_more_than_a_few_files_arrive_at_once_for_one_account()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex());
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        var holding = 0;
        var allHolding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Stream Held() => new Trickle(1000, async sent =>
        {
            if (sent > 0) return;
            if (Interlocked.Increment(ref holding) == LibraryService.ReceivingAtOnce) allHolding.SetResult();
            await go.Task;
        });
        var arriving = Enumerable.Range(0, LibraryService.ReceivingAtOnce)
            .Select(i => library.ReceiveAsync(id, $"{i}.bin", Held(), null, null, CancellationToken.None))
            .ToArray();
        await allHolding.Task;

        // However small, one more at once is turned away rather than let in to share the same free space.
        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            library.ReceiveAsync(id, "one-too-many.bin", new MemoryStream(new byte[10]), 10, null, CancellationToken.None));
        Assert.Equal("busy", refused.Code);

        go.SetResult();
        Assert.All(await Task.WhenAll(arriving), bytes => Assert.Equal(1000, bytes));
        // And the turns come back once they're done.
        Assert.Equal(10, await library.ReceiveAsync(id, "later.bin", new MemoryStream(new byte[10]), 10, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_file_that_takes_more_than_a_day_isnt_cleared_away_while_it_arrives()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex());
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        var upload = Path.Combine(Uploads(root), id);
        var another = false;
        var slow = new Trickle(3 * 1024 * 1024, async sent =>
        {
            // It began more than a day ago, and nothing else has arrived since.
            if (sent == 0)
                Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow - LibraryService.KeepAbandonedUploadsFor - TimeSpan.FromHours(1));
            // Partway through, somebody starts another upload, which clears away the abandoned ones.
            else if (!another && sent >= 2 * 1024 * 1024)
            {
                another = true;
                await library.BeginUploadAsync("", 0, CancellationToken.None);
            }
        });

        Assert.Equal(3 * 1024 * 1024, await library.ReceiveAsync(id, "film.mov", slow, null, null, CancellationToken.None));

        Assert.True(another);
        Assert.Equal([new EditedEntry("film.mov", "film.mov")], (await library.FinishUploadAsync(id, "", merge: false, CancellationToken.None)).Items);
    }

    [Fact]
    public async Task Finishing_while_a_file_is_still_arriving_leaves_none_of_it_in_my_files()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex());
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        IReadOnlyList<EditedEntry>? finished = null;
        // The page never does this; something else talking to Uncloud could.
        var halfway = new Trickle(2 * 1024 * 1024, async sent =>
        {
            if (finished is null && sent >= 1024 * 1024)
                finished = (await library.FinishUploadAsync(id, "", merge: false, CancellationToken.None)).Items;
        });

        await Assert.ThrowsAnyAsync<Exception>(() => library.ReceiveAsync(id, "a.bin", halfway, null, null, CancellationToken.None));

        Assert.Empty(finished!);
        Assert.False(File.Exists(Path.Combine(root, "a.bin")));
    }

    /// <summary>Everything gathered so far in uploads under <paramref name="root"/>.</summary>
    private static long Arrived(string root) =>
        Directory.Exists(Uploads(root))
            ? Directory.EnumerateFiles(Uploads(root), "*",
                    // Parts are kept in .parts, which is hidden, and still have to be counted.
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Sum(Size)
            : 0;

    /// <summary>
    /// How big a part is — or nothing, for one an upload gave up on and took away between its being
    /// listed and measured. Asked while uploads are still arriving, that is an ordinary moment.
    /// </summary>
    private static long Size(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception gone) when (gone is FileNotFoundException or DirectoryNotFoundException) { return 0; }
    }

    /// <summary>
    /// A file sent a piece at a time, handing over to whatever else is running between pieces, and
    /// asking <paramref name="before"/> first each time, with how much it has sent so far.
    /// </summary>
    private sealed class Trickle(long size, Func<long, Task> before) : Stream
    {
        private long _sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await before(_sent);
            await Task.Yield();
            var count = (int)Math.Min(buffer.Length, size - _sent);
            buffer.Span[..count].Fill(7);
            _sent += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Sending_a_file_again_replaces_what_arrived_of_it_before()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var id = await BeginAsync(member);
        (await SendAsync(member, id, "a.txt", "first try, longer")).EnsureSuccessStatusCode();
        (await SendAsync(member, id, "a.txt", "retry")).EnsureSuccessStatusCode();

        await FinishAsync(member, id);

        Assert.Equal("retry", await File.ReadAllTextAsync(Path.Combine(root, "a.txt")));
    }

    [Fact]
    public async Task Adding_the_same_files_again_picks_up_an_upload_whose_page_went_away()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        Directory.CreateDirectory(Path.Combine(root, "Trips"));
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        object[] holiday = [Described("Holiday/sea.jpg", "sea", then), Described("Holiday/day 1/map.pdf", "a map", then)];
        var first = await BeginSendingAsync(member, "Trips", holiday);
        Assert.Empty(first.Arrived);
        (await SendAsync(member, first.Id, "Holiday/sea.jpg", "sea", then.ToUnixTimeMilliseconds())).EnsureSuccessStatusCode();
        // Begun and given up on before anything arrived: nothing in it to keep, so nothing to offer.
        await BeginSendingAsync(member, "Trips", [Described("other.txt", "other", then)]);

        // The page goes away here. The next one is told what arrived, and where it was going.
        var unfinished = Assert.Single(await UnfinishedAsync(member));
        Assert.Equal(first.Id, unfinished.GetProperty("id").GetString());
        Assert.Equal("Trips", unfinished.GetProperty("destination").GetString());
        Assert.False(unfinished.GetProperty("merge").GetBoolean());
        Assert.Equal(["Holiday"], unfinished.GetProperty("names").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(1, unfinished.GetProperty("files").GetInt32());
        Assert.Equal(3, unfinished.GetProperty("bytes").GetInt64());
        // A file just arrived, so it still counts as arriving for a few seconds: the gap before the
        // next file isn't a reason to offer it to be thrown away. Adding the same files doesn't wait.
        Assert.True(unfinished.GetProperty("arriving").GetBoolean());
        Assert.True(unfinished.GetProperty("keptUntil").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddHours(23));
        // Nobody else's page is told of it.
        Assert.Empty(await UnfinishedAsync(admin));

        // The same files added again — even somewhere else — pick it up, and only the rest is sent.
        var again = await BeginSendingAsync(member, "", holiday);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(["Holiday/sea.jpg"], again.Arrived);
        (await SendAsync(member, again.Id, "Holiday/day 1/map.pdf", "a map", then.ToUnixTimeMilliseconds())).EnsureSuccessStatusCode();
        Assert.Equal([("Holiday", "Holiday")], await FinishAsync(member, again.Id, ""));

        Assert.Equal("sea", await File.ReadAllTextAsync(Path.Combine(root, "Holiday", "sea.jpg")));
        Assert.Equal("a map", await File.ReadAllTextAsync(Path.Combine(root, "Holiday", "day 1", "map.pdf")));
        Assert.Empty(await UnfinishedAsync(member));
    }

    [Fact]
    public async Task Only_the_same_files_pick_up_an_unfinished_upload()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var notes = Described("notes.txt", "notes", then);
        var first = await BeginSendingAsync(member, "", [notes]);
        (await SendAsync(member, first.Id, "notes.txt", "notes", then.ToUnixTimeMilliseconds())).EnsureSuccessStatusCode();

        // What arrived has to be among what's being sent, the same size and changed at the same time:
        // finishing it would otherwise add something nobody chose this time, or an older copy.
        foreach (var different in new object[][]
                 {
                     [Described("other.txt", "other", then)],
                     [Described("notes.txt", "notes, since changed", then)],
                     [Described("notes.txt", "notes", then.AddMinutes(5))],
                     [new { path = "notes.txt", bytes = 5 }],
                 })
        {
            var begun = await BeginSendingAsync(member, "", different);
            Assert.NotEqual(first.Id, begun.Id);
            Assert.Empty(begun.Arrived);
        }
        // Nor does a page that doesn't say what it's sending.
        Assert.NotEqual(first.Id, await BeginAsync(member));

        // One begun before uploads said where they were going can still be picked up, though not put
        // anywhere by itself.
        File.Delete(Path.Combine(Uploads(root), first.Id, ".upload.json"));
        var listed = Assert.Single(await UnfinishedAsync(member), upload => upload.GetProperty("id").GetString() == first.Id);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("destination").ValueKind);
        var picked = await BeginSendingAsync(member, "", [notes, Described("more.txt", "more", then)], merge: true);
        Assert.Equal(first.Id, picked.Id);
        Assert.Equal(["notes.txt"], picked.Arrived);
        // Picked up, it says where it's going now, and how.
        listed = Assert.Single(await UnfinishedAsync(member), upload => upload.GetProperty("id").GetString() == first.Id);
        Assert.Equal("", listed.GetProperty("destination").GetString());
        Assert.True(listed.GetProperty("merge").GetBoolean());
    }

    [Fact]
    public async Task An_upload_still_arriving_is_never_picked_up_by_another_page()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex()) { StillArrivingFor = TimeSpan.FromMilliseconds(400) };
        library.Initialize();
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        UploadFile[] files = [new("a.bin", 10, then.ToUnixTimeMilliseconds()), new("b.bin", 1000, then.ToUnixTimeMilliseconds())];
        var id = (await library.BeginUploadAsync("", 0, merge: false, files, CancellationToken.None)).Id;
        Assert.Equal(10, await library.ReceiveAsync(id, "a.bin", new MemoryStream(new byte[10]), 10, then, CancellationToken.None));
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arriving = library.ReceiveAsync(id, "b.bin", new Trickle(1000, async sent =>
        {
            if (sent > 0) return;
            holding.SetResult();
            await go.Task;
        }), 1000, then, CancellationToken.None);
        await holding.Task;

        // A page is still sending it — another one, or this one before it's noticed gone.
        Assert.True(Assert.Single(library.UnfinishedUploads(CancellationToken.None)).Arriving);
        var begun = await library.BeginUploadAsync("", 0, merge: false, files, CancellationToken.None);
        Assert.NotEqual(id, begun.Id);

        go.SetResult();
        await arriving;
        // Nothing is in flight, so the same files can be picked up at once. It still counts as
        // arriving for a moment, so another page doesn't offer to throw it away between files.
        Assert.True(library.UnfinishedUploads(CancellationToken.None).Single(upload => upload.Id == id).Arriving);
        Assert.Equal(id, (await library.BeginUploadAsync("", 0, merge: false, files, CancellationToken.None)).Id);
        await Task.Delay(TimeSpan.FromMilliseconds(700));
        Assert.False(library.UnfinishedUploads(CancellationToken.None).Single(upload => upload.Id == id).Arriving);
    }

    [Fact]
    public async Task A_file_nothing_more_arrives_for_is_given_up_on_so_it_can_be_sent_again()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex()) { StalledAfter = TimeSpan.FromMilliseconds(200) };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);

        // Some of it, then nothing at all: a connection gone without either end hearing.
        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            library.ReceiveAsync(id, "film.mov", new GoesQuiet(1024 * 1024), 2 * 1024 * 1024, null, CancellationToken.None));

        Assert.Equal("timeout", refused.Code);
        Assert.Contains("film.mov", refused.Message);
        // What arrived of it is gone, and so is its turn: it's sent again as if for the first time.
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Uploads(root), id, ".parts")));
        Assert.Empty(library.UnfinishedUploads(CancellationToken.None));
        Assert.Equal(10, await library.ReceiveAsync(id, "film.mov", new MemoryStream(new byte[10]), 10, null, CancellationToken.None));
    }

    /// <summary>A file of which <paramref name="sends"/> bytes arrive, and then nothing more until it's given up on.</summary>
    private sealed class GoesQuiet(long sends) : Stream
    {
        private long _sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= sends) await Task.Delay(Timeout.Infinite, cancellationToken);
            var count = (int)Math.Min(buffer.Length, sends - _sent);
            _sent += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Sends <paramref name="content"/> as the piece of a file <paramref name="size"/> bytes long that starts at <paramref name="offset"/>.</summary>
    private static Task<HttpResponseMessage> SendPieceAsync(
        HttpClient client, string id, string path, string content, long offset, long size, long? modified = null)
    {
        var query = $"path={Uri.EscapeDataString(path)}&offset={offset}&size={size}" + (modified is { } ms ? $"&modified={ms}" : "");
        var body = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync($"/api/uploads/{id}?{query}", body);
    }

    private static async Task<long> PieceArrivedAsync(HttpClient client, string id, string path, long size, long? modified = null) =>
        (await client.GetFromJsonAsync<JsonElement>(
            $"/api/uploads/{id}/piece?path={Uri.EscapeDataString(path)}&size={size}" + (modified is { } ms ? $"&modified={ms}" : "")))
        .GetProperty("bytes").GetInt64();

    [Fact]
    public async Task A_file_sent_in_pieces_keeps_what_arrived_when_a_piece_is_cut_off()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var id = await BeginAsync(member);
        const string notebook = "first piece|second piece|last";

        (await SendPieceAsync(member, id, "Recipes.enex", "first piece|", 0, notebook.Length, then)).EnsureSuccessStatusCode();
        Assert.Equal(12, await PieceArrivedAsync(member, id, "Recipes.enex", notebook.Length, then));
        // Out of sight until it's whole: finishing now would never place half of it.
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(Path.Combine(Uploads(root), id)), entry => !Path.GetFileName(entry).StartsWith('.'));

        // The second piece is cut off partway, as a dropped connection leaves it: what came before it is kept.
        using var library = new LibraryService(root, new MetadataIndex());
        library.Initialize();
        await Assert.ThrowsAsync<LibraryException>(() => library.ReceivePieceAsync(
            id, "Recipes.enex", new MemoryStream(Encoding.UTF8.GetBytes("second")), 13, DateTimeOffset.FromUnixTimeMilliseconds(then),
            12, notebook.Length, CancellationToken.None));
        Assert.Equal(18, await PieceArrivedAsync(member, id, "Recipes.enex", notebook.Length, then));
        // Sent again from where that piece starts, it's written over what arrived of it, not after it.
        (await SendPieceAsync(member, id, "Recipes.enex", "second piece|", 12, notebook.Length, then)).EnsureSuccessStatusCode();
        // The last piece arrives, and the answer is lost: sending it again finds the file whole.
        (await SendPieceAsync(member, id, "Recipes.enex", "last", 25, notebook.Length, then)).EnsureSuccessStatusCode();
        (await SendPieceAsync(member, id, "Recipes.enex", "last", 25, notebook.Length, then)).EnsureSuccessStatusCode();
        Assert.Equal(notebook.Length, await PieceArrivedAsync(member, id, "Recipes.enex", notebook.Length, then));

        await FinishAsync(member, id);
        Assert.Equal(notebook, await File.ReadAllTextAsync(Path.Combine(root, "Recipes.enex")));
        Assert.Equal(then, new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(root, "Recipes.enex"))).ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task A_piece_that_doesnt_follow_what_arrived_or_runs_past_the_end_is_refused()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var id = await BeginAsync(member);

        // Something is missing before it: sent from here, the file would have a hole in it.
        Assert.Equal(HttpStatusCode.Conflict, (await SendPieceAsync(member, id, "film.mov", "later", 10, 20)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendPieceAsync(member, id, "film.mov", "too long", 15, 20)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PutAsync($"/api/uploads/{id}?path=film.mov&offset=0", new ByteArrayContent([1]))).StatusCode);
        Assert.Equal(0, await PieceArrivedAsync(member, id, "film.mov", 20));

        await FinishAsync(member, id);
        Assert.False(File.Exists(Path.Combine(root, "film.mov")));
    }

    [Fact]
    public async Task Adding_the_same_file_again_carries_on_from_what_arrived_of_it()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        const string notebook = "the first half, the second half";
        object[] export = [Described("Notebook.enex", notebook, then)];
        var first = await BeginSendingAsync(member, "", export);
        (await SendPieceAsync(member, first.Id, "Notebook.enex", "the first half,", 0, notebook.Length, then.ToUnixTimeMilliseconds()))
            .EnsureSuccessStatusCode();

        // The page goes away. Added again, the same file picks the upload up, and says how far it got.
        var response = await member.PostAsJsonAsync("/api/uploads", new { destination = "", bytes = notebook.Length, files = export });
        response.EnsureSuccessStatusCode();
        var again = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(first.Id, again.GetProperty("id").GetString());
        Assert.Empty(again.GetProperty("arrived").EnumerateArray());
        var part = Assert.Single(again.GetProperty("partly").EnumerateArray());
        Assert.Equal("Notebook.enex", part.GetProperty("path").GetString());
        Assert.Equal(15, part.GetProperty("bytes").GetInt64());

        // A different version of the file — changed since — starts again rather than carrying on.
        var changed = await member.PostAsJsonAsync("/api/uploads",
            new { destination = "", bytes = notebook.Length, files = new[] { Described("Notebook.enex", notebook, then.AddDays(1)) } });
        Assert.NotEqual(first.Id, (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());

        (await SendPieceAsync(member, first.Id, "Notebook.enex", " the second half", 15, notebook.Length, then.ToUnixTimeMilliseconds()))
            .EnsureSuccessStatusCode();
        await FinishAsync(member, first.Id);
        Assert.Equal(notebook, await File.ReadAllTextAsync(Path.Combine(root, "Notebook.enex")));
    }

    [Fact]
    public async Task A_file_written_whole_but_never_moved_into_place_isnt_said_to_have_arrived()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        const string notebook = "every byte of it";
        object[] export = [Described("Notebook.enex", notebook, then)];
        var id = (await BeginSendingAsync(member, "", export)).Id;
        // Every byte written, and then the request stopped — or Uncloud restarted — before it was moved into place.
        var parts = Directory.CreateDirectory(Path.Combine(Uploads(root), id, ".parts")).FullName;
        await File.WriteAllTextAsync(Path.Combine(parts, LibraryService.PieceName("Notebook.enex", notebook.Length, then)), notebook);

        // Said to be all there, the page would never send the last of it, and finishing would lose it.
        Assert.Equal(notebook.Length - 1, await PieceArrivedAsync(member, id, "Notebook.enex", notebook.Length, then.ToUnixTimeMilliseconds()));
        var response = await member.PostAsJsonAsync("/api/uploads", new { destination = "", bytes = notebook.Length, files = export });
        var part = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("partly").EnumerateArray());
        Assert.Equal(notebook.Length - 1, part.GetProperty("bytes").GetInt64());

        // Its last byte sent again moves it into place.
        (await SendPieceAsync(member, id, "Notebook.enex", "t", notebook.Length - 1, notebook.Length, then.ToUnixTimeMilliseconds()))
            .EnsureSuccessStatusCode();
        Assert.Equal(notebook.Length, await PieceArrivedAsync(member, id, "Notebook.enex", notebook.Length, then.ToUnixTimeMilliseconds()));
        await FinishAsync(member, id);
        Assert.Equal(notebook, await File.ReadAllTextAsync(Path.Combine(root, "Notebook.enex")));
    }

    [Fact]
    public async Task Adding_what_arrived_keeps_the_start_of_a_file_sent_in_pieces_for_adding_it_again()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var ms = then.ToUnixTimeMilliseconds();
        const string notebook = "the first half, the second half";
        object[] both = [Described("notes.txt", "notes", then), Described("Notebook.enex", notebook, then)];
        var id = (await BeginSendingAsync(member, "", both)).Id;
        (await SendAsync(member, id, "notes.txt", "notes", ms)).EnsureSuccessStatusCode();
        (await SendPieceAsync(member, id, "Notebook.enex", "the first half,", 0, notebook.Length, ms)).EnsureSuccessStatusCode();

        // Listed for another page with what of which file arrived, not just the whole files.
        var listed = Assert.Single(await UnfinishedAsync(member));
        Assert.Equal(["Notebook.enex", "notes.txt"], listed.GetProperty("names").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(1, listed.GetProperty("files").GetInt32());
        Assert.Equal(1, listed.GetProperty("partly").GetInt32());
        Assert.Equal(15, listed.GetProperty("partlyBytes").GetInt64());

        // "Add what arrived": the whole file goes in; the start of the other isn't thrown away with the rest.
        Assert.Equal([("notes.txt", "notes.txt")], await FinishAsync(member, id));
        Assert.False(File.Exists(Path.Combine(root, "Notebook.enex")));
        var left = Assert.Single(await UnfinishedAsync(member));
        Assert.Equal(id, left.GetProperty("id").GetString());
        Assert.Equal(["Notebook.enex"], left.GetProperty("names").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(0, left.GetProperty("files").GetInt32());
        Assert.Equal(15, left.GetProperty("partlyBytes").GetInt64());

        // Added again, it carries on from there, and once it's in, nothing of the upload is left.
        var again = await member.PostAsJsonAsync("/api/uploads",
            new { destination = "", bytes = notebook.Length, files = new[] { Described("Notebook.enex", notebook, then) } });
        var begun = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, begun.GetProperty("id").GetString());
        Assert.Equal(15, Assert.Single(begun.GetProperty("partly").EnumerateArray()).GetProperty("bytes").GetInt64());
        (await SendPieceAsync(member, id, "Notebook.enex", " the second half", 15, notebook.Length, ms)).EnsureSuccessStatusCode();
        await FinishAsync(member, id);
        Assert.Equal(notebook, await File.ReadAllTextAsync(Path.Combine(root, "Notebook.enex")));
        Assert.Empty(await UnfinishedAsync(member));
        Assert.False(Directory.Exists(Path.Combine(Uploads(root), id)));
    }

    [Fact]
    public async Task A_file_changed_since_its_pieces_began_takes_the_place_of_what_arrived_of_it()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var then = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var id = await BeginAsync(member);
        (await SendPieceAsync(member, id, "Notebook.enex", "an older export", 0, 40, then)).EnsureSuccessStatusCode();

        // Exported again since, so a different size and time: it starts again, and the old start goes.
        (await SendPieceAsync(member, id, "Notebook.enex", "newer", 0, 30, then + 86_400_000)).EnsureSuccessStatusCode();

        var listed = Assert.Single(await UnfinishedAsync(member));
        Assert.Equal(1, listed.GetProperty("partly").GetInt32());
        Assert.Equal(5, listed.GetProperty("partlyBytes").GetInt64());
        Assert.Equal(0, await PieceArrivedAsync(member, id, "Notebook.enex", 40, then));
    }

    [Fact]
    public async Task An_earlier_try_at_a_piece_still_waiting_on_its_connection_gives_way_to_the_next()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        // Long enough that the test would time out waiting for the earlier try to give up by itself.
        using var library = new LibraryService(root, new MetadataIndex()) { StalledAfter = TimeSpan.FromMinutes(5) };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);

        // Some of it, then nothing: the connection went without this end hearing. The page gave up on it.
        var earlier = library.ReceivePieceAsync(id, "film.mov", new GoesQuiet(1024 * 1024), 4 * 1024 * 1024, null,
            0, 4 * 1024 * 1024, CancellationToken.None);
        await WaitUntil(() => library.PieceArrived(id, "film.mov", 4 * 1024 * 1024, null) > 0);

        var whole = new byte[4 * 1024 * 1024];
        whole.AsSpan().Fill(9);
        var sent = library.ReceivePieceAsync(id, "film.mov", new MemoryStream(whole), whole.Length, null, 0, whole.Length, CancellationToken.None);
        Assert.Same(sent, await Task.WhenAny(sent, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.Equal(whole.Length, await sent);
        await Assert.ThrowsAnyAsync<Exception>(() => earlier);

        await library.FinishUploadAsync(id, "", merge: false, CancellationToken.None);
        Assert.Equal(whole, await File.ReadAllBytesAsync(Path.Combine(root, "film.mov")));
    }

    /// <summary>
    /// Writes <paramref name="total"/> bytes of <paramref name="value"/>, a buffer at a time, then says so
    /// through <paramref name="holding"/> and waits. It's asked for more only once the last of it has
    /// been written, so from then on nothing of it is still being written. The wait doesn't notice the
    /// request being cancelled, so the try keeps its turn until the test lets it go.
    /// </summary>
    private sealed class WriteThenHold(int total, byte value, Task hold, TaskCompletionSource holding) : Stream
    {
        private int _sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent < total)
            {
                var count = Math.Min(buffer.Length, total - _sent);
                buffer.Span[..count].Fill(value);
                _sent += count;
                return count;
            }
            holding.TrySetResult();
            await hold;
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_piece_try_that_has_already_given_way_doesnt_cut_the_file_back()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName;
        using var library = new LibraryService(root, new MetadataIndex()) { StalledAfter = TimeSpan.FromMinutes(5) };
        library.Initialize();
        var id = await library.BeginUploadAsync("", 0, CancellationToken.None);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int kept = 200_000;
        const int size = kept + 1000;

        // Most of the file, then it waits — still holding its turn, even once a newer try has asked it to stop.
        var first = library.ReceivePieceAsync(id, "film.mov", new WriteThenHold(kept, 7, hold.Task, holding), null, null,
            0, size, CancellationToken.None);
        // All of it written before the newer tries ask it to stop: asked while it's still writing, it
        // stops there instead, which is a different story from this one.
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(20));

        // Two newer tries queue behind it. The first of those gets the turn only to find the other already
        // waiting, so it has given way: it must stop before cutting the file back to its own start.
        var overtaken = library.ReceivePieceAsync(id, "film.mov", new MemoryStream(new byte[50]), 50, null,
            0, size, CancellationToken.None);
        var rest = new byte[1000];
        rest.AsSpan().Fill(8);
        var carriedOn = library.ReceivePieceAsync(id, "film.mov", new MemoryStream(rest), rest.Length, null,
            kept, size, CancellationToken.None);
        // Both are waiting their turn already: each asks for it before its first await.
        hold.SetResult();

        Assert.Equal(kept, await first);
        var stopped = await Assert.ThrowsAsync<LibraryException>(() => overtaken);
        Assert.Equal("timeout", stopped.Code);
        Assert.Equal(rest.Length, await carriedOn);
        await library.FinishUploadAsync(id, "", merge: false, CancellationToken.None);
        var saved = await File.ReadAllBytesAsync(Path.Combine(root, "film.mov"));
        Assert.Equal(size, saved.Length);
        Assert.All(saved[..kept], b => Assert.Equal(7, b));
        Assert.All(saved[kept..], b => Assert.Equal(8, b));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task An_upload_nobody_finished_is_cleared_away_after_a_day()
    {
        var (app, admin, _, member, root) = await StartAsync();
        using var __ = app;
        using var ___ = admin;
        using var ____ = member;
        var abandoned = await BeginAsync(member);
        (await SendAsync(member, abandoned, "a.txt", "a")).EnsureSuccessStatusCode();
        var recent = await BeginAsync(member);
        Directory.SetLastWriteTimeUtc(Path.Combine(Uploads(root), abandoned),
            DateTime.UtcNow - LibraryService.KeepAbandonedUploadsFor - TimeSpan.FromMinutes(1));

        await BeginAsync(member);

        Assert.False(Directory.Exists(Path.Combine(Uploads(root), abandoned)));
        Assert.True(Directory.Exists(Path.Combine(Uploads(root), recent)));
    }

    public void Dispose() => Directory.Delete(_temporary, recursive: true);
}
