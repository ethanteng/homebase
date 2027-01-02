using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Homebase.Core.Sharing;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>How the chat behaves, where a host or a test wants it to behave differently.</summary>
/// <param name="LargestAttachment">
/// The most one attachment may be. The same for everybody, at home or through the tunnel, so nobody's attachment works
/// at home and fails from outside, where Funnel is bandwidth-limited (docs/chat.md, Attachments).
/// </param>
public sealed record ChatOptions(long LargestAttachment = ChatOptions.DefaultLargestAttachment)
{
    public const long DefaultLargestAttachment = 100L * 1024 * 1024;
    public const long DefaultGuestBytesADay = 1024L * 1024 * 1024;

    /// <summary>How much a guest can attach in a day (docs/chat.md, Keeping it from being abused).</summary>
    public long GuestBytesADay { get; init; } = DefaultGuestBytesADay;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>How often each person's phones may be told of new messages, as for mail (docs/chat.md, Notifications).</summary>
    public TimeSpan PushGap { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How much room there is where attachments are kept: the host's share of its drive, where it has one.</summary>
    public Func<string, StorageReport?> Space { get; init; } = Storage.For;
}

/// <summary>
/// The household's chat (docs/chat.md): channels and direct messages for everybody on the host with Chat. Everything
/// starts from who's asking, which comes from their session, and every request about a conversation checks that they
/// may see it. One they may not answers <em>not found</em>, so its existence isn't confirmed.
/// </summary>
public sealed partial class ChatService(
    HostService host, UserStore users, ChatPeople chatPeople, ChatDeletions deletions, ChatOptions options, ChatGuests guests,
    ChatGifs gifs, ChatPush? push = null, Homebase.Core.Calls.CallService? calls = null)
{
    public const string Channel = "channel";
    public const string Direct = "direct";
    public const int LongestMessage = 8000;
    public const int MostAttachments = 10;
    public const int LongestName = 80;
    public const int LongestTopic = 250;
    /// <summary>The most people direct messages can be between, the one starting them included.</summary>
    public const int MostInDirect = 9;
    /// <summary>More changes than this since a cursor answer <c>many</c>, and the app reads everything again.</summary>
    public const int MostChanges = 500;
    /// <summary>How many changes are kept to answer from. Anything older answers <c>many</c>.</summary>
    private const int ChangesKept = 5000;
    public const int LargestPage = 100;

    private readonly object _lock = new();
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Where the chat is kept, under the host's folder, which has to have been chosen.</summary>
    public ChatStore Store() => new(host.RequireRoot());

    /// <summary>
    /// Finishes the next time anything in the chat changes, for anybody. Asked for before looking at what has changed
    /// already, so a change in between isn't missed. One for the whole host: a household's chat is small enough that
    /// everybody waiting looks again at whether it was theirs.
    /// </summary>
    public Task NextChange()
    {
        lock (_lock) return _next.Task;
    }

    private void Changed()
    {
        TaskCompletionSource done;
        lock (_lock)
        {
            done = _next;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        done.TrySetResult();
    }

    // ───────────────────────────── The list ─────────────────────────────

    /// <summary>
    /// The person's conversations, the open channels they could join, and the people they can see. Opening Chat puts
    /// an account in #general, and makes #general if nobody has opened Chat before.
    /// </summary>
    /// <param name="iphone">Whether the iPhone app is asking, which is given its own GIPHY key rather than the web's.</param>
    public ChatOverview Overview(ChatCaller caller, bool iphone = false)
    {
        var directory = Everybody();
        using var connection = Store().Open();
        // Joining #general is part of what this answer shows, so it comes before the cursor; anything else is read
        // after it, so a change made while this is read comes back from /changes.
        if (!caller.Guest) EnsureInEveryone(connection, caller);
        var cursor = Cursor(connection, null);

        var mine = Sql.Rows(connection, null, $"""
            SELECT {Columns}, p.read_to, p.closed, p.notify, p.pending,
                (SELECT COUNT(*) FROM messages m
                    WHERE m.conversation = c.id AND m.id > p.read_to AND m.author <> $me AND m.deleted_at IS NULL
                      AND (m.thread IS NULL OR m.shown = 1)),
                (SELECT COUNT(*) FROM mentions n JOIN messages m ON m.id = n.message
                    WHERE n.person = $me AND m.conversation = c.id AND m.id > p.read_to AND m.deleted_at IS NULL
                      AND (m.thread IS NULL OR m.shown = 1))
            FROM conversations c JOIN people p ON p.conversation = c.id AND p.person = $me
            ORDER BY c.last_message DESC, c.created_at DESC
            """, reader => (Row: ReadRow(reader), ReadTo: reader.GetInt64(12), Closed: reader.GetInt64(13) != 0,
                Notify: reader.Text(14), Pending: reader.GetInt64(15) != 0, Unread: reader.GetInt32(16), Mentions: reader.GetInt32(17)),
            ("$me", caller.Id));
        var people = PeopleOf(connection, mine.Select(row => row.Row.Id));
        var said = Previews(connection);
        var tags = TagsOf(connection, caller);

        // Every open channel they aren't in, for an account; for a guest, those a tag opens to them.
        var open = Sql.Rows(connection, null, $"""
            SELECT {Columns}
            FROM conversations c
            WHERE {(caller.Guest ? OpenToGuest : """
                c.kind = 'channel' AND c.private = 0 AND c.archived_at IS NULL
                AND NOT EXISTS (SELECT 1 FROM people p WHERE p.conversation = c.id AND p.person = $me)
                """)}
            ORDER BY c.name_key
            """, ReadRow, ("$me", caller.Id));
        var openPeople = PeopleOf(connection, open.Select(row => row.Id));
        var channels = open.Select(row => View(caller, row, joined: false, openPeople.GetValueOrDefault(row.Id) ?? [],
            readTo: 0, unread: 0, mentions: 0, closed: false, said.GetValueOrDefault(row.Id), tags.GetValueOrDefault(row.Id))).ToList();

        // Who they could write to where one of the two is a guest, and how they stand with each they have messages with.
        var writable = Writable(connection, null, caller.Id, directory);
        var states = mine.ToDictionary(row => row.Row.Id, row => StateOf(connection, null, caller.Id, row.Row, directory, writable), StringComparer.Ordinal);
        // Somebody who opened a message to them and wrote nothing isn't anything to show them, nor to take away what they
        // had opened themselves.
        mine.RemoveAll(row => states[row.Row.Id] is not null && row.Pending && !said.ContainsKey(row.Row.Id)
            && row.Row.CreatedBy != caller.Id);

        var conversations = mine.Select(row => View(caller, row.Row, joined: true, people.GetValueOrDefault(row.Row.Id) ?? [],
            row.ReadTo, row.Unread, row.Mentions, row.Closed, said.GetValueOrDefault(row.Row.Id),
            tags.GetValueOrDefault(row.Row.Id), Notifying(row.Row, row.Notify), states[row.Row.Id])).ToList();

        // Who they can see: everybody with Chat, for an account, and anybody in their conversations, who may have gone.
        // A guest sees only the people in their own channels, and in those a tag opens to them.
        var seen = new Dictionary<string, ChatPerson>(StringComparer.Ordinal);
        if (!caller.Guest)
            foreach (var person in directory.Values.Where(person => person.Active)) seen[person.Id] = person;
        foreach (var id in people.Values.Concat(caller.Guest ? openPeople.Values : []).SelectMany(ids => ids)
                     .Concat(writable).Concat(conversations.Where(one => one.State is not null).SelectMany(one => one.People)))
            if (!seen.ContainsKey(id)) seen[id] = Person(connection, directory, id);
        // Who last wrote may have left since. The list still names them, as their message does, and only for a
        // conversation this answer already includes.
        foreach (var last in conversations.Select(conversation => conversation.Last).Concat(channels.Select(conversation => conversation.Last)))
            if (last is { } preview && !seen.ContainsKey(preview.Author))
                seen[preview.Author] = Person(connection, directory, preview.Author);

        var canMessage = caller.Guest ? writable : writable.Concat(directory.Values
            .Where(person => person.Active && person.Id != caller.Id).Select(person => person.Id));
        return new ChatOverview(cursor, Person(connection, directory, caller.Id), conversations, channels,
            seen.Values.OrderBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            UnreadThreads(connection, caller.Id), gifs.For(iphone), calls?.On == true, SpacesOf(connection, caller), caller is { IsAdmin: true, Guest: false },
            canMessage.ToList(), BlockedBy(connection, caller.Id), UnreadThreads(connection, caller.Id, InDirect));
    }

    /// <summary>One conversation as the person sees it, for after they've made, joined or changed it.</summary>
    public ChatConversation Conversation(ChatCaller caller, string id)
    {
        using var connection = Store().Open();
        return Describe(connection, caller, id);
    }

    // ───────────────────────────── Making and changing conversations ─────────────────────────────

    /// <summary>A channel, which its maker is in, with whoever else they name who has Chat; and in a space, if they name one they're in.</summary>
    public ChatConversation CreateChannel(ChatCaller caller, string? name, string? topic, bool isPrivate, IReadOnlyList<string>? people,
        string? space = null)
    {
        RequireAccount(caller);
        var called = ChannelName(name);
        var about = Topic(topic);
        var directory = Everybody();
        var others = Others(caller, people, directory);
        var id = Ids.New();
        var now = Sql.Time(options.Clock.GetUtcNow());
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            EnsureEveryone(connection, transaction);
            RequireFreeName(connection, transaction, called, except: null);
            if (space is not null) RequireSpaceFor(connection, transaction, caller, space, isPrivate);
            Sql.Run(connection, transaction, """
                INSERT INTO conversations(id, kind, name, name_key, topic, private, created_by, created_at, space)
                VALUES ($id, 'channel', $name, $key, $topic, $private, $by, $at, $space)
                """, ("$space", space), ("$id", id), ("$name", called), ("$key", Key(called)), ("$topic", about),
                ("$private", isPrivate ? 1 : 0), ("$by", caller.Id), ("$at", now));
            foreach (var person in others.Prepend(caller.Id))
                AddPerson(connection, transaction, id, person, guest: false, readTo: 0, directory);
            if (!isPrivate) Change(connection, transaction, null, null, "channels");
            // A space's guests can look in on it from now on.
            if (space is not null) Change(connection, transaction, null, null, "spaces");
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Direct messages between the person and those they name, who have to have Chat. With the same people as ones
    /// already started, those are opened again rather than another made, as sharing the same files twice gives the same link.
    /// With a guest in them they're between two people, and start as a request (docs/chat.md, Direct messages with guests).
    /// </summary>
    public ChatConversation StartDirect(ChatCaller caller, IReadOnlyList<string>? people)
    {
        var directory = Everybody();
        var named = (people ?? []).Where(id => id != caller.Id).Distinct(StringComparer.Ordinal).ToList();
        if (named.Count > 0 && (caller.Guest || named.Any(id => !directory.ContainsKey(id))))
            return named.Count == 1
                ? StartWithGuest(caller, named[0])
                : throw new LibraryException("Messages with a guest are between two people.", "invalid");
        var others = Others(caller, people, directory);
        if (others.Count == 0) throw new LibraryException("Choose who to write to.", "invalid");
        if (others.Count + 1 > MostInDirect)
            throw new LibraryException($"Direct messages can be between up to {MostInDirect} people. Make a channel for more.", "invalid");
        var key = string.Join(',', others.Append(caller.Id).Order(StringComparer.Ordinal));
        using var connection = Store().Open();
        string id;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var existing = Sql.Rows(connection, transaction, "SELECT id FROM conversations WHERE direct_key = $key",
                reader => reader.GetString(0), ("$key", key)).FirstOrDefault();
            if (existing is not null)
            {
                id = existing;
                if (Sql.Run(connection, transaction, "UPDATE people SET closed = 0 WHERE conversation = $id AND person = $me AND closed = 1",
                        ("$id", id), ("$me", caller.Id)) > 0)
                    Change(connection, transaction, id, caller.Id, "opened");
            }
            else
            {
                id = Ids.New();
                Sql.Run(connection, transaction, """
                    INSERT INTO conversations(id, kind, direct_key, private, created_by, created_at)
                    VALUES ($id, 'direct', $key, 1, $by, $at)
                    """, ("$id", id), ("$key", key), ("$by", caller.Id), ("$at", Sql.Time(options.Clock.GetUtcNow())));
                foreach (var person in others.Prepend(caller.Id))
                    AddPerson(connection, transaction, id, person, guest: false, readTo: 0, directory);
            }
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// A channel's name, topic and tags, which anybody with an account in it may change, and whether it's archived, which
    /// only whoever made it or an administrator may change. An archived channel is read-only until it's brought back.
    /// </summary>
    public ChatConversation Change(ChatCaller caller, string id, string? name, string? topic, bool? archived,
        IReadOnlyList<string>? tags = null, IReadOnlyList<string>? expectedTags = null)
    {
        RequireAccount(caller);
        // Invitations live in the other database, so turning them off can't share this transaction. It happens only
        // once the archive is kept: doing it sooner would leave them off when a later part of the request fails and
        // the archive is rolled back. Bringing a channel back doesn't open them again: they may have travelled since,
        // and new ones are a click away.
        var turnInvitationsOff = false;
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to change it.", "forbidden");
            if (row.Kind != Channel)
                throw new LibraryException(archived is not null
                    ? "A direct message can’t be archived. Close it to remove it from your list."
                    : "Direct messages don’t have a name, a topic or tags.", "invalid");
            // What an open channel's tags or its space open to guests changes with them, and with whether it's archived.
            var opening = false;
            if (archived is { } archive && archive != row.Archived)
            {
                if (!CanArchive(caller, row))
                    throw new LibraryException(row.Everyone
                        ? "This channel is for everybody, so it can’t be archived."
                        : "Only the person who made this channel, or an admin, can archive it or bring it back.", "forbidden");
                Sql.Run(connection, transaction, "UPDATE conversations SET archived_at = $at WHERE id = $id",
                    ("$id", row.Id), ("$at", archive ? Sql.Time(options.Clock.GetUtcNow()) : null));
                if (archive) turnInvitationsOff = true;
                opening = OpensToGuests(connection, transaction, row);
                row = row with { ArchivedAt = archive ? options.Clock.GetUtcNow() : null };
            }
            if (name is not null || topic is not null || tags is not null)
            {
                if (row.Archived) throw Archived();
                if (name is not null)
                {
                    var called = ChannelName(name);
                    RequireFreeName(connection, transaction, called, except: row.Id);
                    Sql.Run(connection, transaction, "UPDATE conversations SET name = $name, name_key = $key WHERE id = $id",
                        ("$id", row.Id), ("$name", called), ("$key", Key(called)));
                }
                if (topic is not null)
                    Sql.Run(connection, transaction, "UPDATE conversations SET topic = $topic WHERE id = $id",
                        ("$id", row.Id), ("$topic", Topic(topic)));
                if (tags is not null) opening |= Retag(connection, transaction, caller, row, tags, expectedTags);
            }
            Change(connection, transaction, row.Id, null, "conversation");
            if (!row.Private) Change(connection, transaction, null, null, "channels");
            if (opening && !row.Private) Change(connection, transaction, null, null, "tags");
            transaction.Commit();
        }
        if (turnInvitationsOff) guests.TurnOffFor(id);
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Joining an open channel, which anybody with Chat may look in on first, and a guest too when a tag opens it to them.
    /// </summary>
    public ChatConversation Join(ChatCaller caller, string id)
    {
        var directory = Everybody();
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing == Standing.Visitor)
            {
                if (row.Archived) throw Archived();
                AddPerson(connection, transaction, row.Id, caller.Id, caller.Guest, row.LastMessage, directory);
            }
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Leaving a channel. An open one can be joined again; a private one needs somebody in it to add them. #general
    /// can't be left, and direct messages are closed instead.
    /// </summary>
    public void Leave(ChatCaller caller, string id)
    {
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member) throw new LibraryException("You aren’t in this channel.", "invalid");
            if (row.Everyone) throw new LibraryException("Everybody with Chat is in this channel, so you can’t leave it.", "invalid");
            if (row.Kind == Direct) throw new LibraryException("Direct messages can’t be left. Close them instead.", "invalid");
            RemovePerson(connection, transaction, row.Id, caller.Id);
            transaction.Commit();
        }
        if (caller.Guest) LetGo(connection, [caller.Id]);
        Changed();
    }

    /// <summary>Takes direct messages out of the person's list until somebody writes in them again.</summary>
    public void Close(ChatCaller caller, string id)
    {
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (row.Kind != Direct || standing != Standing.Member)
                throw new LibraryException("Only direct messages can be closed. Leave a channel instead.", "invalid");
            Sql.Run(connection, transaction, "UPDATE people SET closed = 1 WHERE conversation = $id AND person = $me",
                ("$id", row.Id), ("$me", caller.Id));
            Change(connection, transaction, row.Id, caller.Id, "closed");
            transaction.Commit();
        }
        Changed();
    }

    /// <summary>Adds people with Chat to a channel the person is in. Direct messages are started again with everybody instead.</summary>
    public ChatConversation AddPeople(ChatCaller caller, string id, IReadOnlyList<string>? people)
    {
        RequireAccount(caller);
        var directory = Everybody();
        var others = Others(caller, people, directory);
        if (others.Count == 0) throw new LibraryException("Choose who to add.", "invalid");
        using var connection = Store().Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to add people to it.", "forbidden");
            if (row.Kind == Direct)
                throw new LibraryException("You can’t add people to a direct message. Start a new one with everybody you want in it.", "invalid");
            if (row.Everyone) throw new LibraryException("Everybody with Chat is in this channel already.", "invalid");
            if (row.Archived) throw Archived();
            foreach (var person in others) AddPerson(connection, transaction, row.Id, person, guest: false, row.LastMessage, directory);
            transaction.Commit();
        }
        Changed();
        return Describe(connection, caller, id);
    }

