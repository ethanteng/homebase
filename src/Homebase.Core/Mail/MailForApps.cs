using System.Text.Json;
using MailKit;

namespace Homebase.Core.Mail;

/// <summary>Some of a person's mail: that of these accounts and no others, and of these days, from the first up to the second.</summary>
internal sealed record MailWithin(IReadOnlyCollection<string> Accounts, DateTimeOffset? Since = null, DateTimeOffset? Until = null);

/// <summary>A message as an app may be told of it (docs/connected-apps.md): its row, and the start of its words.</summary>
internal sealed record ReadableMessage(
    long Id, long Conversation, string Account, string? Subject, string? Sender, MessageFlags Flags, long Received, string Words, bool Attachments);

/// <summary>
/// The index's answers for connected apps (docs/connected-apps.md, What an app can do). Apart from the ones Uncloud's own
/// apps ask for: these are only of the accounts somebody chose, never of what's in Trash or Junk, at the provider or here,
/// and go as if what's held back weren't there.
/// </summary>
internal sealed partial class MailIndex
{
    /// <summary>How much of a message's words is read to tell whether it's one to hold back.</summary>
    internal const int WordsRead = 4000;

    /// <summary>
    /// A page of the conversations with a message in a mailbox (inbox, sent or all), in <paramref name="within"/> and, with
    /// <paramref name="match"/>, matching it: newest first by their newest such message, starting after
    /// <paramref name="before"/>.
    /// </summary>
    /// <param name="heldBack">
    /// Whether a message, by its subject and the start of its words, is one to hold back. It's asked as messages are looked
    /// for, not of what was found: a message held back never puts its conversation on a page, dates it, or takes up room on
    /// one. Otherwise an app could tell that one matched, and find out what's in it by looking for a little at a time.
    /// </param>
    public IReadOnlyList<(long Conversation, long Latest)> AppPage(string place, MailWithin within, string? match,
        (long Latest, long Conversation)? before, int limit, Func<string?, string?, bool> heldBack)
    {
        _connection.CreateFunction("held_back", heldBack, isDeterministic: true);
        var (sql, parameters) = AppQuery(place, within, match, before, limit);
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var page = new List<(long, long)>();
        while (reader.Read()) page.Add((reader.GetInt64(0), reader.GetInt64(1)));
        return page;
    }

    private static (string Sql, (string, object?)[] Parameters) AppQuery(string place, MailWithin within, string? match,
        (long Latest, long Conversation)? before, int limit)
    {
        var parameters = AppParameters(place, within, match);
        parameters.Add(("$limit", limit));
        var after = "";
        if (before is { } last)
        {
            after = "AND (m.received < $latest OR (m.received = $latest AND m.conversation < $conversation))";
            parameters.Add(("$latest", last.Latest));
            parameters.Add(("$conversation", last.Conversation));
        }
        string Told(string m) => $"""
            {Wanted(m, place, within, match)}
            AND NOT held_back({m}.subject, (SELECT substr(body, 1, {WordsRead}) FROM search WHERE rowid = {m}.id))
            """;
        // Newest first by when they arrived, as a page of All Mail is read (AllMailPage): each message that's the newest of its
        // conversation there, until there are enough.
        return ($"""
            SELECT m.conversation, m.received FROM messages m
            WHERE +m.conversation IS NOT NULL AND {Told("m")} {after}
              AND NOT EXISTS (SELECT 1 FROM messages n
                              WHERE n.conversation = m.conversation AND n.received >= m.received
                                AND (n.received > m.received OR n.id > m.id) AND {Told("n")})
            ORDER BY m.received DESC, m.conversation DESC
            LIMIT $limit
            """, [.. parameters]);
    }

