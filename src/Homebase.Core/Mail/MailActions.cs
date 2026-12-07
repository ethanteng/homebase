using System.Text.Json;
using MailKit;

namespace Homebase.Core.Mail;

/// <summary>What somebody can do to a message in Uncloud, which is done at the provider too.</summary>
public static class MailActionKinds
{
    public const string Read = "read";
    public const string Unread = "unread";
    public const string Flag = "flag";
    public const string Unflag = "unflag";
    /// <summary>Out of the inbox: on Gmail, its \Inbox label taken off; elsewhere, moved to the Archive folder.</summary>
    public const string Archive = "archive";
    /// <summary>Into the provider's Trash, and so Uncloud's.</summary>
    public const string Delete = "delete";
    /// <summary>Out of Trash, back to the inbox.</summary>
    public const string Restore = "restore";
    /// <summary>Deleted forever: out of Uncloud's Trash and the provider's.</summary>
    public const string Forget = "forget";
    public const string Spam = "spam";
    public const string NotSpam = "notspam";
    /// <summary>Into another folder, anywhere but Gmail, whose folders are labels.</summary>
    public const string Move = "move";
    public const string Label = "label";
    public const string Unlabel = "unlabel";
    /// <summary>A sent message filed in Sent, where the provider doesn't file one itself. Queued by sending, not asked for.</summary>
    internal const string File = "file";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Read, Unread, Flag, Unflag, Archive, Delete, Restore, Forget, Spam, NotSpam, Move, Label, Unlabel,
    };

    /// <summary>Those that act on what's in Uncloud's Trash; the rest act on what isn't.</summary>
    public static bool OnTrash(string kind) => kind is Restore or Forget;
}

/// <summary>What was done: how many messages, and where to ask <c>/changes</c> from to see it.</summary>
public sealed record MailActed(long Cursor, int Messages);

/// <summary>A place a message was when somebody acted on it: which folder, numbered how, under which UID.</summary>
internal sealed record MailPlace(string Folder, string? Role, uint Validity, uint Uid);

/// <summary>Something somebody did in Uncloud, waiting to be done at the provider.</summary>
internal sealed record PendingAction(long Id, long Message, string Kind, string? Target, ulong? GmailId, IReadOnlyList<MailPlace> Places,
    DateTimeOffset CreatedAt);

/// <summary>
/// What people do to their mail in Uncloud: done in the copy at once, so both apps show it done, and kept, in order,
/// for the account's copy to do at the provider at the start of its next look. While it waits, what the copy reads
/// from the provider doesn't undo it.
/// </summary>
internal sealed partial class MailIndex
{
    private const string NoneWaiting = "NOT EXISTS (SELECT 1 FROM actions a WHERE a.message = messages.id)";

