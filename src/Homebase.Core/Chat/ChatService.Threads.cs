using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Threads and reactions (docs/chat.md, Threads and Reactions), and how a message is put together for whoever is asking:
/// its attachments, its reactions, its GIF, its thread as they see it, and, for a reply shown in the conversation too,
/// the start of what it answers.
/// </summary>
public sealed partial class ChatService
{
    /// <summary>How many threads a page of somebody's list of them has.</summary>
    public const int ThreadsPage = 30;

    /// <summary>How many times a guest can react, or take a reaction back, in a minute (docs/chat.md, Keeping it from being abused).</summary>
    private const int GuestReactionsAMinute = 60;

    // When each guest last reacted or took a reaction back, kept apart from the reactions themselves: counted from
    // those, taking one back would give back what adding it used, and a guest could add and take back for ever.
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _reacted = new(StringComparer.Ordinal);

    /// <summary>How many of the people who last replied a thread names.</summary>
    private const int RepliersShown = 3;

    // ───────────────────────────── Threads ─────────────────────────────

    /// <summary>
    /// A thread: the message it's on and a page of its replies, oldest first: the newest, those before a reply, or those
    /// after one, as a conversation's messages are paged. Asking with a reply finds the thread it's in. Anybody who can
    /// read the conversation can read its threads.
    /// </summary>
    public ChatThread Thread(ChatCaller caller, long messageId, long? before, long? after, int? limit)
    {
        var most = Math.Clamp(limit ?? LargestPage, 1, LargestPage);
        var directory = Everybody();
        using var connection = Store().Open();
        var (row, _, parent) = ThreadOf(connection, null, caller, messageId);
        var stored = Sql.Rows(connection, null, $"SELECT {MessageColumns} FROM messages m WHERE m.id = $id", ReadStored, ("$id", parent))
            .Single();
        var forward = after is not null;
        var replies = Sql.Rows(connection, null, forward
                ? $"""
                    SELECT {MessageColumns} FROM messages m
                    WHERE m.thread = $parent AND m.id > $after ORDER BY m.id LIMIT $most
                    """
                : $"""
                    SELECT {MessageColumns} FROM messages m
                    WHERE m.thread = $parent AND ($before IS NULL OR m.id < $before) ORDER BY m.id DESC LIMIT $most
                    """,
            ReadStored, ("$parent", parent), ("$after", after), ("$before", before), ("$most", most + 1));
        var more = replies.Count > most;
        if (more) replies.RemoveAt(replies.Count - 1);
        if (!forward) replies.Reverse();
        var messages = Build(connection, caller.Id, [stored, .. replies]);
        var follower = Follower(connection, null, parent, caller.Id);
        return new ChatThread(messages[0], messages.Skip(1).ToList(), Named(connection, caller, [row.Id], messages, directory), more,
            follower?.ReadTo ?? 0, follower?.Following ?? false);
    }

