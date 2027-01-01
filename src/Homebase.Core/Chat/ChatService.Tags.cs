using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Tags (docs/chat.md, Tags): what groups channels together. They matter most to guests, who may look in on, and join,
/// any open channel that shares a tag with one they're in. A private channel's tags open others to the guests in it, and
/// never open it to anybody.
/// </summary>
public sealed partial class ChatService
{
    /// <summary>How many tags a channel can have, and how long each can be.</summary>
    public const int MostTags = 10;
    public const int LongestTag = 40;

    /// <summary>
    /// The open channels a guest who isn't in them may look in on, as a condition on <c>conversations c</c>: ones in the
    /// same space as a channel they're in, or, where neither is in a space, sharing a tag with one; and that nobody took
    /// them out of. Everything a guest can reach
    /// without being in it is decided here.
    /// </summary>
    private const string OpenToGuest = """
        c.kind = 'channel' AND c.private = 0 AND c.everyone = 0 AND c.archived_at IS NULL
        AND NOT EXISTS (SELECT 1 FROM people p WHERE p.conversation = c.id AND p.person = $me)
        AND NOT EXISTS (SELECT 1 FROM removed r WHERE r.conversation = c.id AND r.person = $me)
        AND (
            (c.space IS NULL AND EXISTS (
                SELECT 1 FROM tags t JOIN tags mine ON mine.tag_key = t.tag_key
                JOIN people p ON p.conversation = mine.conversation AND p.person = $me
                JOIN conversations theirs ON theirs.id = mine.conversation AND theirs.space IS NULL
                WHERE t.conversation = c.id))
            OR (c.space IS NOT NULL AND EXISTS (
                SELECT 1 FROM conversations theirs JOIN people p ON p.conversation = theirs.id AND p.person = $me
                WHERE theirs.space = c.space)))
        """;

    private static bool IsOpenToGuest(SqliteConnection connection, SqliteTransaction? transaction, string guest, string id) =>
        Sql.Number(connection, transaction, $"SELECT COUNT(*) FROM conversations c WHERE c.id = $id AND {OpenToGuest}",
            ("$id", id), ("$me", guest)) > 0;

    /// <summary>
    /// Each channel's tags, or just one's, as the person may see them. A guest looking in on a channel sees only the
    /// tags they share with it: another names a group of channels nobody has let them see.
    /// </summary>
    private static Dictionary<string, List<string>> TagsOf(SqliteConnection connection, ChatCaller caller, string? only = null) =>
        Sql.Rows(connection, null, $"""
            SELECT t.conversation, t.tag FROM tags t
            WHERE ($only IS NULL OR t.conversation = $only)
            {(caller.Guest ? """
                AND (EXISTS (SELECT 1 FROM people p WHERE p.conversation = t.conversation AND p.person = $me)
                     OR EXISTS (SELECT 1 FROM tags mine JOIN people p ON p.conversation = mine.conversation AND p.person = $me
                                WHERE mine.tag_key = t.tag_key))
                """ : "")}
            ORDER BY t.tag_key
            """, reader => (Conversation: reader.GetString(0), Tag: reader.GetString(1)), ("$only", only), ("$me", caller.Id))
        .GroupBy(row => row.Conversation, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Select(row => row.Tag).ToList(), StringComparer.Ordinal);

