using System.Globalization;
using System.Text.Json;
using MailKit;

namespace Homebase.Core.Mail;

/// <summary>Somebody a message is from or to: their name, when the message gives one, and their address.</summary>
public sealed record MailPerson(string? Name, string Address);

/// <summary>One attachment of a message: its number among the message's attachments, its name, type and size.</summary>
/// <param name="Size">About how big it is once decoded: what the message says, or else worked out from its encoding.</param>
public sealed record MailAttachment(int Part, string? Name, string Type, long? Size);

/// <summary>A place to look for mail, as the apps list it.</summary>
/// <param name="Id">What to ask for its conversations by. Opaque to the apps: they give back what they were given.</param>
/// <param name="Role">What it's for (inbox, starred, sent, drafts, junk, trash, all, archive), or null for a folder or label.
/// All is Uncloud's All Mail, the same for every provider (<see cref="MailIndex.InAllMail"/>).</param>
/// <param name="Unread">Conversations in it with a message not yet read, where that's worth showing.</param>
public sealed record MailMailbox(string Id, string Name, string? Role, long? Unread);

/// <summary>One mail account's mailboxes. A copy kept after its account was disconnected is still here, not connected.</summary>
public sealed record MailAccountMailboxes(string Id, string? Address, bool Connected, bool Gmail, IReadOnlyList<MailMailbox> Mailboxes);

/// <summary>Every mailbox: those of all accounts together (every inbox in one), then each account's own.</summary>
/// <param name="Cursor">Where to ask <c>/changes</c> from, to hear of anything after these were counted.</param>
public sealed record MailMailboxes(long Cursor, IReadOnlyList<MailMailbox> Together, IReadOnlyList<MailAccountMailboxes> Accounts);

/// <summary>A conversation as a list shows it.</summary>
/// <param name="From">Who wrote its messages, by name where there is one, first to last, each once.</param>
/// <param name="Latest">When the newest of its messages in the mailbox asked for arrived.</param>
/// <param name="Labels">Gmail's labels on any of its messages, other than Gmail's own (\Inbox, \Sent…).</param>
public sealed record MailConversationSummary(
    long Id,
    string Account,
    string? Subject,
    IReadOnlyList<string> From,
    string? Snippet,
    int Messages,
    bool Unread,
    bool Flagged,
    bool Attachments,
    DateTimeOffset Latest,
    IReadOnlyList<string> Labels);

/// <summary>A page of conversations, newest first.</summary>
/// <param name="Next">What to give as <c>before</c> for the page after this one, or null at the end.</param>
public sealed record MailConversationPage(long Cursor, IReadOnlyList<MailConversationSummary> Conversations, string? Next);

/// <summary>One message of a conversation, as it's read.</summary>
/// <param name="Text">Its words: its plain text, or its HTML reduced to text. Null until it's downloaded, or if its file can't be read.</param>
/// <param name="Html">Whether it was written in HTML, which is shown cleaned rather than as this text.</param>
/// <param name="Pictures">How many pictures from the internet it asks for, which are shown only when asked for.</param>
/// <param name="Folders">Where it is on the server, by folder name.</param>
/// <param name="DeletedAt">When it went into Uncloud's Trash, if it's there.</param>
/// <param name="Downloaded">Whether its file is in the copy, readable or not.</param>
/// <param name="ReplyTo">Who it asks replies to go to, where that isn't who it's from; empty until it's downloaded.</param>
/// <param name="DeliveredTo">The addresses the provider delivered it to (Delivered-To), which say which alias it came to
/// when To and Cc don't; empty until it's downloaded.</param>
/// <param name="Waiting">Until it's downloaded, what's happening to it, in words: on its way, since it was opened, or why
/// it can't be just now. Null once it's here, or when there's nothing to say.</param>
/// <param name="OnlyInUncloud">Uncloud took it off the provider's server once it had a safe copy (docs/mail.md, Removing
/// mail from the provider): it's here alone, and what's done to it is done here alone.</param>
public sealed record MailMessageView(
    long Id,
    string Account,
    string? MessageId,
    IReadOnlyList<MailPerson> From,
    IReadOnlyList<MailPerson> To,
    IReadOnlyList<MailPerson> Cc,
    IReadOnlyList<MailPerson> ReplyTo,
    IReadOnlyList<string> DeliveredTo,
    string? Subject,
    DateTimeOffset Date,
    bool Unread,
    bool Flagged,
    bool Answered,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> Folders,
    DateTimeOffset? DeletedAt,
    bool Downloaded,
    string? Text,
    bool Html,
    IReadOnlyList<MailAttachment> Attachments,
    int Pictures,
    string? Waiting = null,
    bool OnlyInUncloud = false);

/// <summary>One of a message's parts, decoded, to download or for a picture it shows.</summary>
public sealed record MailPartContent(byte[] Content, string Type, string Name);

/// <summary>A whole conversation, its messages oldest first, those in Uncloud's Trash included and marked.</summary>
public sealed record MailConversationView(long Id, string Account, string? Subject, IReadOnlyList<MailMessageView> Messages);

/// <summary>What changed since the apps last asked.</summary>
/// <param name="Conversations">The conversations to read again; one that can't be found any more has gone.</param>
/// <param name="Many">More changed than are listed: read everything shown again instead.</param>
/// <param name="Reset">The copy's record of changes started again (its index was rebuilt): read everything again.</param>
public sealed record MailChanges(long Cursor, IReadOnlyList<long> Conversations, bool Many, bool Reset);

/// <summary>
/// A mailbox as an id names it: one of what every account has (its role), for all accounts together or one of them,
/// or one account's folder or Gmail label by name. <c>inbox</c>, <c>&lt;account&gt;:inbox</c>,
/// <c>&lt;account&gt;:folder:&lt;name&gt;</c>, <c>&lt;account&gt;:label:&lt;name&gt;</c>. <c>all</c> and
/// <c>&lt;account&gt;:all</c> are Uncloud's All Mail, not the provider's folder of that name.
/// </summary>
internal sealed record MailboxKey(string? Account, string Kind, string? Name)
{
    public const string Starred = "starred";
    public const string Folder = "folder";
    public const string Label = "label";

