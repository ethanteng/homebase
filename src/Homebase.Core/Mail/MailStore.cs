using System.Globalization;
using System.Text.RegularExpressions;
using MailKit;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Mail;

/// <summary>What a folder is for, from the marks in the folder list or else its name.</summary>
public static class MailRoles
{
    public const string Inbox = "inbox";
    public const string Sent = "sent";
    public const string Drafts = "drafts";
    public const string Junk = "junk";
    public const string Trash = "trash";
    public const string Archive = "archive";
    public const string All = "all";

    public static string? Of(IMailFolder folder)
    {
        if (folder.Attributes.HasFlag(FolderAttributes.Inbox) || folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase))
            return Inbox;
        if (folder.Attributes.HasFlag(FolderAttributes.All)) return All;
        if (folder.Attributes.HasFlag(FolderAttributes.Sent)) return Sent;
        if (folder.Attributes.HasFlag(FolderAttributes.Drafts)) return Drafts;
        if (folder.Attributes.HasFlag(FolderAttributes.Junk)) return Junk;
        if (folder.Attributes.HasFlag(FolderAttributes.Trash)) return Trash;
        if (folder.Attributes.HasFlag(FolderAttributes.Archive)) return Archive;
        return ByName(folder.Name);
    }

    /// <summary>For servers that don't mark their folders: the names mail programs have long used.</summary>
    public static string? ByName(string name) => name.Trim().ToLowerInvariant() switch
    {
        "sent" or "sent items" or "sent messages" or "sent mail" => Sent,
        "drafts" or "draft" => Drafts,
        "junk" or "spam" or "junk e-mail" or "junk email" or "junk mail" or "bulk mail" => Junk,
        "trash" or "deleted items" or "deleted messages" or "bin" => Trash,
        "archive" or "archives" => Archive,
        _ => null,
    };
}

/// <summary>A folder as the copy knows it: how far its details have been read, and under which UIDVALIDITY.</summary>
internal sealed record StoredFolder(string Name, string? Role, uint UidValidity, uint LastUid, ulong HighestModSeq);

/// <summary>A message's details, as read from the server before its body is.</summary>
internal sealed record MessageDetails(
    uint Uid,
    string? MessageId,
    string? InReplyTo,
    ulong? GmailId,
    ulong? GmailThread,
    string? Subject,
    string? Sender,
    string? Recipients,
    DateTimeOffset? SentAt,
    DateTimeOffset ReceivedAt,
    long Size,
    MessageFlags Flags,
    string? Keywords,
    IReadOnlyList<string>? Labels);

/// <summary>A message waiting for its body, and where it can be fetched from.</summary>
internal sealed record WaitingMessage(long Id, string File, string Folder, uint Uid, long Size);

/// <summary>
/// One person's copy of their mail, beside their files: every message exactly as it was downloaded, one .eml file
/// each under <c>.mail/&lt;account id&gt;/messages</c>, and <c>.mail/index.db</c> beside them for lists, labels and
/// search. The messages are the source of truth. The index can be thrown away: the copy reads every folder's details
/// again and finds the files it already has, so nothing is downloaded twice.
/// </summary>
public sealed partial class MailStore
{
    public const string DirectoryName = ".mail";
    public const string IndexName = "index.db";

    private readonly string _root;

    public MailStore(string userRoot)
    {
        PathPolicy.Resolve(userRoot, "");
        _root = Path.Combine(userRoot, DirectoryName);
    }

    public string Root => _root;

    /// <summary>Where one account's messages are kept, made if need be. Nothing on the way is a link.</summary>
    public string MessagesOf(string accountId)
    {
        if (!MailAccount.IsId(accountId)) throw new LibraryException("There’s no such mail account.", "not_found");
        var account = Path.Combine(Prepare(), accountId);
        PathPolicy.RejectLink(account);
        var messages = Path.Combine(account, "messages");
        PathPolicy.RejectLink(messages);
        Directory.CreateDirectory(messages);
        return messages;
    }

    /// <summary>The file a message is kept in. Its name is one the copy chose, never one a server or request gave.</summary>
    public string FileOf(string accountId, string file)
    {
        if (!FileName().IsMatch(file)) throw new LibraryException("There’s no such message.", "not_found");
        var path = Path.Combine(MessagesOf(accountId), file + ".eml");
        PathPolicy.RejectLink(path);
        return path;
    }

