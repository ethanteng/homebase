using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Somebody without an account, asked into a channel by link (docs/chat.md, Guests).
/// </summary>
/// <param name="BackToken">
/// What their link to come back by ends in, or null when it can't be read back any more (host.key replaced). The link
/// still works then; they just can't be shown it again, and can make a new one.
/// </param>
public sealed record ChatGuest(
    string Id, string Name, string? InvitedBy, DateTimeOffset CreatedAt, DateTimeOffset SeenAt, string? BackToken,
    bool HasEmailRecovery);

/// <summary>A link that asks people into a channel, as many as it's sent to, until it ends, fills or is turned off.</summary>
/// <param name="Token">What its address ends in, or null when it can't be read back any more (host.key replaced).</param>
/// <param name="ExpiresAt">When it stops working, or null for when it's turned off.</param>
/// <param name="MaxPeople">How many can join through it, or null for as many as it's sent to.</param>
public sealed record ChatInvitation(
    string Id, string? Token, string Conversation, string? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt,
    int? MaxPeople, int Joined, DateTimeOffset? TurnedOffAt)
{
    /// <summary>Whether somebody could join through it now, as far as the invitation itself goes.</summary>
    public bool IsOpen(DateTimeOffset now) =>
        TurnedOffAt is null && (ExpiresAt is null || now < ExpiresAt) && (MaxPeople is null || Joined < MaxPeople);
}

/// <summary>A guest's sign-in on one browser: who it is, and, when this request pushed its expiry out, the new one.</summary>
public sealed record ChatGuestSession(ChatGuest Guest, string Token, DateTimeOffset ExpiresAt, bool Renewed);