    public static readonly IReadOnlyList<string> Roles =
        [MailRoles.Inbox, Starred, MailRoles.Sent, MailRoles.Drafts, MailRoles.Junk, MailRoles.Trash, MailRoles.All, MailRoles.Archive];

    public string Id => (Account, Name) switch
    {
        (null, _) => Kind,
        (_, null) => $"{Account}:{Kind}",
        _ => $"{Account}:{Kind}:{Name}",
    };

    public bool IsTrash => Kind == MailRoles.Trash;

    public static MailboxKey Parse(string? id)
    {
        var parts = (id ?? "").Split(':', 3);
        if (parts.Length == 1 && Roles.Contains(parts[0])) return new MailboxKey(null, parts[0], null);
        if (parts.Length >= 2 && MailAccount.IsId(parts[0]))
        {
            if (parts.Length == 2 && Roles.Contains(parts[1])) return new MailboxKey(parts[0], parts[1], null);
            if (parts.Length == 3 && parts[1] is Folder or Label && parts[2].Length > 0) return new MailboxKey(parts[0], parts[1], parts[2]);
        }
        throw new LibraryException("There’s no such mailbox.", "not_found");
    }
}

/// <summary>Some of a person's mail: that of these accounts and no others, and of these days, from the first up to the second.</summary>
internal sealed record MailWithin(IReadOnlyCollection<string> Accounts, DateTimeOffset? Since = null, DateTimeOffset? Until = null);

/// <summary>A message as an app may be told of it (docs/connected-apps.md): its row, and the start of its words.</summary>
internal sealed record ReadableMessage(
    long Id, long Conversation, string Account, string? Subject, string? Sender, MessageFlags Flags, long Received, string Words, bool Attachments);

/// <summary>A message's row in the index, as a conversation shows it.</summary>
internal sealed record StoredMessage(
    long Id,
    string Account,
    string? MessageId,
    string File,
    string? Subject,
    string? Sender,
    string? Recipients,
    string? Cc,
    DateTimeOffset? SentAt,
    long Received,
    MessageFlags Flags,
    DateTimeOffset? DeletedAt,
    bool Downloaded,
    bool Kept = false);

/// <summary>The index's answers for reading: mailboxes, pages of conversations, a conversation, and what changed.</summary>
internal sealed partial class MailIndex
{
    /// <summary>The conversation a message is in.</summary>
    internal long? ConversationOf(long message) => Scalar("SELECT conversation FROM messages WHERE id = $id", ("$id", message));

    /// <summary>Which layout the index is in.</summary>
    internal long Layout() => Scalar("PRAGMA user_version") ?? 0;

    /// <summary>The number of the latest change to any conversation.</summary>
    public long Cursor() => Scalar("SELECT value FROM meta WHERE key = 'changes'") ?? 0;

    /// <summary>The conversations changed after <paramref name="since"/>, at most <paramref name="most"/> of them, oldest change first.</summary>
    public (IReadOnlyList<long> Conversations, bool Many) Changed(long since, int most)
    {
        using var command = Command("SELECT conversation FROM changes WHERE seq > $since ORDER BY seq LIMIT $limit",
            ("$since", since), ("$limit", most + 1));
        using var reader = command.ExecuteReader();
        var changed = new List<long>();
        while (reader.Read()) changed.Add(reader.GetInt64(0));
        return changed.Count > most ? ([], true) : (changed, false);
    }