    /// <summary>Throws away one account's copy: its messages and everything the index says about it.</summary>
    public void Delete(string accountId)
    {
        if (!MailAccount.IsId(accountId)) return;
        using (var index = OpenIndex())
            index.Forget(accountId);
        var folder = Path.Combine(_root, accountId);
        if (Directory.Exists(folder))
        {
            PathPolicy.RejectLink(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Puts back in the index every message of this account kept here that it doesn't know of, read from its file
    /// alone: after the index was thrown away, or the host was put back from a backup, which leaves the index out. A
    /// connected account's copy then finds where each is on the server; one of an account no longer connected is
    /// searchable again, though its flags and labels, which only the server knew, are gone. Returns how many.
    /// </summary>
    public async Task<int> RebuildAsync(string accountId, CancellationToken cancellationToken)
    {
        if (!MailAccount.IsId(accountId)) return 0;
        var directory = Path.Combine(_root, accountId, "messages");
        if (!Directory.Exists(directory)) return 0;
        PathPolicy.RejectLink(Path.Combine(_root, accountId));
        PathPolicy.RejectLink(directory);
        using var index = OpenIndex();
        var known = index.Files(accountId);
        var restored = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.eml"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.GetFileNameWithoutExtension(path);
            if (!FileName().IsMatch(file) || known.Contains(file) || new FileInfo(path).LinkTarget is not null) continue;
            var (details, body, attachments) = await MailText.ReadAllAsync(path, cancellationToken);
            // Gmail's own id is in the name the copy gave the file, and is how the copy will know it again.
            ulong? gmail = file.StartsWith('g') && ulong.TryParse(file[1..], System.Globalization.NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var id) ? id : null;
            details ??= new MessageDetails(0, null, null, null, null, null, null, null, null, File.GetLastWriteTimeUtc(path),
                new FileInfo(path).Length, MessageFlags.None, null, null);
            if (index.Restore(accountId, file, details with { GmailId = gmail, GmailThread = null }, body, attachments)) restored++;
        }
        return restored;
    }

    internal MailIndex OpenIndex()
    {
        var directory = Prepare();
        foreach (var name in new[] { IndexName, IndexName + "-wal", IndexName + "-shm", IndexName + "-journal" })
            PathPolicy.RejectLink(Path.Combine(directory, name));
        return new MailIndex(Path.Combine(directory, IndexName));
    }

    private string Prepare()
    {
        PathPolicy.RejectLink(_root);
        Directory.CreateDirectory(_root);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return _root;
    }

    [GeneratedRegex("^[a-z0-9-]{1,80}$")]
    private static partial Regex FileName();
}

/// <summary>
/// The index of one person's copy, across all their accounts. Every message has a row, made when its details are
/// read; its places on the server (folder and UID) are rows of their own, since one message can be in several.
/// </summary>
internal sealed class MailIndex : IDisposable
{
    private readonly SqliteConnection _connection;

    public MailIndex(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA foreign_keys = ON;
                CREATE TABLE IF NOT EXISTS folders (
                    account TEXT NOT NULL, name TEXT NOT NULL, role TEXT,
                    uid_validity INTEGER NOT NULL DEFAULT 0, last_uid INTEGER NOT NULL DEFAULT 0,
                    highest_modseq INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (account, name)
                );
                CREATE TABLE IF NOT EXISTS messages (
                    id INTEGER PRIMARY KEY,
                    account TEXT NOT NULL, file TEXT NOT NULL, downloaded INTEGER NOT NULL DEFAULT 0,
                    message_id TEXT, in_reply_to TEXT, gmail_id INTEGER, gmail_thread INTEGER,
                    subject TEXT, sender TEXT, recipients TEXT, sent_at TEXT, received_at TEXT NOT NULL,
                    size INTEGER NOT NULL DEFAULT 0, flags INTEGER NOT NULL DEFAULT 0, keywords TEXT,
                    deleted_at TEXT, left_from TEXT,
                    UNIQUE (account, file)
                );
                CREATE INDEX IF NOT EXISTS ix_messages_message_id ON messages(account, message_id);
                CREATE INDEX IF NOT EXISTS ix_messages_gmail ON messages(account, gmail_id);
                CREATE INDEX IF NOT EXISTS ix_messages_waiting ON messages(account, downloaded, received_at);
                CREATE INDEX IF NOT EXISTS ix_messages_deleted ON messages(deleted_at);
                -- Where each message is on the server. Tracked by UID within its folder, never by counting.
                CREATE TABLE IF NOT EXISTS locations (
                    account TEXT NOT NULL, folder TEXT NOT NULL, uid INTEGER NOT NULL,
                    message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
                    PRIMARY KEY (account, folder, uid)
                );
                CREATE INDEX IF NOT EXISTS ix_locations_message ON locations(message);
                -- Gmail's labels, read from its own label data rather than from 78 folders of duplicates.
                CREATE TABLE IF NOT EXISTS labels (
                    message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
                    label TEXT NOT NULL,
                    PRIMARY KEY (message, label)
                );
                -- What has been downloaded from each Gmail account today, and when copying may carry on.
                CREATE TABLE IF NOT EXISTS allowance (
                    account TEXT PRIMARY KEY, day TEXT NOT NULL, bytes INTEGER NOT NULL, paused_until TEXT
                );
                CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(
                    sender, recipients, subject, body, attachments, tokenize = 'unicode61 remove_diacritics 2'
                );
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>
    /// A write, begun as one (BEGIN IMMEDIATE): each of a person's accounts writes to this index from its own copy, and
    /// a transaction that read first and wrote later could find another had written in between and fail outright.
    /// </summary>
    public SqliteTransaction Begin() => _connection.BeginTransaction(deferred: false);

    public IReadOnlyList<StoredFolder> Folders(string account)
    {
        using var command = Command("SELECT name, role, uid_validity, last_uid, highest_modseq FROM folders WHERE account = $account",
            ("$account", account));
        using var reader = command.ExecuteReader();
        var folders = new List<StoredFolder>();
        while (reader.Read())
            folders.Add(new StoredFolder(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                (uint)reader.GetInt64(2), (uint)reader.GetInt64(3), (ulong)reader.GetInt64(4)));
        return folders;
    }

    public StoredFolder? Folder(string account, string name) =>
        Folders(account).FirstOrDefault(folder => folder.Name == name);

    /// <summary>The account's folders as the server lists them now. One no longer there takes its places with it.</summary>
    public void SetFolders(string account, IReadOnlyList<(string Name, string? Role)> folders)
    {
        using var transaction = Begin();
        foreach (var (name, role) in folders)
            Execute("""
                INSERT INTO folders(account, name, role) VALUES ($account, $name, $role)
                ON CONFLICT(account, name) DO UPDATE SET role = excluded.role
                """, ("$account", account), ("$name", name), ("$role", role));
        var keep = folders.Select(folder => folder.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in Folders(account).Where(folder => !keep.Contains(folder.Name)))
        {
            Execute("""
                UPDATE messages SET left_from = $role
                WHERE id IN (SELECT message FROM locations WHERE account = $account AND folder = $name)
                """, ("$account", account), ("$name", gone.Name), ("$role", gone.Role ?? ""));
            Execute("DELETE FROM locations WHERE account = $account AND folder = $name", ("$account", account), ("$name", gone.Name));
            Execute("DELETE FROM folders WHERE account = $account AND name = $name", ("$account", account), ("$name", gone.Name));
        }
        transaction.Commit();
    }

    public void SetFolderState(string account, string name, uint uidValidity, uint lastUid, ulong highestModSeq) =>
        Execute("""
            UPDATE folders SET uid_validity = $validity, last_uid = $last, highest_modseq = $modseq
            WHERE account = $account AND name = $name
            """, ("$account", account), ("$name", name), ("$validity", (long)uidValidity), ("$last", (long)lastUid),
            ("$modseq", (long)highestModSeq));

    /// <summary>Forgets where the folder's messages were, after the server numbered it afresh. The messages stay.</summary>
    public void ForgetPlaces(string account, string folder) =>
        Execute("DELETE FROM locations WHERE account = $account AND folder = $folder", ("$account", account), ("$folder", folder));

    /// <summary>The names of the files the index knows for this account.</summary>
    public HashSet<string> Files(string account)
    {
        using var command = Command("SELECT file FROM messages WHERE account = $account", ("$account", account));
        using var reader = command.ExecuteReader();
        var files = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) files.Add(reader.GetString(0));
        return files;
    }

    /// <summary>A message read back from its file: whole, searchable, and nowhere on the server until the copy finds it.</summary>
    public bool Restore(string account, string file, MessageDetails details, string body, string attachments)
    {
        var id = Scalar("""
            INSERT INTO messages(account, file, downloaded, message_id, in_reply_to, gmail_id, subject, sender, recipients,
                sent_at, received_at, size, flags)
            VALUES ($account, $file, 1, $mid, $reply, $gmail, $subject, $sender, $recipients, $sent, $received, $size, 0)
            ON CONFLICT(account, file) DO NOTHING
            RETURNING id
            """,
            ("$account", account), ("$file", file), ("$mid", details.MessageId), ("$reply", details.InReplyTo),
            ("$gmail", (long?)details.GmailId), ("$subject", details.Subject), ("$sender", details.Sender),
            ("$recipients", details.Recipients), ("$sent", details.SentAt?.ToString("O")),
            ("$received", details.ReceivedAt.ToString("O")), ("$size", details.Size));
        if (id is null) return false;
        Execute("INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments) VALUES ($id, $sender, $recipients, $subject, $body, $attachments)",
            ("$id", id), ("$sender", details.Sender), ("$recipients", details.Recipients), ("$subject", details.Subject),
            ("$body", body), ("$attachments", attachments));
        return true;
    }

    /// <summary>The UIDs this folder's messages are known by.</summary>
    public HashSet<uint> Uids(string account, string folder)
    {
        using var command = Command("SELECT uid FROM locations WHERE account = $account AND folder = $folder",
            ("$account", account), ("$folder", folder));
        using var reader = command.ExecuteReader();
        var uids = new HashSet<uint>();
        while (reader.Read()) uids.Add((uint)reader.GetInt64(0));
        return uids;
    }

    /// <summary>
    /// Records a message's details at its place in a folder. The same message found again, in another folder or under
    /// a new UID, is the row already there: by Gmail's own id on Gmail, by its Message-ID elsewhere. Returns its id.
    /// With <paramref name="linkOnly"/> (Trash), only a message already known is recorded, and 0 is returned otherwise.
    /// </summary>
    public long Record(string account, string folder, uint uidValidity, MessageDetails details, bool linkOnly = false)
    {
        long? existing = null;
        if (details.GmailId is { } gmailId)
            existing = Scalar("SELECT id FROM messages WHERE account = $account AND gmail_id = $gmail LIMIT 1",
                ("$account", account), ("$gmail", (long)gmailId));
        else if (details.MessageId is { Length: > 0 } messageId)
            existing = Scalar("SELECT id FROM messages WHERE account = $account AND message_id = $mid ORDER BY id LIMIT 1",
                ("$account", account), ("$mid", messageId));
        var file = details.GmailId is { } gmail
            ? $"g{gmail:x}"
            : $"{Token(folder)}-{uidValidity}-{details.Uid}";
        // Seen before at this very place (the index was rebuilt, say, for a message with no Message-ID).
        existing ??= Scalar("SELECT id FROM messages WHERE account = $account AND file = $file", ("$account", account), ("$file", file));
        if (existing is null && linkOnly) return 0;

        long id;
        if (existing is { } found)
        {
            // Wherever it was before, it's somewhere now, so where it last left from no longer says how it went.
            id = found;
            Execute("UPDATE messages SET flags = $flags, keywords = $keywords, left_from = NULL WHERE id = $id",
                ("$id", id), ("$flags", (long)details.Flags), ("$keywords", details.Keywords));
        }
        else
        {
            id = Scalar("""
                INSERT INTO messages(account, file, message_id, in_reply_to, gmail_id, gmail_thread, subject, sender,
                    recipients, sent_at, received_at, size, flags, keywords)
                VALUES ($account, $file, $mid, $reply, $gmail, $thread, $subject, $sender, $recipients, $sent, $received,
                    $size, $flags, $keywords)
                RETURNING id
                """,
                ("$account", account), ("$file", file), ("$mid", details.MessageId), ("$reply", details.InReplyTo),
                ("$gmail", (long?)details.GmailId), ("$thread", (long?)details.GmailThread), ("$subject", details.Subject),
                ("$sender", details.Sender), ("$recipients", details.Recipients), ("$sent", details.SentAt?.ToString("O")),
                ("$received", details.ReceivedAt.ToString("O")), ("$size", details.Size), ("$flags", (long)details.Flags),
                ("$keywords", details.Keywords))!.Value;
            Execute("INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments) VALUES ($id, $sender, $recipients, $subject, '', '')",
                ("$id", id), ("$sender", details.Sender), ("$recipients", details.Recipients), ("$subject", details.Subject));
        }

        Execute("INSERT OR REPLACE INTO locations(account, folder, uid, message) VALUES ($account, $folder, $uid, $id)",
            ("$account", account), ("$folder", folder), ("$uid", (long)details.Uid), ("$id", id));
        if (details.Labels is { } labels)
        {
            Execute("DELETE FROM labels WHERE message = $id", ("$id", id));
            foreach (var label in labels.Distinct())
                Execute("INSERT INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", label));
        }
        return id;
    }

    /// <summary>
    /// Messages without their bodies yet, newest first, each with one place it can be fetched from, leaving out those
    /// <paramref name="passedOver"/> names: asked for already in this look, and not given.
    /// </summary>
    public IReadOnlyList<WaitingMessage> Waiting(string account, int count, IReadOnlyCollection<string> from,
        IReadOnlySet<long>? passedOver = null)
    {
        passedOver ??= new HashSet<long>();
        using var command = Command($"""
            SELECT m.id, m.file, l.folder, l.uid, m.size FROM messages m
            JOIN locations l ON l.message = m.id AND l.account = m.account
            WHERE m.account = $account AND m.downloaded = 0 AND m.deleted_at IS NULL
              AND l.folder IN ({string.Join(", ", from.Select((_, index) => $"$f{index}"))})
            GROUP BY m.id
            ORDER BY m.received_at DESC, m.id DESC
            LIMIT $count
            """, [("$account", account), ("$count", count + passedOver.Count), .. from.Select((name, index) => ($"$f{index}", (object?)name))]);
        using var reader = command.ExecuteReader();
        var waiting = new List<WaitingMessage>();
        while (reader.Read() && waiting.Count < count)
        {
            if (passedOver.Contains(reader.GetInt64(0))) continue;
            waiting.Add(new WaitingMessage(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), (uint)reader.GetInt64(3),
                reader.GetInt64(4)));
        }
        return waiting;
    }