    /// <summary>The plan SQLite makes for an app's page, for the tests to check it walks an index.</summary>
    internal IReadOnlyList<string> AppPlan(string place, MailWithin within, string? match)
    {
        _connection.CreateFunction("held_back", (string? _, string? _) => false, isDeterministic: true);
        var (sql, parameters) = AppQuery(place, within, match, null, 51);
        using var command = Command("EXPLAIN QUERY PLAN " + sql, parameters);
        using var reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read()) plan.Add(reader.GetString(3));
        return plan;
    }

    /// <summary>
    /// The newest messages a search is of, held back or not, for telling the person what was held back from it. Never for
    /// the app.
    /// </summary>
    public IReadOnlyList<ReadableMessage> Searched(string place, MailWithin within, string? match, int most)
    {
        var parameters = AppParameters(place, within, match);
        parameters.Add(("$most", most));
        return ReadableMessages($"WHERE {Wanted("m", place, within, match)} ORDER BY m.received DESC, m.id DESC LIMIT $most", parameters);
    }

    /// <summary>The messages of these conversations an app may be told of, oldest first, what's to be held back among them.</summary>
    public IReadOnlyList<ReadableMessage> Readable(IReadOnlyCollection<long> conversations, IReadOnlyCollection<string> accounts) =>
        ReadableMessages($"""
            WHERE m.conversation IN (SELECT value FROM json_each($ids)) AND m.account IN (SELECT value FROM json_each($accounts))
              AND {OutOfTheTrash("m")}
            ORDER BY m.received, m.id
            """, [("$ids", JsonSerializer.Serialize(conversations)), ("$accounts", JsonSerializer.Serialize(accounts))]);

    private List<ReadableMessage> ReadableMessages(string which, List<(string, object?)> parameters)
    {
        using var command = Command($"""
            SELECT m.id, m.conversation, m.account, m.subject, m.sender, m.flags, m.received, substr(s.body, 1, {WordsRead}), s.attachments != ''
            FROM messages m LEFT JOIN search s ON s.rowid = m.id {which}
            """, [.. parameters]);
        using var reader = command.ExecuteReader();
        var messages = new List<ReadableMessage>();
        while (reader.Read())
            messages.Add(new ReadableMessage(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                (MessageFlags)reader.GetInt64(5), reader.GetInt64(6), reader.IsDBNull(7) ? "" : reader.GetString(7),
                !reader.IsDBNull(8) && reader.GetInt64(8) != 0));
        return messages;
    }

    /// <summary>What a message, as <paramref name="m"/> names it, has to be for a search to be of it, but for whether it's held back.</summary>
    private static string Wanted(string m, string place, MailWithin within, string? match)
    {
        var wanted = new List<string>
        {
            // Checked for, not looked for (the +): SQLite would otherwise gather everything in the accounts, and sort it.
            within.Accounts.Count == 0 ? "0" : $"+{m}.account IN ({string.Join(", ", within.Accounts.Select((_, number) => $"$within{number}"))})",
        };
        if (within.Since is not null) wanted.Add($"{m}.received >= $since");
        if (within.Until is not null) wanted.Add($"{m}.received < $until");
        if (match is not null) wanted.Add($"{m}.id IN (SELECT rowid FROM search WHERE search MATCH $match)");
        if (place != MailRoles.All) wanted.Add($"{m}.id IN ({Source(new MailboxKey(null, place, null)).Sql})");
        wanted.Add(OutOfTheTrash(m));
        return string.Join(" AND ", wanted);
    }

    private static List<(string, object?)> AppParameters(string place, MailWithin within, string? match)
    {
        var parameters = within.Accounts.Select((account, number) => ($"$within{number}", (object?)account)).ToList();
        if (within.Since is { } since) parameters.Add(("$since", since.ToUnixTimeMilliseconds()));
        if (within.Until is { } until) parameters.Add(("$until", until.ToUnixTimeMilliseconds()));
        if (match is not null) parameters.Add(("$match", match));
        if (place != MailRoles.All) parameters.AddRange(Source(new MailboxKey(null, place, null)).Parameters);
        return parameters;
    }
}
