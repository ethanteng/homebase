using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>A channel an invitation asks people into, as the page that opens it shows it.</summary>
public sealed record ChatInvitedTo(string Id, string Name, string? Topic, int People);

/// <summary>A channel a guest is in, for Settings.</summary>
public sealed record ChatGuestChannel(string Id, string Name);

/// <summary>
/// Guests in the chat (docs/chat.md, Guests): joining a channel by invitation, the limits on what they send, and letting
/// them go once they're in no channel. Who a guest is, and whether they can come in at all, is <see cref="ChatGuests"/>'s.
/// </summary>
public sealed partial class ChatService
{
    /// <summary>How many messages a guest can send in a minute (docs/chat.md, Keeping it from being abused).</summary>
    public const int GuestMessagesAMinute = 30;
    /// <summary>How much of a guest's day's allowance an upload takes at a time, as it arrives.</summary>
    private const long GuestHoldStep = 1024L * 1024;

    /// <summary>What guests' uploads under way have taken of their allowance for the day, by guest.</summary>
    private readonly Dictionary<string, long> _guestHeld = new(StringComparer.Ordinal);

    /// <summary>
    /// The channel an invitation is to, if people can still be asked into it: a channel, not #general, not archived.
    /// Anything else is null, which the page answers as it answers an invitation that isn't open.
    /// </summary>
    public ChatInvitedTo? InvitedTo(string conversation)
    {
        if (host.RootPath is not { } root || !Ids.IsId(conversation)) return null;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return null;
        using var connection = store.Open();
        var row = Find(connection, null, conversation);
        if (row is null || row.Kind != Channel || row.Everyone || row.Archived) return null;
        var people = (int)Sql.Number(connection, null, "SELECT COUNT(*) FROM people WHERE conversation = $id", ("$id", row.Id));
        return new ChatInvitedTo(row.Id, row.Name!, row.Topic, people);
    }

    /// <summary>Whether somebody is in a conversation already.</summary>
    public bool IsIn(string person, string conversation)
    {
        if (host.RootPath is not { } root || !Ids.IsId(conversation)) return false;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return false;
        using var connection = store.Open();
        return Sql.Number(connection, null, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $me",
            ("$id", conversation), ("$me", person)) > 0;
    }

    /// <summary>
    /// Checks that the person can ask guests into this channel, or see and turn off its invitations: an account in it,
    /// and a channel guests can be asked into. Anything else they can't see answers <em>not found</em>.
    /// </summary>
    public void RequireInviter(ChatCaller caller, string conversation)
    {
        RequireAccount(caller);
        using var connection = Store().Open();
        var (row, standing) = Reach(connection, null, caller, conversation);
        if (standing != Standing.Member) throw new LibraryException("Join the channel to invite people to it.", "forbidden");
        if (row.Kind != Channel) throw new LibraryException("Guests can only be invited to channels, not direct messages.", "invalid");
        if (row.Everyone)
            throw new LibraryException("Everybody with an account is in this channel, so guests can’t be invited to it. Make a new channel for them.", "invalid");
        if (row.Archived) throw Archived();
    }

