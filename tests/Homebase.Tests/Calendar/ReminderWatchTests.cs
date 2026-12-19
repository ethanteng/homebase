using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Reminders;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Waking phones that remind people themselves (docs/calendar.md, Reminders): when something still to come has changed, with
/// nothing said of what, and not otherwise, since Apple lets few through. And the number on the app's icon.
/// </summary>
public sealed class ReminderWatchTests : IAsyncDisposable
{
    private static readonly string Phone = new('a', 64);

    private readonly CalendarHousehold _home = new();
    private readonly Relay _relay = new();
    private static string Tomorrow => DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd");

    public ReminderWatchTests() => _home.Google.Add(_home.Google.Address, "Me", primary: true);

    public async ValueTask DisposeAsync()
    {
        await _home.DisposeAsync();
        _relay.Dispose();
    }

    private sealed class Relay : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _told = [];
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (_lock) _told.Add(body);
            return new HttpResponseMessage(Answer) { Content = new StringContent("{}") };
        }

        /// <summary>The kinds it's been sent since this was last asked, once what was sent has had time to arrive.</summary>
        public async Task<string[]> ToldAsync(int expected)
        {
            for (var waited = 0; waited < 100; waited++)
            {
                lock (_lock) if (_told.Count >= expected) break;
                await Task.Delay(50);
            }
            await Task.Delay(300);
            lock (_lock)
            {
                var told = _told.Select(body => JsonDocument.Parse(body).RootElement)
                    .Select(body => string.Join(' ', body.EnumerateObject().Where(each => each.Name != "sandbox").Select(each => each.Value.ToString()).Order())).ToArray();
                _told.Clear();
                return told;
            }
        }
    }

    /// <param name="settle">How long after a change it's looked at: never, for a test that does the looking itself.</param>
    private TestHost Host(TimeProvider? clock = null, TimeSpan settle = default) => _home.Host(push: _relay, reminders: new ReminderOptions
    {
        Settle = settle, PushGap = TimeSpan.Zero, Every = Timeout.InfiniteTimeSpan, Clock = clock ?? TimeProvider.System
    });

    private static readonly string[] Woken = [$"{Phone} reminders"];

    private static Task<JsonElement> AddEventAsync(HttpClient client, string title, string time, int[]? reminders = null) => Task.Run(async () =>
        await Ok(await client.PostAsJsonAsync("/api/calendar/events?zone=UTC", new
        {
            title, allDay = false, start = $"{Tomorrow}T{time}", end = $"{Tomorrow}T23:30", zone = "UTC", reminders
        })));

    private static async Task<JsonElement> AddTodoAsync(HttpClient client, string text, string? day = null, string? time = null) =>
        await Ok(await client.PostAsJsonAsync("/api/notes/todos", new { text, day, time }));

    [Fact]
    public async Task A_phone_is_woken_when_an_event_to_remind_of_is_made_moved_or_deleted_and_not_for_anything_else()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));

        var dentist = (await AddEventAsync(owner, "Dentist", "09:00")).GetProperty("id").GetString()!;
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        await AddEventAsync(owner, "Lunch", "12:00", reminders: []);
        Assert.Empty(await _relay.ToldAsync(0));

        // Moved, as whoever has only the old time on their phone would miss it; and its notes, which no reminder says.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/events/{dentist}?zone=UTC", new { allDay = false, start = $"{Tomorrow}T08:00", end = $"{Tomorrow}T23:00", zone = "UTC" }));
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/events/{dentist}?zone=UTC", new { notes = "Bring the X-rays" }));
        Assert.Empty(await _relay.ToldAsync(0));
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{dentist}?zone=UTC"));
        Assert.Equal(Woken, await _relay.ToldAsync(1));

        // Turned off there, it's left alone.
        await Ok(await owner.DeleteAsync("/api/reminders/device"));
        await AddEventAsync(owner, "Flight", "14:00");
        Assert.Empty(await _relay.ToldAsync(0));
        Assert.Contains("push address", await ProblemAsync(await owner.PutAsJsonAsync("/api/reminders/device", new { token = "not one" }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task An_all_day_event_counts_until_its_morning_has_come_everywhere()
    {
        // Noon in UTC, when it's seven in the morning in New York.
        var clock = new TestClock();
        clock.Advance(DateTimeOffset.UtcNow.Date.AddDays(1).AddHours(12) - clock.GetUtcNow().UtcDateTime);
        _home.Clock.Advance(clock.GetUtcNow() - _home.Clock.GetUtcNow());
        await using var host = Host(clock);
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        var (today, next) = (clock.GetUtcNow().ToString("yyyy-MM-dd"), clock.GetUtcNow().AddDays(1).ToString("yyyy-MM-dd"));
        var holiday = (await Ok(await owner.PostAsJsonAsync("/api/calendar/events?zone=America/New_York",
            new { title = "Holiday", allDay = true, start = today, end = next, reminders = new[] { -540 } }))).GetProperty("id").GetString()!;
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{holiday}?zone=America/New_York"));
        Assert.Equal(Woken, await _relay.ToldAsync(1));
    }

    [Fact]
    public async Task A_phone_is_woken_for_a_to_do_with_a_time_even_where_calendar_is_off()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member");
        await Ok(await member.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));

        await AddTodoAsync(member, "Buy stamps", Tomorrow);
        Assert.Empty(await _relay.ToldAsync(0));
        var plumber = (await AddTodoAsync(member, "Call the plumber", Tomorrow, "15:00")).GetProperty("id").GetString()!;
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        // Nobody else's are theirs.
        await AddTodoAsync(owner, "Feed the cat", Tomorrow, "08:00");
        Assert.Empty(await _relay.ToldAsync(0));
        await Ok(await member.PatchAsJsonAsync($"/api/notes/todos/{plumber}", new { done = true }));
        Assert.Equal(Woken, await _relay.ToldAsync(1));
    }

    [Fact]
    public async Task A_to_do_seen_in_an_earlier_time_zone_wakes_a_phone_that_still_has_it_scheduled()
    {
        var clock = new TestClock();
        var now = DateTimeOffset.UtcNow.Date.AddDays(1).AddHours(14);
        clock.Advance(now - clock.GetUtcNow().UtcDateTime);
        await using var host = Host(clock);
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        var day = now.ToString("yyyy-MM-dd");
        var todo = (await AddTodoAsync(owner, "Call the plumber", day, "09:00")).GetProperty("id").GetString()!;
        Assert.Equal(Woken, await _relay.ToldAsync(1));

        // That time has arrived in New York, but a phone further west still has a notification to deliver.
        await Ok(await owner.PostAsJsonAsync("/api/notes/reminders/seen", new { id = todo, day, time = "09:00" }));
        Assert.Equal(Woken, await _relay.ToldAsync(1));
    }

    [Fact]
    public async Task Whoever_puts_a_to_do_in_a_shared_list_its_owners_phone_is_woken()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member");
        await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        var house = (await Ok(await owner.PostAsJsonAsync("/api/notes/lists", new { name = "House" }))).GetProperty("path").GetString()!;
        var other = (await Ok(await member.GetAsync("/api/session"))).GetProperty("user").GetProperty("id").GetString()!;
        await Ok(await owner.PutAsJsonAsync($"/api/notes/people?path={Uri.EscapeDataString(house)}", new { person = other, access = "edit" }));
        Assert.Empty(await _relay.ToldAsync(0));

        var shared = (await Ok(await member.GetAsync("/api/notes/todos?people=true"))).GetProperty("lists").EnumerateArray()
            .Single(list => list.GetProperty("name").GetString() == "House").GetProperty("path").GetString()!;
        await Ok(await member.PostAsJsonAsync("/api/notes/todos", new { text = "Let the plumber in", day = Tomorrow, time = "09:00", list = shared }));
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        // It's the owner's to be reminded of, and nobody else's.
        async Task<int> DueAsync(HttpClient client) => (await Ok(await client.GetAsync("/api/notes/reminders?zone=UTC&days=3"))).GetProperty("reminders").GetArrayLength();
        Assert.Equal((1, 0), (await DueAsync(owner), await DueAsync(member)));
    }

    [Fact]
    public async Task One_that_was_not_reached_is_woken_at_the_next_look_and_one_with_something_coming_once_a_day()
    {
        var clock = new TestClock();
        clock.Advance(DateTimeOffset.UtcNow - clock.GetUtcNow());
        // Every look is the test's own. Turning reminders on has one made as well, and that one, coming after the to-do was
        // written, would be the next look for a phone the to-do's own hadn't reached.
        await using var host = Host(clock, settle: Timeout.InfiniteTimeSpan);
        var watch = host.Services.GetRequiredService<ReminderWatch>();
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        var me = (await Ok(await owner.GetAsync("/api/session"))).GetProperty("user").GetProperty("id").GetString()!;

        _relay.Answer = HttpStatusCode.BadGateway;
        await AddTodoAsync(owner, "Renew the passport", DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd"), "15:00");
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        _relay.Answer = HttpStatusCode.OK;
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        await watch.LookAsync(me);
        Assert.Empty(await _relay.ToldAsync(0));

        // Nor is it let go of when what it wasn't told is that there's nothing left to come.
        var passport = (await Ok(await owner.GetAsync("/api/notes/todos"))).GetProperty("todos")[0].GetProperty("id").GetString()!;
        _relay.Answer = HttpStatusCode.BadGateway;
        await Ok(await owner.DeleteAsync($"/api/notes/todos/{passport}"));
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        _relay.Answer = HttpStatusCode.OK;
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        await AddTodoAsync(owner, "Renew the passport", DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd"), "15:00");
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        // One at the end of time is no trouble to anybody's.
        await AddTodoAsync(owner, "Retire", "9999-12-31", "23:00");
        await watch.LookAsync(me);
        Assert.Empty(await _relay.ToldAsync(0));

        // Nothing has changed, and whoever hasn't opened the app since still has it coming.
        clock.Advance(TimeSpan.FromHours(25));
        await watch.LookAsync(me);
        Assert.Equal(Woken, await _relay.ToldAsync(1));
        // Once it has gone by, there's nothing to wake it for.
        clock.Advance(TimeSpan.FromDays(6));
        await watch.LookAsync(me);
        Assert.Empty(await _relay.ToldAsync(0));
    }

    [Fact]
    public async Task A_phone_with_a_failed_cancellation_is_woken_when_the_host_starts_again()
    {
        await using (var host = Host())
        {
            var owner = await _home.OwnerAsync(host);
            await Ok(await owner.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
            var todo = (await AddTodoAsync(owner, "Call the plumber", Tomorrow, "15:00")).GetProperty("id").GetString()!;
            Assert.Equal(Woken, await _relay.ToldAsync(1));
            _relay.Answer = HttpStatusCode.BadGateway;
            await Ok(await owner.DeleteAsync($"/api/notes/todos/{todo}"));
            Assert.Equal(Woken, await _relay.ToldAsync(1));
        }

        _relay.Answer = HttpStatusCode.OK;
        await using var again = Host();
        _ = again.Services;
        Assert.Equal(Woken, await _relay.ToldAsync(1));
    }

    private static async Task<string> BadgeAsync(HttpClient client)
    {
        var badge = await Ok(await client.GetAsync("/api/badge"));
        return $"{badge.GetProperty("count")}: {badge.GetProperty("mail")} {badge.GetProperty("chat")} {badge.GetProperty("calendar")}";
    }

    [Fact]
    public async Task The_number_on_the_icon_is_of_what_came_since_each_was_looked_at_and_that_the_phone_is_told_of()
    {
        _home.Clock.Advance(DateTimeOffset.UtcNow - _home.Clock.GetUtcNow());
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member");
        var (me, other) = (await IdAsync(owner), await IdAsync(member));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));

        var direct = (await Ok(await member.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { me } }))).GetProperty("id").GetString()!;
        // What came before anybody asked for a number isn't in it.
        await SayAsync(member, direct, "Before");
        await Ok(await owner.PutAsJsonAsync("/api/chat/device", new { token = Phone }));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));
        await SayAsync(member, direct, "Are you up?");
        await SayAsync(member, direct, "Hello?");
        Assert.Equal("2: 0 2 0", await BadgeAsync(owner));
        // A channel's are only those that mention them, as it is with what the phone's told of. Nor is what they say themselves.
        var general = (await Ok(await owner.GetAsync("/api/chat"))).GetProperty("conversations").EnumerateArray()
            .First(each => each.GetProperty("kind").GetString() == "channel").GetProperty("id").GetString()!;
        await SayAsync(member, general, "Dinner at seven");
        await SayAsync(member, general, $"<@{me}> can you bring bread?");
        await SayAsync(owner, general, "Yes");
        Assert.Equal("2: 0 2 0", await BadgeAsync(owner));

        await Ok(await owner.PostAsJsonAsync("/api/badge/looked", new { section = "chat" }));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));
        await SayAsync(member, direct, "Never mind");
        Assert.Equal("1: 0 1 0", await BadgeAsync(owner));
        // Looked at somewhere else is looked at, and looking at something else isn't.
        await Ok(await owner.PostAsJsonAsync("/api/badge/looked", new { section = "calendar" }));
        Assert.Equal("1: 0 1 0", await BadgeAsync(owner));

        // Another phone of theirs that's told of nothing has no number.
        Assert.Equal("0: 0 0 0", await BadgeAsync(await host.SignInAsync("owner")));
        await Ok(await owner.DeleteAsync("/api/chat/device"));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));
        await ProblemAsync(await owner.PostAsJsonAsync("/api/badge/looked", new { section = "files" }), HttpStatusCode.BadRequest);
        Assert.NotEqual(me, other);
    }

    [Fact]
    public async Task A_booking_is_in_the_number_until_calendar_is_looked_at_or_it_is_cancelled()
    {
        _home.Clock.Advance(DateTimeOffset.UtcNow - _home.Clock.GetUtcNow());
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/device", new { token = Phone }));
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        var days = Enum.GetNames<DayOfWeek>().Select(day => new { day = day.ToLowerInvariant(), from = "00:00", to = "23:00" });
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", minutes = 60, zone = "UTC", notice = 0, hours = days }));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));

        var booker = host.Anonymous();
        var from = DateTime.UtcNow.Date.AddDays(1);
        var times = (await Ok(await booker.GetAsync($"/api/book/sam/coffee/times?from={from:yyyy-MM-dd}&to={from.AddDays(1):yyyy-MM-dd}&zone=UTC")))
            .GetProperty("times").EnumerateArray().Select(time => time.GetString()!).Where((_, index) => index % 4 == 0).ToArray();
        async Task<string> BookAsync(string start) => (await Ok(await booker.PostAsJsonAsync("/api/book/sam/coffee",
            new { start, name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() }))).GetProperty("manage").GetString()!;
        var first = await BookAsync(times[0]);
        await BookAsync(times[1]);
        Assert.Equal("2: 0 0 2", await BadgeAsync(owner));
        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{first}/cancel", new { }));
        Assert.Equal("1: 0 0 1", await BadgeAsync(owner));
        await Ok(await owner.PostAsJsonAsync("/api/badge/looked", new { section = "calendar" }));
        Assert.Equal("0: 0 0 0", await BadgeAsync(owner));
    }

    [Fact]
    public async Task A_note_and_a_list_newly_shared_are_in_the_number_until_each_is_opened()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member");
        var other = await IdAsync(member);
        async Task<string> NumberAsync(HttpClient client)
        {
            var badge = await Ok(await client.GetAsync("/api/badge"));
            return $"{badge.GetProperty("count")}: {badge.GetProperty("notes")}";
        }
        async Task ShareAsync(string path) =>
            await Ok(await owner.PutAsJsonAsync($"/api/notes/people?path={Uri.EscapeDataString(path)}", new { person = other, access = "view" }));

        var note = (await Ok(await owner.PostAsJsonAsync("/api/notes", new { content = "<h1>Boiler</h1>" }))).GetProperty("path").GetString()!;
        var list = (await Ok(await owner.PostAsJsonAsync("/api/notes/lists", new { name = "Groceries" }))).GetProperty("path").GetString()!;
        await ShareAsync(note);
        await ShareAsync(list);
        // On the tab of any phone, and in the number of one that's told of something, whatever that is.
        Assert.Equal("0: 2", await NumberAsync(member));
        Assert.False((await Ok(await member.GetAsync("/api/badge"))).GetProperty("chatNotifications").GetBoolean());
        await Ok(await member.PutAsJsonAsync("/api/chat/device", new { token = Phone }));
        Assert.Equal("2: 2", await NumberAsync(member));
        Assert.True((await Ok(await member.GetAsync("/api/badge"))).GetProperty("chatNotifications").GetBoolean());
        await Ok(await owner.PutAsJsonAsync($"/api/users/{other}/chat", new { on = false }));
        Assert.Equal("0: 2", await NumberAsync(member));
        Assert.False((await Ok(await member.GetAsync("/api/badge"))).GetProperty("chatNotifications").GetBoolean());
        await Ok(await owner.PutAsJsonAsync($"/api/users/{other}/chat", new { on = true }));
        Assert.Equal("2: 2", await NumberAsync(member));
        await Ok(await member.DeleteAsync("/api/chat/device"));

        await Ok(await owner.PutAsJsonAsync($"/api/users/{other}/calendar", new { on = true }));
        await Ok(await member.PutAsJsonAsync("/api/calendar/device", new { token = Phone }));
        Assert.Equal("2: 2", await NumberAsync(member));
        await Ok(await owner.PutAsJsonAsync($"/api/users/{other}/calendar", new { on = false }));
        Assert.Equal("0: 2", await NumberAsync(member));

        await Ok(await owner.PutAsJsonAsync($"/api/users/{other}/mail", new { on = true }));
        await Ok(await member.PutAsJsonAsync("/api/mail/device", new { token = Phone }));
        // No account to receive mail from.
        Assert.Equal("0: 2", await NumberAsync(member));

        await Ok(await member.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        Assert.Equal("2: 2", await NumberAsync(member));
        await Ok(await member.DeleteAsync("/api/reminders/device"));
        Assert.Equal("0: 2", await NumberAsync(member));
        await Ok(await member.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        Assert.Equal("2: 2", await NumberAsync(member));
        Assert.Equal("0: 0", await NumberAsync(owner));

        // Looking at anything else leaves them, and opening one leaves the other.
        await Ok(await member.PostAsJsonAsync("/api/badge/looked", new { section = "chat" }));
        Assert.Equal("2: 2", await NumberAsync(member));
        var theirs = (await Ok(await member.GetAsync("/api/notes?people=true&shared=true"))).GetProperty("notes")[0].GetProperty("path").GetString()!;
        await Ok(await member.PostAsync($"/api/notes/shared/seen?path={Uri.EscapeDataString(theirs)}", null));
        Assert.Equal("1: 1", await NumberAsync(member));
        // One that's no longer shared isn't there to open.
        await Ok(await owner.PutAsJsonAsync($"/api/notes/people?path={Uri.EscapeDataString(list)}", new { person = other, access = (string?)null }));
        Assert.Equal("0: 0", await NumberAsync(member));
    }

    [Fact]
    public async Task A_shared_note_that_cannot_be_checked_stays_in_the_number_and_holds_nothing_else_up()
    {
        await using var host = Host();
        // No Calendar account or background calendar work that could recreate folders on the drive.
        var owner = await host.SignUpAsync();
        var drive = _home.Files;
        await TestHost.SetHostRootAsync(owner, drive);
        var member = await host.AddUserAsync(owner, "member");
        var other = await IdAsync(member);
        var note = (await Ok(await owner.PostAsJsonAsync("/api/notes", new { content = "<h1>Boiler</h1>" }))).GetProperty("path").GetString()!;
        await Ok(await owner.PutAsJsonAsync($"/api/notes/people?path={Uri.EscapeDataString(note)}", new { person = other, access = "view" }));
        await Ok(await member.PutAsJsonAsync("/api/reminders/device", new { token = Phone }));
        Assert.Equal("1: 0 0 0", await BadgeAsync(member));

        var root = await TestHost.UserRootAsync(owner);
        var offline = drive + ".offline";
        Directory.Move(drive, offline);
        try
        {
            Assert.Equal("1: 0 0 0", await BadgeAsync(member));
            Assert.Equal(1, (await Ok(await member.GetAsync("/api/notes/shared/new"))).GetProperty("notes").GetInt32());
        }
        finally { Directory.Move(offline, drive); }

        Assert.Equal("1: 0 0 0", await BadgeAsync(member));
        var file = Path.Combine(root, note);
        if (!OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
        {
            // The drive is there, but somebody's folder can't be looked in, which can go on for good. Messages are still
            // counted, and still go as Chat is looked at.
            await Ok(await member.PutAsJsonAsync("/api/chat/device", new { token = Phone }));
            Assert.Equal("1: 0 0 0", await BadgeAsync(member));
            var direct = (await Ok(await owner.PostAsJsonAsync("/api/chat/conversations", new { kind = "direct", people = new[] { other } }))).GetProperty("id").GetString()!;
            var folder = Path.GetDirectoryName(file)!;
            var mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, UnixFileMode.None);
            try
            {
                await SayAsync(owner, direct, "Have you seen the note?");
                Assert.Equal("2: 0 1 0", await BadgeAsync(member));
                await Ok(await member.PostAsJsonAsync("/api/badge/looked", new { section = "chat" }));
                Assert.Equal("1: 0 0 0", await BadgeAsync(member));
            }
            finally { File.SetUnixFileMode(folder, mode); }
            Assert.Equal("1: 0 0 0", await BadgeAsync(member));
        }
        // One that's really gone isn't there to open.
        File.Delete(file);
        Assert.Equal("0: 0 0 0", await BadgeAsync(member));
    }

    private static async Task<string> IdAsync(HttpClient client) => (await Ok(await client.GetAsync("/api/chat"))).GetProperty("me").GetProperty("id").GetString()!;

    private static async Task SayAsync(HttpClient client, string conversation, string body) =>
        await Ok(await client.PostAsJsonAsync($"/api/chat/conversations/{conversation}/messages", new { body, attachments = Array.Empty<string>() }));
}
