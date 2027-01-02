using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Direct messages with guests in them (docs/chat.md, Direct messages with guests): with whoever they share a channel or a
/// space with and nobody else, one message until it's accepted, and none once somebody is blocked or they share nothing.
/// </summary>
public sealed class ChatGuestDirectTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatGuestDirectTests()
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

    private static string Id(JsonElement of) => of.GetProperty("id").GetString()!;
    private static string? State(JsonElement of) => of.GetProperty("state").GetString();

    private static async Task<string> ChannelAsync(HttpClient client, string name, bool isPrivate = false) =>
        Id(await OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate })));

    /// <summary>A guest asked into a channel by link, and their id.</summary>
    private static async Task<(HttpClient Client, string Id)> GuestAsync(TestHost app, HttpClient owner, string channel, string name)
    {
        var made = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{channel}/invitations", new { lasts = "week" }));
        var url = made.GetProperty("invitation").GetProperty("url").GetString()!;
        var guest = app.Anonymous();
        await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name }));
        return (guest, await MeAsync(guest));
    }

    private static async Task<string> MeAsync(HttpClient client) => Id(await OkAsync(client.GetAsync("/api/chat/me")));

    private static Task<JsonElement> ListAsync(HttpClient client) => OkAsync(client.GetAsync("/api/chat"));

    private static async Task<JsonElement[]> DirectsAsync(HttpClient client) =>
        (await ListAsync(client)).GetProperty("conversations").EnumerateArray()
        .Where(one => one.GetProperty("kind").GetString() == "direct").ToArray();

    private static async Task<string[]> CanMessageAsync(HttpClient client) =>
        (await ListAsync(client)).GetProperty("canMessage").EnumerateArray().Select(one => one.GetString()!).Order().ToArray();

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, params string[] people) =>
        client.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people });

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string conversation, string body, long? thread = null) =>
        client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, thread });

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient client, string conversation, bool accept) =>
        client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/answer", new { accept });

    private static Task<HttpResponseMessage> BlockAsync(HttpClient client, string person, bool on = true) =>
        client.PutAsJsonAsync($"/api/chat/people/{person}/block", new { on });

    private static Task<JsonElement> ConversationAsync(HttpClient client, string id) => OkAsync(client.GetAsync($"/api/chat/conversations/{id}"));

    [Fact]
    public async Task A_guest_writes_to_whoever_shares_a_channel_with_them_and_to_nobody_else()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var (alexId, ownerId) = (await MeAsync(alex), await MeAsync(owner));
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var other = await ChannelAsync(owner, "other");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var (tess, tessId) = await GuestAsync(app, owner, other, "Tess");

        Assert.Equal(new[] { ownerId, juneId }.Order(), await CanMessageAsync(walt));
        // An account can write to every other, and to the guests in its channels.
        Assert.Equal(new[] { alexId, waltId, juneId, tessId }.Order(), await CanMessageAsync(owner));
        Assert.Equal([ownerId], await CanMessageAsync(alex));

        // Somebody they share nothing with answers as somebody who isn't there.
        var refusals = new List<string>();
        foreach (var person in new[] { tessId, alexId, new string('a', 32) })
        {
            using var refused = await StartAsync(walt, person);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            refusals.Add(await refused.Content.ReadAsStringAsync());
        }
        Assert.Single(refusals.Distinct());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(StartAsync(alex, waltId)));
        // Two people, and no more, once one is a guest.
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(StartAsync(walt, juneId, ownerId)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(StartAsync(owner, alexId, waltId)));

        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        Assert.Equal(direct, Id(await OkAsync(StartAsync(walt, juneId))));
        // Nobody else can find it, an administrator included.
        foreach (var outsider in new[] { owner, tess })
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(outsider.GetAsync($"/api/chat/conversations/{direct}/messages")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(AnswerAsync(owner, direct, true)));
    }

    [Fact]
    public async Task The_first_message_is_a_request_until_its_accepted()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, _) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");

        var started = await OkAsync(StartAsync(walt, juneId));
        var direct = Id(started);
        Assert.Equal("new", State(started));
        // Opening it and writing nothing shows June nothing.
        Assert.Empty(await DirectsAsync(june));

        var first = (await OkAsync(SendAsync(walt, direct, "Saw your lemon tree question."))).GetProperty("id").GetInt64();
        Assert.Equal("waiting", State(Assert.Single(await DirectsAsync(walt))));
        var request = Assert.Single(await DirectsAsync(june));
        Assert.Equal("request", State(request));
        Assert.Equal(1, request.GetProperty("unread").GetInt32());

        // One message, in the conversation or a thread, which can still be put right; and no calls.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Hello?")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Hello?", first)));
        await OkAsync(walt.PatchAsJsonAsync($"/api/chat/messages/{first}", new { body = "About your lemon tree" }));
        var chat = app.Services.GetRequiredService<ChatService>();
        Assert.Throws<LibraryException>(() => chat.CallTitle(new ChatCaller(juneId, "June", false, Guest: true), direct));
        foreach (var participant in new[] { walt, june })
            Assert.Equal(HttpStatusCode.Forbidden,
                await StatusAsync(participant.PutAsJsonAsync($"/api/chat/messages/{first}/reactions", new { emoji = "👍", on = true })));

        Assert.Equal("open", State(await OkAsync(AnswerAsync(june, direct, true))));
        Assert.Equal("open", State(await ConversationAsync(walt, direct)));
        await OkAsync(walt.PutAsJsonAsync($"/api/chat/messages/{first}/reactions", new { emoji = "👍", on = true }));
        await OkAsync(SendAsync(june, direct, "Yes?"));
        await OkAsync(SendAsync(walt, direct, "Try a bigger pot."));
        Assert.Contains("June", chat.CallTitle(new ChatCaller(juneId, "June", false, Guest: true), direct));
    }

    [Fact]
    public async Task Answering_a_request_accepts_it_and_one_turned_down_stays_away()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var ownerId = await MeAsync(owner);
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, _) = await GuestAsync(app, owner, trip, "June");

        // From an account it's a request too, and writing back is enough, as it is from an app that knows nothing of requests.
        var fromOwner = Id(await OkAsync(StartAsync(owner, waltId)));
        await OkAsync(SendAsync(owner, fromOwner, "Hello Walt"));
        Assert.Equal("request", State(Assert.Single(await DirectsAsync(walt))));
        await OkAsync(SendAsync(walt, fromOwner, "Hello"));
        Assert.Equal("open", State(Assert.Single(await DirectsAsync(owner))));

        var fromJune = Id(await OkAsync(StartAsync(june, ownerId)));
        var first = (await OkAsync(SendAsync(june, fromJune, "Buy my seeds"))).GetProperty("id").GetInt64();
        await OkAsync(AnswerAsync(owner, fromJune, false));
        bool Closed(JsonElement[] directs) => directs.Single(one => Id(one) == fromJune).GetProperty("closed").GetBoolean();
        Assert.True(Closed(await DirectsAsync(owner)));
        Assert.Equal("waiting", State(await ConversationAsync(june, fromJune)));
        // Deleting it and writing again doesn't bring it back.
        await OkAsync(june.DeleteAsync($"/api/chat/messages/{first}"));
        await OkAsync(SendAsync(june, fromJune, "Really, buy my seeds"));
        Assert.True(Closed(await DirectsAsync(owner)));
        // Only Walt's answer is new.
        Assert.Equal(1, app.Services.GetRequiredService<ChatService>().NewSince(ownerId, DateTimeOffset.UtcNow.AddHours(-1)));
        // Going to them does, still to accept.
        Assert.Equal("request", State(await OkAsync(StartAsync(owner, await MeAsync(june)))));
        Assert.False(Closed(await DirectsAsync(owner)));
    }

    [Fact]
    public async Task Whoever_writes_first_is_the_one_asking_whoever_opened_it()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        Assert.Equal("new", State(await OkAsync(StartAsync(june, waltId))));
        await OkAsync(SendAsync(june, direct, "Hi Walt"));
        Assert.Equal("request", State(Assert.Single(await DirectsAsync(walt))));
        Assert.Equal("waiting", State(Assert.Single(await DirectsAsync(june))));
    }

    [Fact]
    public async Task Both_opening_it_before_anything_is_written_accepts_nothing()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        await OkAsync(StartAsync(june, waltId));

        // Walt still has it open, with nothing in it to accept.
        Assert.Equal("new", State(Assert.Single(await DirectsAsync(walt))));
        Assert.Equal("new", State(await OkAsync(AnswerAsync(walt, direct, true))));
        var first = (await OkAsync(SendAsync(walt, direct, "Hi June"))).GetProperty("id").GetInt64();
        Assert.Equal("waiting", State(Assert.Single(await DirectsAsync(walt))));
        Assert.Equal("request", State(Assert.Single(await DirectsAsync(june))));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Hello?")));
        Assert.False(app.Services.GetRequiredService<ChatService>().CanCall(waltId, direct));

        // Taken back, it's nobody's request again, and the next to write is the one asking.
        await OkAsync(walt.DeleteAsync($"/api/chat/messages/{first}"));
        Assert.Empty(await DirectsAsync(june));
        await OkAsync(SendAsync(june, direct, "Hi Walt"));
        Assert.Equal("request", State(Assert.Single(await DirectsAsync(walt))));
        Assert.Equal("waiting", State(Assert.Single(await DirectsAsync(june))));
    }

    [Fact]
    public async Task A_request_reaches_somebody_who_had_opened_the_conversation_and_closed_it_empty()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        await OkAsync(walt.PostAsync($"/api/chat/conversations/{direct}/close", null));
        await OkAsync(StartAsync(june, waltId));
        Assert.True(Assert.Single(await DirectsAsync(walt)).GetProperty("closed").GetBoolean());
        await OkAsync(SendAsync(june, direct, "Hi Walt"));
        var request = Assert.Single(await DirectsAsync(walt));
        Assert.Equal("request", State(request));
        Assert.False(request.GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task Blocking_stops_messages_both_ways_and_says_nothing_to_whoever_is_blocked()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var ownerId = await MeAsync(owner);
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        var message = (await OkAsync(SendAsync(walt, direct, "Hi"))).GetProperty("id").GetInt64();
        await OkAsync(AnswerAsync(june, direct, true));

        await OkAsync(BlockAsync(june, waltId));
        Assert.Equal("blocked", State(await ConversationAsync(june, direct)));
        Assert.Equal("ended", State(await ConversationAsync(walt, direct)));
        Assert.Empty((await ListAsync(walt)).GetProperty("blocked").EnumerateArray());
        Assert.Equal(waltId, Assert.Single((await ListAsync(june)).GetProperty("blocked").EnumerateArray()).GetString());
        Assert.DoesNotContain(juneId, await CanMessageAsync(walt));
        Assert.DoesNotContain(waltId, await CanMessageAsync(june));
        // Nothing gets through, by an edit or a reaction either; what's written can still be taken back.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Why?")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(june, direct, "Because")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(walt.PatchAsJsonAsync($"/api/chat/messages/{message}", new { body = "Why?" })));
        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusAsync(walt.PutAsJsonAsync($"/api/chat/messages/{message}/reactions", new { emoji = "👍", on = true })));
        Assert.False(app.Services.GetRequiredService<ChatService>().CanCall(waltId, direct));
        // They still see each other in the channel.
        await OkAsync(SendAsync(walt, trip, "Hello all"));
        await OkAsync(walt.DeleteAsync($"/api/chat/messages/{message}"));

        await OkAsync(BlockAsync(june, waltId, on: false));
        Assert.Equal("open", State(await ConversationAsync(walt, direct)));
        await OkAsync(SendAsync(walt, direct, "Sorry"));

        // Before anything is written too; and accounts can't block each other.
        await OkAsync(BlockAsync(owner, waltId));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(StartAsync(walt, ownerId)));
        var alex = await app.AddUserAsync(owner, "alex");
        await ListAsync(alex);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(BlockAsync(owner, await MeAsync(alex))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(BlockAsync(june, new string('a', 32))));
    }

    [Fact]
    public async Task Retrying_an_unblock_does_not_reopen_a_request_turned_down_since()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        await OkAsync(BlockAsync(june, waltId));
        await OkAsync(BlockAsync(june, waltId, on: false));

        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        await OkAsync(SendAsync(walt, direct, "Hi"));
        await OkAsync(AnswerAsync(june, direct, false));
        await OkAsync(BlockAsync(june, waltId, on: false));

        Assert.True(Assert.Single(await DirectsAsync(june)).GetProperty("closed").GetBoolean());
    }

    [Fact]
    public async Task Sharing_nothing_any_more_leaves_what_was_written_and_nobody_can_add_to_it()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var garden = await ChannelAsync(owner, "garden");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, trip, "June");
        var made = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{garden}/invitations", new { }));
        var url = made.GetProperty("invitation").GetProperty("url").GetString()!;
        await OkAsync(june.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { }));
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        await OkAsync(SendAsync(walt, direct, "Hi"));
        await OkAsync(AnswerAsync(june, direct, true));

        await OkAsync(june.PostAsync($"/api/chat/conversations/{trip}/leave", null));
        Assert.Equal("ended", State(await ConversationAsync(june, direct)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(june, direct, "Still here")));
        Assert.Equal("Hi", (await OkAsync(june.GetAsync($"/api/chat/conversations/{direct}/messages"))).GetProperty("messages")[0].GetProperty("body").GetString());

        // Walt's last channel: he's gone, whatever he was writing, and June still sees who it was.
        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}/people/{waltId}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(walt.GetAsync("/api/chat")));
        var list = await ListAsync(june);
        var left = list.GetProperty("conversations").EnumerateArray().Single(one => Id(one) == direct);
        Assert.Contains(waltId, left.GetProperty("people").EnumerateArray().Select(one => one.GetString()));
        Assert.Contains("Walt", list.GetProperty("people").EnumerateArray().Select(one => one.GetProperty("name").GetString()));
        Assert.Single((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray(),
            guest => guest.GetProperty("channels").GetArrayLength() == 1);
    }

    [Fact]
    public async Task A_space_is_enough_to_write_to_each_other_until_its_switch_is_off()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seeds");
        var plants = await ChannelAsync(owner, "plants");
        var space = await OkAsync(owner.PostAsJsonAsync("/api/chat/spaces",
            new { name = "Garden club", slug = "garden-club", joining = "open", add = new[] { welcome, seeds, plants } }));
        Assert.True(space.GetProperty("messages").GetBoolean());
        // In different channels of it: the space is what they share.
        var (walt, waltId) = await GuestAsync(app, owner, seeds, "Walt");
        var (june, juneId) = await GuestAsync(app, owner, plants, "June");
        Assert.Contains(juneId, await CanMessageAsync(walt));
        Assert.Contains("June", (await ListAsync(walt)).GetProperty("people").EnumerateArray().Select(one => one.GetProperty("name").GetString()));
        var direct = Id(await OkAsync(StartAsync(walt, juneId)));
        await OkAsync(SendAsync(walt, direct, "Hi"));
        await OkAsync(AnswerAsync(june, direct, true));

        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/spaces/{Id(space)}", new { messages = false }));
        Assert.Empty(await CanMessageAsync(walt));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Hello?")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(StartAsync(owner, waltId)));
        // Outside the space they share something else.
        var trip = await ChannelAsync(owner, "trip");
        foreach (var guest in new[] { walt, june })
        {
            var made = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { }));
            var url = made.GetProperty("invitation").GetProperty("url").GetString()!;
            await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { }));
        }
        await OkAsync(SendAsync(walt, direct, "Found you"));
        // An archived channel is over.
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true }));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(SendAsync(walt, direct, "Hello?")));
    }

    [Fact]
    public async Task Threads_in_direct_messages_are_counted_apart_from_channels()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, waltId) = await GuestAsync(app, owner, trip, "Walt");
        var direct = Id(await OkAsync(StartAsync(owner, waltId)));
        var first = (await OkAsync(SendAsync(owner, direct, "Hello"))).GetProperty("id").GetInt64();
        await OkAsync(AnswerAsync(walt, direct, true));
        await OkAsync(SendAsync(walt, direct, "Hi", first));
        var channelMessage = (await OkAsync(SendAsync(owner, trip, "Hello everyone"))).GetProperty("id").GetInt64();
        await OkAsync(SendAsync(walt, trip, "Hi everyone", channelMessage));
        var list = await ListAsync(owner);
        Assert.Equal(2, list.GetProperty("threads").GetInt32());
        Assert.Equal(1, list.GetProperty("directThreads").GetInt32());

        async Task<long[]> Parents(string scope) =>
            (await OkAsync(owner.GetAsync($"/api/chat/threads?space={scope}"))).GetProperty("threads").EnumerateArray()
            .Select(thread => thread.GetProperty("message").GetProperty("id").GetInt64()).ToArray();

        Assert.Equal([first], await Parents("direct"));
        Assert.Equal([channelMessage], await Parents("home"));
        // Older clients use the empty filter for direct messages and channels outside of spaces.
        Assert.Equal([channelMessage, first], await Parents(""));
    }

    [Fact]
    public async Task A_guest_can_only_write_to_so_many_new_people_in_an_hour()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var trip = await ChannelAsync(owner, "trip");
        var (walt, _) = await GuestAsync(app, owner, trip, "Walt");
        var chat = app.Services.GetRequiredService<ChatService>();
        var guests = app.Services.GetRequiredService<ChatGuests>();
        var others = new List<string>();
        for (var i = 0; i <= ChatService.GuestDirectsAnHour; i++)
        {
            var session = guests.Create($"Guest {i}", invitedBy: null, email: null);
            chat.JoinByInvitation(new ChatCaller(session.Guest.Id, session.Guest.Name, false, Guest: true), trip);
            others.Add(session.Guest.Id);
        }
        foreach (var other in others.Take(ChatService.GuestDirectsAnHour)) await OkAsync(StartAsync(walt, other));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(StartAsync(walt, others[^1])));
        // Somebody they've written to already is always there to go back to.
        await OkAsync(StartAsync(walt, others[0]));
    }
}
