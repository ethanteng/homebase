using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Direct messages with a guest in them (docs/chat.md, Direct messages with guests): between two people who share a
/// channel or a space, waiting as a request until whoever they're to accepts, and ended by blocking or by no longer
/// sharing anything. Accounts among themselves have none of this: everybody with Chat can write to everybody else with it.
/// </summary>
public sealed partial class ChatService
{
    /// <summary>Nothing has been written yet: the first message is a request.</summary>
    public const string DirectNew = "new";
    /// <summary>The person's request hasn't been accepted, or has been turned down, which they aren't told.</summary>
    public const string DirectWaiting = "waiting";
    /// <summary>Somebody's request to the person, which is theirs to accept.</summary>
    public const string DirectRequest = "request";
    public const string DirectOpen = "open";
    /// <summary>The person blocked the other.</summary>
    public const string DirectBlocked = "blocked";
    /// <summary>Neither can write: they share nothing now, one of them has gone, or the other blocked the person, which isn't said.</summary>
    public const string DirectEnded = "ended";

    /// <summary>How many people a guest can write to for the first time in an hour (docs/chat.md, Keeping it from being abused).</summary>
    public const int GuestDirectsAnHour = 20;

    /// <summary>The threads of direct messages, in place of a space's id where threads are asked for by space.</summary>
    public const string InDirect = "direct";

    /// <summary>
    /// Everybody the person could write to where one of the two is a guest: whoever is in a channel with them, or in the
    /// same space, unless the space has that turned off or either has blocked the other. An archived channel is over, and
    /// counts for nothing. Everything about who a guest may write to, or be written to by, is decided here.
    /// </summary>
    private static HashSet<string> Writable(SqliteConnection connection, SqliteTransaction? transaction, string me,
        Dictionary<string, ChatPerson> directory, string? only = null) =>
        Sql.Rows(connection, transaction, """
            SELECT DISTINCT o.person, o.guest FROM people p
            JOIN conversations c ON c.id = p.conversation
            JOIN conversations d ON d.id = c.id OR d.space = c.space
            JOIN people o ON o.conversation = d.id
            LEFT JOIN spaces s ON s.id = c.space
            WHERE p.person = $me AND o.person <> $me AND (p.guest = 1 OR o.guest = 1) AND ($only IS NULL OR o.person = $only)
              AND c.kind = 'channel' AND c.archived_at IS NULL AND d.kind = 'channel' AND d.archived_at IS NULL
              AND (c.space IS NULL OR s.messages = 1)
              AND NOT EXISTS (SELECT 1 FROM blocks b
                  WHERE (b.person = $me AND b.blocked = o.person) OR (b.person = o.person AND b.blocked = $me))
            """, reader => (Person: reader.GetString(0), Guest: reader.GetInt64(1) != 0), ("$me", me), ("$only", only))
        .Where(other => other.Guest || (directory.TryGetValue(other.Person, out var account) && account.Active))
        .Select(other => other.Person).ToHashSet(StringComparer.Ordinal);

    /// <summary>Who the person has blocked.</summary>
    private static List<string> BlockedBy(SqliteConnection connection, string me) =>
        Sql.Rows(connection, null, "SELECT blocked FROM blocks WHERE person = $me ORDER BY blocked", reader => reader.GetString(0), ("$me", me));

    private static bool IsGuest(SqliteConnection connection, SqliteTransaction? transaction, string person) =>
        Sql.Number(connection, transaction, "SELECT COUNT(*) FROM persons WHERE id = $id AND guest = 1", ("$id", person)) > 0;