    /// <summary>How far the person has read in a thread they follow, or have followed. It only ever moves on.</summary>
    public void ReadThread(ChatCaller caller, long messageId, long to)
    {
        using var connection = Store().Open();
        var notify = false;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, _, parent) = ThreadOf(connection, transaction, caller, messageId);
            var newest = Sql.Number(connection, transaction, "SELECT COALESCE(MAX(id), 0) FROM messages WHERE thread = $parent",
                ("$parent", parent));
            var upTo = Math.Min(to, newest);
            if (Sql.Run(connection, transaction,
                    "UPDATE followers SET read_to = $to WHERE message = $parent AND person = $me AND read_to < $to",
                    ("$parent", parent), ("$me", caller.Id), ("$to", upTo)) > 0)
            {
                Change(connection, transaction, row.Id, caller.Id, "thread");
                notify = true;
            }
            transaction.Commit();
        }
        if (notify) Changed();
    }

    /// <summary>
    /// Follows a thread, or stops following it, for somebody in its conversation. Following one counts what's in it
    /// already as seen, since they're looking at it.
    /// </summary>
    public bool Follow(ChatCaller caller, long messageId, bool on)
    {
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing, parent) = ThreadOf(connection, transaction, caller, messageId);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to follow its threads.", "forbidden");
            var newest = Sql.Number(connection, transaction, "SELECT COALESCE(MAX(id), 0) FROM messages WHERE thread = $parent",
                ("$parent", parent));
            Sql.Run(connection, transaction, """
                INSERT INTO followers(message, person, read_to, following) VALUES ($parent, $me, $newest, $on)
                ON CONFLICT(message, person) DO UPDATE SET following = excluded.following,
                    read_to = CASE WHEN excluded.following = 1 THEN MAX(read_to, excluded.read_to) ELSE read_to END
                """, ("$parent", parent), ("$me", caller.Id), ("$newest", newest), ("$on", on ? 1 : 0));
            Change(connection, transaction, row.Id, caller.Id, "thread");
            transaction.Commit();
        }
        Changed();
        return on;
    }

    /// <summary>
    /// The threads somebody follows, in conversations they're still in, the one with the newest reply first: a page of
    /// them, or the page after a thread whose newest reply is <paramref name="before"/>.
    /// </summary>
    /// <param name="space">A space ID, "direct" for direct messages, "home" for channels without a space, an empty string
    /// for everything without a space, or null for all threads.</param>
    public ChatThreads Threads(ChatCaller caller, long? before, int? limit, string? space = null)
    {
        var most = Math.Clamp(limit ?? ThreadsPage, 1, LargestPage);
        var directory = Everybody();
        using var connection = Store().Open();
        var followed = Sql.Rows(connection, null, """
            SELECT message, latest FROM (
                SELECT f.message AS message,
                    (SELECT MAX(r.id) FROM messages r WHERE r.thread = f.message AND r.deleted_at IS NULL) AS latest
                FROM followers f
                JOIN messages p ON p.id = f.message
                JOIN people pe ON pe.conversation = p.conversation AND pe.person = f.person
                JOIN conversations c ON c.id = p.conversation
                WHERE f.person = $me AND f.following = 1 AND (
                    $space IS NULL OR c.space = $space
                    OR (c.space IS NULL AND ($space = '' OR ($space = 'home' AND c.kind = 'channel')))
                    OR ($space = 'direct' AND c.kind = 'direct')))
            WHERE latest IS NOT NULL AND ($before IS NULL OR latest < $before)
            ORDER BY latest DESC LIMIT $most
            """, reader => (Message: reader.GetInt64(0), Latest: reader.GetInt64(1)),
            ("$me", caller.Id), ("$before", before), ("$most", most + 1), ("$space", space));
        var more = followed.Count > most;
        if (more) followed.RemoveAt(followed.Count - 1);
        var ids = JsonSerializer.Serialize(followed.SelectMany(thread => new[] { thread.Message, thread.Latest }));
        var stored = Sql.Rows(connection, null,
            $"SELECT {MessageColumns} FROM messages m WHERE m.id IN (SELECT value FROM json_each($ids))", ReadStored, ("$ids", ids));
        var built = Build(connection, caller.Id, stored).ToDictionary(message => message.Id);
        var threads = followed.Select(thread => new ChatFollowed(built[thread.Message], built[thread.Latest])).ToList();
        var messages = threads.SelectMany(thread => new[] { thread.Message, thread.Latest }).ToList();
        return new ChatThreads(threads,
            Named(connection, caller, messages.Select(message => message.Conversation).Distinct(StringComparer.Ordinal), messages, directory),
            more);
    }

    /// <summary>
    /// How many threads the person follows, in conversations they're in, have replies from others they haven't seen. A
    /// reply sent to the conversation too is new there, and isn't counted again here.
    /// </summary>
    /// <param name="space">Only those in this space, or in direct messages (<see cref="InDirect"/>), if there is one.</param>
    private static int UnreadThreads(SqliteConnection connection, string me, string? space = null) =>
        (int)Sql.Number(connection, null, """
            SELECT COUNT(*) FROM followers f
            JOIN messages p ON p.id = f.message
            JOIN people pe ON pe.conversation = p.conversation AND pe.person = f.person
            JOIN conversations c ON c.id = p.conversation
            WHERE f.person = $me AND f.following = 1 AND ($space IS NULL OR c.space = $space OR (c.kind = 'direct' AND $space = 'direct')) AND EXISTS (
                SELECT 1 FROM messages r
                WHERE r.thread = f.message AND r.id > f.read_to AND r.author <> $me AND r.deleted_at IS NULL
                  AND r.shown = 0)
            """, ("$me", me), ("$space", space));

    /// <summary>
    /// The conversation a message is in, as the person may see it, and the thread it's in: its own, or, for a reply, the
    /// one it replies in.
    /// </summary>
    private (Row Row, Standing Standing, long Parent) ThreadOf(SqliteConnection connection, SqliteTransaction? transaction,
        ChatCaller caller, long messageId)
    {
        var found = Sql.Rows(connection, transaction, "SELECT conversation, thread FROM messages WHERE id = $id",
                reader => (Conversation: reader.GetString(0), Thread: reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1)),
                ("$id", messageId))
            .Cast<(string Conversation, long? Thread)?>().FirstOrDefault()
            ?? throw new LibraryException("That message isn’t here any more.", "not_found");
        var (row, standing) = Reach(connection, transaction, caller, found.Conversation);
        return (row, standing, found.Thread ?? messageId);
    }

    private sealed record FollowerRow(long ReadTo, bool Following);

    private static FollowerRow? Follower(SqliteConnection connection, SqliteTransaction? transaction, long parent, string person) =>
        Sql.Rows(connection, transaction, "SELECT read_to, following FROM followers WHERE message = $parent AND person = $person",
            reader => new FollowerRow(reader.GetInt64(0), reader.GetInt64(1) != 0), ("$parent", parent), ("$person", person))
        .FirstOrDefault();

    /// <summary>Who follows a thread now.</summary>
    private static List<string> Following(SqliteConnection connection, SqliteTransaction transaction, long parent) =>
        Sql.Rows(connection, transaction, "SELECT person FROM followers WHERE message = $parent AND following = 1",
            reader => reader.GetString(0), ("$parent", parent));

    /// <summary>
    /// Who follows a thread once a reply is sent in it: whoever wrote the message, as its first reply comes; whoever
    /// replied, who has seen what they wrote; and whoever the reply mentions, again even if they had stopped. In direct
    /// messages, everybody in them, unless they've stopped. Each of them is told the thread changed.
    /// </summary>
    private static void FollowReply(SqliteConnection connection, SqliteTransaction transaction, Row row, long parent, string author,
        long replyId)
    {
        Sql.Run(connection, transaction, """
            INSERT OR IGNORE INTO followers(message, person, read_to, following)
            SELECT id, author, 0, 1 FROM messages WHERE id = $parent
            """, ("$parent", parent));
        if (row.Kind == Direct)
            Sql.Run(connection, transaction, """
                INSERT OR IGNORE INTO followers(message, person, read_to, following)
                SELECT $parent, person, 0, 1 FROM people WHERE conversation = $id
                """, ("$parent", parent), ("$id", row.Id));
        Sql.Run(connection, transaction, """
            INSERT INTO followers(message, person, read_to, following) VALUES ($parent, $me, $reply, 1)
            ON CONFLICT(message, person) DO UPDATE SET following = 1, read_to = MAX(read_to, excluded.read_to)
            """, ("$parent", parent), ("$me", author), ("$reply", replyId));
        FollowMentioned(connection, transaction, parent, replyId);
    }

    /// <summary>Whoever a reply mentions follows its thread, again if they'd stopped.</summary>
    private static void FollowMentioned(SqliteConnection connection, SqliteTransaction transaction, long parent, long replyId) =>
        Sql.Run(connection, transaction, """
            INSERT INTO followers(message, person, read_to, following)
            SELECT $parent, person, 0, 1 FROM mentions WHERE message = $reply
            ON CONFLICT(message, person) DO UPDATE SET following = 1
            """, ("$parent", parent), ("$reply", replyId));

    /// <summary>Tells everybody following a thread, on their other devices too, that it changed.</summary>
    private static void ThreadChanged(SqliteConnection connection, SqliteTransaction transaction, Row row, long parent)
    {
        foreach (var person in Following(connection, transaction, parent))
            Change(connection, transaction, row.Id, person, "thread");
    }

    // ───────────────────────────── Reactions ─────────────────────────────

    /// <summary>
    /// Reacts to a message with an emoji, or takes the reaction back. Anybody who can write in the conversation can, on
    /// any message that's still there. Nobody is told; whoever is looking sees it.
    /// </summary>
    public ChatMessage React(ChatCaller caller, long messageId, string? emoji, bool on)
    {
        var chosen = ChatEmoji.Check(emoji) ?? throw new LibraryException("Choose an emoji to react with.", "invalid");
        var directory = Everybody();
        using var connection = Store().Open();
        var changed = false;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var found = Sql.Rows(connection, transaction, "SELECT conversation, deleted_at FROM messages WHERE id = $id",
                    reader => (Conversation: reader.GetString(0), Deleted: !reader.IsDBNull(1)), ("$id", messageId))
                .Cast<(string Conversation, bool Deleted)?>().FirstOrDefault();
            if (found is not { Deleted: false } message) throw new LibraryException("That message isn’t here any more.", "not_found");
            var (row, standing) = Reach(connection, transaction, caller, message.Conversation);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to react in it.", "forbidden");
            if (row.Archived) throw Archived();
            var state = StateOf(connection, transaction, caller.Id, row, directory);
            RequireReachable(state);
            if (state is DirectRequest) throw new LibraryException("Accept the message first.", "forbidden");
            var now = options.Clock.GetUtcNow();
            if (on)
            {
                var there = Sql.Rows(connection, transaction, "SELECT DISTINCT emoji FROM reactions WHERE message = $message",
                    reader => reader.GetString(0), ("$message", messageId));
                if (!there.Contains(chosen, StringComparer.Ordinal) && there.Count >= ChatEmoji.MostOnAMessage)
                    throw new LibraryException(
                        $"A message can have up to {ChatEmoji.MostOnAMessage} different reactions. Choose one it has already.", "invalid");
            }
            if (caller.Guest) Reacting(caller.Id, now);
            if (on)
            {
                changed = Sql.Run(connection, transaction, """
                    INSERT OR IGNORE INTO reactions(message, person, emoji, created_at) VALUES ($message, $me, $emoji, $at)
                    """, ("$message", messageId), ("$me", caller.Id), ("$emoji", chosen), ("$at", Sql.Time(now))) > 0;
                if (changed) Remember(connection, transaction, caller.Id, directory, caller.Guest);
            }
            else
                changed = Sql.Run(connection, transaction,
                    "DELETE FROM reactions WHERE message = $message AND person = $me AND emoji = $emoji",
                    ("$message", messageId), ("$me", caller.Id), ("$emoji", chosen)) > 0;
            if (changed) Change(connection, transaction, row.Id, null, "message");
            transaction.Commit();
        }
        if (changed) Changed();
        return Message(connection, caller.Id, messageId);
    }

    /// <summary>
    /// Counts a guest's reacting, adding or taking back alike, and refuses it past <see cref="GuestReactionsAMinute"/>
    /// in a minute.
    /// </summary>
    private void Reacting(string guest, DateTimeOffset now)
    {
        var recent = _reacted.GetOrAdd(guest, _ => new Queue<DateTimeOffset>());
        lock (recent)
        {
            while (recent.Count > 0 && recent.Peek() <= now.AddMinutes(-1)) recent.Dequeue();
            if (recent.Count >= GuestReactionsAMinute)
                throw new LibraryException("That’s a lot of reactions at once. Wait a minute, then try again.", "too_many_attempts");
            recent.Enqueue(now);
        }
    }

    // ───────────────────────────── A message, put together ─────────────────────────────

    /// <summary>A message as it's kept.</summary>
    private sealed record Stored(
        long Id, string Conversation, string Author, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt,
        bool Deleted, long? Thread, bool Shown, string? Gif, bool Call);

    private const string MessageColumns =
        "m.id, m.conversation, m.author, m.body, m.created_at, m.edited_at, m.deleted_at, m.thread, m.shown, m.gif, m.call";

    private static Stored ReadStored(SqliteDataReader reader) => new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
        reader.GetString(3), reader.Time(4)!.Value, reader.Time(5), !reader.IsDBNull(6), reader.IsDBNull(7) ? null : reader.GetInt64(7),
        reader.GetInt64(8) != 0, reader.Text(9), reader.GetInt64(10) != 0);

    /// <summary>One message, put together for the person asking.</summary>
    private static ChatMessage Message(SqliteConnection connection, string me, long id) =>
        Build(connection, me,
            Sql.Rows(connection, null, $"SELECT {MessageColumns} FROM messages m WHERE m.id = $id", ReadStored, ("$id", id))).Single();

    /// <summary>
    /// Messages, in the order given, as the person asking sees them: with their attachments, reactions and GIF unless
    /// they've been deleted; each one's thread, if it has replies; and for a reply shown in the conversation too, the
    /// start of what it answers.
    /// </summary>
    private static List<ChatMessage> Build(SqliteConnection connection, string me, IReadOnlyList<Stored> rows)
    {
        if (rows.Count == 0) return [];
        var ids = JsonSerializer.Serialize(rows.Select(row => row.Id));
        var attachments = Sql.Rows(connection, null, """
                SELECT id, message, name, size FROM attachments
                WHERE message IN (SELECT value FROM json_each($ids)) ORDER BY message, position
                """, reader => (Message: reader.GetInt64(1), Attachment: Attachment(reader.GetString(0), reader.GetString(2), reader.GetInt64(3))),
                ("$ids", ids))
            .ToLookup(pair => pair.Message, pair => pair.Attachment);
        var reactions = Sql.Rows(connection, null, """
                SELECT message, emoji, person FROM reactions
                WHERE message IN (SELECT value FROM json_each($ids)) ORDER BY message, created_at, rowid
                """, reader => (Message: reader.GetInt64(0), Emoji: reader.GetString(1), Person: reader.GetString(2)), ("$ids", ids))
            .ToLookup(reaction => reaction.Message);

        // Threads, for the messages that can have one.
        var parents = JsonSerializer.Serialize(rows.Where(row => row.Thread is null).Select(row => row.Id));
        var counts = Sql.Rows(connection, null, """
                SELECT thread, COUNT(*), MAX(created_at) FROM messages
                WHERE thread IN (SELECT value FROM json_each($ids)) AND deleted_at IS NULL GROUP BY thread
                """, reader => (Thread: reader.GetInt64(0), Count: reader.GetInt32(1), LastAt: reader.Time(2)), ("$ids", parents))
            .ToDictionary(count => count.Thread);
        var repliers = counts.Count == 0
            ? Enumerable.Empty<(long Thread, string Author)>().ToLookup(pair => pair.Thread, pair => pair.Author)
            : Sql.Rows(connection, null, """
                    SELECT thread, author, MAX(id) AS last FROM messages
                    WHERE thread IN (SELECT value FROM json_each($ids)) AND deleted_at IS NULL
                    GROUP BY thread, author ORDER BY thread, last DESC
                    """, reader => (Thread: reader.GetInt64(0), Author: reader.GetString(1)), ("$ids", parents))
                .ToLookup(pair => pair.Thread, pair => pair.Author);
        var following = counts.Count == 0
            ? new HashSet<long>()
            : Sql.Rows(connection, null, """
                    SELECT message FROM followers
                    WHERE person = $me AND following = 1 AND message IN (SELECT value FROM json_each($ids))
                    """, reader => reader.GetInt64(0), ("$me", me), ("$ids", parents))
                .ToHashSet();
        var unread = following.Count == 0
            ? new Dictionary<long, int>()
            : Sql.Rows(connection, null, """
                    SELECT r.thread, COUNT(*) FROM messages r
                    JOIN followers f ON f.message = r.thread AND f.person = $me AND f.following = 1
                    WHERE r.thread IN (SELECT value FROM json_each($ids)) AND r.id > f.read_to AND r.author <> $me
                      AND r.deleted_at IS NULL AND r.shown = 0
                    GROUP BY r.thread
                    """, reader => (Thread: reader.GetInt64(0), Count: reader.GetInt32(1)), ("$me", me), ("$ids", parents))
                .ToDictionary(pair => pair.Thread, pair => pair.Count);

        // What replies shown in the conversation answer.
        var answered = rows.Where(row => row.Shown && row.Thread is not null).Select(row => row.Thread!.Value).Distinct().ToList();
        var answers = answered.Count == 0
            ? new Dictionary<long, ChatPreview>()
            : Sql.Rows(connection, null, """
                    SELECT m.id, m.author, m.body, m.gif IS NOT NULL, m.deleted_at IS NOT NULL,
                        (SELECT COUNT(*) FROM attachments a WHERE a.message = m.id)
                    FROM messages m WHERE m.id IN (SELECT value FROM json_each($ids))
                    """, reader => (Id: reader.GetInt64(0), Preview: reader.GetInt64(4) != 0
                        ? new ChatPreview(reader.GetString(1), "", 0)
                        : new ChatPreview(reader.GetString(1), reader.GetInt64(3) != 0 ? GifText : Excerpt(reader.GetString(2)),
                            reader.GetInt32(5))),
                    ("$ids", JsonSerializer.Serialize(answered)))
                .ToDictionary(pair => pair.Id, pair => pair.Preview);

        return rows.Select(row =>
        {
            var replies = counts.TryGetValue(row.Id, out var count)
                ? new ChatReplies(count.Count, count.LastAt, repliers[row.Id].Take(RepliersShown).ToList(), following.Contains(row.Id),
                    unread.GetValueOrDefault(row.Id))
                : null;
            var answer = row.Thread is { } thread && row.Shown ? answers.GetValueOrDefault(thread) : null;
            if (row.Deleted)
                return new ChatMessage(row.Id, row.Conversation, row.Author, "", row.CreatedAt, row.EditedAt, true, [], row.Thread,
                    row.Shown, replies, [], null, answer);
            var reacted = reactions[row.Id]
                .GroupBy(reaction => reaction.Emoji, StringComparer.Ordinal)
                .Select(group => new ChatReaction(group.Key, group.Select(reaction => reaction.Person).ToList()))
                .ToList();
            return new ChatMessage(row.Id, row.Conversation, row.Author, row.Body, row.CreatedAt, row.EditedAt, false,
                attachments[row.Id].ToList(), row.Thread, row.Shown, replies, reacted, ChatGifs.Kept(row.Gif), answer, row.Call);
        }).ToList();
    }

    /// <summary>What a GIF's message says in a list, and where it answers another.</summary>
    internal const string GifText = "GIF";

    /// <summary>
    /// Everybody the messages name, as the person asking may see them: whoever wrote, is mentioned in, reacted to or last
    /// replied to them, and whoever wrote what they answer. A guest sees only the people in their own channels, and
    /// whoever wrote what's shown: anybody else is somebody, unnamed, as an id nobody knows is.
    /// </summary>
    private static Dictionary<string, ChatPerson> Named(SqliteConnection connection, ChatCaller caller,
        IEnumerable<string> conversations, IReadOnlyList<ChatMessage> messages, Dictionary<string, ChatPerson> directory)
    {
        var known = caller.Guest
            ? conversations.SelectMany(id => Sql.Rows(connection, null, "SELECT person FROM people WHERE conversation = $id",
                    reader => reader.GetString(0), ("$id", id)))
                .Concat(messages.Select(message => message.Author)).ToHashSet(StringComparer.Ordinal)
            : null;
        var named = new Dictionary<string, ChatPerson>(StringComparer.Ordinal);
        foreach (var message in messages)
            foreach (var person in Mentioned(message.Body).Prepend(message.Author)
                         .Concat(message.Reactions?.SelectMany(reaction => reaction.People) ?? [])
                         .Concat(message.Replies?.People ?? [])
                         .Concat(message.Answers is { } answers ? Mentioned(answers.Text).Prepend(answers.Author) : []))
                if (!named.ContainsKey(person))
                    named[person] = known is null || known.Contains(person)
                        ? Person(connection, directory, person)
                        : new ChatPerson(person, "Somebody", Guest: false, Active: false);
        return named;
    }
}