    /// <summary>Every account the copy holds mail of, with the address and kind it was last known by.</summary>
    public IReadOnlyList<(string Account, string? Address, bool Gmail)> Accounts()
    {
        using var command = Command("""
            SELECT ids.account, a.address,
                   COALESCE(a.gmail, EXISTS (SELECT 1 FROM messages g WHERE g.account = ids.account AND g.gmail_id IS NOT NULL))
            FROM (SELECT account FROM accounts UNION SELECT DISTINCT account FROM messages UNION SELECT DISTINCT account FROM folders) ids
            LEFT JOIN accounts a ON a.account = ids.account
            """);
        using var reader = command.ExecuteReader();
        var accounts = new List<(string, string?, bool)>();
        while (reader.Read()) accounts.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt64(2) != 0));
        return accounts;
    }

    /// <summary>The labels somebody gave the account's messages on Gmail, without Gmail's own.</summary>
    public IReadOnlyList<string> UserLabels(string account)
    {
        using var command = Command("""
            SELECT DISTINCT lb.label FROM labels lb JOIN messages m ON m.id = lb.message
            WHERE m.account = $account AND substr(lb.label, 1, 1) != '\' ORDER BY lb.label
            """, ("$account", account));
        using var reader = command.ExecuteReader();
        var labels = new List<string>();
        while (reader.Read()) labels.Add(reader.GetString(0));
        return labels;
    }

    /// <summary>How many conversations in the mailbox have a message not yet read.</summary>
    public long Unread(MailboxKey mailbox)
    {
        var (source, parameters) = Source(mailbox);
        return Scalar($"""
            SELECT COUNT(DISTINCT m.conversation) FROM messages m
            WHERE m.id IN ({source}) AND m.deleted_at IS NULL AND (m.flags & {(int)MessageFlags.Seen}) = 0
            """, parameters) ?? 0;
    }

    /// <summary>
    /// A page of the conversations with a message in the mailbox (or, with no mailbox, anywhere but Trash) and, with
    /// <paramref name="match"/>, matching it: newest first by their newest such message, starting after
    /// <paramref name="before"/>. Trash holds the messages in Uncloud's Trash; every other mailbox, those that aren't.
    /// With <paramref name="only"/>, of those conversations alone; with <paramref name="within"/>, going by the messages
    /// in it alone.
    /// </summary>
    public IReadOnlyList<(long Conversation, long Latest)> Page(MailboxKey? mailbox, string? match, (long Latest, long Conversation)? before,
        int limit, IReadOnlyCollection<long>? only = null, MailWithin? within = null)
    {
        // Mail up to a day goes by each conversation's newest message before then, which reading All Mail newest first
        // and passing over all but each one's newest doesn't find.
        if (mailbox?.Kind == MailRoles.All && match is null && only is null && within?.Until is null)
            return AllMailPage(mailbox.Account, before, limit, within);
        var parameters = new List<(string, object?)> { ("$limit", limit) };
        var where = new List<string>
        {
            "m.conversation IS NOT NULL",
            mailbox?.IsTrash == true ? "m.deleted_at IS NOT NULL" : "m.deleted_at IS NULL",
        };
        if (only is not null)
        {
            var names = only.Select((id, number) => $"$only{number}").ToList();
            where.Add(names.Count == 0 ? "0" : $"m.conversation IN ({string.Join(", ", names)})");
            parameters.AddRange(only.Select((id, number) => ($"$only{number}", (object?)id)));
        }
        if (mailbox?.Kind == MailRoles.All)
        {
            // Said of the message itself, rather than as a list of ids to look in, which would be every message there is.
            where.Add(InAllMail("m"));
            if (mailbox.Account is not null)
            {
                where.Add("m.account = $account");
                parameters.Add(("$account", mailbox.Account));
            }
        }
        else if (mailbox is not null)
        {
            var (source, sourceParameters) = Source(mailbox);
            where.Add($"m.id IN ({source})");
            parameters.AddRange(sourceParameters);
        }
        if (within is not null) Keep(within, where, parameters);
        if (match is not null)
        {
            where.Add("m.id IN (SELECT rowid FROM search WHERE search MATCH $match)");
            parameters.Add(("$match", match));
        }
        var having = "";
        if (before is { } after)
        {
            having = "HAVING MAX(m.received) < $latest OR (MAX(m.received) = $latest AND m.conversation < $conversation)";
            parameters.Add(("$latest", after.Latest));
            parameters.Add(("$conversation", after.Conversation));
        }
        using var command = Command($"""
            SELECT m.conversation, MAX(m.received) FROM messages m
            WHERE {string.Join(" AND ", where)}
            GROUP BY m.conversation
            {having}
            ORDER BY 2 DESC, 1 DESC
            LIMIT $limit
            """, [.. parameters]);
        using var reader = command.ExecuteReader();
        var page = new List<(long, long)>();
        while (reader.Read()) page.Add((reader.GetInt64(0), reader.GetInt64(1)));
        return page;
    }

    /// <summary>
    /// Whether a message, as <paramref name="m"/> names it, is in Uncloud's All Mail: everything in the copy but what's
    /// in Uncloud's Trash and what's in Junk (Gmail's Spam). The same for every provider, as Gmail's All Mail is: the
    /// inbox, archived mail, Sent, Drafts, every folder and label, and what's only in Uncloud. A message in several
    /// folders is one message here, so it's there once. What the provider has only in its Trash is in Uncloud's Trash
    /// once the copy settles, which is why Zoho's and Proton's All Mail, which hold their Trash too, aren't what's shown.
    /// Marked as junk and waiting for the provider, it's out already, as it's out of the inbox: in Junk once the provider
    /// has moved it there.
    /// </summary>
    /// <remarks>
    /// The <c>+</c> keeps SQLite from reading "not deleted" through the index of when things were deleted, which nearly
    /// every message matches, in place of the index on when they arrived that a page is read in order by.
    /// </remarks>
    internal static string InAllMail(string m) => $"""
        +{m}.deleted_at IS NULL
        AND NOT EXISTS (SELECT 1 FROM locations {m}l JOIN folders {m}f ON {m}f.account = {m}l.account AND {m}f.name = {m}l.folder
                        WHERE {m}l.message = {m}.id AND {m}f.role = '{MailRoles.Junk}')
        AND NOT EXISTS (SELECT 1 FROM kept {m}k WHERE {m}k.message = {m}.id AND {m}k.role = '{MailRoles.Junk}')
        AND NOT EXISTS (SELECT 1 FROM labels {m}b WHERE {m}b.message = {m}.id AND {m}b.label = '\Spam')
        AND NOT EXISTS (SELECT 1 FROM actions {m}a WHERE {m}a.message = {m}.id AND {m}a.kind = '{MailActionKinds.Spam}'
                        AND NOT EXISTS (SELECT 1 FROM actions {m}z WHERE {m}z.message = {m}.id AND {m}z.id > {m}a.id
                                        AND {m}z.kind IN ('{MailActionKinds.NotSpam}', '{MailActionKinds.Move}')))
        """;

    /// <summary>Whether mail is outside the provider's quarantined folders and may have calendar replies read.</summary>
    internal bool MayApplyCalendarReply(long id) => Scalar($"""
        SELECT 1 FROM messages m WHERE m.id = $id AND {InAllMail("m")}
        AND NOT EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                        WHERE l.message = m.id AND f.role = '{MailRoles.Trash}')
        """, ("$id", id)) is not null;

    /// <summary>
    /// A page of All Mail, as <see cref="Page"/> gives one. All Mail together may be every message in the copy, so this
    /// doesn't group them all to find each conversation's newest: it reads messages newest first by when they arrived,
    /// and keeps each one that's the newest of its conversation in All Mail, until the page is full.
    /// </summary>
    private IReadOnlyList<(long Conversation, long Latest)> AllMailPage(string? account, (long Latest, long Conversation)? before, int limit,
        MailWithin? within)
    {
        var (sql, parameters) = AllMailQuery(account, before, limit, within);
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var page = new List<(long, long)>();
        while (reader.Read()) page.Add((reader.GetInt64(0), reader.GetInt64(1)));
        return page;
    }

    /// <summary>Keeps a query to the messages of some accounts, and of some days.</summary>
    /// <param name="inOrder">
    /// Whether the messages are read newest first along the index of when they arrived, until there are enough. Several
    /// accounts are then only checked for (the <c>+</c>): looked for, SQLite would gather everything in them, and sort it.
    /// </param>
    private static void Keep(MailWithin within, List<string> where, List<(string, object?)> parameters, bool inOrder = false)
    {
        var names = within.Accounts.Select((_, number) => $"$within{number}").ToList();
        where.Add(names.Count switch
        {
            0 => "0",
            1 => $"m.account = {names[0]}",
            _ => $"{(inOrder ? "+" : "")}m.account IN ({string.Join(", ", names)})",
        });
        parameters.AddRange(within.Accounts.Select((account, number) => ($"$within{number}", (object?)account)));
        if (within.Since is { } since)
        {
            where.Add("m.received >= $since");
            parameters.Add(("$since", since.ToUnixTimeMilliseconds()));
        }
        if (within.Until is { } until)
        {
            where.Add("m.received < $until");
            parameters.Add(("$until", until.ToUnixTimeMilliseconds()));
        }
    }

    private static (string Sql, (string, object?)[] Parameters) AllMailQuery(string? account, (long Latest, long Conversation)? before,
        int limit, MailWithin? within = null)
    {
        var parameters = new List<(string, object?)> { ("$limit", limit) };
        var where = new List<string> { "+m.conversation IS NOT NULL", InAllMail("m") };
        if (account is not null)
        {
            where.Add("m.account = $account");
            parameters.Add(("$account", account));
        }
        if (within is not null) Keep(within, where, parameters, inOrder: true);
        if (before is { } after)
        {
            where.Add("(m.received < $latest OR (m.received = $latest AND m.conversation < $conversation))");
            parameters.Add(("$latest", after.Latest));
            parameters.Add(("$conversation", after.Conversation));
        }
        // Nothing newer in its conversation that's in All Mail too; of two that arrived at once, the later numbered. Looked
        // for along the conversation's own messages (the + keeps SQLite from going by the account's instead).
        where.Add($"""
            NOT EXISTS (SELECT 1 FROM messages n
                        WHERE n.conversation = m.conversation AND n.received >= m.received
                          AND (n.received > m.received OR n.id > m.id) AND +n.account = m.account AND {InAllMail("n")})
            """);
        return ($"""
            SELECT m.conversation, m.received FROM messages m
            WHERE {string.Join(" AND ", where)}
            ORDER BY m.received DESC, m.conversation DESC
            LIMIT $limit
            """, [.. parameters]);
    }

    /// <summary>The plan SQLite makes for a page of All Mail, the first or a later one, for the tests to check it walks an index.</summary>
    internal IReadOnlyList<string> AllMailPlan(string? account, bool later, MailWithin? within = null)
    {
        var (sql, parameters) = AllMailQuery(account, later ? (1, 1) : null, 51, within);
        using var command = Command("EXPLAIN QUERY PLAN " + sql, parameters);
        using var reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read()) plan.Add(reader.GetString(3));
        return plan;
    }

    /// <summary>
    /// The conversations of a page as a list shows them. Counted from the messages in Uncloud's Trash for Trash, and
    /// from those that aren't for everywhere else.
    /// </summary>
    public IReadOnlyList<MailConversationSummary> Summaries(IReadOnlyList<(long Conversation, long Latest)> page, bool trash)
    {
        if (page.Count == 0) return [];
        var rows = new List<(long Id, long Conversation, string Account, string? Subject, string? Sender, MessageFlags Flags,
            long Received)>();
        using (var command = Command($"""
                   SELECT id, conversation, account, subject, sender, flags, received FROM messages
                   WHERE conversation IN (SELECT value FROM json_each($ids)) AND deleted_at IS {(trash ? "NOT NULL" : "NULL")}
                   ORDER BY received, id
                   """, ("$ids", JsonSerializer.Serialize(page.Select(entry => entry.Conversation)))))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), (MessageFlags)reader.GetInt64(5), reader.GetInt64(6)));

        // The words shown are those of the message the row is dated by: the newest in the mailbox asked for, which in
        // the inbox isn't the reply in Sent that came after it.
        var shown = page.Select(entry => rows.LastOrDefault(row => row.Conversation == entry.Conversation && row.Received == entry.Latest).Id)
            .Where(id => id != 0).ToList();
        var ids = rows.Select(row => row.Id).ToList();
        var snippets = Snippets(shown);
        var attached = WithAttachments(ids);
        var labels = LabelsOf(ids);
        var summaries = new List<MailConversationSummary>();
        foreach (var (conversation, latest) in page)
        {
            var messages = rows.Where(row => row.Conversation == conversation).ToList();
            if (messages.Count == 0) continue;
            var dated = messages.LastOrDefault(message => message.Received == latest);
            summaries.Add(new MailConversationSummary(
                conversation,
                messages[0].Account,
                messages.Select(message => message.Subject).FirstOrDefault(subject => !string.IsNullOrWhiteSpace(subject)),
                messages.Select(message => MailText.People(message.Sender).FirstOrDefault())
                    .OfType<MailPerson>().Select(person => person.Name ?? person.Address).Distinct().ToList(),
                dated.Id != 0 && snippets.TryGetValue(dated.Id, out var said) ? said : null,
                messages.Count,
                messages.Any(message => !message.Flags.HasFlag(MessageFlags.Seen)),
                messages.Any(message => message.Flags.HasFlag(MessageFlags.Flagged)),
                messages.Any(message => attached.Contains(message.Id)),
                DateTimeOffset.FromUnixTimeMilliseconds(latest),
                messages.SelectMany(message => labels.TryGetValue(message.Id, out var given) ? given : [])
                    .Where(label => !label.StartsWith('\\')).Distinct().Order(StringComparer.Ordinal).ToList()));
        }
        return summaries;
    }

    /// <summary>
    /// The messages of these conversations that are in some accounts' All Mail, oldest first: none in Trash or Junk, and
    /// none of any other account's. What an app may be told of.
    /// </summary>
    public IReadOnlyList<ReadableMessage> Readable(IReadOnlyCollection<long> conversations, IReadOnlyCollection<string> accounts)
    {
        using var command = Command($"""
            SELECT m.id, m.conversation, m.account, m.subject, m.sender, m.flags, m.received, substr(s.body, 1, 4000), s.attachments != ''
            FROM messages m LEFT JOIN search s ON s.rowid = m.id
            WHERE m.conversation IN (SELECT value FROM json_each($ids)) AND m.account IN (SELECT value FROM json_each($accounts))
              AND {InAllMail("m")}
            ORDER BY m.received, m.id
            """, ("$ids", JsonSerializer.Serialize(conversations)), ("$accounts", JsonSerializer.Serialize(accounts)));
        using var reader = command.ExecuteReader();
        var messages = new List<ReadableMessage>();
        while (reader.Read())
            messages.Add(new ReadableMessage(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                (MessageFlags)reader.GetInt64(5), reader.GetInt64(6), reader.IsDBNull(7) ? "" : reader.GetString(7),
                !reader.IsDBNull(8) && reader.GetInt64(8) != 0));
        return messages;
    }

    /// <summary>The start of each of these messages' words, for a list to show, in one look through the search index.</summary>
    private Dictionary<long, string> Snippets(IReadOnlyList<long> ids)
    {
        var found = new Dictionary<long, string>();
        // Full-text search looks each rowid in a list up directly, as it would one alone.
        using var command = Command("SELECT rowid, substr(body, 1, 400) FROM search WHERE rowid IN (SELECT value FROM json_each($ids))",
            ("$ids", JsonSerializer.Serialize(ids)));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(1)) continue;
            var snippet = string.Join(' ', reader.GetString(1).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (snippet.Length > 0) found[reader.GetInt64(0)] = snippet.Length > 200 ? snippet[..200] : snippet;
        }
        return found;
    }

    /// <summary>Which of these messages have attachments.</summary>
    private HashSet<long> WithAttachments(IReadOnlyList<long> ids)
    {
        using var command = Command("""
            SELECT rowid FROM search WHERE rowid IN (SELECT value FROM json_each($ids)) AND attachments != ''
            """, ("$ids", JsonSerializer.Serialize(ids)));
        using var reader = command.ExecuteReader();
        var found = new HashSet<long>();
        while (reader.Read()) found.Add(reader.GetInt64(0));
        return found;
    }

    private Dictionary<long, List<string>> LabelsOf(IReadOnlyList<long> ids)
    {
        var labels = new Dictionary<long, List<string>>();
        using var command = Command("SELECT message, label FROM labels WHERE message IN (SELECT value FROM json_each($ids)) ORDER BY label",
            ("$ids", JsonSerializer.Serialize(ids)));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!labels.TryGetValue(reader.GetInt64(0), out var list)) labels[reader.GetInt64(0)] = list = [];
            list.Add(reader.GetString(1));
        }
        return labels;
    }

    /// <summary>One message's row.</summary>
    public StoredMessage? Message(long id)
    {
        using var command = Command(MessageColumns + " WHERE id = $id", ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Stored(reader) : null;
    }

    private const string MessageColumns = """
        SELECT id, account, message_id, file, subject, sender, recipients, cc, sent_at, received, flags, deleted_at, downloaded,
               removed != 0
        FROM messages
        """;

    private static StoredMessage Stored(Microsoft.Data.Sqlite.SqliteDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), Time(reader, 8),
            reader.GetInt64(9), (MessageFlags)reader.GetInt64(10), Time(reader, 11), reader.GetInt64(12) == 1, reader.GetInt64(13) != 0);

    /// <summary>Every message of a conversation, oldest first, with its labels and the folders it's in.</summary>
    public IReadOnlyList<(StoredMessage Message, IReadOnlyList<string> Labels, IReadOnlyList<string> Folders)> Conversation(long id)
    {
        var messages = new List<StoredMessage>();
        using (var command = Command(MessageColumns + " WHERE conversation = $id ORDER BY received, id", ("$id", id)))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                messages.Add(Stored(reader));

        var ids = messages.Select(message => message.Id).ToList();
        var labels = LabelsOf(ids);
        var folders = new Dictionary<long, List<string>>();
        // Where it is on the server, or for what Uncloud took off it, where it was.
        using (var command = Command("""
                   SELECT message, folder FROM locations WHERE message IN (SELECT value FROM json_each($ids))
                   UNION SELECT message, folder FROM kept WHERE message IN (SELECT value FROM json_each($ids))
                   ORDER BY folder
                   """, ("$ids", JsonSerializer.Serialize(ids))))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                if (!folders.TryGetValue(reader.GetInt64(0), out var list)) folders[reader.GetInt64(0)] = list = [];
                list.Add(reader.GetString(1));
            }
        return messages.Select(message => (message,
            (IReadOnlyList<string>)(labels.TryGetValue(message.Id, out var given) ? given : []),
            (IReadOnlyList<string>)(folders.TryGetValue(message.Id, out var found) ? found.Distinct().ToList() : []))).ToList();
    }

    private static DateTimeOffset? Time(Microsoft.Data.Sqlite.SqliteDataReader reader, int column) =>
        !reader.IsDBNull(column) && DateTimeOffset.TryParse(reader.GetString(column), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : null;

    /// <summary>
    /// What's in a mailbox, as a query for message ids. Gmail's inbox, Sent and Drafts are labels on All Mail, not
    /// folders the copy follows; everybody else's are folders. Each is asked both ways, since only one ever answers.
    /// What Uncloud took off the server is in the folders it was kept in.
    /// </summary>
    private static (string Sql, (string, object?)[] Parameters) Source(MailboxKey mailbox)
    {
        var account = mailbox.Account;
        var parameters = new List<(string, object?)>();
        if (account is not null) parameters.Add(("$account", account));
        string ByRole(string role) => $"""
            SELECT l.message FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
            WHERE f.role = '{role}'{(account is null ? "" : " AND f.account = $account")}
            UNION
            SELECT k.message FROM kept k JOIN messages km ON km.id = k.message
            WHERE k.role = '{role}'{(account is null ? "" : " AND km.account = $account")}
            """;
        string ByLabel(string labels) => $"""
            SELECT lb.message FROM labels lb JOIN messages lm ON lm.id = lb.message
            WHERE lb.label IN ({labels}){(account is null ? "" : " AND lm.account = $account")}
            """;
        var own = account is null ? "" : " AND account = $account";
        var sql = mailbox.Kind switch
        {
            MailRoles.Inbox => $"{ByRole(MailRoles.Inbox)} UNION {ByLabel(@"'\Inbox'")}",
            MailRoles.Sent => $"{ByRole(MailRoles.Sent)} UNION {ByLabel(@"'\Sent'")}",
            MailRoles.Drafts => $"{ByRole(MailRoles.Drafts)} UNION {ByLabel(@"'\Draft', '\Drafts'")}",
            MailRoles.Junk => $"{ByRole(MailRoles.Junk)} UNION {ByLabel(@"'\Spam'")}",
            MailRoles.All => $"SELECT m.id FROM messages m WHERE {InAllMail("m")}{(account is null ? "" : " AND m.account = $account")}",
            MailRoles.Archive => ByRole(mailbox.Kind),
            MailboxKey.Starred => $"SELECT id FROM messages WHERE (flags & {(int)MessageFlags.Flagged}) != 0{own}",
            MailRoles.Trash => $"SELECT id FROM messages WHERE deleted_at IS NOT NULL{own}",
            MailboxKey.Folder => """
                SELECT message FROM locations WHERE account = $account AND folder = $name
                UNION
                SELECT k.message FROM kept k JOIN messages km ON km.id = k.message WHERE km.account = $account AND k.folder = $name
                """,
            MailboxKey.Label => ByLabel("$name"),
            _ => throw new LibraryException("There’s no such mailbox.", "not_found"),
        };
        if (mailbox.Name is not null) parameters.Add(("$name", mailbox.Name));
        return (sql, [.. parameters]);
    }
}