    /// <summary>
    /// How the person stands with direct messages that have a guest in them, or null for any other conversation. Asked
    /// inside the transaction that writes, it holds until the message is kept: blocking takes the same lock.
    /// </summary>
    private static string? StateOf(SqliteConnection connection, SqliteTransaction? transaction, string me, Row row,
        Dictionary<string, ChatPerson> directory, IReadOnlySet<string>? writable = null)
    {
        if (row.Kind != Direct || row.DirectKey?.Split(',') is not { Length: 2 } both) return null;
        var other = both[0] == me ? both[1] : both[0];
        if (!IsGuest(connection, transaction, me) && !IsGuest(connection, transaction, other)) return null;
        if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM blocks WHERE person = $me AND blocked = $other",
                ("$me", me), ("$other", other)) > 0)
            return DirectBlocked;
        if (!(writable ?? Writable(connection, transaction, me, directory, other)).Contains(other)) return DirectEnded;
        var pending = Sql.Rows(connection, transaction, "SELECT person FROM people WHERE conversation = $id AND pending = 1",
            reader => reader.GetString(0), ("$id", row.Id));
        if (pending.Count == 0) return DirectOpen;
        // Nobody is asking until something is written, whichever of them the conversation waits for.
        if (!HasMessages(connection, transaction, row.Id)) return DirectNew;
        return pending.Contains(me, StringComparer.Ordinal) ? DirectRequest : DirectWaiting;
    }

    private static bool HasMessages(SqliteConnection connection, SqliteTransaction? transaction, string id) =>
        Sql.Number(connection, transaction, "SELECT COUNT(*) FROM messages WHERE conversation = $id AND deleted_at IS NULL", ("$id", id)) > 0;

    /// <summary>
    /// Refuses what would reach the other person while it can't: answering a request accepts it, and a request is one
    /// message until it's accepted.
    /// </summary>
    private static void RequireWritable(string? state)
    {
        if (state is DirectBlocked) throw new LibraryException("You blocked them. Unblock them to write to them.", "forbidden");
        if (state is DirectEnded) throw CantWrite();
        if (state is DirectWaiting) throw new LibraryException("You can write more once they accept your message.", "forbidden");
    }

    /// <summary>As <see cref="RequireWritable"/>, for what isn't a message: changing one's own is fine while it waits.</summary>
    private static void RequireReachable(string? state)
    {
        if (state is not DirectWaiting) RequireWritable(state);
    }

    /// <summary>
    /// Makes the person the one asking, as they write the first message, whoever opened the conversation last. The other
    /// sees it even if they had closed it empty, unless they've turned the person down, who had written to them by then.
    /// </summary>
    private static void Ask(SqliteConnection connection, SqliteTransaction transaction, string me, string id) =>
        Sql.Run(connection, transaction, """
            UPDATE people SET pending = CASE WHEN person = $me THEN 0 ELSE 1 END,
                closed = CASE WHEN EXISTS (SELECT 1 FROM messages WHERE conversation = $id AND author = $me) THEN closed ELSE 0 END
            WHERE conversation = $id
            """, ("$id", id), ("$me", me));

    private static LibraryException CantWrite() => new("You can’t message them any more.", "forbidden");

    /// <summary>
    /// Opens the direct messages between two people where one is a guest, making them the first time. Anybody the person
    /// can't write to answers the same, whoever they are and whether they're there at all.
    /// </summary>
    private ChatConversation StartWithGuest(ChatCaller caller, string other)
    {
        var directory = Everybody();
        var key = string.Join(',', new[] { caller.Id, other }.Order(StringComparer.Ordinal));
        using var connection = Store().Open();
        string id;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var existing = Sql.Rows(connection, transaction, """
                SELECT c.id FROM conversations c JOIN people p ON p.conversation = c.id AND p.person = $me WHERE c.direct_key = $key
                """, reader => reader.GetString(0), ("$key", key), ("$me", caller.Id)).FirstOrDefault();
            if (existing is not null)
            {
                id = existing;
                // Nothing in it: theirs to write in now, whoever opened it first. Writing decides who asks.
                if (!HasMessages(connection, transaction, id)
                    && Sql.Number(connection, transaction, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $me AND pending = 1",
                        ("$id", id), ("$me", caller.Id)) > 0)
                    Sql.Run(connection, transaction, "UPDATE people SET pending = CASE WHEN person = $me THEN 0 ELSE 1 END WHERE conversation = $id",
                        ("$id", id), ("$me", caller.Id));
                Sql.Run(connection, transaction, "UPDATE people SET closed = 0 WHERE conversation = $id AND person = $me",
                    ("$id", id), ("$me", caller.Id));
                Change(connection, transaction, id, caller.Id, "opened");
            }
            else
            {
                if (!Writable(connection, transaction, caller.Id, directory, other).Contains(other)
                    || (!directory.ContainsKey(other) && guests.Find(other) is null))
                    throw new LibraryException("You can’t message them.", "not_found");
                var now = options.Clock.GetUtcNow();
                if (caller.Guest && Sql.Number(connection, transaction,
                        "SELECT COUNT(*) FROM conversations WHERE kind = 'direct' AND created_by = $me AND created_at > $since",
                        ("$me", caller.Id), ("$since", Sql.Time(now.AddHours(-1)))) >= GuestDirectsAnHour)
                    throw new LibraryException("You’ve written to a lot of people. Try again in an hour.", "too_many_attempts");
                id = Ids.New();
                Sql.Run(connection, transaction, """
                    INSERT INTO conversations(id, kind, direct_key, private, created_by, created_at) VALUES ($id, 'direct', $key, 1, $by, $at)
                    """, ("$id", id), ("$key", key), ("$by", caller.Id), ("$at", Sql.Time(now)));
                AddPerson(connection, transaction, id, caller.Id, caller.Guest, readTo: 0, directory);
                AddPerson(connection, transaction, id, other, !directory.ContainsKey(other), readTo: 0, directory);
                Sql.Run(connection, transaction, "UPDATE people SET pending = 1 WHERE conversation = $id AND person = $other",
                    ("$id", id), ("$other", other));
            }
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>Accepts somebody's request, so both can write; or turns it down, which takes it out of the list and tells nobody.</summary>
    public ChatConversation AnswerDirect(ChatCaller caller, string id, bool accept)
    {
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, _) = Reach(connection, transaction, caller, id);
            // Accepted or turned down already, on another device: there's nothing left to do. Nor is there while nothing
            // is written, which is nobody's request.
            if (accept)
            {
                if (HasMessages(connection, transaction, row.Id) && Sql.Run(connection, transaction, "UPDATE people SET pending = 0 WHERE conversation = $id AND person = $me AND pending = 1",
                        ("$id", row.Id), ("$me", caller.Id)) > 0)
                    Change(connection, transaction, row.Id, null, "conversation");
            }
            else if (Sql.Run(connection, transaction, """
                         UPDATE people SET closed = 1, read_to = MAX(read_to, $last) WHERE conversation = $id AND person = $me AND pending = 1
                         """, ("$id", row.Id), ("$me", caller.Id), ("$last", row.LastMessage)) > 0)
                Change(connection, transaction, row.Id, caller.Id, "closed");
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Blocks somebody, or stops blocking them, where one of the two is a guest. Neither can write to the other while it
    /// lasts; they still see each other in the channels they're both in. Whoever is blocked isn't told.
    /// </summary>
    public void Block(ChatCaller caller, string person, bool on)
    {
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            if (person == caller.Id || !Ids.IsId(person)
                || Sql.Number(connection, transaction, "SELECT COUNT(*) FROM persons WHERE id = $id AND gone = 0", ("$id", person)) == 0)
                throw new LibraryException("They aren’t here any more.", "not_found");
            if (!caller.Guest && !IsGuest(connection, transaction, person)) throw new LibraryException("Only guests can be blocked.", "invalid");
            var changed = on
                ? Sql.Run(connection, transaction, "INSERT OR IGNORE INTO blocks(person, blocked, at) VALUES ($me, $person, $at)",
                    ("$me", caller.Id), ("$person", person), ("$at", Sql.Time(options.Clock.GetUtcNow())))
                : Sql.Run(connection, transaction, "DELETE FROM blocks WHERE person = $me AND blocked = $person",
                    ("$me", caller.Id), ("$person", person));
            // A retry must leave any decision made about the conversation since the first attempt intact.
            if (changed == 0) return;

            var key = string.Join(',', new[] { caller.Id, person }.Order(StringComparer.Ordinal));
            var conversation = Sql.Rows(connection, transaction, "SELECT id, last_message FROM conversations WHERE direct_key = $key",
                reader => (Id: reader.GetString(0), Last: reader.GetInt64(1)), ("$key", key)).Cast<(string Id, long Last)?>().FirstOrDefault();
            // Out of the blocker's list with what was written in it seen, and back when they change their mind.
            if (conversation is { } direct)
                Sql.Run(connection, transaction, """
                    UPDATE people SET closed = $on, read_to = CASE WHEN $on = 1 THEN MAX(read_to, $last) ELSE read_to END
                    WHERE conversation = $id AND person = $me
                    """, ("$id", direct.Id), ("$me", caller.Id), ("$last", direct.Last), ("$on", on ? 1 : 0));
            foreach (var one in new[] { caller.Id, person }) Change(connection, transaction, conversation?.Id, one, "blocked");
            transaction.Commit();
        }
        Changed();
    }

    /// <summary>Whether somebody can be on the call in a conversation: in it, and able to write in it.</summary>
    public bool CanCall(string person, string conversation)
    {
        if (!IsIn(person, conversation)) return false;
        using var connection = Store().Open();
        return Find(connection, null, conversation) is { } row
            && (row.Kind != Direct || StateOf(connection, null, person, row, Everybody()) is null or DirectOpen);
    }

    /// <summary>Forgets who somebody who's gone had blocked, and who had blocked them.</summary>
    private static void ForgetBlocks(SqliteConnection connection, SqliteTransaction transaction, string person) =>
        Sql.Run(connection, transaction, "DELETE FROM blocks WHERE person = $id OR blocked = $id", ("$id", person));
}