    /// <summary>The message's body is in its file now: what it says joins the search, and its size is known if it wasn't.</summary>
    public void Downloaded(long id, string body, string attachments, long length)
    {
        Execute("UPDATE messages SET downloaded = 1, size = CASE WHEN size > 0 THEN size ELSE $length END WHERE id = $id",
            ("$id", id), ("$length", length));
        Execute("""
            INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments)
            SELECT id, sender, recipients, subject, $body, $attachments FROM messages WHERE id = $id
            """, ("$id", id), ("$body", body), ("$attachments", attachments));
    }

    /// <summary>How many of the account's messages the copy knows of, how many it has whole, and how many are in its Trash.</summary>
    public (long Messages, long Downloaded, long Bytes, long Deleted) Counts(string account)
    {
        using var command = Command("""
            SELECT COALESCE(SUM(deleted_at IS NULL), 0), COALESCE(SUM(downloaded AND deleted_at IS NULL), 0),
                   COALESCE(SUM(CASE WHEN downloaded = 1 AND deleted_at IS NULL THEN size ELSE 0 END), 0),
                   COALESCE(SUM(deleted_at IS NOT NULL), 0)
            FROM messages WHERE account = $account
            """, ("$account", account));
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    /// <summary>A message by its Message-ID: its file, whether it's whole, its flags, and when it went into Trash.</summary>
    internal (long Id, string File, bool Downloaded, MessageFlags Flags, DateTimeOffset? DeletedAt)? Find(string account, string messageId)
    {
        using var command = Command("""
            SELECT id, file, downloaded, flags, deleted_at FROM messages WHERE account = $account AND message_id = $mid
            ORDER BY id LIMIT 1
            """, ("$account", account), ("$mid", messageId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2) == 1, (MessageFlags)reader.GetInt64(3),
            reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture));
    }

