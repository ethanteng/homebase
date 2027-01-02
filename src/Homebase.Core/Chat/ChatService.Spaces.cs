using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Spaces (docs/chat.md, Spaces): open channels that stand on their own, at an address of their own, where people ask to
/// join or join. Nobody is in a space as such: whoever is in one of its channels can look in on the others and join them.
/// Its channels have no tags, which it takes the place of: nothing leads out of it, or into it but its own door. Somebody
/// who has asked is a guest in no channel, who can reach nothing until an administrator lets them in.
/// </summary>
public sealed partial class ChatService
{
    public const string JoinByAsking = "ask";
    public const string JoinFreely = "open";
    public const string JoinByInvitationOnly = "invited";

    /// <summary>As long as a tag can be, since that's what a space's name is when it stops being one.</summary>
    public const int LongestSpace = LongestTag;
    public const int LongestQuestion = 150;
    public const int LongestAnswer = 500;
    /// <summary>The most people who can be waiting to be let into one space.</summary>
    public const int MostRequests = 200;

    // Never as long as an invitation's token, which is 43 characters and read from the same place in the address.
    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?$")]
    private static partial Regex SlugPattern();

    private sealed record SpaceRow(string Id, string Name, string Slug, string? About, string Joining, string? Question, string? Start, bool Messages);

    private static SpaceRow? FindSpace(SqliteConnection connection, SqliteTransaction? transaction, string column, string? value) =>
        Sql.Rows(connection, transaction, $"SELECT id, name, slug, about, joining, question, start, messages FROM spaces WHERE {column} = $value", ReadSpace,
            ("$value", value)).FirstOrDefault();

