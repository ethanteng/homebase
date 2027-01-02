using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;

namespace Homebase.Tests;

/// <summary>
/// Chat notifications (docs/chat.md, Notifications): a phone registered for chat is told, through the relay with
/// <c>kind: "chat"</c> and nothing about the message, of direct messages and of mentions in channels, as each person has
/// it set for each conversation; never of what they wrote themselves; and of nothing once they've turned it off.
/// </summary>
public sealed class ChatPushTests : IDisposable
{
    private static readonly string AlexPhone = new('a', 64);
    private static readonly string JoPhone = new('b', 64);

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly Relay _relay = new();

    public ChatPushTests()
    {
        Directory.CreateDirectory(_temporary);
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The relay at uncloud.life, as the host sees it: keeping what it's sent.</summary>
    private sealed class Relay : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<JsonElement> _told = [];

        public IReadOnlyList<JsonElement> Told
        {
            get { lock (_lock) return _told.ToList(); }
        }

        public void Clear()
        {
            lock (_lock) _told.Clear();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
            lock (_lock) _told.Add(body);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> IdAsync(HttpClient client) =>
        (await OkAsync(client.GetAsync("/api/chat"))).GetProperty("me").GetProperty("id").GetString()!;

    private static Task<JsonElement> PostAsync(HttpClient client, string conversation, string body) =>
        OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, attachments = Array.Empty<string>() }));

    /// <summary>The phones told since the relay was last cleared, once whatever was sent has had time to arrive.</summary>
    private async Task<string[]> ToldAsync(int expected)
    {
        for (var waited = 0; waited < 50 && _relay.Told.Count < expected; waited++) await Task.Delay(50);
        // And a moment more, for anything that shouldn't have been sent.
        await Task.Delay(200);
        var told = _relay.Told;
        Assert.All(told, body => Assert.Equal("chat", body.GetProperty("kind").GetString()));
        _relay.Clear();
        return told.Select(body => body.GetProperty("token").GetString()!).Order().ToArray();
    }

    [Fact]
    public async Task A_guests_request_is_told_once_however_often_its_written_and_everything_once_accepted()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), mailPush: _relay,
            settings: new Dictionary<string, string?> { ["Homebase:Chat:PushGapSeconds"] = "0" });
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var alex = await app.AddUserAsync(owner, "alex");
        await OkAsync(alex.PutAsJsonAsync("/api/chat/device", new { token = AlexPhone, sandbox = true }));
        var trip = (await OkAsync(alex.PostAsJsonAsync("/api/chat/conversations", new { name = "trip" }))).GetProperty("id").GetString()!;
        var url = (await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        var walt = app.Anonymous();
        await OkAsync(walt.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name = "Walt" }));
        var direct = (await OkAsync(walt.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { await IdAsync(alex) } })))
            .GetProperty("id").GetString()!;

        var first = (await PostAsync(walt, direct, "Hello")).GetProperty("id").GetInt64();
        Assert.Equal([AlexPhone], await ToldAsync(1));
        await OkAsync(walt.DeleteAsync($"/api/chat/messages/{first}"));
        await PostAsync(walt, direct, "Hello again");
        Assert.Empty(await ToldAsync(0));
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{direct}/answer", new { accept = true }));
        await PostAsync(walt, direct, "Thanks");
        Assert.Equal([AlexPhone], await ToldAsync(1));
    }

    [Fact]
    public async Task Direct_messages_and_mentions_are_told_to_the_phones_of_whoever_has_them_on()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), mailPush: _relay,
            settings: new Dictionary<string, string?> { ["Homebase:Chat:PushGapSeconds"] = "0" });
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var alexId = await IdAsync(alex);
        var joId = await IdAsync(jo);
        await OkAsync(alex.PutAsJsonAsync("/api/chat/device", new { token = AlexPhone, sandbox = true }));
        await OkAsync(jo.PutAsJsonAsync("/api/chat/device", new { token = JoPhone }));
        var overview = await OkAsync(owner.GetAsync("/api/chat"));
        var general = overview.GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        var direct = (await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { alexId } })))
            .GetProperty("id").GetString()!;

        // A direct message: everything, to start with. Just the push address and the kind go to the relay.
        await PostAsync(owner, direct, "Dinner at seven?");
        Assert.Equal([AlexPhone], await ToldAsync(1));
        // What somebody writes themself isn't news to them.
        await PostAsync(alex, direct, "Yes!");
        Assert.Empty(await ToldAsync(0));

        // A channel: mentions only, to start with.
        await PostAsync(owner, general, "Bins tonight");
        Assert.Empty(await ToldAsync(0));
        await PostAsync(owner, general, $"<@{joId}> it's your turn");
        Assert.Equal([JoPhone], await ToldAsync(1));

        // Each sets each conversation as they like, and their other phones are told the list changed.
        var cursor = (await OkAsync(alex.GetAsync("/api/chat"))).GetProperty("cursor").GetInt64();
        var channelNow = await OkAsync(alex.PutAsJsonAsync($"/api/chat/conversations/{general}/notify", new { notify = "all" }));
        Assert.Equal("all", channelNow.GetProperty("notify").GetString());
        Assert.True((await OkAsync(alex.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        Assert.False((await OkAsync(jo.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        await OkAsync(alex.PutAsJsonAsync($"/api/chat/conversations/{direct}/notify", new { notify = "none" }));
        await PostAsync(owner, general, "Anybody seen my keys?");
        Assert.Equal([AlexPhone], await ToldAsync(1));
        await PostAsync(owner, direct, "Bring wine");
        Assert.Empty(await ToldAsync(0));
        var alexList = (await OkAsync(alex.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .ToDictionary(conversation => conversation.GetProperty("id").GetString()!, conversation => conversation.GetProperty("notify").GetString());
        Assert.Equal("all", alexList[general]);
        Assert.Equal("none", alexList[direct]);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await alex.PutAsJsonAsync($"/api/chat/conversations/{general}/notify", new { notify = "sometimes" })).StatusCode);

        // Turned off on the phone, it's told of nothing.
        await OkAsync(alex.DeleteAsync("/api/chat/device"));
        await PostAsync(owner, general, $"<@{alexId}> <@{joId}> meeting at noon");
        Assert.Equal([JoPhone], await ToldAsync(1));

        // Signed out, its session's phone goes with it.
        await OkAsync(jo.DeleteAsync("/api/session"));
        await PostAsync(owner, general, $"<@{joId}> are you there?");
        Assert.Empty(await ToldAsync(0));
    }

    [Fact]
    public async Task An_edit_tells_only_whoever_it_newly_mentions()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), mailPush: _relay,
            settings: new Dictionary<string, string?> { ["Homebase:Chat:PushGapSeconds"] = "0" });
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var alexId = await IdAsync(alex);
        var joId = await IdAsync(jo);
        await OkAsync(alex.PutAsJsonAsync("/api/chat/device", new { token = AlexPhone }));
        await OkAsync(jo.PutAsJsonAsync("/api/chat/device", new { token = JoPhone }));
        var general = (await OkAsync(owner.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        Task<JsonElement> EditAsync(long id, string body) =>
            OkAsync(owner.PatchAsJsonAsync($"/api/chat/messages/{id}", new { body }));

        var message = (await PostAsync(owner, general, "Bins tonight")).GetProperty("id").GetInt64();
        Assert.Empty(await ToldAsync(0));

        // Mentioned in an edit, as if the message had mentioned them when it came.
        await EditAsync(message, $"<@{joId}> bins tonight");
        Assert.Equal([JoPhone], await ToldAsync(1));
        // Already mentioned, a fixed typo says nothing again; somebody added is told, and only they are.
        await EditAsync(message, $"<@{joId}> bins tonight!");
        Assert.Empty(await ToldAsync(0));
        await EditAsync(message, $"<@{joId}> <@{alexId}> bins tonight!");
        Assert.Equal([AlexPhone], await ToldAsync(1));

        // Told of nothing in it, a mention added later tells them nothing either.
        await OkAsync(jo.PutAsJsonAsync($"/api/chat/conversations/{general}/notify", new { notify = "none" }));
        var another = (await PostAsync(owner, general, "Recycling too")).GetProperty("id").GetInt64();
        Assert.Empty(await ToldAsync(0));
        await EditAsync(another, $"<@{joId}> recycling too");
        Assert.Empty(await ToldAsync(0));
    }

    [Fact]
    public async Task A_reply_tells_whoever_follows_its_thread_and_a_reaction_tells_nobody()
    {
        var samPhone = new string('c', 64);
        using var app = new TestHost(Path.Combine(_temporary, "Config"), mailPush: _relay,
            settings: new Dictionary<string, string?> { ["Homebase:Chat:PushGapSeconds"] = "0" });
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var alex = await app.AddUserAsync(owner, "alex");
        var jo = await app.AddUserAsync(owner, "jo");
        var sam = await app.AddUserAsync(owner, "sam");
        var joId = await IdAsync(jo);
        await IdAsync(sam);
        await OkAsync(alex.PutAsJsonAsync("/api/chat/device", new { token = AlexPhone }));
        await OkAsync(jo.PutAsJsonAsync("/api/chat/device", new { token = JoPhone }));
        await OkAsync(sam.PutAsJsonAsync("/api/chat/device", new { token = samPhone }));
        var general = (await OkAsync(owner.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        // Sam is told of everything said in #general, but isn't in the thread.
        await OkAsync(sam.PutAsJsonAsync($"/api/chat/conversations/{general}/notify", new { notify = "all" }));
        Task<JsonElement> ReplyAsync(HttpClient client, long thread, string body, bool shown = false) =>
            OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{general}/messages", new { body, thread, shown }));

        var plans = (await PostAsync(alex, general, "Plans for Saturday?")).GetProperty("id").GetInt64();
        Assert.Equal([samPhone], await ToldAsync(1));

        // Whoever wrote the message follows its thread, and is told of the replies; nobody else is.
        await ReplyAsync(owner, plans, "Zoo?");
        Assert.Equal([AlexPhone], await ToldAsync(1));
        // A reaction tells nobody.
        await OkAsync(jo.PutAsJsonAsync($"/api/chat/messages/{plans}/reactions", new { emoji = "👍", on = true }));
        Assert.Empty(await ToldAsync(0));
        // Whoever a reply mentions is told, and follows it from then on.
        await ReplyAsync(owner, plans, $"<@{joId}> can you drive?");
        Assert.Equal([AlexPhone, JoPhone], await ToldAsync(2));
        await ReplyAsync(owner, plans, "We leave at ten");
        Assert.Equal([AlexPhone, JoPhone], await ToldAsync(2));
        // Somebody who chose nothing for the conversation isn't told of its threads either.
        await OkAsync(alex.PutAsJsonAsync($"/api/chat/conversations/{general}/notify", new { notify = "none" }));
        await ReplyAsync(owner, plans, "Bring snacks");
        Assert.Equal([JoPhone], await ToldAsync(1));
        // Sent to the conversation too, it tells whoever is told of everything there as well.
        await ReplyAsync(owner, plans, "Zoo it is!", shown: true);
        Assert.Equal([JoPhone, samPhone], await ToldAsync(2));
    }
}
