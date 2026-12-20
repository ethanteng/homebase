using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// The household's chat (docs/chat.md). Everybody with an account is in it unless an administrator turns it off for
/// them, so the doors that matter are the ones between people: a private channel or direct messages are not found by
/// anybody not in them, administrators included; only whoever wrote a message can change it; an attachment goes no
/// further than its conversation; and somebody who leaves takes nothing of anybody else's with them.
/// </summary>
public sealed class ChatTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatTests()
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

    private async Task<(TestHost App, HttpClient Owner)> StartAsync()
    {
        var app = new TestHost(_config);
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        return (app, owner);
    }

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> request) => (await request).StatusCode;

    private static Task<JsonElement> OverviewAsync(HttpClient client) => OkAsync(client.GetAsync("/api/chat"));

    private static async Task<string> MyIdAsync(HttpClient client) =>
        (await OverviewAsync(client)).GetProperty("me").GetProperty("id").GetString()!;

    private static async Task<string> GeneralAsync(HttpClient client) =>
        (await OverviewAsync(client)).GetProperty("conversations").EnumerateArray()
        .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;

    private static async Task<JsonElement> ConversationIn(HttpClient client, string id) =>
        (await OverviewAsync(client)).GetProperty("conversations").EnumerateArray()
        .Single(conversation => conversation.GetProperty("id").GetString() == id);

    private static Task<JsonElement> ChannelAsync(HttpClient client, string name, bool isPrivate = false, params string[] people) =>
        OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate, people }));

    private static Task<JsonElement> PostAsync(HttpClient client, string conversation, string body, params string[] attachments) =>
        OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, attachments }));

    private static async Task<string[]> BodiesAsync(HttpClient client, string conversation) =>
        (await OkAsync(client.GetAsync($"/api/chat/conversations/{conversation}/messages")))
        .GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("body").GetString()!).ToArray();

    [Fact]
    public async Task Opening_Chat_puts_everybody_in_general_where_what_one_writes_reaches_the_other()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");

        var general = await GeneralAsync(owner);
        Assert.Equal(general, await GeneralAsync(alex));
        Assert.Equal("general", (await ConversationIn(owner, general)).GetProperty("name").GetString());
        await PostAsync(owner, general, "Dinner at seven");

        var seen = await ConversationIn(alex, general);
        Assert.Equal(1, seen.GetProperty("unread").GetInt32());
        Assert.Equal(["Dinner at seven"], await BodiesAsync(alex, general));
        // Somebody's own message isn't new to them.
        Assert.Equal(0, (await ConversationIn(owner, general)).GetProperty("unread").GetInt32());

        var lastMessage = seen.GetProperty("lastMessage").GetInt64();
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/read", new { to = lastMessage }));
        Assert.Equal(0, (await ConversationIn(alex, general)).GetProperty("unread").GetInt32());

        // Reading #general is enough to be in it. The place they'd read to is already the end, so nothing
        // about the read itself changes, and that used to roll back the membership while saying it was read.
        var sam = await app.AddUserAsync(owner, "sam");
        var samId = (await OkAsync(owner.GetAsync("/api/users"))).EnumerateArray()
            .Single(person => person.GetProperty("username").GetString() == "sam").GetProperty("id").GetString()!;
        var cursor = (await OverviewAsync(owner)).GetProperty("cursor").GetInt64();
        await OkAsync(sam.PostAsJsonAsync($"/api/chat/conversations/{general}/read", new { to = lastMessage }));
        Assert.Contains(samId, (await OkAsync(owner.GetAsync($"/api/chat/conversations/{general}")))
            .GetProperty("people").EnumerateArray().Select(person => person.GetString()));
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());

        // It's kept under the host's folder, hidden, so it's nobody's files and never offered as a library's leftovers.
        Assert.True(File.Exists(Path.Combine(_host, ".chat", "chat.db")));
        var claim = await OkAsync(owner.GetAsync("/api/host/unclaimed"));
        Assert.DoesNotContain(".chat", claim.ToString());
        // And #general is the household's own: it can't be left, archived or deleted.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(alex.PostAsync($"/api/chat/conversations/{general}/leave", null)));
        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{general}", new { archived = true })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.DeleteAsync($"/api/host/chat/channels/{general}")));
    }

    [Fact]
    public async Task A_private_channel_is_not_found_by_anybody_not_in_it_administrators_included()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var sam = await app.AddUserAsync(owner, "sam");
        var samId = await MyIdAsync(sam);

        var plans = await ChannelAsync(alex, "Birthday plans", isPrivate: true, samId);
        var id = plans.GetProperty("id").GetString()!;
        await PostAsync(alex, id, "Shh, it's a surprise");
        Assert.Equal(["Shh, it's a surprise"], await BodiesAsync(sam, id));

        // The owner, an administrator, isn't in it: not in their list, not among channels to join, and every way in is
        // not found, as if it weren't there.
        var overview = await OverviewAsync(owner);
        Assert.DoesNotContain(id, overview.ToString());
        foreach (var attempt in new[]
                 {
                     owner.GetAsync($"/api/chat/conversations/{id}"),
                     owner.GetAsync($"/api/chat/conversations/{id}/messages"),
                     owner.PostAsJsonAsync($"/api/chat/conversations/{id}/messages", new { body = "hello?" }),
                     owner.PostAsync($"/api/chat/conversations/{id}/join", null),
                     owner.PatchAsJsonAsync($"/api/chat/conversations/{id}", new { name = "Mine now" }),
                     owner.PostAsJsonAsync($"/api/chat/conversations/{id}/people", new { people = new[] { samId } }),
                 })
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(attempt));

        // Somebody in it can add them, and then they're in.
        var ownerId = await MyIdAsync(owner);
        await OkAsync(sam.PostAsJsonAsync($"/api/chat/conversations/{id}/people", new { people = new[] { ownerId } }));
        Assert.Equal(["Shh, it's a surprise"], await BodiesAsync(owner, id));
        // The administrator sees it exists in Settings, by name, and never what's said in it.
        var summary = await OkAsync(owner.GetAsync("/api/host/chat"));
        Assert.Contains("Birthday plans", summary.ToString());
        Assert.DoesNotContain("surprise", summary.ToString());
        // Which only an administrator can see.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.GetAsync("/api/host/chat")));
    }

    [Fact]
    public async Task Direct_messages_with_the_same_people_are_one_conversation_that_nobody_else_can_find()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var sam = await app.AddUserAsync(owner, "sam");
        var alexId = await MyIdAsync(alex);
        var samId = await MyIdAsync(sam);

        var first = await OkAsync(alex.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { samId } }));
        var again = await OkAsync(sam.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { alexId } }));
        var id = first.GetProperty("id").GetString()!;
        Assert.Equal(id, again.GetProperty("id").GetString());
        await PostAsync(sam, id, "Can you pick up milk?");

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.GetAsync($"/api/chat/conversations/{id}/messages")));
        Assert.DoesNotContain("milk", (await OkAsync(owner.GetAsync("/api/host/chat"))).ToString());
        // Nobody is added to direct messages, and they can't be left, only closed.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(
            alex.PostAsJsonAsync($"/api/chat/conversations/{id}/people", new { people = new[] { await MyIdAsync(owner) } })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(alex.PostAsync($"/api/chat/conversations/{id}/leave", null)));
        // Nor archived, and asking to says that, not that they have no name.
        var archiving = await alex.PatchAsJsonAsync($"/api/chat/conversations/{id}", new { archived = true });
        Assert.Equal(HttpStatusCode.BadRequest, archiving.StatusCode);
        Assert.Contains("can’t be archived", await archiving.Content.ReadAsStringAsync());

        // Closed, they come back when somebody writes in them.
        await OkAsync(alex.PostAsync($"/api/chat/conversations/{id}/close", null));
        Assert.True((await ConversationIn(alex, id)).GetProperty("closed").GetBoolean());
        await PostAsync(sam, id, "Never mind");
        Assert.False((await ConversationIn(alex, id)).GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task An_open_channel_can_be_looked_in_on_but_only_written_in_once_joined()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var garden = (await ChannelAsync(owner, "Garden")).GetProperty("id").GetString()!;
        await PostAsync(owner, garden, "Tomatoes are in");

        var offered = (await OverviewAsync(alex)).GetProperty("channels").EnumerateArray()
            .Select(channel => channel.GetProperty("id").GetString()!).ToArray();
        Assert.Equal([garden], offered);
        Assert.Equal(["Tomatoes are in"], await BodiesAsync(alex, garden));
        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{garden}/messages", new { body = "Yum" })));

        // What was written after they started looking in is a change of theirs, so the page they're on can read it
        // again. Joining isn't what makes that so.
        var cursor = (await OverviewAsync(alex)).GetProperty("cursor").GetInt64();
        await PostAsync(owner, garden, "And the beans");
        var heard = await OkAsync(alex.GetAsync($"/api/chat/changes?since={cursor}"));
        Assert.Equal([garden], heard.GetProperty("conversations").EnumerateArray().Select(id => id.GetString()!).ToArray());
        Assert.Equal(["Tomatoes are in", "And the beans"], await BodiesAsync(alex, garden));

        var joined = await OkAsync(alex.PostAsync($"/api/chat/conversations/{garden}/join", null));
        Assert.True(joined.GetProperty("joined").GetBoolean());
        // What was said before they joined isn't new to them.
        Assert.Equal(0, joined.GetProperty("unread").GetInt32());
        await PostAsync(alex, garden, "Yum");
        Assert.Equal(["Tomatoes are in", "And the beans", "Yum"], await BodiesAsync(owner, garden));

        // Names are the host's to keep apart, whatever their case.
        Assert.Equal(HttpStatusCode.Conflict,
            await StatusAsync(alex.PostAsJsonAsync("/api/chat/conversations", new { name = "garden" })));
    }

    [Fact]
    public async Task Only_whoever_wrote_a_message_can_change_it_and_deleting_it_takes_its_attachment_away()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);

        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var upload = await OkAsync(owner.PostAsync("/api/chat/uploads?name=beach.png", new ByteArrayContent(picture)));
        var uploadId = upload.GetProperty("id").GetString()!;
        Assert.Equal("image", upload.GetProperty("kind").GetString());
        // Nobody else can send what somebody else uploaded.
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/messages", new { body = "", attachments = new[] { uploadId } })));

        var message = await PostAsync(owner, general, "From the trip", uploadId);
        var id = message.GetProperty("id").GetInt64();
        var attachment = message.GetProperty("attachments")[0].GetProperty("id").GetString()!;

        // Shown, as a picture, with nothing able to run.
        var shown = await alex.GetAsync($"/api/chat/attachments/{attachment}");
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        Assert.Equal("image/png", shown.Content.Headers.ContentType?.MediaType);
        Assert.Contains("sandbox", shown.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(picture, await shown.Content.ReadAsByteArrayAsync());

        // A page somebody attaches is only ever downloaded.
        var page = await OkAsync(alex.PostAsync("/api/chat/uploads?name=page.html", new StringContent("<script>alert(1)</script>")));
        var sent = await PostAsync(alex, general, "", page.GetProperty("id").GetString()!);
        var pageAttachment = sent.GetProperty("attachments")[0];
        Assert.True(pageAttachment.GetProperty("kind").ValueKind == JsonValueKind.Null);
        var downloaded = await owner.GetAsync($"/api/chat/attachments/{pageAttachment.GetProperty("id").GetString()}");
        Assert.Equal("application/octet-stream", downloaded.Content.Headers.ContentType?.MediaType);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.PatchAsJsonAsync($"/api/chat/messages/{id}", new { body = "Mine" })));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.DeleteAsync($"/api/chat/messages/{id}")));

        var edited = await OkAsync(owner.PatchAsJsonAsync($"/api/chat/messages/{id}", new { body = "From the beach" }));
        Assert.True(edited.GetProperty("editedAt").ValueKind != JsonValueKind.Null);
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{id}"));

        var after = (await OkAsync(alex.GetAsync($"/api/chat/conversations/{general}/messages"))).GetProperty("messages")[0];
        Assert.True(after.GetProperty("deleted").GetBoolean());
        Assert.Equal("", after.GetProperty("body").GetString());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync($"/api/chat/attachments/{attachment}")));
        Assert.False(File.Exists(Path.Combine(_host, ".chat", "files", attachment)));
    }

    [Fact]
    public async Task An_attachment_goes_no_further_than_its_conversation()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await MyIdAsync(alex);
        var direct = (await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { alexId } })))
            .GetProperty("id").GetString()!;
        var upload = await OkAsync(owner.PostAsync("/api/chat/uploads?name=notes.txt", new StringContent("private")));
        var message = await PostAsync(owner, direct, "", upload.GetProperty("id").GetString()!);
        var attachment = message.GetProperty("attachments")[0].GetProperty("id").GetString()!;

        var sam = await app.AddUserAsync(owner, "sam");
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(sam.GetAsync($"/api/chat/attachments/{attachment}")));
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync($"/api/chat/attachments/{attachment}")).StatusCode);

        // Saved to somebody's own folder, it's a copy of theirs.
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/attachments/{attachment}/save", new { folder = "" }));
        var root = await TestHost.UserRootAsync(alex);
        Assert.Equal("private", await File.ReadAllTextAsync(Path.Combine(root, "notes.txt")));
    }

    [Fact]
    public async Task Waiting_for_changes_answers_as_soon_as_a_message_arrives()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        var cursor = (await OverviewAsync(alex)).GetProperty("cursor").GetInt64();

        var waiting = alex.GetAsync($"/api/chat/changes?since={cursor}&wait=20");
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted);
        await PostAsync(owner, general, "Anyone home?");

        var answered = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        var changes = await answered.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([general], changes.GetProperty("conversations").EnumerateArray().Select(id => id.GetString()!).ToArray());
        Assert.True(changes.GetProperty("cursor").GetInt64() > cursor);

        // A private channel's messages aren't anybody else's change.
        var secret = (await ChannelAsync(owner, "Secret", isPrivate: true)).GetProperty("id").GetString()!;
        cursor = (await OverviewAsync(alex)).GetProperty("cursor").GetInt64();
        await PostAsync(owner, secret, "Nothing to see");
        var quiet = await OkAsync(alex.GetAsync($"/api/chat/changes?since={cursor}"));
        Assert.Empty(quiet.GetProperty("conversations").EnumerateArray());
        Assert.False(quiet.GetProperty("list").GetBoolean());
        // A cursor from ahead of the chat, as after it's put back from a backup, says to read everything again.
        Assert.True((await OkAsync(alex.GetAsync("/api/chat/changes?since=999999"))).GetProperty("reset").GetBoolean());
    }

    [Fact]
    public async Task A_mention_counts_for_whoever_is_mentioned_even_before_they_have_opened_Chat()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = (await OkAsync(owner.GetAsync("/api/users"))).EnumerateArray()
            .Single(person => person.GetProperty("username").GetString() == "alex").GetProperty("id").GetString()!;
        var general = await GeneralAsync(owner);
        await PostAsync(owner, general, $"<@{alexId}> your turn for the bins");

        var seen = await ConversationIn(alex, general);
        Assert.Equal(1, seen.GetProperty("unread").GetInt32());
        Assert.Equal(1, seen.GetProperty("mentions").GetInt32());
        var page = await OkAsync(alex.GetAsync($"/api/chat/conversations/{general}/messages"));
        Assert.Equal("alex", page.GetProperty("people").GetProperty(alexId).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Chat_turned_off_for_somebody_shuts_them_out_and_keeps_what_they_had()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await MyIdAsync(alex);
        var general = await GeneralAsync(alex);
        await PostAsync(alex, general, "Hello");
        Assert.True((await OkAsync(alex.GetAsync("/api/session"))).GetProperty("chat").GetBoolean());

        var cursor = (await OverviewAsync(owner)).GetProperty("cursor").GetInt64();
        await OkAsync(owner.PutAsJsonAsync($"/api/users/{alexId}/chat", new { on = false }));
        // Everybody else's list is read again, to show they can't be written to.
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.GetAsync("/api/chat")));
        Assert.False((await OkAsync(alex.GetAsync("/api/session"))).GetProperty("chat").GetBoolean());
        var people = await OkAsync(owner.GetAsync("/api/users"));
        Assert.False(people.EnumerateArray().Single(person => person.GetProperty("id").GetString() == alexId)
            .GetProperty("chat").GetProperty("on").GetBoolean());
        // Nobody can start anything new with them meanwhile.
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { alexId } })));
        Assert.DoesNotContain((await OverviewAsync(owner)).GetProperty("people").EnumerateArray(),
            person => person.GetProperty("id").GetString() == alexId && person.GetProperty("active").GetBoolean());

        await OkAsync(owner.PutAsJsonAsync($"/api/users/{alexId}/chat", new { on = true }));
        Assert.Equal(["Hello"], await BodiesAsync(alex, general));

        // And so is it when somebody is renamed.
        cursor = (await OverviewAsync(owner)).GetProperty("cursor").GetInt64();
        await OkAsync(owner.PatchAsJsonAsync($"/api/users/{alexId}", new { displayName = "Alexandra" }));
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        Assert.Contains((await OverviewAsync(owner)).GetProperty("people").EnumerateArray(),
            person => person.GetProperty("name").GetString() == "Alexandra");
    }

    [Fact]
    public async Task An_attachment_deleted_while_a_backup_reads_them_goes_once_the_backup_is_done()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var general = await GeneralAsync(owner);
        var upload = await OkAsync(owner.PostAsync("/api/chat/uploads?name=notes.txt", new StringContent("kept a moment")));
        var message = await PostAsync(owner, general, "", upload.GetProperty("id").GetString()!);
        var attachment = message.GetProperty("attachments")[0].GetProperty("id").GetString()!;
        var file = Path.Combine(_host, ".chat", "files", attachment);

        var deletions = app.Services.GetRequiredService<Homebase.Core.Chat.ChatDeletions>();
        var backup = deletions.Hold();
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{message.GetProperty("id").GetInt64()}"));
        // Gone from the chat at once, but its file waits for the backup that may be reading it.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.GetAsync($"/api/chat/attachments/{attachment}")));
        Assert.True(File.Exists(file));
        backup.Dispose();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Deleting_an_account_keeps_what_they_wrote_under_the_name_they_had()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await MyIdAsync(alex);
        var general = await GeneralAsync(alex);
        var upload = await OkAsync(alex.PostAsync("/api/chat/uploads?name=draft.txt", new StringContent("never sent")));
        await PostAsync(alex, general, "Goodbye, all");

        await OkAsync(owner.DeleteAsync($"/api/users/{alexId}"));

        var page = await OkAsync(owner.GetAsync($"/api/chat/conversations/{general}/messages"));
        Assert.Equal("Goodbye, all", page.GetProperty("messages")[0].GetProperty("body").GetString());
        var author = page.GetProperty("people").GetProperty(alexId);
        Assert.Equal("alex", author.GetProperty("name").GetString());
        Assert.False(author.GetProperty("active").GetBoolean());
        var everyone = (await ConversationIn(owner, general)).GetProperty("people").EnumerateArray().Select(id => id.GetString());
        Assert.DoesNotContain(alexId, everyone);
        // What they were about to attach went with them.
        Assert.False(File.Exists(Path.Combine(_host, ".chat", "uploads", upload.GetProperty("id").GetString()!)));
    }

    [Fact]
    public async Task What_the_chat_holds_for_what_is_already_gone_is_tidied_as_the_host_starts()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        await app.AddUserAsync(owner, "sam");
        var alexId = await MyIdAsync(alex);
        var general = await GeneralAsync(owner);
        var sent = await OkAsync(alex.PostAsync("/api/chat/uploads?name=kept.txt", new StringContent("still in a message")));
        var message = await PostAsync(alex, general, "Here it is", sent.GetProperty("id").GetString()!);
        var attachment = message.GetProperty("attachments")[0].GetProperty("id").GetString()!;
        var waiting = await OkAsync(alex.PostAsync("/api/chat/uploads?name=draft.txt", new StringContent("never sent")));
        var files = Path.Combine(_host, ".chat", "files");
        // An attachment whose message went while a backup held it back, and the host stopped before it let go.
        var stray = Path.Combine(files, Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(stray, "nobody's");

        // Accounts gone with the chat not told: a delete that stopped partway, or the other database put back from a
        // backup. Sam never opened Chat, and a request for him already under way doesn't put him in #general now.
        var people = await owner.GetFromJsonAsync<JsonElement>("/api/users");
        var samId = people.EnumerateArray()
            .Single(person => person.GetProperty("username").GetString() == "sam").GetProperty("id").GetString()!;
        var users = app.Services.GetRequiredService<Homebase.Core.Accounts.UserStore>();
        users.Delete(alexId);
        users.Delete(samId);
        var chat = app.Services.GetRequiredService<Homebase.Core.Chat.ChatService>();
        var asked = Assert.Throws<LibraryException>(() => chat.Messages(new Homebase.Core.Chat.ChatCaller(samId, "sam", false), general, null, null, null));
        Assert.Equal("not_found", asked.Code);

        chat.Tidy();

        var everyone = (await ConversationIn(owner, general)).GetProperty("people").EnumerateArray().Select(id => id.GetString()).ToArray();
        Assert.DoesNotContain(alexId, everyone);
        Assert.DoesNotContain(samId, everyone);
        // What Alex wrote stays, attachment and all; what was nobody's, or only about to be sent, doesn't.
        Assert.Equal(["Here it is"], await BodiesAsync(owner, general));
        Assert.True(File.Exists(Path.Combine(files, attachment)));
        Assert.False(File.Exists(stray));
        Assert.False(File.Exists(Path.Combine(_host, ".chat", "uploads", waiting.GetProperty("id").GetString()!)));
    }

    [Fact]
    public async Task A_message_keeps_the_marks_writing_right_to_left_needs_but_nothing_that_turns_it_around()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var general = await GeneralAsync(owner);
        // Right-to-left override: "https://example.com/\u202Emoc.elgoog" would be drawn ending in google.com.
        await PostAsync(owner, general, "See https://example.com/\u202Emoc.elgoog\u202C and \u2067\u05E9\u05DC\u05D5\u05DD\u2069\u200F!");
        Assert.Equal(["See https://example.com/moc.elgoog and \u05E9\u05DC\u05D5\u05DD\u200F!"], await BodiesAsync(owner, general));
    }

    [Fact]
    public async Task A_channel_is_archived_by_whoever_made_it_and_deleted_only_by_an_administrator()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var sam = await app.AddUserAsync(owner, "sam");
        var trip = (await ChannelAsync(alex, "Trip")).GetProperty("id").GetString()!;
        await OkAsync(sam.PostAsync($"/api/chat/conversations/{trip}/join", null));

        // Anybody in it can rename it, but only its maker archives it.
        var renamed = await OkAsync(sam.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { name = "Trip to Lisbon", topic = "June" }));
        Assert.Equal("Trip to Lisbon", renamed.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusAsync(sam.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true })));
        await OkAsync(alex.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true }));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(sam.PostAsJsonAsync($"/api/chat/conversations/{trip}/messages", new { body = "One more thing" })));

        // An account can take only itself out of a channel; an administrator anybody.
        var samId = await MyIdAsync(sam);
        await OkAsync(alex.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = false }));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.DeleteAsync($"/api/chat/conversations/{trip}/people/{samId}")));

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.DeleteAsync($"/api/host/chat/channels/{trip}")));
        await OkAsync(owner.DeleteAsync($"/api/host/chat/channels/{trip}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(sam.GetAsync($"/api/chat/conversations/{trip}/messages")));
    }

    [Fact]
    public async Task An_administrator_deletes_a_channel_from_Chat_with_everything_in_it()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        var trip = (await ChannelAsync(alex, "Trip")).GetProperty("id").GetString()!;
        var upload = await OkAsync(alex.PostAsync("/api/chat/uploads?name=tickets.txt", new StringContent("two seats")));
        var message = await PostAsync(alex, trip, "Tickets", upload.GetProperty("id").GetString()!);
        var attachment = message.GetProperty("attachments")[0].GetProperty("id").GetString()!;
        var file = Path.Combine(_host, ".chat", "files", attachment);
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{trip}/messages",
            new { body = "Seats 4 and 5", thread = message.GetProperty("id").GetInt64() }));
        Assert.True(File.Exists(file));

        // Whoever made it can archive it but not delete it, and each app is told which of the two it may offer.
        var theirs = await ConversationIn(alex, trip);
        Assert.True(theirs.GetProperty("canArchive").GetBoolean());
        Assert.False(theirs.GetProperty("canDelete").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.DeleteAsync($"/api/chat/conversations/{trip}")));
        Assert.Equal(["Tickets"], await BodiesAsync(alex, trip));

        // #general stays, and direct messages are closed instead.
        Assert.False((await ConversationIn(owner, general)).GetProperty("canDelete").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.DeleteAsync($"/api/chat/conversations/{general}")));
        var direct = (await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations",
            new { kind = "direct", people = new[] { await MyIdAsync(alex) } })));
        Assert.False(direct.GetProperty("canDelete").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(owner.DeleteAsync($"/api/chat/conversations/{direct.GetProperty("id").GetString()}")));

        // A private channel an administrator isn't in is as missing here as it is everywhere else in Chat.
        var secret = (await ChannelAsync(alex, "Surprise", isPrivate: true)).GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.DeleteAsync($"/api/chat/conversations/{secret}")));
        await ConversationIn(alex, secret);

        // An open one can be deleted without joining it, archived or not. It goes from everybody's list, with its
        // messages, its files and its threads, and everybody's apps are told to look again.
        await OkAsync(alex.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true }));
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}"))).GetProperty("canDelete").GetBoolean());
        Assert.Single((await OkAsync(alex.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());
        var cursor = (await OverviewAsync(alex)).GetProperty("cursor").GetInt64();
        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}"));

        var changes = await OkAsync(alex.GetAsync($"/api/chat/changes?since={cursor}"));
        Assert.True(changes.GetProperty("list").GetBoolean());
        Assert.True(changes.GetProperty("threads").GetBoolean());
        Assert.DoesNotContain(trip, (await OverviewAsync(alex)).GetProperty("conversations").ToString());
        Assert.Empty((await OkAsync(alex.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync($"/api/chat/conversations/{trip}/messages")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync($"/api/chat/attachments/{attachment}")));
        Assert.False(File.Exists(file));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}")));

        // Its name is free for another.
        await ChannelAsync(alex, "Trip");
    }

    [Fact]
    public async Task The_list_says_what_each_conversation_last_said()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await MyIdAsync(alex);
        var general = await GeneralAsync(owner);
        Assert.Equal(JsonValueKind.Null, (await ConversationIn(owner, general)).GetProperty("last").ValueKind);

        var first = await PostAsync(alex, general, "First");
        var upload = await OkAsync(owner.PostAsync("/api/chat/uploads?name=list.txt", new StringContent("milk")));
        var newest = await PostAsync(owner, general, $"Thanks <@{alexId}>,\n\ngot it", upload.GetProperty("id").GetString()!);
        var last = (await ConversationIn(alex, general)).GetProperty("last");
        Assert.Equal(await MyIdAsync(owner), last.GetProperty("author").GetString());
        Assert.Equal($"Thanks <@{alexId}>, got it", last.GetProperty("text").GetString());
        Assert.Equal(1, last.GetProperty("attachments").GetInt32());

        Assert.Equal(newest.GetProperty("createdAt").GetDateTimeOffset(),
            (await ConversationIn(alex, general)).GetProperty("lastMessageAt").GetDateTimeOffset());

        // Deleted, the one before it is what was last said, and when.
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{newest.GetProperty("id").GetInt64()}"));
        foreach (var conversation in new[] { await ConversationIn(alex, general), await OkAsync(alex.GetAsync($"/api/chat/conversations/{general}")) })
        {
            Assert.Equal("First", conversation.GetProperty("last").GetProperty("text").GetString());
            Assert.Equal(first.GetProperty("createdAt").GetDateTimeOffset(), conversation.GetProperty("lastMessageAt").GetDateTimeOffset());
        }

        // With nothing left, nothing was said, at no time.
        await OkAsync(alex.DeleteAsync($"/api/chat/messages/{first.GetProperty("id").GetInt64()}"));
        var empty = await ConversationIn(alex, general);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("last").ValueKind);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("lastMessageAt").ValueKind);

        // A long one is cut short, and never partway through a mention.
        var excerpt = Homebase.Core.Chat.ChatService.Excerpt(new string('x', 150) + $" <@{alexId}> and more");
        Assert.Equal(new string('x', 150) + "…", excerpt);
    }

    [Fact]
    public async Task Nothing_under_chat_answers_anybody_not_signed_in()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var general = await GeneralAsync(owner);
        var anonymous = app.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous.GetAsync($"/api/chat/conversations/{general}/messages")));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous.GetAsync("/api/chat/changes")));
    }
}