    /// <summary>
    /// Takes somebody out of a channel the person is in. A guest can be taken out by anybody in it; an account only by
    /// themself, which is leaving, or by an administrator.
    /// </summary>
    public void RemovePerson(ChatCaller caller, string id, string person)
    {
        using var connection = Store().Open();
        bool guest;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member || caller.Guest)
                throw new LibraryException("Only people in this channel can remove others from it.", "forbidden");
            if (row.Kind == Direct) throw new LibraryException("You can’t remove people from a direct message.", "invalid");
            if (row.Everyone) throw new LibraryException("Everybody with Chat is in this channel, so nobody can be removed.", "invalid");
            guest = Sql.Rows(connection, transaction, "SELECT guest FROM people WHERE conversation = $id AND person = $person",
                reader => reader.GetInt64(0) != 0, ("$id", row.Id), ("$person", person)).Cast<bool?>().FirstOrDefault()
                ?? throw new LibraryException("They aren’t in this channel.", "not_found");
            if (!guest && person != caller.Id && !caller.IsAdmin)
                throw new LibraryException("Only an admin can remove somebody else with an account from a channel.", "forbidden");
            RemovePerson(connection, transaction, row.Id, person);
            // A tag mustn't let them straight back in: only asking them in again does.
            if (guest)
                Sql.Run(connection, transaction, "INSERT OR IGNORE INTO removed(conversation, person) VALUES ($id, $person)",
                    ("$id", row.Id), ("$person", person));
            transaction.Commit();
        }
        if (guest) LetGo(connection, [person]);
        Changed();
    }

    // ───────────────────────────── Messages ─────────────────────────────

    /// <summary>
    /// A page of messages, oldest first: the newest, or those before <paramref name="before"/>, or after
    /// <paramref name="after"/> to read on from where the app had got to.
    /// </summary>
    public ChatMessages Messages(ChatCaller caller, string id, long? before, long? after, int? limit)
    {
        var most = Math.Clamp(limit ?? 50, 1, LargestPage);
        var directory = Everybody();
        using var connection = Store().Open();
        var (row, standing) = Reach(connection, null, caller, id);
        var forward = after is not null;
        // What's in the conversation: replies only where they were sent to it too (docs/chat.md, Threads).
        var rows = Sql.Rows(connection, null, forward
                ? $"""
                    SELECT {MessageColumns} FROM messages m
                    WHERE m.conversation = $id AND (m.thread IS NULL OR m.shown = 1) AND m.id > $after ORDER BY m.id LIMIT $most
                    """
                : $"""
                    SELECT {MessageColumns} FROM messages m
                    WHERE m.conversation = $id AND (m.thread IS NULL OR m.shown = 1) AND ($before IS NULL OR m.id < $before)
                    ORDER BY m.id DESC LIMIT $most
                    """,
            ReadStored, ("$id", row.Id), ("$after", after), ("$before", before), ("$most", most + 1));
        var more = rows.Count > most;
        if (more) rows.RemoveAt(rows.Count - 1);
        if (!forward) rows.Reverse();
        var messages = Build(connection, caller.Id, rows);
        var readTo = standing == Standing.Member
            ? Sql.Number(connection, null, "SELECT read_to FROM people WHERE conversation = $id AND person = $me", ("$id", row.Id), ("$me", caller.Id))
            : 0;
        return new ChatMessages(messages, Named(connection, caller, [row.Id], messages, directory), more, readTo);
    }

    /// <summary>
    /// Sends a message: text, files uploaded for it by the person sending it, or both; or a GIF on its own. With
    /// <paramref name="thread"/>, it's a reply in the thread of that message, kept out of the conversation unless
    /// <paramref name="shown"/> sends it there too. Mentions of anybody who can see it count towards what they're told
    /// about.
    /// </summary>
    public ChatMessage Post(ChatCaller caller, string id, string? body, IReadOnlyList<string>? attachments, long? thread = null,
        bool shown = false, ChatGifInput? gif = null, bool call = false)
    {
        var text = Body(body);
        var files = (attachments ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (files.Count > MostAttachments)
            throw new LibraryException($"A message can have up to {MostAttachments} files. Send the rest in another message.", "invalid");
        string? kept = null;
        if (gif is not null)
        {
            if (!gifs.On) throw new LibraryException("GIFs are turned off here.", "forbidden");
            if (text.Length > 0 || files.Count > 0) throw new LibraryException("A GIF is sent on its own.", "invalid");
            kept = ChatGifs.Keep(ChatGifs.Check(gif));
        }
        else if (text.Length == 0 && files.Count == 0) throw new LibraryException("Write something to send.", "invalid");
        var directory = Everybody();
        var store = Store();
        using var connection = store.Open();
        var now = options.Clock.GetUtcNow();
        var moved = new List<string>();
        long messageId;
        List<string> told;
        try
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing != Standing.Member) throw new LibraryException("Join the channel to write in it.", "forbidden");
            if (row.Archived) throw Archived();
            var state = StateOf(connection, transaction, caller.Id, row, directory);
            RequireWritable(state);
            if (state is DirectNew) Ask(connection, transaction, caller.Id, row.Id);
            // Answering is accepting, from an app that doesn't ask as much as from one that does.
            else if (state is DirectRequest)
            {
                Sql.Run(connection, transaction, "UPDATE people SET pending = 0 WHERE conversation = $id AND person = $me",
                    ("$id", row.Id), ("$me", caller.Id));
                Change(connection, transaction, row.Id, null, "conversation");
            }
            if (caller.Guest && Sql.Number(connection, transaction, "SELECT COUNT(*) FROM messages WHERE author = $me AND created_at > $since",
                    ("$me", caller.Id), ("$since", Sql.Time(now.AddMinutes(-1)))) >= GuestMessagesAMinute)
                throw new LibraryException("That’s a lot of messages at once. Wait a minute, then send this again.", "too_many_attempts");
            long? parent = null;
            if (thread is { } asked)
            {
                var answering = Sql.Rows(connection, transaction, "SELECT conversation, thread, deleted_at FROM messages WHERE id = $id",
                        reader => (Conversation: reader.GetString(0), Thread: reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1),
                            Deleted: !reader.IsDBNull(2)), ("$id", asked))
                    .Cast<(string Conversation, long? Thread, bool Deleted)?>().FirstOrDefault();
                // Threads don't nest: a reply to a reply goes in the same thread. A deleted message keeps the thread it
                // had, but can't start one.
                if (answering is not { } found || found.Conversation != row.Id
                    || (found.Thread is null && found.Deleted
                        && Sql.Number(connection, transaction, "SELECT COUNT(*) FROM messages WHERE thread = $id", ("$id", asked)) == 0))
                    throw new LibraryException("That message isn’t here any more.", "not_found");
                parent = found.Thread ?? asked;
            }
            var visible = parent is null || shown;
            var uploads = files.Select(file => Sql.Rows(connection, transaction,
                    "SELECT name, size FROM uploads WHERE id = $id AND person = $me",
                    reader => (Id: file, Name: reader.GetString(0), Size: reader.GetInt64(1)), ("$id", file), ("$me", caller.Id))
                .Cast<(string Id, string Name, long Size)?>().FirstOrDefault()
                ?? throw new LibraryException("One of the attachments is no longer available. Attach it again.", "not_found")).ToList();

            Sql.Run(connection, transaction, """
                INSERT INTO messages(conversation, author, body, created_at, thread, shown, gif, call)
                VALUES ($id, $me, $body, $at, $thread, $shown, $gif, $call)
                """, ("$id", row.Id), ("$me", caller.Id), ("$body", text), ("$at", Sql.Time(now)), ("$thread", parent),
                ("$shown", parent is not null && shown ? 1 : 0), ("$gif", kept), ("$call", call ? 1 : 0));
            messageId = Sql.Number(connection, transaction, "SELECT last_insert_rowid()");
            var position = 0;
            foreach (var upload in uploads)
            {
                File.Move(store.UploadOf(upload.Id), store.FileOf(upload.Id));
                moved.Add(upload.Id);
                Sql.Run(connection, transaction, "INSERT INTO attachments(id, message, position, name, size) VALUES ($id, $message, $position, $name, $size)",
                    ("$id", upload.Id), ("$message", messageId), ("$position", position++), ("$name", upload.Name), ("$size", upload.Size));
                Sql.Run(connection, transaction, "DELETE FROM uploads WHERE id = $id", ("$id", upload.Id));
            }
            Mention(connection, transaction, row, messageId, text, directory);
            Remember(connection, transaction, caller.Id, directory, caller.Guest);
            // A reply kept to its thread doesn't move the conversation on: it isn't the newest there, nor anything to read.
            if (visible)
            {
                Sql.Run(connection, transaction, "UPDATE conversations SET last_message = $message WHERE id = $id",
                    ("$id", row.Id), ("$message", messageId));
                // What somebody wrote, they've seen.
                Sql.Run(connection, transaction, "UPDATE people SET read_to = $message WHERE conversation = $id AND person = $me",
                    ("$id", row.Id), ("$me", caller.Id), ("$message", messageId));
                // Direct messages somebody closed come back into their list, but not a request they turned down.
                foreach (var person in Sql.Rows(connection, transaction, "SELECT person FROM people WHERE conversation = $id AND closed = 1 AND pending = 0",
                             reader => reader.GetString(0), ("$id", row.Id)))
                    Change(connection, transaction, row.Id, person, "opened");
                Sql.Run(connection, transaction, "UPDATE people SET closed = 0 WHERE conversation = $id AND pending = 0", ("$id", row.Id));
            }
            Change(connection, transaction, row.Id, null, "message");
            if (parent is { } replied)
            {
                FollowReply(connection, transaction, row, replied, caller.Id, messageId);
                ThreadChanged(connection, transaction, row, replied);
                told = ToTellOfReply(connection, transaction, row, caller.Id, messageId, replied, shown, directory);
            }
            else told = ToTell(connection, transaction, row, caller.Id, messageId, directory);
            transaction.Commit();
            moved.Clear();
        }
        finally
        {
            // Not sent after all: the files go back to waiting, to be attached again or cleared away.
            foreach (var file in moved)
                try { File.Move(store.FileOf(file), store.UploadOf(file)); }
                catch (IOException) { }
        }
        Changed();
        foreach (var person in told) push?.Arrived(person);
        return Message(connection, caller.Id, messageId);
    }

    /// <summary>Changes the text of one of the person's own messages. What it said before isn't kept.</summary>
    public ChatMessage Edit(ChatCaller caller, long messageId, string? body)
    {
        var text = Body(body);
        var directory = Everybody();
        using var connection = Store().Open();
        List<string> told;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var row = Own(connection, transaction, caller, messageId);
            var state = StateOf(connection, transaction, caller.Id, row, directory);
            RequireReachable(state);
            var (thread, isGif, isCall) = Sql.Rows(connection, transaction, "SELECT thread, gif IS NOT NULL, call FROM messages WHERE id = $message",
                reader => (reader.IsDBNull(0) ? (long?)null : reader.GetInt64(0), reader.GetInt64(1) != 0, reader.GetInt64(2) != 0), ("$message", messageId)).Single();
            if (isCall) throw new LibraryException("That a call started can’t be changed. You can delete it.", "invalid");
            if (isGif) throw new LibraryException("A GIF can’t be changed. Delete it and send another.", "invalid");
            if (text.Length == 0
                && Sql.Number(connection, transaction, "SELECT COUNT(*) FROM attachments WHERE message = $message", ("$message", messageId)) == 0)
                throw new LibraryException("A message can’t be empty. Delete it instead.", "invalid");
            Sql.Run(connection, transaction, "UPDATE messages SET body = $body, edited_at = $at WHERE id = $message",
                ("$message", messageId), ("$body", text), ("$at", Sql.Time(options.Clock.GetUtcNow())));
            var before = Mentioned(connection, transaction, messageId);
            Sql.Run(connection, transaction, "DELETE FROM mentions WHERE message = $message", ("$message", messageId));
            Mention(connection, transaction, row, messageId, text, directory);
            // Whoever a request is to was told of it once, when it came.
            told = state is DirectWaiting ? [] : ToTellOfEdit(connection, transaction, row, caller.Id, messageId, before, directory);
            Change(connection, transaction, row.Id, null, "message");
            if (thread is { } parent)
            {
                // Whoever the edit mentions follows the thread now, as if they'd been mentioned when it came.
                FollowMentioned(connection, transaction, parent, messageId);
                ThreadChanged(connection, transaction, row, parent);
            }
            transaction.Commit();
        }
        Changed();
        foreach (var person in told) push?.Arrived(person);
        return Message(connection, caller.Id, messageId);
    }

    /// <summary>
    /// Deletes one of the person's own messages: its text and its attachments are gone from the host at once, and its
    /// place says it was deleted.
    /// </summary>
    public void Delete(ChatCaller caller, long messageId)
    {
        var store = Store();
        using var connection = store.Open();
        List<string> files;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var row = Own(connection, transaction, caller, messageId);
            files = Sql.Rows(connection, transaction, "SELECT id FROM attachments WHERE message = $message",
                reader => reader.GetString(0), ("$message", messageId));
            Sql.Run(connection, transaction, "DELETE FROM attachments WHERE message = $message", ("$message", messageId));
            Sql.Run(connection, transaction, "DELETE FROM mentions WHERE message = $message", ("$message", messageId));
            Sql.Run(connection, transaction, "DELETE FROM reactions WHERE message = $message", ("$message", messageId));
            Sql.Run(connection, transaction, "UPDATE messages SET body = '', gif = NULL, deleted_at = $at WHERE id = $message",
                ("$message", messageId), ("$at", Sql.Time(options.Clock.GetUtcNow())));
            Change(connection, transaction, row.Id, null, "message");
            // A reply's thread, and a message's own thread once it has one, show it gone to whoever follows them.
            var thread = Sql.Number(connection, transaction, "SELECT COALESCE(thread, id) FROM messages WHERE id = $message",
                ("$message", messageId));
            ThreadChanged(connection, transaction, row, thread);
            transaction.Commit();
        }
        DeleteFiles(store, files);
        Changed();
    }

    /// <summary>How far the person has read in a conversation they're in. It only ever moves on.</summary>
    public void Read(ChatCaller caller, string id, long to)
    {
        using var connection = Store().Open();
        var notify = false;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            // #general puts an account in on the way in. That has to be kept even when the place they
            // had read to doesn't move: leaving here used to roll the transaction back, and with it
            // the membership, while the answer still said the conversation was read.
            var before = Cursor(connection, transaction);
            var (row, standing) = Reach(connection, transaction, caller, id);
            if (standing == Standing.Member)
            {
                var upTo = Math.Min(to, row.LastMessage);
                if (Sql.Run(connection, transaction, "UPDATE people SET read_to = $to WHERE conversation = $id AND person = $me AND read_to < $to",
                        ("$id", row.Id), ("$me", caller.Id), ("$to", upTo)) > 0)
                    Change(connection, transaction, row.Id, caller.Id, "read");
            }
            notify = Cursor(connection, transaction) != before;
            transaction.Commit();
        }
        if (notify) Changed();
    }

    // ───────────────────────────── Attachments ─────────────────────────────

    /// <summary>
    /// A file to attach, kept until a message is sent with it or for a day. As big as <see cref="ChatOptions.LargestAttachment"/>,
    /// and never so big the drive is run down to nothing.
    /// </summary>
    public async Task<ChatUpload> UploadAsync(ChatCaller caller, Stream content, string? name, CancellationToken cancellationToken)
    {
        var store = Store();
        // Somebody still waiting to be let into a space is a guest already, and has nowhere to send anything to.
        if (caller.Guest && !IsAnywhere(store, caller.Id)) throw new LibraryException("You aren’t in a channel yet.", "forbidden");
        ForgetUploads(store);
        var id = Ids.New();
        var path = store.UploadOf(id);
        var called = FileName(name);
        long size = 0;
        // What this upload has taken of a guest's allowance for the day, as it arrives, so their uploads at once share one.
        long taken = 0;
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                var free = options.Space(store.Root)?.FreeBytes;
                var room = Storage.Room(free);
                var keep = free - room;
                long sinceAsked = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    size += read;
                    sinceAsked += read;
                    if (size > options.LargestAttachment)
                        throw new LibraryException(
                            $"That file is bigger than {Storage.Describe(options.LargestAttachment)}, the largest attachment allowed.", "too_large");
                    if (caller.Guest && size > taken)
                    {
                        var more = HoldGuestBytes(store, caller.Id, size - taken);
                        if (more == 0)
                            throw new LibraryException(
                                $"A guest can attach up to {Storage.Describe(options.GuestBytesADay)} a day. Try again tomorrow, or send a link to it instead.",
                                "too_large");
                        taken += more;
                    }
                    var full = room is { } left && size > left;
                    if (sinceAsked >= 1024 * 1024)
                    {
                        sinceAsked = 0;
                        var now = options.Space(store.Root)?.FreeBytes;
                        full |= keep is { } held && now - read < held;
                    }
                    if (full)
                        throw new LibraryException($"There isn’t room on your Uncloud drive for “{called}”.", "unavailable");
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }
            using var connection = store.Open();
            Sql.Run(connection, null, "INSERT INTO uploads(id, person, name, size, created_at) VALUES ($id, $me, $name, $size, $at)",
                ("$id", id), ("$me", caller.Id), ("$name", called), ("$size", size), ("$at", Sql.Time(options.Clock.GetUtcNow())));
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        finally
        {
            // Let go only once it's counted among the uploads, or isn't there at all, so it's never counted as neither.
            LetGoGuestBytes(caller.Id, taken);
        }
        return new ChatUpload(id, called, size, ShownAs(called));
    }

    /// <summary>
    /// An attachment the person can see, by its id: where its file is, its name, and how it's shown, or null when it's
    /// only downloaded. One in a message that's been deleted, or in a conversation they can't see, isn't there.
    /// </summary>
    public (string Path, string Name, string? Kind) Attachment(ChatCaller caller, string attachmentId)
    {
        if (!Ids.IsId(attachmentId)) throw Gone();
        var store = Store();
        using var connection = store.Open();
        var found = Sql.Rows(connection, null, """
            SELECT m.conversation, a.name FROM attachments a JOIN messages m ON m.id = a.message
            WHERE a.id = $id AND m.deleted_at IS NULL
            """, reader => (Conversation: reader.GetString(0), Name: reader.GetString(1)), ("$id", attachmentId))
            .Cast<(string Conversation, string Name)?>().FirstOrDefault() ?? throw Gone();
        try { Reach(connection, null, caller, found.Conversation); }
        catch (LibraryException error) when (error.Code == "not_found") { throw Gone(); }
        var path = store.FileOf(attachmentId);
        if (!File.Exists(path)) throw Gone();
        return (path, found.Name, ShownAs(found.Name));

        static LibraryException Gone() => new("That attachment isn’t here any more.", "not_found");
    }

    // ───────────────────────────── Staying current ─────────────────────────────

    /// <summary>The newest change's number, or 0 before anything has happened.</summary>
    public long Cursor()
    {
        using var connection = Store().Open();
        return Cursor(connection, null);
    }

    /// <summary>
    /// What changed for the person since <paramref name="since"/>: the conversations whose messages changed, and
    /// whether the list needs reading again. Messages count in a conversation they're in, and in an open channel they
    /// can look in on without having joined. A cursor ahead of the chat's is from a database since put back from a
    /// backup, and answers <c>reset</c>.
    /// </summary>
    public ChatChanges Changes(ChatCaller caller, long? since)
    {
        using var connection = Store().Open();
        var cursor = Cursor(connection, null);
        if (since is not { } after) return new ChatChanges(cursor, [], false, false, false);
        if (after > cursor) return new ChatChanges(cursor, [], false, false, true);
        if (after == cursor) return new ChatChanges(cursor, [], false, false, false);
        var oldest = Sql.Number(connection, null, "SELECT COALESCE(MIN(number), 0) FROM changes");
        var rows = Sql.Rows(connection, null,
            "SELECT conversation, person, kind FROM changes WHERE number > $after AND number <= $cursor ORDER BY number LIMIT $most",
            reader => (Conversation: reader.Text(0), Person: reader.Text(1), Kind: reader.GetString(2)),
            ("$after", after), ("$cursor", cursor), ("$most", MostChanges + 1));
        if (rows.Count > MostChanges || after < oldest - 1) return new ChatChanges(cursor, [], false, true, false);

        var watching = Sql.Rows(connection, null, "SELECT conversation FROM people WHERE person = $me", reader => reader.GetString(0),
            ("$me", caller.Id)).ToHashSet(StringComparer.Ordinal);
        // An open channel can be read without joining it. Its messages, and a change to who's in it or what it's
        // called, are that person's too, or looking in would stay as it was when they opened it. For a guest, that's
        // the ones a tag opens to them.
        foreach (var id in Sql.Rows(connection, null,
                     $"SELECT c.id FROM conversations c WHERE {(caller.Guest ? OpenToGuest : "c.kind = 'channel' AND c.private = 0")}",
                     reader => reader.GetString(0), ("$me", caller.Id)))
            watching.Add(id);
        var conversations = new HashSet<string>(StringComparer.Ordinal);
        var list = false;
        var threads = false;
        foreach (var row in rows)
        {
            if (row.Person is { } person)
            {
                if (person != caller.Id) continue;
                if (row.Kind == "thread") threads = true;
                else list = true;
            }
            else if (row.Kind == "channels")
            {
                if (!caller.Guest) list = true;
            }
            else if (row.Kind == "spaces")
            {
                // Moving a channel also changes which thread list contains its followed threads.
                list = true;
                threads = true;
            }
            // Somebody's name, or whether they can be written to, or what an open channel's tags or its space open
            // changed: everybody's list, guests' too, is read again.
            else if (row.Conversation is null) list = true;
            else if (row.Conversation is { } conversation && watching.Contains(conversation))
            {
                if (row.Kind == "message") conversations.Add(conversation);
                else list = true;
            }
        }
        return new ChatChanges(cursor, conversations.ToList(), list, false, false, threads);
    }

    // ───────────────────────────── For administrators, and for accounts going ─────────────────────────────

    /// <summary>Every channel, and how much the chat holds, for Settings. Never what anybody wrote.</summary>
    public ChatHostSummary Summary()
    {
        using var connection = Store().Open();
        var channels = Sql.Rows(connection, null, """
            SELECT c.id, c.name, c.private, c.everyone, c.archived_at, c.created_at,
                (SELECT COUNT(*) FROM people p WHERE p.conversation = c.id),
                (SELECT COUNT(*) FROM messages m WHERE m.conversation = c.id AND m.deleted_at IS NULL),
                (SELECT COALESCE(SUM(a.size), 0) FROM attachments a JOIN messages m ON m.id = a.message WHERE m.conversation = c.id),
                (SELECT created_at FROM messages m WHERE m.id = c.last_message)
            FROM conversations c WHERE c.kind = 'channel' ORDER BY c.name_key
            """, reader => new ChatChannelSummary(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0,
                reader.GetInt64(3) != 0, !reader.IsDBNull(4), reader.GetInt32(6), reader.GetInt32(7), reader.GetInt64(8),
                reader.Time(5)!.Value, reader.Time(9)));
        var bytes = Sql.Number(connection, null, "SELECT COALESCE(SUM(size), 0) FROM attachments");
        var direct = (int)Sql.Number(connection, null, "SELECT COUNT(*) FROM conversations WHERE kind = 'direct'");
        return new ChatHostSummary(channels, bytes, direct);
    }

    /// <summary>
    /// Deletes a channel from its details in Chat, which only an administrator may, and only one they can see: a private
    /// channel they aren't in is as missing here as everywhere else in Chat.
    /// </summary>
    public void DeleteChannel(ChatCaller caller, string id)
    {
        RequireAccount(caller);
        DeleteChannel(id, (connection, transaction) =>
        {
            var (row, _) = Reach(connection, transaction, caller, id);
            if (row.Kind != Channel)
                throw new LibraryException("A direct message can’t be deleted. Close it to remove it from your list.", "invalid");
            if (!row.Everyone && !CanDelete(caller, row))
                throw new LibraryException("Only an admin can delete a channel.", "forbidden");
        });
    }

    /// <summary>Deletes a channel, its messages and its attachments, as an administrator may. #general is everybody's and stays.</summary>
    public void DeleteChannel(string id) => DeleteChannel(id, (_, _) => { });

    private void DeleteChannel(string id, Action<SqliteConnection, SqliteTransaction> allow)
    {
        if (!Ids.IsId(id)) throw Missing();
        var store = Store();
        using var connection = store.Open();
        List<string> files;
        List<string> gone;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            allow(connection, transaction);
            var row = Find(connection, transaction, id) ?? throw Missing();
            if (row.Kind != Channel) throw Missing();
            if (row.Everyone) throw new LibraryException("This channel is for everybody, so it can’t be deleted. Rename it instead.", "invalid");
            files = Sql.Rows(connection, transaction,
                "SELECT a.id FROM attachments a JOIN messages m ON m.id = a.message WHERE m.conversation = $id",
                reader => reader.GetString(0), ("$id", id));
            foreach (var person in Sql.Rows(connection, transaction, "SELECT person FROM people WHERE conversation = $id",
                         reader => reader.GetString(0), ("$id", id)))
                Change(connection, transaction, id, person, "left");
            // Its threads go with it, so whoever follows one reads the threads they follow again.
            foreach (var person in Sql.Rows(connection, transaction, """
                         SELECT DISTINCT f.person FROM followers f JOIN messages m ON m.id = f.message
                         WHERE m.conversation = $id AND f.following = 1
                         """, reader => reader.GetString(0), ("$id", id)))
                Change(connection, transaction, id, person, "thread");
            gone = Sql.Rows(connection, transaction, "SELECT person FROM people WHERE conversation = $id AND guest = 1",
                reader => reader.GetString(0), ("$id", id));
            var opening = OpensToGuests(connection, transaction, row);
            Sql.Run(connection, transaction, "DELETE FROM conversations WHERE id = $id", ("$id", id));
            if (!row.Private) Change(connection, transaction, null, null, "channels");
            if (opening && !row.Private) Change(connection, transaction, null, null, "tags");
            transaction.Commit();
        }
        guests.TurnOffFor(id);
        LetGo(connection, gone);
        DeleteFiles(store, files);
        Changed();
    }

    /// <summary>
    /// Follows an account that's being deleted: out of every conversation, and anything they were about to attach thrown
    /// away. What they wrote stays, under the name they had (docs/chat.md, What changes elsewhere).
    /// </summary>
    public void Forget(string userId, string name)
    {
        if (host.RootPath is not { } root) return;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return;
        using var connection = store.Open();
        List<string> uploads;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            Sql.Run(connection, transaction, """
                INSERT INTO persons(id, name, guest, gone) VALUES ($id, $name, 0, 1)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, gone = 1
                """, ("$id", userId), ("$name", name));
            foreach (var conversation in Sql.Rows(connection, transaction, "SELECT conversation FROM people WHERE person = $id",
                         reader => reader.GetString(0), ("$id", userId)))
                RemovePerson(connection, transaction, conversation, userId);
            uploads = Sql.Rows(connection, transaction, "SELECT id FROM uploads WHERE person = $id", reader => reader.GetString(0), ("$id", userId));
            Sql.Run(connection, transaction, "DELETE FROM uploads WHERE person = $id", ("$id", userId));
            Sql.Run(connection, transaction, "DELETE FROM followers WHERE person = $id", ("$id", userId));
            ForgetBlocks(connection, transaction, userId);
            Change(connection, transaction, null, null, "people");
            transaction.Commit();
        }
        foreach (var upload in uploads)
            try { File.Delete(store.UploadOf(upload)); }
            catch (IOException) { }
        Changed();
    }

    /// <summary>
    /// Somebody's name, or whether they can be written to, changed outside the chat: their account was renamed, turned
    /// off or on, added, or had Chat turned off or on. Everybody's list is read again. Nothing to do for a host whose
    /// chat nobody has opened yet.
    /// </summary>
    public void PeopleChanged() => Everybody("people");

    /// <summary>
    /// Something about Chat for the whole host changed in Settings, such as whether GIFs are on or their rating:
    /// everybody's apps, guests' included, read the list again, which carries it.
    /// </summary>
    public void SettingsChanged() => Everybody("settings");

    private void Everybody(string kind)
    {
        if (host.RootPath is not { } root) return;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return;
        using (var connection = store.Open()) Change(connection, null, null, null, kind);
        Changed();
    }

    /// <summary>
    /// Puts right, as the host starts and before it answers anybody, what following the other database couldn't: people
    /// whose accounts are gone (a restore of one database and not the other, or a delete that stopped partway),
    /// attachments' files whose messages are gone (deleted while a backup held them, and the host stopped before it let
    /// go), and uploads nobody sent. Nothing to do for a host whose chat nobody has opened yet, or that has no accounts
    /// to go by.
    /// </summary>
    public void Tidy()
    {
        if (host.RootPath is not { } root) return;
        var store = new ChatStore(root);
        if (!File.Exists(Path.Combine(store.Root, ChatStore.DatabaseName))) return;
        var accounts = users.List().Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        var uploads = new List<string>();
        HashSet<string> attached;
        using (var connection = store.Open())
        {
            if (accounts.Count > 0)
            {
                using var transaction = connection.BeginTransaction(deferred: false);
                var gone = Sql.Rows(connection, transaction, "SELECT DISTINCT person FROM people WHERE guest = 0",
                    reader => reader.GetString(0)).Where(person => !accounts.Contains(person)).ToList();
                foreach (var person in gone)
                {
                    foreach (var conversation in Sql.Rows(connection, transaction, "SELECT conversation FROM people WHERE person = $id",
                                 reader => reader.GetString(0), ("$id", person)))
                        RemovePerson(connection, transaction, conversation, person);
                    Sql.Run(connection, transaction, "UPDATE persons SET gone = 1 WHERE id = $id", ("$id", person));
                    uploads.AddRange(Sql.Rows(connection, transaction, "SELECT id FROM uploads WHERE person = $id",
                        reader => reader.GetString(0), ("$id", person)));
                    Sql.Run(connection, transaction, "DELETE FROM uploads WHERE person = $id", ("$id", person));
                    Sql.Run(connection, transaction, "DELETE FROM followers WHERE person = $id", ("$id", person));
                    ForgetBlocks(connection, transaction, person);
                }
                if (gone.Count > 0) Change(connection, transaction, null, null, "people");
                transaction.Commit();
            }
            // Guests gone from the control database: removed while the chat couldn't follow, or put back from a backup.
            var known = guests.List().Select(guest => guest.Id).ToHashSet(StringComparer.Ordinal);
            using (var transaction = connection.BeginTransaction(deferred: false))
            {
                var strangers = Sql.Rows(connection, transaction, "SELECT DISTINCT person FROM people WHERE guest = 1",
                    reader => reader.GetString(0)).Where(person => !known.Contains(person)).ToList();
                foreach (var person in strangers)
                {
                    foreach (var conversation in Sql.Rows(connection, transaction, "SELECT conversation FROM people WHERE person = $id",
                                 reader => reader.GetString(0), ("$id", person)))
                        RemovePerson(connection, transaction, conversation, person);
                    Sql.Run(connection, transaction, "UPDATE persons SET gone = 1 WHERE id = $id", ("$id", person));
                    ForgetBlocks(connection, transaction, person);
                }
                foreach (var person in Sql.Rows(connection, transaction, "SELECT DISTINCT person FROM requests", reader => reader.GetString(0))
                             .Where(person => !known.Contains(person)).ToList())
                    Sql.Run(connection, transaction, "DELETE FROM requests WHERE person = $id", ("$id", person));
                if (strangers.Count > 0) Change(connection, transaction, null, null, "people");
                transaction.Commit();
            }
            attached = Sql.Rows(connection, null, "SELECT id FROM attachments", reader => reader.GetString(0))
                .ToHashSet(StringComparer.Ordinal);
        }
        var leftover = System.IO.Directory.EnumerateFiles(store.Files())
            .Where(path => !attached.Contains(Path.GetFileName(path)))
            .Concat(uploads.Select(store.UploadOf));
        foreach (var path in leftover)
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        ForgetUploads(store);
    }

    // ───────────────────────────── Who can see what ─────────────────────────────

    private enum Standing { Member, Visitor }

    private sealed record Row(
        string Id, string Kind, string? Name, string? Topic, bool Private, bool Everyone, string? CreatedBy,
        DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt, long LastMessage, string? Space, string? DirectKey)
    {
        public bool Archived => ArchivedAt is not null;
    }

    private const string Columns =
        "c.id, c.kind, c.name, c.topic, c.private, c.everyone, c.created_by, c.created_at, c.archived_at, c.last_message, c.space, c.direct_key";

    private static Row ReadRow(SqliteDataReader reader) => new(reader.GetString(0), reader.GetString(1), reader.Text(2),
        reader.Text(3), reader.GetInt64(4) != 0, reader.GetInt64(5) != 0, reader.Text(6), reader.Time(7)!.Value, reader.Time(8),
        reader.GetInt64(9), reader.Text(10), reader.Text(11));

    private static Row? Find(SqliteConnection connection, SqliteTransaction? transaction, string id) =>
        Sql.Rows(connection, transaction, $"SELECT {Columns} FROM conversations c WHERE c.id = $id", ReadRow, ("$id", id)).FirstOrDefault();

    /// <summary>
    /// Whether the person may see this conversation, and how: in it, or looking in at an open channel, which anybody
    /// with Chat may, and a guest when it shares a tag, or a space, with a channel of theirs. #general has every account with Chat in
    /// it, so one that isn't yet is put in it.
    /// Anything else is <em>not found</em>, as if it weren't there.
    /// </summary>
    private (Row Row, Standing Standing) Reach(SqliteConnection connection, SqliteTransaction? transaction, ChatCaller caller, string id)
    {
        if (!Ids.IsId(id)) throw Missing();
        var row = Find(connection, transaction, id) ?? throw Missing();
        if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $me",
                ("$id", id), ("$me", caller.Id)) > 0)
            return (row, Standing.Member);
        if (caller.Guest) return IsOpenToGuest(connection, transaction, caller.Id, row.Id) ? (row, Standing.Visitor) : throw Missing();
        if (row.Everyone)
        {
            if (!AddPerson(connection, transaction, row.Id, caller.Id, guest: false, row.LastMessage, Everybody())) throw Missing();
            // Inside a transaction, whoever called says so once it's committed.
            if (transaction is null) Changed();
            return (row, Standing.Member);
        }
        if (row.Kind == Channel && !row.Private) return (row, Standing.Visitor);
        throw Missing();
    }

    private static LibraryException Missing() => new("That conversation isn’t here, or you aren’t in it.", "not_found");

    private static LibraryException Archived() =>
        new("This channel is archived, so nothing in it can change. Bring it back first.", "invalid");

    private static void RequireAccount(ChatCaller caller)
    {
        if (caller.Guest) throw new LibraryException("Guests can’t do that here.", "forbidden");
    }

    private static bool CanArchive(ChatCaller caller, Row row) =>
        row.Kind == Channel && !row.Everyone && !caller.Guest && (row.CreatedBy == caller.Id || caller.IsAdmin);

    /// <summary>Deleting can't be undone and takes what everybody wrote, so it's an administrator's, not its maker's.</summary>
    private static bool CanDelete(ChatCaller caller, Row row) =>
        row.Kind == Channel && !row.Everyone && !caller.Guest && caller.IsAdmin;

    /// <summary>A message the person wrote, in a conversation they're still in and that isn't archived.</summary>
    private Row Own(SqliteConnection connection, SqliteTransaction transaction, ChatCaller caller, long messageId)
    {
        var message = Sql.Rows(connection, transaction, "SELECT conversation, author, deleted_at FROM messages WHERE id = $id",
                reader => (Conversation: reader.GetString(0), Author: reader.GetString(1), Deleted: !reader.IsDBNull(2)), ("$id", messageId))
            .Cast<(string Conversation, string Author, bool Deleted)?>().FirstOrDefault();
        if (message is not { } found || found.Deleted) throw new LibraryException("That message isn’t here any more.", "not_found");
        var (row, standing) = Reach(connection, transaction, caller, found.Conversation);
        if (found.Author != caller.Id) throw new LibraryException("You can only change your own messages.", "forbidden");
        if (standing != Standing.Member) throw new LibraryException("Join the channel to change your messages in it.", "forbidden");
        if (row.Archived) throw Archived();
        return row;
    }

    // ───────────────────────────── People ─────────────────────────────

    /// <summary>Everybody with an account, as the chat shows them: active if they're still here and have Chat.</summary>
    private Dictionary<string, ChatPerson> Everybody()
    {
        var off = chatPeople.Off();
        return users.List().ToDictionary(account => account.Id,
            account => new ChatPerson(account.Id, account.DisplayName, false, account.IsActive && !off.Contains(account.Id)),
            StringComparer.Ordinal);
    }

    /// <summary>Somebody by id: their account as it is now, or the name they last had here once it's gone.</summary>
    private static ChatPerson Person(SqliteConnection connection, Dictionary<string, ChatPerson> directory, string id)
    {
        if (directory.TryGetValue(id, out var person)) return person;
        // A guest's name is the one they joined with, kept here; they can be written to until they've gone.
        return Sql.Rows(connection, null, "SELECT name, guest, gone FROM persons WHERE id = $id",
                   reader => new ChatPerson(id, reader.GetString(0), reader.GetInt64(1) != 0,
                       reader.GetInt64(1) != 0 && reader.GetInt64(2) == 0), ("$id", id)).FirstOrDefault()
               ?? new ChatPerson(id, "Somebody who’s gone", false, false);
    }

    /// <summary>The people the person names, without themself or anybody twice: each has to have Chat, and be here.</summary>
    private static List<string> Others(ChatCaller caller, IReadOnlyList<string>? people, Dictionary<string, ChatPerson> directory)
    {
        var others = new List<string>();
        foreach (var id in (people ?? []).Distinct(StringComparer.Ordinal))
        {
            if (id == caller.Id) continue;
            if (!directory.TryGetValue(id, out var person) || !person.Active)
                throw new LibraryException("Somebody you chose doesn’t have Chat.", "not_found");
            others.Add(id);
        }
        return others;
    }

    /// <summary>Who's in each of these conversations, in the order they joined.</summary>
    private static Dictionary<string, List<string>> PeopleOf(SqliteConnection connection, IEnumerable<string> conversations)
    {
        var wanted = conversations.ToHashSet(StringComparer.Ordinal);
        var people = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (wanted.Count == 0) return people;
        foreach (var (conversation, person) in Sql.Rows(connection, null,
                     "SELECT conversation, person FROM people ORDER BY joined_at, person",
                     reader => (reader.GetString(0), reader.GetString(1))))
        {
            if (!wanted.Contains(conversation)) continue;
            if (!people.TryGetValue(conversation, out var list)) people[conversation] = list = [];
            list.Add(person);
        }
        return people;
    }

    /// <summary>
    /// Puts somebody in a conversation, and says whether they're in it now. An account is asked for again here, as it's
    /// written: a request that read it just before it was deleted mustn't put it back in after <see cref="Forget"/> took
    /// it out, which runs once the account is gone.
    /// </summary>
    private bool AddPerson(SqliteConnection connection, SqliteTransaction? transaction, string conversation, string person, bool guest,
        long readTo, Dictionary<string, ChatPerson> directory)
    {
        if (guest) RequireLiveGuest(person);
        else if (users.Find(person) is null) return false;
        if (Sql.Run(connection, transaction, """
                INSERT OR IGNORE INTO people(conversation, person, guest, joined_at, read_to) VALUES ($conversation, $person, $guest, $at, $read)
                """, ("$conversation", conversation), ("$person", person), ("$guest", guest ? 1 : 0),
                ("$at", Sql.Time(options.Clock.GetUtcNow())), ("$read", readTo)) == 0)
            return true;
        Remember(connection, transaction, person, directory, guest);
        Change(connection, transaction, conversation, person, "joined");
        Change(connection, transaction, conversation, null, "people");
        return true;
    }

    private static void RemovePerson(SqliteConnection connection, SqliteTransaction transaction, string conversation, string person)
    {
        Sql.Run(connection, transaction, "DELETE FROM people WHERE conversation = $conversation AND person = $person",
            ("$conversation", conversation), ("$person", person));
        // A thread is only followed while you're in its conversation. The row stays, with how far you'd read, so a
        // mention after you rejoin follows it again from there instead of from the beginning (docs/chat.md).
        var stopped = Sql.Run(connection, transaction, """
            UPDATE followers SET following = 0
            WHERE person = $person AND following = 1 AND message IN (SELECT id FROM messages WHERE conversation = $conversation)
            """, ("$person", person), ("$conversation", conversation));
        Change(connection, transaction, conversation, person, "left");
        Change(connection, transaction, conversation, null, "people");
        if (stopped > 0) Change(connection, transaction, conversation, person, "thread");
    }

    /// <summary>Keeps the name somebody has now, for their messages after they've gone.</summary>
    private static void Remember(SqliteConnection connection, SqliteTransaction? transaction, string id,
        Dictionary<string, ChatPerson> directory, bool guest)
    {
        if (!directory.TryGetValue(id, out var person)) return;
        Sql.Run(connection, transaction, """
            INSERT INTO persons(id, name, guest, gone) VALUES ($id, $name, $guest, 0)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, gone = 0
            """, ("$id", id), ("$name", person.Name), ("$guest", guest ? 1 : 0));
    }

    // ───────────────────────────── #general ─────────────────────────────

    /// <summary>Puts an account in #general, making #general first if nobody has opened Chat before.</summary>
    private void EnsureInEveryone(SqliteConnection connection, ChatCaller caller)
    {
        var everyone = Sql.Rows(connection, null, $"SELECT {Columns} FROM conversations c WHERE c.everyone = 1", ReadRow).FirstOrDefault();
        if (everyone is not null && Sql.Number(connection, null, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $me",
                ("$id", everyone.Id), ("$me", caller.Id)) > 0)
            return;
        using var transaction = connection.BeginTransaction(deferred: false);
        var row = EnsureEveryone(connection, transaction);
        AddPerson(connection, transaction, row.Id, caller.Id, guest: false, row.LastMessage, Everybody());
        transaction.Commit();
        Changed();
    }

    /// <summary>
    /// #general, made if it isn't there: called general, or something close to it if a channel already has that name.
    /// </summary>
    private Row EnsureEveryone(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (Sql.Rows(connection, transaction, $"SELECT {Columns} FROM conversations c WHERE c.everyone = 1", ReadRow).FirstOrDefault() is { } row)
            return row;
        var name = new[] { "general", "everyone", "household" }.FirstOrDefault(candidate =>
                       Sql.Number(connection, transaction, "SELECT COUNT(*) FROM conversations WHERE name_key = $key", ("$key", candidate)) == 0)
                   ?? $"general-{Ids.New()[..4]}";
        var id = Ids.New();
        Sql.Run(connection, transaction, """
            INSERT INTO conversations(id, kind, name, name_key, private, everyone, created_at) VALUES ($id, 'channel', $name, $name, 0, 1, $at)
            """, ("$id", id), ("$name", name), ("$at", Sql.Time(options.Clock.GetUtcNow())));
        Change(connection, transaction, null, null, "channels");
        return Find(connection, transaction, id)!;
    }

    // ───────────────────────────── What a message says ─────────────────────────────

    [GeneratedRegex("<@([0-9a-f]{32})>")]
    private static partial Regex MentionPattern();

    private static IEnumerable<string> Mentioned(string body) =>
        MentionPattern().Matches(body).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Records who a message mentions, of those who can see it. Somebody with Chat mentioned in #general before they've
    /// opened Chat is put in it then, with the message waiting for them.
    /// </summary>
    private void Mention(SqliteConnection connection, SqliteTransaction transaction, Row row, long messageId, string body,
        Dictionary<string, ChatPerson> directory)
    {
        foreach (var person in Mentioned(body))
        {
            var inIt = Sql.Number(connection, transaction, "SELECT COUNT(*) FROM people WHERE conversation = $id AND person = $person",
                ("$id", row.Id), ("$person", person)) > 0;
            if (!inIt && row.Everyone && directory.TryGetValue(person, out var account) && account.Active)
            {
                AddPerson(connection, transaction, row.Id, person, guest: false, readTo: messageId - 1, directory);
                inIt = true;
            }
            if (inIt)
                Sql.Run(connection, transaction, "INSERT OR IGNORE INTO mentions(message, person) VALUES ($message, $person)",
                    ("$message", messageId), ("$person", person));
        }
    }

    /// <summary>
    /// What somebody wrote, as it's kept: line endings made one kind, control characters other than new lines and tabs
    /// taken out, and space at either end trimmed. Never more than <see cref="LongestMessage"/> characters. The
    /// characters that force text the other way round, or wall a stretch of it off, go too (U+202A to U+202E, U+2066
    /// to U+2069): with them a message can be drawn as something it doesn't say, an address read backwards to look like
    /// another. The marks that only nudge text written right to left (U+200E, U+200F, U+061C) stay, because writing in
    /// Arabic or Hebrew can need them, and they can't turn anything around.
    /// </summary>
    internal static string Body(string? body)
    {
        var text = new StringBuilder();
        foreach (var character in (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n'))
            if ((!char.IsControl(character) || character is '\n' or '\t')
                && character is not (>= '\u202A' and <= '\u202E') and not (>= '\u2066' and <= '\u2069'))
                text.Append(character);
        var kept = text.ToString().Trim();
        if (kept.Length > LongestMessage)
            throw new LibraryException(
                $"A message can be up to {LongestMessage.ToString("N0", CultureInfo.InvariantCulture)} characters. Split it in two, or attach it as a file.",
                "too_large");
        return kept;
    }

    /// <summary>
    /// A name to show: control characters and the marks that turn text around taken out, so a name can't pretend to be
    /// another by being drawn backwards.
    /// </summary>
    internal static string Plain(string? text) =>
        new string([.. (text ?? "").Where(character => !char.IsControl(character) && character is not (>= '‪' and <= '‮')
            and not (>= '⁦' and <= '⁩') and not '‎' and not '‏')]).Trim();

    private static string ChannelName(string? name)
    {
        var called = Plain(name).TrimStart('#').Trim();
        if (called.Length == 0) throw new LibraryException("Give the channel a name.", "invalid");
        if (called.Length > LongestName) throw new LibraryException($"A channel’s name can be up to {LongestName} characters.", "invalid");
        return called;
    }

    private static string? Topic(string? topic)
    {
        var about = Plain(topic);
        if (about.Length > LongestTopic) throw new LibraryException($"A topic can be up to {LongestTopic} characters.", "invalid");
        return about.Length == 0 ? null : about;
    }

    private static string Key(string name) => name.ToLowerInvariant();

    private static void RequireFreeName(SqliteConnection connection, SqliteTransaction transaction, string name, string? except)
    {
        if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM conversations WHERE name_key = $key AND id IS NOT $except",
                ("$key", Key(name)), ("$except", except)) > 0)
            throw new LibraryException($"There’s already a channel called “{name}”. Choose another name.", "conflict");
    }

    private static string FileName(string? name)
    {
        var plain = Plain(Path.GetFileName((name ?? "").Replace('\\', '/')));
        return plain.Length is > 0 and <= 255 ? plain : "Attachment";
    }

    /// <summary>How an attachment is shown, of the kinds a shared link shows, or null when it's only downloaded.</summary>
    private static string? ShownAs(string name) => SharePreview.Kind(name) is { } kind and not "page" ? kind : null;

    private static ChatAttachment Attachment(string id, string name, long size) => new(id, name, size, ShownAs(name));

    // ───────────────────────────── Putting answers together ─────────────────────────────

    private ChatConversation Describe(SqliteConnection connection, ChatCaller caller, string id)
    {
        var (row, standing) = Reach(connection, null, caller, id);
        var people = PeopleOf(connection, [row.Id]).GetValueOrDefault(row.Id) ?? [];
        var last = Previews(connection, row.Id).GetValueOrDefault(row.Id);
        var tags = TagsOf(connection, caller, row.Id).GetValueOrDefault(row.Id);
        if (standing != Standing.Member)
            return View(caller, row, joined: false, people, 0, 0, 0, closed: false, last, tags);
        var (readTo, closed, notify) = Sql.Rows(connection, null,
            "SELECT read_to, closed, notify FROM people WHERE conversation = $id AND person = $me",
            reader => (reader.GetInt64(0), reader.GetInt64(1) != 0, reader.Text(2)), ("$id", row.Id), ("$me", caller.Id)).Single();
        // As the list counts them: what's in the conversation, which a reply kept to its thread isn't.
        var unread = (int)Sql.Number(connection, null, """
            SELECT COUNT(*) FROM messages
            WHERE conversation = $id AND id > $read AND author <> $me AND deleted_at IS NULL AND (thread IS NULL OR shown = 1)
            """, ("$id", row.Id), ("$read", readTo), ("$me", caller.Id));
        var mentions = (int)Sql.Number(connection, null, """
            SELECT COUNT(*) FROM mentions n JOIN messages m ON m.id = n.message
            WHERE n.person = $me AND m.conversation = $id AND m.id > $read AND m.deleted_at IS NULL
              AND (m.thread IS NULL OR m.shown = 1)
            """, ("$id", row.Id), ("$read", readTo), ("$me", caller.Id));
        return View(caller, row, joined: true, people, readTo, unread, mentions, closed, last, tags, Notifying(row, notify),
            StateOf(connection, null, caller.Id, row, Everybody()));
    }

    /// <summary>
    /// The conversation as the person sees it. Its time is that of the message its preview shows, the newest still there,
    /// not one deleted since.
    /// </summary>
    private ChatConversation View(ChatCaller caller, Row row, bool joined, IReadOnlyList<string> people, long readTo, int unread,
        int mentions, bool closed, Said? last, IReadOnlyList<string>? tags, string? notify = null, string? state = null) =>
        new(row.Id, row.Kind, row.Name, row.Topic, row.Private, row.Everyone, row.Archived, joined,
            // With a guest, who it's between, even once one of them has gone.
            state is null ? people : row.DirectKey!.Split(','), readTo, unread, mentions,
            row.LastMessage, last?.At, closed, CanArchive(caller, row), last?.Preview, notify, CanDelete(caller, row), OnCall(row.Id, joined), tags ?? [], row.Space, state);

    /// <summary>The newest message still in a conversation, as its preview, and when it was sent.</summary>
    private sealed record Said(ChatPreview Preview, DateTimeOffset At);

    /// <summary>How much of a message a preview keeps: a line's worth on a phone, and then some.</summary>
    private const int PreviewLength = 160;

    /// <summary>
    /// The newest message still there in each conversation, or in just the one named, as a list shows it: who, the start
    /// of what they wrote on one line, and how many files came with it.
    /// </summary>
    private static Dictionary<string, Said> Previews(SqliteConnection connection, string? only = null) =>
        // Found once for each conversation, from its newest message back to the first that's still there, along the
        // (conversation, id) index: never once for every message, which a long run of deleted ones would make slow for
        // everybody's list.
        Sql.Rows(connection, null, $"""
            SELECT c.id, m.author, CASE WHEN m.gif IS NOT NULL THEN '{GifText}' ELSE m.body END,
                (SELECT COUNT(*) FROM attachments a WHERE a.message = m.id), m.created_at
            FROM conversations c
            JOIN messages m ON m.id = (
                SELECT x.id FROM messages x
                WHERE x.conversation = c.id AND x.deleted_at IS NULL AND (x.thread IS NULL OR x.shown = 1)
                ORDER BY x.id DESC LIMIT 1)
            {(only is null ? "" : "WHERE c.id = $only")}
            """, reader => (Conversation: reader.GetString(0),
                Said: new Said(new ChatPreview(reader.GetString(1), Excerpt(reader.GetString(2)), reader.GetInt32(3)), reader.Time(4)!.Value)),
            ("$only", only))
        .ToDictionary(row => row.Conversation, row => row.Said, StringComparer.Ordinal);

    /// <summary>The start of a message on one line, never ending partway through a mention.</summary>
    internal static string Excerpt(string body)
    {
        var line = string.Join(' ', body.Split((char[])['\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()))
            .Trim();
        if (line.Length <= PreviewLength) return line;
        var cut = line[..PreviewLength];
        var open = cut.LastIndexOf("<@", StringComparison.Ordinal);
        if (open >= 0 && cut.IndexOf('>', open) < 0) cut = cut[..open];
        return cut.TrimEnd() + "…";
    }

    // ───────────────────────────── Changes ─────────────────────────────

    private static long Cursor(SqliteConnection connection, SqliteTransaction? transaction) =>
        Sql.Number(connection, transaction, "SELECT COALESCE(MAX(number), 0) FROM changes");

    /// <summary>
    /// Records a change for /changes to answer with: to a conversation, to one person, or to the list of open
    /// channels when both are null. Only the newest <see cref="ChangesKept"/> are kept.
    /// </summary>
    private static void Change(SqliteConnection connection, SqliteTransaction? transaction, string? conversation, string? person, string kind)
    {
        Sql.Run(connection, transaction, "INSERT INTO changes(conversation, person, kind) VALUES ($conversation, $person, $kind)",
            ("$conversation", conversation), ("$person", person), ("$kind", kind));
        var number = Sql.Number(connection, transaction, "SELECT last_insert_rowid()");
        if (number % 100 == 0)
            Sql.Run(connection, transaction, "DELETE FROM changes WHERE number <= $oldest", ("$oldest", number - ChangesKept));
    }

    // ───────────────────────────── Files ─────────────────────────────

    /// <summary>Throws away uploads nobody sent a message with in a day, and anything in uploads/ the database doesn't know of.</summary>
    private void ForgetUploads(ChatStore store)
    {
        var before = options.Clock.GetUtcNow().AddDays(-1);
        using var connection = store.Open();
        var old = Sql.Rows(connection, null, "SELECT id FROM uploads WHERE created_at < $before", reader => reader.GetString(0),
            ("$before", Sql.Time(before)));
        Sql.Run(connection, null, "DELETE FROM uploads WHERE created_at < $before", ("$before", Sql.Time(before)));
        var waiting = Sql.Rows(connection, null, "SELECT id FROM uploads", reader => reader.GetString(0)).ToHashSet(StringComparer.Ordinal);
        foreach (var path in System.IO.Directory.EnumerateFiles(store.Uploads()))
        {
            var name = Path.GetFileName(path);
            if (waiting.Contains(name)) continue;
            if (!old.Contains(name) && File.GetLastWriteTimeUtc(path) >= before.UtcDateTime) continue;
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }

    /// <summary>Attachments' files, deleted now or, while a backup is being taken, as soon as it's done.</summary>
    private void DeleteFiles(ChatStore store, IEnumerable<string> ids) => deletions.Delete(ids.Select(store.FileOf).ToList());
}
