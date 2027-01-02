using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// What each person's phone is told of (docs/chat.md, Notifications): in each conversation everything, mentions only, or
/// nothing; direct messages start at everything and channels at mentions only. Only "New message" is ever said.
/// </summary>
public sealed partial class ChatService
{
    public const string NotifyAll = "all";
    public const string NotifyMentions = "mentions";
    public const string NotifyNone = "none";

    /// <summary>What a person in this conversation is told of: what they chose, or the conversation's own.</summary>
    private static string Notifying(Row row, string? chosen) =>
        chosen is NotifyAll or NotifyMentions or NotifyNone ? chosen : row.Kind == Direct ? NotifyAll : NotifyMentions;

    /// <summary>Sets what the person's phone is told of in a conversation they're in.</summary>
    public ChatConversation SetNotify(ChatCaller caller, string id, string? notify)
    {
        RequireAccount(caller);
        if (notify is not (NotifyAll or NotifyMentions or NotifyNone))
            throw new LibraryException("Choose every message, mentions only, or nothing.", "invalid");
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to get notifications from it.", "forbidden");
            // Saying the conversation's own is the same as saying nothing, so it follows if that ever changes.
            Sql.Run(connection, transaction, "UPDATE people SET notify = $notify WHERE conversation = $id AND person = $me",
                ("$id", row.Id), ("$me", caller.Id), ("$notify", notify == Notifying(row, null) ? null : notify));
            // The person's other phones are looking at the old choice until this says the list changed.
            Change(connection, transaction, row.Id, caller.Id, "notify");
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Who a new message is to be told of on their phones: accounts in the conversation, not whoever wrote it, still here
    /// with Chat, that are told of everything in it, or of mentions and are mentioned. Guests use the browser, so they
    /// aren't. Asked inside the message's own transaction, so it's who was in it then.
    /// </summary>
    private List<string> ToTell(SqliteConnection connection, SqliteTransaction transaction, Row row, string author, long messageId,
        Dictionary<string, ChatPerson> directory)
    {
        if (push is null) return [];
        var mentioned = Mentioned(connection, transaction, messageId);
        return Told(connection, transaction, row, author, directory,
            notify => notify == NotifyAll, person => mentioned.Contains(person));
    }

    /// <summary>
    /// Who an edit is to be told of: those it mentions that it didn't before, as a new message mentioning them would tell
    /// them, unless they're told of nothing in it. Everybody else was told of the message when it came, or wasn't to be,
    /// so a fixed typo tells nobody again.
    /// </summary>
    private List<string> ToTellOfEdit(SqliteConnection connection, SqliteTransaction transaction, Row row, string author,
        long messageId, IReadOnlySet<string> mentionedBefore, Dictionary<string, ChatPerson> directory)
    {
        if (push is null) return [];
        var mentioned = Mentioned(connection, transaction, messageId);
        mentioned.ExceptWith(mentionedBefore);
        if (mentioned.Count == 0) return [];
        return Told(connection, transaction, row, author, directory,
            _ => false, person => mentioned.Contains(person));
    }

    /// <summary>
    /// Who a reply in a thread is to be told of: whoever follows the thread, and whoever it mentions, unless they chose
    /// nothing for the conversation. A reply sent to the conversation too tells whoever is told of everything there as
    /// well, as a message there would (docs/chat.md, Notifications).
    /// </summary>
    private List<string> ToTellOfReply(SqliteConnection connection, SqliteTransaction transaction, Row row, string author,
        long messageId, long parent, bool shown, Dictionary<string, ChatPerson> directory)
    {
        if (push is null) return [];
        var mentioned = Mentioned(connection, transaction, messageId);
        mentioned.UnionWith(Following(connection, transaction, parent));
        return Told(connection, transaction, row, author, directory,
            notify => shown && notify == NotifyAll, person => mentioned.Contains(person));
    }

    /// <summary>
    /// How many messages the person's phone was told of have come since a moment and haven't been read: those it would be
    /// told of as they are now, by what it's told of in each conversation.
    /// </summary>
    public int NewSince(string person, DateTimeOffset since)
    {
        if (!host.IsConfigured) return 0;
        using var connection = Store().Open();
        return (int)Sql.Number(connection, null, $"""
            SELECT COUNT(*) FROM (
                SELECT m.id, m.thread, (m.thread IS NULL OR m.shown = 1) AS visible, p.read_to, f.read_to AS thread_read_to,
                    IFNULL(f.following, 0) AS following,
                    COALESCE(p.notify, CASE c.kind WHEN '{Direct}' THEN '{NotifyAll}' ELSE '{NotifyMentions}' END) AS notify,
                    EXISTS (SELECT 1 FROM mentions n WHERE n.message = m.id AND n.person = $me) AS mentioned
                FROM messages m
                JOIN conversations c ON c.id = m.conversation
                JOIN people p ON p.conversation = m.conversation AND p.person = $me AND p.guest = 0
                    AND (p.pending = 0 OR p.closed = 0)
                LEFT JOIN followers f ON f.message = m.thread AND f.person = $me
                WHERE m.created_at > $since AND m.author <> $me AND m.deleted_at IS NULL)
            WHERE notify <> '{NotifyNone}' AND id > CASE WHEN visible THEN read_to ELSE IFNULL(thread_read_to, 0) END
                AND (mentioned OR (visible AND notify = '{NotifyAll}') OR (thread IS NOT NULL AND following = 1))
            """, ("$me", person), ("$since", Sql.Time(since)));
    }

    /// <summary>Who a message mentions, as it was recorded.</summary>
    private static HashSet<string> Mentioned(SqliteConnection connection, SqliteTransaction transaction, long messageId) =>
        Sql.Rows(connection, transaction, "SELECT person FROM mentions WHERE message = $message",
            reader => reader.GetString(0), ("$message", messageId)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The accounts in the conversation, other than its author and still here with Chat, that are told: by what they chose
    /// alone, or for being mentioned unless they chose nothing.
    /// </summary>
    private static List<string> Told(SqliteConnection connection, SqliteTransaction transaction, Row row, string author,
        Dictionary<string, ChatPerson> directory, Func<string, bool> byChoice, Func<string, bool> mentioned) =>
        Sql.Rows(connection, transaction,
                // Of a request, once, however often it's deleted and written again, and not at all once it's turned down.
                """
                SELECT person, notify FROM people WHERE conversation = $id AND person <> $author AND guest = 0
                  AND (pending = 0 OR (closed = 0 AND (SELECT COUNT(*) FROM messages WHERE conversation = $id) = 1))
                """,
                reader => (Person: reader.GetString(0), Notify: Notifying(row, reader.Text(1))), ("$id", row.Id), ("$author", author))
            .Where(one => byChoice(one.Notify) || (one.Notify != NotifyNone && mentioned(one.Person)))
            .Where(one => directory.TryGetValue(one.Person, out var person) && person.Active)
            .Select(one => one.Person)
            .ToList();
}