/// <summary>
/// Reading one person's copy of their mail: their mailboxes, a page of conversations in one, a conversation's
/// messages, searching, and what changed. Everything comes from their own index and files, so nothing here can reach
/// anybody else's.
/// </summary>
public sealed class MailReader(MailStore store, MailPictures? pictures = null)
{
    public const int LongestPage = 100;

    /// <summary>The most people offered at once.</summary>
    public const int MostSuggested = 8;

    /// <summary>
    /// People to offer while somebody types an address: from the copy's own mail, those whose name or address starts
    /// with each word typed, best first. <paramref name="own"/> are the person's own addresses, which aren't offered.
    /// </summary>
    public IReadOnlyList<MailPerson> People(string? typed, IReadOnlySet<string> own, int limit = MostSuggested)
    {
        var words = MailSuggestions.Words(typed);
        if (words.Count == 0) return [];
        using var index = store.OpenIndex();
        var everyone = new HashSet<string>(own, StringComparer.OrdinalIgnoreCase);
        // Copies kept after their accounts were disconnected are the person's own addresses too.
        foreach (var (_, address, _) in index.Accounts())
            if (address is not null) everyone.Add(address);
        return MailSuggestions.Rank(index.PeopleIn(words, MailSuggestions.Scanned), words, everyone, Math.Clamp(limit, 1, 20));
    }