    /// <summary>
    /// Gives a channel these tags in place of the ones it had, and says whether that changed anything. A tag another
    /// channel the person can see has already is spelled as it is there.
    /// </summary>
    private static bool Retag(SqliteConnection connection, SqliteTransaction transaction, ChatCaller caller, Row row,
        IReadOnlyList<string> tags, IReadOnlyList<string>? expectedTags)
    {
        var had = Sql.Rows(connection, transaction, "SELECT tag FROM tags WHERE conversation = $id ORDER BY tag_key",
            reader => reader.GetString(0), ("$id", row.Id));
        if (expectedTags is not null && !had.ToHashSet(StringComparer.Ordinal).SetEquals(expectedTags))
            throw new LibraryException("The channel’s tags changed. Reopen Details and try again.", "stale");

        var wanted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            var called = Tag(tag);
            wanted.TryAdd(Key(called), called);
        }
        if (wanted.Count > MostTags) throw new LibraryException($"A channel can have up to {MostTags} tags.", "invalid");
        if (wanted.Count > 0 && row.Everyone)
            throw new LibraryException("Everybody with an account is in this channel, so it can’t have tags.", "invalid");
        if (wanted.Count > 0 && row.Space is not null)
            throw new LibraryException("A channel in a space can’t have tags.", "invalid");
        foreach (var key in wanted.Keys.ToList())
            if (Sql.Rows(connection, transaction, """
                    SELECT t.tag FROM tags t JOIN conversations c ON c.id = t.conversation
                    WHERE t.tag_key = $key AND t.conversation <> $id AND (c.private = 0
                        OR EXISTS (SELECT 1 FROM people p WHERE p.conversation = c.id AND p.person = $me))
                    ORDER BY c.created_at LIMIT 1
                    """, reader => reader.GetString(0), ("$key", key), ("$id", row.Id), ("$me", caller.Id)).FirstOrDefault() is { } there)
                wanted[key] = there;
        if (had.Order(StringComparer.Ordinal).SequenceEqual(wanted.Values.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return false;
        Sql.Run(connection, transaction, "DELETE FROM tags WHERE conversation = $id", ("$id", row.Id));
        foreach (var (key, tag) in wanted)
            Sql.Run(connection, transaction, "INSERT INTO tags(conversation, tag, tag_key) VALUES ($id, $tag, $key)",
                ("$id", row.Id), ("$tag", tag), ("$key", key));
        return true;
    }

    /// <summary>
    /// Whether giving an open channel these tags would let in guests of a channel the person isn't shown: a private one
    /// they aren't in, or an archived one. The details name every other, and can only say of these that there are some.
    /// One whose guests its tags let in already isn't counted, nor an archived one with no guests, which can't get any.
    /// </summary>
    public bool LetsInUnseen(ChatCaller caller, string id, IReadOnlyList<string> tags)
    {
        RequireAccount(caller);
        using var connection = Store().Open();
        var (row, standing) = Reach(connection, null, caller, id);
        if (standing != Standing.Member) throw new LibraryException("Join the channel to change it.", "forbidden");
        if (tags.Count > MostTags) throw new LibraryException($"A channel can have up to {MostTags} tags.", "invalid");
        // In a space, a tag lets nobody in.
        if (row.Kind != Channel || row.Private || row.Everyone || row.Archived || row.Space is not null) return false;
        return tags.Select(tag => Key(Tag(tag))).ToList().Any(key => Sql.Number(connection, null, """
            SELECT COUNT(*) FROM tags t JOIN conversations c ON c.id = t.conversation
            WHERE t.tag_key = $key AND c.id <> $id AND c.space IS NULL AND (c.private = 1 OR c.archived_at IS NOT NULL)
              AND NOT EXISTS (SELECT 1 FROM people p WHERE p.conversation = c.id AND p.person = $me)
              AND (c.archived_at IS NULL OR EXISTS (SELECT 1 FROM people p WHERE p.conversation = c.id AND p.guest = 1))
              AND NOT EXISTS (SELECT 1 FROM tags s JOIN tags mine ON mine.tag_key = s.tag_key AND mine.conversation = $id
                              WHERE s.conversation = c.id)
            """, ("$key", key), ("$id", row.Id), ("$me", caller.Id)) > 0);
    }

    /// <summary>
    /// Whether guests who aren't in a channel may be able to look in on it while it's open, by its space or its tags. Their
    /// lists are read again when such a channel comes or goes, since nothing else tells them.
    /// </summary>
    private static bool OpensToGuests(SqliteConnection connection, SqliteTransaction transaction, Row row) =>
        row.Space is not null
        || Sql.Number(connection, transaction, "SELECT COUNT(*) FROM tags WHERE conversation = $id", ("$id", row.Id)) > 0;

    /// <summary>
    /// A tag as it's kept: without a leading #, and with one ordinary space wherever there's any, so two that look the
    /// same are. The apps do the same to one being typed, to say whose guests it lets in before it's saved
    /// (<c>plainTag</c> in chatApi.ts, <c>ChatTagChoice.plain</c>).
    /// </summary>
    private static string Tag(string? tag)
    {
        var called = string.Join(' ', Plain(tag).TrimStart('#').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (called.Length == 0) throw new LibraryException("Give the tag a name.", "invalid");
        if (called.Length > LongestTag) throw new LibraryException($"A tag can be up to {LongestTag} characters.", "invalid");
        return called;
    }
}
