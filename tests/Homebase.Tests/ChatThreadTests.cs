using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;

namespace Homebase.Tests;

/// <summary>
/// Threads, reactions and GIFs (docs/chat.md). A reply stays with the message it answers and out of the conversation,
/// unless it's sent there too; whoever started, replied in or was mentioned in a thread follows it, and their list of
/// threads says what's new. Reactions take one emoji and nothing else, and tell nobody. A GIF can only name a picture at
/// GIPHY, and only while GIFs are on. None of it reaches anybody who isn't in the conversation.
/// </summary>
public sealed class ChatThreadTests : IDisposable
{
    private const string WebKey = "web-key-for-tests";
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatThreadTests()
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

    private async Task<(TestHost App, HttpClient Owner)> StartAsync(bool gifs = false)
    {
        var app = new TestHost(_config, settings: new Dictionary<string, string?>
        {
            ["Homebase:Chat:Giphy:WebKey"] = gifs ? WebKey : "",
            ["Homebase:Chat:Giphy:IosKey"] = gifs ? "ios-key-for-tests" : "",
        });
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

    private static async Task<string> IdAsync(HttpClient client) =>
        (await OverviewAsync(client)).GetProperty("me").GetProperty("id").GetString()!;

    private static async Task<string> GeneralAsync(HttpClient client) =>
        (await OverviewAsync(client)).GetProperty("conversations").EnumerateArray()
        .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;

    private static async Task<JsonElement> ConversationIn(HttpClient client, string id) =>
        (await OverviewAsync(client)).GetProperty("conversations").EnumerateArray()
        .Single(conversation => conversation.GetProperty("id").GetString() == id);

    private static async Task<string> ChannelAsync(HttpClient client, string name, bool isPrivate = false, params string[] people) =>
        (await OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate, people })))
        .GetProperty("id").GetString()!;

    private static async Task<long> PostAsync(HttpClient client, string conversation, string body, long? thread = null, bool shown = false) =>
        (await OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages",
            new { body, attachments = Array.Empty<string>(), thread, shown }))).GetProperty("id").GetInt64();

    private static async Task<string[]> BodiesAsync(HttpClient client, string conversation) =>
        (await OkAsync(client.GetAsync($"/api/chat/conversations/{conversation}/messages")))
        .GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("body").GetString()!).ToArray();

    private static async Task<JsonElement> MessageIn(HttpClient client, string conversation, long id) =>
        (await OkAsync(client.GetAsync($"/api/chat/conversations/{conversation}/messages")))
        .GetProperty("messages").EnumerateArray().Single(message => message.GetProperty("id").GetInt64() == id);

    private static Task<JsonElement> ThreadAsync(HttpClient client, long message) =>
        OkAsync(client.GetAsync($"/api/chat/messages/{message}/thread"));

    private static async Task<int> UnreadThreadsAsync(HttpClient client) =>
        (await OverviewAsync(client)).GetProperty("threads").GetInt32();

    private static Task<HttpResponseMessage> ReactAsync(HttpClient client, long message, string emoji, bool on = true) =>
        client.PutAsJsonAsync($"/api/chat/messages/{message}/reactions", new { emoji, on });

    private static object Gif(string id = "abc123XYZ") =>
        new { id, width = 356, height = 200, title = "Happy Dance GIF", user = "somebody" };

    private static Task<HttpResponseMessage> SendGifAsync(HttpClient client, string conversation, object gif, string body = "") =>
        client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, gif });

    [Fact]
    public async Task A_reply_stays_with_its_message_and_out_of_the_conversation_unless_sent_there_too()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);
        await GeneralAsync(jo);

        var question = await PostAsync(owner, general, "Who's cooking tonight?");
        var readTo = (await ConversationIn(alex, general)).GetProperty("lastMessage").GetInt64();
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/read", new { to = readTo }));

        var reply = await PostAsync(alex, general, "I can", thread: question);
        // A reply to a reply goes in the same thread: threads don't nest.
        var again = await PostAsync(jo, general, "I'll help", thread: reply);
        Assert.Equal(["Who's cooking tonight?"], await BodiesAsync(owner, general));
        // Replies don't make the conversation new, or move on what it last said.
        var conversation = await ConversationIn(alex, general);
        Assert.Equal(0, conversation.GetProperty("unread").GetInt32());
        Assert.Equal("Who's cooking tonight?", conversation.GetProperty("last").GetProperty("text").GetString());
        Assert.Equal(question, conversation.GetProperty("lastMessage").GetInt64());

        // The message shows its thread: how many, who last replied, and whether the person asking follows it.
        var shown = await MessageIn(owner, general, question);
        var replies = shown.GetProperty("replies");
        Assert.Equal(2, replies.GetProperty("count").GetInt32());
        Assert.Equal([await IdAsync(jo), await IdAsync(alex)], replies.GetProperty("people").EnumerateArray().Select(p => p.GetString()!).ToArray());
        Assert.True(replies.GetProperty("following").GetBoolean());
        Assert.Equal(2, replies.GetProperty("unread").GetInt32());

        // The thread itself: the message and its replies, from the message or from any reply in it.
        var thread = await ThreadAsync(owner, again);
        Assert.Equal(question, thread.GetProperty("message").GetProperty("id").GetInt64());
        Assert.Equal(["I can", "I'll help"], thread.GetProperty("replies").EnumerateArray().Select(m => m.GetProperty("body").GetString()!).ToArray());
        Assert.All(thread.GetProperty("replies").EnumerateArray(), m => Assert.Equal(question, m.GetProperty("thread").GetInt64()));
        Assert.Equal("jo", thread.GetProperty("people").GetProperty(await IdAsync(jo)).GetProperty("name").GetString());

        // Sent to the conversation too, it's there with the start of what it answers, and counts as new.
        var both = await PostAsync(jo, general, "Pasta it is", thread: question, shown: true);
        Assert.Equal(["Who's cooking tonight?", "Pasta it is"], await BodiesAsync(owner, general));
        var inConversation = await MessageIn(owner, general, both);
        Assert.True(inConversation.GetProperty("shown").GetBoolean());
        Assert.Equal("Who's cooking tonight?", inConversation.GetProperty("answers").GetProperty("text").GetString());
        Assert.Equal(1, (await ConversationIn(alex, general)).GetProperty("unread").GetInt32());

        // Deleting the message keeps its place and its replies.
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{question}"));
        var gone = await ThreadAsync(alex, question);
        Assert.True(gone.GetProperty("message").GetProperty("deleted").GetBoolean());
        Assert.Equal(3, gone.GetProperty("replies").GetArrayLength());
        Assert.Equal(3, (await MessageIn(alex, general, question)).GetProperty("replies").GetProperty("count").GetInt32());
        // A reply can still go in the thread it had, but a deleted message with no replies can't start one.
        await PostAsync(alex, general, "Still on?", thread: question);
        var lonely = await PostAsync(owner, general, "Typo");
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{lonely}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/messages",
            new { body = "What typo?", thread = lonely })));
    }

    [Fact]
    public async Task A_reply_kept_to_its_thread_makes_nothing_new_in_the_conversation_however_it_is_asked_for()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);
        var alexId = await IdAsync(alex);
        var question = await PostAsync(alex, general, "Bins tonight?");
        await PostAsync(owner, general, $"<@{alexId}> yes, yours", thread: question);

        // The list and the conversation on its own say the same: nothing new, nobody mentioned.
        var listed = await ConversationIn(alex, general);
        var described = await OkAsync(alex.GetAsync($"/api/chat/conversations/{general}"));
        foreach (var conversation in new[] { listed, described })
        {
            Assert.Equal(0, conversation.GetProperty("unread").GetInt32());
            Assert.Equal(0, conversation.GetProperty("mentions").GetInt32());
        }
        // The thread has it instead.
        Assert.Equal(1, await UnreadThreadsAsync(alex));
    }

    [Fact]
    public async Task Whoever_started_replied_or_was_mentioned_follows_the_thread_and_their_list_says_what_is_new()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var sam = await app.AddUserAsync(owner, "sam");
        var general = await GeneralAsync(owner);
        foreach (var client in new[] { alex, jo, sam }) await GeneralAsync(client);
        var joId = await IdAsync(jo);

        var question = await PostAsync(owner, general, "Holiday plans?");
        Assert.Equal(0, await UnreadThreadsAsync(owner));
        var cursor = (await OverviewAsync(owner)).GetProperty("cursor").GetInt64();
        await PostAsync(alex, general, "Beach", thread: question);

        // Whoever wrote the message follows it once it's replied to, and is told their threads changed; somebody not in
        // the thread isn't.
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("threads").GetBoolean());
        Assert.False((await OkAsync(sam.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("threads").GetBoolean());
        Assert.Equal(1, await UnreadThreadsAsync(owner));
        Assert.Equal(0, await UnreadThreadsAsync(alex));
        Assert.Equal(0, await UnreadThreadsAsync(sam));

        // Mentioned in a reply, they follow it from then on.
        await PostAsync(alex, general, $"<@{joId}> are you in?", thread: question);
        Assert.Equal(1, await UnreadThreadsAsync(jo));
        var list = await OkAsync(jo.GetAsync("/api/chat/threads"));
        var followed = Assert.Single(list.GetProperty("threads").EnumerateArray());
        Assert.Equal(question, followed.GetProperty("message").GetProperty("id").GetInt64());
        Assert.Equal($"<@{joId}> are you in?", followed.GetProperty("latest").GetProperty("body").GetString());
        Assert.Empty((await OkAsync(sam.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());

        // Reading it marks it read, and only ever moves on.
        var newest = followed.GetProperty("latest").GetProperty("id").GetInt64();
        await OkAsync(jo.PostAsJsonAsync($"/api/chat/messages/{question}/read", new { to = newest }));
        Assert.Equal(0, await UnreadThreadsAsync(jo));
        await OkAsync(jo.PostAsJsonAsync($"/api/chat/messages/{question}/read", new { to = 1 }));
        Assert.Equal(0, await UnreadThreadsAsync(jo));

        // Stopping following it takes it out of their list; being mentioned again follows it again.
        await OkAsync(jo.PutAsJsonAsync($"/api/chat/messages/{question}/follow", new { on = false }));
        await PostAsync(alex, general, "Mountains then", thread: question);
        Assert.Equal(0, await UnreadThreadsAsync(jo));
        Assert.Empty((await OkAsync(jo.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());
        await PostAsync(alex, general, $"<@{joId}> last call", thread: question);
        Assert.Equal(1, await UnreadThreadsAsync(jo));

        // Following one by hand counts what's there as seen.
        await OkAsync(sam.PutAsJsonAsync($"/api/chat/messages/{question}/follow", new { on = true }));
        Assert.Equal(0, await UnreadThreadsAsync(sam));
        Assert.True((await ThreadAsync(sam, question)).GetProperty("following").GetBoolean());
        await PostAsync(owner, general, "Booked", thread: question);
        Assert.Equal(1, await UnreadThreadsAsync(sam));

        // The list puts the thread with the newest reply first.
        var other = await PostAsync(jo, general, "Bins?");
        await PostAsync(owner, general, "Done", thread: other);
        Assert.Equal([other, question], (await OkAsync(jo.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray()
            .Select(thread => thread.GetProperty("message").GetProperty("id").GetInt64()).ToArray());
    }

    [Fact]
    public async Task A_thread_pages_as_a_conversation_does_and_counts_only_what_stayed_in_it_as_new()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);
        var question = await PostAsync(owner, general, "Twelve days of Christmas?");
        var ids = new List<long>();
        for (var day = 1; day <= 12; day++) ids.Add(await PostAsync(alex, general, $"Day {day}", thread: question));
        string[] Bodies(JsonElement page) => page.GetProperty("replies").EnumerateArray().Select(m => m.GetProperty("body").GetString()!).ToArray();

        // The newest first, oldest first within the page; then those before; or, from a reply, those after.
        var newest = await OkAsync(owner.GetAsync($"/api/chat/messages/{question}/thread?limit=5"));
        Assert.Equal(["Day 8", "Day 9", "Day 10", "Day 11", "Day 12"], Bodies(newest));
        Assert.True(newest.GetProperty("more").GetBoolean());
        var before = await OkAsync(owner.GetAsync($"/api/chat/messages/{question}/thread?limit=5&before={ids[7]}"));
        Assert.Equal(["Day 3", "Day 4", "Day 5", "Day 6", "Day 7"], Bodies(before));
        var after = await OkAsync(owner.GetAsync($"/api/chat/messages/{question}/thread?limit=5&after=0"));
        Assert.Equal(["Day 1", "Day 2", "Day 3", "Day 4", "Day 5"], Bodies(after));
        Assert.Equal("Twelve days of Christmas?", after.GetProperty("message").GetProperty("body").GetString());

        // Read to the end, a reply also sent to the conversation is new there, and not again in the thread.
        await OkAsync(owner.PostAsJsonAsync($"/api/chat/messages/{question}/read", new { to = ids[^1] }));
        Assert.Equal(0, await UnreadThreadsAsync(owner));
        await PostAsync(alex, general, "Five gold rings!", thread: question, shown: true);
        Assert.Equal(0, await UnreadThreadsAsync(owner));
        Assert.Equal(0, (await MessageIn(owner, general, question)).GetProperty("replies").GetProperty("unread").GetInt32());
        Assert.Equal(1, (await ConversationIn(owner, general)).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task In_direct_messages_everybody_follows_every_thread()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await IdAsync(alex);
        var direct = (await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { alexId } })))
            .GetProperty("id").GetString()!;
        var mine = await PostAsync(owner, direct, "Note to self: milk");
        await PostAsync(owner, direct, "and eggs", thread: mine);
        Assert.Equal(1, await UnreadThreadsAsync(alex));
    }

    [Fact]
    public async Task A_thread_is_not_found_by_anybody_not_in_its_conversation()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var secret = await ChannelAsync(owner, "surprise-party", isPrivate: true);
        var plan = await PostAsync(owner, secret, "Cake at 4");
        var reply = await PostAsync(owner, secret, "Candles too", thread: plan);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync($"/api/chat/messages/{plan}/thread")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync($"/api/chat/messages/{reply}/thread")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.PutAsJsonAsync($"/api/chat/messages/{plan}/follow", new { on = true })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.PostAsJsonAsync($"/api/chat/messages/{plan}/read", new { to = reply })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReactAsync(alex, plan, "🎉")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{secret}/messages",
            new { body = "Can I come?", thread = plan })));
        // Nor can a reply be sent into another conversation's thread.
        var general = await GeneralAsync(alex);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/messages",
            new { body = "Sneaky", thread = plan })));
        Assert.Equal(["Cake at 4"], await BodiesAsync(owner, secret));
        Assert.Single((await ThreadAsync(owner, plan)).GetProperty("replies").EnumerateArray());
    }

    [Fact]
    public async Task Reactions_take_one_emoji_tell_nobody_and_go_with_the_message()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);
        var alexId = await IdAsync(alex);
        var ownerId = await IdAsync(owner);
        var news = await PostAsync(owner, general, "The baby is here!");
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{general}/read", new { to = news }));

        var reacted = await OkAsync(ReactAsync(alex, news, "🎉"));
        await OkAsync(ReactAsync(owner, news, "🎉"));
        await OkAsync(ReactAsync(alex, news, "❤️"));
        // Choosing the same again changes nothing.
        await OkAsync(ReactAsync(alex, news, "🎉"));
        Assert.Equal("🎉", reacted.GetProperty("reactions")[0].GetProperty("emoji").GetString());
        var message = await MessageIn(owner, general, news);
        var reactions = message.GetProperty("reactions").EnumerateArray()
            .Select(reaction => (reaction.GetProperty("emoji").GetString()!,
                reaction.GetProperty("people").EnumerateArray().Select(person => person.GetString()!).ToArray()))
            .ToArray();
        Assert.Equal([("🎉", [alexId, ownerId]), ("❤️", [alexId])], reactions);
        // Who reacted is named.
        Assert.Equal("alex", (await OkAsync(owner.GetAsync($"/api/chat/conversations/{general}/messages")))
            .GetProperty("people").GetProperty(alexId).GetProperty("name").GetString());
        // A reaction doesn't make the conversation new.
        Assert.Equal(0, (await ConversationIn(alex, general)).GetProperty("unread").GetInt32());

        // Taking one back.
        await OkAsync(ReactAsync(alex, news, "🎉", on: false));
        Assert.Equal([ownerId], (await MessageIn(owner, general, news)).GetProperty("reactions")[0].GetProperty("people")
            .EnumerateArray().Select(person => person.GetString()!).ToArray());

        // One emoji, skin tone, joined or flag and all; never words, two at once, or nothing.
        foreach (var emoji in new[] { "👍🏽", "👩‍👩‍👧", "🇬🇧", "1️⃣", "🏴󠁧󠁢󠁳󠁣󠁴󠁿", "✔️" })
            await OkAsync(ReactAsync(alex, news, emoji));
        foreach (var words in new[] { "ok", "👍👍", "", "1", "‮oops", "<b>", "🏽" })
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(ReactAsync(alex, news, words)));

        // Up to twenty different emoji on a message.
        var many = new[] { "😀", "😃", "😄", "😁", "😆", "😅", "🤣", "😂", "🙂", "🙃", "😉", "😊", "😇", "🥰", "😍", "🤩", "😘", "😗", "😚", "😙" };
        var busy = await PostAsync(owner, general, "React away");
        foreach (var emoji in many) await OkAsync(ReactAsync(alex, busy, emoji));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(ReactAsync(alex, busy, "🤔")));
        await OkAsync(ReactAsync(owner, busy, "😀"));

        // Deleting the message takes its reactions, and a deleted message can't be reacted to.
        await OkAsync(owner.DeleteAsync($"/api/chat/messages/{news}"));
        Assert.Empty((await MessageIn(owner, general, news)).GetProperty("reactions").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReactAsync(alex, news, "😢")));
    }

    [Fact]
    public async Task Looking_in_on_an_open_channel_is_not_enough_to_react_or_follow()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var recipes = await ChannelAsync(owner, "recipes");
        var soup = await PostAsync(owner, recipes, "Soup");
        await PostAsync(owner, recipes, "With bread", thread: soup);

        // They can read the thread, as they can the channel.
        Assert.Single((await ThreadAsync(alex, soup)).GetProperty("replies").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(ReactAsync(alex, soup, "😋")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.PutAsJsonAsync($"/api/chat/messages/{soup}/follow", new { on = true })));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{recipes}/messages",
            new { body = "Yum", thread = soup })));
    }

    [Fact]
    public async Task A_chat_from_before_threads_takes_replies_reactions_and_GIFs_once_opened()
    {
        var (app, owner) = await StartAsync(gifs: true);
        using var _ = app;
        var ownerId = await IdAsync(owner);
        // The chat as phase 1 kept it: no notify, no threads, no GIFs, no followers, no reactions.
        var store = Path.Combine(_host, ".chat");
        foreach (var name in Directory.EnumerateFiles(store, "chat.db*")) File.Delete(name);
        const string general = "0123456789abcdef0123456789abcdef";
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                   $"Data Source={Path.Combine(store, "chat.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE conversations (id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT, name_key TEXT UNIQUE, topic TEXT,
                    private INTEGER NOT NULL DEFAULT 0, everyone INTEGER NOT NULL DEFAULT 0, direct_key TEXT UNIQUE,
                    created_by TEXT, created_at TEXT NOT NULL, archived_at TEXT, last_message INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE people (conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE, person TEXT NOT NULL,
                    guest INTEGER NOT NULL DEFAULT 0, joined_at TEXT NOT NULL, read_to INTEGER NOT NULL DEFAULT 0,
                    closed INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (conversation, person));
                CREATE TABLE messages (id INTEGER PRIMARY KEY AUTOINCREMENT,
                    conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE, author TEXT NOT NULL,
                    body TEXT NOT NULL, created_at TEXT NOT NULL, edited_at TEXT, deleted_at TEXT);
                INSERT INTO conversations(id, kind, name, name_key, everyone, created_at, last_message)
                    VALUES ('{general}', 'channel', 'general', 'general', 1, '2026-12-01T00:00:00Z', 1);
                INSERT INTO people(conversation, person, joined_at) VALUES ('{general}', '{ownerId}', '2026-12-01T00:00:00Z');
                INSERT INTO messages(conversation, author, body, created_at) VALUES ('{general}', '{ownerId}', 'From before', '2026-12-01T00:00:00Z');
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        Assert.Equal(["From before"], await BodiesAsync(owner, general));
        await PostAsync(owner, general, "A reply", thread: 1);
        await OkAsync(ReactAsync(owner, 1, "👍"));
        await OkAsync(SendGifAsync(owner, general, Gif()));
        var old = await MessageIn(owner, general, 1);
        Assert.Equal(1, old.GetProperty("replies").GetProperty("count").GetInt32());
        Assert.Single(old.GetProperty("reactions").EnumerateArray());
        Assert.Equal(["From before", ""], await BodiesAsync(owner, general));
    }

    [Fact]
    public async Task Without_GIPHY_keys_there_are_no_GIFs_and_the_policy_stays_the_hosts_own()
    {
        var (app, owner) = await StartAsync(gifs: false);
        using var _ = app;
        var general = await GeneralAsync(owner);
        var overview = await OverviewAsync(owner);
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("gifs").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendGifAsync(owner, general, Gif())));
        var state = await OkAsync(owner.GetAsync("/api/host/chat/gifs"));
        Assert.False(state.GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.PutAsJsonAsync("/api/host/chat/gifs", new { on = true })));
        var page = await owner.GetAsync("/api/chat");
        Assert.DoesNotContain("giphy", page.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task A_GIF_names_a_picture_at_GIPHY_and_nothing_else_and_an_administrator_can_turn_GIFs_off()
    {
        var (app, owner) = await StartAsync(gifs: true);
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var general = await GeneralAsync(owner);
        await GeneralAsync(alex);

        // The apps are given the keys to search with, and the rating to start at.
        var settings = (await OverviewAsync(alex)).GetProperty("gifs");
        // Each app is given only its own key: the browser the web's, the iPhone app the iPhone's.
        Assert.Equal(WebKey, settings.GetProperty("key").GetString());
        Assert.DoesNotContain("ios-key-for-tests", await (await alex.GetAsync("/api/chat")).Content.ReadAsStringAsync());
        Assert.Equal("ios-key-for-tests",
            (await OkAsync(alex.GetAsync("/api/chat?app=iphone"))).GetProperty("gifs").GetProperty("key").GetString());
        Assert.Equal("pg", settings.GetProperty("rating").GetString());
        var page = await alex.GetAsync("/api/chat");
        var policy = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("https://media2.giphy.com", policy);
        Assert.Contains("connect-src 'self' https://api.giphy.com", policy);

        // Sent, it's kept as GIPHY's id for it, its size, title and who put it there, never an address, even one sent
        // along with it; and the list says GIF.
        var sent = await OkAsync(SendGifAsync(alex, general,
            new { id = "abc123XYZ", url = "https://example.com/tracker.gif", width = 356, height = 200, title = "Happy Dance GIF", user = "somebody" }));
        var gif = sent.GetProperty("gif");
        Assert.Equal("abc123XYZ", gif.GetProperty("id").GetString());
        Assert.Equal(356, gif.GetProperty("width").GetInt32());
        Assert.False(gif.TryGetProperty("url", out var _));
        Assert.DoesNotContain("example.com", sent.GetRawText());
        Assert.Equal("Happy Dance GIF", gif.GetProperty("title").GetString());
        Assert.Equal("GIF", (await ConversationIn(owner, general)).GetProperty("last").GetProperty("text").GetString());
        // It can't be edited, and deleting it takes it away.
        var id = sent.GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(alex.PatchAsJsonAsync($"/api/chat/messages/{id}", new { body = "hi" })));

        // An id is only letters and digits, so it names nothing but a GIF at GIPHY; and a GIF has a size. A GIF with
        // words or files is refused too.
        foreach (var wrong in new[] { "", "../x", "https://example.com/a.gif", "abc 123", "abc%2F", new string('a', 65) })
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(SendGifAsync(alex, general, Gif(wrong))));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(SendGifAsync(alex, general, new { id = "abc", width = 0, height = 1 })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(SendGifAsync(alex, general, new { id = "abc", width = 1, height = 5000 })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(SendGifAsync(alex, general, Gif(), body: "look")));

        await OkAsync(alex.DeleteAsync($"/api/chat/messages/{id}"));
        var gone = await MessageIn(owner, general, id);
        Assert.Equal(JsonValueKind.Null, gone.GetProperty("gif").ValueKind);

        // Members can't change the switch; an administrator can, and the rating.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.PutAsJsonAsync("/api/host/chat/gifs", new { on = false })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.PutAsJsonAsync("/api/host/chat/gifs", new { rating = "x" })));
        var changed = await OkAsync(owner.PutAsJsonAsync("/api/host/chat/gifs", new { rating = "g" }));
        Assert.Equal("g", changed.GetProperty("rating").GetString());
        Assert.Equal("g", (await OverviewAsync(alex)).GetProperty("gifs").GetProperty("rating").GetString());
        // Turned off, everybody's apps are told to read the list again, which no longer carries the keys.
        var before = (await OverviewAsync(alex)).GetProperty("cursor").GetInt64();
        var off = await OkAsync(owner.PutAsJsonAsync("/api/host/chat/gifs", new { on = false }));
        Assert.False(off.GetProperty("on").GetBoolean());
        Assert.True((await OkAsync(alex.GetAsync($"/api/chat/changes?since={before}"))).GetProperty("list").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await OverviewAsync(alex)).GetProperty("gifs").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendGifAsync(alex, general, Gif())));
        // The policy still allows GIPHY, so a page loaded now can show GIFs if they're turned on again.
        Assert.Contains("https://media2.giphy.com", (await alex.GetAsync("/api/chat")).Headers.GetValues("Content-Security-Policy").Single());
        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/gifs", new { on = true }));
        await OkAsync(SendGifAsync(alex, general, Gif()));
    }

    [Fact]
    public async Task Leaving_a_channel_stops_following_its_threads_and_keeps_how_far_they_were_read()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var recipes = await ChannelAsync(owner, "recipes");
        await OkAsync(alex.PostAsync($"/api/chat/conversations/{recipes}/join", null));
        await OkAsync(jo.PostAsync($"/api/chat/conversations/{recipes}/join", null));
        var alexId = await IdAsync(alex);

        var soup = await PostAsync(owner, recipes, "Soup");
        await PostAsync(alex, recipes, "With bread", thread: soup);
        var butter = await PostAsync(jo, recipes, "And butter", thread: soup);
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/messages/{soup}/read", new { to = butter }));
        Assert.Equal(0, await UnreadThreadsAsync(alex));

        // Gone from the channel: its threads leave the list, and what's said there meanwhile isn't new.
        await OkAsync(alex.PostAsync($"/api/chat/conversations/{recipes}/leave", null));
        await PostAsync(owner, recipes, "More salt", thread: soup);
        Assert.Equal(0, await UnreadThreadsAsync(alex));
        Assert.Empty((await OkAsync(alex.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());
        Assert.False((await ThreadAsync(alex, soup)).GetProperty("following").GetBoolean());

        // Back in, still not following, and not catching up on what was said while they were gone.
        await OkAsync(alex.PostAsync($"/api/chat/conversations/{recipes}/join", null));
        Assert.Equal(0, await UnreadThreadsAsync(alex));
        Assert.Empty((await OkAsync(alex.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray());

        // Mentioned again, they follow from where they'd read: the reply they had seen stays seen.
        await PostAsync(owner, recipes, $"<@{alexId}> taste this", thread: soup);
        Assert.Equal(1, await UnreadThreadsAsync(alex));
        var replies = (await ThreadAsync(alex, soup)).GetProperty("message").GetProperty("replies");
        Assert.True(replies.GetProperty("following").GetBoolean());
        Assert.Equal(2, replies.GetProperty("unread").GetInt32());
    }
}