    /// <summary>
    /// The page to show a message in: its HTML cleaned, or its text. Pictures from the internet are left out unless
    /// <paramref name="withPictures"/> says to show them, and then come from the host.
    /// </summary>
    public async Task<string> BodyAsync(long id, bool withPictures, CancellationToken cancellationToken)
    {
        using var message = await LoadAsync(id, cancellationToken);
        return MailHtml.Page(id, message.HtmlBody, message.TextBody, Parts(message), withPictures).Html;
    }

    /// <summary>One of a message's parts, by its number among them all: an attachment, or a picture it was sent with.</summary>
    public async Task<MailPartContent> PartAsync(long id, int part, CancellationToken cancellationToken)
    {
        // The address allows a negative number; it's answered before the message is read.
        if (part < 0) throw new LibraryException("That message has no such attachment.", "not_found");
        using var message = await LoadAsync(id, cancellationToken);
        var entity = message.BodyParts.Skip(part).FirstOrDefault();
        if (entity is null) throw new LibraryException("That message has no such attachment.", "not_found");
        using var content = new MemoryStream();
        switch (entity)
        {
            case MimeKit.MimePart { Content: { } mime } single:
                await mime.DecodeToAsync(content, cancellationToken);
                return new MailPartContent(content.ToArray(), single.ContentType.MimeType.ToLowerInvariant(),
                    string.IsNullOrWhiteSpace(single.FileName) ? $"Attachment {part + 1}" : single.FileName);
            case MimeKit.MessagePart { Message: { } forwarded }:
                await forwarded.WriteToAsync(content, cancellationToken);
                return new MailPartContent(content.ToArray(), "message/rfc822",
                    (string.IsNullOrWhiteSpace(forwarded.Subject) ? "Forwarded message" : forwarded.Subject) + ".eml");
            default:
                throw new LibraryException("That message has no such attachment.", "not_found");
        }
    }

