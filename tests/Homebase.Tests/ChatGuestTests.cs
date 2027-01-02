using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;

namespace Homebase.Tests;

/// <summary>
/// Guests in Chat (docs/chat.md, Guests): people without an account, asked into a channel by link. What matters is how
/// little a guest's cookie opens: the channels they were asked into and the people in them, and nothing else in Chat or
/// anywhere else in Uncloud; and that it stops working the moment they're removed or guests are turned off.
/// </summary>
public sealed class ChatGuestTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _host;
    private readonly string _config;

    public ChatGuestTests()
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

    private static async Task<string> ChannelAsync(HttpClient client, string name, bool isPrivate = false) =>
        (await OkAsync(client.PostAsJsonAsync("/api/chat/conversations", new { name, @private = isPrivate, people = Array.Empty<string>() })))
        .GetProperty("id").GetString()!;

    private static async Task<string> InviteAsync(HttpClient client, string channel, string lasts = "week", int? maxPeople = null)
    {
        var made = await OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{channel}/invitations", new { lasts, maxPeople }));
        return Token(made.GetProperty("invitation").GetProperty("url").GetString()!);
    }

    private static string Token(string url) => url[(url.LastIndexOf('/') + 1)..];

    private static async Task<JsonElement> JoinAsync(HttpClient client, string token, string? name = null) =>
        await OkAsync(client.PostAsJsonAsync($"/api/chat/join/{token}", new { name }));

    private static Task<JsonElement> PostAsync(HttpClient client, string conversation, string body) =>
        OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, attachments = Array.Empty<string>() }));

    private static async Task<string[]> BodiesAsync(HttpClient client, string conversation) =>
        (await OkAsync(client.GetAsync($"/api/chat/conversations/{conversation}/messages")))
        .GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("body").GetString()!).ToArray();

    [Fact]
    public async Task A_guest_asked_in_by_link_reaches_their_channel_and_nothing_else()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var other = await ChannelAsync(owner, "secret-plans", isPrivate: true);
        var open = await ChannelAsync(alex, "recipes");
        var general = (await OkAsync(owner.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        await PostAsync(owner, trip, "Flights are booked");
        var token = await InviteAsync(owner, trip);

        // The page says what it's to and who's asking, and nothing about who's in it beyond how many.
        var granny = app.Anonymous();
        var page = await OkAsync(granny.GetAsync($"/api/chat/join/{token}"));
        Assert.Equal("trip", page.GetProperty("channel").GetProperty("name").GetString());
        Assert.Equal("owner", page.GetProperty("from").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("guest").ValueKind);

        var joined = await JoinAsync(granny, token, "Granny");
        Assert.Equal(trip, joined.GetProperty("conversation").GetString());
        Assert.True(joined.GetProperty("guest").GetBoolean());

        // Their channel: what was said before, writing, and who's there.
        Assert.Equal(["Flights are booked"], await BodiesAsync(granny, trip));
        await PostAsync(granny, trip, "Bring sunscreen");
        var list = await OkAsync(granny.GetAsync("/api/chat"));
        Assert.Equal([trip], list.GetProperty("conversations").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray());
        Assert.Empty(list.GetProperty("channels").EnumerateArray());
        Assert.True(list.GetProperty("me").GetProperty("guest").GetBoolean());
        var seen = list.GetProperty("people").EnumerateArray().Select(person => person.GetProperty("name").GetString()).ToArray();
        Assert.DoesNotContain("alex", seen);

        // Shown to everybody else as a guest, so "Granny" can't pass for an account of that name.
        var page2 = await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}/messages"));
        var author = page2.GetProperty("messages")[1].GetProperty("author").GetString()!;
        Assert.True(page2.GetProperty("people").GetProperty(author).GetProperty("guest").GetBoolean());
        Assert.True(page2.GetProperty("people").GetProperty(author).GetProperty("active").GetBoolean());

        // Nothing else in Chat: another private channel, #general, an open channel, writing to somebody they share no
        // channel with, making a channel, asking anybody else in, renaming, or the host's own view.
        foreach (var hidden in new[] { other, general, open })
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(granny.GetAsync($"/api/chat/conversations/{hidden}/messages")));
        // An open channel is only theirs to join when it shares a tag with one of theirs (ChatTagTests).
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(granny.PostAsync($"/api/chat/conversations/{open}/join", null)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(granny.PostAsJsonAsync("/api/chat/conversations",
            new { kind = "direct", people = new[] { await IdAsync(alex) } })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.PostAsJsonAsync("/api/chat/conversations", new { name = "mine" })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { name = "ours" })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.PostAsJsonAsync("/api/chat/uploads/from-files", new { path = "x" })));

        // Nothing anywhere else in Uncloud: to everything outside Chat they're nobody at all.
        var session = await OkAsync(granny.GetAsync("/api/session"));
        Assert.Equal(JsonValueKind.Null, session.GetProperty("user").ValueKind);
        foreach (var elsewhere in new[] { "/api/files", "/api/shares", "/api/users", "/api/host", "/api/host/chat", "/api/mail/accounts", "/api/account" })
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.GetAsync(elsewhere)));
    }

    [Fact]
    public async Task An_invitation_that_is_turned_off_full_or_never_made_answers_the_same_and_guessing_is_slowed()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var once = await InviteAsync(owner, trip, maxPeople: 1);
        var off = await InviteAsync(owner, trip);
        var list = await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}/invitations"));
        var offId = list.GetProperty("invitations").EnumerateArray().Single(i => Token(i.GetProperty("url").GetString()!) == off)
            .GetProperty("id").GetString()!;
        await OkAsync(owner.DeleteAsync($"/api/chat/invitations/{offId}"));

        await JoinAsync(app.Anonymous(), once, "First");
        var refusals = new List<string>();
        foreach (var token in new[] { once, off, new string('A', 43) })
        {
            var response = await app.Anonymous().GetAsync($"/api/chat/join/{token}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            refusals.Add(await response.Content.ReadAsStringAsync());
        }
        Assert.Single(refusals.Distinct());
        Assert.Contains("isn’t open any more", refusals[0]);

        // Nor #general, or direct messages, can have guests.
        var general = (await OkAsync(owner.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .Single(conversation => conversation.GetProperty("everyone").GetBoolean()).GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{general}/invitations", new { })));

        // Looking for invitations counts as a wrong password does: ten tries, and then no more for a while.
        var stranger = app.Anonymous();
        for (var tries = 0; tries < 7; tries++) await stranger.GetAsync($"/api/chat/join/{new string('B', 43)}");
        Assert.Equal((HttpStatusCode)429, await StatusAsync(stranger.GetAsync($"/api/chat/join/{once}")));
    }

    [Fact]
    public async Task A_guest_comes_back_by_their_own_link_and_a_new_one_signs_them_out_everywhere_else()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var phone = app.Anonymous();
        await JoinAsync(phone, await InviteAsync(owner, trip), "Sam");
        var me = await OkAsync(phone.GetAsync("/api/chat/me"));
        Assert.Equal("guest", me.GetProperty("kind").GetString());
        var link = me.GetProperty("link").GetString()!;
        Assert.Contains("/c/back/", link);

        var laptop = app.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(laptop.GetAsync("/api/chat")));
        await OkAsync(laptop.PostAsync($"/api/chat/back/{Token(link)}", null));
        Assert.Equal(trip, (await OkAsync(laptop.GetAsync("/api/chat"))).GetProperty("conversations")[0].GetProperty("id").GetString());

        // A second invitation finds the same guest, in both channels.
        var garden = await ChannelAsync(owner, "garden");
        await JoinAsync(laptop, await InviteAsync(owner, garden));
        Assert.Equal(2, (await OkAsync(phone.GetAsync("/api/chat"))).GetProperty("conversations").GetArrayLength());
        Assert.Single((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());

        // A new link: the old one opens nothing, and only this browser stays signed in.
        var fresh = await OkAsync(laptop.PostAsync("/api/chat/me/link", null));
        Assert.NotEqual(link, fresh.GetProperty("link").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(phone.GetAsync("/api/chat")));
        using var replaced = await app.Anonymous().PostAsync($"/api/chat/back/{Token(link)}", null);
        Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        Assert.Equal("urn:uncloud:chat:unknown-personal-link",
            (await replaced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        await OkAsync(laptop.GetAsync("/api/chat"));

        // Signing out leaves the link working.
        await OkAsync(laptop.DeleteAsync("/api/chat/me"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(laptop.GetAsync("/api/chat")));
        await OkAsync(laptop.PostAsync($"/api/chat/back/{Token(fresh.GetProperty("link").GetString()!)}", null));
        await OkAsync(laptop.GetAsync("/api/chat"));
    }

    private static Task<HttpResponseMessage> BackAsync(HttpClient client, string? email) =>
        client.PostAsJsonAsync("/api/chat/back", new { email });

    [Fact]
    public async Task A_guest_comes_back_by_the_email_they_gave_with_no_invitation_and_joins_with_their_link()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var token = await InviteAsync(owner, trip);
        var phone = app.Anonymous();
        var joined = await OkAsync(phone.PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Robin", email = " Robin@Example.com " }));
        // The link the page shows them is the one that brings them back.
        Assert.Equal((await OkAsync(phone.GetAsync("/api/chat/me"))).GetProperty("link").GetString(), joined.GetProperty("link").GetString());

        // However it's typed, and as the same guest: what they wrote is theirs to edit.
        await PostAsync(phone, trip, "Count me in");
        var laptop = app.Anonymous();
        Assert.Equal("Robin", (await OkAsync(BackAsync(laptop, "robin@example.COM"))).GetProperty("name").GetString());
        Assert.Equal((await OkAsync(phone.GetAsync("/api/chat/me"))).GetProperty("id").GetString(),
            (await OkAsync(laptop.GetAsync("/api/chat/me"))).GetProperty("id").GetString());
        Assert.Equal(["Count me in"], await BodiesAsync(laptop, trip));
        Assert.Single((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());

        // Still only Chat's, and nobody is told the address.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(laptop.GetAsync("/api/files")));
        foreach (var page in new[] { "/api/host/chat/guests", "/api/chat", $"/api/chat/conversations/{trip}/messages" })
            Assert.DoesNotContain("example.com", await (await owner.GetAsync(page)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Somebody signed in to Uncloud stays themself.
        Assert.Equal("owner", (await OkAsync(BackAsync(owner, "robin@example.com"))).GetProperty("account").GetString());

        // Guests off, it opens nothing; on again, it does. Gone from their last channel, the address is free.
        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/guests", new { on = false }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(BackAsync(app.Anonymous(), "robin@example.com")));
        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/guests", new { on = true }));
        await OkAsync(BackAsync(laptop, "robin@example.com"));
        await OkAsync(laptop.PostAsync($"/api/chat/conversations/{trip}/leave", null));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(BackAsync(app.Anonymous(), "robin@example.com")));
        await OkAsync(app.Anonymous().PostAsJsonAsync($"/api/chat/join/{await InviteAsync(owner, trip)}", new { name = "Robin", email = "robin@example.com" }));
    }

    [Fact]
    public async Task An_administrator_can_revoke_email_recovery_without_removing_the_guest()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var invitation = await InviteAsync(owner, trip);
        var phone = app.Anonymous();
        const string email = "robin@example.com";
        var joined = await OkAsync(phone.PostAsJsonAsync($"/api/chat/join/{invitation}", new { name = "Robin", email }));
        await PostAsync(phone, trip, "Count me in");

        var laptop = app.Anonymous();
        await OkAsync(BackAsync(laptop, email));
        var guest = (await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests")[0];
        var id = guest.GetProperty("id").GetString();
        Assert.True(guest.GetProperty("hasEmailRecovery").GetBoolean());
        var revoke = $"/api/host/chat/guests/{id}/email-recovery";
        var member = await app.AddUserAsync(owner, "member");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(member.DeleteAsync(revoke)));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(phone.DeleteAsync(revoke)));

        await OkAsync(owner.DeleteAsync(revoke));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(phone.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(laptop.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(BackAsync(app.Anonymous(), email)));

        var remaining = (await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests")[0];
        Assert.Equal(id, remaining.GetProperty("id").GetString());
        Assert.False(remaining.GetProperty("hasEmailRecovery").GetBoolean());
        await OkAsync(phone.PostAsync($"/api/chat/back/{Token(joined.GetProperty("link").GetString()!)}", null));
        // Retrying revocation after a lost response does not end a fresh personal-link sign-in.
        await OkAsync(owner.DeleteAsync(revoke));
        Assert.Equal(["Count me in"], await BodiesAsync(phone, trip));
    }

    [Fact]
    public async Task An_email_is_one_guest_s_and_looking_for_them_is_slowed()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var token = await InviteAsync(owner, trip, maxPeople: 2);
        await OkAsync(app.Anonymous().PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Robin", email = "robin@example.com" }));

        // Somebody else joining with it is told so, not made Robin, and the place they'd have taken is still there.
        var kai = app.Anonymous();
        var refused = await kai.PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Kai", email = "ROBIN@example.com" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("already uses that email. If that’s you, choose “Use your email.”",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(kai.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(kai.PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Kai", email = "not an address" })));
        await OkAsync(kai.PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Kai", email = "" }));

        // A guest who gave none can't be reached by leaving it empty.
        var stranger = app.Anonymous();
        foreach (var nothing in new[] { null, "", "  ", "robin" })
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(BackAsync(stranger, nothing)));

        // Ten wrong ones, the one above among them, and then not even the right one for a while.
        for (var tries = 0; tries < 9; tries++)
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(BackAsync(stranger, $"nobody{tries}@example.com")));
        Assert.Equal((HttpStatusCode)429, await StatusAsync(BackAsync(stranger, "robin@example.com")));
    }

    [Fact]
    public void Guests_from_before_emails_keep_their_links_and_new_ones_can_give_one()
    {
        var config = Directory.CreateDirectory(Path.Combine(_temporary, "Before")).FullName;
        var secrets = new SecretProtector(config);
        string back;
        {
            var database = new ControlDatabase(config);
            back = new ChatGuests(database, secrets, new ChatOptions()).Create("Granny", null).Guest.BackToken!;
            using var connection = database.Open();
            using var command = connection.CreateCommand();
            // As version 25 had it.
            command.CommandText = "DROP INDEX ix_chat_guests_email; ALTER TABLE chat_guests DROP COLUMN email_hash; PRAGMA user_version = 25;";
            command.ExecuteNonQuery();
        }
        var guests = new ChatGuests(new ControlDatabase(config), secrets, new ChatOptions());
        Assert.Equal("Granny", guests.Back(back).Session!.Guest.Name);
        var robin = guests.Create("Robin", null, "robin@example.com").Guest;
        Assert.Equal(robin.Id, guests.BackByEmail("robin@example.com")!.Guest.Id);
        Assert.Null(guests.BackByEmail("granny@example.com"));
    }

    [Fact]
    public async Task A_guest_taken_out_of_their_last_channel_is_gone_and_their_messages_stay()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var trip = await ChannelAsync(alex, "trip");
        var garden = await ChannelAsync(alex, "garden");
        var guest = app.Anonymous();
        await JoinAsync(guest, await InviteAsync(alex, trip), "Pat");
        await JoinAsync(guest, await InviteAsync(alex, garden));
        await PostAsync(guest, trip, "Hello from Pat");
        var link = (await OkAsync(guest.GetAsync("/api/chat/me"))).GetProperty("link").GetString()!;
        var id = (await OkAsync(guest.GetAsync("/api/chat/me"))).GetProperty("id").GetString()!;

        // Out of one channel, still a guest in the other. Anybody in the channel can take a guest out.
        await OkAsync(alex.DeleteAsync($"/api/chat/conversations/{trip}/people/{id}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(guest.GetAsync($"/api/chat/conversations/{trip}/messages")));
        await OkAsync(guest.GetAsync("/api/chat"));

        // Leaving the last one, they're gone: no sign-in, no link to come back by.
        await OkAsync(guest.PostAsync($"/api/chat/conversations/{garden}/leave", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().PostAsync($"/api/chat/back/{Token(link)}", null)));
        Assert.Empty((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());

        var page = await OkAsync(alex.GetAsync($"/api/chat/conversations/{trip}/messages"));
        Assert.Equal("Hello from Pat", page.GetProperty("messages")[0].GetProperty("body").GetString());
        var pat = page.GetProperty("people").GetProperty(id);
        Assert.Equal("Pat", pat.GetProperty("name").GetString());
        Assert.True(pat.GetProperty("guest").GetBoolean());
        Assert.False(pat.GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Turning_guests_off_signs_them_all_out_and_on_again_lets_them_back_by_their_own_links_only()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var token = await InviteAsync(owner, trip);
        var guest = app.Anonymous();
        await JoinAsync(guest, token, "Robin");
        var link = (await OkAsync(guest.GetAsync("/api/chat/me"))).GetProperty("link").GetString()!;

        // What the sign-in page goes by in offering guests their chat.
        Assert.True((await OkAsync(app.Anonymous().GetAsync("/api/session"))).GetProperty("guests").GetBoolean());
        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/guests", new { on = false }));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.GetAsync("/api/chat")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{token}")));
        using var disabled = await app.Anonymous().PostAsync($"/api/chat/back/{Token(link)}", null);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        var problem = await disabled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Chat guests are turned off on this Uncloud.", problem.GetProperty("detail").GetString());
        Assert.NotEqual("urn:uncloud:chat:unknown-personal-link", problem.GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { })));

        Assert.False((await OkAsync(app.Anonymous().GetAsync("/api/session"))).GetProperty("guests").GetBoolean());
        await OkAsync(owner.PutAsJsonAsync("/api/host/chat/guests", new { on = true }));
        await OkAsync(guest.PostAsync($"/api/chat/back/{Token(link)}", null));
        Assert.Equal(trip, (await OkAsync(guest.GetAsync("/api/chat"))).GetProperty("conversations")[0].GetProperty("id").GetString());
        // The invitation may have travelled while guests were off, so it stays off.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{token}")));
    }

    [Fact]
    public async Task A_guest_learns_no_name_of_anybody_outside_their_channel_from_a_mention()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await IdAsync(alex);
        var trip = await ChannelAsync(owner, "trip");
        var guest = app.Anonymous();
        await JoinAsync(guest, await InviteAsync(owner, trip), "Kit");
        await PostAsync(owner, trip, $"Ask <@{alexId}> about the car");

        var seen = await OkAsync(guest.GetAsync($"/api/chat/conversations/{trip}/messages"));
        Assert.Equal("Somebody", seen.GetProperty("people").GetProperty(alexId).GetProperty("name").GetString());
        Assert.Equal("owner", seen.GetProperty("people").GetProperty(await IdAsync(owner)).GetProperty("name").GetString());
        // Somebody with an account sees who it is.
        var shown = await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}/messages"));
        Assert.Equal("alex", shown.GetProperty("people").GetProperty(alexId).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_link_to_come_back_by_opened_while_signed_in_to_Uncloud_leaves_that_browser_as_it_was()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var guest = app.Anonymous();
        await JoinAsync(guest, await InviteAsync(owner, trip), "Kit");
        var link = (await OkAsync(guest.GetAsync("/api/chat/me"))).GetProperty("link").GetString()!;

        var answer = await OkAsync(owner.PostAsync($"/api/chat/back/{Token(link)}", null));
        Assert.Equal("owner", answer.GetProperty("account").GetString());
        // Signed out of Uncloud, the browser is nobody, not the guest.
        await OkAsync(owner.DeleteAsync("/api/session"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(owner.GetAsync("/api/chat")));
    }

    [Fact]
    public async Task A_join_taken_back_gives_the_invitation_its_place_back()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var guests = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Homebase.Core.Chat.ChatGuests>(app.Services);
        var invitation = guests.Invite(trip, await IdAsync(owner), TimeSpan.FromDays(1), maxPeople: 1);
        Assert.True(guests.Count(invitation));
        guests.Uncount(invitation);
        Assert.Equal(0, guests.Invitation(invitation.Id)!.Joined);
        await JoinAsync(app.Anonymous(), invitation.Token!, "Kit");

        // And the hour its join: any number taken back leave all it allows, and no more.
        var open = guests.Invite(trip, await IdAsync(owner), TimeSpan.FromDays(1), maxPeople: null);
        for (var tries = 0; tries <= Homebase.Core.Chat.ChatGuests.JoinsAnHour; tries++)
        {
            Assert.True(guests.Count(open));
            guests.Uncount(open);
        }
        for (var joins = 0; joins < Homebase.Core.Chat.ChatGuests.JoinsAnHour; joins++) Assert.True(guests.Count(open));
        Assert.False(guests.Count(open));
    }

    [Fact]
    public async Task Somebody_signed_in_to_Uncloud_joins_by_invitation_as_themself()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var token = await InviteAsync(owner, trip, maxPeople: 1);

        var page = await OkAsync(alex.GetAsync($"/api/chat/join/{token}"));
        Assert.Equal("alex", page.GetProperty("account").GetString());
        var joined = await JoinAsync(alex, token);
        Assert.False(joined.GetProperty("guest").GetBoolean());
        await PostAsync(alex, trip, "In as myself");
        Assert.Empty((await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests").EnumerateArray());
        // Opening it again, full as it is now, shows them their channel; joining again isn't another person through it.
        Assert.True((await OkAsync(alex.GetAsync($"/api/chat/join/{token}"))).GetProperty("joined").GetBoolean());
        await JoinAsync(alex, token);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{token}")));
    }

    [Fact]
    public async Task Deleting_an_account_turns_off_its_invitations_and_keeps_the_guests_it_asked_in()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var alex = await app.AddUserAsync(owner, "alex");
        var alexId = await IdAsync(alex);
        var trip = await ChannelAsync(alex, "trip");
        var token = await InviteAsync(alex, trip);
        var guest = app.Anonymous();
        await JoinAsync(guest, token, "Lee");
        await OkAsync(alex.PostAsJsonAsync($"/api/chat/conversations/{trip}/people", new { people = new[] { await IdAsync(owner) } }));

        await OkAsync(owner.DeleteAsync($"/api/users/{alexId}"));

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{token}")));
        await PostAsync(guest, trip, "Still here");
        var listed = (await OkAsync(owner.GetAsync("/api/host/chat/guests"))).GetProperty("guests")[0];
        Assert.Equal("Lee", listed.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("invitedBy").ValueKind);
    }

    [Fact]
    public async Task The_list_names_who_last_wrote_after_theyve_left()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var guest = app.Anonymous();
        await JoinAsync(guest, await InviteAsync(owner, trip), "Kit");
        var kit = await IdAsync(guest);
        await PostAsync(guest, trip, "The tomatoes are in");
        await OkAsync(guest.PostAsync($"/api/chat/conversations/{trip}/leave", null));

        var overview = await OkAsync(owner.GetAsync("/api/chat"));
        var conversation = overview.GetProperty("conversations").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == trip);
        Assert.Equal(kit, conversation.GetProperty("last").GetProperty("author").GetString());
        Assert.Equal("The tomatoes are in", conversation.GetProperty("last").GetProperty("text").GetString());
        var named = overview.GetProperty("people").EnumerateArray().Single(person => person.GetProperty("id").GetString() == kit);
        Assert.Equal("Kit", named.GetProperty("name").GetString());
    }

    [Fact]
    public async Task An_administrator_sees_every_guest_and_can_take_one_out_of_everything()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var guest = app.Anonymous();
        await JoinAsync(guest, await InviteAsync(owner, trip), "Jo");
        var list = await OkAsync(owner.GetAsync("/api/host/chat/guests"));
        Assert.True(list.GetProperty("on").GetBoolean());
        var jo = list.GetProperty("guests")[0];
        Assert.Equal("owner", jo.GetProperty("invitedBy").GetString());
        Assert.Equal("trip", jo.GetProperty("channels")[0].GetProperty("name").GetString());
        Assert.Equal("trip", list.GetProperty("invitations")[0].GetProperty("channel").GetString());

        var member = await app.AddUserAsync(owner, "member");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(member.GetAsync("/api/host/chat/guests")));

        await OkAsync(owner.DeleteAsync($"/api/host/chat/guests/{jo.GetProperty("id").GetString()}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.GetAsync("/api/chat")));
        Assert.DoesNotContain(jo.GetProperty("id").GetString(), (await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}")))
            .GetProperty("people").EnumerateArray().Select(id => id.GetString()));
    }

    [Fact]
    public async Task A_guest_sends_at_most_thirty_messages_a_minute_and_their_name_is_checked()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var token = await InviteAsync(owner, trip);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(app.Anonymous().PostAsJsonAsync($"/api/chat/join/{token}", new { name = "  " })));
        Assert.Equal(HttpStatusCode.BadRequest,
            await StatusAsync(app.Anonymous().PostAsJsonAsync($"/api/chat/join/{token}", new { name = new string('x', 61) })));
        var guest = app.Anonymous();
        await JoinAsync(guest, token, "‮ynnarG");
        Assert.Equal("ynnarG", (await OkAsync(guest.GetAsync("/api/chat/me"))).GetProperty("name").GetString());

        for (var sent = 0; sent < 30; sent++) await PostAsync(guest, trip, $"Message {sent}");
        Assert.Equal((HttpStatusCode)429, await StatusAsync(
            guest.PostAsJsonAsync($"/api/chat/conversations/{trip}/messages", new { body = "One too many" })));
        // Accounts aren't held to it.
        await PostAsync(owner, trip, "Not me");
    }

    [Fact]
    public async Task Archiving_turns_an_invitation_off_only_once_the_archive_is_kept()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var kept = await InviteAsync(owner, trip);
        var lost = await InviteAsync(owner, trip);

        // Archiving and renaming arrive together. The rename is refused once this request has marked the channel
        // archived, and that refusal rolls the archive back. The invitation has to survive with it.
        var refused = await owner.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true, name = "general" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.False((await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}"))).GetProperty("archived").GetBoolean());
        await JoinAsync(app.Anonymous(), kept, "Pat");

        await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{trip}", new { archived = true }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{lost}")));
    }

    [Fact]
    public async Task Deleting_a_channel_turns_its_invitations_off_and_lets_its_guests_go()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip");
        var token = await InviteAsync(owner, trip);
        var guest = app.Anonymous();
        await JoinAsync(guest, token, "Pat");

        // Not a guest's to do, whatever channel it is.
        Assert.False((await OkAsync(guest.GetAsync($"/api/chat/conversations/{trip}"))).GetProperty("canDelete").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.DeleteAsync($"/api/chat/conversations/{trip}")));

        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/chat/join/{token}")));
        // It was their only channel, so there's nothing left here for them.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(guest.GetAsync("/api/chat")));
    }

    [Fact]
    public async Task A_guest_s_uploads_at_once_share_one_day_s_allowance()
    {
        const long megabyte = 1024 * 1024;
        var app = new TestHost(_config, settings: new Dictionary<string, string?> { ["Homebase:Chat:GuestBytesADay"] = $"{10 * megabyte}" });
        using var _ = app;
        var owner = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _host);
        var trip = await ChannelAsync(owner, "trip");
        var browser = app.Anonymous();
        await JoinAsync(browser, await InviteAsync(owner, trip), "Pat");
        var me = await OkAsync(browser.GetAsync("/api/chat/me"));
        var guest = new Homebase.Core.Chat.ChatCaller(me.GetProperty("id").GetString()!, "Pat", IsAdmin: false, Guest: true);
        var chat = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Homebase.Core.Chat.ChatService>(app.Services);

        // One upload has sent 6 MB and is still going; another, started meanwhile, can't have the 6 MB it held.
        var gate = new TaskCompletionSource();
        var first = new Arriving(6 * megabyte, gate.Task);
        var going = chat.UploadAsync(guest, first, "one.bin", CancellationToken.None);
        await first.Sent;
        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            chat.UploadAsync(guest, new Arriving(6 * megabyte, Task.CompletedTask), "two.bin", CancellationToken.None));
        Assert.Equal("too_large", refused.Code);
        gate.SetResult();
        Assert.Equal(6 * megabyte, (await going).Size);

        // Once it's in, what's left of the day is what it left: 3 MB fits, 2 MB more doesn't.
        await chat.UploadAsync(guest, new Arriving(3 * megabyte, Task.CompletedTask), "three.bin", CancellationToken.None);
        await Assert.ThrowsAsync<LibraryException>(() =>
            chat.UploadAsync(guest, new Arriving(2 * megabyte, Task.CompletedTask), "four.bin", CancellationToken.None));
    }

    /// <summary>A file arriving: all its bytes, and then, before it ends, a wait for <paramref name="ends"/>.</summary>
    private sealed class Arriving(long length, Task ends) : Stream
    {
        private long _left = length;
        private readonly TaskCompletionSource _sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Finishes once every byte has been read, while the end is still to come.</summary>
        public Task Sent => _sent.Task;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_left == 0)
            {
                _sent.TrySetResult();
                await ends;
                return 0;
            }
            var count = (int)Math.Min(_left, buffer.Length);
            buffer.Span[..count].Fill(7);
            _left -= count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().Result;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task<string> IdAsync(HttpClient client) =>
        (await OkAsync(client.GetAsync("/api/chat"))).GetProperty("me").GetProperty("id").GetString()!;

    [Fact]
    public async Task A_guest_replies_and_reacts_in_their_channel_and_reaches_no_thread_outside_it()
    {
        var (app, owner) = await StartAsync();
        using var _ = app;
        var trip = await ChannelAsync(owner, "trip", isPrivate: true);
        var other = await ChannelAsync(owner, "secret-plans", isPrivate: true);
        Task<JsonElement> SendAsync(HttpClient client, string conversation, string body, long? thread = null) =>
            OkAsync(client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, thread }));
        var flights = (await SendAsync(owner, trip, "Flights are booked")).GetProperty("id").GetInt64();
        var hidden = (await SendAsync(owner, other, "Granny's present")).GetProperty("id").GetInt64();
        await SendAsync(owner, other, "A scarf", hidden);
        var granny = app.Anonymous();
        await JoinAsync(granny, await InviteAsync(owner, trip), "Granny");

        // In their channel: replying, reacting, following, and their list of threads.
        await SendAsync(granny, trip, "Window seat please", flights);
        await OkAsync(granny.PutAsJsonAsync($"/api/chat/messages/{flights}/reactions", new { emoji = "✈️", on = true }));
        var thread = await OkAsync(granny.GetAsync($"/api/chat/messages/{flights}/thread"));
        Assert.True(thread.GetProperty("following").GetBoolean());
        Assert.Equal("Window seat please", Assert.Single(thread.GetProperty("replies").EnumerateArray()).GetProperty("body").GetString());
        await SendAsync(owner, trip, "Done", flights);
        Assert.Equal(1, (await OkAsync(granny.GetAsync("/api/chat"))).GetProperty("threads").GetInt32());
        Assert.Equal([flights], (await OkAsync(granny.GetAsync("/api/chat/threads"))).GetProperty("threads").EnumerateArray()
            .Select(followed => followed.GetProperty("message").GetProperty("id").GetInt64()).ToArray());

        // Outside it, nothing: not the thread, nor following, reacting or replying.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(granny.GetAsync($"/api/chat/messages/{hidden}/thread")));
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(granny.PutAsJsonAsync($"/api/chat/messages/{hidden}/follow", new { on = true })));
        Assert.Equal(HttpStatusCode.NotFound,
            await StatusAsync(granny.PutAsJsonAsync($"/api/chat/messages/{hidden}/reactions", new { emoji = "👀", on = true })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(granny.PostAsJsonAsync($"/api/chat/conversations/{trip}/messages",
            new { body = "Peek", thread = hidden })));
        // Adding a reaction and taking it back counts both times: taking one back gives nothing back. With ✈️ above,
        // 59 more reach the 60 a guest has in a minute.
        for (var turn = 0; turn < 59; turn++)
            await OkAsync(granny.PutAsJsonAsync($"/api/chat/messages/{flights}/reactions", new { emoji = "😀", on = turn % 2 == 0 }));
        Assert.Equal((HttpStatusCode)429,
            await StatusAsync(granny.PutAsJsonAsync($"/api/chat/messages/{flights}/reactions", new { emoji = "😀", on = true })));
        // And a guest has no session outside /api/chat, so Settings' GIFs don't answer them at all.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(granny.GetAsync("/api/host/chat/gifs")));
    }
}
