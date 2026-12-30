using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;

namespace Homebase.Tests;

/// <summary>
/// Tags in Chat (docs/chat.md, Tags): channels grouped together, and what that opens to guests, which is every open
/// channel sharing a tag with one they're in. What matters as much is what it never opens: a private channel, whatever
/// its tags; #general; a channel somebody took them out of; and the names of tags they have no part in.
/// </summary>
public sealed class ChatTagTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatTagTests()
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

    private static async Task<string> ChannelAsync(HttpClient client, string name, bool isPrivate = false, params string[] tags)
    {
        var id = (await OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate })))
            .GetProperty("id").GetString()!;
        if (tags.Length > 0) await TagAsync(client, id, tags);
        return id;
    }

    private static Task<JsonElement> TagAsync(HttpClient client, string channel, params string[] tags) => OkAsync(TryTagAsync(client, channel, tags));

    private static Task<HttpResponseMessage> TryTagAsync(HttpClient client, string channel, params string[] tags) =>
        client.PatchAsJsonAsync($"/api/chat/conversations/{channel}", new { tags });

    /// <summary>A new guest, asked into a channel.</summary>
    private static async Task<HttpClient> GuestAsync(TestHost app, HttpClient by, string channel, string name = "Granny")
    {
        var guest = app.Anonymous();
        await AskInAsync(by, channel, guest, name);
        return guest;
    }

    private static async Task AskInAsync(HttpClient by, string channel, HttpClient guest, string? name = null)
    {
        var url = (await OkAsync(by.PostAsJsonAsync($"/api/chat/conversations/{channel}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name }));
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string channel, string body, long? thread = null) =>
        client.PostAsJsonAsync($"/api/chat/conversations/{channel}/messages", new { body, thread });

    private static Task<JsonElement> ListAsync(HttpClient client) => OkAsync(client.GetAsync("/api/chat"));

    private static string[] Names(JsonElement list, string of) =>
        list.GetProperty(of).EnumerateArray().Select(channel => channel.GetProperty("name").GetString()!).Order().ToArray();

    private static string[] Tags(JsonElement conversation) =>
        conversation.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()!).ToArray();

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client, string channel) =>
        client.GetAsync($"/api/chat/conversations/{channel}/messages");

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, string channel) =>
        client.PostAsync($"/api/chat/conversations/{channel}/join", null);

    [Fact]
    public async Task A_guest_looks_in_on_open_channels_that_share_a_tag_and_joins_the_ones_they_want()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var plans = await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var packing = await ChannelAsync(alex, "packing", tags: ["Lake house", "Camping"]);
        var surprise = await ChannelAsync(owner, "surprise", isPrivate: true, "Lake house");
        var recipes = await ChannelAsync(owner, "recipes");
        var trails = await ChannelAsync(owner, "trails", tags: "Camping");
        var said = await OkAsync(PostAsync(alex, packing, "I have two coolers"));
        var message = said.GetProperty("id").GetInt64();
        await OkAsync(PostAsync(alex, packing, "And a tent", message));

        var granny = await GuestAsync(app, owner, plans);
        var list = await ListAsync(granny);
        Assert.Equal(["lake-plans"], Names(list, "conversations"));
        var offered = Assert.Single(list.GetProperty("channels").EnumerateArray());
        Assert.Equal("packing", offered.GetProperty("name").GetString());
        Assert.False(offered.GetProperty("joined").GetBoolean());
        // The tag that lets them look in, and not one that names channels nobody has let them see.
        Assert.Equal(["Lake house"], Tags(offered));
        Assert.Contains("alex", list.GetProperty("people").EnumerateArray().Select(person => person.GetProperty("name").GetString()));

        // Looking in is reading: messages and threads, and nothing that takes being in it.
        await OkAsync(ReadAsync(granny, packing));
        await OkAsync(granny.GetAsync($"/api/chat/messages/{message}/thread"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(PostAsync(granny, packing, "Hello")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(granny.PutAsJsonAsync($"/api/chat/messages/{message}/reactions", new { emoji = "👍" })));

        // Never a private channel, whatever its tags, nor one that shares none, to read or to join.
        foreach (var hidden in new[] { surprise, recipes, trails })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(granny, hidden)));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(JoinAsync(granny, hidden)));
        }

        // Joined, as a guest, they can write, and its other tag opens its channels to them.
        var joined = await OkAsync(JoinAsync(granny, packing));
        Assert.True(joined.GetProperty("joined").GetBoolean());
        Assert.Equal(["Camping", "Lake house"], Tags(joined));
        await OkAsync(PostAsync(granny, packing, "Life jackets too"));
        var author = (await OkAsync(ReadAsync(owner, packing))).GetProperty("people").EnumerateObject()
            .Single(person => person.Value.GetProperty("name").GetString() == "Granny").Value;
        Assert.True(author.GetProperty("guest").GetBoolean());
        list = await ListAsync(granny);
        Assert.Equal(["lake-plans", "packing"], Names(list, "conversations"));
        Assert.Equal(["trails"], Names(list, "channels"));
    }

    [Fact]
    public async Task A_guest_in_a_private_channel_sees_the_open_ones_with_its_tag_and_nobody_sees_the_private_one()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var surprise = await ChannelAsync(owner, "surprise", isPrivate: true, "Party");
        var food = await ChannelAsync(owner, "food", tags: "Party");
        var granny = await GuestAsync(app, owner, surprise);
        var joe = await GuestAsync(app, owner, food, "Joe");

        Assert.Equal(["food"], Names(await ListAsync(granny), "channels"));
        Assert.Empty(Names(await ListAsync(joe), "channels"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(joe, surprise)));
        // Nor does an account that isn't in it.
        var alex = await app.AddUserAsync(owner, "alex");
        Assert.DoesNotContain("surprise", Names(await ListAsync(alex), "channels"));
    }

    [Fact]
    public async Task Tags_that_would_let_in_guests_of_a_channel_somebody_isnt_shown_say_so_without_naming_it()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var packing = await ChannelAsync(owner, "packing");
        await OkAsync(alex.PostAsync($"/api/chat/conversations/{packing}/join", null));
        await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var surprise = await ChannelAsync(owner, "surprise", isPrivate: true, "Party", "Cake");
        var old = await ChannelAsync(owner, "old", tags: "Camping");
        async Task<bool> UnseenAsync(HttpClient client, params string[] tags)
        {
            var asked = string.Join('&', tags.Select(tag => $"tag={Uri.EscapeDataString(tag)}"));
            var answer = await OkAsync(client.GetAsync($"/api/chat/conversations/{packing}/unseen?{asked}"));
            Assert.Equal(["unseen"], answer.EnumerateObject().Select(property => property.Name));
            return answer.GetProperty("unseen").GetBoolean();
        }

        // An open channel is named, and so is a private one to somebody in it. However it's typed.
        Assert.False(await UnseenAsync(alex, "Lake house", "Boats"));
        Assert.True(await UnseenAsync(alex, "Boats", "#party "));
        Assert.False(await UnseenAsync(owner, "Party"));

        // An archived channel gets no more guests, and keeps the ones it has.
        Task ArchiveAsync(bool archived) => OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{old}", new { archived }));
        await ArchiveAsync(true);
        Assert.False(await UnseenAsync(alex, "Camping"));
        await ArchiveAsync(false);
        var granny = await GuestAsync(app, owner, old);
        Assert.False(await UnseenAsync(alex, "Camping"));
        await ArchiveAsync(true);
        Assert.True(await UnseenAsync(alex, "Camping"));

        // Its guests are let in by a tag it has already, so another they share changes nothing.
        await TagAsync(alex, packing, "Party");
        Assert.False(await UnseenAsync(alex, "Cake"));

        string Asked(string channel) => $"/api/chat/conversations/{channel}/unseen?tag=Party";
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(alex.GetAsync(Asked(surprise))));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.GetAsync(Asked(packing))));
    }

    [Fact]
    public async Task A_stale_tag_edit_cannot_restore_removed_tags_or_save_its_topic()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var source = await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var packing = await ChannelAsync(owner, "packing", tags: "Lake house");
        var guest = await GuestAsync(app, owner, source);
        var path = $"/api/chat/conversations/{packing}";

        await OkAsync(ReadAsync(guest, packing));
        await TagAsync(owner, packing);
        Assert.Equal(HttpStatusCode.PreconditionFailed, await StatusAsync(owner.PatchAsJsonAsync(path, new
        {
            topic = "Stale update",
            tags = new[] { "Lake house", "Camping" },
            expectedTags = new[] { "Lake house" },
        })));

        var current = await OkAsync(owner.GetAsync(path));
        Assert.Empty(Tags(current));
        Assert.Equal(JsonValueKind.Null, current.GetProperty("topic").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(guest, packing)));

        var saved = await OkAsync(owner.PatchAsJsonAsync(path, new
        {
            tags = new[] { "Camping" },
            expectedTags = Array.Empty<string>(),
        }));
        Assert.Equal(["Camping"], Tags(saved));
    }

    [Fact]
    public async Task A_guest_taken_out_of_a_channel_isnt_let_back_by_its_tag_until_theyre_asked_in_again()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var plans = await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var packing = await ChannelAsync(owner, "packing", tags: "Lake house");
        var granny = await GuestAsync(app, owner, plans);
        await OkAsync(JoinAsync(granny, packing));
        var id = (await ListAsync(granny)).GetProperty("me").GetProperty("id").GetString()!;

        // Leaving is theirs to take back.
        await OkAsync(granny.PostAsync($"/api/chat/conversations/{packing}/leave", null));
        await OkAsync(JoinAsync(granny, packing));

        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{packing}/people/{id}"));
        Assert.Empty(Names(await ListAsync(granny), "channels"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(granny, packing)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(JoinAsync(granny, packing)));

        await AskInAsync(owner, packing, granny);
        await OkAsync(PostAsync(granny, packing, "Back again"));
        await OkAsync(granny.PostAsync($"/api/chat/conversations/{packing}/leave", null));
        Assert.Equal(["packing"], Names(await ListAsync(granny), "channels"));
    }

    [Fact]
    public async Task Taking_a_tag_off_or_archiving_closes_a_channel_to_guests_looking_in_and_keeps_those_who_joined()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var plans = await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var packing = await ChannelAsync(owner, "packing", tags: "Lake house");
        var granny = await GuestAsync(app, owner, plans);
        var joe = await GuestAsync(app, owner, plans, "Joe");
        await OkAsync(JoinAsync(joe, packing));

        // Their page is told each time, though they aren't in the channel that changed.
        async Task<JsonElement> AfterAsync(Func<Task> change)
        {
            var cursor = (await ListAsync(granny)).GetProperty("cursor").GetInt64();
            await change();
            return await OkAsync(granny.GetAsync($"/api/chat/changes?since={cursor}"));
        }
        async Task<bool> ToldAsync(Func<Task> change) => (await AfterAsync(change)).GetProperty("list").GetBoolean();

        var heard = await AfterAsync(() => OkAsync(PostAsync(owner, packing, "Hello")));
        Assert.Equal([packing], heard.GetProperty("conversations").EnumerateArray().Select(id => id.GetString()!).ToArray());

        Assert.True(await ToldAsync(() => TagAsync(owner, packing)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(granny, packing)));
        await OkAsync(ReadAsync(joe, packing));

        Assert.True(await ToldAsync(() => TagAsync(owner, packing, "Lake house")));
        await OkAsync(ReadAsync(granny, packing));

        Task Archive(bool archived) => OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{packing}", new { archived }));
        Assert.True(await ToldAsync(() => Archive(true)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(granny, packing)));
        await OkAsync(ReadAsync(joe, packing));
        Assert.True(await ToldAsync(() => Archive(false)));
        await OkAsync(ReadAsync(granny, packing));

        Assert.True(await ToldAsync(() => OkAsync(owner.DeleteAsync($"/api/chat/conversations/{packing}"))));
        Assert.Empty(Names(await ListAsync(granny), "channels"));
    }

    [Fact]
    public async Task Tags_are_set_by_accounts_in_a_channel_and_match_whatever_their_case()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var plans = await ChannelAsync(owner, "lake-plans", tags: "Lake house");
        var packing = await ChannelAsync(owner, "packing");
        await ChannelAsync(owner, "gifts", isPrivate: true, "SeCrEt");

        // Spelled as another channel has it, once each, in order. One only a private channel they aren't in has is kept
        // as typed, so typing it doesn't say it's there.
        Assert.Equal(["Boats", "Lake house"], Tags(await TagAsync(owner, packing, " #lake  HOUSE ", "Boats", "boats")));
        // However it's typed. The web's and the iPhone's tests have the same list, for what they say before it's saved.
        foreach (var typed in new[] { "#Lake house", "## lake house", "Lake  house", "Lake\u00a0house", " \u3000Lake \u00a0 house ", "\u200eLake\u202e house", "La\tke house" })
            Assert.Equal(["Lake house"], Tags(await TagAsync(owner, packing, typed)));
        await TagAsync(owner, packing, "Lake house", "Boats");
        var mine = await ChannelAsync(alex, "mine");
        Assert.Equal(["secret"], Tags(await TagAsync(alex, mine, "secret")));
        // Anything else changed leaves them as they are.
        Assert.Equal(["Boats", "Lake house"],
            Tags(await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{packing}", new { topic = "Who brings what" }))));

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(TryTagAsync(alex, packing, "Mine")));
        var granny = await GuestAsync(app, owner, plans);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(TryTagAsync(granny, plans, "Boats")));

        var general = (await ListAsync(owner)).GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(TryTagAsync(owner, general, "Lake house")));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(TryTagAsync(owner, packing, "  ")));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(TryTagAsync(owner, packing, new string('a', 41))));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(TryTagAsync(owner, packing, Enumerable.Range(0, 11).Select(number => $"tag {number}").ToArray())));
        Assert.Equal(["Boats", "Lake house"], Tags(await OkAsync(owner.GetAsync($"/api/chat/conversations/{packing}"))));
    }
}