    /// <summary>One of the pictures from the internet a message asks for, by its number, fetched by the host now.</summary>
    public async Task<MailPicture> PictureAsync(long id, int number, CancellationToken cancellationToken)
    {
        if (pictures is null) throw new LibraryException("Pictures in mail can’t be fetched here.", "unavailable");
        string url;
        using (var message = await LoadAsync(id, cancellationToken))
        {
            var found = message.HtmlBody is { } html ? MailHtml.Clean(id, html, Parts(message), pictures: false).Pictures : [];
            if (number < 0 || number >= found.Count) throw new LibraryException("That message has no such picture.", "not_found");
            url = found[number];
        }
        return await pictures.FetchAsync(url, cancellationToken);
    }

    /// <summary>A message of this person's, whole, from its file.</summary>
    private async Task<MimeKit.MimeMessage> LoadAsync(long id, CancellationToken cancellationToken)
    {
        StoredMessage? stored;
        using (var index = store.OpenIndex()) stored = index.Message(id);
        if (stored is null) throw new LibraryException("That message isn’t here any more.", "not_found");
        var path = store.FileOf(stored.Account, stored.File);
        if (!stored.Downloaded || !File.Exists(path))
            throw new LibraryException("That message hasn’t been downloaded yet. It will be soon.", "unavailable");
        try
        {
            return await MimeKit.MimeMessage.LoadAsync(path, cancellationToken);
        }
        catch (FormatException)
        {
            throw new LibraryException("That message can’t be read, but it’s still saved as it arrived.", "unreadable");
        }
    }

