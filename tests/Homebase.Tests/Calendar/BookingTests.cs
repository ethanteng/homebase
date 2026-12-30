using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Homebase.Core.Calendar;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Booking links, from the person's meeting types to a stranger booking one, moving it and cancelling it, with Google and
/// iCloud stood in for. It's always the first of March 2027 here, a Monday, at noon in UTC: four in the morning in
/// Los Angeles, where the person is.
/// </summary>
public sealed class BookingTests : IAsyncDisposable
{
    private const string Nine = "2027-03-01T17:00:00Z", Ten = "2027-03-01T18:00:00Z", Eleven = "2027-03-01T19:00:00Z";

    private readonly CalendarHousehold _home = new();
    private readonly TestGoogleCalendar _me;
    private readonly TestDavCalendar _family;

    public BookingTests()
    {
        _home.Clock.Advance(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);
        _me = _home.Google.Add(_home.Google.Address, "Me", primary: true);
        _home.Dav.Calendars["family"] = _family = new TestDavCalendar("Family");
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private async Task<HttpClient> OwnerAsync(TestHost host, bool google = true, bool dav = false)
    {
        var owner = await _home.OwnerAsync(host);
        if (google) await _home.ConnectGoogleAsync(host, owner);
        if (dav) await ConnectAsync(host, owner, _home.ICloud());
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        return owner;
    }

    /// <summary>A meeting type of an hour, on Mondays from nine until noon in Los Angeles, with whatever else is said.</summary>
    private static async Task<JsonElement> TypeAsync(HttpClient owner, object? more = null)
    {
        var settings = JsonSerializer.SerializeToNode(new
        {
            name = "Coffee", minutes = 60, zone = "America/Los_Angeles", notice = 0, hours = new[] { new { day = "monday", from = "09:00", to = "12:00" } },
        })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(more ?? new { })!.AsObject().ToList()) settings[key] = value?.DeepClone();
        return await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", settings));
    }

    private static async Task<string[]> TimesAsync(HttpClient booker, string path = "sam/coffee", string from = "2027-03-01", string to = "2027-03-02") =>
        [.. (await Ok(await booker.GetAsync($"/api/book/{path}/times?from={from}&to={to}&zone=America/Los_Angeles"))).GetProperty("times").EnumerateArray().Select(time => time.GetString()!)];

    private static object Booking(string start = Ten, string? name = "Lee Park", string? email = "lee@example.com", string? request = null, object? answers = null, string? phone = null,
        string[]? instead = null, string?[]? others = null) =>
        new { start, name, email, answers, phone, request = request ?? Guid.NewGuid().ToString(), instead, others };

    private static bool IsBooking(TestRequest request) => request.Method == "POST" && request.Path.EndsWith("/events", StringComparison.Ordinal);

    /// <summary>The one event there is, changed as the person would in their own calendar.</summary>
    private void Change(Action<JsonObject> change)
    {
        var json = Assert.Single(_me.Events.Values).Event.DeepClone().AsObject();
        change(json);
        json["etag"] = $"\"changed-{Guid.NewGuid():N}\"";
        _me.Put(json);
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient booker, object booking, string path = "sam/coffee") => booker.PostAsJsonAsync($"/api/book/{path}", booking);

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;

    [Fact]
    public async Task Each_person_chooses_a_name_for_their_links_and_nobody_else_ever_has_it()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var first = await GetAsync(owner, "name");
        Assert.Equal(JsonValueKind.Null, first.GetProperty("name").ValueKind);
        // Their account is called what they sign in with, which isn't offered.
        Assert.Equal("owner-2", Text(first, "suggestion"));
        Assert.Equal("http://localhost/book/", Text(first, "at"));
        Assert.False(first.GetProperty("reachable").GetBoolean());

