using System.Globalization;
using System.Net;
using System.Text;
using MimeKit;
using MimeKit.Utils;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>An email to a guest of an event of the person's own calendar, waiting to go from their own Mail account.</summary>
/// <param name="Event">The event, by what its calendar knows it by.</param>
/// <param name="Method"><c>REQUEST</c> for an invitation, and for one that's changed; <c>CANCEL</c> when it's off for them.</param>
/// <param name="From">The address it goes from, which is the organizer's in the invitation.</param>
internal sealed record Letter(long Id, string Event, string To, string? ToName, string Method, string From, string Subject, string Text, string Html,
    string Ics, int Tries);

/// <summary>
/// What a guest is sent (docs/calendar.md, Guests): the invitation, as a calendar reads it and as words, for a calendar
/// that doesn't. Mail apps show its answers beside it, and send the answer to whoever it's from.
/// </summary>
internal static class CalendarLetters
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>What's said: that they're invited, that it's changed, or that it's off.</summary>
    public enum Kind { New, Changed, Cancelled }

    /// <summary>The subject, words and HTML of what a guest is sent about an event.</summary>
    /// <param name="who">The person, as their guests know them.</param>
    /// <param name="manage">For whoever booked it, the address of their own page for it, to change or cancel it there.</param>
    /// <param name="booked">For whoever booked it, whose meeting it is: it's booked, rather than that they're invited.</param>
    public static (string Subject, string Text, string Html) Words(Kind kind, string who, ReadSeries series, bool booked = false)
    {
        var main = series.Main ?? series.Changed[0];
        var title = main.Title ?? "An event";
        var (day, time) = When(main);
        var subject = (kind, booked) switch
        {
            (Kind.New, true) => "Booked: ",
            (Kind.Changed, true) => "Moved: ",
            (Kind.New, _) => "Invitation: ",
            (Kind.Changed, _) => "Updated invitation: ",
            _ => "Cancelled: ",
        } + $"{title}, {Short(main)}";
        var said = (kind, booked) switch
        {
            (Kind.New, true) => $"{title} is booked.",
            (Kind.Changed, true) => $"{title} has moved.",
            (_, true) => $"{title} is cancelled.",
            (Kind.New, _) => $"{who} has invited you to {title}.",
            (Kind.Changed, _) => $"{who} has changed {title}.",
            _ => $"{who} has cancelled {title}.",
        };
        // What it was made with, as the booking page says at its foot. Words only: a picture would be one more thing attached.
        var with = booked ? "Booked with" : "Sent with";
        // Whoever booked it knows who's coming.
        var guests = booked ? [] : main.Guests.Where(guest => !guest.Organizer).Select(guest => guest.Name ?? guest.Email).OfType<string>().ToList();
        List<string?> lines =
        [
            said, "",
            day, time, main.Repeats ? "Repeats" : null, main.Location, "",
            main.Notes, main.Notes is null ? null : "",
            guests.Count > 0 ? $"Guests: {string.Join(", ", guests)}" : null,
        ];
        var text = string.Join("\r\n", lines.OfType<string>()).Trim() + $"\r\n\r\n{with} Uncloud · uncloud.life\r\n";
        static string E(string words) => WebUtility.HtmlEncode(words);
        var html = new StringBuilder("<div style=\"font-family: -apple-system, 'Segoe UI', sans-serif; font-size: 15px; line-height: 1.5\">");
        html.Append("<p><strong>").Append(E(said)).Append("</strong></p>");
        html.Append("<p>").Append(string.Join("<br>", ((string?[])[day, time, main.Repeats ? "Repeats" : null, main.Location]).OfType<string>().Select(E))).Append("</p>");
        if (main.Notes is { } notes) html.Append("<p>").Append(E(notes).ReplaceLineEndings("<br>")).Append("</p>");
        if (guests.Count > 0) html.Append("<p style=\"color: #4f5766\">Guests: ").Append(E(string.Join(", ", guests))).Append("</p>");
        html.Append("<p style=\"margin: 28px 0 0; padding-top: 14px; border-top: 1px solid #e3e6eb; font-size: 13px; color: #4f5766\">").Append(with)
            .Append(" <strong>Uncloud</strong> · <a href=\"https://www.uncloud.life/\" style=\"color: #4f5766\">uncloud.life</a></p>");
        return (subject, text, html.Append("</div>").ToString());
    }

    /// <summary>The day it is and its times, on its own clock, which says where that is.</summary>
    private static (string Day, string? Time) When(ReadEvent main)
    {
        var (start, end) = (main.Start, main.End);
        if (start.Day)
        {
            var last = end.At.AddDays(-1);
            return (last.Date > start.At.Date ? $"{start.At.ToString("dddd, MMMM d", English)} – {last.ToString("dddd, MMMM d, yyyy", English)}"
                : start.At.ToString("dddd, MMMM d, yyyy", English), null);
        }
        var place = start.Zone is { } zone && zone != CalendarZones.Utc ? $" ({zone.Split('/')[^1].Replace('_', ' ')} time)" : start.Zone is null ? "" : " (UTC)";
        var to = end.At.Date == start.At.Date ? end.At.ToString("h:mm tt", English) : end.At.ToString("dddd, MMMM d, h:mm tt", English);
        return (start.At.ToString("dddd, MMMM d, yyyy", English), $"{start.At.ToString("h:mm tt", English)} – {to}{place}");
    }

    private static string Short(ReadEvent main) => main.Start.Day ? main.Start.At.ToString("ddd, MMM d", English) : main.Start.At.ToString("ddd, MMM d, h:mm tt", English);

    /// <summary>
    /// The message itself: its words and HTML, the event as a calendar reads it beside them, which is what mail apps answer,
    /// and the same as a file to open, for those that don't.
    /// </summary>
    public static MimeMessage Write(Letter letter, MailboxAddress from, DateTimeOffset now)
    {
        var message = new MimeMessage();
        message.From.Add(from);
        message.To.Add(new MailboxAddress(letter.ToName, letter.To));
        message.Subject = letter.Subject;
        message.Date = now;
        message.MessageId = MimeUtils.GenerateMessageId(from.Address[(from.Address.LastIndexOf('@') + 1)..]);
        var calendar = new TextPart("calendar") { Text = letter.Ics, ContentTransferEncoding = ContentEncoding.Base64 };
        calendar.ContentType.Charset = "utf-8";
        calendar.ContentType.Parameters.Add("method", letter.Method);
        var file = new MimePart("application", "ics")
        {
            Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes(letter.Ics))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = letter.Method == "CANCEL" ? "cancel.ics" : "invite.ics",
        };
        message.Body = new Multipart("mixed")
        {
            new MultipartAlternative
            {
                new TextPart("plain") { Text = letter.Text },
                new TextPart("html") { Text = letter.Html },
                calendar,
            },
            file,
        };
        return message;
    }
}