    /// <summary>The parts a message names by Content-ID, for the pictures it shows from among them.</summary>
    private static Dictionary<string, int> Parts(MimeKit.MimeMessage message)
    {
        var parts = new Dictionary<string, int>(StringComparer.Ordinal);
        var number = 0;
        foreach (var entity in message.BodyParts)
        {
            if (entity.ContentId is { Length: > 0 } id) parts.TryAdd(id, number);
            number++;
        }
        return parts;
    }

    public MailMailboxes Mailboxes(IReadOnlyList<MailAccount> connected)
    {
        using var index = store.OpenIndex();
        var cursor = index.Cursor();
        var known = index.Accounts().ToDictionary(account => account.Account, StringComparer.Ordinal);
        MailMailbox Box(MailboxKey key, string name, bool counted = false) =>
            new(key.Id, name, key.Kind is MailboxKey.Folder or MailboxKey.Label ? null : key.Kind, counted ? index.Unread(key) : null);

        var together = new List<MailMailbox>
        {
            Box(new MailboxKey(null, MailRoles.Inbox, null), "Inbox", counted: true),
            Box(new MailboxKey(null, MailboxKey.Starred, null), "Starred"),
            Box(new MailboxKey(null, MailRoles.Sent, null), "Sent"),
            Box(new MailboxKey(null, MailRoles.Drafts, null), "Drafts"),
            // Uncloud's own, as Gmail's is, with nothing counted: what's unread is the inbox's to say.
            Box(new MailboxKey(null, MailRoles.All, null), "All Mail"),
            Box(new MailboxKey(null, MailRoles.Junk, null), "Junk", counted: true),
            Box(new MailboxKey(null, MailRoles.Trash, null), "Trash"),
        };

        var accounts = new List<MailAccountMailboxes>();
        var connectedIds = connected.Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        var all = connected.Select(account => (account.Id, (string?)account.Address, Connected: true))
            .Concat(known.Values.Where(account => !connectedIds.Contains(account.Account))
                .OrderBy(account => account.Address, StringComparer.OrdinalIgnoreCase)
                .Select(account => (account.Account, account.Address, Connected: false)));
        foreach (var (id, address, isConnected) in all)
        {
            var gmail = known.TryGetValue(id, out var found) && found.Gmail;
            // Those the server lists, and those mail Uncloud took off the server is still in.
            var folders = index.MailboxFolders(id);
            var roles = folders.Where(folder => folder.Role is not null).Select(folder => folder.Role!).ToHashSet();
            var boxes = new List<MailMailbox>
            {
                Box(new MailboxKey(id, MailRoles.Inbox, null), "Inbox", counted: true),
                Box(new MailboxKey(id, MailboxKey.Starred, null), "Starred"),
            };
            if (gmail || roles.Contains(MailRoles.Sent)) boxes.Add(Box(new MailboxKey(id, MailRoles.Sent, null), "Sent"));
            if (gmail || roles.Contains(MailRoles.Drafts)) boxes.Add(Box(new MailboxKey(id, MailRoles.Drafts, null), "Drafts"));
            if (roles.Contains(MailRoles.Archive)) boxes.Add(Box(new MailboxKey(id, MailRoles.Archive, null), "Archive", counted: true));
            // Every account's, whether or not its provider has a folder of all mail.
            boxes.Add(Box(new MailboxKey(id, MailRoles.All, null), "All Mail"));
            if (gmail || roles.Contains(MailRoles.Junk))
                boxes.Add(Box(new MailboxKey(id, MailRoles.Junk, null), gmail ? "Spam" : "Junk", counted: true));
            boxes.Add(Box(new MailboxKey(id, MailRoles.Trash, null), "Trash"));
            if (gmail)
                boxes.AddRange(index.UserLabels(id).Select(label => Box(new MailboxKey(id, MailboxKey.Label, label), label, counted: true)));
            else
                boxes.AddRange(folders.Where(folder => folder.Role is null)
                    .OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(folder => Box(new MailboxKey(id, MailboxKey.Folder, folder.Name), folder.Name, counted: true)));
            accounts.Add(new MailAccountMailboxes(id, address, isConnected, gmail, boxes));
        }
        return new MailMailboxes(cursor, together, accounts);
    }