    /// <summary>A known message's flags, and Gmail's labels when they're given, as the server says they are now.</summary>
    public void UpdateFlags(string account, string folder, uint uid, MessageFlags flags, string? keywords, IReadOnlyList<string>? labels)
    {
        var id = Scalar("SELECT message FROM locations WHERE account = $account AND folder = $folder AND uid = $uid",
            ("$account", account), ("$folder", folder), ("$uid", (long)uid));
        if (id is null) return;
        Execute("UPDATE messages SET flags = $flags, keywords = $keywords WHERE id = $id",
            ("$id", id), ("$flags", (long)flags), ("$keywords", keywords));
        if (labels is null) return;
        Execute("DELETE FROM labels WHERE message = $id", ("$id", id));
        foreach (var label in labels.Distinct())
            Execute("INSERT INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", label));
    }

    /// <summary>
    /// The server no longer has these UIDs in this folder. Their messages remember what the folder was for: one that's
    /// now nowhere, and was last in Junk, was cleared by the provider rather than deleted by anybody.
    /// </summary>
    public void RemovePlaces(string account, string folder, string? role, IEnumerable<uint> uids)
    {
        using var transaction = Begin();
        foreach (var uid in uids)
        {
            Execute("""
                UPDATE messages SET left_from = $role
                WHERE id = (SELECT message FROM locations WHERE account = $account AND folder = $folder AND uid = $uid)
                """, ("$account", account), ("$folder", folder), ("$uid", (long)uid), ("$role", role ?? ""));
            Execute("DELETE FROM locations WHERE account = $account AND folder = $folder AND uid = $uid",
                ("$account", account), ("$folder", folder), ("$uid", (long)uid));
        }
        transaction.Commit();
    }

    /// <summary>
    /// Settles what's deleted, after every followed folder has been read. A message no longer in any followed folder
    /// but Trash goes into Uncloud's Trash, from now; one back in a folder at the provider comes back out; and one the
    /// provider cleared from Junk by itself goes at the next look, without waiting out the 30 days. Not at this one:
    /// a message moved out of Junk while the folders were being read one after another would look cleared until its
    /// new folder is read again. Returns the files of the messages that went for good, which <paramref name="delete"/>
    /// deletes before they leave the index: stopped in between, the next settling finds them again and finishes.
    /// </summary>
    public IReadOnlyList<string> Settle(string account, DateTimeOffset now, Action<string>? delete = null)
    {
        // Somewhere other than Trash. A folder of all mail counts only while the message isn't also in Trash: on servers
        // whose All Mail holds Trash too (Proton's does), a message moved to Trash is still in All Mail.
        const string Live = """
            (EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                     WHERE l.message = messages.id AND IFNULL(f.role, '') NOT IN ('trash', 'all'))
             OR (EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                         WHERE l.message = messages.id AND f.role = 'all')
                 AND NOT EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                                 WHERE l.message = messages.id AND f.role = 'trash')))
            """;
        using var transaction = Begin();
        // Still somewhere followed, so it isn't "last seen leaving Junk": that only means the provider cleared it once
        // it's nowhere. Clearing this for a message that was never marked deleted matters too, or a later renumbering
        // of its remaining folder would take it for cleared spam.
        Execute($"""
            UPDATE messages SET deleted_at = NULL, left_from = NULL
            WHERE account = $account AND {Live} AND (deleted_at IS NOT NULL OR left_from IS NOT NULL)
            """, ("$account", account));
        var cleared = Remove(delete, """
            account = $account AND deleted_at IS NOT NULL AND left_from = 'junk'
            AND NOT EXISTS (SELECT 1 FROM locations l WHERE l.message = messages.id)
            """, ("$account", account));
        Execute($"UPDATE messages SET deleted_at = $now WHERE account = $account AND deleted_at IS NULL AND NOT {Live}",
            ("$account", account), ("$now", now.ToString("O")));
        transaction.Commit();
        return cleared;
    }

    /// <summary>
    /// Gmail messages last seen in Junk and now nowhere the copy follows, which the next settling would take for spam
    /// Gmail cleared by itself: their ids here and Gmail's own.
    /// </summary>
    public IReadOnlyList<(long Id, ulong GmailId)> ClearedSpam(string account)
    {
        using var command = Command("""
            SELECT id, gmail_id FROM messages
            WHERE account = $account AND deleted_at IS NOT NULL AND left_from = 'junk' AND gmail_id IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM locations l WHERE l.message = messages.id)
            """, ("$account", account));
        using var reader = command.ExecuteReader();
        var found = new List<(long, ulong)>();
        while (reader.Read()) found.Add((reader.GetInt64(0), (ulong)reader.GetInt64(1)));
        return found;
    }

    /// <summary>Says where these messages went when they left, found out some other way than following that folder.</summary>
    public void LeftFrom(IEnumerable<long> ids, string role)
    {
        foreach (var id in ids) Execute("UPDATE messages SET left_from = $role WHERE id = $id", ("$id", id), ("$role", role));
    }

    /// <summary>
    /// Forgets the messages that have been in Uncloud's Trash since before then. Their files are deleted by
    /// <paramref name="delete"/> before they leave the index, so a stop in between leaves nothing a rebuild would
    /// bring back. Returns the files.
    /// </summary>
    public IReadOnlyList<string> Expire(string account, DateTimeOffset before, Action<string>? delete = null)
    {
        using var transaction = Begin();
        var files = Remove(delete, "account = $account AND deleted_at IS NOT NULL AND deleted_at < $before",
            ("$account", account), ("$before", before.ToString("O")));
        transaction.Commit();
        return files;
    }

    private List<string> Remove(Action<string>? delete, string where, params (string Name, object? Value)[] parameters)
    {
        var files = new List<string>();
        var ids = new List<long>();
        using (var command = Command($"SELECT id, file FROM messages WHERE {where}", parameters))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(reader.GetInt64(0));
                files.Add(reader.GetString(1));
            }
        }
        // The files first: a row whose file is gone is found again and finished; a file whose row is gone would come back.
        foreach (var file in files) delete?.Invoke(file);
        foreach (var id in ids)
        {
            Execute("DELETE FROM search WHERE rowid = $id", ("$id", id));
            Execute("DELETE FROM messages WHERE id = $id", ("$id", id));
        }
        return files;
    }

    /// <summary>The ids of the messages whose sender, recipients, subject, text or attachment names match, newest first.</summary>
    public IReadOnlyList<long> Search(string query, int limit = 50)
    {
        // Each word is looked for as typed, so nothing in it is read as FTS5's own syntax.
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => "\"" + word.Replace("\"", "\"\"") + "\"");
        var match = string.Join(" ", words);
        if (match.Length == 0) return [];
        using var command = Command("""
            SELECT m.id FROM search s JOIN messages m ON m.id = s.rowid
            WHERE search MATCH $match AND m.deleted_at IS NULL
            ORDER BY m.received_at DESC LIMIT $limit
            """, ("$match", match), ("$limit", limit));
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>The labels Gmail gave a message.</summary>
    public IReadOnlyList<string> Labels(long id)
    {
        using var command = Command("SELECT label FROM labels WHERE message = $id ORDER BY label", ("$id", id));
        using var reader = command.ExecuteReader();
        var labels = new List<string>();
        while (reader.Read()) labels.Add(reader.GetString(0));
        return labels;
    }

    /// <summary>Bytes downloaded from the account so far on this day, and until when copying is paused, if it is.</summary>
    public (long Bytes, DateTimeOffset? PausedUntil) Allowance(string account, string day)
    {
        using var command = Command("SELECT day, bytes, paused_until FROM allowance WHERE account = $account", ("$account", account));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return (0, null);
        var paused = reader.IsDBNull(2) ? (DateTimeOffset?)null : DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
        return (reader.GetString(0) == day ? reader.GetInt64(1) : 0, paused);
    }

    public void Spent(string account, string day, long bytes) =>
        Execute("""
            INSERT INTO allowance(account, day, bytes) VALUES ($account, $day, $bytes)
            ON CONFLICT(account) DO UPDATE SET
                bytes = CASE WHEN allowance.day = excluded.day THEN allowance.bytes + excluded.bytes ELSE excluded.bytes END,
                day = excluded.day
            """, ("$account", account), ("$day", day), ("$bytes", bytes));

    public void Pause(string account, string day, DateTimeOffset? until) =>
        Execute("""
            INSERT INTO allowance(account, day, bytes, paused_until) VALUES ($account, $day, 0, $until)
            ON CONFLICT(account) DO UPDATE SET paused_until = excluded.paused_until
            """, ("$account", account), ("$day", day), ("$until", until?.ToString("O")));

    /// <summary>Everything the index says about one account.</summary>
    public void Forget(string account)
    {
        using var transaction = Begin();
        Execute("DELETE FROM search WHERE rowid IN (SELECT id FROM messages WHERE account = $account)", ("$account", account));
        Execute("DELETE FROM messages WHERE account = $account", ("$account", account));
        Execute("DELETE FROM locations WHERE account = $account", ("$account", account));
        Execute("DELETE FROM folders WHERE account = $account", ("$account", account));
        Execute("DELETE FROM allowance WHERE account = $account", ("$account", account));
        transaction.Commit();
    }

    /// <summary>A short, stable stand-in for a folder's name in a file name, since names can hold anything.</summary>
    private static string Token(string folder) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder)))[..8];

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }

    private long? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;
    }
}
