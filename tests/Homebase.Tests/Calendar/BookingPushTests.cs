using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Telling the person's phones of a booking (docs/calendar.md, The iPhone app). Today, rather than the day the other
/// booking tests are on, since a phone is told for as long as its sign-in is good.
/// </summary>
public sealed class BookingPushTests : IAsyncDisposable
{
    private static readonly string Phone = new('a', 64), Other = new('b', 64);

    private readonly CalendarHousehold _home = new();
    private readonly Relay _relay = new();

    public BookingPushTests() => _home.Google.Add(_home.Google.Address, "Me", primary: true);

    public async ValueTask DisposeAsync()
    {
        await _home.DisposeAsync();
        _relay.Dispose();
    }

    /// <summary>The relay at uncloud.life, as the host sees it: keeping what it's sent.</summary>
    private sealed class Relay : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _told = [];
        /// <summary>The phone Apple says is gone, if any.</summary>
        public string? Gone { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (_lock) _told.Add(body);
            var gone = Gone is { } phone && body.Contains(phone, StringComparison.Ordinal);
            return new HttpResponseMessage(gone ? HttpStatusCode.Gone : HttpStatusCode.OK) { Content = new StringContent("{}") };
        }

        /// <summary>What it's been sent since this was last asked, once whatever was sent has had time to arrive.</summary>
        public async Task<string[]> ToldAsync(int expected)
        {
            for (var waited = 0; waited < 50; waited++)
            {
                lock (_lock) if (_told.Count >= expected) break;
                await Task.Delay(50);
            }
            // And a moment more, for anything that shouldn't have been sent.
            await Task.Delay(200);
            lock (_lock)
            {
                string[] told = [.. _told];
                _told.Clear();
                return told;
            }
        }
    }

    private async Task<(HttpClient Owner, HttpClient Booker, string[] Times)> ReadyAsync(TestHost host)
    {
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        var days = Enum.GetNames<DayOfWeek>().Select(day => new { day = day.ToLowerInvariant(), from = "00:00", to = "23:00" });
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", minutes = 60, zone = "UTC", notice = 0, hours = days }));
        var booker = host.Anonymous();
        var tomorrow = DateTime.UtcNow.Date.AddDays(1);
        var times = (await Ok(await booker.GetAsync($"/api/book/sam/coffee/times?from={tomorrow:yyyy-MM-dd}&to={tomorrow.AddDays(1):yyyy-MM-dd}&zone=UTC")))
            .GetProperty("times").EnumerateArray().Select(time => time.GetString()!).Where((_, index) => index % 4 == 0).ToArray();
        return (owner, booker, times);
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient booker, string start, string? request = null) =>
        booker.PostAsJsonAsync("/api/book/sam/coffee", new { start, name = "Lee Park", email = "lee@example.com", request = request ?? Guid.NewGuid().ToString() });

    [Fact]
    public async Task A_booking_is_told_to_the_persons_phones_once_and_says_nothing_of_it()
    {
        await using var host = _home.Host(push: _relay);
        var (owner, booker, times) = await ReadyAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/device", new { token = Phone, sandbox = true }));
        await Ok(await member.PutAsJsonAsync("/api/calendar/device", new { token = Other }));

        var booked = await Ok(await BookAsync(booker, times[0], "0123456789abcdef0123"));
        using (var told = JsonDocument.Parse(Assert.Single(await _relay.ToldAsync(1))))
            Assert.Equal([("kind", "booking"), ("sandbox", "True"), ("token", Phone)],
                told.RootElement.EnumerateObject().Select(each => (each.Name, each.Value.ToString())).Order());

        // Sent again, it's the same booking. Moving it or cancelling it isn't a new one, and nor is one that couldn't be made.
        await Ok(await BookAsync(booker, times[0], "0123456789abcdef0123"));
        await ProblemAsync(await BookAsync(booker, times[0]), HttpStatusCode.Conflict);
        var mine = $"/api/book/manage/{booked.GetProperty("manage").GetString()}";
        await Ok(await booker.PostAsJsonAsync($"{mine}/move", new { start = times[1] }));
        await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { }));
        Assert.Empty(await _relay.ToldAsync(0));

        // Turned off on that phone, it isn't told.
        await Ok(await owner.DeleteAsync("/api/calendar/device"));
        await Ok(await BookAsync(booker, times[2]));
        Assert.Empty(await _relay.ToldAsync(0));
        Assert.Contains("push address", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/device", new { token = "not one" }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task One_whose_answer_was_lost_is_told_of_when_its_found()
    {
        await using var host = _home.Host(push: _relay);
        var (owner, booker, times) = await ReadyAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/device", new { token = Phone }));
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;

        // Google keeps it, and its answer never comes. Nobody knows yet, so nobody's told.
        var lost = false;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (lost || request.Method != "POST" || !request.Path.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult<HttpResponseMessage?>(null);
            lost = true;
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        await ProblemAsync(await BookAsync(booker, times[0], "0123456789abcdef0123"), HttpStatusCode.BadRequest);
        Assert.Empty(await _relay.ToldAsync(0));

        // The copy finds it, and its page sends it again.
        await LookAsync(host, account);
        await Ok(await BookAsync(booker, times[0], "0123456789abcdef0123"));
        Assert.Single(await _relay.ToldAsync(1));
        await Ok(await BookAsync(booker, times[0], "0123456789abcdef0123"));
        Assert.Empty(await _relay.ToldAsync(0));
    }

    [Fact]
    public async Task A_phone_Apple_says_is_gone_is_forgotten_and_one_signed_out_goes_with_its_session()
    {
        await using var host = _home.Host(push: _relay);
        var (owner, booker, times) = await ReadyAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/device", new { token = Phone }));
        var other = await host.SignInAsync("owner");
        await Ok(await other.PutAsJsonAsync("/api/calendar/device", new { token = Other }));

        // Each time, a phone that's still told shows the booking has been told of. Only waiting for nothing to be sent,
        // one told of late would be told to a phone that came after it. They're told one after another, the first to
        // have come first, so the gone one is forgotten before the other is told.
        _relay.Gone = Phone;
        await Ok(await BookAsync(booker, times[0]));
        Assert.Equal([Phone, Other], await PhonesAsync(2));
        _relay.Gone = null;
        await Ok(await BookAsync(booker, times[1]));
        Assert.Equal([Other], await PhonesAsync(1));

        await Ok(await owner.PutAsJsonAsync("/api/calendar/device", new { token = Phone }));
        await Ok(await other.DeleteAsync("/api/session"));
        await Ok(await BookAsync(booker, times[2]));
        Assert.Equal([Phone], await PhonesAsync(1));
    }

    /// <summary>The phones told, in the order they were.</summary>
    private async Task<string[]> PhonesAsync(int expected) =>
        [.. (await _relay.ToldAsync(expected)).Select(body => JsonSerializer.Deserialize<JsonElement>(body).GetProperty("token").GetString()!)];
}
