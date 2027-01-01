using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Spaces in Chat (docs/chat.md, Spaces): channels that stand on their own at an address, where people ask to join or
/// join. What matters most is what somebody can't reach: anything at all while they wait, and anything but the space once
/// they're in it.
/// </summary>
public sealed class ChatSpaceTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatSpaceTests()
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

    private static async Task<string> ChannelAsync(HttpClient client, string name, bool isPrivate = false, string[]? tags = null, string? space = null)
    {
        var id = (await OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate, space })))
            .GetProperty("id").GetString()!;
        if (tags is not null) await OkAsync(client.PatchAsJsonAsync($"/api/chat/conversations/{id}", new { tags }));
        return id;
    }

    private static Task<JsonElement> MakeAsync(HttpClient client, string joining, params string[] add) =>
        OkAsync(client.PostAsJsonAsync("/api/chat/spaces",
            new { name = "Garden club", slug = "garden-club", about = "Seeds and plants", joining, question = "What do you grow?", add }));

    private static Task<HttpResponseMessage> EnterAsync(HttpClient client, string? name = null, string? email = null, string? answer = null) =>
        client.PostAsJsonAsync("/api/chat/space/garden-club", new { name, email, answer });

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient client, string space, string person, bool letIn) =>
        client.PostAsJsonAsync($"/api/chat/spaces/{space}/requests/{person}", new { letIn });

    private static async Task<JsonElement[]> RequestsAsync(HttpClient client, string space) =>
        (await OkAsync(client.GetAsync($"/api/chat/spaces/{space}/requests"))).GetProperty("requests").EnumerateArray().ToArray();

    private static Task<JsonElement> ListAsync(HttpClient client) => OkAsync(client.GetAsync("/api/chat"));

    private static Task<JsonElement> DoorAsync(HttpClient client) => OkAsync(client.GetAsync("/api/chat/space/garden-club"));

    private static string[] Names(JsonElement list, string of) =>
        list.GetProperty(of).EnumerateArray().Select(channel => channel.GetProperty("name").GetString()!).Order().ToArray();

    private static string Id(JsonElement of) => of.GetProperty("id").GetString()!;

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client, string channel) =>
        client.GetAsync($"/api/chat/conversations/{channel}/messages");

    private static string Token(JsonElement joined)
    {
        var link = joined.GetProperty("link").GetString()!;
        return link[(link.LastIndexOf('/') + 1)..];
    }

    [Fact]
    public async Task Somebody_who_asks_waits_with_nothing_to_see_until_an_administrator_lets_them_in()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seed-swap");
        var house = await ChannelAsync(owner, "house");
        var space = Id(await MakeAsync(owner, "ask", welcome, seeds));

        var june = app.Anonymous();
        var door = await DoorAsync(june);
        Assert.Equal("Garden club", door.GetProperty("space").GetProperty("name").GetString());
        Assert.Equal("What do you grow?", door.GetProperty("space").GetProperty("question").GetString());
        Assert.Equal(["welcome", "seed-swap"],
            door.GetProperty("space").GetProperty("channels").EnumerateArray().Select(name => name.GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, door.GetProperty("standing").ValueKind);

        var cursor = (await ListAsync(owner)).GetProperty("cursor").GetInt64();
        var asked = await OkAsync(EnterAsync(june, "June", answer: "Herbs"));
        Assert.Equal("waiting", asked.GetProperty("standing").GetString());
        Assert.Equal(JsonValueKind.Null, asked.GetProperty("start").ValueKind);
        Assert.Contains("/c/back/", asked.GetProperty("link").GetString());

        // Nothing opens by asking.
        var waiting = await ListAsync(june);
        Assert.Empty(waiting.GetProperty("conversations").EnumerateArray());
        Assert.Empty(waiting.GetProperty("channels").EnumerateArray());
        Assert.Empty(waiting.GetProperty("spaces").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(june, welcome)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(june.PostAsync($"/api/chat/conversations/{welcome}/join", null)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(june.PostAsync("/api/chat/uploads?name=a.txt", new StringContent("a"))));
        Assert.Equal("waiting", (await DoorAsync(june)).GetProperty("standing").GetString());
        Assert.Equal("garden-club", (await OkAsync(june.GetAsync("/api/chat/me"))).GetProperty("waiting").GetString());

        // The administrator hears of it, and sees what they said.
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        Assert.Equal(1, (await ListAsync(owner)).GetProperty("spaces")[0].GetProperty("requests").GetInt32());
        var request = Assert.Single(await RequestsAsync(owner, space));
        Assert.Equal("June", request.GetProperty("name").GetString());
        Assert.Equal("Herbs", request.GetProperty("answer").GetString());

        await OkAsync(AnswerAsync(owner, space, Id(request), letIn: true));
        Assert.Empty(await RequestsAsync(owner, space));
        var entered = await DoorAsync(june);
        Assert.Equal("in", entered.GetProperty("standing").GetString());
        Assert.Equal(welcome, entered.GetProperty("start").GetString());
        var inside = await ListAsync(june);
        Assert.Equal(["welcome"], Names(inside, "conversations"));
        Assert.Equal(["seed-swap"], Names(inside, "channels"));
        Assert.Equal(["Garden club"], Names(inside, "spaces"));
        Assert.Equal(0, inside.GetProperty("spaces")[0].GetProperty("requests").GetInt32());
        Assert.Equal(JsonValueKind.Null, inside.GetProperty("spaces")[0].GetProperty("question").ValueKind);
        Assert.False(inside.GetProperty("admin").GetBoolean());
        await OkAsync(june.PostAsync($"/api/chat/conversations/{seeds}/join", null));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(june, house)));
        // Answered once is answered.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(AnswerAsync(owner, space, Id(request), letIn: false)));
    }

    [Fact]
    public async Task Turned_away_somebody_is_gone_unless_they_have_another_channel_here()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var space = Id(await MakeAsync(owner, "ask", welcome));

        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June", "june@example.com"));
        var granny = app.Anonymous();
        var url = (await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        await OkAsync(granny.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name = "Granny" }));
        await OkAsync(EnterAsync(granny));
        // She has somewhere to be, so her own page isn't the one for waiting.
        Assert.Equal(JsonValueKind.Null, (await OkAsync(granny.GetAsync("/api/chat/me"))).GetProperty("waiting").ValueKind);

        foreach (var request in await RequestsAsync(owner, space))
            await OkAsync(AnswerAsync(owner, space, Id(request), letIn: false));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(june.GetAsync("/api/chat/me")));
        Assert.Equal(["trip"], Names(await ListAsync(granny), "conversations"));
        // Gone with their email too, so it can be given again.
        Assert.Equal("waiting", (await OkAsync(EnterAsync(app.Anonymous(), "June", "june@example.com"))).GetProperty("standing").GetString());
    }

    [Fact]
    public async Task An_email_given_before_brings_its_guest_back_instead_of_making_another()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        await MakeAsync(owner, "open", welcome);

        var first = await OkAsync(EnterAsync(app.Anonymous(), "June", "june@example.com"));
        Assert.Equal("in", first.GetProperty("standing").GetString());
        Assert.Equal(welcome, first.GetProperty("start").GetString());
        Assert.True(first.GetProperty("isNew").GetBoolean());

        var laptop = app.Anonymous();
        var again = await OkAsync(EnterAsync(laptop, "Somebody", " June@Example.com "));
        Assert.Equal("in", again.GetProperty("standing").GetString());
        Assert.False(again.GetProperty("isNew").GetBoolean());
        Assert.Equal("June", (await OkAsync(laptop.GetAsync("/api/chat/me"))).GetProperty("name").GetString());
        // The email is enough, without a name. One nobody gave isn't.
        await OkAsync(EnterAsync(app.Anonymous(), email: "june@example.com"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(EnterAsync(app.Anonymous(), email: "walt@example.com")));
        Assert.Single((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());
    }

    [Fact]
    public async Task Somebody_waiting_is_still_answered_when_the_address_changes_and_nobody_else_is()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var space = Id(await MakeAsync(owner, "ask", await ChannelAsync(owner, "welcome")));
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/spaces/{space}", new { slug = "allotment" }));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(june.GetAsync("/api/chat/space/garden-club")));
        var door = await OkAsync(june.GetAsync($"/api/chat/space/{space}"));
        Assert.Equal("waiting", door.GetProperty("standing").GetString());
        Assert.Equal("allotment", door.GetProperty("space").GetProperty("slug").GetString());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/space/{space}")));

        var person = (await RequestsAsync(owner, space))[0].GetProperty("id").GetString()!;
        await OkAsync(AnswerAsync(owner, space, person, letIn: true));
        Assert.Equal("in", (await OkAsync(june.GetAsync($"/api/chat/space/{space}"))).GetProperty("standing").GetString());
    }

    [Fact]
    public async Task Moving_a_guests_channel_into_a_space_resolves_their_request()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seeds");
        var space = Id(await MakeAsync(owner, "ask", welcome));
        var guest = app.Anonymous();
        var url = (await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{seeds}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name = "June" }));
        await OkAsync(EnterAsync(guest));
        Assert.Single(await RequestsAsync(owner, space));

        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/spaces/{space}", new { add = new[] { seeds } }));

        Assert.Equal("in", (await DoorAsync(guest)).GetProperty("standing").GetString());
        Assert.Empty(await RequestsAsync(owner, space));
    }

    [Fact]
    public async Task Failed_entries_with_a_name_and_unknown_email_count_toward_the_sign_in_limit()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, "ask", welcome));
        var guest = app.Anonymous();

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                await StatusAsync(EnterAsync(guest, "June", "june@example.com", new string('a', 501))));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(EnterAsync(guest, "June", "june@example.com")));
        Assert.Empty(await RequestsAsync(owner, space));
    }

    [Fact]
    public async Task Somebody_taken_out_of_an_open_space_has_to_ask_to_come_back()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var space = Id(await MakeAsync(owner, "open", welcome));
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        var me = Id(await OkAsync(june.GetAsync("/api/chat/me")));
        var url = (await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        await OkAsync(june.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { }));

        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{welcome}/people/{me}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(june, welcome)));
        Assert.Equal("waiting", (await OkAsync(EnterAsync(june))).GetProperty("standing").GetString());
        await OkAsync(AnswerAsync(owner, space, me, letIn: true));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(ReadAsync(june, welcome)));
    }

    [Fact]
    public async Task Nothing_leads_between_a_space_and_the_channels_outside_it()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome", tags: ["Garden club", "Street"]);
        var seeds = await ChannelAsync(owner, "seed-swap", tags: ["Garden club"]);
        var street = await ChannelAsync(owner, "street", tags: ["Street", "Garden club"]);
        var space = Id(await MakeAsync(owner, "open", welcome, seeds));

        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        var inside = await ListAsync(june);
        Assert.Equal(["seed-swap"], Names(inside, "channels"));
        Assert.Empty(inside.GetProperty("conversations")[0].GetProperty("tags").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{welcome}", new { tags = new[] { "Street" } })));

        // Ending it takes nobody out, and lets nobody in anywhere: another channel has the tag it would become.
        await OkAsync(owner.DeleteAsync($"/api/chat/spaces/{space}"));
        Assert.Equal(["welcome"], Names(await ListAsync(june), "conversations"));
        Assert.Empty((await ListAsync(june)).GetProperty("channels").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ReadAsync(june, street)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync("/api/chat/space/garden-club")));
    }

    [Fact]
    public async Task Ending_a_space_keeps_its_channels_together_under_a_tag_and_lets_go_of_whoever_was_waiting()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seed-swap");
        var space = Id(await MakeAsync(owner, "open", welcome, seeds));
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/spaces/{space}", new { joining = "ask" }));
        var walt = app.Anonymous();
        await OkAsync(EnterAsync(walt, "Walt"));

        await OkAsync(owner.DeleteAsync($"/api/chat/spaces/{space}"));
        Assert.Equal(["seed-swap"], Names(await ListAsync(june), "channels"));
        Assert.Equal("Garden club", (await ListAsync(june)).GetProperty("conversations")[0].GetProperty("tags")[0].GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(walt.GetAsync("/api/chat/me")));
    }

    [Fact]
    public async Task Only_administrators_make_spaces_see_requests_and_answer_them()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(alex, "welcome");
        Assert.Equal(HttpStatusCode.Forbidden,
            await StatusAsync(alex.PostAsJsonAsync("/api/chat/spaces", new { name = "Mine", slug = "mine", add = new[] { welcome } })));
        var space = Id(await MakeAsync(owner, "ask", welcome));
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        var person = Id(Assert.Single(await RequestsAsync(owner, space)));

        await OkAsync(owner.GetAsync("/api/chat/spaces"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.GetAsync("/api/chat/spaces")));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(june.GetAsync("/api/chat/spaces")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.GetAsync($"/api/chat/spaces/{space}/requests")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(AnswerAsync(alex, space, person, letIn: true)));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(AnswerAsync(june, space, person, letIn: true)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.PatchAsJsonAsync($"/api/chat/spaces/{space}", new { joining = "open" })));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(alex.DeleteAsync($"/api/chat/spaces/{space}")));
        // Alex is in it, and isn't told who's waiting or what they're asked.
        var seen = (await ListAsync(alex)).GetProperty("spaces")[0];
        Assert.Equal(0, seen.GetProperty("requests").GetInt32());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("question").ValueKind);
    }

    [Fact]
    public async Task A_space_by_invitation_answers_as_one_that_isnt_there_and_a_channels_link_still_lets_people_in()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seed-swap");
        await MakeAsync(owner, "invited", welcome, seeds);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync("/api/chat/space/garden-club")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(EnterAsync(app.Anonymous(), "June")));

        var url = (await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{seeds}/invitations", new { })))
            .GetProperty("invitation").GetProperty("url").GetString()!;
        var june = app.Anonymous();
        await OkAsync(june.PostAsJsonAsync($"/api/chat/join/{url[(url.LastIndexOf('/') + 1)..]}", new { name = "June" }));
        Assert.Equal(["welcome"], Names(await ListAsync(june), "channels"));
        Assert.Equal("in", (await DoorAsync(june)).GetProperty("standing").GetString());
    }

    [Fact]
    public async Task The_door_opens_a_channel_the_guest_can_still_read()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seeds");
        await MakeAsync(owner, "open", welcome, seeds);
        var guest = app.Anonymous();
        await OkAsync(EnterAsync(guest, "June"));
        await OkAsync(guest.PostAsync($"/api/chat/conversations/{seeds}/join", null));
        var person = Id(await OkAsync(guest.GetAsync("/api/chat/me")));
        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{welcome}/people/{person}"));

        Assert.Equal(seeds, (await DoorAsync(guest)).GetProperty("start").GetString());
        Assert.Equal(seeds, (await OkAsync(EnterAsync(guest))).GetProperty("start").GetString());
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{seeds}", new { archived = true }));
        Assert.Equal(seeds, (await DoorAsync(guest)).GetProperty("start").GetString());
    }

    [Fact]
    public async Task A_pending_guest_can_still_check_their_request_when_the_last_channel_is_archived()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, "ask", welcome));
        var guest = app.Anonymous();
        var asked = await OkAsync(EnterAsync(guest, "June"));
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{welcome}", new { archived = true }));

        var waiting = await DoorAsync(guest);
        Assert.Equal("waiting", waiting.GetProperty("standing").GetString());
        Assert.Equal(asked.GetProperty("link").GetString(), waiting.GetProperty("link").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(app.Anonymous().GetAsync("/api/chat/space/garden-club")));

        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{welcome}", new { archived = false }));
        var person = Id(Assert.Single(await RequestsAsync(owner, space)));
        await OkAsync(AnswerAsync(owner, space, person, letIn: true));
        Assert.Equal(welcome, (await DoorAsync(guest)).GetProperty("start").GetString());
    }

    [Fact]
    public async Task What_cant_be_in_a_space_is_refused_and_nothing_of_it_is_kept()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(owner, "welcome");
        var secret = await ChannelAsync(alex, "secret", isPrivate: true);
        var general = (await ListAsync(owner)).GetProperty("conversations").EnumerateArray().Single(one => one.GetProperty("everyone").GetBoolean());

        Task<HttpStatusCode> TryAsync(string slug, params string[] add) =>
            StatusAsync(owner.PostAsJsonAsync("/api/chat/spaces", new { name = "Garden club", slug, add }));
        Assert.Equal(HttpStatusCode.BadRequest, await TryAsync("garden-club"));
        Assert.Equal(HttpStatusCode.BadRequest, await TryAsync("garden-club", welcome, Id(general)));
        Assert.Equal(HttpStatusCode.NotFound, await TryAsync("garden-club", welcome, secret));
        foreach (var slug in new[] { "", "back", "Garden club", "-garden", new string('a', 43) })
            Assert.Equal(HttpStatusCode.BadRequest, await TryAsync(slug, welcome));
        Assert.Empty((await ListAsync(owner)).GetProperty("spaces").EnumerateArray());

        await OkAsync(owner.PostAsJsonAsync("/api/chat/spaces", new { name = "Garden club", slug = "Garden-Club", add = new[] { welcome } }));
        var books = await ChannelAsync(owner, "books");
        Assert.Equal(HttpStatusCode.Conflict, await TryAsync("garden-club", books));
        Assert.Equal(HttpStatusCode.Conflict, await TryAsync("another", welcome));
    }

    [Fact]
    public async Task A_channel_made_in_a_space_is_open_to_everybody_in_it_at_once()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, "open", welcome));
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));
        var cursor = (await ListAsync(june)).GetProperty("cursor").GetInt64();

        await ChannelAsync(owner, "plant-help", space: space);
        Assert.True((await OkAsync(june.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        Assert.Equal(["plant-help"], Names(await ListAsync(june), "channels"));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { name = "hosts", @private = true, space })));
        // Alex isn't in it, so can't add to it.
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(alex.PostAsJsonAsync("/api/chat/conversations", new { name = "mine", space })));
    }

    [Fact]
    public async Task A_guest_hears_when_a_channel_of_the_space_they_havent_joined_comes_or_goes()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var seeds = await ChannelAsync(owner, "seeds");
        await MakeAsync(owner, "open", welcome, seeds);
        var june = app.Anonymous();
        await OkAsync(EnterAsync(june, "June"));

        async Task HearsAsync(Func<Task<HttpResponseMessage>> change, params string[] left)
        {
            var cursor = (await ListAsync(june)).GetProperty("cursor").GetInt64();
            Assert.True((await change()).IsSuccessStatusCode);
            Assert.True((await OkAsync(june.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
            Assert.Equal(left, Names(await ListAsync(june), "channels"));
        }

        await HearsAsync(() => owner.PatchAsJsonAsync($"/api/chat/conversations/{seeds}", new { archived = true }));
        await HearsAsync(() => owner.PatchAsJsonAsync($"/api/chat/conversations/{seeds}", new { archived = false }), "seeds");
        await HearsAsync(() => owner.DeleteAsync($"/api/chat/conversations/{seeds}"));
    }

    [Fact]
    public async Task Somebody_signed_in_to_Uncloud_joins_as_themself()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(owner, "welcome");
        await MakeAsync(owner, "ask", welcome);
        Assert.Equal("alex", (await DoorAsync(alex)).GetProperty("account").GetString());
        Assert.Equal("in", (await OkAsync(EnterAsync(alex))).GetProperty("standing").GetString());
        Assert.Equal(["Garden club"], Names(await ListAsync(alex), "spaces"));
        Assert.Empty((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());
    }

    [Fact]
    public async Task Guests_turned_off_closes_every_address_and_an_hour_takes_only_so_many()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, "ask", welcome));
        for (var one = 0; one < 20; one++) await OkAsync(EnterAsync(app.Anonymous(), $"Guest {one}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(EnterAsync(app.Anonymous(), "One more")));
        Assert.Equal(20, (await RequestsAsync(owner, space)).Length);
        Assert.Equal(20, (await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").GetArrayLength());

        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/guests", new { on = false }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync("/api/chat/space/garden-club")));
    }

    [Fact]
    public async Task A_guest_who_is_waiting_comes_back_by_their_link_and_settings_says_what_for()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, "ask", welcome));
        var asked = await OkAsync(EnterAsync(app.Anonymous(), "June"));
        var phone = app.Anonymous();
        await OkAsync(phone.PostAsync($"/api/chat/back/{Token(asked)}", null));
        Assert.Equal("waiting", (await DoorAsync(phone)).GetProperty("standing").GetString());
        // Changing what they said is the same request.
        await OkAsync(EnterAsync(phone, answer: "Lemons"));
        Assert.Equal("Lemons", Assert.Single(await RequestsAsync(owner, space)).GetProperty("answer").GetString());

        var guest = Assert.Single((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());
        Assert.Equal("Garden club", guest.GetProperty("space").GetString());
        Assert.True(guest.GetProperty("waiting").GetBoolean());
        // Removed in Settings, they're not left asking.
        await OkAsync(owner.DeleteAsync($"/api/host/chat/guests/{Id(guest)}"));
        Assert.Empty(await RequestsAsync(owner, space));
    }

    [Fact]
    public async Task Removing_a_guest_does_not_remove_account_memberships()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(owner, "welcome");
        await MakeAsync(owner, "open", welcome);
        await OkAsync(EnterAsync(alex));
        var person = Id((await ListAsync(alex)).GetProperty("me"));

        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(owner.DeleteAsync($"/api/host/chat/guests/{person}")));
        Assert.Equal("in", (await DoorAsync(alex)).GetProperty("standing").GetString());
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("open")]
    public async Task A_space_entry_already_authenticated_before_removal_cannot_put_the_guest_back(string joining)
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var welcome = await ChannelAsync(owner, "welcome");
        var space = Id(await MakeAsync(owner, joining, welcome));
        var guest = app.Anonymous();
        await OkAsync(EnterAsync(guest, "June"));
        var person = Id(await OkAsync(guest.GetAsync("/api/chat/me")));
        var caller = new ChatCaller(person, "June", IsAdmin: false, Guest: true);

        await OkAsync(owner.DeleteAsync($"/api/host/chat/guests/{person}"));
        var chat = app.Services.GetRequiredService<ChatService>();
        var revoked = Assert.Throws<LibraryException>(() => chat.EnterSpace(caller, space, "garden-club", answer: null));

        Assert.Equal("unauthenticated", revoked.Code);
        Assert.Empty(await RequestsAsync(owner, space));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.GetAsync("/api/chat/me")));
        Assert.DoesNotContain(person, (await OkAsync(owner.GetAsync($"/api/chat/conversations/{welcome}")))
            .GetProperty("people").EnumerateArray().Select(member => member.GetString()));
    }

    [Fact]
    public async Task Threads_can_be_read_for_one_space_or_for_what_is_in_none()
    {
        var (app, owner) = await StartAsync();
        using var host = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var welcome = await ChannelAsync(owner, "welcome");
        var house = await ChannelAsync(owner, "house");
        var space = Id(await MakeAsync(owner, "open", welcome));
        foreach (var channel in new[] { welcome, house })
        {
            await OkAsync(alex.PostAsync($"/api/chat/conversations/{channel}/join", null));
            var said = (await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{channel}/messages", new { body = "Hello" }))).GetProperty("id").GetInt64();
            await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{channel}/messages", new { body = "Hi", thread = said }));
        }
        async Task<string[]> InAsync(string query) => (await OkAsync(owner.GetAsync($"/api/chat/threads{query}"))).GetProperty("threads")
            .EnumerateArray().Select(thread => thread.GetProperty("message").GetProperty("conversation").GetString()!).ToArray();
        Assert.Equal([welcome], await InAsync($"?space={space}"));
        Assert.Equal([house], await InAsync("?space="));
        Assert.Equal(2, (await InAsync("")).Length);
        var list = await ListAsync(owner);
        Assert.Equal(2, list.GetProperty("threads").GetInt32());
        Assert.Equal(1, list.GetProperty("spaces")[0].GetProperty("threads").GetInt32());

        var cursor = list.GetProperty("cursor").GetInt64();
        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/spaces/{space}", new { add = new[] { house } }));
        var changes = await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"));
        Assert.True(changes.GetProperty("threads").GetBoolean());
        Assert.Empty(await InAsync("?space="));
        Assert.Equal(2, (await InAsync($"?space={space}")).Length);
    }
}
