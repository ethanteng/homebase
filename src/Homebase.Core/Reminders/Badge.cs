using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Homebase.Core.Chat;
using Homebase.Core.Mail;

namespace Homebase.Core.Reminders;

/// <summary>What has come since somebody last looked, for the number on the app's icon.</summary>
/// <param name="Count">All of it together, which is the number.</param>
public sealed record BadgeCount(int Count, int Mail, int Chat, int Calendar);

/// <summary>
/// The number on the iPhone app's icon (docs/ios.md, The number on the icon): unread mail, messages and bookings that have
/// come since the person last looked at Mail, Chat and Calendar, wherever they did. Each phone has only what it's told of,
/// so one with Mail's notifications off has no mail in its number.
/// </summary>
public sealed class Badge(ControlDatabase database, MailDevices mailDevices, ChatDevices chatDevices, BookingDevices bookingDevices,
    MailPeople mailPeople, ChatPeople chatPeople, CalendarPeople calendarPeople, MailAccountStore mailAccounts, MailEngine mail, ChatService chat,
    CalendarEngine calendars, ReminderOptions options)
{
    public const string Mail = "mail";
    public const string Chat = "chat";
    public const string Calendar = "calendar";

    /// <summary>The most mail that's counted. Nobody reads a longer number off an icon.</summary>
    private const int Most = 999;

    /// <summary>The number for the phone signed in with this session.</summary>
    public BadgeCount For(string userId, string session)
    {
        var (mailed, said, booked) = (0, 0, 0);
        if (mailDevices.Has(session) && mailPeople.IsOn(userId) && mailAccounts.For(userId) is { Count: > 0 } accounts)
        {
            var own = accounts.Select(account => account.Address)
                .Concat(mailAccounts.AliasesFor(userId).SelectMany(aliases => aliases).Select(alias => alias.Address)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            mailed = mail.ReaderFor(userId).NewSince(LookedAt(userId, Mail), own, Most);
        }
        if (chatDevices.Has(session) && chatPeople.IsOn(userId)) said = chat.NewSince(userId, LookedAt(userId, Chat));
        if (bookingDevices.Has(session) && calendarPeople.IsOn(userId)) booked = calendars.ReaderFor(userId).BookedSince(LookedAt(userId, Calendar));
        return new BadgeCount(mailed + said + booked, mailed, said, booked);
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