    /// <summary>
    /// A page of the conversations in a mailbox, newest first; with <paramref name="query"/>, only those with a message
    /// matching it. Without a mailbox, the search is of everything but Trash.
    /// </summary>
    /// <param name="before">The <see cref="MailConversationPage.Next"/> of the page before, or null for the first.</param>
    /// <param name="only">
    /// Conversations to ask about alone, at most <see cref="LongestPage"/>: those of them still in the mailbox (and
    /// matching), as they are now, all on one page. How the apps catch up on conversations shown further down a list
    /// than the page they read again.
    /// </param>
    public MailConversationPage Conversations(string? mailbox, string? query, string? before, int limit,
        IReadOnlyCollection<long>? only = null)
    {
        var key = mailbox is null ? null : MailboxKey.Parse(mailbox);
        var match = query is null ? null : Match(query);
        if (only is not null)
        {
            if (only.Count > LongestPage)
                throw new LibraryException($"Ask about at most {LongestPage} conversations at once.", "invalid");
            before = null;
            limit = Math.Max(only.Count, 1);
        }
        limit = Math.Clamp(limit, 1, LongestPage);
        using var index = store.OpenIndex();
        // Read before the page, so anything that changes while it's read is told of by /changes afterwards.
        var cursor = index.Cursor();
        if (query is not null && match is null) return new MailConversationPage(cursor, [], null);
        var page = index.Page(key, match, After(before), limit + 1, only);
        var shown = page.Take(limit).ToList();
        var next = page.Count > limit ? $"{shown[^1].Latest}.{shown[^1].Conversation}" : null;
        return new MailConversationPage(cursor, index.Summaries(shown, key?.IsTrash == true), next);
    }

    /// <summary>A conversation's messages, read from the copy: what each says comes from its file once it's downloaded.</summary>
    public async Task<MailConversationView> ConversationAsync(long id, CancellationToken cancellationToken)
    {
        IReadOnlyList<(StoredMessage Message, IReadOnlyList<string> Labels, IReadOnlyList<string> Folders)> stored;
        using (var index = store.OpenIndex()) stored = index.Conversation(id);
        if (stored.Count == 0) throw new LibraryException("That conversation isn’t here any more.", "not_found");

        var messages = new List<MailMessageView>();
        foreach (var (message, labels, folders) in stored)
        {
            MailView? view = null;
            var kept = false;
            if (message.Downloaded)
            {
                var path = store.FileOf(message.Account, message.File);
                kept = File.Exists(path);
                // A file that can't be read (MimeKit can't make sense of it, or it can't be opened just now) leaves its
                // message with what the index knows, rather than failing the whole conversation.
                try
                {
                    if (kept) view = await MailText.ViewAsync(path, cancellationToken);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            messages.Add(new MailMessageView(
                message.Id,
                message.Account,
                message.MessageId,
                view?.From is { Count: > 0 } from ? from : MailText.People(message.Sender),
                view?.To ?? MailText.People(message.Recipients),
                view?.Cc ?? MailText.People(message.Cc),
                view?.ReplyTo ?? [],
                view?.DeliveredTo ?? [],
                view?.Subject ?? message.Subject,
                message.SentAt ?? view?.Date ?? DateTimeOffset.FromUnixTimeMilliseconds(message.Received),
                !message.Flags.HasFlag(MessageFlags.Seen),
                message.Flags.HasFlag(MessageFlags.Flagged),
                message.Flags.HasFlag(MessageFlags.Answered),
                labels,
                folders,
                message.DeletedAt,
                kept,
                view?.Text,
                view?.Html ?? false,
                view?.Attachments ?? [],
                view?.Pictures ?? 0,
                OnlyInUncloud: message.Kept));
        }
        var first = stored[0].Message;
        return new MailConversationView(id, first.Account,
            stored.Select(entry => entry.Message.Subject).FirstOrDefault(subject => !string.IsNullOrWhiteSpace(subject)), messages);
    }

    /// <summary>
    /// The conversations changed after <paramref name="since"/>, a cursor from an earlier answer. Without one, only the
    /// cursor to start from.
    /// </summary>
    public MailChanges Changes(long? since, int most = 500)
    {
        using var index = store.OpenIndex();
        var cursor = index.Cursor();
        if (since is not { } after) return new MailChanges(cursor, [], false, false);
        // Further on than the copy has got: the index was thrown away and rebuilt, and numbered afresh.
        if (after > cursor) return new MailChanges(cursor, [], false, true);
        var (conversations, many) = index.Changed(after, most);
        return new MailChanges(cursor, conversations, many, false);
    }

    /// <summary>Each word looked for as typed, and as the start of a longer one, so nothing in it is read as FTS5's syntax.</summary>
    internal static string? Match(string query)
    {
        var words = Words(query);
        return words.Count == 0 ? null : string.Join(" ", words);
    }

    /// <summary>The same, with words of their own for who it's from and who it's to, each looked for only there.</summary>
    internal static string? Match(string? words, string? from, string? to)
    {
        var all = new List<string>();
        foreach (var (column, said) in new[] { ("", words), ("sender : ", from), ("recipients : ", to) })
        {
            if (string.IsNullOrWhiteSpace(said)) continue;
            var found = Words(said);
            if (found.Count > 0) all.Add($"({column}({string.Join(" AND ", found)}))");
        }
        return all.Count == 0 ? null : string.Join(" AND ", all);
    }

    private static List<string> Words(string said) =>
        // A word with no letters or digits in it would be no word at all to the index, and a mistake to FTS5.
        said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Any(char.IsLetterOrDigit))
            .Select(word => "\"" + word.Replace("\"", "\"\"") + "\"*").ToList();

    internal static (long Latest, long Conversation)? After(string? before)
    {
        if (string.IsNullOrEmpty(before)) return null;
        var parts = before.Split('.');
        if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var latest)
            && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var conversation))
            return (latest, conversation);
        throw new LibraryException("That page of conversations isn’t one Uncloud gave.", "invalid");
    }
}
