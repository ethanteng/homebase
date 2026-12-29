using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Calendar;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using Homebase.Tests.Mail;
using MimeKit;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Guests of events of the person's own calendar, through the API: emailed from the person's own Mail account and heard
/// from in it, or, at home, with the event in their own calendar. It's the first of March 2027, at four in the morning in
/// Los Angeles.
/// </summary>
public sealed class GuestsTests : IAsyncDisposable
{
    private const string Here = "America/Los_Angeles";

    private readonly CalendarHousehold _home = new();
    private readonly TestMailServer _mail = new();

    public GuestsTests() => At("2027-03-01T12:00:00Z");

    public async ValueTask DisposeAsync()
    {
        await _mail.DisposeAsync();
        await _home.DisposeAsync();
    }

    private void At(string moment) => _home.Clock.Advance(DateTimeOffset.Parse(moment) - _home.Clock.GetUtcNow());

    private TestHost Host() => _home.Host(mail: new MailOptions
    {
        PinnedCertificates = [_mail.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        SentSettle = TimeSpan.FromMilliseconds(300),
    });

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;

    /// <summary>The owner, with Calendar, and Mail with an account at the stand-in server.</summary>
    private async Task<HttpClient> OwnerWithMailAsync(TestHost host)
    {
        var owner = await _home.OwnerAsync(host);
        await TestHost.TurnMailAsync(owner, "owner", on: true);
        var response = await owner.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = _mail.Address, password = _mail.Password, provider = "custom",
            imap = new { host = "127.0.0.1", port = _mail.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = _mail.SmtpPort, security = "starttls" },
        });
        response.EnsureSuccessStatusCode();
        await MailCopyTests.PassesAsync(host, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!, 1);
        return owner;
    }

    private static object Dinner(object[] guests, string? from = null) => new
    {
        title = "Dinner with the Parks", allDay = false, start = "2027-03-06T18:00", end = "2027-03-06T20:00", zone = Here, location = "22 Cedar Ln",
        notes = "Dana’s bringing dessert.", reminders = new[] { 60 }, guests, from,
    };

    private static async Task<JsonElement> AddAsync(HttpClient client, object draft) => await Ok(await client.PostAsJsonAsync($"/api/calendar/events?zone={Here}", draft));
    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string id, object draft) => client.PatchAsJsonAsync($"/api/calendar/events/{id}?zone={Here}", draft);
    private static Task<JsonElement> EventAsync(HttpClient client, string id) => GetAsync(client, $"events/{id}?zone={Here}");

    /// <summary>What's been emailed, as "method to: subject", in the order it went, waiting until there are so many.</summary>
    private async Task<IReadOnlyList<(string Method, string To, string Subject, string Ics, MimeMessage Message)>> SentAsync(int count)
    {
        await Until(() => _mail.Sent.Count >= count, () => $"Only {_mail.Sent.Count} of {count} were sent.");
        await Task.Delay(300);
        return [.. _mail.Sent.Select(raw =>
        {
            var message = MimeMessage.Load(new MemoryStream(raw));
            var calendar = message.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar"));
            return (calendar.ContentType.Parameters["method"]!, message.To.Mailboxes.Single().Address, message.Subject!, calendar.Text!, message);
        })];
    }

    /// <summary>What it was made with is the last thing an email says, in words and in HTML, and never in the event itself.</summary>
    private static void Made(string with, MimeMessage message)
    {
        Assert.EndsWith($"\n\n{with} Uncloud · uncloud.life", message.TextBody!.ReplaceLineEndings("\n").TrimEnd());
        Assert.EndsWith($">{with} <strong>Uncloud</strong> · <a href=\"https://www.uncloud.life/\" style=\"color: #4f5766\">uncloud.life</a></p></div>", message.HtmlBody!.TrimEnd());
        Assert.DoesNotContain("uncloud.life", message.BodyParts.OfType<TextPart>().Single(part => part.ContentType.IsMimeType("text", "calendar")).Text);
    }

    private static string[] Answers(JsonElement whole) =>
        [.. whole.GetProperty("guests").EnumerateArray().Select(guest => $"{(guest.GetProperty("name").ValueKind == JsonValueKind.String ? Text(guest, "name") : Text(guest, "email"))} {Text(guest, "answer")}")];

    [Fact]
    public async Task Guests_are_invited_from_the_persons_own_mail_and_told_what_changes()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var made = await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net", name = "Dana Park" }, new { email = "Jordan Park <jordan@parkfamily.net>" }]));
        var id = Text(made, "id");
        Assert.Equal(["owner accepted", "Dana Park none", "Jordan Park none"], Answers(made));

        var sent = await SentAsync(2);
        Assert.Equal([("REQUEST", "dana@parkfamily.net"), ("REQUEST", "jordan@parkfamily.net")], sent.Select(each => (each.Method, each.To)).Order());
        var first = sent[0];
        Assert.Equal("Invitation: Dinner with the Parks, Sat, Mar 6, 6:00 PM", first.Subject);
        Assert.Equal(_mail.Address, first.Message.From.Mailboxes.Single().Address);
        Assert.Contains("owner has invited you to Dinner with the Parks.", first.Message.TextBody);
        Assert.Contains("6:00 PM – 8:00 PM (Los Angeles time)", first.Message.TextBody);
        Made("Sent with", first.Message);
        Assert.Contains("METHOD:REQUEST", first.Ics);
        Assert.Contains($"ORGANIZER;CN=\"owner\":mailto:{_mail.Address}", first.Ics);
        Assert.Contains("BEGIN:VTIMEZONE", first.Ics);
        Assert.DoesNotContain("X-UNCLOUD", first.Ics);
        Assert.DoesNotContain("VALARM", first.Ics);
        Assert.Single(first.Message.Attachments, part => part.ContentType.MimeType == "application/ics");

        // Their reminders are nothing to them, and nor is how it's kept.
        await Ok(await ChangeAsync(owner, id, new { reminders = new[] { 10 }, busy = false }));
        // Changed without telling them, nobody's told; with, everybody; whoever's new is invited, and whoever's gone told it's off.
        await Ok(await ChangeAsync(owner, id, new { location = "24 Cedar Ln", tell = false }));
        await Task.Delay(500);
        Assert.Equal(2, _mail.Sent.Count);
        await Ok(await ChangeAsync(owner, id, new { allDay = false, start = "2027-03-06T19:00", end = "2027-03-06T21:00", zone = Here,
            guests = new object[] { new { email = "dana@parkfamily.net" }, new { email = "jo@lindqvist.co" } } }));
        sent = await SentAsync(5);
        Assert.Equal([("CANCEL", "jordan@parkfamily.net", "Cancelled: Dinner with the Parks, Sat, Mar 6, 6:00 PM"),
            ("REQUEST", "dana@parkfamily.net", "Updated invitation: Dinner with the Parks, Sat, Mar 6, 7:00 PM"),
            ("REQUEST", "jo@lindqvist.co", "Invitation: Dinner with the Parks, Sat, Mar 6, 7:00 PM")],
            sent.Skip(2).Select(each => (each.Method, each.To, each.Subject)).Order());
        Assert.Contains("SEQUENCE:2", sent.Skip(2).Single(each => each.To == "dana@parkfamily.net").Ics);
        Assert.Contains("STATUS:CANCELLED", sent.Skip(2).Single(each => each.Method == "CANCEL").Ics);
        Assert.All(sent, each => Made("Sent with", each.Message));
        // Dana is still Dana by name, and Jo, who wasn't named, is their address.
        Assert.Equal(["owner accepted", "Dana Park none", "jo@lindqvist.co none"], Answers(await EventAsync(owner, id)));

        // Deleted, it's off for everybody, as one that's been isn't.
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{id}?zone={Here}"));
        sent = await SentAsync(7);
        Assert.Equal([("CANCEL", "dana@parkfamily.net"), ("CANCEL", "jo@lindqvist.co")], sent.Skip(5).Select(each => (each.Method, each.To)).Order());
        var past = Text(await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net" }])), "id");
        await SentAsync(8);
        At("2027-03-07T12:00:00Z");
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{past}?zone={Here}"));
        await Task.Delay(500);
        Assert.Equal(8, _mail.Sent.Count);
    }

    /// <summary>An answer to the dinner, as Google Calendar sends one, from whoever for whichever guest.</summary>
    private MimeMessage DinnerReply(string uid, string from, string attendee, string answer, string stamp)
    {
        var calendar = new TextPart("calendar")
        {
            Text = $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Google Inc//Google Calendar 70.9054//EN\r\nMETHOD:REPLY\r\nBEGIN:VEVENT\r\nUID:{uid}\r\n" +
                   $"DTSTAMP:{stamp}\r\nDTSTART:20270307T020000Z\r\nORGANIZER:mailto:{_mail.Address}\r\nATTENDEE;PARTSTAT={answer}:mailto:{attendee}\r\nSEQUENCE:0\r\n" +
                   "END:VEVENT\r\nEND:VCALENDAR\r\n",
        };
        calendar.ContentType.Parameters.Add("method", "REPLY");
        var message = new MimeMessage { Subject = $"Accepted: Dinner with the Parks", Date = DateTimeOffset.UtcNow };
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(_mail.Address));
        message.Body = new MultipartAlternative { new TextPart("plain") { Text = "Accepted" }, calendar };
        return message;
    }

    private static string UidOf(string ics) => ics.ReplaceLineEndings("\n").Split('\n').First(line => line.StartsWith("UID:", StringComparison.Ordinal))[4..];

    [Fact]
    public async Task What_guests_answer_in_their_mail_is_in_the_event_and_only_from_them()
    {
        _mail.AddFolder("Junk", "\\Junk");
        _mail.AddFolder("All Mail", "\\All");
        _mail.AddFolder("Trash", "\\Trash");
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var id = Text(await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net", name = "Dana Park" }, new { email = "jordan@parkfamily.net" }])), "id");
        var invitation = (await SentAsync(2))[0].Ics;
        var uid = invitation.ReplaceLineEndings("\n").Split('\n').First(line => line.StartsWith("UID:", StringComparison.Ordinal))[4..];

        MimeMessage Reply(string from, string attendee, string answer, string stamp) => DinnerReply(uid, from, attendee, answer, stamp);
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "dana@parkfamily.net", "ACCEPTED", "20270301T120500Z"));
        // Somebody else can't answer for Jordan, nor an answer from before one that's been heard change it back.
        _mail.Deliver("INBOX", Reply("mallory@example.com", "jordan@parkfamily.net", "DECLINED", "20270301T120600Z"));
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "dana@parkfamily.net", "DECLINED", "20270301T120000Z"));
        // Quarantined replies are kept as mail, without applying their calendar changes.
        _mail.Deliver(Reply("dana@parkfamily.net", "dana@parkfamily.net", "DECLINED", "20270301T120800Z"), "Junk", "All Mail");
        _mail.Deliver(Reply("dana@parkfamily.net", "dana@parkfamily.net", "DECLINED", "20270301T120900Z"), "Trash", "All Mail");
        await Until(() => _mail.BodyBytesServed > 0, () => "The copy has not fetched any message bodies.");
        var account = host.Services.GetRequiredService<MailAccountStore>().Active().Single();
        var mail = host.Services.GetRequiredService<MailEngine>();
        var passes = mail.Status(account.Id)!.Passes;
        mail.Poke(account.Id);
        await MailCopyTests.PassesAsync(host, account.Id, passes + 1);
        // Nor one the server it came to says isn't from them, whatever it says below that.
        var forged = Reply("dana@parkfamily.net", "dana@parkfamily.net", "DECLINED", "20270301T120650Z");
        forged.Headers.Insert(0, new Header("Authentication-Results", "mx.riverastudio.com; dkim=none; spf=fail smtp.mailfrom=parkfamily.net; dmarc=fail header.from=parkfamily.net"));
        forged.Headers.Add("Authentication-Results", "mx.parkfamily.net; dkim=pass; spf=pass; dmarc=pass");
        _mail.Deliver("INBOX", forged);
        _mail.Deliver("INBOX", Reply("jordan@parkfamily.net", "jordan@parkfamily.net", "TENTATIVE", "20270301T120700Z"));
        await Until(() => Answers(EventAsync(owner, id).Result).Contains("jordan@parkfamily.net tentative"), () => string.Join(", ", Answers(EventAsync(owner, id).Result)));
        Assert.Equal(["owner accepted", "Dana Park accepted", "jordan@parkfamily.net tentative"], Answers(await EventAsync(owner, id)));
    }

    /// <summary>
    /// A decline that comes to Junk or Trash, and so to All Mail, which holds both as Proton's does, while the copy is part
    /// way through reading the folders: as the folder named is opened, before it's read.
    /// </summary>
    [Theory]
    [InlineData("Junk", "All Mail")]
    [InlineData("Junk", "Junk")]
    [InlineData("Trash", "All Mail")]
    [InlineData("Trash", "Trash")]
    public async Task A_reply_that_comes_to_junk_or_trash_while_the_copy_is_reading_isnt_heard(string into, string opening)
    {
        // Listed with Junk before All Mail, and Trash after it.
        _mail.AddFolder("Junk", "\\Junk");
        _mail.AddFolder("All Mail", "\\All");
        _mail.AddFolder("Trash", "\\Trash");
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var id = Text(await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net", name = "Dana Park" }])), "id");
        var uid = UidOf((await SentAsync(1))[0].Ics);
        _mail.Deliver("INBOX", DinnerReply(uid, "dana@parkfamily.net", "dana@parkfamily.net", "ACCEPTED", "20270301T120500Z"));
        await Until(() => Answers(EventAsync(owner, id).Result).Contains("Dana Park accepted"), () => string.Join(", ", Answers(EventAsync(owner, id).Result)));

        var account = host.Services.GetRequiredService<MailAccountStore>().Active().Single();
        var mail = host.Services.GetRequiredService<MailEngine>();
        var served = _mail.BodyBytesServed;
        var came = 0;
        _mail.Opening = name =>
        {
            if (name == opening && Interlocked.Exchange(ref came, 1) == 0)
                _mail.Deliver(DinnerReply(uid, "dana@parkfamily.net", "dana@parkfamily.net", "DECLINED", "20270301T120800Z"), into, "All Mail");
        };
        var passes = mail.Status(account.Id)!.Passes;
        mail.Poke(account.Id);
        await Until(() => came == 1, () => $"{opening} was never read.");
        await MailCopyTests.PassesAsync(host, account.Id, passes + 1);
        // The next look reads every folder after it came, and downloads it.
        passes = mail.Status(account.Id)!.Passes;
        mail.Poke(account.Id);
        await MailCopyTests.PassesAsync(host, account.Id, passes + 1);
        // Mail in Trash isn't downloaded at all; mail in Junk is, and is kept as mail.
        if (into == "Junk") Assert.True(_mail.BodyBytesServed > served, "The decline was never downloaded.");
        Assert.Equal(["owner accepted", "Dana Park accepted"], Answers(await EventAsync(owner, id)));
    }

    [Fact]
    public async Task An_answer_to_one_time_is_that_times_and_the_same_answer_again_is_newer_than_one_from_between()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        await AddAsync(owner, new { title = "Lesson", allDay = false, start = "2027-03-08T09:00", end = "2027-03-08T10:00", zone = Here, repeat = "FREQ=WEEKLY;BYDAY=MO",
            guests = new[] { new { email = "dana@parkfamily.net" }, new { email = "jo@lindqvist.co" } } });
        var uid = (await SentAsync(2))[0].Ics.ReplaceLineEndings("\n").Split('\n').First(line => line.StartsWith("UID:", StringComparison.Ordinal))[4..];
        // One time of it moved, so it's a part of its own to be answered.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, "Lesson", "2027-03-15"),
            new { allDay = false, start = "2027-03-15T10:00", end = "2027-03-15T11:00", zone = Here, which = "one", tell = false }));

        MimeMessage Reply(string from, string answer, string stamp, string? time = null)
        {
            var calendar = new TextPart("calendar")
            {
                Text = $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Apple Inc.//iPhone OS 27//EN\r\nMETHOD:REPLY\r\nBEGIN:VEVENT\r\nUID:{uid}\r\n" +
                       (time is null ? "" : $"RECURRENCE-ID;TZID=America/Los_Angeles:{time}\r\n") +
                       $"DTSTAMP:{stamp}\r\nDTSTART;TZID=America/Los_Angeles:20270308T090000\r\nORGANIZER:mailto:{_mail.Address}\r\nATTENDEE;PARTSTAT={answer}:mailto:{from}\r\n" +
                       "END:VEVENT\r\nEND:VCALENDAR\r\n",
            };
            calendar.ContentType.Parameters.Add("method", "REPLY");
            var message = new MimeMessage { Subject = "Re: Lesson", Date = DateTimeOffset.UtcNow };
            message.From.Add(MailboxAddress.Parse(from));
            message.To.Add(MailboxAddress.Parse(_mail.Address));
            message.Body = new MultipartAlternative { new TextPart("plain") { Text = answer }, calendar };
            return message;
        }
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "DECLINED", "20270301T120000Z", time: "20270315T090000"));
        // Accepted, accepted again, and a decline from between the two that comes last.
        _mail.Deliver("INBOX", Reply("jo@lindqvist.co", "ACCEPTED", "20270301T120000Z"));
        _mail.Deliver("INBOX", Reply("jo@lindqvist.co", "ACCEPTED", "20270301T120200Z"));
        _mail.Deliver("INBOX", Reply("jo@lindqvist.co", "DECLINED", "20270301T120100Z"));
        var moved = await OnAsync(owner, "Lesson", "2027-03-15");
        await Until(() => Answers(EventAsync(owner, moved).Result).Contains("dana@parkfamily.net declined"), () => string.Join(", ", Answers(EventAsync(owner, moved).Result)));
        await Until(() => Answers(EventAsync(owner, moved).Result).Contains("jo@lindqvist.co accepted"), () => string.Join(", ", Answers(EventAsync(owner, moved).Result)));
        // Whatever's to be read of them has been, by the time a last one is.
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "TENTATIVE", "20270301T120300Z"));
        await Until(() => Answers(EventAsync(owner, moved).Result).Contains("dana@parkfamily.net tentative"), () => string.Join(", ", Answers(EventAsync(owner, moved).Result)));
        Assert.Equal(["owner accepted", "dana@parkfamily.net tentative", "jo@lindqvist.co accepted"], Answers(await EventAsync(owner, moved)));
        var unchanged = await OnAsync(owner, "Lesson", "2027-03-22");
        Assert.Equal(["owner accepted", "dana@parkfamily.net tentative", "jo@lindqvist.co accepted"], Answers(await EventAsync(owner, unchanged)));
        // A reply for a time outside the recurrence rule must not create an event.
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "DECLINED", "20270301T120400Z", time: "20270323T090000"));
        _mail.Deliver("INBOX", Reply("dana@parkfamily.net", "DECLINED", "20270301T120500Z", time: "20270322T090000"));
        await Until(() => Answers(EventAsync(owner, unchanged).Result).Contains("dana@parkfamily.net declined"), () => "The generated occurrence did not receive the answer.");
        Assert.Empty(await ScheduleAsync(owner, "2027-03-23", "2027-03-24"));
        Assert.Contains("dana@parkfamily.net tentative", Answers(await EventAsync(owner, await OnAsync(owner, "Lesson", "2027-03-29"))));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("mx.example; dkim=pass header.i=@parkfamily.net; spf=pass smtp.mailfrom=parkfamily.net; dmarc=pass (p=NONE sp=NONE dis=NONE) header.from=parkfamily.net", false)]
    [InlineData("mx.example; dkim=pass header.i=@parkfamily.net; spf=fail smtp.mailfrom=parkfamily.net", false)]
    [InlineData("mx.example; dkim=none; spf=fail smtp.mailfrom=parkfamily.net", true)]
    [InlineData("mx.example; dkim=fail; dkim=pass; spf=softfail; dmarc=fail (p=REJECT) header.from=parkfamily.net", true)]
    [InlineData("mx.example; spf=softfail smtp.mailfrom=parkfamily.net", false)]
    public void A_message_the_server_says_is_not_from_who_it_says_is_disowned(string? results, bool disowned)
    {
        var message = new MimeMessage();
        if (results is not null) message.Headers.Add("Authentication-Results", results);
        // Below what the server added, the message's own say has no weight.
        message.Headers.Add("Authentication-Results", "mx.parkfamily.net; dmarc=fail");
        if (results is null) message.Headers.RemoveAll("Authentication-Results");
        Assert.Equal(disowned, Homebase.Core.Mail.MailText.Disowned(message));
    }

    [Fact]
    public async Task Somebody_at_home_has_it_in_their_own_calendar_to_answer_there()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "jamie", calendar: true);
        var off = await host.AddUserAsync(owner, "alex");
        var jamie = Text((await member.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user"), "id");
        var alex = Text((await off.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user"), "id");
        // Offered: those at home with Calendar, and nobody else here.
        Assert.Equal([("jamie", jamie)], (await GetAsync(owner, "guests?q=ja")).EnumerateArray().Select(each => (Text(each, "name"), Text(each, "user"))));
        Assert.Empty((await GetAsync(owner, "guests?q=al")).EnumerateArray());
        await ProblemAsync(await owner.PostAsJsonAsync($"/api/calendar/events?zone={Here}", Dinner([new { user = alex }])), HttpStatusCode.BadRequest);
        // Without Mail, only people at home.
        Assert.Contains("connect an email account", await ProblemAsync(await owner.PostAsJsonAsync($"/api/calendar/events?zone={Here}",
            Dinner([new { user = jamie }, new { email = "dana@parkfamily.net" }])), HttpStatusCode.BadRequest));
        Assert.Empty((await GetAsync(owner, "senders")).EnumerateArray());

        var made = await AddAsync(owner, Dinner([new { user = jamie }]));
        var theirs = (await GetAsync(member, $"events?from=2027-03-06&to=2027-03-07&zone={Here}")).GetProperty("events").EnumerateArray().Single();
        var whole = await EventAsync(member, Text(theirs, "id"));
        Assert.Equal(("Dinner with the Parks", true, false), (Text(whole, "title"), whole.GetProperty("canAnswer").GetBoolean(), whole.GetProperty("canEdit").GetBoolean()));
        Assert.Equal(["owner accepted", "jamie none"], Answers(whole));
        // Theirs is theirs to be reminded of, as new events usually are for them.
        Assert.Equal(10, whole.GetProperty("reminders")[0].GetInt32());
        await ProblemAsync(await ChangeAsync(member, Text(theirs, "id"), new { title = "Mine" }), HttpStatusCode.BadRequest);

        await Ok(await member.PostAsJsonAsync($"/api/calendar/events/{Text(theirs, "id")}/answer?zone={Here}", new { answer = "accepted" }));
        Assert.Equal(["owner accepted", "jamie accepted"], Answers(await EventAsync(owner, Text(made, "id"))));
        Assert.Equal(["owner accepted", "jamie accepted"], Answers(await EventAsync(member, Text(theirs, "id"))));

        await Ok(await ChangeAsync(owner, Text(made, "id"), new { busy = false }));
        Assert.False((await EventAsync(owner, Text(made, "id"))).GetProperty("busy").GetBoolean());
        Assert.True((await EventAsync(member, Text(theirs, "id"))).GetProperty("busy").GetBoolean());

        // The attendee's reminder follows the event type, independently of the organizer's reminder.
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { allDay = true, start = "2027-03-06", end = "2027-03-07", zone = Here }));
        Assert.Equal(-540, (await EventAsync(member, Text(theirs, "id"))).GetProperty("reminders")[0].GetInt32());
        // Moved, it's moved for them; no longer invited, or deleted, it's gone from theirs.
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { allDay = false, start = "2027-03-06T19:00", end = "2027-03-06T21:00", zone = Here }));
        Assert.Equal(["2027-03-07T03:00:00Z Dinner with the Parks"], await ScheduleAsync(member, "2027-03-06", "2027-03-07"));
        Assert.Equal(10, (await EventAsync(member, Text(theirs, "id"))).GetProperty("reminders")[0].GetInt32());
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { guests = Array.Empty<object>() }));
        Assert.Empty(await ScheduleAsync(member, "2027-03-06", "2027-03-07"));
        Assert.Empty((await EventAsync(owner, Text(made, "id"))).GetProperty("guests").EnumerateArray());
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { guests = new object[] { new { user = jamie } } }));
        Assert.Single(await ScheduleAsync(member, "2027-03-06", "2027-03-07"));
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{Text(made, "id")}?zone={Here}"));
        Assert.Empty(await ScheduleAsync(member, "2027-03-06", "2027-03-07"));
    }

    [Fact]
    public async Task Whoever_books_into_Uncloud_is_emailed_from_the_persons_mail_as_a_provider_would()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam", shown = "Sam Rivera" }));
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", minutes = 60, zone = Here, notice = 0,
            hours = new[] { new { day = "tuesday", from = "08:00", to = "17:00" } }, address = "Blue Door Café", invitees = 3 }));
        var booker = host.Anonymous();
        var booked = await Ok(await booker.PostAsJsonAsync("/api/book/sam/coffee", new { start = "2027-03-02T18:00:00Z", name = "Lee Park", email = "lee@example.com",
            others = new[] { "kim@example.com" }, request = Guid.NewGuid().ToString() }));
        // Their page knows an email is coming.
        Assert.True(booked.GetProperty("invited").GetBoolean());
        var sent = await SentAsync(2);
        Assert.Equal([("REQUEST", "kim@example.com", "Booked: Coffee – Sam Rivera, Tue, Mar 2, 10:00 AM"), ("REQUEST", "lee@example.com", "Booked: Coffee – Sam Rivera, Tue, Mar 2, 10:00 AM")],
            sent.Select(each => (each.Method, each.To, each.Subject)).Order());
        var lee = sent.Single(each => each.To == "lee@example.com");
        Assert.Contains($"ORGANIZER;CN=\"owner\":mailto:{_mail.Address}", lee.Ics);
        Assert.Contains($"/book/manage/{Text(booked, "manage")}", lee.Message.TextBody);
        Assert.Contains("Coffee – Sam Rivera is booked.", lee.Message.TextBody);
        Made("Booked with", lee.Message);
        // Its file is the same event as the invitation, so their calendar has it once.
        var file = await booker.GetStringAsync($"/api/book/manage/{Text(booked, "manage")}/calendar");
        var uid = lee.Ics.ReplaceLineEndings("\n").Split('\n').First(line => line.StartsWith("UID:", StringComparison.Ordinal));
        Assert.Contains(uid, file.ReplaceLineEndings("\n"));

        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{Text(booked, "manage")}/move", new { start = "2027-03-02T19:00:00Z" }));
        sent = await SentAsync(4);
        Assert.All(sent.Skip(2), each => Assert.Equal(("REQUEST", "Moved: Coffee – Sam Rivera, Tue, Mar 2, 11:00 AM"), (each.Method, each.Subject)));
        Assert.Contains("SEQUENCE:1", sent.Skip(2).First().Ics);
        var meeting = (await GetAsync(owner, $"events?from=2027-03-02&to=2027-03-03&zone={Here}")).GetProperty("events")[0];
        var booking = (await EventAsync(owner, Text(meeting, "id"))).GetProperty("booked");
        Assert.True(booking.GetProperty("invited").GetBoolean());
        await Ok(await owner.PostAsJsonAsync($"/api/calendar/bookings/{Text(booking, "id")}/cancel", new { }));
        sent = await SentAsync(6);
        Assert.All(sent.Skip(4), each => Assert.Equal(("CANCEL", "Cancelled: Coffee – Sam Rivera, Tue, Mar 2, 11:00 AM"), (each.Method, each.Subject)));
        Assert.All(sent, each => Made("Booked with", each.Message));
    }

    [Fact]
    public async Task One_that_wont_go_is_said_beside_its_guest_and_one_that_might_is_tried_again()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        _mail.RefuseRecipient = "nobody@nowhere.test";
        _mail.DeferRecipient = "jordan@parkfamily.net";
        var id = Text(await AddAsync(owner, Dinner([new { email = "nobody@nowhere.test" }, new { email = "jordan@parkfamily.net" }])), "id");
        await Until(() => EventAsync(owner, id).Result.GetProperty("guests").EnumerateArray().Any(guest => guest.TryGetProperty("unsent", out var why) && why.ValueKind == JsonValueKind.String),
            () => "Nothing was said of the address that was refused.");
        var guests = (await EventAsync(owner, id)).GetProperty("guests").EnumerateArray().ToList();
        Assert.Contains("nobody@nowhere.test", Text(guests.Single(guest => guest.GetProperty("email").GetString() == "nobody@nowhere.test"), "unsent"));
        _mail.DeferRecipient = null;
        var sent = await SentAsync(1);
        Assert.Equal("jordan@parkfamily.net", Assert.Single(sent).To);
        Assert.Equal(JsonValueKind.Null, guests.Single(guest => guest.GetProperty("email").GetString() == "jordan@parkfamily.net").GetProperty("unsent").ValueKind);
    }

    [Theory]
    [InlineData("mail")]
    [InlineData("calendar")]
    public async Task Pending_invitations_wait_for_the_service_to_be_turned_back_on(string service)
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var user = Text((await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user"), "id");
        var store = host.Services.GetRequiredService<CalendarEngine>().StoreFor(user);
        var recipient = "jordan@parkfamily.net";
        _mail.DeferRecipient = recipient;
        await AddAsync(owner, Dinner([new { email = recipient }]));
        int Tries()
        {
            using var index = store.Open();
            return index.Letters(NodaTime.Instant.MaxValue, 25).Due.SingleOrDefault()?.Tries ?? 0;
        }
        await Until(() => Tries() > 0, () => "The invitation was not queued for retry.");

        Func<bool, Task> turn = service == "mail"
            ? on => TestHost.TurnMailAsync(owner, "owner", on)
            : on => TestHost.TurnCalendarAsync(owner, "owner", on);
        await turn(false);
        // A try already on its way when it was turned off goes on, and is put off again; after it, none starts.
        await Task.Delay(1500);
        _mail.DeferRecipient = null;
        // The deadline passes while the service is off. Run the outbox now as well, as another event saving can do.
        _home.Clock.Advance(TimeSpan.FromHours(4));
        host.Services.GetRequiredService<CalendarPost>().Poke(user);
        await Task.Delay(300);
        Assert.Empty(_mail.Sent);
        Assert.True(Tries() > 0);

        await turn(true);
        Assert.Equal(recipient, Assert.Single(await SentAsync(1)).To);
    }

    /// <summary>The id of the time of an event on a day, as the schedule has it.</summary>
    private static async Task<string> OnAsync(HttpClient client, string title, string day) =>
        Text((await GetAsync(client, $"events?from={day}&to={DateOnly.Parse(day).AddDays(1):yyyy-MM-dd}&zone={Here}")).GetProperty("events").EnumerateArray()
            .Single(each => Text(each, "title") == title), "id");

    [Fact]
    public async Task Guests_of_a_repeating_one_changed_from_one_time_on_hear_of_it_only_when_they_are_to()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        object Weekly(string title, string guest) => new
        {
            title, allDay = false, start = "2027-02-01T09:00", end = "2027-02-01T10:00", zone = Here, repeat = "FREQ=WEEKLY;BYDAY=MO", guests = new[] { new { email = guest } },
        };
        await AddAsync(owner, Weekly("Lesson", "dana@parkfamily.net"));
        await AddAsync(owner, Weekly("Practice", "jo@lindqvist.co"));
        await SentAsync(2);
        // What it was until then is all over by now.
        At("2027-03-02T12:00:00Z");
        object Later(bool tell) => new { allDay = false, start = "2027-03-08T10:00", end = "2027-03-08T11:00", zone = Here, which = "later", tell };

        await Ok(await ChangeAsync(owner, await OnAsync(owner, "Lesson", "2027-03-08"), Later(tell: false)));
        await Task.Delay(500);
        Assert.Equal(2, _mail.Sent.Count);

        // Told, they hear that it stopped, or it would go on for them beside the rest, and what the rest is.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, "Practice", "2027-03-08"), Later(tell: true)));
        var sent = (await SentAsync(4)).Skip(2).ToList();
        Assert.Equal([("REQUEST", "jo@lindqvist.co", "Updated invitation: Practice, Mon, Feb 1, 9:00 AM"), ("REQUEST", "jo@lindqvist.co", "Updated invitation: Practice, Mon, Mar 8, 10:00 AM")],
            sent.Select(each => (each.Method, each.To, each.Subject)).Order());
        Assert.Contains("UNTIL=", sent.Single(each => each.Subject.Contains("Feb 1")).Ics);
    }

    [Fact]
    public async Task Whoever_is_invited_to_one_time_of_a_repeating_one_is_invited_to_all_of_it_and_nobody_else_hears_of_them()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        await AddAsync(owner, new { title = "Lesson", allDay = false, start = "2027-03-01T09:00", end = "2027-03-01T10:00", zone = Here, repeat = "FREQ=WEEKLY;BYDAY=MO" });
        await Ok(await ChangeAsync(owner, await OnAsync(owner, "Lesson", "2027-03-08"), new { guests = new[] { new { email = "dana@parkfamily.net" } }, which = "one" }));
        var sent = await SentAsync(1);
        Assert.Contains("RRULE:FREQ=WEEKLY", sent[0].Ics);
        Assert.Equal(["owner accepted", "dana@parkfamily.net none"], Answers(await EventAsync(owner, await OnAsync(owner, "Lesson", "2027-03-15"))));

        // Somebody more is invited, and told; whoever was already has nothing new to hear.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, "Lesson", "2027-03-15"),
            new { guests = new[] { new { email = "dana@parkfamily.net" }, new { email = "jo@lindqvist.co" } }, which = "all" }));
        sent = await SentAsync(2);
        await Task.Delay(500);
        Assert.Equal(2, _mail.Sent.Count);
        Assert.Equal(("REQUEST", "jo@lindqvist.co"), (sent[1].Method, sent[1].To));
    }

    [Fact]
    public async Task Deleted_from_a_time_that_has_been_its_guests_hear_of_what_was_still_to_come()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        await AddAsync(owner, new { title = "Lesson", allDay = false, start = "2027-02-01T09:00", end = "2027-02-01T10:00", zone = Here, repeat = "FREQ=WEEKLY;BYDAY=MO",
            guests = new[] { new { email = "dana@parkfamily.net" } } });
        await SentAsync(1);
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{await OnAsync(owner, "Lesson", "2027-02-22")}?which=one&zone={Here}"));
        await Task.Delay(500);
        Assert.Single(_mail.Sent);
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{await OnAsync(owner, "Lesson", "2027-02-15")}?which=later&zone={Here}"));
        var sent = await SentAsync(2);
        Assert.Equal(("REQUEST", "Updated invitation: Lesson, Mon, Feb 1, 9:00 AM"), (sent[1].Method, sent[1].Subject));
        Assert.Contains("UNTIL=", sent[1].Ics);
    }

    [Fact]
    public async Task A_copy_at_home_goes_when_there_is_nobody_to_keep_it()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "jamie", calendar: true);
        var jamie = Text((await member.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user"), "id");
        var made = Text(await AddAsync(owner, Dinner([new { user = jamie }])), "id");
        Assert.Single(await ScheduleAsync(member, "2027-03-06", "2027-03-07"));

        // No longer invited while their Calendar was off, it's gone when it's on again.
        await TestHost.TurnCalendarAsync(owner, "jamie", on: false);
        await Ok(await ChangeAsync(owner, made, new { guests = Array.Empty<object>() }));
        await TestHost.TurnCalendarAsync(owner, "jamie", on: true);
        Assert.Empty(await ScheduleAsync(member, "2027-03-06", "2027-03-07"));

        // Whoever invited them gone, or without Calendar, there's nobody to answer: it goes.
        await Ok(await ChangeAsync(owner, made, new { guests = new[] { new { user = jamie } } }));
        var theirs = Text((await GetAsync(member, $"events?from=2027-03-06&to=2027-03-07&zone={Here}")).GetProperty("events")[0], "id");
        await TestHost.TurnCalendarAsync(owner, "owner", on: false);
        await Until(() => ScheduleAsync(member, "2027-03-06", "2027-03-07").Result.Length == 0, () => "The copy stayed.");
        await ProblemAsync(await member.PostAsJsonAsync($"/api/calendar/events/{theirs}/answer?zone={Here}", new { answer = "accepted" }), HttpStatusCode.NotFound);
        // Back with Calendar, it's in theirs again.
        await TestHost.TurnCalendarAsync(owner, "owner", on: true);
        await Until(() => ScheduleAsync(member, "2027-03-06", "2027-03-07").Result.Length == 1, () => "The copy didn't come back.");
    }

    [Fact]
    public async Task Tidying_copies_leaves_what_only_says_it_is_one()
    {
        await using var host = Host();
        var owner = await _home.OwnerAsync(host);
        var made = Text(await AddAsync(owner, new { title = "X-UNCLOUD-INVITER:somebody", allDay = false, start = "2027-03-06T18:00", end = "2027-03-06T19:00", zone = Here,
            notes = "X-UNCLOUD-INVITER:somebody" }), "id");
        host.Services.GetRequiredService<OwnGuests>().Tidy();
        Assert.Equal("X-UNCLOUD-INVITER:somebody", Text(await EventAsync(owner, made), "title"));
    }

    [Fact]
    public async Task Somebody_taken_off_and_invited_again_is_sent_a_newer_invitation_than_the_one_that_said_it_was_off()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var id = Text(await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net" }, new { email = "jo@lindqvist.co" }])), "id");
        await SentAsync(2);
        await Ok(await ChangeAsync(owner, id, new { guests = new[] { new { email = "jo@lindqvist.co" } } }));
        // Gone, as what's off for them: one not gone yet would be replaced by what's newer, and never go.
        await SentAsync(3);
        await Ok(await ChangeAsync(owner, id, new { guests = new[] { new { email = "jo@lindqvist.co" }, new { email = "dana@parkfamily.net" } } }));
        var sent = await SentAsync(4);
        int Sequence(string ics) => int.Parse(System.Text.RegularExpressions.Regex.Match(ics, @"SEQUENCE:(\d+)").Groups[1].Value);
        var (off, again) = (sent.Single(each => each.Method == "CANCEL"), sent.Skip(2).Single(each => each.Method == "REQUEST"));
        Assert.Equal("dana@parkfamily.net", again.To);
        Assert.True(Sequence(again.Ics) > Sequence(off.Ics), $"{Sequence(again.Ics)} isn't after {Sequence(off.Ics)}.");
        // Jo, invited all along, heard of neither.
        Assert.Single(sent, each => each.To == "jo@lindqvist.co");
    }

    [Fact]
    public async Task The_only_guest_taken_off_and_invited_again_is_sent_a_newer_invitation_too()
    {
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var id = Text(await AddAsync(owner, Dinner([new { email = "dana@parkfamily.net" }])), "id");
        await SentAsync(1);
        await Ok(await ChangeAsync(owner, id, new { guests = Array.Empty<object>() }));
        await SentAsync(2);
        await Ok(await ChangeAsync(owner, id, new { guests = new[] { new { email = "dana@parkfamily.net" } } }));
        var sent = await SentAsync(3);
        int Sequence(string ics) => int.Parse(System.Text.RegularExpressions.Regex.Match(ics, @"SEQUENCE:(\d+)").Groups[1].Value);
        Assert.Equal(["REQUEST", "CANCEL", "REQUEST"], sent.Select(each => each.Method));
        Assert.True(Sequence(sent[2].Ics) > Sequence(sent[1].Ics), $"{Sequence(sent[2].Ics)} isn't after {Sequence(sent[1].Ics)}.");
    }

    [Fact]
    public async Task Nobody_is_emailed_of_a_meeting_kept_from_another_calendar_which_invited_them_from_there()
    {
        var work = _home.Google.Add(_home.Google.Address, "Work", primary: true);
        work.Put("review", TestGoogle.At("2027-03-10T10:00:00-08:00"), TestGoogle.At("2027-03-10T11:00:00-08:00"), "Review", JsonSerializer.SerializeToNode(new
        {
            iCalUID = "review@google.com",
            // The person's, at an address their Mail sends from too.
            organizer = new { email = _mail.Address, self = true },
            attendees = new object[]
            {
                new { email = _mail.Address, self = true, organizer = true, responseStatus = "accepted" },
                new { email = "lee@example.com", displayName = "Lee", responseStatus = "accepted" },
            },
        })!.AsObject());
        await using var host = Host();
        var owner = await OwnerWithMailAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        var id = await OnAsync(owner, "Review", "2027-03-10");
        Assert.True((await EventAsync(owner, id)).GetProperty("canEdit").GetBoolean());

        // Moved, it's the person's own; but whoever's coming was asked by Google, and anything from here would be another meeting to them.
        await Ok(await ChangeAsync(owner, id, new { allDay = false, start = "2027-03-10T13:00", end = "2027-03-10T14:00", zone = Here }));
        var refused = await ChangeAsync(owner, id, new { guests = new[] { new { email = "lee@example.com" }, new { email = "kim@example.com" } } });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{id}?zone={Here}"));
        await Task.Delay(500);
        Assert.Empty(_mail.Sent);
    }
}