    /// <summary>
    /// Joins somebody to the channel an invitation is to: an account as themself, or a guest, kept under the name they
    /// gave. Says whether they joined now, rather than being in it already, which is what counts towards the invitation.
    /// </summary>
    public (ChatConversation Conversation, bool Joined) JoinByInvitation(ChatCaller caller, string conversation)
    {
        var directory = caller.Guest ? new Dictionary<string, ChatPerson>(StringComparer.Ordinal) : Everybody();
        using var connection = Store().Open();
        bool joined;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var row = Ids.IsId(conversation) ? Find(connection, transaction, conversation) : null;
            if (row is null || row.Kind != Channel || row.Everyone || row.Archived) throw NotOpen();
            joined = Sql.Number(connection, transaction, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $me",
                ("$id", row.Id), ("$me", caller.Id)) == 0;
            if (joined)
            {
                if (caller.Guest) AddGuest(connection, transaction, row, RequireLiveGuest(caller.Id));
                else if (!AddPerson(connection, transaction, row.Id, caller.Id, guest: false, row.LastMessage, directory))
                    throw NotOpen();
            }
            transaction.Commit();
        }
        if (joined) Changed();
        return (Describe(connection, caller, conversation), joined);
    }

    // Called while holding the chat write lock, so a request authenticated before removal cannot put the guest back.
    private ChatGuest RequireLiveGuest(string person) =>
        guests.Find(person) ?? throw new LibraryException("You aren’t a guest here any more.", "unauthenticated");

    /// <summary>Puts a guest who isn't in a channel in it, by the name they gave.</summary>
    private void AddGuest(SqliteConnection connection, SqliteTransaction transaction, Row row, ChatGuest guest)
    {
        Sql.Run(connection, transaction, "DELETE FROM removed WHERE conversation = $id AND person = $guest", ("$id", row.Id), ("$guest", guest.Id));
        Sql.Run(connection, transaction, """
            INSERT INTO people(conversation, person, guest, joined_at, read_to) VALUES ($id, $guest, 1, $at, $read)
            """, ("$id", row.Id), ("$guest", guest.Id), ("$at", Sql.Time(options.Clock.GetUtcNow())), ("$read", row.LastMessage));
        Sql.Run(connection, transaction, """
            INSERT INTO persons(id, name, guest, gone) VALUES ($guest, $name, 1, 0)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, guest = 1, gone = 0
            """, ("$guest", guest.Id), ("$name", guest.Name));
        // In the channel's space now, if it has one, however they came: there's nothing left to ask.
        if (row.Space is not null && Sql.Run(connection, transaction, "DELETE FROM requests WHERE space = $space AND person = $guest",
                ("$space", row.Space), ("$guest", guest.Id)) > 0)
            Change(connection, transaction, null, null, "channels");
        Change(connection, transaction, row.Id, guest.Id, "joined");
        Change(connection, transaction, row.Id, null, "people");
    }

    /// <summary>The channels each guest is in, for Settings.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ChatGuestChannel>> GuestChannels()
    {
        var channels = new Dictionary<string, IReadOnlyList<ChatGuestChannel>>(StringComparer.Ordinal);
        if (host.RootPath is not { } root) return channels;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return channels;
        using var connection = store.Open();
        foreach (var group in Sql.Rows(connection, null, """
                     SELECT p.person, c.id, c.name FROM people p JOIN conversations c ON c.id = p.conversation
                     WHERE p.guest = 1 AND c.kind = 'channel' ORDER BY c.name_key
                     """, reader => (Person: reader.GetString(0), Channel: new ChatGuestChannel(reader.GetString(1), reader.GetString(2))))
                     .GroupBy(row => row.Person, StringComparer.Ordinal))
            channels[group.Key] = group.Select(row => row.Channel).ToList();
        return channels;
    }

    /// <summary>
    /// Takes a guest out of everything, as an administrator may from Settings. Their messages stay, under their name; their
    /// sign-ins and their link to come back by stop working.
    /// </summary>
    public void RemoveGuest(string guestId)
    {
        if (host.RootPath is { } root && File.Exists(Path.Combine(root, ChatStore.DirectoryName, ChatStore.DatabaseName)))
        {
            using var connection = new ChatStore(root).Open();
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                var known = guests.Find(guestId) is not null;
                var channels = Sql.Rows(connection, transaction, "SELECT conversation FROM people WHERE person = $id AND guest = 1",
                    reader => reader.GetString(0), ("$id", guestId));
                var requests = Sql.Run(connection, transaction, "DELETE FROM requests WHERE person = $id", ("$id", guestId));
                if (!known && channels.Count == 0 && requests == 0) throw GuestNotFound();
                foreach (var conversation in channels)
                    RemovePerson(connection, transaction, conversation, guestId);
                if (requests > 0) Change(connection, transaction, null, null, "channels");
                ForgetGuest(connection, transaction, guestId);
                transaction.Commit();
            }
            Changed();
        }
        else
        {
            if (guests.Find(guestId) is null) throw GuestNotFound();
            guests.Remove(guestId);
        }
    }

    private static LibraryException GuestNotFound() =>
        new("There’s no such guest. They may have been removed already.", "not_found");

    /// <summary>
    /// Guests in no channel any more are gone (docs/chat.md, Removing guests), whoever they had direct messages with: their messages stay, under the name they
    /// had, and they can't sign in again by any link of theirs. One who has asked to join a space stays until they're
    /// answered, or they'd never learn that they were.
    /// </summary>
    private void LetGo(SqliteConnection connection, IEnumerable<string> guestIds)
    {
        foreach (var guest in guestIds.Distinct(StringComparer.Ordinal))
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            if (Sql.Number(connection, transaction, """
                    SELECT (SELECT COUNT(*) FROM people p JOIN conversations c ON c.id = p.conversation WHERE p.person = $id AND c.kind = 'channel')
                         + (SELECT COUNT(*) FROM requests WHERE person = $id)
                    """, ("$id", guest)) > 0) continue;
            // Direct messages keep nobody here: with no channel, there's nobody left they could write to.
            foreach (var direct in Sql.Rows(connection, transaction, "SELECT conversation FROM people WHERE person = $id",
                         reader => reader.GetString(0), ("$id", guest)))
                RemovePerson(connection, transaction, direct, guest);
            ForgetGuest(connection, transaction, guest);
            transaction.Commit();
        }
    }

    private void ForgetGuest(SqliteConnection connection, SqliteTransaction transaction, string guest)
    {
        Sql.Run(connection, transaction, "UPDATE persons SET gone = 1 WHERE id = $id AND guest = 1", ("$id", guest));
        Sql.Run(connection, transaction, "DELETE FROM removed WHERE person = $id", ("$id", guest));
        ForgetBlocks(connection, transaction, guest);
        // Revoke sign-ins before releasing the chat write lock. Removal can be retried if this transaction fails to commit.
        guests.Remove(guest);
    }

    /// <summary>
    /// Takes at least <paramref name="needed"/> more bytes of a guest's allowance for the day for an upload under way, and
    /// up to <see cref="GuestHoldStep"/>, so the database isn't asked at every read; or nothing, when it doesn't fit. What
    /// fits is a day's worth, less what they've sent or are about to and what their other uploads under way hold, asked
    /// all at once under one lock, so uploads started together can't each be given the whole of it.
    /// </summary>
    private long HoldGuestBytes(ChatStore store, string guestId, long needed)
    {
        lock (_guestHeld)
        {
            var left = options.GuestBytesADay - GuestUsed(store, guestId) - _guestHeld.GetValueOrDefault(guestId);
            if (needed > left) return 0;
            var take = Math.Min(Math.Max(needed, GuestHoldStep), left);
            _guestHeld[guestId] = _guestHeld.GetValueOrDefault(guestId) + take;
            return take;
        }
    }

    private void LetGoGuestBytes(string guestId, long held)
    {
        if (held == 0) return;
        lock (_guestHeld)
        {
            var still = _guestHeld.GetValueOrDefault(guestId) - held;
            if (still > 0) _guestHeld[guestId] = still;
            else _guestHeld.Remove(guestId);
        }
    }

    /// <summary>What a guest has attached in the last day: sent, or waiting to be.</summary>
    private long GuestUsed(ChatStore store, string guestId)
    {
        using var connection = store.Open();
        var since = Sql.Time(options.Clock.GetUtcNow().AddDays(-1));
        return Sql.Number(connection, null, """
            SELECT (SELECT COALESCE(SUM(size), 0) FROM uploads WHERE person = $me AND created_at > $since)
                 + (SELECT COALESCE(SUM(a.size), 0) FROM attachments a JOIN messages m ON m.id = a.message
                    WHERE m.author = $me AND m.created_at > $since)
            """, ("$me", guestId), ("$since", since));
    }

    private static LibraryException NotOpen() =>
        new("This invitation isn’t open any more. Ask whoever sent it for another.", "not_found");
}
