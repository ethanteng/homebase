using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Calls;

namespace Homebase.Tests;

/// <summary>Calls (docs/calls.md): who gets into one, how, and when it's over, with a video server stood in for.</summary>
public sealed class CallTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("homebase-calls-").FullName;
    private readonly Clock _clock = new();
    private readonly Server _server = new();

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>Real time, and whatever's been added to it.</summary>
    private sealed class Clock : TimeProvider
    {
        private TimeSpan _ahead;
        public void Advance(TimeSpan by) => _ahead += by;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _ahead;
    }

    private sealed class Server : ICallServer
    {
        public ConcurrentQueue<string> Did { get; } = new();
        public bool Down { get; set; }
        /// <summary>Whether it can't be asked to take anybody off, or end anything.</summary>
        public bool Deaf { get; set; }
        /// <summary>What a pass waits for, when one is to take its time.</summary>
        public Task? Slow { get; set; }
        public string Sources => "https://video.test wss://video.test";
        public async Task<CallPass> PassAsync(string call, string person, CancellationToken cancellationToken)
        {
            if (Slow is { } slow) await slow;
            if (Down) throw new LibraryException("Not now.", "unavailable");
            Did.Enqueue($"pass {call} {person}");
            return new CallPass("wss://video.test", $"pass-{person}");
        }
        public Task RemoveAsync(string call, string person, CancellationToken cancellationToken) => Do($"remove {call} {person}");
        public Task EndAsync(string call, CancellationToken cancellationToken) => Do($"end {call}");
        private Task Do(string what)
        {
            if (Deaf) throw new LibraryException("Not now.", "unavailable");
            Did.Enqueue(what);
            return Task.CompletedTask;
        }
    }

    /// <summary>A host with calls on, unless they aren't to be. Nothing waits unless it's told to, and nothing is looked at but when a test does.</summary>
    private async Task<(TestHost App, HttpClient Owner)> HostAsync(bool on = true, TimeSpan? wait = null)
    {
        var app = Host(wait);
        var owner = await app.SignUpAsync(calendar: true);
        await TestHost.SetHostRootAsync(owner, Directory.CreateDirectory(Path.Combine(_root, "files")).FullName);
        // What people outside the house are shown of them, which is never what they sign in with.
        await OkAsync(owner.PutAsJsonAsync("/api/calendar/name", new { name = "maya" }));
        if (on) await OkAsync(owner.PutAsJsonAsync("/api/host/calls", new { on = true }));
        return (app, owner);
    }

    private TestHost Host(TimeSpan? wait = null) => new(Path.Combine(_root, "config"), callServer: _server,
        calls: new CallOptions { Clock = _clock, Wait = wait ?? TimeSpan.Zero, Every = TimeSpan.FromDays(1) });

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> asked)
    {
        using var answer = await asked;
        var body = await answer.Content.ReadAsStringAsync();
        Assert.True(answer.IsSuccessStatusCode, $"{(int)answer.StatusCode}: {body}");
        return body.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(body) : default;
    }

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> asked)
    {
        using var answer = await asked;
        return answer.StatusCode;
    }

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static Task<JsonElement> JoinAsync(HttpClient client, string path, string? name = null) => OkAsync(client.PostAsJsonAsync($"/api{path}/join".Replace("/call/", "/call/at/"), new { name }));
    private static Task<JsonElement> WaitAsync(HttpClient client, string path, JsonElement waiting) => OkAsync(client.PostAsJsonAsync($"/api{path}/wait".Replace("/call/", "/call/at/"), new { ticket = Text(waiting, "ticket") }));
    private static Task<JsonElement> BeatAsync(HttpClient client, JsonElement joined, long version = 0) => OkAsync(client.PostAsJsonAsync("/api/call/beat", new { ticket = Text(joined, "ticket"), version }));
    private static Task<HttpResponseMessage> DoAsync(HttpClient client, string what, JsonElement joined, string? id = null, bool letIn = false) =>
        client.PostAsJsonAsync($"/api/call/{what}", new { ticket = Text(joined, "ticket"), id, letIn });
    private static string[] Names(JsonElement view) => [.. view.GetProperty("people").EnumerateArray().Select(person => Text(person, "name"))];
    private static async Task<JsonElement> RoomAsync(HttpClient client) => (await OkAsync(client.GetAsync("/api/calls"))).GetProperty("rooms")[0];
    private static CallService Calls(TestHost app) => (CallService)app.Services.GetService(typeof(CallService))!;

    /// <summary>What's said to the video server is said behind the answer, so it's waited for.</summary>
    private async Task SaidAsync(string what)
    {
        for (var tries = 0; tries < 100 && !_server.Did.Contains(what); tries++) await Task.Delay(20);
        Assert.Contains(what, _server.Did);
    }

    [Fact]
    public async Task Calls_are_off_until_an_administrator_turns_them_on_and_turning_them_off_ends_them()
    {
        var (app, owner) = await HostAsync(on: false);
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        Assert.False((await OkAsync(owner.GetAsync("/api/session"))).GetProperty("calls").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(owner.GetAsync("/api/calls")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(owner.PostAsJsonAsync("/api/calls", new { })));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(app.Anonymous().GetAsync("/api/call/at/maya")));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(leo.PutAsJsonAsync("/api/host/calls", new { on = true })));
        Assert.DoesNotContain("video.test", (await owner.GetAsync("/call/maya")).Headers.GetValues("Content-Security-Policy").Single());

        await OkAsync(owner.PutAsJsonAsync("/api/host/calls", new { on = true }));
        Assert.True((await OkAsync(leo.GetAsync("/api/session"))).GetProperty("calls").GetBoolean());
        Assert.False((await OkAsync(app.Anonymous().GetAsync("/api/session"))).GetProperty("calls").GetBoolean());
        var joined = await JoinAsync(owner, Text(await RoomAsync(owner), "path"));

        await OkAsync(owner.PutAsJsonAsync("/api/host/calls", new { on = false }));
        Assert.Equal("over", Text(await BeatAsync(owner, joined), "state"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(DoAsync(owner, "again", joined)));
        await SaidAsync($"end {_server.Did.First().Split(' ')[1]}");
    }

    [Fact]
    public async Task Only_a_calls_page_may_reach_the_video_server_and_none_is_indexed()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var page = await owner.GetAsync("/call/maya");
        Assert.Contains("connect-src 'self' https://video.test wss://video.test;", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("noindex", page.Headers.GetValues("X-Robots-Tag").Single());
        Assert.Contains("noindex", (await owner.GetAsync("/api/call/at/maya")).Headers.GetValues("X-Robots-Tag").Single());
        Assert.DoesNotContain("video.test", (await owner.GetAsync("/calls")).Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task A_guest_at_a_room_waits_for_somebody_from_the_household_and_then_to_be_let_in()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var room = await RoomAsync(owner);
        var path = Text(room, "path");
        Assert.Equal("/call/maya", path);
        Assert.True(room.GetProperty("ask").GetBoolean());
        var guest = app.Anonymous();
        var about = await OkAsync(guest.GetAsync("/api/call/at/maya"));
        Assert.Equal("Maya’s room", Text(about, "title"));
        Assert.Equal(JsonValueKind.Null, about.GetProperty("name").ValueKind);
        Assert.True(about.GetProperty("guest").GetBoolean() && about.GetProperty("ask").GetBoolean());
        about = await OkAsync(owner.GetAsync("/api/call/at/maya"));
        Assert.Equal("owner", Text(about, "name"));
        Assert.False(about.GetProperty("guest").GetBoolean() || about.GetProperty("ask").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(guest.PostAsJsonAsync("/api/call/at/maya/join", new { name = "  " })));
        var waiting = await JoinAsync(guest, path, "Nana");
        Assert.Equal("early", Text(waiting, "state"));
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("key").ValueKind);
        Assert.Empty(_server.Did);
        Assert.Equal("Nana", (await RoomAsync(owner)).GetProperty("waiting")[0].GetString());

        var host = await JoinAsync(owner, path, "Somebody else");
        Assert.Equal("in", Text(host, "state"));
        waiting = await WaitAsync(guest, path, waiting);
        Assert.Equal("asking", Text(waiting, "state"));
        var view = await BeatAsync(owner, host);
        // Somebody signed in is who they are, whatever they say.
        Assert.Equal(["owner"], Names(view));
        var knock = Assert.Single(view.GetProperty("knocking").EnumerateArray());
        Assert.Equal("Nana", Text(knock, "name"));

        await OkAsync(DoAsync(owner, "answer", host, Text(knock, "id"), letIn: true));
        var inside = await WaitAsync(guest, path, waiting);
        Assert.Equal("in", Text(inside, "state"));
        Assert.Equal(Text(host, "key"), Text(inside, "key"));
        Assert.Equal(64, Text(inside, "key").Length);
        Assert.NotEqual(Text(host, "id"), Text(inside, "id"));
        view = await BeatAsync(guest, inside);
        Assert.Equal(["owner", "Nana"], Names(view));
        Assert.Empty(view.GetProperty("knocking").EnumerateArray());
        // Who's at the door is the household's to know, and to answer.
        await JoinAsync(app.Anonymous(), path, "Stranger");
        Assert.Empty((await BeatAsync(guest, inside)).GetProperty("knocking").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(DoAsync(guest, "answer", inside, "x", letIn: true)));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(DoAsync(guest, "remove", inside, Text(host, "id"))));
        // Nothing said to the video server has a name in it, or the key.
        Assert.DoesNotContain(_server.Did, said => said.Contains("Nana") || said.Contains("owner") || said.Contains(Text(host, "key")));
    }

    [Fact]
    public async Task Somebody_can_be_turned_away_or_taken_off_and_doesnt_get_back_by_themself()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var path = Text(await RoomAsync(owner), "path");
        var host = await JoinAsync(owner, path);
        var guest = app.Anonymous();
        var waiting = await JoinAsync(guest, path, "Pat");
        await OkAsync(DoAsync(owner, "answer", host, Text((await BeatAsync(owner, host)).GetProperty("knocking")[0], "id")));
        Assert.Equal("away", Text(await WaitAsync(guest, path, waiting), "state"));

        // A call anybody with the link walks into, until somebody has been taken off it.
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        host = await JoinAsync(owner, link);
        var inside = await JoinAsync(guest, link, "Pat");
        Assert.Equal("in", Text(inside, "state"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(DoAsync(owner, "remove", host, Text(host, "id"))));
        await OkAsync(DoAsync(owner, "remove", host, Text(inside, "id")));
        await SaidAsync($"remove {_server.Did.Last(said => said.StartsWith("pass")).Split(' ')[1]} {Text(inside, "id")}");
        Assert.Equal("removed", Text(await BeatAsync(guest, inside), "state"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(DoAsync(guest, "again", inside)));
        Assert.Equal("asking", Text(await JoinAsync(guest, link, "Pat"), "state"));
    }

    [Fact]
    public async Task A_guest_can_retry_a_failed_pass_without_knocking_again()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var path = Text(await RoomAsync(owner), "path");
        var host = await JoinAsync(owner, path);
        var guest = app.Anonymous();
        var waiting = await JoinAsync(guest, path, "Pat");
        var knock = Assert.Single((await BeatAsync(owner, host)).GetProperty("knocking").EnumerateArray());
        await OkAsync(DoAsync(owner, "answer", host, Text(knock, "id"), letIn: true));

        _server.Down = true;
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(
            guest.PostAsJsonAsync($"/api/call/at/{path[6..]}/wait", new { ticket = Text(waiting, "ticket") })));
        _server.Down = false;

        Assert.Equal("in", Text(await WaitAsync(guest, path, waiting), "state"));
    }

    [Fact]
    public async Task A_guest_taken_off_while_their_pass_is_on_its_way_has_to_ask_again()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var path = Text(await RoomAsync(owner), "path");
        var host = await JoinAsync(owner, path);
        var guest = app.Anonymous();
        var waiting = await JoinAsync(guest, path, "Pat");
        var knock = Assert.Single((await BeatAsync(owner, host)).GetProperty("knocking").EnumerateArray());
        await OkAsync(DoAsync(owner, "answer", host, Text(knock, "id"), letIn: true));

        var slow = new TaskCompletionSource();
        _server.Slow = slow.Task;
        var entering = StatusAsync(guest.PostAsJsonAsync($"/api/call/at/{path[6..]}/wait", new { ticket = Text(waiting, "ticket") }));
        var pat = default(JsonElement);
        for (var tries = 0; tries < 100 && pat.ValueKind == JsonValueKind.Undefined; tries++)
        {
            pat = (await BeatAsync(owner, host)).GetProperty("people").EnumerateArray().FirstOrDefault(person => Text(person, "name") == "Pat");
            if (pat.ValueKind == JsonValueKind.Undefined) await Task.Delay(20);
        }
        await OkAsync(DoAsync(owner, "remove", host, Text(pat, "id")));
        slow.SetResult();
        Assert.Equal(HttpStatusCode.NotFound, await entering);

        // The same page asking again is at the door, not let in by what was said before.
        Assert.Equal("asking", Text(await WaitAsync(guest, path, waiting), "state"));
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));
    }

    [Fact]
    public async Task Whoever_waits_at_the_old_link_isnt_let_in_when_guests_no_longer_ask()
    {
        var (app, owner) = await HostAsync(wait: TimeSpan.FromMinutes(1));
        await using var _ = app;
        var club = await OkAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Book club" }));
        var old = Text(club, "path");
        var host = await JoinAsync(owner, old);
        var guest = app.Anonymous();
        var waiting = await JoinAsync(guest, old, "Pat");
        Assert.Equal("asking", Text(waiting, "state"));

        // Their page's question is waiting here for an answer when the link changes.
        var asked = WaitAsync(guest, old, waiting);
        await Task.Delay(200);
        Assert.False(asked.IsCompleted);
        club = await OkAsync(owner.PatchAsJsonAsync($"/api/calls/rooms/{Text(club, "id")}", new { ask = false }));
        Assert.Equal("away", Text(await asked, "state"));
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));

        // The new link is all it takes.
        Assert.Equal("in", Text(await JoinAsync(guest, Text(club, "path"), "Pat"), "state"));
    }

    [Fact]
    public async Task Room_quota_reserves_a_slot_for_the_personal_room()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        for (var index = 0; index < CallRooms.MostRooms - 2; index++)
            await OkAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = $"Room {index}" }));

        var statuses = await Task.WhenAll(
            StatusAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Last room" })),
            StatusAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Another room" })));

        Assert.Single(statuses, status => status == HttpStatusCode.OK);
        Assert.Single(statuses, status => status == HttpStatusCode.BadRequest);
        var rooms = (await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("rooms");
        Assert.Equal(CallRooms.MostRooms, rooms.GetArrayLength());
        Assert.True(rooms[0].GetProperty("own").GetBoolean());
    }

    [Fact]
    public async Task Failed_room_link_rotation_preserves_the_knocking_requirement()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var club = await OkAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Book club" }));
        var rooms = (CallRooms)app.Services.GetService(typeof(CallRooms))!;
        var before = rooms.Room(Text(club, "id"))!;
        var database = (ControlDatabase)app.Services.GetService(typeof(ControlDatabase))!;
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER refuse_path_change BEFORE UPDATE OF path ON call_rooms
                BEGIN SELECT RAISE(ABORT, 'path change failed'); END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => rooms.Change(before.OwnerId, before.Id, null, false, false));
        Assert.Equal(before, rooms.Room(before.Id));
    }

    [Fact]
    public async Task Rooms_are_added_named_and_relinked_and_the_old_link_leads_nowhere()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var club = await OkAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Book club" }));
        Assert.Equal("/call/book-club", Text(club, "path"));
        Assert.EndsWith("/call/book-club", Text(club, "link"));
        Assert.Equal("/call/book-club-2", Text(await OkAsync(leo.PostAsJsonAsync("/api/calls/rooms", new { name = "Book Club!" })), "path"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = " " })));
        // Only their own are listed, and theirs to change.
        Assert.Equal(2, (await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("rooms").GetArrayLength());
        var at = $"/api/calls/rooms/{Text(club, "id")}";
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(leo.PatchAsJsonAsync(at, new { name = "Mine" })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(leo.DeleteAsync(at)));

        // A new name keeps the link, which is on people's fridges by now.
        club = await OkAsync(owner.PatchAsJsonAsync(at, new { name = "Reading" }));
        Assert.Equal("/call/book-club", Text(club, "path"));
        // Guests who don't ask need a link nobody can guess.
        club = await OkAsync(owner.PatchAsJsonAsync(at, new { ask = false }));
        Assert.Matches("^/call/book-club-[a-z2-9]{12}$", Text(club, "path"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync("/api/call/at/book-club")));
        var before = Text(club, "path");
        club = await OkAsync(owner.PatchAsJsonAsync(at, new { newLink = true }));
        Assert.Matches("^/call/book-club-[a-z2-9]{12}$", Text(club, "path"));
        Assert.NotEqual(before, Text(club, "path"));

        var early = app.Anonymous();
        var waiting = await JoinAsync(early, Text(club, "path"), "Pat");
        Assert.Equal("early", Text(waiting, "state"));
        // Anybody here can walk in, whoever's room it is, and then those waiting for somebody can too.
        await JoinAsync(leo, Text(club, "path"));
        Assert.Equal("in", Text(await WaitAsync(early, Text(club, "path"), waiting), "state"));
        var now = Assert.Single((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        Assert.Equal("Reading", Text(now, "title"));

        await OkAsync(owner.DeleteAsync(at));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(app.Anonymous().GetAsync($"/api/call/at/{Text(club, "path")[6..]}")));
        Assert.Empty((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        // Everybody has one of their own, which can go without a name, and stays.
        at = $"/api/calls/rooms/{Text(await RoomAsync(owner), "id")}";
        Assert.Equal("Tea", Text(await OkAsync(owner.PatchAsJsonAsync(at, new { name = "Tea" })), "name"));
        Assert.Equal(JsonValueKind.Null, (await OkAsync(owner.PatchAsJsonAsync(at, new { name = "", ask = true }))).GetProperty("name").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.DeleteAsync(at)));
    }

    [Fact]
    public async Task Guests_left_alone_have_five_minutes_and_somebody_coming_back_stops_that()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        var host = await JoinAsync(owner, link);
        var guest = app.Anonymous();
        var inside = await JoinAsync(guest, link, "Pat");
        await OkAsync(DoAsync(owner, "leave", host));
        Assert.Equal("left", Text(await BeatAsync(owner, host), "state"));
        Assert.NotEqual(JsonValueKind.Null, (await BeatAsync(guest, inside)).GetProperty("endsAt").ValueKind);
        // Nobody else gets in meanwhile.
        Assert.Equal("early", Text(await JoinAsync(app.Anonymous(), link, "Lee"), "state"));

        async Task MinutesAsync(int minutes)
        {
            for (var half = 0; half < minutes * 2; half++)
            {
                _clock.Advance(TimeSpan.FromSeconds(30));
                await BeatAsync(guest, inside);
                Calls(app).Sweep();
            }
        }
        await MinutesAsync(4);
        host = await JoinAsync(owner, link);
        Assert.Equal(JsonValueKind.Null, (await BeatAsync(guest, inside)).GetProperty("endsAt").ValueKind);
        await OkAsync(DoAsync(owner, "leave", host));
        await MinutesAsync(4);
        Assert.Equal("on", Text(await BeatAsync(guest, inside), "state"));
        await MinutesAsync(1);
        Assert.Equal("over", Text(await BeatAsync(guest, inside), "state"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(DoAsync(guest, "again", inside)));
        await SaidAsync($"end {_server.Did.First().Split(' ')[1]}");
    }

    [Fact]
    public async Task A_page_that_goes_quiet_is_counted_out_and_back_in_when_its_heard_from()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var path = Text(await RoomAsync(owner), "path");
        var (one, two) = (await JoinAsync(owner, path), await JoinAsync(leo, path));
        _clock.Advance(TimeSpan.FromSeconds(40));
        await BeatAsync(owner, one);
        _clock.Advance(TimeSpan.FromSeconds(10));
        Calls(app).Sweep();
        Assert.Equal(["owner"], Names(await BeatAsync(owner, one)));
        Assert.Equal(["owner", "leo"], Names(await BeatAsync(leo, two)));
        // Everybody at once is this host having been out of touch: the call has gone on without it.
        _clock.Advance(TimeSpan.FromMinutes(2));
        Calls(app).Sweep();
        Assert.Equal(["leo"], Names(await BeatAsync(leo, two)));
        Assert.DoesNotContain(_server.Did, said => said.StartsWith("end"));
    }

    [Fact]
    public async Task A_call_goes_on_through_a_restart_with_the_same_key()
    {
        var (app, owner) = await HostAsync();
        var path = Text(await RoomAsync(owner), "path");
        var (mine, theirs) = (await JoinAsync(owner, path), await JoinAsync(app.Anonymous(), path, "Pat"));
        await app.DisposeAsync();

        await using var again = Host();
        owner = await again.SignInAsync("owner");
        Assert.Equal("on", Text(await BeatAsync(owner, mine), "state"));
        Assert.Equal(["owner"], Names(await BeatAsync(owner, mine)));
        // Still at the door too.
        Assert.Equal("asking", Text(await WaitAsync(again.Anonymous(), path, theirs), "state"));
        Assert.Equal("Pat", Text((await BeatAsync(owner, mine)).GetProperty("knocking")[0], "name"));
        var back = await OkAsync(DoAsync(owner, "again", mine));
        Assert.Equal(Text(mine, "key"), Text(back, "key"));
        Assert.Equal(Text(mine, "id"), Text(back, "id"));
    }

    [Fact]
    public async Task A_call_takes_ten_and_there_are_two_at_once()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var links = new List<string>();
        for (var made = 0; made < 3; made++) links.Add(Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path"));
        var host = await JoinAsync(owner, links[0]);
        for (var more = 0; more < 9; more++) Assert.Equal("in", Text(await JoinAsync(app.Anonymous(), links[0], $"Guest {more}"), "state"));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(owner.PostAsJsonAsync($"/api/call/at/{links[0][6..]}/join", new { })));
        await JoinAsync(owner, links[1]);
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(owner.PostAsJsonAsync($"/api/call/at/{links[2][6..]}/join", new { })));

        // One the video server has no pass for isn't going on, and nobody is on it.
        _server.Down = true;
        await OkAsync(DoAsync(owner, "leave", host));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(owner.PostAsJsonAsync($"/api/call/at/{links[0][6..]}/join", new { })));
        Assert.DoesNotContain((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray(),
            call => call.GetProperty("people").EnumerateArray().Any(name => name.GetString() == "owner") && Text(call, "path") == links[0]);
    }

    [Fact]
    public async Task Calls_nobody_is_heard_from_still_count_until_theyre_over()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var links = new List<string>();
        for (var made = 0; made < 3; made++) links.Add(Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path"));
        Task<HttpStatusCode> ThirdAsync() => StatusAsync(owner.PostAsJsonAsync($"/api/call/at/{links[2][6..]}/join", new { }));
        var one = await JoinAsync(owner, links[0]);
        await JoinAsync(owner, links[1]);
        await MinutesAsync(app, 1);
        Assert.Empty((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, await ThirdAsync());
        // Neither is kept from coming back: one as its page is heard from, the other by somebody joining it again.
        Assert.Equal("on", Text(await BeatAsync(owner, one), "state"));
        Assert.Equal("in", Text(await JoinAsync(owner, links[1]), "state"));
        Assert.Equal(HttpStatusCode.Conflict, await ThirdAsync());
        await MinutesAsync(app, 7);
        Assert.Equal(HttpStatusCode.OK, await ThirdAsync());
    }

    [Fact]
    public async Task A_page_hears_of_somebody_joining_as_they_do()
    {
        var (app, owner) = await HostAsync(wait: TimeSpan.FromSeconds(20));
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var path = Text(await RoomAsync(owner), "path");
        var host = await JoinAsync(owner, path);
        var version = (await BeatAsync(owner, host)).GetProperty("version").GetInt64();
        var hearing = BeatAsync(owner, host, version);
        await Task.Delay(200);
        Assert.False(hearing.IsCompleted);
        await JoinAsync(leo, path);
        Assert.Equal(["owner", "leo"], Names(await hearing.WaitAsync(TimeSpan.FromSeconds(5))));
    }

    [Fact]
    public async Task Links_that_lead_nowhere_cant_be_gone_through()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var guest = app.Anonymous();
        for (var tries = 0; tries < 10; tries++) Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(guest.GetAsync($"/api/call/at/nobody-{tries}")));
        Assert.Equal((HttpStatusCode)429, await StatusAsync(guest.GetAsync("/api/call/at/maya")));
        // Somebody signed in isn't guessing.
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.GetAsync("/api/call/at/nobody")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.PostAsJsonAsync("/api/call/beat", new { ticket = "made-up", version = 0 })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(owner.PostAsJsonAsync("/api/call/beat", new { })));
        // A link made for a call there and then is good for a day of it.
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        Assert.Equal("Call", Text(await OkAsync(owner.GetAsync($"/api{link}".Replace("/call/", "/call/at/"))), "title"));
    }

    [Fact]
    public async Task An_events_call_opens_for_as_long_as_the_event_is_there()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var today = DateTime.UtcNow.Date;
        var made = await OkAsync(owner.PostAsJsonAsync("/api/calendar/events?zone=UTC", new
        {
            title = "Piano lesson", allDay = false, start = $"{today:yyyy-MM-dd}T17:30", end = $"{today:yyyy-MM-dd}T18:00", zone = "UTC", call = true,
        }));
        var video = Text(made, "video");
        Assert.Equal(video, Text(made, "location"));
        var path = new Uri(video).AbsolutePath;
        Assert.Matches("^/call/[A-Za-z0-9_-]{22}$", path);
        var guest = app.Anonymous();
        Assert.Equal("Piano lesson", Text(await OkAsync(guest.GetAsync($"/api/call/at/{path[6..]}")), "title"));
        var listed = Assert.Single((await OkAsync(owner.GetAsync($"/api/calls?day={today:yyyy-MM-dd}&zone=UTC"))).GetProperty("today").EnumerateArray());
        Assert.Equal(path, Text(listed, "path"));

        // Whoever opens it walks in, once somebody from here is on.
        var waiting = await JoinAsync(guest, path, "Teacher");
        Assert.Equal("early", Text(waiting, "state"));
        await JoinAsync(owner, path);
        Assert.Equal("in", Text(await WaitAsync(guest, path, waiting), "state"));

        var renamed = await OkAsync(owner.PatchAsJsonAsync($"/api/calendar/events/{Text(made, "id")}?zone=UTC", new { title = "Piano" }));
        Assert.Equal(video, Text(renamed, "video"));
        Assert.Equal("Piano", Text(await OkAsync(guest.GetAsync($"/api/call/at/{path[6..]}")), "title"));
        // Nobody can have a room answer at its address, and its guests with it.
        var leo = await app.AddUserAsync(owner, "leo");
        await OkAsync(leo.PostAsJsonAsync("/api/calls/rooms", new { name = path[6..] }));
        Assert.Equal("Piano", Text(await OkAsync(guest.GetAsync($"/api/call/at/{path[6..]}")), "title"));
        var on = await JoinAsync(owner, path);
        await OkAsync(owner.DeleteAsync($"/api/calendar/events/{Text(renamed, "id")}?zone=UTC"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(guest.GetAsync($"/api/call/at/{path[6..]}")));
        Assert.Empty((await OkAsync(owner.GetAsync($"/api/calls?day={today:yyyy-MM-dd}&zone=UTC"))).GetProperty("today").EnumerateArray());
        // A calendar can be without an event for a moment while it's read again. Not for a minute.
        Calls(app).Sweep();
        Assert.Equal("on", Text(await BeatAsync(owner, on), "state"));
        await MinutesAsync(app, 1.5, on);
        Assert.Equal("over", Text(await BeatAsync(owner, on), "state"));
    }

    [Fact]
    public async Task A_call_in_a_channel_is_said_there_and_is_for_whoever_is_in_it()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var trip = Text(await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { name = "trip", @private = true })), "id");
        var invited = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/invitations", new { lasts = "week" }));
        var token = Text(invited.GetProperty("invitation"), "url").Split('/')[^1];
        var guest = app.Anonymous();
        await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{token}", new { name = "Nana" }));
        var at = $"/api/chat/conversations/{trip}/call";
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(leo.PostAsJsonAsync($"{at}/join", new { })));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(app.Anonymous().PostAsJsonAsync($"{at}/join", new { })));
        Assert.Equal("#trip", Text(await OkAsync(guest.GetAsync(at)), "title"));

        // A guest can't start one, and is in as soon as somebody from here is.
        var waiting = await OkAsync(guest.PostAsJsonAsync($"{at}/join", new { }));
        Assert.Equal("early", Text(waiting, "state"));
        var cursor = (await OkAsync(owner.GetAsync("/api/chat"))).GetProperty("cursor").GetInt64();
        var host = await OkAsync(owner.PostAsJsonAsync($"{at}/join", new { }));
        var inside = await OkAsync(guest.PostAsJsonAsync($"{at}/wait", new { ticket = Text(waiting, "ticket") }));
        Assert.Equal("in", Text(inside, "state"));
        Assert.Equal(["owner", "Nana"], Names(await BeatAsync(guest, inside)));

        var said = Assert.Single((await OkAsync(guest.GetAsync($"/api/chat/conversations/{trip}/messages"))).GetProperty("messages").EnumerateArray(), message => message.GetProperty("call").GetBoolean());
        Assert.Equal("Started a call", Text(said, "body"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(owner.PatchAsJsonAsync($"/api/chat/messages/{said.GetProperty("id").GetInt64()}", new { body = "Not that" })));
        async Task<int> OnAsync() => (await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}"))).GetProperty("call").GetInt32();
        Assert.Equal(2, await OnAsync());
        Assert.True((await OkAsync(guest.GetAsync("/api/chat"))).GetProperty("calls").GetBoolean());
        for (var tries = 0; tries < 100 && !(await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean(); tries++) await Task.Delay(20);
        Assert.True((await OkAsync(owner.GetAsync($"/api/chat/changes?since={cursor}"))).GetProperty("list").GetBoolean());
        // Nobody who isn't in it is told of it.
        Assert.Single((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        Assert.Empty((await OkAsync(leo.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());

        // Out of the channel is off its call.
        var nana = Text(await OkAsync(guest.GetAsync("/api/chat/me")), "id");
        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}/people/{nana}"));
        Assert.Equal("removed", Text(await BeatAsync(guest, inside), "state"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(DoAsync(guest, "again", inside)));
        await SaidAsync($"remove {_server.Did.First().Split(' ')[1]} {Text(inside, "id")}");
        Assert.Equal(1, await OnAsync());

        // Reloading the page isn't a second call to anybody reading.
        await OkAsync(DoAsync(owner, "leave", host));
        Assert.Equal(0, await OnAsync());
        host = await OkAsync(owner.PostAsJsonAsync($"{at}/join", new { }));
        Assert.Single((await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}/messages"))).GetProperty("messages").EnumerateArray(), message => message.GetProperty("call").GetBoolean());
        await OkAsync(DoAsync(owner, "leave", host));
        _clock.Advance(TimeSpan.FromMinutes(3));
        await OkAsync(owner.PostAsJsonAsync($"{at}/join", new { }));
        Assert.Equal(2, (await OkAsync(owner.GetAsync($"/api/chat/conversations/{trip}/messages"))).GetProperty("messages").EnumerateArray().Count(message => message.GetProperty("call").GetBoolean()));
    }

    [Fact]
    public async Task A_call_goes_on_when_it_cant_be_said_in_its_channel()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var trip = Text(await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { name = "trip", @private = false })), "id");
        using (var connection = new Homebase.Core.Chat.ChatStore(Path.Combine(_root, "files")).Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER refuse_calls BEFORE INSERT ON messages WHEN NEW.call = 1 BEGIN SELECT RAISE(ABORT, 'not now'); END;";
            command.ExecuteNonQuery();
        }

        var host = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{trip}/call/join", new { }));
        Assert.Equal("in", Text(host, "state"));
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));
    }

    [Fact]
    public async Task A_guest_who_can_see_a_channel_by_its_tag_joins_it_before_its_calls()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var ids = new List<string>();
        foreach (var name in new[] { "plans", "packing" })
        {
            ids.Add(Text(await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { name, @private = false })), "id"));
            await OkAsync(owner.PatchAsJsonAsync($"/api/chat/conversations/{ids[^1]}", new { tags = new[] { "Lake" } }));
        }
        var invited = await OkAsync(owner.PostAsJsonAsync($"/api/chat/conversations/{ids[0]}/invitations", new { }));
        var guest = app.Anonymous();
        await OkAsync(guest.PostAsJsonAsync($"/api/chat/join/{Text(invited.GetProperty("invitation"), "url").Split('/')[^1]}", new { name = "Nana" }));
        var other = $"/api/chat/conversations/{ids[1]}";
        await OkAsync(owner.PostAsJsonAsync($"{other}/call/join", new { }));

        var seen = await OkAsync(guest.GetAsync(other));
        Assert.False(seen.GetProperty("joined").GetBoolean());
        Assert.Equal(0, seen.GetProperty("call").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(guest.PostAsJsonAsync($"{other}/call/join", new { })));
        await OkAsync(guest.PostAsync($"{other}/join", null));
        Assert.Equal(1, (await OkAsync(guest.GetAsync(other))).GetProperty("call").GetInt32());
        Assert.Equal("in", Text(await OkAsync(guest.PostAsJsonAsync($"{other}/call/join", new { })), "state"));
    }

    [Fact]
    public async Task Somebody_whose_account_is_turned_off_is_off_the_call()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var path = Text(await RoomAsync(owner), "path");
        await JoinAsync(owner, path);
        var theirs = await JoinAsync(leo, path);
        var id = Text((await OkAsync(owner.GetAsync("/api/users"))).EnumerateArray().Single(person => Text(person, "username") == "leo"), "id");
        await OkAsync(owner.DeleteAsync($"/api/users/{id}"));
        // The page's ticket is all it has now, and it's no good.
        Assert.Equal("removed", Text(await BeatAsync(app.Anonymous(), theirs), "state"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(DoAsync(app.Anonymous(), "again", theirs)));
    }

    /// <summary>What the video server knows the latest call by.</summary>
    private string Latest => _server.Did.Last(said => said.StartsWith("pass")).Split(' ')[1];

    /// <summary>Time going by, with whoever is given still saying they're there.</summary>
    private async Task MinutesAsync(TestHost app, double minutes, params JsonElement[] there)
    {
        for (var half = 0; half < minutes * 2; half++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            foreach (var each in there) await BeatAsync(app.Anonymous(), each);
            Calls(app).Sweep();
        }
    }

    [Fact]
    public async Task A_rooms_new_link_ends_its_call_and_a_new_name_doesnt()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var club = await OkAsync(owner.PostAsJsonAsync("/api/calls/rooms", new { name = "Book club" }));
        var at = $"/api/calls/rooms/{Text(club, "id")}";
        var host = await JoinAsync(owner, Text(club, "path"));
        var waiting = await JoinAsync(app.Anonymous(), Text(club, "path"), "Pat");
        await OkAsync(owner.PatchAsJsonAsync(at, new { name = "Reading" }));
        Assert.Equal("on", Text(await BeatAsync(owner, host), "state"));
        Assert.Equal("Reading", Text((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now")[0], "title"));

        // Whoever is at the door walks in once nobody there has to ask, and it's still the same call.
        club = await OkAsync(owner.PatchAsJsonAsync(at, new { ask = false }));
        Assert.Equal("on", Text(await BeatAsync(owner, host), "state"));
        Assert.Empty((await BeatAsync(owner, host)).GetProperty("knocking").EnumerateArray());
        Assert.Equal(Text(host, "key"), Text(await JoinAsync(app.Anonymous(), Text(club, "path"), "Lee"), "key"));

        await OkAsync(owner.PatchAsJsonAsync(at, new { newLink = true }));
        Assert.Equal("over", Text(await BeatAsync(owner, host), "state"));
        await SaidAsync($"end {Latest}");
    }

    [Fact]
    public async Task Somebody_whose_page_says_nothing_is_still_taken_off_once_theyre_not_to_be_there()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        var id = Text((await OkAsync(owner.GetAsync("/api/users"))).EnumerateArray().Single(person => Text(person, "username") == "leo"), "id");
        var trip = Text(await OkAsync(owner.PostAsJsonAsync("/api/chat/conversations", new { name = "trip", @private = true, people = new[] { id } })), "id");
        var at = $"/api/chat/conversations/{trip}/call";
        var host = await OkAsync(owner.PostAsJsonAsync($"{at}/join", new { }));
        var theirs = await OkAsync(leo.PostAsJsonAsync($"{at}/join", new { }));
        // Counted out, though the video server may have them still.
        await MinutesAsync(app, 1, host);
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));
        Assert.Single((await OkAsync(leo.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());

        await OkAsync(owner.DeleteAsync($"/api/chat/conversations/{trip}/people/{id}"));
        // Having been on it doesn't have it listed for somebody who's no longer in the channel.
        Assert.Empty((await OkAsync(leo.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        Calls(app).Sweep();
        await SaidAsync($"remove {Latest} {Text(theirs, "id")}");
        Assert.Equal("removed", Text(await BeatAsync(leo, theirs), "state"));
    }

    [Fact]
    public async Task Taking_somebody_off_is_tried_again_until_the_video_server_has()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        var host = await JoinAsync(owner, link);
        var guest = await JoinAsync(app.Anonymous(), link, "Pat");
        var asked = $"remove {Latest} {Text(guest, "id")}";
        _server.Deaf = true;
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(DoAsync(owner, "remove", host, Text(guest, "id"))));
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(DoAsync(owner, "remove", host, Text(guest, "id"))));
        _server.Deaf = false;
        await MinutesAsync(app, 0.5, host);
        await SaidAsync(asked);
        await Task.Delay(100);
        await MinutesAsync(app, 1, host);
        Assert.Single(_server.Did, asked);

        // So is ending one.
        _server.Deaf = true;
        await OkAsync(DoAsync(owner, "leave", host));
        await Task.Delay(100);
        _server.Deaf = false;
        await MinutesAsync(app, 0.5);
        await SaidAsync($"end {Latest}");
    }

    [Fact]
    public async Task Guests_nobody_is_heard_from_dont_keep_a_call_going()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        var host = await JoinAsync(owner, link);
        var guest = await JoinAsync(app.Anonymous(), link, "Pat");
        await OkAsync(DoAsync(owner, "leave", host));
        // Their page stops saying anything, which doesn't mean they've gone.
        await MinutesAsync(app, 1);
        await SaidAsync($"end {Latest}");
        Assert.Equal("over", Text(await BeatAsync(app.Anonymous(), guest), "state"));

        // With one of the household among them it could be this host that's out of touch, for as long as guests may be alone.
        link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        host = await JoinAsync(owner, link);
        guest = await JoinAsync(app.Anonymous(), link, "Pat");
        await MinutesAsync(app, 1);
        await MinutesAsync(app, 3, guest);
        var view = await BeatAsync(app.Anonymous(), guest);
        Assert.Equal("on", Text(view, "state"));
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("endsAt").ValueKind);
        Assert.Empty((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        // Coming in afresh is coming back to the same one.
        Assert.Equal(Text(host, "key"), Text(await JoinAsync(owner, link), "key"));
        Assert.Equal(["owner", "Pat"], Names(await BeatAsync(app.Anonymous(), guest)).Order(StringComparer.OrdinalIgnoreCase));
        await MinutesAsync(app, 1);
        await MinutesAsync(app, 6, guest);
        Assert.Equal("over", Text(await BeatAsync(app.Anonymous(), guest), "state"));
        await SaidAsync($"end {Latest}");
    }

    [Fact]
    public async Task After_a_restart_a_guests_ticket_alone_brings_nothing_back()
    {
        var (app, owner) = await HostAsync();
        var link = Text(await OkAsync(owner.PostAsJsonAsync("/api/calls", new { })), "path");
        var (host, guest) = (await JoinAsync(owner, link), await JoinAsync(app.Anonymous(), link, "Pat"));
        var room = await RoomAsync(owner);
        var inRoom = await JoinAsync(owner, Text(room, "path"));
        await app.DisposeAsync();

        await using var again = Host();
        owner = await again.SignInAsync("owner");
        Assert.Equal(["Pat"], Names(await BeatAsync(again.Anonymous(), guest)));
        Assert.Empty((await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("now").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(DoAsync(again.Anonymous(), "again", guest)));
        // One of the household does, and the guest is on it with them.
        Assert.Equal(["owner"], Names(await BeatAsync(owner, host)));
        Assert.Equal(["owner", "Pat"], Names(await BeatAsync(again.Anonymous(), guest)));
        Assert.Equal(Text(guest, "key"), Text(await OkAsync(DoAsync(again.Anonymous(), "again", guest)), "key"));

        // And not when the link that led there no longer does.
        await OkAsync(owner.PatchAsJsonAsync($"/api/calls/rooms/{Text(room, "id")}", new { newLink = true }));
        Assert.Equal("over", Text(await BeatAsync(owner, inRoom), "state"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(DoAsync(owner, "again", inRoom)));
    }

    [Fact]
    public async Task A_new_call_isnt_one_a_guest_still_has_a_ticket_to()
    {
        var (app, owner) = await HostAsync();
        var path = Text(await RoomAsync(owner), "path");
        var host = await JoinAsync(owner, path);
        var waiting = await JoinAsync(app.Anonymous(), path, "Pat");
        await OkAsync(DoAsync(owner, "answer", host, Text((await BeatAsync(owner, host)).GetProperty("knocking")[0], "id"), letIn: true));
        var guest = await WaitAsync(app.Anonymous(), path, waiting);
        await app.DisposeAsync();

        await using var again = Host();
        owner = await again.SignInAsync("owner");
        await BeatAsync(again.Anonymous(), guest);
        Assert.NotEqual(Text(guest, "key"), Text(await JoinAsync(owner, path), "key"));
        Assert.Equal("over", Text(await BeatAsync(again.Anonymous(), guest), "state"));
        Assert.Equal("asking", Text(await JoinAsync(again.Anonymous(), path, "Pat"), "state"));
    }

    [Fact]
    public async Task Whoever_stops_waiting_isnt_at_the_door_again_by_the_question_they_left_open()
    {
        var (app, owner) = await HostAsync(wait: TimeSpan.FromSeconds(20));
        await using var _ = app;
        var path = Text(await RoomAsync(owner), "path");
        var waiting = await JoinAsync(app.Anonymous(), path, "Pat");
        var hearing = WaitAsync(app.Anonymous(), path, waiting);
        await Task.Delay(200);
        await OkAsync(DoAsync(app.Anonymous(), "give-up", waiting));
        Assert.Equal("away", Text(await hearing.WaitAsync(TimeSpan.FromSeconds(5)), "state"));
        Assert.Empty((await RoomAsync(owner)).GetProperty("waiting").EnumerateArray());
    }

    [Fact]
    public async Task One_address_cant_fill_the_door()
    {
        var (app, owner) = await HostAsync();
        await using var _ = app;
        var path = Text(await RoomAsync(owner), "path");
        for (var more = 0; more < 6; more++) await JoinAsync(app.Anonymous(), path, $"Guest {more}");
        Assert.Equal((HttpStatusCode)429, await StatusAsync(app.Anonymous().PostAsJsonAsync($"/api/call/at/{path[6..]}/join", new { name = "Another" })));
    }

    // The two ways to a pass

    private sealed class Relay(Func<JsonElement, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Sent.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return answer(JsonSerializer.Deserialize<JsonElement>(Sent[^1]));
        }
    }

    private static HttpResponseMessage Json(object body, int status = 200) => new((HttpStatusCode)status) { Content = JsonContent.Create(body) };
    private const string Call = "0123456789abcdef0123456789abcdef", Someone = "0123456789abcdef";

    [Fact]
    public async Task The_relay_is_told_a_secret_of_this_hosts_and_ids_and_only_a_livekit_address_is_believed()
    {
        var answers = new Queue<HttpResponseMessage>([
            Json(new { url = "wss://uncloud.livekit.cloud", pass = "abc" }), Json(new { url = "wss://uncloud.livekit.cloud", pass = "abc" }),
            Json(new { url = "wss://elsewhere.example", pass = "abc" }), Json(new { why = "full" }, 409), Json(new { why = "busy" }, 409), Json(new { }, 502),
        ]);
        var relay = new Relay(_ => answers.Dequeue());
        var config = Directory.CreateDirectory(Path.Combine(_root, "alone")).FullName;
        CallRelay New() => new(new HttpClient(relay), new Uri("https://relay.test/api/calls"), new ControlDatabase(config), new SecretProtector(config));
        Assert.Equal("wss://uncloud.livekit.cloud", (await New().PassAsync(Call, Someone, default)).Url);
        await New().PassAsync(Call, Someone, default);
        // The same one after a restart, so calls going on can still be ended.
        Assert.Equal(relay.Sent[0], relay.Sent[1]);
        var sent = JsonSerializer.Deserialize<JsonElement>(relay.Sent[0]);
        Assert.Equal(["call", "do", "person", "secret"], sent.EnumerateObject().Select(each => each.Name).Order());
        Assert.Matches("^[A-Za-z0-9_-]{43}$", Text(sent, "secret"));

        async Task<LibraryException> RefusedAsync() => await Assert.ThrowsAsync<LibraryException>(() => New().PassAsync(Call, Someone, default));
        Assert.Equal("unavailable", (await RefusedAsync()).Code);
        Assert.Contains("full", (await RefusedAsync()).Message);
        Assert.Contains("already", (await RefusedAsync()).Message);
        Assert.Equal("unavailable", (await RefusedAsync()).Code);
    }

    [Fact]
    public async Task A_key_of_the_hosts_own_signs_passes_for_one_person_and_one_call()
    {
        var livekit = new Relay(_ => Json(new { }));
        var http = new HttpClient(livekit);
        Assert.Null(CallKey.From(http, null, "", " "));
        Assert.Throws<InvalidOperationException>(() => CallKey.From(http, "wss://x.livekit.cloud", "key", null));
        Assert.Throws<InvalidOperationException>(() => CallKey.From(http, "ws://x.example", "key", "secret"));
        var key = CallKey.From(http, "ws://127.0.0.1:7880", "key", "secret")!;
        Assert.Equal("http://127.0.0.1:7880 ws://127.0.0.1:7880", key.Sources);
        Assert.Equal("wss://x.livekit.cloud", (await CallKey.From(http, " https://x.livekit.cloud/ ", "key", "secret")!.PassAsync(Call, Someone, default)).Url);
        livekit.Requests.Clear();
        livekit.Sent.Clear();
        Assert.Throws<InvalidOperationException>(() => CallKey.From(http, "http://x.example", "key", "secret"));
        var pass = await key.PassAsync(Call, Someone, default);
        Assert.Equal("ws://127.0.0.1:7880", pass.Url);
        Assert.Equal("http://127.0.0.1:7880/twirp/livekit.RoomService/CreateRoom", livekit.Requests[0].RequestUri!.ToString());
        Assert.Equal(Call, Text(JsonSerializer.Deserialize<JsonElement>(livekit.Sent[0]), "name"));
        static JsonElement Claims(string token) => JsonSerializer.Deserialize<JsonElement>(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token.Split('.')[1])));
        var claims = Claims(pass.Pass);
        Assert.Equal(Someone, Text(claims, "sub"));
        Assert.Equal(Call, Text(claims.GetProperty("video"), "room"));
        Assert.False(claims.GetProperty("video").TryGetProperty("roomAdmin", out _));
        Assert.Equal(150, claims.GetProperty("exp").GetInt64() - claims.GetProperty("nbf").GetInt64());

        await key.RemoveAsync(Call, Someone, default);
        Assert.Equal("http://127.0.0.1:7880/twirp/livekit.RoomService/RemoveParticipant", livekit.Requests[1].RequestUri!.ToString());
        claims = Claims(livekit.Requests[1].Headers.Authorization!.Parameter!);
        Assert.True(claims.GetProperty("video").GetProperty("roomAdmin").GetBoolean());
        Assert.Equal(Call, Text(claims.GetProperty("video"), "room"));

        using var missingHttp = new HttpClient(new Relay(_ => Json(new { }, 404)));
        var missing = CallKey.From(missingHttp, "ws://127.0.0.1:7880", "key", "secret")!;
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => missing.PassAsync(Call, Someone, default))).Code);
        await missing.RemoveAsync(Call, Someone, default);
        await missing.EndAsync(Call, default);

        // A key that isn't theirs is said on the way in, not left for the browser to find out.
        var refused = CallKey.From(new HttpClient(new Relay(_ => Json(new { }, 401))), "ws://127.0.0.1:7880", "key", "wrong")!;
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => refused.PassAsync(Call, Someone, default))).Code);
    }
}
