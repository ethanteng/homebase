using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Homebase.Core.Calendar;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// The time of what's booked, blocked out on the person's other calendars (docs/calendar.md, Blocking out the time). As in
/// <see cref="BookingTests"/>, it's four in the morning in Los Angeles on Monday the first of March 2027.
/// </summary>
public sealed class BookingBlocksTests : IAsyncDisposable
{
    private const string Nine = "2027-03-01T17:00:00Z", Ten = "2027-03-01T18:00:00Z", Eleven = "2027-03-01T19:00:00Z";

    private readonly CalendarHousehold _home = new();
    private readonly TestGoogleCalendar _me, _studio;
    private readonly TestDavCalendar _family;

    public BookingBlocksTests()
    {
        _home.Clock.Advance(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);
        _me = _home.Google.Add(_home.Google.Address, "Me", primary: true);
        _studio = _home.Google.Add("studio@group.calendar.google.com", "Studio");
        _home.Google.Add("holidays@group.v.calendar.google.com", "Holidays", role: "reader");
        _home.Dav.Calendars["family"] = _family = new TestDavCalendar("Family");
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private async Task<HttpClient> OwnerAsync(TestHost host)
    {
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        await ConnectAsync(host, owner, _home.ICloud());
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        return owner;
    }

    /// <summary>A meeting type of an hour, on Mondays from nine until noon, that goes into Me and can't be booked over any calendar there is.</summary>
    private static async Task<JsonElement> TypeAsync(HttpClient owner, bool block = true, string? except = null)
    {
        var calendars = await CalendarsAsync(owner);
        return await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new
        {
            name = "Coffee", minutes = 60, zone = "America/Los_Angeles", notice = 0, hours = new[] { new { day = "monday", from = "09:00", to = "12:00" } },
            busy = calendars.Where(entry => entry.Key != except).Select(entry => entry.Value.GetProperty("id").GetInt64()),
            calendar = calendars["Me"].GetProperty("id").GetInt64(), block,
        }));
    }

    private static async Task<JsonElement> BookAsync(TestHost host, string start = Ten, string? request = null) =>
        await Ok(await host.Anonymous().PostAsJsonAsync("/api/book/sam/coffee", new { start, name = "Lee Park", email = "lee@example.com", request = request ?? Guid.NewGuid().ToString() }));

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;

    private static string? At(JsonObject json) =>
        DateTimeOffset.Parse((string)json["start"]!["dateTime"]!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject[] There(TestGoogleCalendar calendar)
    {
        lock (calendar) return [.. calendar.Events.Values.Select(each => each.Event).Where(json => (string?)json["status"] != "cancelled")];
    }

    private static Task Blocked(TestDavCalendar calendar, string start) => Until(
        () => calendar.Events.Values.ToArray() is [var only] && only.Body.Contains($"DTSTART:{start.Replace("-", "").Replace(":", "")}", StringComparison.Ordinal),
        () => $"Not blocked out: {string.Join('\n', calendar.Events.Values.Select(each => each.Body))}");

    private Task Blocked(TestGoogleCalendar calendar, string start) => Until(
        () => There(calendar) is [var only] && At(only) == start, () => $"Not blocked out: {string.Join('\n', There(calendar).Select(each => each.ToJsonString()))}");

    private static Task<string[]> MondayAsync(HttpClient owner) => ScheduleAsync(owner, "2027-03-01", "2027-03-02");

    private static async Task<string[]> UnblockedAsync(HttpClient owner)
    {
        var shown = Assert.Single((await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02&zone=America/Los_Angeles")).GetProperty("events").EnumerateArray());
        return [.. (await GetAsync(owner, $"events/{Text(shown, "id")}")).GetProperty("booked").GetProperty("unblocked").EnumerateArray().Select(name => name.GetString()!)];
    }

    /// <summary>Waits for nothing to be left to do for this person.</summary>
    private static async Task SettledAsync(TestHost host, HttpClient owner, Func<IReadOnlyList<StoredBlock>, bool> settled)
    {
        var store = new CalendarStore(await TestHost.UserRootAsync(owner));
        IReadOnlyList<StoredBlock> Blocks()
        {
            using var index = store.Open();
            return index.OpenBlocks();
        }
        await Until(() => settled(Blocks()), () => string.Join('\n', Blocks()));
    }

    [Fact]
    public async Task Whats_booked_is_blocked_out_on_the_calendars_it_cant_be_booked_over_and_shown_once()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        Assert.True((await TypeAsync(owner)).GetProperty("block").GetBoolean());
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);

        // What it's called, and nothing that's anybody else's business: nobody is asked to it, told of it or reminded twice.
        var google = Assert.Single(There(_studio));
        Assert.Equal(("Coffee – Lee Park", "private"), ((string?)google["summary"], (string?)google["visibility"]));
        Assert.False((bool)google["reminders"]!["useDefault"]!);
        Assert.Null(google["attendees"]);
        Assert.Null(google["description"]);
        var dav = Assert.Single(_family.Events.Values).Body;
        Assert.Contains("SUMMARY:Coffee – Lee Park", dav);
        Assert.Contains("CLASS:PRIVATE", dav);
        foreach (var not in new[] { "ATTENDEE", "ORGANIZER", "DESCRIPTION", "lee@example.com", "/book/manage/" }) Assert.DoesNotContain(not, dav);
        var meeting = Assert.Single(There(_me));
        Assert.Equal("lee@example.com", (string?)meeting["attendees"]![0]!["email"]);
        Assert.Equal([$"POST {meeting["id"]}"], _home.Google.Told);

        // In the schedule it's one meeting, before the calendars are looked at again and after.
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
        foreach (var account in (await GetAsync(owner, "accounts")).EnumerateArray()) await LookAsync(host, Text(account, "id"));
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
        var shown = (await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02&zone=America/Los_Angeles")).GetProperty("events")[0];
        Assert.Empty((await GetAsync(owner, $"events/{Text(shown, "id")}")).GetProperty("booked").GetProperty("unblocked").EnumerateArray());

        // With the calendar it's in not shown, the others say what the person is doing then.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{(await CalendarsAsync(owner))["Me"].GetProperty("id")}", new { shown = false }));
        Assert.Equal(2, (await MondayAsync(owner)).Length);
    }

    [Fact]
    public async Task Nothing_is_blocked_out_unless_its_asked_for()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var made = await TypeAsync(owner, block: false);
        Assert.False((await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Call" }))).GetProperty("block").GetBoolean());
        await BookAsync(host);
        // Turned on since, it's for what's booked from then on.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(made, "id")}", new { block = true }));
        await BookAsync(host, Eleven);
        await Blocked(_studio, Eleven);
        await Blocked(_family, Eleven);
    }

    [Fact]
    public async Task A_meeting_moved_or_cancelled_takes_its_blocks_with_it()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var link = $"/api/book/manage/{Text(await BookAsync(host), "manage")}";
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);

        // Its own time is still its to keep, though three calendars have something on then.
        var times = (await Ok(await booker.GetAsync($"{link}/times?from=2027-03-01&to=2027-03-02&zone=America/Los_Angeles"))).GetProperty("times");
        Assert.Equal([Nine, Ten, Eleven], times.EnumerateArray().Select(time => time.GetString()!));
        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await Blocked(_studio, Nine);
        await Blocked(_family, Nine);
        Assert.Equal([$"{Nine} Coffee – Lee Park"], await MondayAsync(owner));

        await Ok(await booker.PostAsJsonAsync($"{link}/cancel", new { }));
        await Until(() => There(_studio).Length == 0 && _family.Events.Count == 0, () => "Still blocked out");
        Assert.Empty(await MondayAsync(owner));
        await SettledAsync(host, owner, blocks => blocks.Count == 0);
        // The booker heard of each once, from the meeting itself.
        Assert.Equal(3, _home.Google.Told.Count);
    }

    [Fact]
    public async Task What_the_person_does_to_the_meeting_in_their_own_calendar_the_blocks_follow()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        var account = Text((await GetAsync(owner, "accounts")).EnumerateArray().First(each => Text(each, "provider") == "google"), "id");
        async Task ChangeAsync(Action<JsonObject> change)
        {
            var json = There(_me).Single().DeepClone().AsObject();
            change(json);
            json["etag"] = $"\"changed-{Guid.NewGuid():N}\"";
            _me.Put(json);
            _home.Clock.Advance(TimeSpan.FromMinutes(6));
            await LookAsync(host, account);
        }

        await ChangeAsync(json =>
        {
            json["start"]!["dateTime"] = Eleven;
            json["end"]!["dateTime"] = "2027-03-01T20:00:00Z";
        });
        await Blocked(_studio, Eleven);
        await Blocked(_family, Eleven);
        await ChangeAsync(json => json["status"] = "cancelled");
        await Until(() => There(_studio).Length == 0 && _family.Events.Count == 0, () => "Still blocked out");
    }

    [Fact]
    public async Task A_move_to_another_calendar_keeps_its_blocks_when_the_destination_is_late_to_sync()
    {
        var side = _home.Google.Add("side@group.calendar.google.com", "Side");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, except: "Side");
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));

        var moved = Assert.Single(There(_me)).DeepClone().AsObject();
        moved["start"]!["dateTime"] = Eleven;
        moved["end"]!["dateTime"] = "2027-03-01T20:00:00Z";
        moved["etag"] = "\"moved\"";
        _me.Delete(moved["id"]!.GetValue<string>());
        side.Put(moved);
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        var reads = 0;
        _home.Google.Instead = request =>
            request.Method == "GET" && request.Path.EndsWith("/events", StringComparison.Ordinal)
                && request.Path.Contains("side", StringComparison.Ordinal) && Interlocked.Increment(ref reads) == 1
                ? TestGoogle.Error(HttpStatusCode.NotFound, "notFound", "The destination could not be read.") : null;
        var account = Text((await GetAsync(owner, "accounts")).EnumerateArray().First(each => Text(each, "provider") == "google"), "id");
        await LookAsync(host, account);

        await Blocked(_studio, Eleven);
        await Blocked(_family, Eleven);
        Assert.True(reads >= 2);
    }

    [Fact]
    public async Task A_second_move_during_block_updates_has_its_own_cancellation_check()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var side = _home.Google.Add("side@group.calendar.google.com", "Side");
        var spare = _home.Google.Add("spare@group.calendar.google.com", "Spare");
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        var account = await AccountAsync(owner, "google");

        void Move(TestGoogleCalendar from, TestGoogleCalendar to, string start, string end)
        {
            var meeting = Assert.Single(There(from)).DeepClone().AsObject();
            meeting["etag"] = $"\"moved-{Guid.NewGuid():N}\"";
            meeting["start"]!["dateTime"] = start;
            meeting["end"]!["dateTime"] = end;
            lock (_home.Google)
            {
                from.Delete((string)meeting["id"]!);
                to.Put(meeting);
            }
        }

        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rechecked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sideReads = 0;
        var spareReads = 0;
        var movingAgain = false;
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Method is "PUT" or "PATCH" && writing.TrySetResult()) await finishWrite.Task.WaitAsync(stop);
            if (request.Method == "DELETE") rechecked.TrySetResult(false);
            if (request.Method != "GET" || !request.Path.EndsWith("/events", StringComparison.Ordinal)) return null;
            if (request.Path.Contains("side", StringComparison.Ordinal) && Interlocked.Increment(ref sideReads) == 1)
                return TestGoogle.Error(HttpStatusCode.NotFound, "notFound", "The destination could not be read yet.");
            if (Volatile.Read(ref movingAgain) && request.Path.Contains("spare", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref spareReads) == 1)
                    return TestGoogle.Error(HttpStatusCode.NotFound, "notFound", "The second destination could not be read yet.");
                rechecked.TrySetResult(true);
                await finishRead.Task.WaitAsync(stop);
            }
            return null;
        };
        try
        {
            Move(_me, side, Eleven, "2027-03-01T20:00:00Z");
            _home.Clock.Advance(TimeSpan.FromMinutes(6));
            await LookAsync(host, account);
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Volatile.Write(ref movingAgain, true);
            Move(side, spare, Nine, Ten);
            await LookAsync(host, account);
            finishWrite.SetResult();
            Assert.True(await rechecked.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            finishWrite.TrySetResult();
            finishRead.TrySetResult();
        }
        await Blocked(_studio, Nine);
        await Blocked(_family, Nine);
    }

    [Fact]
    public async Task While_one_of_the_accounts_calendars_cant_be_read_its_not_asked_over_and_over_whether_a_meeting_has_gone()
    {
        var side = _home.Google.Add("side@group.calendar.google.com", "Side");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, except: "Side");
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        var broken = true;
        _home.Google.Instead = request => Volatile.Read(ref broken) && request.Method == "GET" && request.Path.EndsWith("/events", StringComparison.Ordinal)
            && request.Path.Contains("side", StringComparison.Ordinal) ? TestGoogle.Error(HttpStatusCode.NotFound, "notFound", "Not now") : null;
        _me.Delete((string)There(_me).Single()["id"]!);
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        var account = await AccountAsync(owner, "google");
        await LookAsync(host, account);
        await Task.Delay(500);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var before = engine.Status(account)!.Passes;
        await Task.Delay(1500);
        Assert.InRange(engine.Status(account)!.Passes - before, 0, 2);
        // It may be in the one that can't be read, so its blocks stay until that can be.
        Assert.Single(There(_studio));

        Volatile.Write(ref broken, false);
        await LookAsync(host, account);
        await Until(() => There(_studio).Length == 0 && _family.Events.Count == 0, () => "Still blocked out");
    }

    [Fact]
    public async Task A_calendar_that_cant_be_written_to_doesnt_stop_the_booking_and_is_tried_again()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await SettledAsync(host, owner, blocks => blocks.Any(block => block.Failed));
        Assert.Equal(["Family"], await UnblockedAsync(owner));
        Assert.Empty(_family.Events);

        _home.Dav.Instead = null;
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.All(block => block is { State: StoredBlock.Kept, Failed: false }));
        Assert.Empty(await UnblockedAsync(owner));
    }

    [Fact]
    public async Task A_failed_move_is_visible_after_the_blocking_calendar_reconnects()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var link = $"/api/book/manage/{Text(await BookAsync(host), "manage")}";
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));

        var old = (await CalendarsAsync(owner))["Family"];
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{Text(old, "account")}"));
        await ConnectAsync(host, owner, _home.ICloud());
        Assert.NotEqual(old.GetProperty("id").GetInt64(), (await CalendarsAsync(owner))["Family"].GetProperty("id").GetInt64());

        _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await Blocked(_studio, Nine);
        await SettledAsync(host, owner, blocks => blocks.Any(block => block.Failed));
        Assert.Equal(["Family"], await UnblockedAsync(owner));
    }

    [Fact]
    public async Task A_move_warns_about_a_disconnected_blocking_calendar_until_it_catches_up()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var link = $"/api/book/manage/{Text(await BookAsync(host), "manage")}";
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));

        var family = (await CalendarsAsync(owner))["Family"];
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{Text(family, "account")}"));
        Assert.Empty(await UnblockedAsync(owner));

        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await Blocked(_studio, Nine);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Any(block => block.Calendar == family.GetProperty("id").GetInt64() && block.Failed));
        Assert.Equal(["Family"], await UnblockedAsync(owner));

        await ConnectAsync(host, owner, _home.ICloud());
        await Blocked(_family, Nine);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block is { State: StoredBlock.Kept, Failed: false }));
        Assert.Empty(await UnblockedAsync(owner));
    }

    [Fact]
    public void An_existing_calendar_database_keeps_names_for_later_disconnection()
    {
        var store = new CalendarStore(_home.Files);
        using (var index = store.Open())
        {
            index.SetCalendars("account", [new FoundCalendar("family", "Family", null, Owned: true, Writable: true)]);
            index.WantBlock("booking", Assert.Single(index.Calendars("account")));
        }
        using var direct = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(store.Root, CalendarStore.DatabaseName), Pooling = false,
        }.ToString());
        direct.Open();
        using var command = direct.CreateCommand();
        command.CommandText = """
            ALTER TABLE blocks DROP COLUMN calendar_name;
            DROP INDEX ix_events_uid;
            ALTER TABLE events DROP COLUMN uid; ALTER TABLE events DROP COLUMN noted; ALTER TABLE events DROP COLUMN noted_at; ALTER TABLE calendars DROP COLUMN whose;
            PRAGMA user_version = 3
            """;
        command.ExecuteNonQuery();

        using var upgraded = store.Open();
        var block = Assert.Single(upgraded.OpenBlocks());
        // The upgrade has filled the name independently of the name saved during normal disconnect cleanup.
        command.CommandText = "DELETE FROM calendars";
        command.ExecuteNonQuery();
        upgraded.FailBlock(block.Id);
        Assert.Equal(["Family"], upgraded.Unblocked("booking"));
    }

    [Fact]
    public async Task A_block_that_couldnt_go_with_its_meeting_is_right_again_once_the_meeting_comes_back()
    {
        await using var host = _home.Host(blocksEvery: TimeSpan.FromMilliseconds(50));
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var link = $"/api/book/manage/{Text(await BookAsync(host), "manage")}";
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        _home.Dav.Instead = request => request.Method is "PUT" or "DELETE" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await SettledAsync(host, owner, blocks => blocks.Count(block => block.Failed) == 1);
        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Ten }));
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block is { State: StoredBlock.Kept, Failed: false }));
        await Blocked(_family, Ten);

        // One that can't be taken away is tried until the meeting would have been, and then left.
        await Ok(await booker.PostAsJsonAsync($"{link}/cancel", new { }));
        await SettledAsync(host, owner, blocks => blocks is [{ Failed: true }]);
        _home.Clock.Advance(TimeSpan.FromHours(12));
        await SettledAsync(host, owner, blocks => blocks.Count == 0);
        Assert.Single(_family.Events);
    }

    [Fact]
    public async Task A_failed_move_is_retried_after_the_meeting_ends_if_the_block_still_takes_up_future_time()
    {
        await using var host = _home.Host(blocksEvery: TimeSpan.FromMilliseconds(50));
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var link = $"/api/book/manage/{Text(await BookAsync(host, Eleven), "manage")}";
        await Blocked(_family, Eleven);

        _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await Ok(await booker.PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await SettledAsync(host, owner, blocks => blocks.Any(block => block.Failed));

        // The meeting has ended, but the old block doesn't even start for another half hour.
        _home.Clock.Advance(TimeSpan.FromHours(6.5));
        _home.Dav.Instead = null;
        await Blocked(_family, Nine);
        await SettledAsync(host, owner, blocks => blocks.Count == 0);
    }

    [Fact]
    public async Task One_thats_made_though_its_answer_is_lost_isnt_made_twice()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var lost = false;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (lost || request.Method != "POST" || !request.Path.Contains("studio", StringComparison.Ordinal)) return Task.FromResult<HttpResponseMessage?>(null);
            lost = true;
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("The connection was reset");
        };
        await BookAsync(host);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block is { State: StoredBlock.Kept, Failed: false }));
        Assert.True(lost);
        await Blocked(_studio, Ten);
    }

    [Fact]
    public async Task A_block_the_person_deletes_or_makes_something_else_of_is_theirs()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var link = $"/api/book/manage/{Text(await BookAsync(host), "manage")}";
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        _family.Delete(_family.Events.Keys.Single());
        var series = There(_studio).Single().DeepClone().AsObject();
        series["recurrence"] = new JsonArray("RRULE:FREQ=WEEKLY");
        series["etag"] = "\"theirs\"";
        _studio.Put(series);

        await Ok(await host.Anonymous().PostAsJsonAsync($"{link}/move", new { start = Nine }));
        await SettledAsync(host, owner, blocks => blocks.Count == 0);
        Assert.Empty(_family.Events);
        Assert.Equal(Ten, At(Assert.Single(There(_studio))));
    }

    private static async Task<string> AccountAsync(HttpClient owner, string provider) =>
        Text((await GetAsync(owner, "accounts")).EnumerateArray().First(each => Text(each, "provider") == provider), "id");

    /// <summary>Moves the meeting from one of the person's calendars to another, as they would in Google's own app, and has that seen.</summary>
    private async Task MoveAsync(TestHost host, HttpClient owner, TestGoogleCalendar from, TestGoogleCalendar to)
    {
        var json = There(from).Single(each => each["attendees"] is not null).DeepClone().AsObject();
        lock (_home.Google)
        {
            from.Delete((string)json["id"]!);
            json["etag"] = $"\"moved-{Guid.NewGuid():N}\"";
            to.Put(json);
        }
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        await LookAsync(host, await AccountAsync(owner, "google"));
    }

    [Fact]
    public async Task Connected_again_the_meeting_is_still_shown_once()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{await AccountAsync(owner, "google")}"));
        // With the meeting's own calendar gone from here, the one left says what the person is doing then.
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
        await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_meeting_moved_into_a_calendar_it_was_blocked_out_on_and_back_is_blocked_out_there_again(bool losesDeleteAnswer)
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));

        var lost = 0;
        if (losesDeleteAnswer)
        {
            var block = (string)Assert.Single(There(_studio))["id"]!;
            _home.Internet.InsteadAsync = (request, _) =>
            {
                if (request.Method != "DELETE" || !request.Path.EndsWith($"/events/{block}", StringComparison.Ordinal)
                    || Interlocked.Exchange(ref lost, 1) != 0) return Task.FromResult<HttpResponseMessage?>(null);
                lock (_home.Google)
                {
                    using var removed = _home.Google.Answer(request);
                    Assert.True(removed.IsSuccessStatusCode);
                }
                throw new HttpRequestException("The connection was reset");
            };
        }
        // There, it takes up the time itself.
        await MoveAsync(host, owner, _me, _studio);
        await Until(() => There(_studio) is [{ } only] && only["attendees"] is not null, () => "Blocked out beside itself");
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.Any(block => block.State == StoredBlock.Wanted));
        Assert.Equal(losesDeleteAnswer, Volatile.Read(ref lost) == 1);
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
        // In a calendar that isn't shown now, it's the other that says so.
        var studio = $"/api/calendar/calendars/{(await CalendarsAsync(owner))["Studio"].GetProperty("id")}";
        await Ok(await owner.PatchAsJsonAsync(studio, new { shown = false }));
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
        await Ok(await owner.PatchAsJsonAsync(studio, new { shown = true }));

        await MoveAsync(host, owner, _studio, _me);
        await Until(() => There(_studio) is [{ } only] && only["attendees"] is null, () => "Not blocked out again");
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        Assert.Single(_family.Events);
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
    }

    [Fact]
    public async Task A_calendar_the_meeting_is_in_is_never_one_it_couldnt_be_blocked_out_on()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        var refused = 0;
        _home.Google.Instead = request =>
        {
            if (request.Method != "DELETE") return null;
            Interlocked.Increment(ref refused);
            return TestGoogle.Error(HttpStatusCode.ServiceUnavailable, "backendError", "Try later");
        };
        await MoveAsync(host, owner, _me, _studio);
        await Until(() => Volatile.Read(ref refused) > 1, () => "Not tried again");
        Assert.Empty(await UnblockedAsync(owner));

        _home.Google.Instead = null;
        await Until(() => There(_studio) is [{ } only] && only["attendees"] is not null, () => "Blocked out beside itself");
        Assert.Empty(await UnblockedAsync(owner));
    }

    [Fact]
    public async Task Whoever_has_the_meeting_open_hears_when_a_block_fails_and_when_its_made()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var me = (await CalendarsAsync(owner))["Me"].GetProperty("id").GetInt64();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refuses = true;
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Method != "PUT") return null;
            asked.TrySetResult();
            await answer.Task.WaitAsync(stop);
            return Volatile.Read(ref refuses) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        };
        // Which of the two is blocked out first is nobody's to say.
        await BookAsync(host);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Everything the booking itself changed is from before this.
        async Task<JsonElement> ChangedAsync(long since) => await GetAsync(owner, $"changes?since={since}&wait=10");
        var cursor = (await GetAsync(owner, "changes")).GetProperty("cursor").GetInt64();
        answer.SetResult();
        await SettledAsync(host, owner, blocks => blocks.Any(block => block.Failed) && blocks.Any(block => block.State == StoredBlock.Kept));
        Assert.Contains(me, (await ChangedAsync(cursor)).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
        // Failing again says nothing new.
        cursor = (await GetAsync(owner, "changes")).GetProperty("cursor").GetInt64();
        await Task.Delay(600);
        Assert.Equal(cursor, (await GetAsync(owner, "changes")).GetProperty("cursor").GetInt64());

        Volatile.Write(ref refuses, false);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.All(block => block is { State: StoredBlock.Kept, Failed: false }));
        Assert.Contains(me, (await ChangedAsync(cursor)).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
    }

    [Fact]
    public async Task A_calendar_two_accounts_have_is_blocked_out_once()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        _home.Google.Address = "other@gmail.com";
        await _home.ConnectGoogleAsync(host, owner);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        var all = (await GetAsync(owner, "calendars")).EnumerateArray().Where(account => Text(account, "provider") == "google")
            .SelectMany(account => account.GetProperty("calendars").EnumerateArray()).ToArray();
        Assert.Equal(2, all.Count(calendar => Text(calendar, "name") == "Me"));
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new
        {
            name = "Coffee", minutes = 60, zone = "America/Los_Angeles", notice = 0, hours = new[] { new { day = "monday", from = "09:00", to = "12:00" } },
            busy = all.Select(calendar => calendar.GetProperty("id").GetInt64()), calendar = all.First(calendar => Text(calendar, "name") == "Me").GetProperty("id").GetInt64(), block = true,
        }));
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await SettledAsync(host, owner, blocks => blocks is [{ State: StoredBlock.Kept }]);
        // Nor is the one it went into blocked out by way of the other account.
        Assert.Single(There(_me));
    }

    [Fact]
    public async Task Whats_left_to_block_out_is_once_the_host_starts_again()
    {
        await using (var host = _home.Host())
        {
            var owner = await OwnerAsync(host);
            await TypeAsync(owner);
            _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
            await BookAsync(host);
            await Blocked(_studio, Ten);
            await SettledAsync(host, owner, blocks => blocks.Any(block => block.Failed));
        }
        _home.Dav.Instead = null;
        Assert.Empty(_family.Events);
        await using var restarted = _home.Host();
        using var client = restarted.Anonymous();
        await Blocked(_family, Ten);
    }

    [Fact]
    public async Task Nothing_is_written_for_somebody_turned_off_until_theyre_on_again()
    {
        await using var host = _home.Host(blocksEvery: TimeSpan.FromMilliseconds(50));
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        await SettledAsync(host, owner, blocks => blocks.Count == 2 && blocks.All(block => block.State == StoredBlock.Kept));
        await TestHost.TurnCalendarAsync(owner, "owner", on: false);
        // Cancelled by the person in their own calendar, which nobody here is looking at now.
        var gone = There(_me).Single().DeepClone().AsObject();
        gone["status"] = "cancelled";
        _me.Put(gone);
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        await Task.Delay(300);
        Assert.Single(There(_studio));
        Assert.Single(_family.Events);

        await TestHost.TurnCalendarAsync(owner, "owner", on: true);
        await Until(() => There(_studio).Length == 0 && _family.Events.Count == 0, () => "Still blocked out");
    }

    [Fact]
    public async Task Once_the_meeting_has_been_its_blocks_stay_and_are_still_left_out_of_the_schedule()
    {
        await using var host = _home.Host(blocksEvery: TimeSpan.FromMilliseconds(50));
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        await BookAsync(host);
        await Blocked(_studio, Ten);
        await Blocked(_family, Ten);
        _home.Clock.Advance(TimeSpan.FromHours(12));
        await SettledAsync(host, owner, blocks => blocks.Count == 0);
        Assert.Single(There(_studio));
        Assert.Single(_family.Events);
        Assert.Equal([$"{Ten} Coffee – Lee Park"], await MondayAsync(owner));
    }
}
