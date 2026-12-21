using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Providers;

namespace Homebase.Tests;

/// <summary>
/// Photos and videos backed up from a phone. The phone may delete its own once they're here, so what these are about is
/// that nothing is said to be here that isn't, nothing that's here is written over, and one sent again isn't kept twice.
/// </summary>
public sealed class CameraRollTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    private static readonly DateTimeOffset Snow = new(2026, 12, 19, 18, 30, 5, 250, TimeSpan.Zero);
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    public CameraRollTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _config = Path.Combine(_temporary, "Config");
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private sealed class StandIn : IImageConverter
    {
        public int Made;
        public bool Available => true;
        public async Task ConvertAsync(string source, string destination, int longestSide, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Made);
            await File.WriteAllTextAsync(destination, "small " + await File.ReadAllTextAsync(source, cancellationToken), cancellationToken);
        }
    }

    private async Task<(TestHost App, HttpClient Phone, string Root)> StartAsync(IImageConverter? images = null)
    {
        var app = new TestHost(_config, images: images);
        var phone = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(phone, _host);
        return (app, phone, await TestHost.UserRootAsync(phone));
    }

    /// <summary>A photo as the phone has it.</summary>
    private sealed record Photo(string Id, DateTimeOffset? Taken, (string Name, string Content)[] Files, byte[]? Thumbnail = null, int? Seconds = null, bool IncludeHash = true)
    {
        public object Said => new
        {
            id = Id, taken = Taken?.ToUnixTimeMilliseconds(),
            files = Files.Select(file => new { name = file.Name, bytes = Encoding.UTF8.GetByteCount(file.Content), sha256 = IncludeHash ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file.Content))) : null }),
            thumbnail = Thumbnail is null ? null : Convert.ToBase64String(Thumbnail), seconds = Seconds
        };
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static Photo One(string name, string content, DateTimeOffset? taken = null) => new(NewId(), taken ?? Snow, [(name, content)]);

    private static async Task<JsonElement[]> AskAsync(HttpClient phone, string what, params Photo[] photos)
    {
        var response = await phone.PostAsJsonAsync($"/api/photos/{what}", new { photos = photos.Select(photo => photo.Said) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("photos").EnumerateArray().ToArray();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient phone, Photo photo, int file = 0, int offset = 0, int? count = null)
    {
        var (name, content) = photo.Files[file];
        var bytes = Encoding.UTF8.GetBytes(content);
        var body = new ByteArrayContent(bytes, offset, count ?? bytes.Length - offset);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return phone.PutAsync($"/api/photos/{photo.Id}?name={Uri.EscapeDataString(name)}&offset={offset}&size={bytes.Length}"
            + (photo.Taken is { } taken ? $"&taken={taken.ToUnixTimeMilliseconds()}" : ""), body);
    }

    /// <summary>Backs photos up as the app does, sending only what it's told isn't here, and says where each went.</summary>
    private static async Task<string[]> BackUpAsync(HttpClient phone, params Photo[] photos)
    {
        var begun = await AskAsync(phone, "begin", photos);
        for (var i = 0; i < photos.Length; i++)
        {
            if (begun[i].GetProperty("here").GetBoolean()) continue;
            for (var file = 0; file < photos[i].Files.Length; file++)
            {
                var arrived = begun[i].GetProperty("arrived")[file].GetInt32();
                if (arrived < Encoding.UTF8.GetByteCount(photos[i].Files[file].Content))
                    (await PutAsync(phone, photos[i], file, arrived)).EnsureSuccessStatusCode();
            }
        }
        return (await AskAsync(phone, "finish", photos)).Select(kept => kept.GetProperty("path").GetString() ?? "nowhere").ToArray();
    }

    private static async Task<JsonElement[]> RollAsync(HttpClient phone) =>
        (await phone.GetFromJsonAsync<JsonElement>("/api/photos")).GetProperty("photos").EnumerateArray().ToArray();

    private static string[] Roll(string root) => Directory.Exists(Path.Combine(root, "Camera roll"))
        ? Directory.GetFiles(Path.Combine(root, "Camera roll"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path)).Order(StringComparer.Ordinal).ToArray()
        : [];

    [Fact]
    public async Task A_photo_goes_in_the_folder_for_its_year_dated_when_it_was_taken_and_only_once_all_of_it_is_here()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var photo = One("IMG_1234.HEIC", "snowman");

        Assert.True((await phone.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("photos").GetBoolean());
        Assert.False((await AskAsync(phone, "begin", photo))[0].GetProperty("here").GetBoolean());
        (await PutAsync(phone, photo)).EnsureSuccessStatusCode();
        // It has arrived, but it's nowhere anybody looks, and isn't an upload for a page to pick up.
        Assert.Empty(Roll(root));
        Assert.Empty(await RollAsync(phone));
        Assert.Empty((await phone.GetFromJsonAsync<JsonElement>("/api/uploads")).EnumerateArray());

        Assert.Equal("Camera roll/2026/IMG_1234.HEIC", (await AskAsync(phone, "finish", photo))[0].GetProperty("path").GetString());
        var kept = new FileInfo(Path.Combine(root, "Camera roll", "2026", "IMG_1234.HEIC"));
        Assert.Equal("snowman", await File.ReadAllTextAsync(kept.FullName));
        Assert.True((kept.LastWriteTimeUtc - Snow.UtcDateTime).Duration() < TimeSpan.FromSeconds(1));
        var listed = Assert.Single(await RollAsync(phone));
        Assert.Equal("Camera roll/2026/IMG_1234.HEIC", listed.GetProperty("path").GetString());
        Assert.Equal("photo", listed.GetProperty("kind").GetString());
        Assert.Equal(Snow.ToUnixTimeMilliseconds(), listed.GetProperty("taken").GetInt64(), 1000d);
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, ".homebase", "uploads")));
    }

    [Fact]
    public async Task One_sent_again_is_the_one_that_is_here_even_from_an_app_that_remembers_nothing()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var photo = One("IMG_1234.HEIC", "snowman");
        await BackUpAsync(phone, photo);

        // The answer was lost, and finishing is asked for again.
        Assert.Equal("Camera roll/2026/IMG_1234.HEIC", (await AskAsync(phone, "finish", photo))[0].GetProperty("path").GetString());
        // The app was installed again, and has its own new name for it.
        var again = photo with { Id = NewId() };
        Assert.True((await AskAsync(phone, "begin", again))[0].GetProperty("here").GetBoolean());
        Assert.Equal(["Camera roll/2026/IMG_1234.HEIC"], await BackUpAsync(phone, again));
        // All of it sent again anyway, before asking.
        await AskAsync(phone, "begin", One("IMG_9.HEIC", "other"));
        Assert.Single(Roll(root));
    }

    [Fact]
    public async Task Same_name_size_and_date_do_not_prove_the_same_contents()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var first = new Photo(NewId(), null, [("a.jpg", "one")]);
        var second = new Photo(NewId(), null, [("a.jpg", "two")]);
        await BackUpAsync(phone, first);
        Assert.False((await AskAsync(phone, "begin", second))[0].GetProperty("here").GetBoolean());
        Assert.Equal(["Camera roll/Undated/a 2.jpg"], await BackUpAsync(phone, second));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/Undated/a.jpg")));
        Assert.Equal("two", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/Undated/a 2.jpg")));
        Assert.Equal(["Camera roll/Undated/a 2.jpg"], await BackUpAsync(phone, second with { Id = NewId(), Files = [("A.JPG", "two")] }));

        // A client without hashes has to send the contents before they can be compared.
        var older = second with { Id = NewId(), IncludeHash = false };
        Assert.False((await AskAsync(phone, "begin", older))[0].GetProperty("here").GetBoolean());
        Assert.Equal(["Camera roll/Undated/a 2.jpg"], await BackUpAsync(phone, older));
        Assert.Equal(2, Roll(root).Length);
    }

    [Fact]
    public async Task A_staged_file_with_the_wrong_hash_is_not_acknowledged_and_can_be_retried()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var photo = One("a.jpg", "one");
        await AskAsync(phone, "begin", photo);
        (await PutAsync(phone, photo with { Files = [("a.jpg", "two")] })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await AskAsync(phone, "finish", photo))[0].GetProperty("path").ValueKind);
        Assert.Empty(Roll(root));
        Assert.Equal(["Camera roll/2026/a.jpg"], await BackUpAsync(phone, photo));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/2026/a.jpg")));
    }

    [Fact]
    public async Task A_name_that_is_taken_is_never_written_over_and_a_Live_Photo_keeps_its_two_files_together()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        // The camera's numbering has gone round, twice, the same size each time.
        var first = One("IMG_0001.HEIC", "first!");
        var second = One("IMG_0001.HEIC", "second", Snow.AddDays(-30));
        var live = new Photo(NewId(), Snow.AddDays(-60), [("IMG_0001.HEIC", "third!"), ("IMG_0001.MOV", "moving")]);
        Assert.Equal(["Camera roll/2026/IMG_0001.HEIC", "Camera roll/2026/IMG_0001 2.HEIC", "Camera roll/2026/IMG_0001 3.HEIC"],
            await BackUpAsync(phone, first, second, live));

        Assert.Equal(["Camera roll/2026/IMG_0001 2.HEIC", "Camera roll/2026/IMG_0001 3.HEIC", "Camera roll/2026/IMG_0001 3.MOV", "Camera roll/2026/IMG_0001.HEIC"], Roll(root));
        Assert.Equal("first!", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/2026/IMG_0001.HEIC")));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/2026/IMG_0001 2.HEIC")));
        // Its moment isn't a video of its own, and everything's the last taken first.
        Assert.Equal([("Camera roll/2026/IMG_0001.HEIC", "photo"), ("Camera roll/2026/IMG_0001 2.HEIC", "photo"), ("Camera roll/2026/IMG_0001 3.HEIC", "live")],
            (await RollAsync(phone)).Select(photo => (photo.GetProperty("path").GetString()!, photo.GetProperty("kind").GetString()!)));

        // Each is still known for itself, and one with other capitals in its name isn't put where a Mac has one place for both.
        foreach (var photo in new[] { first, second, live })
            Assert.True((await AskAsync(phone, "begin", photo with { Id = NewId() }))[0].GetProperty("here").GetBoolean());
        Assert.Equal(["Camera roll/2026/img_0001 4.heic"], await BackUpAsync(phone, One("img_0001.heic", "fourth", Snow.AddDays(-90))));
    }

    [Fact]
    public async Task A_video_of_the_same_name_from_another_day_is_not_taken_for_a_photos_moment()
    {
        var (app, phone, _) = await StartAsync();
        using var __ = app;
        await BackUpAsync(phone, One("IMG_0007.JPG", "photo"), One("IMG_0007.MOV", "video", Snow.AddDays(-3)));
        Assert.Equal(["photo", "video"], (await RollAsync(phone)).Select(photo => photo.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task One_that_stopped_partway_carries_on_and_is_never_kept_in_part()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var live = new Photo(NewId(), Snow, [("IMG_0002.HEIC", "a picture"), ("IMG_0002.MOV", "a long moment")]);
        await AskAsync(phone, "begin", live);
        (await PutAsync(phone, live)).EnsureSuccessStatusCode();
        (await PutAsync(phone, live, 1, 0, 6)).EnsureSuccessStatusCode();

        Assert.Equal(JsonValueKind.Null, (await AskAsync(phone, "finish", live))[0].GetProperty("path").ValueKind);
        Assert.Empty(Roll(root));

        var begun = (await AskAsync(phone, "begin", live))[0];
        Assert.Equal([9, 6], begun.GetProperty("arrived").EnumerateArray().Select(bytes => bytes.GetInt32()));
        Assert.Equal(["Camera roll/2026/IMG_0002.HEIC"], await BackUpAsync(phone, live));
        Assert.Equal("a long moment", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll/2026/IMG_0002.MOV")));
    }

    [Fact]
    public async Task One_never_begun_or_thrown_away_is_not_said_to_be_here()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var photo = One("IMG_0003.HEIC", "never sent");
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(phone, photo)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await AskAsync(phone, "finish", photo))[0].GetProperty("path").ValueKind);
        Assert.Empty(Roll(root));
    }

    [Fact]
    public async Task A_page_adding_the_same_file_does_not_take_over_what_a_phone_is_sending()
    {
        var (app, phone, _) = await StartAsync();
        using var __ = app;
        var photo = One("IMG_0004.HEIC", "being sent");
        await AskAsync(phone, "begin", photo);
        (await PutAsync(phone, photo)).EnsureSuccessStatusCode();
        var upload = await phone.PostAsJsonAsync("/api/uploads", new
        {
            destination = "", bytes = 10, files = new[] { new { path = "IMG_0004.HEIC", bytes = 10, modified = Snow.ToUnixTimeMilliseconds() } }
        });
        Assert.NotEqual(photo.Id, (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString());
        Assert.Equal(["Camera roll/2026/IMG_0004.HEIC"], await BackUpAsync(phone, photo));
    }

    [Fact]
    public async Task Old_and_undated_photos_and_awkward_names_are_kept_too()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var scan = One("Grandma.jpg", "scanned", new DateTimeOffset(1952, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var undated = new Photo(NewId(), null, [("saved.png", "no date")]);
        var awkward = One("../.hidden:a/b.JPG", "awkward");
        var untitled = One(".JPG", "untitled");
        Assert.Equal(["Camera roll/1952/Grandma.jpg", "Camera roll/Undated/saved.png", "Camera roll/2026/hidden a b.JPG", "Camera roll/2026/JPG.JPG"],
            (await BackUpAsync(phone, scan, undated, awkward, untitled with { Files = [("JPG.JPG", "untitled")] })));
        Assert.True((await AskAsync(phone, "begin", scan with { Id = NewId() }))[0].GetProperty("here").GetBoolean());
        Assert.True((await AskAsync(phone, "begin", undated with { Id = NewId() }))[0].GetProperty("here").GetBoolean());
        Assert.Equal(4, Roll(root).Length);

        // A web page isn't a photo, whatever it's sent as, and nor are two files that don't go together.
        foreach (var wrong in new[] { One("page.html", "<script>"), new Photo(NewId(), Snow, [("a.jpg", "a"), ("b.mov", "b")]), One("a.jpg", "a") with { Id = "../../etc" } })
            Assert.False((await phone.PostAsJsonAsync("/api/photos/begin", new { photos = new[] { wrong.Said } })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Each_persons_camera_roll_is_their_own()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        using var other = await app.AddUserAsync(phone, "bo");
        var photo = One("IMG_0005.HEIC", "private") with { Thumbnail = Jpeg };
        await AskAsync(phone, "begin", photo);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(other, photo)).StatusCode);
        await BackUpAsync(phone, photo);

        Assert.Empty(await RollAsync(other));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/photos/thumbnail?path=Camera%20roll/2026/IMG_0005.HEIC")).StatusCode);
        Assert.False((await AskAsync(other, "begin", photo))[0].GetProperty("here").GetBoolean());
        using var nobody = app.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/api/photos")).StatusCode);
        Assert.Single(Roll(root));
    }

    [Fact]
    public async Task A_thumbnail_is_the_one_the_phone_sent_or_one_made_here_and_a_video_says_how_long_it_is()
    {
        var images = new StandIn();
        var (app, phone, root) = await StartAsync(images);
        using var _ = app;
        await BackUpAsync(phone,
            One("IMG_0010.MOV", "video") with { Thumbnail = Jpeg, Seconds = 42 },
            One("IMG_0011.HEIC", "sent with", Snow.AddMinutes(-1)) with { Thumbnail = Jpeg },
            One("IMG_0012.HEIC", "sent without", Snow.AddMinutes(-2)) with { Thumbnail = "<script>"u8.ToArray() },
            One("IMG_0013.MOV", "a video without", Snow.AddMinutes(-3)));
        async Task<HttpResponseMessage> Small(string name) => await phone.GetAsync($"/api/photos/thumbnail?path=Camera%20roll/2026/{name}");

        Assert.Equal([42, null, null, null], (await RollAsync(phone)).Select(photo => photo.TryGetProperty("seconds", out var seconds) ? seconds.GetInt32() : (int?)null));
        foreach (var name in new[] { "IMG_0010.MOV", "IMG_0011.HEIC" })
        {
            var small = await Small(name);
            Assert.Equal("image/jpeg", small.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Jpeg, await small.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(0, images.Made);
        Assert.Equal("small sent without", await (await Small("IMG_0012.HEIC")).Content.ReadAsStringAsync());
        Assert.Equal("small sent without", await (await Small("IMG_0012.HEIC")).Content.ReadAsStringAsync());
        Assert.Equal(1, images.Made);
        Assert.Equal(HttpStatusCode.NotFound, (await Small("IMG_0013.MOV")).StatusCode);

        // Only of the camera roll, and by no way out of it.
        await File.WriteAllTextAsync(Path.Combine(root, "elsewhere.jpg"), "elsewhere");
        Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync("/api/photos/thumbnail?path=elsewhere.jpg")).StatusCode);
        Assert.False((await phone.GetAsync("/api/photos/thumbnail?path=Camera%20roll/../elsewhere.jpg")).IsSuccessStatusCode);

        // Moved, it still has its own.
        (await phone.PostAsJsonAsync("/api/files/rename", new { path = "Camera roll/2026/IMG_0010.MOV", name = "Snow day.MOV" })).EnsureSuccessStatusCode();
        Assert.Equal(Jpeg, await (await Small("Snow%20day.MOV")).Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_link_in_place_of_a_thumbnail_is_not_followed()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        await BackUpAsync(phone, One("IMG_0040.HEIC", "photo") with { Thumbnail = Jpeg }, One("IMG_0041.MOV", "video", Snow.AddDays(-1)) with { Thumbnail = Jpeg, Seconds = 5 });
        var elsewhere = Path.Combine(_temporary, "elsewhere.jpg");
        await File.WriteAllTextAsync(elsewhere, "somebody else's");
        var changed = File.GetLastWriteTimeUtc(elsewhere);
        foreach (var file in Directory.GetFiles(Path.Combine(root, ".homebase", PhotoThumbnails.FolderName)))
        {
            File.Delete(file);
            File.CreateSymbolicLink(file, elsewhere);
        }
        foreach (var name in new[] { "IMG_0040.HEIC", "IMG_0041.MOV" })
        {
            var small = await phone.GetAsync($"/api/photos/thumbnail?path=Camera%20roll/2026/{name}");
            Assert.False(small.IsSuccessStatusCode);
            Assert.DoesNotContain("somebody else's", await small.Content.ReadAsStringAsync());
        }
        // Nor is what it leads to touched as they're looked over.
        Assert.Equal(2, (await RollAsync(phone)).Length);
        Assert.Equal(changed, File.GetLastWriteTimeUtc(elsewhere));
    }

    [Fact]
    public async Task Distinct_videos_with_equal_size_and_capture_time_have_their_own_thumbnail_and_duration()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        byte[] otherJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 4, 5, 6];
        await BackUpAsync(phone, One("a.mov", "one") with { Thumbnail = Jpeg, Seconds = 10 },
            One("b.mov", "two") with { Thumbnail = otherJpeg, Seconds = 20 });
        var listed = await RollAsync(phone);
        Assert.Equal([10, 20], listed.Select(photo => photo.GetProperty("seconds").GetInt32()));
        Assert.Equal(Jpeg, await phone.GetByteArrayAsync("/api/photos/thumbnail?path=Camera%20roll/2026/a.mov"));
        Assert.Equal(otherJpeg, await phone.GetByteArrayAsync("/api/photos/thumbnail?path=Camera%20roll/2026/b.mov"));
        // Renaming the first file still finds its own content, despite the other candidate.
        File.Move(Path.Combine(root, "Camera roll/2026/a.mov"), Path.Combine(root, "Camera roll/2026/renamed.mov"));
        Assert.Equal(Jpeg, await phone.GetByteArrayAsync("/api/photos/thumbnail?path=Camera%20roll/2026/renamed.mov"));
        Assert.Equal([20, 10], (await RollAsync(phone)).Select(photo => photo.GetProperty("seconds").GetInt32()));
    }

    [Fact]
    public async Task Listing_the_camera_roll_never_reads_the_photos_in_it_even_once_they_have_been_moved()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        await BackUpAsync(phone, One("IMG_0050.MOV", "a video") with { Thumbnail = Jpeg, Seconds = 42 },
            One("IMG_0051.HEIC", "a photo", Snow.AddDays(-1)) with { Thumbnail = Jpeg });
        // What's known of them is by where they are, so of these nothing is.
        Directory.Move(Path.Combine(root, "Camera roll", "2026"), Path.Combine(root, "Camera roll", "Winter"));
        var held = Roll(root).Select(path => new FileStream(Path.Combine(root, path), FileMode.Open, FileAccess.ReadWrite, FileShare.None)).ToArray();
        try
        {
            Assert.All(Roll(root), path => Assert.Throws<IOException>(() => File.ReadAllText(Path.Combine(root, path))));
            Assert.Equal([42, null], (await RollAsync(phone)).Select(photo => photo.TryGetProperty("seconds", out var seconds) ? seconds.GetInt32() : (int?)null));
        }
        finally { foreach (var file in held) file.Dispose(); }
        // Nor does looking the small pictures over take theirs away.
        foreach (var name in new[] { "IMG_0050.MOV", "IMG_0051.HEIC" })
            Assert.Equal(Jpeg, await phone.GetByteArrayAsync($"/api/photos/thumbnail?path=Camera%20roll/Winter/{name}"));
    }

    [Fact]
    public async Task One_that_is_here_is_known_whatever_else_has_its_name_and_is_not_read_again()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var live = new Photo(NewId(), Snow, [("IMG_0060.HEIC", "a picture"), ("IMG_0060.MOV", "its moment")]);
        await BackUpAsync(phone, live);
        // A JPEG made of it in Finder, and another app's notes on it.
        await File.WriteAllTextAsync(Path.Combine(root, "Camera roll/2026/IMG_0060.jpg"), "converted");
        await File.WriteAllTextAsync(Path.Combine(root, "Camera roll/2026/IMG_0060.xmp"), "notes");
        var held = new[] { "HEIC", "MOV" }.Select(ending =>
            new FileStream(Path.Combine(root, $"Camera roll/2026/IMG_0060.{ending}"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)).ToArray();
        try
        {
            Assert.Throws<IOException>(() => File.ReadAllText(held[0].Name));
            Assert.True((await AskAsync(phone, "begin", live with { Id = NewId() }))[0].GetProperty("here").GetBoolean());
        }
        finally { foreach (var file in held) file.Dispose(); }
        Assert.Equal(["Camera roll/2026/IMG_0060.HEIC"], await BackUpAsync(phone, live with { Id = NewId() }));
        Assert.Equal(4, Roll(root).Length);
        // Without all of it there, it goes under a name of its own.
        File.Delete(Path.Combine(root, "Camera roll/2026/IMG_0060.MOV"));
        Assert.Equal(["Camera roll/2026/IMG_0060 2.HEIC"], await BackUpAsync(phone, live with { Id = NewId() }));
    }

    [Fact]
    public async Task A_thumbnail_goes_a_while_after_its_photo_does()
    {
        var root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Alone")).FullName);
        using var library = new LibraryService(root, new MetadataIndex());
        library.Initialize();
        PhonePhoto[] photos = [new(NewId(), Snow.ToUnixTimeMilliseconds(), [new PhoneFile("a.jpg", 3)], Convert.ToBase64String(Jpeg)),
            new(NewId(), Snow.AddHours(1).ToUnixTimeMilliseconds(), [new PhoneFile("b.jpg", 3)], Convert.ToBase64String(Jpeg))];
        await library.BeginPhotosAsync(photos, default);
        foreach (var photo in photos)
            await library.ReceivePhotoAsync(photo.Id, photo.Files![0].Name, new MemoryStream("abc"u8.ToArray()), 3, photo.Taken, 0, 3, default);
        await library.KeepPhotosAsync(photos, default);
        var folder = Path.Combine(root, ".homebase", PhotoThumbnails.FolderName);
        Assert.Equal(2, Directory.GetFiles(folder).Length);

        void Tidy() => new PhotoThumbnails(new StandIn(), Microsoft.Extensions.Logging.Abstractions.NullLogger<PhotoThumbnails>.Instance)
            .Tidy(root, library.CameraRoll(default));
        File.Move(Path.Combine(root, "Camera roll/2026/a.jpg"), Path.Combine(root, "a.jpg"));
        Tidy();
        // Kept while it could still be put back, and counted from when it was found gone, not from when it was made.
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        foreach (var file in Directory.GetFiles(folder))
            if (File.GetLastWriteTimeUtc(file).Year > 2000) File.SetLastWriteTimeUtc(file, DateTime.UtcNow - PhotoThumbnails.KeepAfter - TimeSpan.FromHours(1));
        Tidy();
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task The_camera_roll_is_only_sent_again_once_it_has_changed()
    {
        var (app, phone, _) = await StartAsync();
        using var __ = app;
        await BackUpAsync(phone, One("IMG_0020.HEIC", "one"));
        var tag = (await phone.GetAsync("/api/photos")).Headers.ETag!;

        async Task<HttpResponseMessage> Again()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/photos");
            request.Headers.IfNoneMatch.Add(tag);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            return await phone.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.NotModified, (await Again()).StatusCode);
        await BackUpAsync(phone, One("IMG_0021.HEIC", "two"));
        var changed = await Again();
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("gzip", changed.Content.Headers.ContentEncoding.Single());
        await using var small = new GZipStream(await changed.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        Assert.Equal(2, (await JsonSerializer.DeserializeAsync<JsonElement>(small)).GetProperty("photos").GetArrayLength());
    }

    [Fact]
    public async Task Files_put_back_from_a_backup_are_said_to_be_another_copy_and_unusual_kinds_of_picture_are_kept()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        async Task<string?> Mark() => (await phone.GetFromJsonAsync<JsonElement>("/api/photos")).GetProperty("library").GetString();
        var mark = await Mark();
        Assert.Equal(["Camera roll/2026/Scan.jxl", "Camera roll/2026/Art.PSD"], await BackUpAsync(phone, One("Scan.jxl", "a"), One("Art.PSD", "b")));
        Assert.Equal(["photo", "photo"], (await RollAsync(phone)).Select(photo => photo.GetProperty("kind").GetString()));
        Assert.Equal(mark, await Mark());
        foreach (var operation in new[] { "begin", "finish" })
        {
            var response = await phone.PostAsJsonAsync($"/api/photos/{operation}", new { photos = new[] { One("Scan.jxl", "a").Said } });
            response.EnsureSuccessStatusCode();
            Assert.Equal(mark, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("library").GetString());
        }
        // No backup has what's arriving in it.
        Directory.Delete(Path.Combine(root, ".homebase", "uploads"), recursive: true);
        Assert.NotEqual(mark, await Mark());
    }

    [Fact]
    public async Task A_drive_with_no_room_says_so_before_anything_is_sent()
    {
        var root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Full")).FullName);
        using var library = new LibraryService(root, new MetadataIndex()) { Space = _ => new StorageReport(FreeBytes: 1000, TotalBytes: 8192) };
        library.Initialize();
        PhonePhoto[] video = [new(NewId(), Snow.ToUnixTimeMilliseconds(), [new PhoneFile("a.mov", 5000)])];
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => library.BeginPhotosAsync(video, default))).Code);
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, ".homebase", "uploads")));
    }

    [Fact]
    public async Task What_is_in_the_way_of_the_folder_is_left_alone()
    {
        var (app, phone, root) = await StartAsync();
        using var _ = app;
        var photo = One("IMG_0030.HEIC", "photo");
        await File.WriteAllTextAsync(Path.Combine(root, "Camera roll"), "a file of mine");
        await AskAsync(phone, "begin", photo);
        (await PutAsync(phone, photo)).EnsureSuccessStatusCode();
        var refused = await phone.PostAsJsonAsync("/api/photos/finish", new { photos = new[] { photo.Said } });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("a file of mine", await File.ReadAllTextAsync(Path.Combine(root, "Camera roll")));
        // Nor is a link followed to somewhere else.
        File.Delete(Path.Combine(root, "Camera roll"));
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary, "Elsewhere")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, "Camera roll"), elsewhere);
        Assert.False((await phone.PostAsJsonAsync("/api/photos/finish", new { photos = new[] { photo.Said } })).IsSuccessStatusCode);
        Assert.False((await phone.GetAsync("/api/photos")).IsSuccessStatusCode);
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        // What arrived is still here for when it can be put in place.
        Directory.Delete(Path.Combine(root, "Camera roll"));
        Assert.Equal("Camera roll/2026/IMG_0030.HEIC", (await AskAsync(phone, "finish", photo))[0].GetProperty("path").GetString());
    }
}
