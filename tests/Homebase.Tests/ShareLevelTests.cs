using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Providers;

namespace Homebase.Tests;

/// <summary>
/// What each level of link lets people do, checked where it counts: on the server. A Viewer looks
/// and nothing else; a Commenter reads and leaves comments too; an Editor also changes the pages its
/// owner could and downloads. Comments belong to the file, so everybody who can comment on it reads
/// the same ones whichever link they came by, and its owner reads, resolves and deletes all of them.
/// </summary>
public sealed class ShareLevelTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    /// <summary>A browser's key for deleting its own comments: 32 bytes, base64url.</summary>
    private const string AliceKey = "aliceAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string BobKey = "bobBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    public ShareLevelTests()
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

    private async Task<(TestHost App, HttpClient Owner, string Root)> StartAsync()
    {
        var app = new TestHost(_config);
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var root = await TestHost.UserRootAsync(owner);
        Write(root, "Recipes/Soup.html", Note());
        Write(root, "Recipes/Soup files/notes.txt", "stir");
        Write(root, "Recipes/notes.txt", "salt");
        Write(root, "Recipes/Other.html", "<html><body><p>Somebody else's page</p></body></html>");
        return (app, owner, root);
    }

    private static void Write(string root, string relative, string text)
    {
        var full = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static string Note() => EvernotePage.Render(
        new EnexNote("Soup", new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.Zero), null, [], null, null,
            "<en-note><div>Buy leeks</div><div>Simmer gently</div></en-note>", [], []),
        "Recipes", "Recipes.enex", []);

    private static async Task<string> ShareAsync(HttpClient owner, string access, params string[] paths)
    {
        var response = await owner.PostAsJsonAsync("/api/shares", new { paths, access });
        response.EnsureSuccessStatusCode();
        var link = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(access, link.GetProperty("access").GetString());
        var url = link.GetProperty("url").GetString()!;
        return url[(url.IndexOf("/s/", StringComparison.Ordinal) + 3)..];
    }

    /// <summary>Somebody with a link, in a browser that keeps this key for its comments.</summary>
    private static HttpClient Visitor(TestHost app, string? key = null)
    {
        var client = app.Anonymous();
        if (key is not null) client.DefaultRequestHeaders.Add("X-Uncloud-Commenter", key);
        return client;
    }

    private static string Q(string path) => Uri.EscapeDataString(path);

    private static Task<HttpResponseMessage> CommentAsync(HttpClient client, string token, string path, object comment) =>
        client.PostAsJsonAsync($"/api/shared/{token}/comments?path={Q(path)}", comment);

    private static async Task<JsonElement[]> CommentsAsync(HttpClient client, string token, string path)
    {
        var response = await client.GetAsync($"/api/shared/{token}/comments?path={Q(path)}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("comments").EnumerateArray().ToArray();
    }

    private static async Task<JsonElement[]> OwnCommentsAsync(HttpClient owner, string path)
    {
        var response = await owner.GetAsync($"/api/files/comments?path={Q(path)}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("comments").EnumerateArray().ToArray();
    }

    private static HttpRequestMessage SavePage(string token, string path, string content, string? tag)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/shared/{token}/page?path={Q(path)}")
        {
            Content = JsonContent.Create(new { content })
        };
        if (tag is not null) request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(tag));
        return request;
    }

    private static async Task<(JsonElement Page, string Tag)> PageAsync(HttpClient client, string token, string path)
    {
        var response = await client.GetAsync($"/api/shared/{token}/page?path={Q(path)}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(), response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task A_viewer_link_can_only_look_whatever_it_asks_the_server()
    {
        var (app, owner, _) = await StartAsync();
        using var _app = app;
        var token = await ShareAsync(owner, "view", "Recipes");
        // Something said about the file, so there's something a viewer mustn't read.
        (await owner.PostAsJsonAsync($"/api/files/comments?path={Q("Recipes/Soup.html")}", new { body = "Mine" })).EnsureSuccessStatusCode();
        using var visitor = Visitor(app, AliceKey);

        Assert.Equal("view", (await visitor.GetFromJsonAsync<JsonElement>($"/api/shared/{token}")).GetProperty("access").GetString());
        var (page, tag) = await PageAsync(visitor, token, "Recipes/Soup.html");
        Assert.False(page.GetProperty("editable").GetBoolean());

        // No downloads, of a file, a folder, or a file a page links to.
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync($"/api/shared/{token}/download?path={Q("Recipes/notes.txt")}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync($"/api/shared/{token}/zip?path=Recipes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync(
            $"/api/shared/{token}/page-file?page={Q("Recipes/Soup.html")}&src={Q("Soup%20files/notes.txt")}&download=true")).StatusCode);
        // No comments, to read or to leave.
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync($"/api/shared/{token}/comments?path={Q("Recipes/Soup.html")}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CommentAsync(visitor, token, "Recipes/Soup.html", new { author = "Alice", body = "Hi" })).StatusCode);
        var id = (await OwnCommentsAsync(owner, "Recipes/Soup.html")).Single().GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsJsonAsync(
            $"/api/shared/{token}/comments/{id}/resolve?path={Q("Recipes/Soup.html")}", new { resolved = true, name = "Alice" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.DeleteAsync($"/api/shared/{token}/comments/{id}?path={Q("Recipes/Soup.html")}")).StatusCode);
        // And no changes, in place or as a copy.
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync(SavePage(token, "Recipes/Soup.html", "<p>Changed</p>", tag))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsJsonAsync(
            $"/api/shared/{token}/page/copy?path={Q("Recipes/Soup.html")}", new { content = "<p>Changed</p>" })).StatusCode);
        Assert.Single(await OwnCommentsAsync(owner, "Recipes/Soup.html"));
        Assert.Equal(Note(), (await PageAsync(visitor, token, "Recipes/Soup.html")).Page.GetProperty("html").GetString());
    }

    [Fact]
    public async Task A_commenter_link_reads_and_leaves_comments_and_changes_and_downloads_nothing()
    {
        var (app, owner, _) = await StartAsync();
        using var _app = app;
        var token = await ShareAsync(owner, "comment", "Recipes");
        using var alice = Visitor(app, AliceKey);
        using var bob = Visitor(app, BobKey);

        Assert.Equal("comment", (await alice.GetFromJsonAsync<JsonElement>($"/api/shared/{token}")).GetProperty("access").GetString());
        var (page, tag) = await PageAsync(alice, token, "Recipes/Soup.html");
        Assert.False(page.GetProperty("editable").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync($"/api/shared/{token}/download?path={Q("Recipes/notes.txt")}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync($"/api/shared/{token}/zip")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.SendAsync(SavePage(token, "Recipes/Soup.html", "<p>Changed</p>", tag))).StatusCode);

        // A comment on a passage of a page, signed with the name given, and one on a whole text file.
        var posted = await CommentAsync(alice, token, "Recipes/Soup.html",
            new { author = "  Alice‮  ", body = "More leeks?", quote = "Buy leeks", prefix = "", suffix = "\nSimmer" });
        posted.EnsureSuccessStatusCode();
        var comment = await posted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Alice", comment.GetProperty("author").GetString());
        Assert.True(comment.GetProperty("mine").GetBoolean());
        Assert.False(comment.GetProperty("byOwner").GetBoolean());
        Assert.Equal("Buy leeks", comment.GetProperty("quote").GetString());
        // Nothing of where the file is in its owner's folder, or which link it came by.
        Assert.False(comment.TryGetProperty("path", out _));
        Assert.False(comment.TryGetProperty("linkId", out _));
        var id = comment.GetProperty("id").GetString()!;
        (await CommentAsync(bob, token, "Recipes/notes.txt", new { author = "Bob", body = "Which salt?" })).EnsureSuccessStatusCode();

        // A passage is only on a page; a name and something said are needed; a folder takes no comments.
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/notes.txt", new { author = "Bob", body = "x", quote = "salt" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/notes.txt", new { author = " ", body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/notes.txt", new { author = "Bob", body = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/notes.txt",
            new { author = "Bob", body = new string('x', 5001) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes", new { author = "Bob", body = "x" })).StatusCode);
        // Nor anything outside what was shared.
        Assert.Equal(HttpStatusCode.NotFound, (await CommentAsync(bob, token, "Elsewhere/notes.txt", new { author = "Bob", body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CommentAsync(bob, token, "Recipes/../secret.txt", new { author = "Bob", body = "x" })).StatusCode);

        // Bob reads Alice's and answers it; only Alice's browser sees it as hers.
        var seen = Assert.Single(await CommentsAsync(bob, token, "Recipes/Soup.html"));
        Assert.False(seen.GetProperty("mine").GetBoolean());
        (await CommentAsync(bob, token, "Recipes/Soup.html", new { author = "Bob", body = "Yes", replyTo = id })).EnsureSuccessStatusCode();
        // A reply is to the comment that started it, never a reply, and never with a passage of its own.
        var reply = (await CommentsAsync(bob, token, "Recipes/Soup.html")).Single(c => c.GetProperty("replyTo").GetString() == id);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/Soup.html",
            new { author = "Bob", body = "x", replyTo = reply.GetProperty("id").GetString() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(bob, token, "Recipes/Soup.html",
            new { author = "Bob", body = "x", replyTo = id, quote = "Simmer" })).StatusCode);
        // And to one on this file: one on another file is no comment here.
        var other = (await CommentsAsync(bob, token, "Recipes/notes.txt")).Single().GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await CommentAsync(bob, token, "Recipes/Soup.html",
            new { author = "Bob", body = "x", replyTo = other })).StatusCode);

        // Anybody who can comment can resolve, and open it again.
        var resolved = await bob.PostAsJsonAsync($"/api/shared/{token}/comments/{id}/resolve?path={Q("Recipes/Soup.html")}", new { resolved = true, name = "Bob" });
        resolved.EnsureSuccessStatusCode();
        Assert.Equal("Bob", (await resolved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resolvedBy").GetString());

        // Only the browser that wrote a comment can delete it, and its replies go with it.
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.DeleteAsync($"/api/shared/{token}/comments/{id}?path={Q("Recipes/Soup.html")}")).StatusCode);
        using var keyless = Visitor(app);
        Assert.Equal(HttpStatusCode.Forbidden, (await keyless.DeleteAsync($"/api/shared/{token}/comments/{id}?path={Q("Recipes/Soup.html")}")).StatusCode);
        // Nor can a browser without a key comment at all: nobody but the owner could ever delete it.
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(keyless, token, "Recipes/notes.txt", new { author = "Eve", body = "x" })).StatusCode);
        using var badKey = Visitor(app, "short");
        Assert.Equal(HttpStatusCode.BadRequest, (await CommentAsync(badKey, token, "Recipes/notes.txt", new { author = "Eve", body = "x" })).StatusCode);
        // Named under another file, it isn't found there.
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/shared/{token}/comments/{id}?path={Q("Recipes/notes.txt")}")).StatusCode);
        (await alice.DeleteAsync($"/api/shared/{token}/comments/{id}?path={Q("Recipes/Soup.html")}")).EnsureSuccessStatusCode();
        Assert.Empty(await CommentsAsync(bob, token, "Recipes/Soup.html"));

        // Changing what a link allows, as its owner, changes what it can do at once.
        var link = (await owner.GetFromJsonAsync<JsonElement>("/api/shares")).GetProperty("links").EnumerateArray().Single();
        (await owner.PatchAsJsonAsync($"/api/shares/{link.GetProperty("id").GetString()}", new { access = "view" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.GetAsync($"/api/shared/{token}/comments?path={Q("Recipes/notes.txt")}")).StatusCode);
    }

    [Fact]
    public async Task A_conditional_page_read_reports_current_link_access_and_keeps_the_save_tag()
    {
        var (app, owner, _) = await StartAsync();
        using var _app = app;
        const string path = "Recipes/Soup.html";
        var token = await ShareAsync(owner, "view", "Recipes");
        using var visitor = Visitor(app);
        var (before, tag) = await PageAsync(visitor, token, path);
        Assert.False(before.GetProperty("editable").GetBoolean());

        var link = (await owner.GetFromJsonAsync<JsonElement>("/api/shares")).GetProperty("links").EnumerateArray().Single();
        (await owner.PatchAsJsonAsync($"/api/shares/{link.GetProperty("id").GetString()}", new { access = "edit" })).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/shared/{token}/page?path={Q(path)}");
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(tag));
        using var response = await visitor.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("editable").GetBoolean());
        var editorTag = response.Headers.ETag!.ToString();
        Assert.NotEqual(tag, editorTag);
        using var unchanged = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
        unchanged.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(editorTag));
        Assert.Equal(HttpStatusCode.NotModified, (await visitor.SendAsync(unchanged)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.SendAsync(SavePage(token, path, "<p>Changed</p>", editorTag))).StatusCode);
    }

    [Fact]
    public async Task An_editor_link_changes_the_pages_its_owner_could_and_downloads()
    {
        var (app, owner, root) = await StartAsync();
        using var _app = app;
        var token = await ShareAsync(owner, "edit", "Recipes");
        using var editor = Visitor(app, AliceKey);

        Assert.Equal("salt", await editor.GetStringAsync($"/api/shared/{token}/download?path={Q("Recipes/notes.txt")}"));
        (await editor.GetAsync($"/api/shared/{token}/zip?path=Recipes")).EnsureSuccessStatusCode();
        Assert.Equal("stir", await editor.GetStringAsync(
            $"/api/shared/{token}/page-file?page={Q("Recipes/Soup.html")}&src={Q("Soup%20files/notes.txt")}&download=true"));
        (await CommentAsync(editor, token, "Recipes/Soup.html", new { author = "Alice", body = "Lovely" })).EnsureSuccessStatusCode();

        var (page, tag) = await PageAsync(editor, token, "Recipes/Soup.html");
        Assert.True(page.GetProperty("editable").GetBoolean());
        // Saved as its owner's would be: only over the version it was opened as.
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await editor.SendAsync(SavePage(token, "Recipes/Soup.html", "<p>Changed</p>", null))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await editor.SendAsync(SavePage(token, "Recipes/Soup.html", "<p>Changed</p>", "\"stale\""))).StatusCode);
        // Only what the editor makes, as for its owner: nothing in it can run.
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.SendAsync(
            SavePage(token, "Recipes/Soup.html", "<p>Leeks</p><script>alert(1)</script>", tag))).StatusCode);
        var saved = await editor.SendAsync(SavePage(token, "Recipes/Soup.html", "<h1>Soup</h1><p>Leeks and potatoes</p>", tag));
        saved.EnsureSuccessStatusCode();
        Assert.Contains("Leeks and potatoes", await File.ReadAllTextAsync(Path.Combine(root, "Recipes/Soup.html")));
        // The version before is in its owner's Trash, as when they save it themselves.
        Assert.Contains((await owner.GetFromJsonAsync<JsonElement>("/api/bin")).GetProperty("entries").EnumerateArray(),
            item => item.GetProperty("name").GetString() == "Soup.html");
        // Its comments stay with it.
        Assert.Single(await OwnCommentsAsync(owner, "Recipes/Soup.html"));

        // Changed meanwhile, what was typed is kept as a copy beside it, which is in the link too.
        var copy = await editor.PostAsJsonAsync($"/api/shared/{token}/page/copy?path={Q("Recipes/Soup.html")}", new { content = "<p>Mine</p>" });
        copy.EnsureSuccessStatusCode();
        var copied = await copy.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Recipes/Soup copy.html", copied.GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(root, "Recipes/Soup copy.html")));

        // A page Uncloud didn't bring in or save can't be changed, through a link any more than at home.
        var (otherPage, otherTag) = await PageAsync(editor, token, "Recipes/Other.html");
        Assert.False(otherPage.GetProperty("editable").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync(SavePage(token, "Recipes/Other.html", "<p>x</p>", otherTag))).StatusCode);
        // Nor anything that isn't a page.
        Assert.False((await editor.SendAsync(SavePage(token, "Recipes/notes.txt", "<p>x</p>", "\"x\""))).IsSuccessStatusCode);
        Assert.Equal("salt", await File.ReadAllTextAsync(Path.Combine(root, "Recipes/notes.txt")));

        // Without the header every change from a page needs, nothing is changed.
        using var bare = app.CreateClient();
        var (_, current) = await PageAsync(editor, token, "Recipes/Soup.html");
        var forged = SavePage(token, "Recipes/Soup.html", "<p>Forged</p>", current);
        Assert.Equal(HttpStatusCode.Forbidden, (await bare.SendAsync(forged)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bare.PostAsJsonAsync(
            $"/api/shared/{token}/comments?path={Q("Recipes/notes.txt")}", new { author = "x", body = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_page_shared_on_its_own_is_copied_beside_it_outside_the_link()
    {
        var (app, owner, root) = await StartAsync();
        using var _app = app;
        var token = await ShareAsync(owner, "edit", "Recipes/Soup.html");
        using var editor = Visitor(app);
        var copy = await editor.PostAsJsonAsync($"/api/shared/{token}/page/copy?path=Soup.html", new { content = "<p>Mine</p>" });
        copy.EnsureSuccessStatusCode();
        var copied = await copy.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, copied.GetProperty("path").ValueKind);
        Assert.Equal("Soup copy.html", copied.GetProperty("name").GetString());
        Assert.True(File.Exists(Path.Combine(root, "Recipes/Soup copy.html")));
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"/api/shared/{token}/page?path={Q("Soup copy.html")}")).StatusCode);
    }

    [Fact]
    public async Task Comments_belong_to_the_file_whichever_link_they_came_by()
    {
        var (app, owner, root) = await StartAsync();
        using var _app = app;
        var folder = await ShareAsync(owner, "comment", "Recipes");
        var single = await ShareAsync(owner, "edit", "Recipes/Soup.html");
        var viewing = await ShareAsync(owner, "view", "Recipes/notes.txt");
        using var alice = Visitor(app, AliceKey);
        using var bob = Visitor(app, BobKey);

        (await CommentAsync(alice, folder, "Recipes/Soup.html", new { author = "Alice", body = "From the folder" })).EnsureSuccessStatusCode();
        (await CommentAsync(bob, single, "Soup.html", new { author = "Bob", body = "From the page" })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/files/comments?path={Q("Recipes/Soup.html")}", new { body = "From me", author = "Somebody else" })).EnsureSuccessStatusCode();

        // Everybody who can comment on it reads all three, whichever link; its owner too.
        foreach (var (client, token, path) in new[] { (alice, folder, "Recipes/Soup.html"), (bob, single, "Soup.html") })
            Assert.Equal(["From the folder", "From the page", "From me"],
                (await CommentsAsync(client, token, path)).Select(c => c.GetProperty("body").GetString()));
        var own = await OwnCommentsAsync(owner, "Recipes/Soup.html");
        Assert.Equal(3, own.Length);
        // The owner signs as themselves, whatever they send.
        var mine = own.Single(c => c.GetProperty("byOwner").GetBoolean());
        Assert.Equal("owner", mine.GetProperty("author").GetString());
        Assert.True(mine.GetProperty("mine").GetBoolean());
        Assert.True((await owner.GetFromJsonAsync<JsonElement>($"/api/files/comments?path={Q("Recipes/Soup.html")}")).GetProperty("commenting").GetBoolean());
        // A file no link lets anybody comment on has nobody but its owner commenting.
        Write(root, "Private/diary.txt", "mine");
        Assert.False((await owner.GetFromJsonAsync<JsonElement>($"/api/files/comments?path={Q("Private/diary.txt")}")).GetProperty("commenting").GetBoolean());
        using var viewer = Visitor(app);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/shared/{viewing}/comments?path=notes.txt")).StatusCode);

        // A visitor can't delete the owner's comment, or another visitor's; the owner can delete anybody's.
        var mineId = mine.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.DeleteAsync($"/api/shared/{folder}/comments/{mineId}?path={Q("Recipes/Soup.html")}")).StatusCode);
        var bobs = own.Single(c => c.GetProperty("author").GetString() == "Bob").GetProperty("id").GetString();
        (await owner.DeleteAsync($"/api/files/comments/{bobs}?path={Q("Recipes/Soup.html")}")).EnsureSuccessStatusCode();
        Assert.Equal(2, (await CommentsAsync(alice, folder, "Recipes/Soup.html")).Length);

        // Somebody else on this Uncloud can't reach them by naming the file: a path is only inside their own folder.
        using var member = await app.AddUserAsync(owner, "member");
        Assert.False((await member.GetAsync($"/api/files/comments?path={Q("Recipes/Soup.html")}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().GetAsync($"/api/files/comments?path={Q("Recipes/Soup.html")}")).StatusCode);

        // What visitors said is counted until the owner has looked, and only theirs counts.
        var recent = await owner.GetFromJsonAsync<JsonElement>("/api/comments/recent");
        Assert.Equal(1, recent.GetProperty("unseen").GetInt32());
        var latest = recent.GetProperty("comments").EnumerateArray().Single();
        Assert.Equal("Recipes/Soup.html", latest.GetProperty("path").GetString());
        Assert.Equal("Alice", latest.GetProperty("author").GetString());
        // Seen up to the newest one shown: one that arrives meanwhile is still new.
        (await CommentAsync(bob, single, "Soup.html", new { author = "Bob", body = "While you looked" })).EnsureSuccessStatusCode();
        var marked = await owner.PostAsJsonAsync("/api/comments/seen", new { through = latest.GetProperty("id").GetString() });
        marked.EnsureSuccessStatusCode();
        Assert.Equal(1, (await marked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unseen").GetInt32());
        // Never back to an older one, and somebody else's comment marks nothing.
        var newest = (await owner.GetFromJsonAsync<JsonElement>("/api/comments/recent")).GetProperty("comments")[0].GetProperty("id").GetString();
        (await member.PostAsJsonAsync("/api/comments/seen", new { through = newest })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await owner.GetFromJsonAsync<JsonElement>("/api/comments/unseen")).GetProperty("unseen").GetInt32());
        (await owner.PostAsJsonAsync("/api/comments/seen", new { through = newest })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("/api/comments/seen", new { through = latest.GetProperty("id").GetString() })).EnsureSuccessStatusCode();
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/comments/unseen")).GetProperty("unseen").GetInt32());
        var bobs2 = (await OwnCommentsAsync(owner, "Recipes/Soup.html")).Single(c => c.GetProperty("body").GetString() == "While you looked");
        (await owner.DeleteAsync($"/api/files/comments/{bobs2.GetProperty("id").GetString()}?path={Q("Recipes/Soup.html")}")).EnsureSuccessStatusCode();
        Assert.Equal(0, (await member.GetFromJsonAsync<JsonElement>("/api/comments/unseen")).GetProperty("unseen").GetInt32());

        // Renamed in Uncloud, the file keeps its comments, and its links still read them.
        (await owner.PostAsJsonAsync("/api/files/rename", new { path = "Recipes/Soup.html", name = "Leek soup.html" })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await OwnCommentsAsync(owner, "Recipes/Leek soup.html")).Length);
        Assert.Equal(2, (await CommentsAsync(alice, folder, "Recipes/Leek soup.html")).Length);
        // Moved with its folder, too.
        (await owner.PostAsJsonAsync("/api/files/folder", new { path = "", name = "Kitchen" })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("/api/files/move", new { paths = new[] { "Recipes" }, destination = "Kitchen" })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await OwnCommentsAsync(owner, "Kitchen/Recipes/Leek soup.html")).Length);

        // Deleted, its comments go, and a new file given its name starts with none.
        (await owner.PostAsJsonAsync("/api/files/delete", new { paths = new[] { "Kitchen/Recipes/Leek soup.html" } })).EnsureSuccessStatusCode();
        Write(root, "Kitchen/Recipes/Leek soup.html", Note());
        Assert.Empty(await OwnCommentsAsync(owner, "Kitchen/Recipes/Leek soup.html"));
    }

    [Fact]
    public async Task What_a_link_allows_is_one_of_three_and_nothing_said_is_only_to_look()
    {
        var (app, owner, _) = await StartAsync();
        using var _app = app;
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsJsonAsync("/api/shares", new { paths = new[] { "Recipes" }, access = "own" })).StatusCode);
        // An older page asking to let people download gets a link to look at, never more than it named.
        var response = await owner.PostAsJsonAsync("/api/shares", new { paths = new[] { "Recipes" }, canDownload = true });
        response.EnsureSuccessStatusCode();
        Assert.Equal("view", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString());
    }

    [Fact]
    public void Links_from_before_levels_are_left_only_to_look_at()
    {
        // A host from before links had levels: one let people download, one didn't. Downloading is an
        // editor's now, and nobody chose to let either of them edit.
        Directory.CreateDirectory(_config);
        using (var legacy = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_config, "homebase.db")};Pooling=False"))
        {
            legacy.Open();
            using var command = legacy.CreateCommand();
            command.CommandText = """
                CREATE TABLE users (
                    id TEXT PRIMARY KEY, username TEXT NOT NULL UNIQUE, display_name TEXT NOT NULL,
                    password_hash TEXT NOT NULL, is_admin INTEGER NOT NULL,
                    created_at TEXT NOT NULL, disabled_at TEXT
                );
                CREATE TABLE share_links (
                    id TEXT PRIMARY KEY, token_hash TEXT NOT NULL UNIQUE, token BLOB NOT NULL,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE, paths TEXT NOT NULL,
                    can_download INTEGER NOT NULL, created_at TEXT NOT NULL
                );
                INSERT INTO users VALUES ('al', 'al', 'Al', 'x', 1, '2024-01-01T00:00:00+00:00', NULL);
                INSERT INTO share_links VALUES ('down', 'h1', x'00', 'al', '["a"]', 1, '2025-01-01T00:00:00+00:00');
                INSERT INTO share_links VALUES ('look', 'h2', x'00', 'al', '["b"]', 0, '2025-01-01T00:00:00+00:00');
                PRAGMA user_version = 10;
                """;
            command.ExecuteNonQuery();
        }

        var database = new ControlDatabase(_config);
        using var connection = database.Open();
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT id, access, can_download FROM share_links ORDER BY id";
        using var reader = read.ExecuteReader();
        var rows = new List<(string, string, long)>();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        Assert.Equal([("down", "view", 0L), ("look", "view", 0L)], rows);
    }
}