    private static SpaceRow ReadSpace(SqliteDataReader reader) => new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
        reader.Text(3), reader.GetString(4), reader.Text(5), reader.Text(6), reader.GetInt64(7) != 0);

    /// <summary>The channels of a space somebody could join now, by name.</summary>
    private static List<Row> OpenChannels(SqliteConnection connection, SqliteTransaction? transaction, string space) =>
        Sql.Rows(connection, transaction, $"""
            SELECT {Columns} FROM conversations c
            WHERE c.space = $space AND c.kind = 'channel' AND c.private = 0 AND c.everyone = 0 AND c.archived_at IS NULL ORDER BY c.name_key
            """, ReadRow, ("$space", space));

    /// <summary>Where somebody joining starts: the channel chosen for it, or the oldest while that one can't be joined.</summary>
    private static Row? StartOf(SpaceRow space, List<Row> channels) =>
        channels.FirstOrDefault(channel => channel.Id == space.Start) ?? channels.MinBy(channel => channel.CreatedAt);

    private static bool IsInSpace(SqliteConnection connection, SqliteTransaction? transaction, string person, string space) =>
        Sql.Number(connection, transaction, """
            SELECT COUNT(*) FROM people p JOIN conversations c ON c.id = p.conversation WHERE p.person = $person AND c.space = $space
            """, ("$person", person), ("$space", space)) > 0;

    private static string? JoinedSpaceChannel(SqliteConnection connection, SqliteTransaction transaction, string person, SpaceRow space) =>
        Sql.Rows(connection, transaction, """
            SELECT c.id FROM people p JOIN conversations c ON c.id = p.conversation
            WHERE p.person = $person AND c.space = $space
            ORDER BY c.archived_at IS NOT NULL, c.id IS NOT $start, c.created_at, c.id LIMIT 1
            """, reader => reader.GetString(0), ("$person", person), ("$space", space.Id), ("$start", space.Start)).FirstOrDefault();

    private static bool IsAnywhere(ChatStore store, string person)
    {
        using var connection = store.Open();
        return Sql.Number(connection, null, """
            SELECT COUNT(*) FROM people p JOIN conversations c ON c.id = p.conversation WHERE p.person = $person AND c.kind = 'channel'
            """, ("$person", person)) > 0;
    }

    /// <summary>The spaces somebody is in, by name; for an administrator, every one, with how many are waiting.</summary>
    private static List<ChatSpace> SpacesOf(SqliteConnection connection, ChatCaller caller)
    {
        var admin = caller is { IsAdmin: true, Guest: false };
        return Sql.Rows(connection, null, "SELECT id, name, slug, about, joining, question, start, messages FROM spaces", ReadSpace)
            .Where(space => admin || IsInSpace(connection, null, caller.Id, space.Id))
            .OrderBy(space => space.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(space => View(connection, caller, space)).ToList();
    }

    private static ChatSpace View(SqliteConnection connection, ChatCaller caller, SpaceRow space)
    {
        var admin = caller is { IsAdmin: true, Guest: false };
        return new ChatSpace(space.Id, space.Name, space.Slug, space.About, space.Joining, admin ? space.Question : null,
            StartOf(space, OpenChannels(connection, null, space.Id))?.Id,
            admin ? (int)Sql.Number(connection, null, "SELECT COUNT(*) FROM requests WHERE space = $id", ("$id", space.Id)) : 0,
            UnreadThreads(connection, caller.Id, space.Id), space.Messages);
    }

    // ───────────────────────────── For administrators ─────────────────────────────

    /// <summary>Makes a space of channels that are there already.</summary>
    public ChatSpace MakeSpace(ChatCaller caller, ChatSpaceInput input)
    {
        RequireAdmin(caller);
        var id = Ids.New();
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            Sql.Run(connection, transaction, """
                INSERT INTO spaces(id, name, slug, joining, created_by, created_at) VALUES ($id, $name, $slug, 'ask', $by, $at)
                """, ("$id", id), ("$name", SpaceName(input.Name)), ("$slug", FreeSlug(connection, transaction, input.Slug, id)),
                ("$by", caller.Id), ("$at", Sql.Time(options.Clock.GetUtcNow())));
            Apply(connection, transaction, id, input);
            transaction.Commit();
        }
        Changed();
        return View(connection, caller, FindSpace(connection, null, "id", id)!);
    }

    /// <summary>Changes a space: what's given, and the channels to put in it or take out.</summary>
    public ChatSpace ChangeSpace(ChatCaller caller, string id, ChatSpaceInput input)
    {
        RequireAdmin(caller);
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            if (FindSpace(connection, transaction, "id", id) is null) throw NoSuchSpace();
            if (input.Name is not null)
                Sql.Run(connection, transaction, "UPDATE spaces SET name = $name WHERE id = $id", ("$id", id), ("$name", SpaceName(input.Name)));
            if (input.Slug is not null)
                Sql.Run(connection, transaction, "UPDATE spaces SET slug = $slug WHERE id = $id", ("$id", id),
                    ("$slug", FreeSlug(connection, transaction, input.Slug, id)));
            Apply(connection, transaction, id, input);
            transaction.Commit();
        }
        Changed();
        return View(connection, caller, FindSpace(connection, null, "id", id)!);
    }

    /// <summary>
    /// A space is a tag again: its channels stay, with everybody in them, grouped under its name as a tag. Unless another
    /// channel has that tag already, since everybody who joined the space would then be let into that one too. Its address
    /// stops working, and whoever was waiting is turned away.
    /// </summary>
    public void EndSpace(ChatCaller caller, string id)
    {
        RequireAdmin(caller);
        using var connection = Store().Open();
        List<string> waiting;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var space = FindSpace(connection, transaction, "id", id) ?? throw NoSuchSpace();
            waiting = Sql.Rows(connection, transaction, "SELECT person FROM requests WHERE space = $id", reader => reader.GetString(0), ("$id", id));
            Sql.Run(connection, transaction, """
                INSERT OR IGNORE INTO tags(conversation, tag, tag_key) SELECT c.id, $tag, $key FROM conversations c
                WHERE c.space = $id AND NOT EXISTS (SELECT 1 FROM tags t WHERE t.tag_key = $key)
                """, ("$id", id), ("$tag", space.Name), ("$key", Key(space.Name)));
            Sql.Run(connection, transaction, "UPDATE conversations SET space = NULL WHERE space = $id", ("$id", id));
            Sql.Run(connection, transaction, "DELETE FROM spaces WHERE id = $id", ("$id", id));
            Change(connection, transaction, null, null, "spaces");
            transaction.Commit();
        }
        LetGo(connection, waiting);
        Changed();
    }

    /// <summary>Everybody waiting to be let in, the newest first.</summary>
    public IReadOnlyList<ChatRequest> Requests(ChatCaller caller, string id)
    {
        RequireAdmin(caller);
        using var connection = Store().Open();
        if (FindSpace(connection, null, "id", id) is null) throw NoSuchSpace();
        return Sql.Rows(connection, null, "SELECT person, name, answer, asked_at FROM requests WHERE space = $id ORDER BY asked_at DESC, person",
            reader => new ChatRequest(reader.GetString(0), reader.GetString(1), reader.Text(2), reader.Time(3)!.Value), ("$id", id));
    }

    /// <summary>
    /// Lets somebody who asked into a space, starting where everybody does, or turns them away. Turned away, a guest who's
    /// in nothing else is gone. Nobody is sent anything either way: they find out where they're waiting.
    /// </summary>
    public void AnswerRequest(ChatCaller caller, string id, string person, bool letIn)
    {
        RequireAdmin(caller);
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var space = FindSpace(connection, transaction, "id", id) ?? throw NoSuchSpace();
            var guest = letIn ? guests.Find(person) : null;
            if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM requests WHERE space = $id AND person = $person",
                    ("$id", id), ("$person", person)) == 0 || (letIn && guest is null))
                throw new LibraryException("That request isn’t there any more. Somebody may have answered it already.", "not_found");
            if (letIn && !IsInSpace(connection, transaction, person, id))
            {
                var start = StartOf(space, OpenChannels(connection, transaction, id))
                    ?? throw new LibraryException("There’s no channel for them to start in. Add one to the space first.", "invalid");
                AddGuest(connection, transaction, start, guest!);
            }
            Sql.Run(connection, transaction, "DELETE FROM requests WHERE space = $id AND person = $person", ("$id", id), ("$person", person));
            Change(connection, transaction, null, null, "channels");
            transaction.Commit();
        }
        if (!letIn) LetGo(connection, [person]);
        Changed();
    }

    // ───────────────────────────── For whoever opens its address ─────────────────────────────

    /// <summary>
    /// The space at an address, if somebody could join it there, or is in it or waiting to be: null otherwise, whether
    /// there's none, it's by invitation only, or it has no channel to start in. Those all answer the same. Somebody in it
    /// or waiting can ask by its id too, so a new address doesn't lose whoever is waiting at the old one.
    /// </summary>
    public ChatSpaceDoor? SpaceAt(string? slug, string? person)
    {
        if (host.RootPath is not { } root || slug is null || !SlugPattern().IsMatch(slug.ToLowerInvariant())) return null;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return null;
        using var connection = store.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var at = slug.ToLowerInvariant();
        var named = FindSpace(connection, transaction, "slug", at);
        if ((named ?? FindSpace(connection, transaction, "id", at)) is not { } space) return null;
        var joined = person is null ? null : JoinedSpaceChannel(connection, transaction, person, space);
        var standing = joined is not null ? "in"
            : person is not null && IsWaiting(connection, transaction, person, space.Id) ? "waiting" : null;
        var channels = OpenChannels(connection, transaction, space.Id);
        if (standing is null && (named is null || space.Joining == JoinByInvitationOnly || channels.Count == 0)) return null;
        var start = StartOf(space, channels);
        var people = (int)Sql.Number(connection, transaction, """
            SELECT COUNT(DISTINCT p.person) FROM people p JOIN conversations c ON c.id = p.conversation WHERE c.space = $id
            """, ("$id", space.Id));
        return new ChatSpaceDoor(space.Id, space.Name, space.Slug, space.About, space.Joining, space.Question, people,
            channels.OrderBy(channel => channel.Id == start?.Id ? 0 : 1).Select(channel => channel.Name!).ToList(), standing, joined);
    }

    /// <summary>How somebody stands with a space: <c>in</c> it, <c>waiting</c> to be let in, or neither, which is null.</summary>
    public string? StandingAt(string person, string space)
    {
        using var connection = Store().Open();
        return IsInSpace(connection, null, person, space) ? "in" : IsWaiting(connection, null, person, space) ? "waiting" : null;
    }

    /// <summary>The address of the space a guest in no channel is waiting to be let into, or null for anybody else.</summary>
    public string? WaitingAt(string person)
    {
        using var connection = Store().Open();
        return Sql.Rows(connection, null, """
            SELECT s.slug FROM requests r JOIN spaces s ON s.id = r.space
            WHERE r.person = $person AND NOT EXISTS (
                SELECT 1 FROM people p JOIN conversations c ON c.id = p.conversation WHERE p.person = $person AND c.kind = 'channel')
            ORDER BY r.asked_at DESC LIMIT 1
            """, reader => reader.GetString(0), ("$person", person)).FirstOrDefault();
    }

    private static bool IsWaiting(SqliteConnection connection, SqliteTransaction? transaction, string person, string space) =>
        Sql.Number(connection, transaction, "SELECT COUNT(*) FROM requests WHERE space = $space AND person = $person",
            ("$space", space), ("$person", person)) > 0;

    /// <summary>
    /// Joins an account to the starting channel, or a guest when the space permits it. A guest who needs approval
    /// waits with what they answered. Returns the caller's standing and a channel they're in, when they have one.
    /// </summary>
    public (string Standing, string? Start) EnterSpace(ChatCaller caller, string id, string slug, string? answer)
    {
        var said = caller.Guest ? Plain(answer) : "";
        var directory = caller.Guest ? null : Everybody();
        if (said.Length > LongestAnswer) throw new LibraryException($"An answer can be up to {LongestAnswer} characters.", "invalid");
        using var connection = Store().Open();
        string? joined = null;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var guest = caller.Guest ? RequireLiveGuest(caller.Id) : null;
            if (FindSpace(connection, transaction, "id", id) is not { } space || space.Slug != slug) throw NotJoinable();
            if (JoinedSpaceChannel(connection, transaction, caller.Id, space) is { } already) return ("in", already);
            if (space.Joining == JoinByInvitationOnly || StartOf(space, OpenChannels(connection, transaction, id)) is not { } start) throw NotJoinable();
            var takenOut = caller.Guest && Sql.Number(connection, transaction, """
                SELECT COUNT(*) FROM removed r JOIN conversations c ON c.id = r.conversation WHERE r.person = $person AND c.space = $id
                """, ("$person", caller.Id), ("$id", id)) > 0;
            if (guest is null)
            {
                if (!AddPerson(connection, transaction, start.Id, caller.Id, guest: false, start.LastMessage, directory!))
                    throw NotJoinable();
                joined = start.Id;
            }
            else if (space.Joining == JoinFreely && !takenOut)
            {
                AddGuest(connection, transaction, start, guest);
                joined = start.Id;
            }
            else
            {
                if (!IsWaiting(connection, transaction, caller.Id, id)
                    && Sql.Number(connection, transaction, "SELECT COUNT(*) FROM requests WHERE space = $id", ("$id", id)) >= MostRequests)
                    throw new LibraryException($"{space.Name} can’t take any more requests right now. Try again later.", "too_many_attempts");
                Sql.Run(connection, transaction, """
                    INSERT INTO requests(space, person, name, answer, asked_at) VALUES ($id, $person, $name, $answer, $at)
                    ON CONFLICT(space, person) DO UPDATE SET answer = excluded.answer
                    """, ("$id", id), ("$person", caller.Id), ("$name", guest.Name), ("$answer", said.Length == 0 ? null : said),
                    ("$at", Sql.Time(options.Clock.GetUtcNow())));
                // Only accounts' lists say how many are waiting.
                Change(connection, transaction, null, null, "channels");
            }
            transaction.Commit();
        }
        Changed();
        return (joined is null ? "waiting" : "in", joined);
    }

    /// <summary>Which space each guest is in or waiting for, by its name, for Settings.</summary>
    public IReadOnlyDictionary<string, (string Space, bool Waiting)> GuestSpaces()
    {
        var spaces = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        if (host.RootPath is not { } root || !File.Exists(Path.Combine(root, ChatStore.DirectoryName, ChatStore.DatabaseName))) return spaces;
        using var connection = new ChatStore(root).Open();
        foreach (var (person, space, waiting) in Sql.Rows(connection, null, """
                     SELECT p.person, s.name, 0 FROM people p JOIN conversations c ON c.id = p.conversation JOIN spaces s ON s.id = c.space
                     WHERE p.guest = 1
                     UNION ALL SELECT r.person, s.name, 1 FROM requests r JOIN spaces s ON s.id = r.space
                     """, reader => (reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0)))
            spaces.TryAdd(person, (space, waiting));
        return spaces;
    }

    // ───────────────────────────── Checking and keeping ─────────────────────────────

    /// <summary>Everything about a space but its name and address, as part of making or changing it.</summary>
    private static void Apply(SqliteConnection connection, SqliteTransaction transaction, string id, ChatSpaceInput input)
    {
        if (input.About is not null)
        {
            var about = Plain(input.About);
            if (about.Length > LongestTopic) throw new LibraryException($"What it’s about can be up to {LongestTopic} characters.", "invalid");
            Sql.Run(connection, transaction, "UPDATE spaces SET about = $about WHERE id = $id", ("$id", id), ("$about", about.Length == 0 ? null : about));
        }
        if (input.Joining is not null)
        {
            if (input.Joining is not (JoinByAsking or JoinFreely or JoinByInvitationOnly)) throw new LibraryException("Choose who can join.", "invalid");
            Sql.Run(connection, transaction, "UPDATE spaces SET joining = $joining WHERE id = $id", ("$id", id), ("$joining", input.Joining));
        }
        if (input.Question is not null)
        {
            var question = Plain(input.Question);
            if (question.Length > LongestQuestion) throw new LibraryException($"A question can be up to {LongestQuestion} characters.", "invalid");
            Sql.Run(connection, transaction, "UPDATE spaces SET question = $question WHERE id = $id", ("$id", id),
                ("$question", question.Length == 0 ? null : question));
        }
        if (input.Messages is { } messages)
            Sql.Run(connection, transaction, "UPDATE spaces SET messages = $on WHERE id = $id", ("$id", id), ("$on", messages ? 1 : 0));
        foreach (var channel in (input.Add ?? []).Distinct(StringComparer.Ordinal))
        {
            var row = Ids.IsId(channel) ? Find(connection, transaction, channel) : null;
            // A private channel answers as one that isn't there: whether it is isn't for a space to say.
            if (row is null || row.Kind != Channel || row.Private) throw new LibraryException("One of those channels isn’t here any more.", "not_found");
            if (row.Everyone) throw new LibraryException($"Everybody with an account is in #{row.Name}, so it can’t be in a space.", "invalid");
            if (row.Archived) throw new LibraryException($"#{row.Name} is archived. Bring it back first.", "invalid");
            if (row.Space is not null && row.Space != id) throw new LibraryException($"#{row.Name} is in another space already.", "conflict");
            Sql.Run(connection, transaction, "UPDATE conversations SET space = $space WHERE id = $id", ("$id", row.Id), ("$space", id));
            // Kept, they'd let everybody who joins here into whatever else has them, the day it leaves the space.
            Sql.Run(connection, transaction, "DELETE FROM tags WHERE conversation = $id", ("$id", row.Id));
        }
        foreach (var channel in (input.Remove ?? []).Distinct(StringComparer.Ordinal))
            Sql.Run(connection, transaction, "UPDATE conversations SET space = NULL WHERE id = $channel AND space = $id", ("$channel", channel), ("$id", id));
        var channels = OpenChannels(connection, transaction, id);
        if (channels.Count == 0) throw new LibraryException("Choose at least one channel.", "invalid");
        if (input.Start is not null)
        {
            if (channels.All(channel => channel.Id != input.Start)) throw new LibraryException("New people have to start in one of its channels.", "invalid");
            Sql.Run(connection, transaction, "UPDATE spaces SET start = $start WHERE id = $id", ("$id", id), ("$start", input.Start));
        }
        // Moving a channel into the space also moves its members in, so their requests are already satisfied.
        if (input.Add is { Length: > 0 })
            Sql.Run(connection, transaction, """
                DELETE FROM requests WHERE space = $space AND person IN (
                    SELECT p.person FROM people p JOIN conversations c ON c.id = p.conversation WHERE c.space = $space)
                """, ("$space", id));
        // What guests may look in on changes with a space's channels, so everybody's list is read again.
        Change(connection, transaction, null, null, "spaces");
    }

    /// <summary>A channel being made in a space: by somebody in it or an administrator, and not private, since a space's are open.</summary>
    private static void RequireSpaceFor(SqliteConnection connection, SqliteTransaction transaction, ChatCaller caller, string space, bool isPrivate)
    {
        if (FindSpace(connection, transaction, "id", space) is null || (!caller.IsAdmin && !IsInSpace(connection, transaction, caller.Id, space)))
            throw NoSuchSpace();
        if (isPrivate) throw new LibraryException("Everybody in a space can see its channels, so they can’t be private.", "invalid");
    }

    private static void RequireAdmin(ChatCaller caller)
    {
        if (caller.Guest || !caller.IsAdmin) throw new LibraryException("Only an admin can do that.", "forbidden");
    }

    private static string SpaceName(string? name)
    {
        var called = string.Join(' ', Plain(name).TrimStart('#').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (called.Length == 0) throw new LibraryException("Give the space a name.", "invalid");
        if (called.Length > LongestSpace) throw new LibraryException($"A space’s name can be up to {LongestSpace} characters.", "invalid");
        return called;
    }

    private static string FreeSlug(SqliteConnection connection, SqliteTransaction transaction, string? slug, string id)
    {
        var wanted = (slug ?? "").Trim().ToLowerInvariant();
        // "back" is where guests' own links are.
        if (!SlugPattern().IsMatch(wanted) || wanted == "back")
            throw new LibraryException("An address can have up to 40 letters, numbers and dashes, like garden-club.", "invalid");
        if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM spaces WHERE slug = $slug AND id <> $id", ("$slug", wanted), ("$id", id)) > 0)
            throw new LibraryException("Another space already has that address. Choose another.", "conflict");
        return wanted;
    }

    private static LibraryException NoSuchSpace() => new("That space isn’t here any more.", "not_found");

    /// <summary>What an address answers when nobody can join there, whatever the reason.</summary>
    public static LibraryException NotJoinable() => new("There’s nothing to join at this address. Check it, or ask whoever gave it to you.", "not_found");
}