    /// <summary>The account a message is of, or null when there's no such message.</summary>
    public string? AccountOf(long message)
    {
        using var command = Command("SELECT account FROM messages WHERE id = $id", ("$id", message));
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// The messages of a conversation an action takes: those in Uncloud's Trash for putting back or deleting forever,
    /// those in Junk for taking out of it, and those that aren't in Trash for everything else. A conversation is
    /// often half in Junk, a spam filter's guess about one of its messages, and what isn't in Junk can't leave it.
    /// </summary>
    public IReadOnlyList<long> Members(long conversation, string kind)
    {
        var junk = kind == MailActionKinds.NotSpam
            ? $"""
               AND (id IN (SELECT l.message FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                           WHERE f.role = '{MailRoles.Junk}')
                    OR id IN (SELECT message FROM kept WHERE role = '{MailRoles.Junk}'))
               """
            : "";
        using var command = Command(
            $"SELECT id FROM messages WHERE conversation = $id AND deleted_at IS {(MailActionKinds.OnTrash(kind) ? "NOT NULL" : "NULL")} {junk}",
            ("$id", conversation));
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>
    /// Whether this can be done to a message, said in words if it can't: what it's of, where it is, and whether Uncloud
    /// took it off the server, which leaves it where it was in Uncloud alone. Asked of every message of a request before
    /// anything is done to any, as deleting forever can't be taken back.
    /// </summary>
    public (string Account, string File, ulong? GmailId, List<MailPlace> Places, bool Kept) Check(long id, string kind, string? target)
    {
        string account;
        string file;
        ulong? gmailId;
        bool deleted;
        bool kept;
        using (var command = Command("SELECT account, file, gmail_id, deleted_at IS NOT NULL, removed != 0 FROM messages WHERE id = $id",
                   ("$id", id)))
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new LibraryException("There’s no such message.", "not_found");
            (account, file, gmailId, deleted, kept) = (reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : (ulong)reader.GetInt64(2), reader.GetInt64(3) != 0, reader.GetInt64(4) != 0);
        }
        var gmail = gmailId is not null;
        var places = kept ? KeptPlaces(id) : Places(id);
        var roles = Folders(account).ToDictionary(folder => folder.Name, folder => folder.Role, StringComparer.Ordinal);

        if (MailActionKinds.OnTrash(kind) && !deleted)
            throw new LibraryException(kind == MailActionKinds.Forget
                ? "Only what’s in Trash can be deleted forever."
                : "That isn’t in Trash.", "conflict");
        if (deleted && kind is not (MailActionKinds.Read or MailActionKinds.Unread or MailActionKinds.Flag or MailActionKinds.Unflag)
            && !MailActionKinds.OnTrash(kind))
            throw new LibraryException("That’s in Trash. Put it back first.", "conflict");
        switch (kind)
        {
            case MailActionKinds.Archive when !gmail && !roles.ContainsValue(MailRoles.Archive):
                throw new LibraryException("This account has no Archive folder. Move the message to a folder instead.", "conflict");
            case MailActionKinds.Move when gmail:
                throw new LibraryException("Gmail has labels rather than folders. Label the message instead.", "conflict");
            case MailActionKinds.Move when target is null || !roles.TryGetValue(target, out var role) || role is MailRoles.Trash or MailRoles.All:
                throw new LibraryException("There’s no such folder to move it to.", "not_found");
            case MailActionKinds.Label or MailActionKinds.Unlabel when !gmail:
                throw new LibraryException("Only Gmail has labels. Move the message to a folder instead.", "conflict");
            case MailActionKinds.Label or MailActionKinds.Unlabel when string.IsNullOrWhiteSpace(target) || target.StartsWith('\\'):
                throw new LibraryException("Say which label.", "invalid");
            case MailActionKinds.NotSpam when places.All(place => place.Role != MailRoles.Junk):
                throw new LibraryException("That isn’t in Junk.", "conflict");
            // Taken off the server, it moves among the folders the copy knows of, which need to be there.
            case MailActionKinds.Spam when kept && !roles.ContainsValue(MailRoles.Junk):
                throw new LibraryException("This account has no Junk folder.", "conflict");
            case MailActionKinds.NotSpam when kept && gmail && !roles.ContainsValue(MailRoles.All):
                throw new LibraryException("This account has no All Mail folder to put it back in.", "conflict");
        }

        return (account, file, gmailId, places, kept);
    }

    /// <summary>
    /// Does what somebody asked to one message in the copy, and, with <paramref name="queue"/>, keeps it to be done at
    /// the provider. Deleted forever, the message's file goes by <paramref name="delete"/> before its row does.
    /// </summary>
    public void Act(long id, string kind, string? target, DateTimeOffset now, bool queue, Action<string, string> delete)
    {
        var (account, file, gmailId, places, kept) = Check(id, kind, target);
        var gmail = gmailId is not null;
        // Uncloud took it off the server: done in the copy alone, as there's nothing left there to do it to.
        if (kept)
        {
            ActKept(id, account, file, gmail, kind, target, places, now, delete);
            return;
        }

        // Done in the copy now. Places are taken away where it's leaving them; where it's going, it's found when the
        // copy reads there after the provider has done it.
        const string Inbox = @"\Inbox";
        switch (kind)
        {
            case MailActionKinds.Read or MailActionKinds.Unread or MailActionKinds.Flag or MailActionKinds.Unflag:
                var flag = kind is MailActionKinds.Read or MailActionKinds.Unread ? MessageFlags.Seen : MessageFlags.Flagged;
                Execute(kind is MailActionKinds.Read or MailActionKinds.Flag
                    ? "UPDATE messages SET flags = flags | $flag WHERE id = $id"
                    : "UPDATE messages SET flags = flags & ~$flag WHERE id = $id", ("$id", id), ("$flag", (long)flag));
                break;
            case MailActionKinds.Archive:
                if (gmail) Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", Inbox));
                else LeavePlaces(id, places.Where(place => place.Role == MailRoles.Inbox));
                break;
            case MailActionKinds.Delete:
                Execute("UPDATE messages SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL", ("$id", id), ("$now", now.ToString("O")));
                break;
            case MailActionKinds.Restore:
                Execute("UPDATE messages SET deleted_at = NULL, left_from = NULL WHERE id = $id", ("$id", id));
                break;
            case MailActionKinds.Spam:
                if (gmail) Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", Inbox));
                LeavePlaces(id, places.Where(place => place.Role is not (MailRoles.Junk or MailRoles.All or MailRoles.Trash)));
                break;
            case MailActionKinds.NotSpam:
                // On Gmail, back in the inbox and no longer labelled Spam, as Gmail does it: in All Mail again at once.
                if (gmail) NotSpamLabels(id);
                LeavePlaces(id, places.Where(place => place.Role == MailRoles.Junk));
                break;
            case MailActionKinds.Move:
                LeavePlaces(id, places.Where(place => place.Folder != target && place.Role is not (MailRoles.All or MailRoles.Trash)));
                break;
            case MailActionKinds.Label:
                Execute("INSERT OR IGNORE INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", target));
                break;
            case MailActionKinds.Unlabel:
                Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", target));
                break;
            case MailActionKinds.Forget:
                // Kept with the action, as the row it's read from goes now: the provider's Trash is searched for it, since
                // a message deleted moments ago may be there before the copy has read where.
                target = MessageIdOf(id);
                delete(account, file);
                Execute("DELETE FROM search WHERE rowid = $id", ("$id", id));
                Execute("DELETE FROM messages WHERE id = $id", ("$id", id));
                break;
            default:
                throw new LibraryException("Uncloud doesn’t know how to do that to mail.", "invalid");
        }

        if (!queue) return;
        Execute("""
            INSERT INTO actions(account, message, kind, target, gmail_id, places, created_at)
            VALUES ($account, $id, $kind, $target, $gmail, $places, $now)
            """, ("$account", account), ("$id", id), ("$kind", kind), ("$target", target), ("$gmail", (long?)gmailId),
            ("$places", JsonSerializer.Serialize(places)), ("$now", now.ToString("O")));
    }