        Assert.Contains("username", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "owner" }), HttpStatusCode.BadRequest));
        foreach (var wrong in new[] { "s", "Sam", "sam teng", "9am", "sam-", "-sam", "sam--t", "zoë", new string('a', 41), "", null })
            Assert.Contains("2 to 40", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/name", new { name = wrong }), HttpStatusCode.BadRequest));
        Assert.Contains("keeps that name", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "manage" })));

        Assert.Equal("sam", Text(await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" })), "name"));
        Assert.Equal("samuel", Text(await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "samuel" })), "name"));
        foreach (var taken in new[] { "sam", "samuel" })
        {
            Assert.Contains("Somebody else", Text(await GetAsync(member, $"name?try={taken}"), "problem"));
            Assert.Contains("Somebody else", await ProblemAsync(await member.PutAsJsonAsync("/api/calendar/name", new { name = taken })));
        }
        // Their own old one is theirs to go back to.
        Assert.Equal("sam", Text(await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" })), "name"));

        // A name outlives whoever had it.
        await Ok(await member.PutAsJsonAsync("/api/calendar/name", new { name = "mel" }));
        var id = (await owner.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().First(user => Text(user, "username") == "member").GetProperty("id").GetString();
        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        Assert.Contains("Somebody else", Text(await GetAsync(owner, "name?try=mel"), "problem"));
        await ProblemAsync(await host.Anonymous().GetAsync("/api/book/mel"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Meeting_types_are_made_changed_and_thrown_away_each_with_its_own_link()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        // With nothing connected it goes into their own calendar, where there's no Meet to be had, so it has to say where it is.
        Assert.Contains("where it is", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Call" })));
        await _home.ConnectGoogleAsync(host, owner);
        await ConnectAsync(host, owner, _home.ICloud());
        var calendars = await CalendarsAsync(owner);

        // With only a name, it goes into Google's main calendar, with a Meet, in working hours.
        var made = await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = " 30-minute  call ", zone = "America/Los_Angeles" }));
        Assert.Equal(("30-minute call", "30-minute-call", "meet", 30), (Text(made, "name"), Text(made, "path"), Text(made, "where"), made.GetProperty("minutes").GetInt32()));
        Assert.Equal(calendars["Me"].GetProperty("id").GetInt64(), made.GetProperty("calendar").GetInt64());
        Assert.Equal(5, made.GetProperty("hours").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, made.GetProperty("link").ValueKind);
        Assert.Equal(JsonValueKind.Null, made.GetProperty("problem").ValueKind);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam" }));
        Assert.Equal("30-minute-call-2", Text(await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "30 minute call!" })), "path"));
        var types = await GetAsync(owner, "meeting-types");
        Assert.Equal("http://localhost/book/sam/30-minute-call", Text(types[0], "link"));

        // Only what's said changes, and nothing said is taken to be nothing.
        var url = $"/api/calendar/meeting-types/{Text(made, "id")}";
        Assert.Equal(3, (await Ok(await owner.PatchAsJsonAsync(url, new { most = 3, path = "call" }))).GetProperty("most").GetInt32());
        var changed = await Ok(await owner.PatchAsJsonAsync(url, new JsonObject { ["most"] = null, ["about"] = "Anything at all." }));
        Assert.Equal((JsonValueKind.Null, "Anything at all.", "30-minute call", "call"),
            (changed.GetProperty("most").ValueKind, Text(changed, "about"), Text(changed, "name"), Text(changed, "path")));
        Assert.Contains("had it", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "x", path = "30-minute-call" })));

        foreach (var (wrong, said) in new (object, string)[]
                 {
                     (new { name = "  " }, "a name"), (new { minutes = 2 }, "5 minutes"), (new { minutes = "ten" }, "minutes"), (new { zone = "Mars/Olympus" }, "time zone"),
                     (new { where = "address" }, "Say where"), (new { calendar = 999 }, "Choose a calendar"), (new { path = "Not This" }, "lower-case"),
                     (new { where = "meet", calendar = calendars["Family"].GetProperty("id").GetInt64() }, "Google calendar"),
                     (new { hours = new[] { new { day = "monday", from = "12:00", to = "09:00" } } }, "end after they start"),
                     (new { hours = new[] { new { day = "someday", from = "09:00", to = "12:00" } } }, "end after they start"),
                     (new { days = new[] { new { date = "25 December", hours = Array.Empty<object>() } } }, "need a date"),
                     (new { questions = Enumerable.Range(0, 6).Select(at => new { id = $"{at}", label = "Why?" }) }, "at most 5"),
                     (new { ahead = 4000 }, "days ahead"),
                 })
            Assert.Contains(said, await ProblemAsync(await owner.PatchAsJsonAsync(url, wrong), HttpStatusCode.BadRequest));

        // Nobody else's to see or change.
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        Assert.Equal(0, (await GetAsync(member, "meeting-types")).GetArrayLength());
        await ProblemAsync(await member.PatchAsJsonAsync(url, new { on = false }), HttpStatusCode.NotFound);
        await ProblemAsync(await member.DeleteAsync(url), HttpStatusCode.NotFound);

        var booker = host.Anonymous();
        // The address it had leads to the one it has.
        Assert.Equal("call", Text(await Ok(await booker.GetAsync("/api/book/sam/30-minute-call")), "path"));
        await Ok(await owner.DeleteAsync(url));
        await ProblemAsync(await booker.GetAsync("/api/book/sam/call"), HttpStatusCode.NotFound);
        await ProblemAsync(await booker.GetAsync("/api/book/sam/30-minute-call"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_duplicate_is_everything_its_link_is_but_its_name_and_address_just_after_it_and_off()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var coffee = await TypeAsync(owner, new
        {
            about = "Somewhere quiet.", invitees = 3, listed = false, before = 15,
            questions = new[] { new { id = "q1", label = "What about?", @long = true, required = true } },
        });
        _home.Clock.Advance(TimeSpan.FromMinutes(1));
        await TypeAsync(owner, new { name = "Lunch" });
        var url = $"/api/calendar/meeting-types/{Text(coffee, "id")}/duplicate";

        var copy = await Ok(await owner.PostAsync(url, null));
        Assert.Equal(("Coffee copy", "coffee-copy", false), (Text(copy, "name"), Text(copy, "path"), copy.GetProperty("on").GetBoolean()));
        Assert.NotEqual(Text(coffee, "id"), Text(copy, "id"));
        foreach (var same in new[] { "about", "minutes", "where", "address", "zone", "hours", "days", "busy", "block", "calendar", "before", "after", "notice", "ahead", "most", "every", "invitees", "questions", "listed" })
            Assert.Equal(coffee.GetProperty(same).GetRawText(), copy.GetProperty(same).GetRawText());
        // Off, it's nobody's to book until it's turned on.
        var booker = host.Anonymous();
        await ProblemAsync(await booker.GetAsync("/api/book/sam/coffee-copy"), HttpStatusCode.NotFound);

        // Again, of it or of its copy, each comes after the copies made before, and before what was made after it.
        var again = await Ok(await owner.PostAsync(url, null));
        var third = await Ok(await owner.PostAsync($"/api/calendar/meeting-types/{Text(copy, "id")}/duplicate", null));
        Assert.Equal(("Coffee copy 2", "coffee-copy-2", "Coffee copy 3"), (Text(again, "name"), Text(again, "path"), Text(third, "name")));
        Assert.Equal(["Coffee", "Coffee copy", "Coffee copy 2", "Coffee copy 3", "Lunch"],
            (await GetAsync(owner, "meeting-types")).EnumerateArray().Select(type => Text(type, "name")));

        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(copy, "id")}", new { on = true }));
        Assert.Equal("coffee-copy", Text(await Ok(await booker.GetAsync("/api/book/sam/coffee-copy")), "path"));

        // Nobody else's to duplicate, and nothing that isn't there.
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        await ProblemAsync(await member.PostAsync(url, null), HttpStatusCode.NotFound);
        await ProblemAsync(await owner.PostAsync("/api/calendar/meeting-types/nothing/duplicate", null), HttpStatusCode.NotFound);
        Assert.Equal(0, (await GetAsync(member, "meeting-types")).GetArrayLength());
    }

    [Fact]
    public void A_copys_name_counts_on_from_the_copies_there_are_and_is_never_longer_than_a_name_can_be()
    {
        Assert.Equal("Coffee copy", BookingWords.Copy("Coffee", ["Coffee"]));
        Assert.Equal("Coffee copy 2", BookingWords.Copy("Coffee", ["Coffee", "coffee COPY"]));
        Assert.Equal("Coffee copy 3", BookingWords.Copy("Coffee copy 2", ["Coffee", "Coffee copy", "Coffee copy 2"]));
        var longest = new string('a', MeetingSettings.MostName);
        Assert.Equal(MeetingSettings.MostName, BookingWords.Copy(longest, [longest]).Length);
        Assert.EndsWith("a copy", BookingWords.Copy(longest, [longest]), StringComparison.Ordinal);
        // A letter that takes two characters is kept whole or left out, never halved.
        var emoji = new string('a', MeetingSettings.MostName - 6) + "😀";
        Assert.Equal(new string('a', MeetingSettings.MostName - 6) + " copy", BookingWords.Copy(emoji, [emoji]));
    }

    [Fact]
    public async Task Concurrent_copies_are_numbered_and_ordered_even_after_earlier_copies_are_deleted()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var coffee = await TypeAsync(owner, new { name = "Coffee" });
        _home.Clock.Advance(TimeSpan.FromMinutes(1));
        var lunch = await TypeAsync(owner, new { name = "Lunch" });
        var url = $"/api/calendar/meeting-types/{Text(coffee, "id")}/duplicate";

        var copies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () => await Ok(await owner.PostAsync(url, null)))));
        Assert.Equal(4, copies.Select(copy => Text(copy, "name")).Distinct().Count());
        var listed = (await GetAsync(owner, "meeting-types")).EnumerateArray().ToArray();
        Assert.Equal(["Coffee", "Coffee copy", "Coffee copy 2", "Coffee copy 3", "Coffee copy 4", "Lunch"], listed.Select(type => Text(type, "name")));
        Assert.True((await owner.DeleteAsync($"/api/calendar/meeting-types/{Text(listed[1], "id")}")).IsSuccessStatusCode);

        var again = await Ok(await owner.PostAsync(url, null));
        Assert.Equal(Text(listed[4], "id"), Text(again, "insertAfter"));
        Assert.Equal([Text(coffee, "id"), Text(listed[2], "id"), Text(listed[3], "id"), Text(listed[4], "id"), Text(again, "id"), Text(lunch, "id")],
            (await GetAsync(owner, "meeting-types")).EnumerateArray().Select(type => Text(type, "id")));

        // The family also survives removal of its original.
        Assert.True((await owner.DeleteAsync($"/api/calendar/meeting-types/{Text(coffee, "id")}")).IsSuccessStatusCode);
        var later = await Ok(await owner.PostAsync($"/api/calendar/meeting-types/{Text(again, "id")}/duplicate", null));
        Assert.Equal(Text(again, "id"), Text(later, "insertAfter"));
    }

    [Fact]
    public async Task A_numbered_copy_remembers_its_full_name_even_when_truncated()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var longest = new string('a', MeetingSettings.MostName);
        var original = await TypeAsync(owner, new { name = longest });
        var url = $"/api/calendar/meeting-types/{Text(original, "id")}/duplicate";
        var first = await Ok(await owner.PostAsync(url, null));
        var second = await Ok(await owner.PostAsync(url, null));
        Assert.Equal(longest[..95] + " copy", Text(first, "name"));
        Assert.Equal(longest[..93] + " copy 2", Text(second, "name"));
        var third = await Ok(await owner.PostAsync($"/api/calendar/meeting-types/{Text(second, "id")}/duplicate", null));
        Assert.Equal(longest[..93] + " copy 3", Text(third, "name"));

        // A deliberate rename uses the new stem.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(second, "id")}", new { name = "Tea" }));
        var renamed = await Ok(await owner.PostAsync($"/api/calendar/meeting-types/{Text(second, "id")}/duplicate", null));
        Assert.Equal("Tea copy", Text(renamed, "name"));
    }

    [Fact]
    public async Task A_page_says_what_can_be_booked_and_nothing_else_and_one_turned_off_is_as_one_that_never_was()
    {
        _me.Put("secret", TestGoogle.At("2027-03-01T09:00:00-08:00"), TestGoogle.At("2027-03-01T10:00:00-08:00"), "Secret meeting");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var type = await TypeAsync(owner, new { about = "A chat.", where = "address", address = "https://zoom.us/j/123", questions = new[] { new { id = "why", label = "Why?", required = true } } });
        var hidden = await TypeAsync(owner, new { name = "Hidden", listed = false });
        var booker = host.Anonymous();

        var response = await booker.GetAsync("/api/book/sam");
        Assert.Equal("noindex, nofollow", response.Headers.GetValues("X-Robots-Tag").Single());
        Assert.Equal("noindex, nofollow", (await booker.GetAsync("/book/sam")).Headers.GetValues("X-Robots-Tag").Single());
        var page = await Ok(response);
        // Their account is called what they sign in with, which is nobody else's to know: the name in the link is.
        Assert.Equal(("Sam", "sam"), (Text(page, "with"), Text(page, "path")));
        Assert.Equal("Coffee", Text(Assert.Single(page.GetProperty("types").EnumerateArray()), "name"));

        var offer = await Ok(await booker.GetAsync("/api/book/sam/coffee"));
        Assert.Equal((Ten, "2027-04-30", "America/Los_Angeles"), (Text(offer, "next"), Text(offer, "until"), Text(offer, "zone")));
        // A call's own address is for whoever books.
        Assert.Equal(("video", JsonValueKind.Null), (Text(offer.GetProperty("place"), "kind"), offer.GetProperty("place").GetProperty("text").ValueKind));
        Assert.DoesNotContain("zoom", offer.GetRawText());
        Assert.DoesNotContain("Secret", offer.GetRawText());
        Assert.Equal([Ten, Eleven], await TimesAsync(booker));
        Assert.Equal("Hidden", Text(await Ok(await booker.GetAsync("/api/book/sam/hidden")), "name"));

        // However it isn't there, it isn't there the same.
        var never = await ProblemAsync(await booker.GetAsync("/api/book/sam/never"), HttpStatusCode.NotFound);
        async Task GoneAsync(string path) => Assert.Equal(never, await ProblemAsync(await booker.GetAsync($"/api/book/{path}"), HttpStatusCode.NotFound));
        await GoneAsync("nobody");
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(type, "id")}", new { on = false }));
        await GoneAsync("sam/coffee");
        await GoneAsync("sam");
        Assert.Equal("Hidden", Text(await Ok(await booker.GetAsync("/api/book/sam/hidden")), "name"));
        Assert.NotNull(hidden.GetProperty("id").GetString());
        await TestHost.TurnCalendarAsync(owner, "owner", on: false);
        await GoneAsync("sam/hidden");
    }

    [Fact]
    public async Task Looking_for_pages_that_arent_there_is_slowed_as_guessing_a_password_is()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        for (var guess = 0; guess < 10; guess++) await ProblemAsync(await booker.GetAsync($"/api/book/guess{(char)('a' + guess)}"), HttpStatusCode.NotFound);
        Assert.Contains("Wait a few minutes", await ProblemAsync(await booker.GetAsync("/api/book/sam"), HttpStatusCode.TooManyRequests));
    }

    /// <summary>The web app's own page, which a host in the tests otherwise goes without.</summary>
    private static void WithPage(TestHost host) =>
        host.Services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider = new PhysicalFileProvider(Path.Combine(ChatEmojiTests.Repository(), "src", "homebase-web"));

    private static async Task<string> PageAsync(HttpClient booker, string path)
    {
        var answer = await booker.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("text/html", answer.Content.Headers.ContentType!.MediaType);
        Assert.Equal("noindex, nofollow", Assert.Single(answer.Headers.GetValues("X-Robots-Tag")));
        return await answer.Content.ReadAsStringAsync();
    }

    private const string Plain = "<title>Uncloud · Your digital life, at home</title>";

    [Fact]
    public async Task A_link_in_a_message_says_what_its_for_before_its_opened()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        WithPage(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam", shown = "Sam Rivera" }));
        var type = await TypeAsync(owner);
        var booker = host.Anonymous();

        // However it was typed, and whether or not it's the person's own page.
        foreach (var path in new[] { "/book/sam/coffee", "/book/Sam/COFFEE", "/book/sam/coffee/" })
        {
            var page = await PageAsync(booker, path);
            Assert.Contains("<title>Coffee with Sam Rivera</title>", page);
            Assert.Contains("<meta property=\"og:title\" content=\"Coffee with Sam Rivera\" />", page);
            Assert.Contains("<meta name=\"description\" content=\"Choose a time that works for you.\" />", page);
            Assert.DoesNotContain("Files, photos", page);
            Assert.Contains("<div id=\"root\">", page);
        }
        Assert.Contains("<title>Book a time with Sam Rivera</title>", await PageAsync(booker, "/book/sam"));
        Assert.Equal(HttpStatusCode.OK, (await booker.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/book/sam/coffee"))).StatusCode);

        // What the person called it is never anything but words.
        var url = $"/api/calendar/meeting-types/{Text(type, "id")}";
        await Ok(await owner.PatchAsJsonAsync(url, new { name = "\"><script>$1</script> & co" }));
        var odd = await PageAsync(booker, "/book/sam/coffee");
        Assert.DoesNotContain("<script>$1", odd);
        Assert.Contains("<title>&quot;&gt;&lt;script&gt;$1&lt;/script&gt; &amp; co with Sam Rivera</title>", odd);

        // Turned off, it's as one that never was, and so is the person's page with nothing on it.
        await Ok(await owner.PatchAsJsonAsync(url, new { on = false }));
        foreach (var path in new[] { "/book/sam/coffee", "/book/sam", "/book/nobody/coffee" }) Assert.Contains(Plain, await PageAsync(booker, path));
    }

    [Fact]
    public async Task A_bookers_own_link_names_nobody_before_its_opened()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        WithPage(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var manage = Text(await Ok(await BookAsync(booker, Booking())), "manage");
        var page = await PageAsync(booker, $"/book/manage/{manage}");
        Assert.Contains(Plain, page);
        Assert.DoesNotContain("og:title", page);
    }

    [Fact]
    public async Task Looking_for_names_in_previews_is_slowed_as_looking_for_pages_is()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        WithPage(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        // The page and what it asks for as it opens are one look at one link, however often it's opened in a minute.
        for (var opened = 0; opened < 12; opened++)
        {
            Assert.Contains(Plain, await PageAsync(booker, "/book/gone"));
            await ProblemAsync(await booker.GetAsync("/api/book/gone"), HttpStatusCode.NotFound);
        }
        for (var guess = 0; guess < 8; guess++) Assert.Contains(Plain, await PageAsync(booker, $"/book/guess{(char)('a' + guess)}"));
        Assert.Contains("<title>Coffee with ", await PageAsync(booker, "/book/sam/coffee"));
        await PageAsync(booker, "/book/guessz");
        // Nothing more is said to whoever goes on, not even that the page is there.
        Assert.Contains(Plain, await PageAsync(booker, "/book/sam/coffee"));
        Assert.Contains("Wait a few minutes", await ProblemAsync(await booker.GetAsync("/api/book/sam"), HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Free_times_are_clear_of_what_counts_as_busy_and_of_nothing_else()
    {
        _me.Put("busy", TestGoogle.At("2027-03-01T09:15:00-08:00"), TestGoogle.At("2027-03-01T09:30:00-08:00"), "Busy")
            .Put("free", TestGoogle.At("2027-03-01T10:00:00-08:00"), TestGoogle.At("2027-03-01T11:00:00-08:00"), "Free", new { transparency = "transparent" })
            .Put("declined", TestGoogle.At("2027-03-01T10:00:00-08:00"), TestGoogle.At("2027-03-01T11:00:00-08:00"), "Declined",
                new { attendees = new object[] { new { email = "pat@example.com", organizer = true }, new { email = "someone@gmail.com", self = true, responseStatus = "declined" } } })
            .Put("weekly", TestGoogle.At("2027-03-01T11:00:00-08:00"), TestGoogle.At("2027-03-01T12:00:00-08:00"), "Weekly", new { recurrence = new[] { "RRULE:FREQ=WEEKLY" } });
        _home.Google.Add("holidays", "Holidays", role: "reader").Put("day", TestGoogle.Day("2027-03-01"), TestGoogle.Day("2027-03-02"), "Holiday");
        _family.Put("trip.ics", TestCalDav.Event("trip", ";VALUE=DATE:20270315", "Trip", "DTEND;VALUE=DATE:20270316", "TRANSP:OPAQUE"));
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, dav: true);
        var type = await TypeAsync(owner);
        var booker = host.Anonymous();
        Assert.Equal([Ten], await TimesAsync(booker));
        // After the clocks change it's an hour sooner in UTC, the weekly one with it.
        Assert.Equal(["2027-03-22T16:00:00Z", "2027-03-22T17:00:00Z"], await TimesAsync(booker, from: "2027-03-22", to: "2027-03-23"));
        // A whole day away, in a calendar hidden from the schedule but still busy.
        var calendars = await CalendarsAsync(owner);
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{calendars["Family"].GetProperty("id").GetInt64()}", new { shown = false }));
        Assert.Empty(await TimesAsync(booker, from: "2027-03-15", to: "2027-03-16"));

        // Only the calendars chosen for this one.
        var url = $"/api/calendar/meeting-types/{Text(type, "id")}";
        await Ok(await owner.PatchAsJsonAsync(url, new { busy = new[] { calendars["Holidays"].GetProperty("id").GetInt64() } }));
        Assert.Empty(await TimesAsync(booker));
        Assert.Equal(3, (await TimesAsync(booker, from: "2027-03-15", to: "2027-03-16")).Length);
        await ProblemAsync(await booker.GetAsync("/api/book/sam/coffee/times?from=2027-03-01&to=2027-06-01"), HttpStatusCode.BadRequest);
        // The weeks a month's page shows, with the clocks going back in them, are few enough.
        await Ok(await booker.GetAsync("/api/book/sam/coffee/times?from=2027-10-31&to=2027-12-12&zone=America/Los_Angeles"));
    }

    [Fact]
    public async Task A_time_booked_is_an_event_in_Google_with_the_booker_asked_to_it()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { about = "A chat.", questions = new[] { new { id = "why", label = "Why?", @long = true, required = true }, new { id = "ref", label = "Who sent you?", @long = false, required = false } } });
        var booker = host.Anonymous();
        Assert.Contains("Why?", await ProblemAsync(await BookAsync(booker, Booking()), HttpStatusCode.BadRequest));
        var booked = await Ok(await BookAsync(booker, Booking(answers: new { why = "To <b>talk</b> & more\nabout things", nothing = "asked" })));
        Assert.Equal((Ten, Eleven, "booked", "Sam", "Coffee"), (Text(booked, "start"), Text(booked, "end"), Text(booked, "state"), Text(booked, "with"), Text(booked, "type")));
        Assert.Equal(("meet", "https://meet.google.com/abc-defg-hij"), (Text(booked.GetProperty("place"), "kind"), Text(booked.GetProperty("place"), "text")));

        var json = Assert.Single(_me.Events.Values).Event;
        var id = json["id"]!.GetValue<string>();
        Assert.Equal([$"POST {id}"], _home.Google.Told);
        Assert.Equal("Coffee – Lee Park", json["summary"]!.GetValue<string>());
        Assert.Equal(("2027-03-01T10:00:00-08:00", "America/Los_Angeles"), (json["start"]!["dateTime"]!.GetValue<string>(), json["start"]!["timeZone"]!.GetValue<string>()));
        Assert.Equal("lee@example.com", Assert.Single(json["attendees"]!.AsArray())!["email"]!.GetValue<string>());
        var token = Text(booked, "manage");
        // What the booker typed is words, whatever it looks like.
        Assert.Equal($"A chat.<br><br>Why?<br>To ‹b›talk‹/b› &amp; more<br>about things<br><br>Cancel or reschedule: http://localhost/book/manage/{token}", json["description"]!.GetValue<string>());

        // In the schedule at once, marked, with what they said.
        var schedule = (await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02")).GetProperty("events");
        var shown = Assert.Single(schedule.EnumerateArray());
        Assert.True(shown.GetProperty("booking").GetBoolean());
        var whole = await GetAsync(owner, $"events/{Text(shown, "id")}");
        Assert.False(whole.GetProperty("canAnswer").GetBoolean());
        // The booker's link is the booker's: here the person sees what it's about, and cancels it as themself.
        Assert.Equal("A chat.\n\nWhy?\nTo ‹b›talk‹/b› & more\nabout things", Text(whole.GetProperty("notes"), "text").Replace("\r\n", "\n", StringComparison.Ordinal).Trim());
        var by = whole.GetProperty("booked");
        Assert.Equal(("Lee Park", "lee@example.com", "To <b>talk</b> & more\nabout things"), (Text(by, "name"), Text(by, "email"), Text(Assert.Single(by.GetProperty("answers").EnumerateArray()), "answer")));
        Assert.Equal(Text(shown, "id"), Text(Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray()), "event"));

        // Nobody else can have it, and it's not the next look's to change anything.
        Assert.Equal([Nine, Eleven], await TimesAsync(booker));
        Assert.Contains("isn’t free any more", await ProblemAsync(await BookAsync(booker, Booking(answers: new { why = "Me too" })), HttpStatusCode.Conflict));
        await LookAsync(host, (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!);
        Assert.Equal([Nine, Eleven], await TimesAsync(booker));
        Assert.Single(_me.Events);
    }

    [Fact]
    public async Task A_booker_invites_as_many_others_as_the_link_lets_them()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var made = await TypeAsync(owner);
        // One, until the person says otherwise.
        Assert.Equal(1, made.GetProperty("invitees").GetInt32());
        var booker = host.Anonymous();
        Assert.Contains("Only you", await ProblemAsync(await BookAsync(booker, Booking(others: ["dana@example.com"])), HttpStatusCode.BadRequest));
        var type = $"/api/calendar/meeting-types/{Text(made, "id")}";
        foreach (var wrong in new[] { 0, 11 })
            Assert.Contains("between 1 and 10", await ProblemAsync(await owner.PatchAsJsonAsync(type, new { invitees = wrong }), HttpStatusCode.BadRequest));
        await Ok(await owner.PatchAsJsonAsync(type, new { invitees = 3 }));
        Assert.Equal(3, (await Ok(await booker.GetAsync("/api/book/sam/coffee"))).GetProperty("invitees").GetInt32());

        Assert.Contains("At most 3", await ProblemAsync(await BookAsync(booker, Booking(others: ["a@example.com", "b@example.com", "c@example.com"])), HttpStatusCode.BadRequest));
        foreach (var wrong in new[] { "dana", "Dana <dana@example.com>", "dana@example.com,mo@example.com", "dana@example.com\r\nATTENDEE:x" })
            Assert.Contains("isn’t an email address", await ProblemAsync(await BookAsync(booker, Booking(others: [wrong])), HttpStatusCode.BadRequest));
        Assert.Empty(_me.Events);

        // Blank ones are nobody, and somebody typed twice, or the booker again, is asked once.
        var request = Guid.NewGuid().ToString();
        var asked = Booking(request: request, others: [" dana@example.com ", "", null, "DANA@example.com", "Lee@example.com", "mo@example.com"]);
        var booked = await Ok(await BookAsync(booker, asked));
        string[] both = ["dana@example.com", "mo@example.com"];
        static string[] Others(JsonElement of) => [.. of.GetProperty("others").EnumerateArray().Select(each => each.GetString()!)];
        Assert.Equal(both, Others(booked));
        var json = Assert.Single(_me.Events.Values).Event;
        Assert.Equal(["lee@example.com", .. both], json["attendees"]!.AsArray().Select(guest => (string)guest!["email"]!));
        Assert.Equal([$"POST {json["id"]}"], _home.Google.Told);
        Assert.Equal(both, Others(await Ok(await BookAsync(booker, asked))));
        Assert.Equal(both, Others(await Ok(await booker.GetAsync($"/api/book/manage/{Text(booked, "manage")}"))));
        Assert.Equal(both, Others(Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray())));
        Assert.Single(_me.Events);
    }

    [Fact]
    public async Task Sent_again_after_its_answer_was_lost_it_invites_whoever_it_did_before()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { invitees = 2 });
        var booker = host.Anonymous();
        _home.Google.Instead = request => IsBooking(request) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        var asked = Booking(others: ["dana@example.com"]);
        await ProblemAsync(await BookAsync(booker, asked), HttpStatusCode.BadRequest);
        _home.Google.Instead = null;
        // Whatever the link lets people do by then.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text((await GetAsync(owner, "meeting-types"))[0], "id")}", new { invitees = 1 }));
        await Ok(await BookAsync(booker, asked));
        Assert.Equal(["lee@example.com", "dana@example.com"], Assert.Single(_me.Events.Values).Event["attendees"]!.AsArray().Select(guest => (string)guest!["email"]!));
    }

    [Fact]
    public async Task Sent_twice_its_booked_once_and_answered_the_same()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var same = Booking(request: "0123456789abcdef0123");
        var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => Text(await Ok(await BookAsync(booker, same)), "manage")));
        Assert.Single(answers.Distinct());
        Assert.Single(_me.Events);

        // Two people after one time: one of them has it.
        var both = await Task.WhenAll(BookAsync(booker, Booking(Nine)), BookAsync(booker, Booking(Nine)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(each => each.StatusCode).Order());
        Assert.Equal(2, _me.Events.Count);
        Assert.Contains("Reload", await ProblemAsync(await BookAsync(booker, Booking(Eleven, request: "short")), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Something_added_a_moment_ago_is_found_before_its_booked_over()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, dav: true);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(booker));
        _me.Put("new", TestGoogle.At("2027-03-01T10:30:00-08:00"), TestGoogle.At("2027-03-01T10:45:00-08:00"), "Just now");
        _family.Put("new.ics", TestCalDav.Event("new", ":20270301T170000Z", "Also just now", "DTEND:20270301T173000Z"));
        await ProblemAsync(await BookAsync(booker, Booking(Ten)), HttpStatusCode.Conflict);
        await ProblemAsync(await BookAsync(booker, Booking(Nine)), HttpStatusCode.Conflict);
        Assert.Equal([Eleven], await TimesAsync(booker));
        Assert.Empty(_home.Google.Told);
        // A counted service being out of reach leaves its availability unknown, even for a slot free in the copy.
        _home.Dav.Instead = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Contains("couldn’t be booked just now", await ProblemAsync(await BookAsync(booker, Booking(Eleven)), HttpStatusCode.BadRequest));
        Assert.Empty(_home.Google.Told);
    }

    [Fact]
    public async Task A_single_unreadable_calendar_blocks_booking_and_moving_even_if_its_account_is_current()
    {
        _home.Google.Add("side@group", "Side");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        _home.Google.Instead = request => request.Method == "GET" && Uri.UnescapeDataString(request.Path).EndsWith("/side@group/events", StringComparison.Ordinal)
            ? TestGoogle.Error(HttpStatusCode.BadRequest, "invalid", "Calendar temporarily unavailable.")
            : null;

        Assert.Contains("couldn’t be booked just now", await ProblemAsync(await BookAsync(booker, Booking(Eleven)), HttpStatusCode.BadRequest));
        Assert.Contains("couldn’t be moved just now", await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven }), HttpStatusCode.BadRequest));
        Assert.Equal(Ten, Text(await Ok(await booker.GetAsync(mine)), "start"));
        Assert.Single(_home.Google.Told);

        _home.Google.Instead = null;
        Assert.Equal(Eleven, Text(await Ok(await booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven })), "start"));
    }

    [Fact]
    public async Task An_answer_lost_on_the_way_back_is_found_and_a_refusal_leaves_nothing()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        // Google keeps it, and its answer never comes.
        var lost = false;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (request.Method != "POST" || lost || !request.Path.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult<HttpResponseMessage?>(null);
            lost = true;
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        var booking = Booking(request: "0123456789abcdef0123");
        Assert.Contains("couldn’t be booked just now", await ProblemAsync(await BookAsync(booker, booking), HttpStatusCode.BadRequest));
        // Held meanwhile, since it may well be booked.
        Assert.Equal([Nine, Eleven], await TimesAsync(booker));
        var booked = await Ok(await BookAsync(booker, booking));
        Assert.Single(_me.Events);
        Assert.Equal("booked", Text(await Ok(await booker.GetAsync($"/api/book/manage/{Text(booked, "manage")}")), "state"));

        // Refused, it was never there, and the time is free again.
        _home.Google.Instead = request => request.Method == "POST" && request.Path.EndsWith("/events", StringComparison.Ordinal)
            ? TestGoogle.Error(HttpStatusCode.Forbidden, "forbidden", "The owner's private business.")
            : null;
        Assert.DoesNotContain("private business", await ProblemAsync(await BookAsync(booker, Booking(Nine)), HttpStatusCode.BadRequest));
        _home.Google.Instead = null;
        Assert.Equal([Nine, Eleven], await TimesAsync(booker));
        Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray());
    }

    [Fact]
    public async Task A_retry_recovers_the_first_event_even_after_the_meeting_type_changes_calendar()
    {
        var side = _home.Google.Add("side@group", "Side");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var type = await TypeAsync(owner);
        var booker = host.Anonymous();
        var lost = false;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (!IsBooking(request) || lost) return Task.FromResult<HttpResponseMessage?>(null);
            lost = true;
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };

        var booking = Booking(request: "0123456789abcdef0123");
        await ProblemAsync(await BookAsync(booker, booking), HttpStatusCode.BadRequest);
        var calendar = (await CalendarsAsync(owner))["Side"].GetProperty("id").GetInt64();
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(type, "id")}", new { calendar, minutes = 30 }));
        var recovered = await Ok(await BookAsync(booker, booking));
        Assert.Equal(Eleven, Text(recovered, "end"));
        Assert.Single(_me.Events);
        Assert.Empty(side.Events);
        Assert.Single(_home.Internet.Requests, IsBooking);

        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{Text(recovered, "manage")}/cancel", new { }));
        Assert.Equal("cancelled", Assert.Single(_me.Events.Values).Event["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_booking_that_never_got_there_lets_go_of_its_time_and_one_that_did_is_kept()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (request.Method != "POST" || !request.Path.EndsWith("/events", StringComparison.Ordinal)) return Task.FromResult<HttpResponseMessage?>(null);
            // Ten gets there, and nine doesn't; neither is heard from.
            if (request.Body.Contains("\"start\":{\"dateTime\":\"2027-03-01T10:00:00-08:00\"", StringComparison.Ordinal)) lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        foreach (var start in new[] { Nine, Ten }) await ProblemAsync(await BookAsync(booker, Booking(start)), HttpStatusCode.BadRequest);
        Assert.Equal([Eleven], await TimesAsync(booker));
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        await LookAsync(host, account);
        Assert.Equal([Nine, Eleven], await TimesAsync(booker));
        Assert.Equal(Ten, Text(Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray()), "start"));
    }

    [Fact]
    public async Task A_booker_moves_and_cancels_by_their_own_link()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { most = 1 });
        var booker = host.Anonymous();
        var booked = await Ok(await BookAsync(booker, Booking()));
        var mine = $"/api/book/manage/{Text(booked, "manage")}";
        Assert.Empty(await TimesAsync(booker));
        // What it takes up now is its own to give: the time, and the day's only place.
        var times = (await Ok(await booker.GetAsync($"{mine}/times?from=2027-03-01&to=2027-03-02&zone=America/Los_Angeles"))).GetProperty("times");
        Assert.Equal([Nine, Ten, Eleven], times.EnumerateArray().Select(time => time.GetString()));
        Assert.True(booked.GetProperty("movable").GetBoolean());

        var moved = await Ok(await booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven }));
        Assert.Equal(Eleven, Text(moved, "start"));
        var json = Assert.Single(_me.Events.Values).Event;
        Assert.Equal("2027-03-01T11:00:00-08:00", json["start"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("PATCH", _home.Google.Told[^1][..5]);
        Assert.Equal(Eleven, Text((await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02")).GetProperty("events")[0], "start"));
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/move", new { start = "2027-03-01T20:00:00Z" }), HttpStatusCode.Conflict);

        // As a file, for a calendar the invitation doesn't reach, by the id Google gives it.
        var file = await (await booker.GetAsync($"{mine}/calendar")).Content.ReadAsStringAsync();
        Assert.Contains($"UID:{json["id"]}@google.com\r\n", file);
        Assert.Contains("DTSTART:20270301T190000Z\r\n", file);
        Assert.Contains("LOCATION:https://meet.google.com/abc-defg-hij\r\n", file);

        var cancelled = await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { reason = "Something came up" }));
        Assert.Equal(("cancelled", "booker", "Something came up"), (Text(cancelled, "state"), Text(cancelled, "cancelledBy"), Text(cancelled, "reason")));
        Assert.False(cancelled.GetProperty("movable").GetBoolean());
        Assert.Equal("DELETE", _home.Google.Told[^1][..6]);
        Assert.Empty((await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02")).GetProperty("events").EnumerateArray());
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(booker));
        var seen = Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray());
        Assert.Equal(("cancelled", "Something came up"), (Text(seen, "state"), Text(seen, "reason")));
        // Asked again, it's still cancelled, and Google isn't told twice.
        var told = _home.Google.Told.Count;
        Assert.Equal("cancelled", Text(await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { })), "state"));
        Assert.Equal(told, _home.Google.Told.Count);
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/move", new { start = Nine }), HttpStatusCode.BadRequest);
        await ProblemAsync(await booker.GetAsync($"/api/book/manage/{new string('A', 43)}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task What_the_person_does_to_it_in_their_own_calendar_is_what_becomes_of_it()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        _home.Clock.Advance(TimeSpan.FromMinutes(6));

        var json = Assert.Single(_me.Events.Values).Event.DeepClone().AsObject();
        json["start"] = JsonSerializer.SerializeToNode(TestGoogle.At("2027-03-02T15:00:00-08:00"));
        json["end"] = JsonSerializer.SerializeToNode(TestGoogle.At("2027-03-02T16:00:00-08:00"));
        _me.Put(json);
        await LookAsync(host, account);
        Assert.Equal("2027-03-02T23:00:00Z", Text(await Ok(await booker.GetAsync(mine)), "start"));
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(booker));
        Assert.Equal("2027-03-02T23:00:00Z", Text(Assert.Single((await GetAsync(owner, "bookings?from=2027-03-02T12:00:00Z")).EnumerateArray()), "start"));

        _me.Delete(json["id"]!.GetValue<string>());
        await LookAsync(host, account);
        var gone = await Ok(await booker.GetAsync(mine));
        Assert.Equal(("cancelled", "person"), (Text(gone, "state"), Text(gone, "cancelledBy")));

        // Or cancelled from Uncloud, which tells the booker the same way.
        await Ok(await BookAsync(booker, Booking()));
        var booking = (await GetAsync(owner, "bookings")).EnumerateArray().First(each => Text(each, "state") == "booked");
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        await ProblemAsync(await member.PostAsJsonAsync($"/api/calendar/bookings/{Text(booking, "id")}/cancel", new { }), HttpStatusCode.NotFound);
        Assert.Equal("person", Text(await Ok(await owner.PostAsJsonAsync($"/api/calendar/bookings/{Text(booking, "id")}/cancel", new { })), "cancelledBy"));
        Assert.Equal("DELETE", _home.Google.Told[^1][..6]);
    }

    [Fact]
    public async Task Over_CalDAV_its_an_invitation_the_server_can_send_and_moves_and_goes_there_too()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, google: false, dav: true);
        Assert.Contains("Say where", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee" })));
        await TypeAsync(owner, new { where = "address", address = "Blue Bottle; 66 Mint St, San Francisco", invitees = 2 });
        var booker = host.Anonymous();
        Assert.Equal("Blue Bottle; 66 Mint St, San Francisco", Text((await Ok(await booker.GetAsync("/api/book/sam/coffee"))).GetProperty("place"), "text"));
        var booked = await Ok(await BookAsync(booker, Booking(name: "Zoë \"Z\" Park, the third person of that name to have booked this", others: ["dana@example.com"])));
        var (file, (_, body)) = Assert.Single(_family.Events);
        var lines = body.Replace("\r\n ", "", StringComparison.Ordinal).Split("\r\n");
        Assert.Contains("DTSTART:20270301T180000Z", lines);
        Assert.Contains("DTEND:20270301T190000Z", lines);
        Assert.Contains("LOCATION:Blue Bottle\\; 66 Mint St\\, San Francisco", lines);
        Assert.Contains("ORGANIZER;CN=\"Sam\":mailto:someone@icloud.com", lines);
        Assert.Contains("ATTENDEE;CN=\"Zoë Z Park, the third person of that name to have booked this\";CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:lee@example.com", lines);
        const string dana = "ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:dana@example.com";
        Assert.Contains(dana, lines);
        Assert.Contains(lines, line => line.StartsWith("DESCRIPTION:", StringComparison.Ordinal) && line.EndsWith($"/book/manage/{Text(booked, "manage")}", StringComparison.Ordinal));
        Assert.True((await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02")).GetProperty("events")[0].GetProperty("booking").GetBoolean());

        var mine = $"/api/book/manage/{Text(booked, "manage")}";
        await Ok(await booker.PostAsJsonAsync($"{mine}/move", new { start = Nine }));
        body = _family.Events[file].Body;
        Assert.Contains("DTSTART:20270301T170000Z\r\nDTEND:20270301T180000Z\r\n", body);
        Assert.Contains("SEQUENCE:1\r\n", body);
        Assert.DoesNotContain("SEQUENCE:0", body);
        Assert.Contains(dana, body.Replace("\r\n ", "", StringComparison.Ordinal));
        Assert.Equal(Nine, Text(await Ok(await booker.GetAsync(mine)), "start"));
        await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { }));
        Assert.Empty(_family.Events);
    }

    [Fact]
    public async Task A_Meet_Google_wont_make_doesnt_stop_the_booking_and_the_person_is_told()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        async Task<string?> ProblemOfAsync() => (await GetAsync(owner, "meeting-types"))[0].GetProperty("problem").GetString();
        foreach (var (makes, start) in new (bool?, string)[] { (null, Nine), (false, Ten) })
        {
            _home.Google.MakesMeets = makes;
            var booked = await Ok(await BookAsync(booker, Booking(start)));
            Assert.Equal(JsonValueKind.Null, booked.GetProperty("place").GetProperty("text").ValueKind);
            Assert.Contains("didn’t make a Meet", await ProblemOfAsync());
        }
        _home.Google.MakesMeets = true;
        await Ok(await BookAsync(booker, Booking(Eleven)));
        Assert.Null(await ProblemOfAsync());
        Assert.Equal(3, _me.Events.Count);

        // Signed out by Google, there's nothing to be booked, and only the person hears why.
        _home.Google.EndAccess();
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var engine = host.Services.GetService(typeof(CalendarEngine)) as CalendarEngine;
        engine!.Poke(account);
        await Until(() => engine.Status(account)?.State == CalendarCopyState.SignIn, () => "Still signed in");
        Assert.Contains("connected again", await ProblemOfAsync());
        Assert.Equal(JsonValueKind.Null, (await Ok(await booker.GetAsync("/api/book/sam/coffee"))).GetProperty("next").ValueKind);
        Assert.Empty(await TimesAsync(booker, from: "2027-03-08", to: "2027-03-09"));
    }

    [Fact]
    public async Task A_calendar_that_counts_and_hasnt_been_copied_is_why_there_are_no_times_and_the_person_is_told()
    {
        _home.Google.Add("slow@group", "Slow");
        _home.Google.Instead = request => request.Path.Contains("slow", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var type = await TypeAsync(owner);
        Assert.Contains("Slow hasn’t been copied", Text(type, "problem"));
        Assert.Empty(await TimesAsync(host.Anonymous()));
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{(await CalendarsAsync(owner))["Slow"].GetProperty("id").GetInt64()}", new { busy = false }));
        Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, "meeting-types"))[0].GetProperty("problem").ValueKind);
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(host.Anonymous()));
    }

    [Fact]
    public async Task What_a_booker_sends_is_checked()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { where = "phone" });
        var booker = host.Anonymous();
        foreach (var (wrong, said) in new[]
                 {
                     (Booking(name: " \u0007 ", phone: "555 0100"), "your name"), (Booking(name: "Win now https://spam.example", phone: "555 0100"), "web address"),
                     (Booking(email: "lee", phone: "555 0100"), "email address"), (Booking(email: "lee@localhost", phone: "555 0100"), "email address"),
                     (Booking(email: "Lee <lee@example.com>", phone: "555 0100"), "email address"), (Booking(email: "a@b.c,d@e.f", phone: "555 0100"), "email address"),
                     (Booking(email: "lee@example.com\r\nATTENDEE:x", phone: "555 0100"), "email address"), (Booking(), "phone number"), (Booking(phone: "call me"), "phone number"),
                     (Booking("10 o’clock", phone: "555 0100"), "a moment"),
                 })
            Assert.Contains(said, await ProblemAsync(await BookAsync(booker, wrong), HttpStatusCode.BadRequest));
        Assert.Empty(_me.Events);
        // In hours, but between its starts; and outside them.
        foreach (var start in new[] { "2027-03-01T17:30:00Z", "2027-03-02T17:00:00Z", "2027-02-22T17:00:00Z" })
            await ProblemAsync(await BookAsync(booker, Booking(start, phone: "555 0100")), HttpStatusCode.Conflict);
        var booked = await Ok(await BookAsync(booker, Booking(phone: "+1 (555) 010-0199")));
        Assert.Equal(("phone", "+1 (555) 010-0199"), (Text(booked.GetProperty("place"), "kind"), Text(booked.GetProperty("place"), "text")));
        Assert.Equal("+1 (555) 010-0199", Assert.Single(_me.Events.Values).Event["location"]!.GetValue<string>());
    }

    [Fact]
    public async Task One_address_can_book_only_so_many_an_hour_and_ask_so_often_a_minute()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { minutes = 15 });
        var booker = host.Anonymous();
        var times = await TimesAsync(booker);
        Assert.Equal(12, times.Length);
        foreach (var start in times[..5]) await Ok(await BookAsync(booker, Booking(start)));
        // One that's taken doesn't count, and one too many does.
        await ProblemAsync(await BookAsync(booker, Booking(times[0])), HttpStatusCode.Conflict);
        Assert.Contains("a lot of bookings", await ProblemAsync(await BookAsync(booker, Booking(times[6])), HttpStatusCode.TooManyRequests));
        Assert.Equal(5, _me.Events.Count);
        _home.Clock.Advance(TimeSpan.FromMinutes(61));
        await Ok(await BookAsync(booker, Booking(times[6])));

        var refused = 0;
        for (var ask = 0; ask < 61; ask++)
            if ((await booker.GetAsync("/api/book/sam/coffee/times?from=2027-03-01&to=2027-03-02")).StatusCode == HttpStatusCode.TooManyRequests) refused++;
        Assert.InRange(refused, 1, 3);
        _home.Clock.Advance(TimeSpan.FromMinutes(1));
        await TimesAsync(booker);
    }

    [Fact]
    public async Task A_meeting_the_person_makes_repeat_is_nobodys_link_or_button_to_move_or_delete()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        Change(json => json["recurrence"] = new JsonArray("RRULE:FREQ=WEEKLY"));
        var told = _home.Google.Told.Count;

        async Task RefusedAsync()
        {
            foreach (var attempt in new[]
                     {
                         booker.PostAsJsonAsync($"{mine}/cancel", new { }), booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven }),
                         owner.PostAsJsonAsync($"/api/calendar/bookings/{Text((await GetAsync(owner, "bookings"))[0], "id")}/cancel", new { }),
                     })
                Assert.False((await attempt).IsSuccessStatusCode);
            Assert.Equal(told, _home.Google.Told.Count);
            var json = Assert.Single(_me.Events.Values).Event;
            Assert.Equal(("confirmed", "2027-03-01T10:00:00-08:00"), (json["status"]!.GetValue<string>(), json["start"]!["dateTime"]!.GetValue<string>()));
        }

        // Whether or not the copy has heard: the event itself is looked at before anything is done to it.
        await RefusedAsync();
        await LookAsync(host, account);
        await RefusedAsync();
        var shown = await Ok(await booker.GetAsync(mine));
        Assert.Equal(("booked", false, false), (Text(shown, "state"), shown.GetProperty("cancellable").GetBoolean(), shown.GetProperty("movable").GetBoolean()));
    }

    [Fact]
    public async Task Over_CalDAV_too_a_series_is_left_alone_and_a_move_keeps_the_rest_of_the_file()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, google: false, dav: true);
        await TypeAsync(owner, new { where = "address", address = "Mint Plaza" });
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        var file = Assert.Single(_family.Events).Key;

        // Dragged in an app that writes the time zone out in full, ahead of the event.
        string Dragged(string more = "") => _family.Events[file].Body
            .Replace("BEGIN:VEVENT", "BEGIN:VTIMEZONE\r\nTZID:America/Los_Angeles\r\nBEGIN:DAYLIGHT\r\nDTSTART:20070311T020000\r\nTZOFFSETFROM:-0800\r\nTZOFFSETTO:-0700\r\nEND:DAYLIGHT\r\n" +
                                     "BEGIN:STANDARD\r\nDTSTART:20071104T020000\r\nTZOFFSETFROM:-0700\r\nTZOFFSETTO:-0800\r\nEND:STANDARD\r\nEND:VTIMEZONE\r\nBEGIN:VEVENT", StringComparison.Ordinal)
            .Replace("DTSTART:20270301T180000Z", "DTSTART;TZID=America/Los_Angeles:20270301T100000" + more, StringComparison.Ordinal)
            .Replace("SEQUENCE:0", "SEQUENCE:4", StringComparison.Ordinal);
        var plain = _family.Events[file].Body;
        _family.Put(file, Dragged("\r\nRRULE:FREQ=WEEKLY"));
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/cancel", new { }), HttpStatusCode.BadRequest);
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven }));
        Assert.Contains("RRULE:FREQ=WEEKLY", _family.Events[file].Body);

        _family.Put(file, plain);
        _family.Put(file, Dragged());
        await LookAsync(host, (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!);
        await Ok(await booker.PostAsJsonAsync($"{mine}/move", new { start = Eleven }));
        var body = _family.Events[file].Body;
        Assert.Contains("BEGIN:DAYLIGHT\r\nDTSTART:20070311T020000\r\n", body);
        Assert.Contains("SEQUENCE:5\r\nDTSTART:20270301T190000Z\r\nDTEND:20270301T200000Z\r\n", body[body.IndexOf("BEGIN:VEVENT", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("SEQUENCE", body[..body.IndexOf("BEGIN:VEVENT", StringComparison.Ordinal)]);
    }

    [Fact]
    public async Task Sent_again_before_the_copy_has_heard_its_the_same_booking_and_not_a_time_thats_taken()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var (lost, gate) = (false, new TaskCompletionSource());
        _home.Internet.InsteadAsync = async (request, cancellationToken) =>
        {
            // Google can't be asked what's changed until the booking is being sent again.
            if (request.Method == "GET" && request.Path.EndsWith("/events", StringComparison.Ordinal) && lost) await gate.Task.WaitAsync(cancellationToken);
            if (!IsBooking(request) || lost) return null;
            lost = true;
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        var booking = Booking(request: "0123456789abcdef0123");
        await ProblemAsync(await BookAsync(booker, booking), HttpStatusCode.BadRequest);
        var again = BookAsync(booker, booking);
        await Task.Delay(300);
        gate.SetResult();
        Assert.Equal(Ten, Text(await Ok(await again), "start"));
        Assert.Single(_me.Events);
    }

    [Fact]
    public async Task Another_time_chosen_after_something_went_wrong_is_in_place_of_what_may_have_been_booked()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var lost = 0;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (!IsBooking(request) || lost++ > 1) return Task.FromResult<HttpResponseMessage?>(null);
            // The first gets there and the second doesn't; the page is told neither did.
            if (lost == 1) lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        string first = "aaaaaaaaaaaaaaaaaaaa", second = "bbbbbbbbbbbbbbbbbbbb";
        await ProblemAsync(await BookAsync(booker, Booking(Nine, request: first)), HttpStatusCode.BadRequest);
        await ProblemAsync(await BookAsync(booker, Booking(Ten, request: second, instead: [first])), HttpStatusCode.BadRequest);
        await Ok(await BookAsync(booker, Booking(Eleven, instead: [first, second])));
        Assert.Equal("2027-03-01T11:00:00-08:00", Assert.Single(_me.Events.Values, entry => entry.Event["status"]!.GetValue<string>() == "confirmed").Event["start"]!["dateTime"]!.GetValue<string>());
        Assert.Equal([Nine, Ten], await TimesAsync(booker));
        Assert.Equal(["cancelled", "booked"], (await GetAsync(owner, "bookings")).EnumerateArray().Select(each => Text(each, "state")));
    }

    [Fact]
    public async Task A_refusal_doesnt_forget_what_may_have_been_booked_before_it_and_counts_as_much_as_a_booking()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner, new { minutes = 15 });
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        var tries = 0;
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (!IsBooking(request)) return Task.FromResult<HttpResponseMessage?>(null);
            if (tries++ > 0) return Task.FromResult<HttpResponseMessage?>(TestGoogle.Error(HttpStatusCode.BadRequest, "invalid", "Invalid attendee email."));
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        var booking = Booking(request: "0123456789abcdef0123");
        await ProblemAsync(await BookAsync(booker, booking), HttpStatusCode.BadRequest);
        var remote = Assert.Single(_me.Events.Keys);
        _home.Google.Instead = request => request.Method == "GET" && request.Path.EndsWith($"/events/{remote}", StringComparison.Ordinal)
            ? TestGoogle.Error(HttpStatusCode.Forbidden, "forbidden", "The event cannot be read.")
            : null;
        await ProblemAsync(await BookAsync(booker, booking), HttpStatusCode.BadRequest);
        _home.Google.Instead = null;
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        await LookAsync(host, account);
        Assert.Equal((Ten, "booked"), (Text((await GetAsync(owner, "bookings"))[0], "start"), Text((await GetAsync(owner, "bookings"))[0], "state")));

        // Asking Google to email one address after another that it won't take is stopped as booking would be.
        for (var refused = 0; refused < 3; refused++) await ProblemAsync(await BookAsync(booker, Booking(Eleven)), HttpStatusCode.BadRequest);
        await ProblemAsync(await BookAsync(booker, Booking(Eleven)), HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Moved_to_another_of_the_persons_calendars_or_connected_again_its_the_same_booking()
    {
        var side = _home.Google.Add("side@group", "Side");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        var json = Assert.Single(_me.Events.Values).Event.DeepClone().AsObject();
        _me.Delete(json["id"]!.GetValue<string>());
        side.Put(json);
        await LookAsync(host, account);
        var shown = await Ok(await booker.GetAsync(mine));
        Assert.Equal(("booked", true), (Text(shown, "state"), shown.GetProperty("cancellable").GetBoolean()));

        // Disconnected, there's nothing the booker can do here, and nothing that pretends otherwise.
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        shown = await Ok(await booker.GetAsync(mine));
        Assert.Equal(("booked", false), (Text(shown, "state"), shown.GetProperty("cancellable").GetBoolean()));
        Assert.Contains("Ask Sam", await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/cancel", new { }), HttpStatusCode.BadRequest));

        side.Delete(json["id"]!.GetValue<string>());
        _me.Put(json);
        await _home.ConnectGoogleAsync(host, owner);
        var listed = Assert.Single((await GetAsync(owner, "events?from=2027-03-01&to=2027-03-02")).GetProperty("events").EnumerateArray());
        Assert.True(listed.GetProperty("booking").GetBoolean());
        var whole = await GetAsync(owner, $"events/{Text(listed, "id")}");
        Assert.Equal("Lee Park", Text(whole.GetProperty("booked"), "name"));
        Assert.DoesNotContain("/book/manage/", whole.GetRawText());
        Assert.Equal("cancelled", Text(await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { })), "state"));
        Assert.Equal("DELETE", _home.Google.Told[^1][..6]);
    }

    [Fact]
    public async Task A_cancelling_whose_answer_is_lost_is_still_whoever_did_its()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        _home.Internet.InsteadAsync = (request, _) =>
        {
            if (request.Method != "DELETE") return Task.FromResult<HttpResponseMessage?>(null);
            lock (_home.Google) _home.Google.Answer(request);
            throw new HttpRequestException("Cut off");
        };
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/cancel", new { reason = "Unwell" }), HttpStatusCode.BadRequest);
        await LookAsync(host, account);
        var shown = await Ok(await booker.GetAsync(mine));
        Assert.Equal(("cancelled", "booker", "Unwell"), (Text(shown, "state"), Text(shown, "cancelledBy"), Text(shown, "reason")));
    }

    [Fact]
    public async Task A_Meet_made_late_is_there_once_it_is_and_a_whole_day_is_that_day()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        await TypeAsync(owner);
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        _home.Google.MeetsLate = true;
        var booked = await Ok(await BookAsync(booker, Booking()));
        Assert.Equal(JsonValueKind.Null, booked.GetProperty("place").GetProperty("text").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, "meeting-types"))[0].GetProperty("problem").ValueKind);
        var mine = $"/api/book/manage/{Text(booked, "manage")}";
        Change(json => json["hangoutLink"] = "https://meet.google.com/xyz-late");
        await LookAsync(host, account);
        Assert.Equal("https://meet.google.com/xyz-late", Text((await Ok(await booker.GetAsync(mine))).GetProperty("place"), "text"));
        Assert.Contains("LOCATION:https://meet.google.com/xyz-late", await (await booker.GetAsync($"{mine}/calendar")).Content.ReadAsStringAsync());

        _home.Clock.Advance(TimeSpan.FromMinutes(6));
        Change(json =>
        {
            json["start"] = JsonSerializer.SerializeToNode(TestGoogle.Day("2027-03-08"));
            json["end"] = JsonSerializer.SerializeToNode(TestGoogle.Day("2027-03-09"));
        });
        await LookAsync(host, account);
        // From midnight in Los Angeles, where the meeting was to be.
        Assert.Equal("2027-03-08T08:00:00Z", Text(await Ok(await booker.GetAsync(mine)), "start"));
    }

    [Fact]
    public async Task A_calls_address_is_only_for_whoever_books_however_its_typed_and_a_name_is_what_the_person_is_called()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        var type = await TypeAsync(owner, new { where = "address", address = "zoom.us/j/123456789?pwd=secret" });
        Assert.Equal("https://zoom.us/j/123456789?pwd=secret", Text(type, "address"));
        var booker = host.Anonymous();
        foreach (var address in new[] { null, "Zoom: zoom.us/j/123456789?pwd=secret", "Join at https://zoom.us/j/123456789?pwd=secret please" })
        {
            if (address is not null) await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(type, "id")}", new { address }));
            foreach (var page in new[] { "sam", "sam/coffee" })
            {
                var shown = (await Ok(await booker.GetAsync($"/api/book/{page}"))).GetRawText();
                Assert.DoesNotContain("secret", shown);
                Assert.Contains("\"kind\":\"video\"", shown);
            }
        }
        // Once it's booked, they have all of it.
        Assert.Contains("pwd=secret", Text((await Ok(await BookAsync(booker, Booking()))).GetProperty("place"), "text"));
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/meeting-types/{Text(type, "id")}", new { address = "Café 5/6, Mint Plaza" }));
        Assert.Equal("Café 5/6, Mint Plaza", Text((await Ok(await booker.GetAsync("/api/book/sam/coffee"))).GetProperty("place"), "text"));

        var id = (await owner.GetFromJsonAsync<JsonElement>("/api/users"))[0].GetProperty("id").GetString();
        await Ok(await owner.PatchAsJsonAsync($"/api/users/{id}", new { displayName = "Sam Rivera" }));
        Assert.Equal("Sam Rivera", Text(await Ok(await booker.GetAsync("/api/book/sam")), "with"));
    }

    [Fact]
    public async Task Bookers_see_the_name_each_person_says_to_call_them_wherever_they_see_one()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        async Task<string> NamedAsync(object name) => Text(await Ok(await owner.PutAsJsonAsync("/api/calendar/name", name)), "shown");

        // Their account is called what they sign in with, so there's nothing to call them until they have a link.
        Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, "name")).GetProperty("shown").ValueKind);
        Assert.Equal("Samrivera", await NamedAsync(new { name = "samrivera" }));
        // Said again with another link, it's theirs from then on, and not the new link's.
        Assert.Equal("Samrivera", await NamedAsync(new { name = "samr", shown = "Samrivera" }));
        Assert.Equal("Sam Rivera", await NamedAsync(new { name = "samrivera", shown = " Sam \n Rivera " }));

        await TypeAsync(owner);
        var booker = host.Anonymous();
        var booked = await Ok(await BookAsync(booker, Booking(), "samrivera/coffee"));
        Assert.Equal("Sam Rivera", Text(booked, "with"));
        foreach (var page in new[] { "samrivera", "samrivera/coffee", $"manage/{Text(booked, "manage")}" })
            Assert.Equal("Sam Rivera", Text(await Ok(await booker.GetAsync($"/api/book/{page}")), "with"));
        Assert.Contains("SUMMARY:Coffee – Sam Rivera", await booker.GetStringAsync($"/api/book/manage/{Text(booked, "manage")}/calendar"));

        // Another link leaves it be, and nothing is changed by a link they can't have.
        Assert.Equal("Sam Rivera", await NamedAsync(new { name = "sam" }));
        await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "Not a link", shown = "Samuel" }), HttpStatusCode.BadRequest);
        Assert.Contains("100", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "samuel", shown = new string('a', 101) }), HttpStatusCode.BadRequest));
        var now = await GetAsync(owner, "name");
        Assert.Equal(("sam", "Sam Rivera"), (Text(now, "name"), Text(now, "shown")));

        // It's kept whatever their account is called, until it's the same, or nothing: then they're called what that is.
        var id = (await owner.GetFromJsonAsync<JsonElement>("/api/users"))[0].GetProperty("id").GetString();
        async Task CallAsync(string displayName) => await Ok(await owner.PatchAsJsonAsync($"/api/users/{id}", new { displayName }));
        await CallAsync("Samantha Rivera");
        Assert.Equal("Sam Rivera", Text(await GetAsync(owner, "name"), "shown"));
        Assert.Equal("Samantha Rivera", await NamedAsync(new { name = "sam", shown = "Samantha Rivera" }));
        await CallAsync("S. Rivera");
        Assert.Equal("S. Rivera", Text(await GetAsync(owner, "name"), "shown"));
        Assert.Equal("Sam", await NamedAsync(new { name = "sam", shown = "Sam" }));
        Assert.Equal("S. Rivera", await NamedAsync(new { name = "sam", shown = " " }));
        // However long that is, and whatever spaces are in it: it's only what they say themselves that has to be short.
        var account = new string('S', 60) + "  " + new string('R', 60);
        await CallAsync(account);
        Assert.Equal(account, await NamedAsync(new { name = "samuel", shown = account }));
        await CallAsync("Sam Rivera");
        Assert.Equal("Sam Rivera", Text(await GetAsync(owner, "name"), "shown"));
    }

    [Fact]
    public void Addresses_that_are_all_one_persons_are_counted_as_one()
    {
        static string From(string address) => BookingLimits.From(IPAddress.Parse(address));
        Assert.Equal(From("2001:db8:1:2::1"), From("2001:db8:1:2:ffff:1234:5678:9abc"));
        Assert.NotEqual(From("2001:db8:1:2::1"), From("2001:db8:1:3::1"));
        Assert.Equal("192.0.2.7", From("::ffff:192.0.2.7"));
        Assert.NotEqual(From("192.0.2.7"), From("192.0.2.8"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_provider_that_omits_the_event_tag_cannot_cancel_the_booking(bool google)
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, google: google, dav: !google);
        await TypeAsync(owner, new { where = "address", address = "Mint Plaza" });
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        if (google)
        {
            var json = Assert.Single(_me.Events.Values).Event.DeepClone().AsObject();
            json.Remove("etag");
            _me.Put(json);
        }
        else
        {
            var entry = Assert.Single(_family.Events);
            _family.Events[entry.Key] = ("", entry.Value.Body);
        }

        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/cancel", new { }), HttpStatusCode.BadRequest);
        Assert.DoesNotContain(_home.Internet.Requests, request => request.Method == "DELETE");
        Assert.Equal("booked", Text(await Ok(await booker.GetAsync(mine)), "state"));
    }

    [Fact]
    public async Task Made_to_repeat_at_the_very_moment_its_cancelled_the_series_is_left_alone()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, dav: true);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var mine = $"/api/book/manage/{Text(await Ok(await BookAsync(booker, Booking())), "manage")}";
        var once = true;
        _home.Google.Instead = request =>
        {
            // Between its being read and its being deleted.
            if (request.Method == "DELETE" && once)
            {
                once = false;
                Change(json => json["recurrence"] = new JsonArray("RRULE:FREQ=WEEKLY"));
            }
            return null;
        };
        await ProblemAsync(await booker.PostAsJsonAsync($"{mine}/cancel", new { }), HttpStatusCode.BadRequest);
        Assert.False(once);
        Assert.Equal("confirmed", Assert.Single(_me.Events.Values).Event["status"]!.GetValue<string>());
        Assert.DoesNotContain(_home.Google.Told, told => told.StartsWith("DELETE", StringComparison.Ordinal));

        // Changed only in some other way, it's read again, and cancelled as it is now.
        Change(json => json.Remove("recurrence"));
        once = true;
        _home.Google.Instead = request =>
        {
            if (request.Method == "DELETE" && once)
            {
                once = false;
                Change(json => json["summary"] = "Coffee, outside");
            }
            return null;
        };
        Assert.Equal("cancelled", Text(await Ok(await booker.PostAsJsonAsync($"{mine}/cancel", new { })), "state"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Put_off_for_weeks_in_another_calendar_its_still_coming_up_and_still_takes_its_place(bool google)
    {
        var side = _home.Google.Add("side@group", "Side");
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, google: google, dav: !google);
        await TypeAsync(owner, google ? new { most = 1 } : new { most = 1, where = "address", address = "Mint Plaza" });
        var account = (await GetAsync(owner, "accounts"))[0].GetProperty("id").GetString()!;
        var booker = host.Anonymous();
        await Ok(await BookAsync(booker, Booking()));
        if (google)
        {
            var json = Assert.Single(_me.Events.Values).Event.DeepClone().AsObject();
            _me.Delete(json["id"]!.GetValue<string>());
            json["start"] = JsonSerializer.SerializeToNode(TestGoogle.At("2027-03-22T10:00:00-07:00"));
            json["end"] = JsonSerializer.SerializeToNode(TestGoogle.At("2027-03-22T11:00:00-07:00"));
            side.Put(json);
        }
        else
        {
            var (file, (_, body)) = Assert.Single(_family.Events);
            _family.Delete(file);
            home.Put(file, body.Replace("20270301T180000Z", "20270322T170000Z", StringComparison.Ordinal).Replace("20270301T190000Z", "20270322T180000Z", StringComparison.Ordinal));
        }
        // Long after it was first to be.
        _home.Clock.Advance(TimeSpan.FromDays(9));
        await LookAsync(host, account);
        var coming = Assert.Single((await GetAsync(owner, "bookings")).EnumerateArray());
        Assert.Equal(("2027-03-22T17:00:00Z", "booked"), (Text(coming, "start"), Text(coming, "state")));
        // The one a day there is.
        Assert.Empty(await TimesAsync(booker, from: "2027-03-22", to: "2027-03-23"));
        Assert.Equal(3, (await TimesAsync(booker, from: "2027-03-15", to: "2027-03-16")).Length);
    }

    [Fact]
    public async Task One_event_its_server_cant_give_doesnt_stop_every_booking()
    {
        _family.Put("odd.ics", TestCalDav.Event("odd", ":20270305T170000Z", "Odd", "DTEND:20270305T180000Z"));
        _home.Dav.Broken.Add("odd.ics");
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, dav: true);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        // The rest of that calendar was read, and what's in it still counts.
        _family.Put("new.ics", TestCalDav.Event("new", ":20270301T170000Z", "Just now", "DTEND:20270301T173000Z"));
        await ProblemAsync(await BookAsync(booker, Booking(Nine)), HttpStatusCode.Conflict);
        await Ok(await BookAsync(booker, Booking(Ten)));
    }

    [Fact]
    public async Task While_a_calendar_that_counts_cant_be_known_nothing_is_offered_that_couldnt_be_booked_and_the_person_is_told()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host, dav: true);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var account = (await GetAsync(owner, "accounts")).EnumerateArray().First(each => Text(each, "provider") == "icloud").GetProperty("id").GetString()!;
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(booker));
        _home.Dav.Password = "changed";
        var engine = (CalendarEngine)host.Services.GetService(typeof(CalendarEngine))!;
        engine.Poke(account);
        await Until(() => engine.Status(account)?.State == CalendarCopyState.SignIn, () => $"{engine.Status(account)?.State}");
        Assert.Empty(await TimesAsync(booker));
        Assert.Contains("has to be connected again", (await GetAsync(owner, "meeting-types"))[0].GetProperty("problem").GetString());
    }

    [Fact]
    public async Task A_calendar_long_unread_offers_nothing_and_one_that_has_recovered_isnt_waited_out()
    {
        await using var host = _home.Host(retryAtMost: TimeSpan.FromMinutes(10));
        var owner = await OwnerAsync(host, dav: true);
        await TypeAsync(owner);
        var booker = host.Anonymous();
        var accounts = (await GetAsync(owner, "accounts")).EnumerateArray().ToDictionary(each => Text(each, "provider"), each => Text(each, "id"));
        var engine = (CalendarEngine)host.Services.GetService(typeof(CalendarEngine))!;
        _home.Dav.Instead = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        engine.Poke(accounts["icloud"]);
        // Long enough for it to be left for seconds at a time.
        await Until(() => engine.Status(accounts["icloud"])!.Failures >= 7, () => "Still trying");
        // A blip is nothing to the page: what's offered is checked as it's booked.
        Assert.Equal([Nine, Ten, Eleven], await TimesAsync(booker));
        _home.Dav.Instead = null;
        // Not the very moment it went wrong, which it's always left for.
        await Task.Delay(300);
        await Ok(await BookAsync(booker, Booking(Ten)));

        _home.Dav.Instead = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        _home.Clock.Advance(TimeSpan.FromHours(3));
        await LookAsync(host, accounts["google"]);
        Assert.Empty(await TimesAsync(booker));
        Assert.Contains("Family hasn’t been readable for a while", (await GetAsync(owner, "meeting-types"))[0].GetProperty("problem").GetString());
    }

    [Fact]
    public async Task A_booking_can_have_a_call_of_Unclouds_own_whose_link_is_in_the_invitation_and_goes_with_it()
    {
        await using var host = _home.Host();
        var owner = await OwnerAsync(host);
        Assert.Contains("aren’t turned on", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", where = "call" })));
        await Ok(await owner.PutAsJsonAsync("/api/host/calls", new { on = true }));
        await TypeAsync(owner, new { where = "call" });
        var booker = host.Anonymous();
        var place = (await Ok(await booker.GetAsync("/api/book/sam/coffee"))).GetProperty("place");
        Assert.Equal("call", Text(place, "kind"));
        Assert.Equal(JsonValueKind.Null, place.GetProperty("text").ValueKind);

        var booking = Booking();
        var booked = await Ok(await BookAsync(booker, booking));
        var link = Text(booked.GetProperty("place"), "text");
        Assert.Matches("^http://localhost/call/[A-Za-z0-9_-]{22}$", link);
        Assert.Equal(link, (string?)Assert.Single(_me.Events.Values).Event["location"]);
        // Sent again, it's the same call.
        Assert.Equal(link, Text((await Ok(await BookAsync(booker, booking))).GetProperty("place"), "text"));
        var at = $"/api/call/at/{link.Split('/')[^1]}";
        Assert.Equal("Coffee – Lee Park", Text(await Ok(await booker.GetAsync(at)), "title"));

        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{Text(booked, "manage")}/cancel", new { }));
        Assert.Equal(HttpStatusCode.NotFound, (await booker.GetAsync(at)).StatusCode);
        await Ok(await owner.PutAsJsonAsync("/api/host/calls", new { on = false }));
        Assert.Contains("turned off", (await Ok(await owner.GetAsync("/api/calendar/meeting-types")))[0].GetProperty("problem").GetString());
    }
}