internal sealed partial class CalendarIndex
{
    /// <summary>
    /// Emails to guests waiting to go, and those that won't: only the newest to each guest of each event waits, since it
    /// says all there is.
    /// </summary>
    private const string KeepLetters = """
        CREATE TABLE IF NOT EXISTS letters (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            event TEXT NOT NULL, whom TEXT NOT NULL COLLATE NOCASE, whom_name TEXT,
            method TEXT NOT NULL, sender TEXT NOT NULL,
            subject TEXT NOT NULL, words TEXT NOT NULL, html TEXT NOT NULL, ics TEXT NOT NULL,
            -- When it was written, when it's next to be tried (null once it won't go), how often it has been, and why it won't.
            made INTEGER NOT NULL, due INTEGER, tries INTEGER NOT NULL DEFAULT 0, problem TEXT,
            UNIQUE (event, whom)
        );
        CREATE INDEX IF NOT EXISTS ix_letters_due ON letters(due) WHERE due IS NOT NULL;
        PRAGMA user_version = 8;
        """;

    /// <summary>Puts an email in to be sent, in place of any to the same guest about the same event that hasn't gone.</summary>
    public void Post(string remote, string whom, string? name, string method, string sender, (string Subject, string Text, string Html) words, string ics, Instant now) =>
        Execute("""
            INSERT OR REPLACE INTO letters(event, whom, whom_name, method, sender, subject, words, html, ics, made, due)
            VALUES ($event, $whom, $name, $method, $sender, $subject, $words, $html, $ics, $now, $now)
            """, ("$event", remote), ("$whom", whom), ("$name", name), ("$method", method), ("$sender", sender), ("$subject", words.Subject),
            ("$words", words.Text), ("$html", words.Html), ("$ics", ics), ("$now", now.ToUnixTimeMilliseconds()));

    /// <summary>Those due to be tried, oldest first, and when the next after them is.</summary>
    public (IReadOnlyList<Letter> Due, Instant? Next) Letters(Instant now, int most)
    {
        var due = new List<Letter>();
        using (var command = Command("""
                   SELECT id, event, whom, whom_name, method, sender, subject, words, html, ics, tries FROM letters
                   WHERE due IS NOT NULL AND due <= $now ORDER BY due, id LIMIT $most
                   """, ("$now", now.ToUnixTimeMilliseconds()), ("$most", most)))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                due.Add(new Letter(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
                    reader.GetInt32(10)));
        var next = Number("SELECT MIN(due) FROM letters WHERE due IS NOT NULL AND due > $now", ("$now", now.ToUnixTimeMilliseconds()));
        return (due, next is { } at ? Instant.FromUnixTimeMilliseconds(at) : null);
    }

    /// <summary>It's gone.</summary>
    public void Sent(long id) => Execute("DELETE FROM letters WHERE id = $id", ("$id", id));

    /// <summary>An event that's gone has nothing more to send: what was still waiting, or wouldn't go, goes with it.</summary>
    public void Unpost(string remote) => Execute("DELETE FROM letters WHERE event = $event", ("$event", remote));

    /// <summary>It didn't go: it's tried again then, or, with no time to, it won't go, and why is kept to be said.</summary>
    public void NotSent(long id, string why, Instant? again) =>
        Execute("UPDATE letters SET tries = tries + 1, due = $due, problem = $why WHERE id = $id",
            ("$id", id), ("$due", again?.ToUnixTimeMilliseconds()), ("$why", why));

    /// <summary>Why an event's guests' emails won't go, by their addresses.</summary>
    public IReadOnlyDictionary<string, string> Unsent(string remote)
    {
        using var command = Command("SELECT whom, problem FROM letters WHERE event = $event AND due IS NULL AND problem IS NOT NULL", ("$event", remote));
        using var reader = command.ExecuteReader();
        var unsent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) unsent[reader.GetString(0)] = reader.GetString(1);
        return unsent;
    }

    /// <summary>Whether there's any waiting to go.</summary>
    public bool HasLetters() => Number("SELECT 1 FROM letters WHERE due IS NOT NULL LIMIT 1") is not null;
}