    /// <summary>A Gmail message that isn't spam: labelled Inbox, and not Spam.</summary>
    private void NotSpamLabels(long id)
    {
        Execute("INSERT OR IGNORE INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", @"\Inbox"));
        Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", @"\Spam"));
    }

    /// <summary>
    /// Does what somebody asked to a message Uncloud took off the server, in the copy alone. Where it goes is where it
    /// was kept (<c>kept</c>): out of the inbox into Archive, into Junk and out, into another folder. Deleted, it goes
    /// into Uncloud's Trash for 30 days like anything else; put back, it's back where it was.
    /// </summary>
    private void ActKept(long id, string account, string file, bool gmail, string kind, string? target, List<MailPlace> places,
        DateTimeOffset now, Action<string, string> delete)
    {
        const string Inbox = @"\Inbox";
        void Leave(Func<MailPlace, bool> where)
        {
            foreach (var place in places.Where(where))
                Execute("DELETE FROM kept WHERE message = $id AND folder = $folder", ("$id", id), ("$folder", place.Folder));
        }
        void Enter(string? folder, string? role)
        {
            if (folder is not null)
                Execute("INSERT OR IGNORE INTO kept(message, folder, role) VALUES ($id, $folder, $role)",
                    ("$id", id), ("$folder", folder), ("$role", role));
        }
        switch (kind)
        {
            case MailActionKinds.Read or MailActionKinds.Unread or MailActionKinds.Flag or MailActionKinds.Unflag:
                var flag = kind is MailActionKinds.Read or MailActionKinds.Unread ? MessageFlags.Seen : MessageFlags.Flagged;
                Execute(kind is MailActionKinds.Read or MailActionKinds.Flag
                    ? "UPDATE messages SET flags = flags | $flag WHERE id = $id"
                    : "UPDATE messages SET flags = flags & ~$flag WHERE id = $id", ("$id", id), ("$flag", (long)flag));
                break;
            case MailActionKinds.Archive when gmail:
                Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", Inbox));
                break;
            case MailActionKinds.Archive:
                Leave(place => place.Role == MailRoles.Inbox);
                Enter(FolderFor(account, MailRoles.Archive), MailRoles.Archive);
                break;
            case MailActionKinds.Delete:
                Execute("UPDATE messages SET deleted_at = $now WHERE id = $id AND deleted_at IS NULL", ("$id", id), ("$now", now.ToString("O")));
                break;
            case MailActionKinds.Restore:
                Execute("UPDATE messages SET deleted_at = NULL, left_from = NULL WHERE id = $id", ("$id", id));
                break;
            case MailActionKinds.Spam:
                if (gmail) Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", Inbox));
                // On Gmail, Spam is out of All Mail; elsewhere, out of every folder but one of all mail.
                Leave(place => gmail ? place.Role != MailRoles.Junk : place.Role is not (MailRoles.Junk or MailRoles.All or MailRoles.Trash));
                Enter(FolderFor(account, MailRoles.Junk), MailRoles.Junk);
                break;
            case MailActionKinds.NotSpam:
                Leave(place => place.Role == MailRoles.Junk);
                if (gmail)
                {
                    // Its labels aren't read again once Uncloud keeps it, so Spam has to come off here or it never would.
                    NotSpamLabels(id);
                    Enter(FolderFor(account, MailRoles.All), MailRoles.All);
                }
                else Enter(FolderFor(account, MailRoles.Inbox) ?? "INBOX", MailRoles.Inbox);
                break;
            case MailActionKinds.Move:
                Leave(place => place.Folder != target && place.Role is not (MailRoles.All or MailRoles.Trash));
                Enter(target, Folders(account).FirstOrDefault(folder => folder.Name == target)?.Role);
                break;
            case MailActionKinds.Label:
                Execute("INSERT OR IGNORE INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", target));
                break;
            case MailActionKinds.Unlabel:
                Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", target));
                break;
            case MailActionKinds.Forget:
                delete(account, file);
                Execute("DELETE FROM search WHERE rowid = $id", ("$id", id));
                Execute("DELETE FROM messages WHERE id = $id", ("$id", id));
                break;
            default:
                throw new LibraryException("Uncloud doesn’t know how to do that to mail.", "invalid");
        }
    }

    /// <summary>Where the copy has read a message to be on the server.</summary>
    public IReadOnlyList<MailPlace> PlacesOf(long id) => Places(id);

    /// <summary>
    /// The message with this Message-ID, of this account's first where there's one, or null: how a draft finds what it
    /// answers again once the index has numbered everything afresh.
    /// </summary>
    public long? ByMessageId(string messageId, string? account)
    {
        using var command = Command("""
            SELECT id FROM messages WHERE message_id = $messageId
            ORDER BY account = $account DESC, deleted_at IS NOT NULL, id LIMIT 1
            """, ("$messageId", messageId), ("$account", account ?? ""));
        return command.ExecuteScalar() is long id ? id : null;
    }

    /// <summary>The message kept in this file of this account's copy, or null: what names a message with no Message-ID.</summary>
    public long? ByFile(string account, string file)
    {
        using var command = Command("SELECT id FROM messages WHERE account = $account AND file = $file LIMIT 1",
            ("$account", account), ("$file", file));
        return command.ExecuteScalar() is long id ? id : null;
    }

    /// <summary>A message's Message-ID, to find it by in a folder whose server didn't say where it put it.</summary>
    public string? MessageIdOf(long id)
    {
        using var command = Command("SELECT message_id FROM messages WHERE id = $id", ("$id", id));
        return command.ExecuteScalar() as string;
    }

    /// <summary>Where a message is on the server now, with what each folder is for and how it's numbered.</summary>
    private List<MailPlace> Places(long id)
    {
        using var command = Command("""
            SELECT l.folder, f.role, f.uid_validity, l.uid FROM locations l
            JOIN folders f ON f.account = l.account AND f.name = l.folder
            WHERE l.message = $id ORDER BY l.folder
            """, ("$id", id));
        using var reader = command.ExecuteReader();
        var places = new List<MailPlace>();
        while (reader.Read())
            places.Add(new MailPlace(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), (uint)reader.GetInt64(2),
                (uint)reader.GetInt64(3)));
        return places;
    }

    private void LeavePlaces(long id, IEnumerable<MailPlace> places)
    {
        foreach (var place in places)
            Execute("DELETE FROM locations WHERE message = $id AND folder = $folder AND uid = $uid",
                ("$id", id), ("$folder", place.Folder), ("$uid", (long)place.Uid));
    }

    /// <summary>What's waiting to be done at this account's provider, in the order it was asked for.</summary>
    public IReadOnlyList<PendingAction> Pending(string account)
    {
        using var command = Command("""
            SELECT id, message, kind, target, gmail_id, places, created_at FROM actions WHERE account = $account ORDER BY id
            """, ("$account", account));
        using var reader = command.ExecuteReader();
        var pending = new List<PendingAction>();
        while (reader.Read())
            pending.Add(new PendingAction(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : (ulong)reader.GetInt64(4),
                JsonSerializer.Deserialize<List<MailPlace>>(reader.GetString(5)) ?? [],
                DateTimeOffset.Parse(reader.GetString(6), System.Globalization.CultureInfo.InvariantCulture)));
        return pending;
    }

    /// <summary>Has a sent message, waiting in the account's outgoing folder under this name, filed in Sent at the next look.</summary>
    public void QueueFiling(string account, string file, DateTimeOffset now) =>
        Execute("""
            INSERT INTO actions(account, message, kind, target, places, created_at) VALUES ($account, 0, $kind, $file, '[]', $now)
            """, ("$account", account), ("$kind", MailActionKinds.File), ("$file", file), ("$now", now.ToString("O")));

    /// <summary>Whether the account's provider files a copy of what's sent itself; null until a send has found out.</summary>
    public bool? KeepsSent(string account) =>
        Scalar("SELECT keeps_sent FROM sending WHERE account = $account", ("$account", account)) is { } keeps ? keeps != 0 : null;

    public void SetKeepsSent(string account, bool keeps) =>
        Execute("""
            INSERT INTO sending(account, keeps_sent) VALUES ($account, $keeps)
            ON CONFLICT(account) DO UPDATE SET keeps_sent = excluded.keeps_sent
            """, ("$account", account), ("$keeps", keeps ? 1 : 0));

    /// <summary>Whether the account is Gmail, as its copy last found.</summary>
    public bool IsGmail(string account) => Scalar("SELECT gmail FROM accounts WHERE account = $account", ("$account", account)) is 1;

    /// <summary>Done at the provider, or given up on: what the copy reads from there counts for the message again.</summary>
    public void Finished(long action) => Execute("DELETE FROM actions WHERE id = $id", ("$id", action));

    /// <summary>
    /// The provider has moved this message to Junk, and the spam action is done. The Junk place is written in the same
    /// step as dropping the action: All Mail keeps a waiting spam action out, and would take the message back in the
    /// gap before Junk is read — including one left nowhere, which All Mail otherwise holds. A UID already taken by
    /// another message is left as it is. Where the new UID couldn't be learned, only the action is dropped.
    /// </summary>
    public void SpamFinished(string account, long message, long action, IReadOnlyList<MailPlace> places)
    {
        using var transaction = Begin();
        foreach (var place in places)
        {
            if (place.Role != MailRoles.Junk) continue;
            Execute("""
                INSERT OR IGNORE INTO locations(account, folder, uid, message)
                VALUES ($account, $folder, $uid, $id)
                """,
                ("$account", account), ("$folder", place.Folder), ("$uid", (long)place.Uid), ("$id", message));
        }
        Finished(action);
        transaction.Commit();
    }

    /// <summary>
    /// Where a message is after an action, for whatever is still waiting on it. A look that stops before it gets there,
    /// or one the provider refuses, would otherwise do the next where the message no longer is.
    /// </summary>
    public void Carry(long message, IReadOnlyList<MailPlace> places) =>
        Execute("UPDATE actions SET places = $places WHERE message = $message",
            ("$message", message), ("$places", JsonSerializer.Serialize(places)));

    /// <summary>
    /// Has these folders read through again at the next look, as after the provider refused something: anything taken
    /// away from them in the copy ahead of the provider is found where it still is.
    /// </summary>
    public void ReadAgain(string account, IEnumerable<string> folders)
    {
        foreach (var folder in folders.Distinct())
            Execute("UPDATE folders SET last_uid = 0 WHERE account = $account AND name = $name", ("$account", account), ("$name", folder));
    }
}
