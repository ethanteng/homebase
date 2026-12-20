using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Homebase.Core.Chat;
using Homebase.Core.Mail;
using Homebase.Core.Notes;
using Homebase.Core.Sharing;

namespace Homebase.Core.Reminders;

/// <summary>What has come since somebody last looked, for the number on the app's icon.</summary>
/// <param name="Count">All of it together, which is the number.</param>
/// <param name="Notes">What others have shared in Notes that's yet to be opened. On a phone that's told of nothing it isn't in the number.</param>
/// <param name="Files">The same of files and folders, for an app that says it shows them.</param>
/// <param name="ChatNotifications">Whether this session is registered to receive Chat notifications and Chat is on.</param>
public sealed record BadgeCount(int Count, int Mail, int Chat, int Calendar, int Notes, int Files, bool ChatNotifications);

/// <summary>
/// The number on the iPhone app's icon (docs/ios.md, The number on the icon): unread mail, messages and bookings that have
/// come since the person last looked at Mail, Chat and Calendar, wherever they did, and notes, lists and files newly shared
/// with them. Each phone has only what it's told of, so one with Mail's notifications off has no mail in its number. No phone is
/// told of what's shared, so that's in the number of every one that's told of anything.
/// </summary>
public sealed class Badge(ControlDatabase database, MailDevices mailDevices, ChatDevices chatDevices, BookingDevices bookingDevices,
    ReminderDevices reminderDevices, MailPeople mailPeople, ChatPeople chatPeople, CalendarPeople calendarPeople,
    MailAccountStore mailAccounts, MailEngine mail, ChatService chat, CalendarEngine calendars, PeopleNotes notes, PeopleFiles files,
    ReminderOptions options)
{
    public const string Mail = "mail";
    public const string Chat = "chat";
    public const string Calendar = "calendar";

    /// <summary>The most mail that's counted. Nobody reads a longer number off an icon.</summary>
    private const int Most = 999;

    /// <summary>The number for the phone signed in with this session.</summary>
    /// <param name="showsFiles">
    /// Whether the app on it shows files that are shared. One from before it did would have a number that nothing in it takes away.
    /// </param>
    public BadgeCount For(UserAccount person, string session, bool showsFiles = false)
    {
        var userId = person.Id;
        var (mailed, said, booked) = (0, 0, 0);
        var ofMail = mailDevices.Has(session) && mailPeople.IsOn(userId) && mailAccounts.For(userId) is { Count: > 0 };
        var ofChat = chatDevices.Has(session) && chatPeople.IsOn(userId);
        var ofBookings = bookingDevices.Has(session) && calendarPeople.IsOn(userId);
        if (ofMail) mailed = mail.ReaderFor(userId).NewSince(LookedAt(userId, Mail), Most);
        if (ofChat) said = chat.NewSince(userId, LookedAt(userId, Chat));
        if (ofBookings) booked = calendars.ReaderFor(userId).BookedSince(LookedAt(userId, Calendar));
        var told = ofMail || ofChat || ofBookings || reminderDevices.Has(session);
        // What's shared and can't be looked for just now is still counted, so the number neither drops nor fails for it.
        var shared = notes.For(person).Unseen().Select(share => share.Id).ToArray();
        var kept = showsFiles ? files.For(person).Unseen().Select(share => share.Id).ToArray() : [];
        // A notebook shared from somebody's files is in both, and is one thing that's new.
        var together = shared.Union(kept).Count();
        return new BadgeCount(mailed + said + booked + (told ? together : 0), mailed, said, booked, shared.Length, kept.Length, ofChat);
    }

    /// <summary>The person has looked at Mail, Chat or Calendar, so nothing that has come to it by now is new to them.</summary>
    public void Looked(string userId, string? section)
    {
        if (section is not (Mail or Chat or Calendar)) throw new LibraryException("Say what has been looked at: mail, chat or calendar.", "invalid");
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO looked(user_id, section, looked_at) VALUES ($user, $section, $now)
            ON CONFLICT (user_id, section) DO UPDATE SET looked_at = MAX(looked_at, excluded.looked_at)
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$section", section);
        command.Parameters.AddWithValue("$now", options.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>When the person last looked. Somebody who never has starts from now, rather than with all there ever was.</summary>
    private DateTimeOffset LookedAt(string userId, string section)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO looked(user_id, section, looked_at) VALUES ($user, $section, $now);
            SELECT looked_at FROM looked WHERE user_id = $user AND section = $section;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$section", section);
        command.Parameters.AddWithValue("$now", options.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        return DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }
}