/// <summary>
/// Guests, their sign-ins, and the invitations that ask them in, kept in the control database because they're about who
/// people are (docs/chat.md, Where it's kept). A guest signs in with a cookie of their own, never an account's session,
/// and has a link of their own to come back by. Both, like every invitation, are found by the hash of a random token,
/// so an address is the whole of its key and a copy of the database opens nothing. A guest who gave an email address
/// can come back by typing it, which nothing checks is theirs (docs/chat.md, Coming back). Which channels a guest is in is the
/// chat's to say (<see cref="ChatService"/>); everything here is about whether they're anybody at all.
/// </summary>
public sealed partial class ChatGuests(ControlDatabase database, SecretProtector secrets, ChatOptions options)
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);
    /// <summary>How stale a guest's sign-in may get before its expiry is pushed out again, as an account's is.</summary>
    private static readonly TimeSpan Refresh = TimeSpan.FromDays(1);
    public const int LongestName = 60;
    /// <summary>As long as an email address can be.</summary>
    public const int LongestEmail = 254;
    /// <summary>At most this many people join through one link in an hour (docs/chat.md, Keeping it from being abused).</summary>
    public const int JoinsAnHour = 20;
    /// <summary>The most people an invitation can be limited to, which is plenty for a family's group text.</summary>
    public const int MostPeople = 500;

    private const string OffKey = "chat_guests_off";

    // 32 random bytes, as base64url: 43 characters. Anything else is no token of ours.
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex TokenPattern { get; }

    // Enough to catch a slip. Nothing is sent to it, so whether it's a real address doesn't matter.
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailPattern { get; }

    private readonly ConcurrentDictionary<string, LinkedList<DateTimeOffset>> _joins = new(StringComparer.Ordinal);

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    // ───────────────────────────── For the host ─────────────────────────────

    /// <summary>Whether guests can come in at all. On unless an administrator turned them off under Settings.</summary>
    public bool On => database.Setting(OffKey) is null;

    /// <summary>
    /// Turns guests off for the host, or on again. Off signs every guest out and turns every invitation off; their
    /// channels and messages are kept. On again lets them back with their own links, but leaves invitations off, since
    /// they may have travelled since.
    /// </summary>
    public void Turn(bool on)
    {
        if (on)
        {
            database.RemoveSetting(OffKey);
            return;
        }
        database.SetSetting(OffKey, Now.ToString("O"));
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Run(connection, transaction, "DELETE FROM chat_guest_sessions");
        Run(connection, transaction, "UPDATE chat_invitations SET turned_off_at = $now WHERE turned_off_at IS NULL", ("$now", Now.ToString("O")));
        transaction.Commit();
    }

    // ───────────────────────────── Invitations ─────────────────────────────

    /// <summary>
    /// A new link into a channel, made by somebody in it (the chat checks that), lasting as long as asked and for as
    /// many as asked.
    /// </summary>
    public ChatInvitation Invite(string conversation, string userId, TimeSpan? lasts, int? maxPeople)
    {
        if (!On) throw new LibraryException("Guests are turned off on this Uncloud. An admin can turn them on in Settings.", "forbidden");
        if (maxPeople is < 1 or > MostPeople)
            throw new LibraryException($"An invitation can be for 1 to {MostPeople} people, or have no limit.", "invalid");
        var id = Ids.New();
        var token = NewToken();
        var now = Now;
        DateTimeOffset? expires = lasts is { } span ? now + span : null;
        using var connection = database.Open();
        Run(connection, null, """
            INSERT INTO chat_invitations(id, token_hash, token, conversation_id, created_by, created_at, expires_at, max_people, joined)
            VALUES ($id, $hash, $token, $conversation, $user, $now, $expires, $most, 0)
            """, ("$id", id), ("$hash", Fingerprint(token)), ("$token", secrets.Seal(token, InvitationContext(id))),
            ("$conversation", conversation), ("$user", userId), ("$now", now.ToString("O")), ("$expires", expires?.ToString("O")),
            ("$most", maxPeople));
        return new ChatInvitation(id, token, conversation, userId, now, expires, maxPeople, 0, null);
    }

    /// <summary>A channel's invitations, or every one on the host when <paramref name="conversation"/> is null; newest first.</summary>
    public IReadOnlyList<ChatInvitation> Invitations(string? conversation = null)
    {
        using var connection = database.Open();
        return ReadInvitations(connection, null, conversation is null ? "" : "WHERE conversation_id = $conversation",
            ("$conversation", conversation)).OrderByDescending(invitation => invitation.CreatedAt).ToList();
    }

    public ChatInvitation? Invitation(string id)
    {
        using var connection = database.Open();
        return ReadInvitations(connection, null, "WHERE id = $id", ("$id", id)).FirstOrDefault();
    }

    /// <summary>Turns an invitation off: nobody else joins through it, and nobody who has is taken out.</summary>
    public void TurnOff(string id)
    {
        using var connection = database.Open();
        Run(connection, null, "UPDATE chat_invitations SET turned_off_at = $now WHERE id = $id AND turned_off_at IS NULL",
            ("$id", id), ("$now", Now.ToString("O")));
    }

    /// <summary>A channel's invitations, all turned off: it was deleted, or archived.</summary>
    public void TurnOffFor(string conversation)
    {
        using var connection = database.Open();
        Run(connection, null, "UPDATE chat_invitations SET turned_off_at = $now WHERE conversation_id = $conversation AND turned_off_at IS NULL",
            ("$conversation", conversation), ("$now", Now.ToString("O")));
    }

    /// <summary>
    /// The invitation this token is, if somebody could join through it now; otherwise null, whether it was turned off,
    /// ran out, is full, was never made, or guests are off. Those all answer the same, so a stranger learns nothing.
    /// </summary>
    public ChatInvitation? Open(string? token)
    {
        if (token is null || !TokenPattern.IsMatch(token) || !On) return null;
        using var connection = database.Open();
        var invitation = ReadInvitations(connection, null, "WHERE token_hash = $hash", ("$hash", Fingerprint(token))).FirstOrDefault();
        return invitation is not null && invitation.IsOpen(Now) ? invitation with { Token = token } : null;
    }

    /// <summary>
    /// The invitation this token is, open or not, for somebody already in its channel who opens it again: they're
    /// shown their channel rather than told it's closed. Null for a token that was never made.
    /// </summary>
    public ChatInvitation? InvitationFor(string? token)
    {
        if (token is null || !TokenPattern.IsMatch(token)) return null;
        using var connection = database.Open();
        return ReadInvitations(connection, null, "WHERE token_hash = $hash", ("$hash", Fingerprint(token))).FirstOrDefault() is { } found
            ? found with { Token = token }
            : null;
    }

    /// <summary>
    /// Counts somebody joining through an invitation, if it's still open and hasn't had as many as an hour allows.
    /// False when it can't take them.
    /// </summary>
    public bool Count(ChatInvitation invitation)
    {
        var now = Now;
        var recent = Recent(invitation.Id);
        lock (recent)
        {
            if (!HasRoom(recent, now)) return false;
            using var connection = database.Open();
            var counted = Run(connection, null, """
                UPDATE chat_invitations SET joined = joined + 1
                WHERE id = $id AND turned_off_at IS NULL AND (expires_at IS NULL OR expires_at > $now)
                  AND (max_people IS NULL OR joined < max_people)
                """, ("$id", invitation.Id), ("$now", now.ToString("O"))) > 0;
            if (counted) recent.AddLast(now);
            return counted;
        }
    }

    private LinkedList<DateTimeOffset> Recent(string link) => _joins.GetOrAdd(link, _ => new LinkedList<DateTimeOffset>());

    private static bool HasRoom(LinkedList<DateTimeOffset> recent, DateTimeOffset now)
    {
        while (recent.First is { } oldest && now - oldest.Value >= TimeSpan.FromHours(1)) recent.RemoveFirst();
        return recent.Count < JoinsAnHour;
    }

    /// <summary>
    /// Counts somebody joining a space by its address, or asking to, if it hasn't had as many as an hour allows, as a link
    /// does. False when it can't take them.
    /// </summary>
    public bool CountAtSpace(string space)
    {
        var now = Now;
        var recent = Recent(space);
        lock (recent)
        {
            if (!HasRoom(recent, now)) return false;
            recent.AddLast(now);
            return true;
        }
    }

    /// <summary>Takes back a join counted at a space when the person didn't join or ask after all.</summary>
    public void UncountAtSpace(string space)
    {
        var recent = Recent(space);
        lock (recent)
            if (recent.Count > 0) recent.RemoveLast();
    }

    /// <summary>
    /// Takes back a join counted through an invitation when the person didn't end up in the channel after all, so a link
    /// for a number of people doesn't lose a place, nor the hour one of the joins it allows.
    /// </summary>
    public void Uncount(ChatInvitation invitation)
    {
        var recent = Recent(invitation.Id);
        lock (recent)
        {
            using var connection = database.Open();
            Run(connection, null, "UPDATE chat_invitations SET joined = joined - 1 WHERE id = $id AND joined > 0", ("$id", invitation.Id));
            if (recent.Count > 0) recent.RemoveLast();
        }
    }

    // ───────────────────────────── Guests ─────────────────────────────

    /// <summary>A name a guest gives themself: 1 to 60 characters, nothing that can't be seen or that turns text around.</summary>
    public static string Name(string? name)
    {
        var plain = ChatService.Plain(name);
        if (plain.Length == 0) throw new LibraryException("Enter your name.", "invalid");
        if (plain.Length > LongestName) throw new LibraryException($"A name can be up to {LongestName} characters.", "invalid");
        return plain;
    }

    /// <summary>
    /// An email address as it's compared, however it was typed: without spaces around it, and in small letters.
    /// </summary>
    public static string Email(string? email)
    {
        var plain = (email ?? "").Trim().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        if (plain.Length > LongestEmail || !EmailPattern.IsMatch(plain))
            throw new LibraryException("Enter an email address, like robin@example.com.", "invalid");
        return plain;
    }

    /// <summary>
    /// A new guest, signed in on the browser that asked: the guest, and the token for its cookie. With an email address,
    /// if they gave one, to come back by. One another guest gave already is refused, not taken as being them: somebody
    /// joining says who they are, and doesn't expect to turn into whoever shares their address.
    /// </summary>
    public ChatGuestSession Create(string name, string? invitedBy, string? email = null)
    {
        var called = Name(name);
        var address = string.IsNullOrWhiteSpace(email) ? null : Fingerprint(Email(email));
        var id = Ids.New();
        var back = NewToken();
        var now = Now;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (address is not null && ReadGuests(connection, transaction, "WHERE email_hash = $email", ("$email", address)).Count > 0)
            throw new LibraryException("A guest here already uses that email. If that’s you, choose “I’ve been here before.”", "conflict");
        Run(connection, transaction, """
            INSERT INTO chat_guests(id, display_name, invited_by, created_at, seen_at, back_hash, back_token, email_hash)
            VALUES ($id, $name, $by, $now, $now, $hash, $token, $email)
            """, ("$email", address), ("$id", id), ("$name", called), ("$by", invitedBy), ("$now", now.ToString("O")),
            ("$hash", Fingerprint(back)), ("$token", secrets.Seal(back, BackContext(id))));
        var session = NewSession(connection, transaction, id);
        transaction.Commit();
        return new ChatGuestSession(new ChatGuest(id, called, invitedBy, now, now, back, address is not null),
            session.Token, session.ExpiresAt, false);
    }

    public ChatGuest? Find(string id)
    {
        using var connection = database.Open();
        return ReadGuests(connection, null, "WHERE id = $id", ("$id", id)).FirstOrDefault();
    }

    /// <summary>Every guest on the host, by name.</summary>
    public IReadOnlyList<ChatGuest> List()
    {
        using var connection = database.Open();
        return ReadGuests(connection, null, "").OrderBy(guest => guest.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Turns off email sign-in for one guest and ends their sessions. Their personal link still works.</summary>
    public void RevokeEmailRecovery(string id)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (Run(connection, transaction, "UPDATE chat_guests SET email_hash = NULL WHERE id = $id AND email_hash IS NOT NULL",
                ("$id", id)) > 0)
            Run(connection, transaction, "DELETE FROM chat_guest_sessions WHERE guest_id = $id", ("$id", id));
        transaction.Commit();
    }

    /// <summary>A guest gone: their sign-ins and their link to come back by stop working at once.</summary>
    public void Remove(string id)
    {
        using var connection = database.Open();
        Run(connection, null, "DELETE FROM chat_guests WHERE id = $id", ("$id", id));
    }

    /// <summary>
    /// A new link for a guest to come back by, in place of the one they had, for when it's gone somewhere it shouldn't.
    /// Every other sign-in of theirs ends with it; the one that asked, <paramref name="keeping"/>, stays.
    /// </summary>
    public string NewBackLink(string guestId, string keeping)
    {
        var back = NewToken();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (Run(connection, transaction, "UPDATE chat_guests SET back_hash = $hash, back_token = $token WHERE id = $id",
                ("$id", guestId), ("$hash", Fingerprint(back)), ("$token", secrets.Seal(back, BackContext(guestId)))) == 0)
            throw new LibraryException("You aren’t a guest here any more.", "unauthenticated");
        Run(connection, transaction, "DELETE FROM chat_guest_sessions WHERE guest_id = $id AND token_hash <> $keep",
            ("$id", guestId), ("$keep", Fingerprint(keeping)));
        transaction.Commit();
        return back;
    }

    /// <summary>Coming back by a guest's own link: whether guests are on, and a new sign-in if the link is known.</summary>
    public (ChatGuestSession? Session, bool GuestsOn) Back(string? token)
    {
        if (!On) return (null, false);
        if (token is null || !TokenPattern.IsMatch(token)) return (null, true);
        return (Back("back_hash", Fingerprint(token)), true);
    }

    /// <summary>
    /// Coming back by the email address a guest gave when they joined: a new sign-in for them, or null if no guest gave
    /// it, or guests are off. Knowing the address is all it takes, which was chosen knowingly (docs/chat.md, Coming back).
    /// </summary>
    public ChatGuestSession? BackByEmail(string? email)
    {
        var hash = Fingerprint(Email(email));
        return On ? Back("email_hash", hash) : null;
    }

    private ChatGuestSession? Back(string column, string hash)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var guest = ReadGuests(connection, transaction, $"WHERE {column} = $hash", ("$hash", hash)).FirstOrDefault();
        if (guest is null) return null;
        var session = NewSession(connection, transaction, guest.Id);
        Run(connection, transaction, "UPDATE chat_guests SET seen_at = $now WHERE id = $id", ("$id", guest.Id), ("$now", Now.ToString("O")));
        transaction.Commit();
        return new ChatGuestSession(guest, session.Token, session.ExpiresAt, false);
    }

    // ───────────────────────────── Signed in ─────────────────────────────

    /// <summary>Signs a guest who's already there in on another browser, as joining another channel by link does.</summary>
    public ChatGuestSession SignIn(ChatGuest guest)
    {
        using var connection = database.Open();
        var session = NewSession(connection, null, guest.Id);
        return new ChatGuestSession(guest, session.Token, session.ExpiresAt, false);
    }

    /// <summary>
    /// The guest this cookie signs in, or null: it isn't one, it ran out, the guest is gone, or guests are off. Pushed
    /// out another thirty days once it's a day old, as an account's session is.
    /// </summary>
    public ChatGuestSession? Resolve(string? token)
    {
        if (string.IsNullOrEmpty(token) || !TokenPattern.IsMatch(token) || !On) return null;
        var hash = Fingerprint(token);
        var now = Now;
        using var connection = database.Open();
        var found = Rows(connection, null, $"""
            SELECT s.expires_at, {GuestColumns}
            FROM chat_guest_sessions s JOIN chat_guests g ON g.id = s.guest_id
            WHERE s.token_hash = $hash
            """, reader => (Expires: DateTimeOffset.Parse(reader.GetString(0)), Guest: ReadGuest(reader, 1)), ("$hash", hash)).FirstOrDefault();
        if (found.Guest is null) return null;
        if (now >= found.Expires)
        {
            Run(connection, null, "DELETE FROM chat_guest_sessions WHERE token_hash = $hash", ("$hash", hash));
            return null;
        }
        if (found.Expires - now >= SessionLifetime - Refresh) return new ChatGuestSession(found.Guest, token, found.Expires, false);
        var renewed = now + SessionLifetime;
        using var transaction = connection.BeginTransaction(deferred: false);
        Run(connection, transaction, "UPDATE chat_guest_sessions SET expires_at = $expires, seen_at = $now WHERE token_hash = $hash",
            ("$hash", hash), ("$expires", renewed.ToString("O")), ("$now", now.ToString("O")));
        Run(connection, transaction, "UPDATE chat_guests SET seen_at = $now WHERE id = $id", ("$id", found.Guest.Id), ("$now", now.ToString("O")));
        transaction.Commit();
        return new ChatGuestSession(found.Guest, token, renewed, true);
    }

    /// <summary>Signs this browser out. Their link to come back by still works.</summary>
    public void SignOut(string? token)
    {
        if (string.IsNullOrEmpty(token)) return;
        using var connection = database.Open();
        Run(connection, null, "DELETE FROM chat_guest_sessions WHERE token_hash = $hash", ("$hash", Fingerprint(token)));
    }

    // ───────────────────────────── Reading and writing ─────────────────────────────

    private (string Token, DateTimeOffset ExpiresAt) NewSession(SqliteConnection connection, SqliteTransaction? transaction, string guestId)
    {
        var token = NewToken();
        var now = Now;
        var expires = now + SessionLifetime;
        Run(connection, transaction, """
            INSERT INTO chat_guest_sessions(token_hash, guest_id, created_at, expires_at, seen_at) VALUES ($hash, $guest, $now, $expires, $now)
            """, ("$hash", Fingerprint(token)), ("$guest", guestId), ("$now", now.ToString("O")), ("$expires", expires.ToString("O")));
        return (token, expires);
    }

    private const string GuestColumns =
        "g.id, g.display_name, g.invited_by, g.created_at, g.seen_at, g.back_token, g.email_hash IS NOT NULL";

    private List<ChatGuest> ReadGuests(SqliteConnection connection, SqliteTransaction? transaction, string where,
        params (string Name, object? Value)[] parameters) =>
        Rows(connection, transaction, $"SELECT {GuestColumns} FROM chat_guests g {where}", reader => ReadGuest(reader, 0), parameters);

    // Sealed against the guest's own id, so a token can't be moved onto somebody else.
    private ChatGuest ReadGuest(SqliteDataReader reader, int at)
    {
        var id = reader.GetString(at);
        return new ChatGuest(id, reader.GetString(at + 1), reader.IsDBNull(at + 2) ? null : reader.GetString(at + 2),
            DateTimeOffset.Parse(reader.GetString(at + 3)), DateTimeOffset.Parse(reader.GetString(at + 4)),
            secrets.Open((byte[])reader[at + 5], BackContext(id)), reader.GetBoolean(at + 6));
    }

    private List<ChatInvitation> ReadInvitations(SqliteConnection connection, SqliteTransaction? transaction, string where,
        params (string Name, object? Value)[] parameters) =>
        Rows(connection, transaction, $"""
            SELECT id, token, conversation_id, created_by, created_at, expires_at, max_people, joined, turned_off_at
            FROM chat_invitations {where}
            """, reader =>
        {
            var id = reader.GetString(0);
            return new ChatInvitation(id, secrets.Open((byte[])reader[1], InvitationContext(id)), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), DateTimeOffset.Parse(reader.GetString(4)),
                reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5)), reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.GetInt32(7), reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8)));
        }, parameters);

    private static List<T> Rows<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, Func<SqliteDataReader, T> read,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    private static int Run(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            if (sql.Contains(name, StringComparison.Ordinal)) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static string InvitationContext(string id) => $"chat-invitation:{id}";
    private static string BackContext(string id) => $"chat-guest-back:{id}";

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Fingerprint(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
