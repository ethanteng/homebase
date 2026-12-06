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
            if (standing != Standing.Member) throw new LibraryException("Join the channel to be told of it.", "forbidden");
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
        var mentioned = Sql.Rows(connection, transaction, "SELECT person FROM mentions WHERE message = $message",
            reader => reader.GetString(0), ("$message", messageId)).ToHashSet(StringComparer.Ordinal);
        return Sql.Rows(connection, transaction,
                "SELECT person, notify FROM people WHERE conversation = $id AND person <> $author AND guest = 0",
                reader => (Person: reader.GetString(0), Notify: Notifying(row, reader.Text(1))), ("$id", row.Id), ("$author", author))
            .Where(one => one.Notify == NotifyAll || (one.Notify == NotifyMentions && mentioned.Contains(one.Person)))
            .Where(one => directory.TryGetValue(one.Person, out var person) && person.Active)
            .Select(one => one.Person)
            .ToList();
    }
}
