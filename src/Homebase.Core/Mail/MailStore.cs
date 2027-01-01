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
/// <param name="Recipients">Who it's to.</param>
/// <param name="Cc">Who else it was sent to, kept apart so a message not yet downloaded says which is which.</param>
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
    IReadOnlyList<string>? Labels,
    string? Cc = null)
{
    /// <summary>Everybody it was sent to, as search finds them.</summary>
    public string? Everybody => (Recipients, Cc) switch
    {
        (null, var cc) => cc,
        (var to, null) => to,
        var (to, cc) => $"{to}, {cc}",
    };
}

/// <summary>
/// A message waiting for its body, and where it can be fetched from. <paramref name="Received"/> is when it arrived, in
/// milliseconds since 1970 in UTC.
/// </summary>
internal sealed record WaitingMessage(long Id, string File, string Folder, uint Uid, long Size, long Received);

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

    /// <summary>Whether anything of this account's is kept here: in the index, or its files alone.</summary>
    public bool Keeps(string accountId)
    {
        if (!MailAccount.IsId(accountId)) return false;
        if (Directory.Exists(Path.Combine(Prepare(), accountId))) return true;
        using var index = OpenIndex();
        return index.Accounts().Any(account => account.Account == accountId);
    }

    /// <summary>
    /// Throws away one account's copy: its messages and everything the index says about it. Its files go first, so a copy
    /// whose files can't all be deleted is still listed, and can be deleted again.
    /// </summary>
    public void Delete(string accountId)
    {
        if (!MailAccount.IsId(accountId)) return;
        // Checked before anything is deleted: were .mail itself a link, the account's folder would be somewhere else's.
        var folder = Path.Combine(Prepare(), accountId);
        if (Directory.Exists(folder))
        {
            PathPolicy.RejectLink(folder);
            Directory.Delete(folder, recursive: true);
        }
        using var index = OpenIndex();
        index.Forget(accountId);
    }

    /// <summary>
    /// Puts back in the index every message of this account kept here that it doesn't know of, read from its file
    /// alone: after the index was thrown away, or the host was put back from a backup, which leaves the index out. A
    /// connected account's copy then finds where each is on the server; one of an account no longer connected is
    /// searchable again, though its flags and labels, which only the server knew, are gone. One the account's list
    /// names as one Uncloud may have taken off the server is kept, with the mailboxes, labels and flags the list gives,
    /// until the copy's next look finds whether it's still there (MailRemoval.cs). Returns how many.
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
        // What Uncloud may have taken off the server, which the server's having nothing of mustn't send to Trash.
        var listed = RemovalEntries(accountId);
        var restored = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.eml"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.GetFileNameWithoutExtension(path);
            if (!FileName().IsMatch(file) || known.Contains(file) || new FileInfo(path).LinkTarget is not null) continue;
            var read = await MailText.ReadAsync(path, cancellationToken);
            // Gmail's own id is in the name the copy gave the file, and is how the copy will know it again.
            ulong? gmail = file.StartsWith('g') && ulong.TryParse(file[1..], System.Globalization.NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var id) ? id : null;
            var details = read.Details ?? new MessageDetails(0, null, null, null, null, null, null, null, null,
                File.GetLastWriteTimeUtc(path), new FileInfo(path).Length, MessageFlags.None, null, null);
            if (index.Restore(accountId, file, details with { GmailId = gmail, GmailThread = null }, read.Body, read.Attachments,
                    read.References, listed.GetValueOrDefault(file)))
                restored++;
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
internal sealed partial class MailIndex : IDisposable
{
    private readonly SqliteConnection _connection;

    /// <summary>
    /// The index's layout. 2 added conversations, the time to sort by, and the record of what changed; 3, what Uncloud
    /// takes off the server and keeps (MailRemoval.cs); 4, the order All Mail is read in, newest first, for every account
    /// together and each on its own, and a change told of when mail marked as junk waits for the provider; 5, what Gmail's
    /// messages answer, so one that answers a message Uncloud took off Gmail joins its conversation.
    /// </summary>
    private const int Version = 5;

    public MailIndex(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _connection.Open();
            Execute(Schema);
            if ((Scalar("PRAGMA user_version") ?? 0) < Version) Upgrade();
            // messages gained came after the table first shipped in this layout. What's there by then isn't new.
            if (Scalar("SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name = 'came'") == 0)
            {
                using var transaction = Begin();
                if (Scalar("SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name = 'came'") == 0)
                    Execute("ALTER TABLE messages ADD COLUMN came INTEGER NOT NULL DEFAULT 0");
                transaction.Commit();
            }
            // sent_as gained seen_from after the table first shipped in this layout. A copy opened from then gets the
            // column; one made with it already has it.
            if (Scalar("SELECT COUNT(*) FROM pragma_table_info('sent_as') WHERE name = 'seen_from'") == 0)
            {
                using var transaction = Begin();
                if (Scalar("SELECT COUNT(*) FROM pragma_table_info('sent_as') WHERE name = 'seen_from'") == 0)
                    Execute("ALTER TABLE sent_as ADD COLUMN seen_from TEXT");
                transaction.Commit();
            }
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    private const string Schema = """
        PRAGMA journal_mode = WAL;
        PRAGMA foreign_keys = ON;
        CREATE TABLE IF NOT EXISTS folders (
            account TEXT NOT NULL, name TEXT NOT NULL, role TEXT,
            uid_validity INTEGER NOT NULL DEFAULT 0, last_uid INTEGER NOT NULL DEFAULT 0,
            highest_modseq INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (account, name)
        );
        -- Trash UIDs not yet matched to a message, to read again after the other folders at the next look.
        -- They belong to the folder's saved UIDVALIDITY and are replaced together with its cursor.
        CREATE TABLE IF NOT EXISTS unlinked_trash (
            account TEXT NOT NULL, folder TEXT NOT NULL, uid INTEGER NOT NULL,
            PRIMARY KEY (account, folder, uid),
            FOREIGN KEY (account, folder) REFERENCES folders(account, name) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS messages (
            id INTEGER PRIMARY KEY,
            account TEXT NOT NULL, file TEXT NOT NULL, downloaded INTEGER NOT NULL DEFAULT 0,
            message_id TEXT, in_reply_to TEXT, gmail_id INTEGER, gmail_thread INTEGER,
            subject TEXT, sender TEXT, recipients TEXT, sent_at TEXT, received_at TEXT NOT NULL,
            size INTEGER NOT NULL DEFAULT 0, flags INTEGER NOT NULL DEFAULT 0, keywords TEXT,
            deleted_at TEXT, left_from TEXT,
            -- When it arrived, in milliseconds since 1970 in UTC, which sorts as received_at, written with each
            -- server's own offset, doesn't.
            received INTEGER NOT NULL DEFAULT 0,
            -- The conversation it's part of: the id of one of its messages.
            conversation INTEGER,
            -- Who else it was sent to; recipients is who it's to. (In an index of layout 1, recipients holds both.)
            cc TEXT,
            -- 1 once Uncloud takes it off the server and keeps it, whatever the server says after; 2 when it was put back
            -- from its file and the account's list said Uncloud may have (MailRemoval.cs). 0 follows the server.
            removed INTEGER NOT NULL DEFAULT 0,
            -- When the copy first counted it as new mail, in milliseconds since 1970: 0 for mail nobody was told of as new.
            came INTEGER NOT NULL DEFAULT 0,
            -- When it was named in the account's list of messages Uncloud may take off the server, in milliseconds since
            -- 1970 in UTC: it leaves only after a backup that started later, which holds the list and the message.
            listed_at INTEGER,
            UNIQUE (account, file)
        );
        CREATE INDEX IF NOT EXISTS ix_messages_message_id ON messages(account, message_id);
        CREATE INDEX IF NOT EXISTS ix_messages_gmail ON messages(account, gmail_id);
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
        CREATE INDEX IF NOT EXISTS ix_labels_label ON labels(label, message);
        -- The messages each message answers (In-Reply-To and References), which put it in their conversation.
        CREATE TABLE IF NOT EXISTS refs (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            ref TEXT NOT NULL,
            PRIMARY KEY (message, ref)
        );
        CREATE INDEX IF NOT EXISTS ix_refs_ref ON refs(ref);
        -- The accounts this copy holds mail of, so a copy kept after its account was disconnected still has a name.
        CREATE TABLE IF NOT EXISTS accounts (
            account TEXT PRIMARY KEY, address TEXT NOT NULL, gmail INTEGER NOT NULL DEFAULT 0
        );
        -- The last change to each conversation, numbered, so the apps can ask what changed since they last looked.
        CREATE TABLE IF NOT EXISTS changes (conversation INTEGER PRIMARY KEY, seq INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_changes_seq ON changes(seq);
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value INTEGER NOT NULL);
        INSERT OR IGNORE INTO meta(key, value) VALUES ('changes', 0);
        -- What somebody did in Uncloud, waiting to be done at the provider, in order: done in the copy already. Its
        -- message isn't a reference, as a message deleted forever is gone from here before the provider hears.
        CREATE TABLE IF NOT EXISTS actions (
            id INTEGER PRIMARY KEY,
            account TEXT NOT NULL, message INTEGER NOT NULL, kind TEXT NOT NULL, target TEXT, gmail_id INTEGER,
            places TEXT NOT NULL, created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_actions_account ON actions(account, id);
        CREATE INDEX IF NOT EXISTS ix_actions_message ON actions(message);
        -- Whether each account's provider files a copy of what's sent in Sent itself, once a send has found out.
        CREATE TABLE IF NOT EXISTS sending (account TEXT PRIMARY KEY, keeps_sent INTEGER NOT NULL);
        -- Messages Uncloud sends an account to check an address it may send as, which the copy never keeps, by their
        -- Message-ID: named before each is sent, so the copy can't take one in before it's deleted at the provider.
        CREATE TABLE IF NOT EXISTS discarded (
            account TEXT NOT NULL, message_id TEXT NOT NULL, at TEXT NOT NULL,
            PRIMARY KEY (account, message_id)
        );
        -- Messages sent as an alias, until the copy has the provider's own copy of each in Sent, whose From says
        -- whether the provider still sends as it. seen_from is that copy's From, kept when it's read: another message
        -- with the same Message-ID (one that came back through a list, say) is not it, and may have been read first.
        CREATE TABLE IF NOT EXISTS sent_as (
            account TEXT NOT NULL, message_id TEXT NOT NULL, address TEXT NOT NULL, at TEXT NOT NULL,
            seen_from TEXT,
            PRIMARY KEY (account, message_id)
        );
        -- Where each message Uncloud took off the server was when it did, which are still the mailboxes it's in.
        CREATE TABLE IF NOT EXISTS kept (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            folder TEXT NOT NULL, role TEXT,
            PRIMARY KEY (message, folder)
        );
        CREATE INDEX IF NOT EXISTS ix_kept_role ON kept(role, message);
        -- What has been downloaded from each Gmail account today, and when copying may carry on.
        CREATE TABLE IF NOT EXISTS allowance (
            account TEXT PRIMARY KEY, day TEXT NOT NULL, bytes INTEGER NOT NULL, paused_until TEXT
        );
        CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(
            sender, recipients, subject, body, attachments, tokenize = 'unicode61 remove_diacritics 2'
        );
        """;

    /// <summary>
    /// Brings an index made by an earlier version up to this one in place, rather than throwing it away: rebuilding
    /// means reading every kept message again, and losing flags and labels until the server is read again. An index of
    /// layout 1 gains its conversations from In-Reply-To (References come as each message is next read) and its times
    /// to sort by.
    /// </summary>
    private void Upgrade()
    {
        using var transaction = Begin();
        // Another connection may have upgraded it while this one waited to write.
        var version = Scalar("PRAGMA user_version") ?? 0;
        if (version >= Version) return;
        if (version == 1)
        {
            Execute("ALTER TABLE messages ADD COLUMN received INTEGER NOT NULL DEFAULT 0");
            Execute("ALTER TABLE messages ADD COLUMN conversation INTEGER");
            Execute("ALTER TABLE messages ADD COLUMN cc TEXT");
            Execute("DROP INDEX IF EXISTS ix_messages_waiting");
        }
        if (version is 1 or 2)
        {
            Execute("ALTER TABLE messages ADD COLUMN removed INTEGER NOT NULL DEFAULT 0");
            Execute("ALTER TABLE messages ADD COLUMN listed_at INTEGER");
            // Told of again below with the mark it now watches as well.
            Execute("DROP TRIGGER IF EXISTS messages_changed");
        }
        Execute("""
            CREATE INDEX IF NOT EXISTS ix_messages_newest ON messages(account, downloaded, received);
            CREATE INDEX IF NOT EXISTS ix_messages_conversation ON messages(conversation, received);
            CREATE INDEX IF NOT EXISTS ix_messages_thread ON messages(account, gmail_thread);
            CREATE INDEX IF NOT EXISTS ix_messages_removed ON messages(account, removed);
            CREATE INDEX IF NOT EXISTS ix_messages_received ON messages(received);
            CREATE INDEX IF NOT EXISTS ix_messages_account_received ON messages(account, received);
            """);
        if (version == 1)
        {
            var rows = new List<(long Id, string Account, string Received, string? MessageId, string? InReplyTo, long? Thread)>();
            using (var command = Command("SELECT id, account, received_at, message_id, in_reply_to, gmail_thread FROM messages ORDER BY id"))
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt64(5)));
            foreach (var row in rows)
            {
                var received = DateTimeOffset.TryParse(row.Received, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    ? at.ToUnixTimeMilliseconds()
                    : 0;
                Execute("UPDATE messages SET received = $received WHERE id = $id", ("$id", row.Id), ("$received", received));
                AddRefs(row.Id, row.MessageId, [row.InReplyTo]);
            }
            foreach (var row in rows) Thread(row.Id, row.Account, row.MessageId, (ulong?)row.Thread);
        }
        else if (version is > 1 and < 5) ThreadWithKept();
        // Last, so what the upgrade itself wrote isn't counted as changes.
        Execute(Triggers);
        Execute($"PRAGMA user_version = {Version}");
        transaction.Commit();
    }

    /// <summary>
    /// For an index of layouts 2 to 4, whose Gmail messages kept nothing of what they answer: their In-Reply-To, which
    /// their details had (References come as each is next downloaded), and the conversations that joins. A reply that
    /// answers a message Uncloud took off Gmail, and was put in a conversation of its own, joins it; so does a Gmail
    /// message that one put back from its file answers. An index that took any off has its triggers already, so the
    /// apps hear of each.
    /// </summary>
    private void ThreadWithKept()
    {
        var rows = new List<(long Id, string? MessageId, string InReplyTo)>();
        using (var command = Command("SELECT id, message_id, in_reply_to FROM messages WHERE gmail_thread IS NOT NULL AND in_reply_to IS NOT NULL"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                rows.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2)));
        foreach (var row in rows) AddRefs(row.Id, row.MessageId, [row.InReplyTo]);

        // From each kept message along refs, in that order (CROSS JOIN keeps SQLite to it): left to choose, it would go
        // through every kept message of the account for each Gmail message, which on a large mailbox doesn't finish.
        var linked = new List<(long Id, string Account, string? MessageId, long Thread)>();
        using (var command = Command($"""
                   SELECT g.id, g.account, g.message_id, g.gmail_thread FROM messages k
                   CROSS JOIN refs r ON r.ref = k.message_id
                   CROSS JOIN messages g ON g.id = r.message
                   WHERE k.removed = {Kept} AND g.account = k.account AND g.gmail_thread IS NOT NULL
                   UNION
                   SELECT g.id, g.account, g.message_id, g.gmail_thread FROM messages k
                   CROSS JOIN refs r ON r.message = k.id
                   CROSS JOIN messages g INDEXED BY ix_messages_message_id ON g.account = k.account AND g.message_id = r.ref
                   WHERE k.removed = {Kept} AND k.gmail_thread IS NULL AND g.gmail_thread IS NOT NULL
                   ORDER BY 1
                   """))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                linked.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3)));
        foreach (var row in linked) Thread(row.Id, row.Account, row.MessageId, (ulong)row.Thread);
    }

    /// <summary>
    /// Numbers every change to a conversation: a message added, removed, moved, marked, downloaded or deleted, or
    /// joined to another conversation. Writes that leave things as they were aren't changes.
    /// </summary>
    private static readonly string Triggers = $"""
        CREATE TRIGGER IF NOT EXISTS messages_added AFTER INSERT ON messages
        BEGIN {Touch("NEW.conversation")} END;
        CREATE TRIGGER IF NOT EXISTS messages_changed AFTER UPDATE OF conversation, flags, keywords, downloaded, deleted_at, removed ON messages
        WHEN NEW.conversation IS NOT OLD.conversation OR NEW.flags IS NOT OLD.flags OR NEW.keywords IS NOT OLD.keywords
          OR NEW.downloaded IS NOT OLD.downloaded OR NEW.deleted_at IS NOT OLD.deleted_at OR NEW.removed IS NOT OLD.removed
        BEGIN
            {Touch("NEW.conversation")}
            {Touch("CASE WHEN OLD.conversation IS NOT NEW.conversation THEN OLD.conversation END")}
        END;
        CREATE TRIGGER IF NOT EXISTS messages_removed AFTER DELETE ON messages
        BEGIN {Touch("OLD.conversation")} END;
        CREATE TRIGGER IF NOT EXISTS locations_added AFTER INSERT ON locations
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = NEW.message)")} END;
        CREATE TRIGGER IF NOT EXISTS locations_moved AFTER UPDATE OF message ON locations WHEN NEW.message IS NOT OLD.message
        BEGIN
            {Touch("(SELECT conversation FROM messages WHERE id = NEW.message)")}
            {Touch("(SELECT conversation FROM messages WHERE id = OLD.message)")}
        END;
        CREATE TRIGGER IF NOT EXISTS locations_removed AFTER DELETE ON locations
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = OLD.message)")} END;
        CREATE TRIGGER IF NOT EXISTS labels_added AFTER INSERT ON labels
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = NEW.message)")} END;
        CREATE TRIGGER IF NOT EXISTS labels_removed AFTER DELETE ON labels
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = OLD.message)")} END;
        CREATE TRIGGER IF NOT EXISTS kept_added AFTER INSERT ON kept
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = NEW.message)")} END;
        CREATE TRIGGER IF NOT EXISTS kept_removed AFTER DELETE ON kept
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = OLD.message)")} END;
        -- Marked as junk and waiting for the provider, a message is out of All Mail already (MailReading.cs, InAllMail),
        -- though nothing else of it may have changed, as for archived Gmail mail; and once that's done, or undone, it
        -- may be back.
        CREATE TRIGGER IF NOT EXISTS actions_added AFTER INSERT ON actions
        WHEN NEW.kind IN ('{MailActionKinds.Spam}', '{MailActionKinds.NotSpam}', '{MailActionKinds.Move}')
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = NEW.message)")} END;
        CREATE TRIGGER IF NOT EXISTS actions_removed AFTER DELETE ON actions
        WHEN OLD.kind IN ('{MailActionKinds.Spam}', '{MailActionKinds.NotSpam}', '{MailActionKinds.Move}')
        BEGIN {Touch("(SELECT conversation FROM messages WHERE id = OLD.message)")} END;
        """;

    /// <summary>
    /// Marks a conversation changed, with the next number. Nothing, for no conversation: a message isn't in one until
    /// it's threaded, and a place or label removed with its message has none left to look up.
    /// </summary>
    private static string Touch(string conversation) => $"""
        UPDATE meta SET value = value + 1 WHERE key = 'changes' AND {conversation} IS NOT NULL;
        INSERT INTO changes(conversation, seq) SELECT {conversation}, value FROM meta WHERE key = 'changes' AND {conversation} IS NOT NULL
        ON CONFLICT(conversation) DO UPDATE SET seq = excluded.seq;
        """;

    /// <summary>
    /// Marks these messages' conversations changed, though nothing the index keeps of them has: what's said of them
    /// that isn't kept here, as why one somebody opened isn't downloaded, has, so an app showing one reads it again.
    /// </summary>
    public void Retell(IReadOnlyCollection<long> messages)
    {
        using var transaction = Begin();
        foreach (var message in messages) Execute(Touch("(SELECT conversation FROM messages WHERE id = $id)"), ("$id", message));
        transaction.Commit();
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

    public IReadOnlyList<uint> UnlinkedTrashUids(string account, string folder)
    {
        using var command = Command("SELECT uid FROM unlinked_trash WHERE account = $account AND folder = $folder ORDER BY uid",
            ("$account", account), ("$folder", folder));
        using var reader = command.ExecuteReader();
        var uids = new List<uint>();
        while (reader.Read()) uids.Add((uint)reader.GetInt64(0));
        return uids;
    }

    /// <summary>Saves the folder's cursor and its next Trash recheck together, so neither can get ahead of the other.</summary>
    public void SetFolderState(string account, string name, uint uidValidity, uint lastUid, ulong highestModSeq,
        IReadOnlyList<uint>? unlinked = null)
    {
        using var transaction = Begin();
        Execute("""
            UPDATE folders SET uid_validity = $validity, last_uid = $last, highest_modseq = $modseq
            WHERE account = $account AND name = $name
            """, ("$account", account), ("$name", name), ("$validity", (long)uidValidity), ("$last", (long)lastUid),
            ("$modseq", (long)highestModSeq));
        Execute("DELETE FROM unlinked_trash WHERE account = $account AND folder = $folder", ("$account", account), ("$folder", name));
        if (unlinked is not null)
            foreach (var uid in unlinked)
                Execute("INSERT OR IGNORE INTO unlinked_trash(account, folder, uid) VALUES ($account, $folder, $uid)",
                    ("$account", account), ("$folder", name), ("$uid", (long)uid));
        transaction.Commit();
    }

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

    /// <summary>
    /// A message read back from its file: whole, searchable, and nowhere on the server until the copy finds it. Put
    /// with what it answers for now, Gmail's included, whose own conversations come when the copy reads them again.
    /// All at once, so it's told of as changed only when it can be found.
    /// </summary>
    /// <param name="listed">What the account's removal list says of it, if it names it: it's kept until the copy has looked.</param>
    public bool Restore(string account, string file, MessageDetails details, string body, string attachments,
        IReadOnlyList<string>? references = null, RemovalEntry? listed = null)
    {
        using var transaction = Begin();
        var id = Scalar("""
            INSERT INTO messages(account, file, downloaded, message_id, in_reply_to, gmail_id, subject, sender, recipients, cc,
                sent_at, received_at, received, size, flags)
            VALUES ($account, $file, 1, $mid, $reply, $gmail, $subject, $sender, $recipients, $cc, $sent, $received_at, $received,
                $size, 0)
            ON CONFLICT(account, file) DO NOTHING
            RETURNING id
            """,
            ("$account", account), ("$file", file), ("$mid", details.MessageId), ("$reply", details.InReplyTo),
            ("$gmail", (long?)details.GmailId), ("$subject", details.Subject), ("$sender", details.Sender),
            ("$recipients", details.Recipients), ("$cc", details.Cc), ("$sent", details.SentAt?.ToString("O")),
            ("$received_at", details.ReceivedAt.ToString("O")), ("$received", details.ReceivedAt.ToUnixTimeMilliseconds()),
            ("$size", details.Size));
        if (id is not { } restored) return false;
        if (listed is not null) KeepRestored(restored, listed);
        AddRefs(restored, details.MessageId, [details.InReplyTo, .. references ?? []]);
        Thread(restored, account, details.MessageId, null);
        Execute("INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments) VALUES ($id, $sender, $recipients, $subject, $body, $attachments)",
            ("$id", id), ("$sender", details.Sender), ("$recipients", details.Everybody), ("$subject", details.Subject),
            ("$body", body), ("$attachments", attachments));
        transaction.Commit();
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
    public long Record(string account, string folder, uint uidValidity, MessageDetails details, bool linkOnly = false) =>
        Record(account, folder, uidValidity, details, out _, linkOnly);

    /// <inheritdoc cref="Record(string, string, uint, MessageDetails, bool)"/>
    /// <param name="added">Whether the message is new to the copy, rather than one found again.</param>
    public long Record(string account, string folder, uint uidValidity, MessageDetails details, out bool added, bool linkOnly = false)
    {
        added = false;
        // A message Uncloud sent itself to check an address, deleted at the provider once it's been read there.
        if (details.MessageId is { Length: > 0 } sent
            && Scalar("SELECT 1 FROM discarded WHERE account = $account AND message_id = $mid", ("$account", account), ("$mid", sent)) is not null)
            return 0;
        long? existing = null;
        if (details.GmailId is { } gmailId)
            existing = Scalar("SELECT id FROM messages WHERE account = $account AND gmail_id = $gmail LIMIT 1",
                ("$account", account), ("$gmail", (long)gmailId));
        else if (details.MessageId is { Length: > 0 } messageId)
            // Not one Uncloud took off the server, or is taking off: what arrives with its Message-ID (a list sending it
            // back, say) is another message, to copy in its own right, never one to take off in its place. The places
            // such a message still has were known before, so they aren't recorded again; one found under a new UID (its
            // folder numbered afresh while it was being taken off) is copied again, as another, which is the worst of it.
            existing = Scalar($"""
                SELECT id FROM messages WHERE account = $account AND message_id = $mid AND removed != {Kept}
                ORDER BY id LIMIT 1
                """, ("$account", account), ("$mid", messageId));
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
            Execute("UPDATE messages SET left_from = NULL WHERE id = $id", ("$id", id));
            // Not while something somebody did is still to be done there, which would undo it in the copy meanwhile; nor
            // for one Uncloud took off the server, whose flags are the copy's own since.
            Execute($"UPDATE messages SET flags = $flags, keywords = $keywords WHERE id = $id AND {NoneWaiting} AND removed != {Kept}",
                ("$id", id), ("$flags", (long)details.Flags), ("$keywords", details.Keywords));
            // Read back from its file after the index was thrown away, it didn't know its Gmail conversation until now,
            // and was put with what it answers. Gmail's own says otherwise where Gmail split them, as when a reply's
            // subject changed, so it leaves that one rather than joining it to Gmail's: but for what Uncloud took off
            // Gmail, which Gmail's says nothing of.
            if (details.GmailThread is { } thread
                && Execute("UPDATE messages SET gmail_thread = $thread WHERE id = $id AND gmail_thread IS NULL",
                    ("$id", id), ("$thread", (long)thread)) > 0)
            {
                Leave(id);
                Thread(id, account, details.MessageId, thread);
            }
        }
        else
        {
            id = Scalar("""
                INSERT INTO messages(account, file, message_id, in_reply_to, gmail_id, gmail_thread, subject, sender,
                    recipients, cc, sent_at, received_at, received, size, flags, keywords)
                VALUES ($account, $file, $mid, $reply, $gmail, $thread, $subject, $sender, $recipients, $cc, $sent, $received_at,
                    $received, $size, $flags, $keywords)
                RETURNING id
                """,
                ("$account", account), ("$file", file), ("$mid", details.MessageId), ("$reply", details.InReplyTo),
                ("$gmail", (long?)details.GmailId), ("$thread", (long?)details.GmailThread), ("$subject", details.Subject),
                ("$sender", details.Sender), ("$recipients", details.Recipients), ("$cc", details.Cc),
                ("$sent", details.SentAt?.ToString("O")),
                ("$received_at", details.ReceivedAt.ToString("O")), ("$received", details.ReceivedAt.ToUnixTimeMilliseconds()),
                ("$size", details.Size), ("$flags", (long)details.Flags), ("$keywords", details.Keywords))!.Value;
            added = true;
            Execute("INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments) VALUES ($id, $sender, $recipients, $subject, '', '')",
                ("$id", id), ("$sender", details.Sender), ("$recipients", details.Everybody), ("$subject", details.Subject));
            AddRefs(id, details.MessageId, [details.InReplyTo]);
            Thread(id, account, details.MessageId, details.GmailThread);
        }

        // Read again at the same place, nothing changes: only a place that's new, or that holds another message now.
        Execute("""
            INSERT INTO locations(account, folder, uid, message) VALUES ($account, $folder, $uid, $id)
            ON CONFLICT(account, folder, uid) DO UPDATE SET message = excluded.message WHERE locations.message IS NOT excluded.message
            """, ("$account", account), ("$folder", folder), ("$uid", (long)details.Uid), ("$id", id));
        if (details.Labels is { } labels && !Waiting(id) && !IsKept(id)) SetLabels(id, labels);
        NoteSentFrom(account, folder, details);
        return id;
    }

    /// <summary>Records when this message first qualified as new mail to tell the person of.</summary>
    internal void MarkNewMail(long id, DateTimeOffset now) =>
        Execute("UPDATE messages SET came = $now WHERE id = $id AND came = 0", ("$now", now.ToUnixTimeMilliseconds()), ("$id", id));

    /// <summary>
    /// The From of a message sent as an alias, taken when the copy reads it in Sent: on Gmail, All Mail labelled
    /// <c>\Sent</c>; elsewhere, the Sent folder. Not from a message that merely shares its Message-ID, which is what a
    /// list sends back, often from its own address and often read first. The row's own address stays what was asked.
    /// </summary>
    private void NoteSentFrom(string account, string folder, MessageDetails details)
    {
        if (details.MessageId is not { Length: > 0 } messageId || details.Sender is not { Length: > 0 } from) return;
        if (Scalar("SELECT 1 FROM sent_as WHERE account = $account AND message_id = $mid AND seen_from IS NULL",
                ("$account", account), ("$mid", messageId)) is null)
            return;
        var inSent = details.Labels?.Contains(@"\Sent", StringComparer.Ordinal) == true
            || Scalar("SELECT 1 FROM folders WHERE account = $account AND name = $folder AND role = $role",
                ("$account", account), ("$folder", folder), ("$role", MailRoles.Sent)) is not null;
        if (!inSent) return;
        Execute("UPDATE sent_as SET seen_from = $from WHERE account = $account AND message_id = $mid AND seen_from IS NULL",
            ("$account", account), ("$mid", messageId), ("$from", from));
    }

    /// <summary>
    /// Messages without their bodies yet, newest first, each with one place it can be fetched from, leaving out those
    /// <paramref name="passedOver"/> names: asked for already in this look, and not given. Those <paramref name="first"/>
    /// names, which somebody has opened, come before the rest.
    /// </summary>
    public IReadOnlyList<WaitingMessage> Waiting(string account, int count, IReadOnlyCollection<string> from,
        IReadOnlySet<long>? passedOver = null, IReadOnlyCollection<long>? first = null)
    {
        passedOver ??= new HashSet<long>();
        first ??= [];
        var firstOrder = first.Count == 0 ? "" : $"m.id IN ({string.Join(", ", first.Select((_, index) => $"$o{index}"))}) DESC, ";
        using var command = Command($"""
            SELECT m.id, m.file, l.folder, l.uid, m.size, m.received FROM messages m
            JOIN locations l ON l.message = m.id AND l.account = m.account
            WHERE m.account = $account AND m.downloaded = 0 AND m.deleted_at IS NULL
              AND l.folder IN ({string.Join(", ", from.Select((_, index) => $"$f{index}"))})
            GROUP BY m.id
            ORDER BY {firstOrder}m.received DESC, m.id DESC
            LIMIT $count
            """, [("$account", account), ("$count", count + passedOver.Count), .. from.Select((name, index) => ($"$f{index}", (object?)name)),
                .. first.Select((id, index) => ($"$o{index}", (object?)id))]);
        using var reader = command.ExecuteReader();
        var waiting = new List<WaitingMessage>();
        while (reader.Read() && waiting.Count < count)
        {
            if (passedOver.Contains(reader.GetInt64(0))) continue;
            waiting.Add(new WaitingMessage(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), (uint)reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5)));
        }
        return waiting;
    }

    /// <summary>Of these messages of the account's, the ones still to download and not in Trash, with their sizes (0 when not given).</summary>
    public IReadOnlyList<(long Id, long Size)> StillToDownload(string account, IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var command = Command($"""
            SELECT id, size FROM messages
            WHERE account = $account AND downloaded = 0 AND deleted_at IS NULL
              AND id IN ({string.Join(", ", ids.Select((_, index) => $"$i{index}"))})
            ORDER BY id
            """, [("$account", account), .. ids.Select((id, index) => ($"$i{index}", (object?)id))]);
        using var reader = command.ExecuteReader();
        var still = new List<(long, long)>();
        while (reader.Read()) still.Add((reader.GetInt64(0), reader.GetInt64(1)));
        return still;
    }

    /// <summary>
    /// The message's body is in its file now: what it says joins the search, its size is known if it wasn't, and the
    /// messages its References name join its conversation, which In-Reply-To alone may not have done (on Gmail, those
    /// Uncloud took off Gmail). All at once, so the change is told of only when what it says can be found: an app that
    /// read the change in between would never hear of it again.
    /// </summary>
    public void Downloaded(long id, string body, string attachments, long length, IReadOnlyList<string>? references = null)
    {
        using var transaction = Begin();
        if (references is { Count: > 0 })
        {
            using var command = Command("SELECT account, message_id, gmail_thread FROM messages WHERE id = $id", ("$id", id));
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                var (account, messageId) = (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
                ulong? thread = reader.IsDBNull(2) ? null : (ulong)reader.GetInt64(2);
                reader.Close();
                if (AddRefs(id, messageId, references)) Thread(id, account, messageId, thread);
            }
        }
        Execute("UPDATE messages SET downloaded = 1, size = CASE WHEN size > 0 THEN size ELSE $length END WHERE id = $id",
            ("$id", id), ("$length", length));
        Execute("""
            INSERT OR REPLACE INTO search(rowid, sender, recipients, subject, body, attachments)
            SELECT id, sender, CASE WHEN cc IS NULL THEN recipients WHEN recipients IS NULL THEN cc ELSE recipients || ', ' || cc END,
                subject, $body, $attachments
            FROM messages WHERE id = $id
            """, ("$id", id), ("$body", body), ("$attachments", attachments));
        transaction.Commit();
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
        // Not while something somebody did is still to be done there, which would undo it in the copy meanwhile, nor for
        // a message Uncloud is taking off the server, whose flags are the copy's own.
        if (Waiting(id.Value) || IsKept(id.Value)) return;
        Execute("UPDATE messages SET flags = $flags, keywords = $keywords WHERE id = $id",
            ("$id", id), ("$flags", (long)flags), ("$keywords", keywords));
        if (labels is not null) SetLabels(id.Value, labels);
    }

    /// <summary>Whether something somebody did to the message is still to be done at the provider.</summary>
    private bool Waiting(long id) => Scalar("SELECT 1 FROM actions WHERE message = $id LIMIT 1", ("$id", id)) is not null;

    /// <summary>A message's labels as Gmail says they are now, written only if they're different.</summary>
    private void SetLabels(long id, IReadOnlyList<string> labels)
    {
        var wanted = labels.ToHashSet(StringComparer.Ordinal);
        var have = Labels(id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in have.Where(label => !wanted.Contains(label)))
            Execute("DELETE FROM labels WHERE message = $id AND label = $label", ("$id", id), ("$label", gone));
        foreach (var added in wanted.Where(label => !have.Contains(label)))
            Execute("INSERT INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", added));
    }

    /// <summary>
    /// Keeps the Message-IDs a message answers, from its In-Reply-To and References, without its own or the angle
    /// brackets around them. True when there was one it didn't have.
    /// </summary>
    private bool AddRefs(long id, string? messageId, IEnumerable<string?> references)
    {
        var own = MessageIdOf(messageId);
        var added = false;
        // A long References header names the conversation's first messages and its latest; any of them is enough.
        foreach (var reference in references.Select(MessageIdOf).OfType<string>().Where(reference => reference != own).Distinct().Take(100))
            added |= Execute("INSERT OR IGNORE INTO refs(message, ref) VALUES ($id, $ref)", ("$id", id), ("$ref", reference)) > 0;
        return added;
    }

    private static string? MessageIdOf(string? value) =>
        value?.Trim().TrimStart('<').TrimEnd('>').Trim() is { Length: > 0 } id ? id : null;

    /// <summary>
    /// Takes a message out of its conversation, to be put in another. A conversation numbered by this message takes
    /// the number of the oldest of the others, so no number names two conversations.
    /// </summary>
    private void Leave(long id)
    {
        var was = Scalar("SELECT conversation FROM messages WHERE id = $id", ("$id", id));
        if (was is null) return;
        Execute("UPDATE messages SET conversation = NULL WHERE id = $id", ("$id", id));
        if (was == id && Scalar("SELECT MIN(id) FROM messages WHERE conversation = $was", ("$was", was)) is { } rest)
            Execute("UPDATE messages SET conversation = $rest WHERE conversation = $was", ("$was", was), ("$rest", rest));
    }

    /// <summary>
    /// Puts a message in its conversation. On Gmail that's Gmail's own: every message with the same X-GM-THRID.
    /// Elsewhere it's every message this one answers, and every one that answers it, whichever came first; where that
    /// joins two conversations they become one, under the older one's number. Two messages with the same subject and
    /// nothing else in common stay apart, as they may be about different things.
    /// What Uncloud took off Gmail, Gmail can't put anything with: a message there that answers one, a reply sent from
    /// Uncloud included, comes with a conversation of Gmail's own, and joins that one's too. One put back from its file
    /// has lost Gmail's conversation, and once a look finds it's off Gmail, goes by what it answers and what answers it,
    /// Gmail's messages as well.
    /// </summary>
    private void Thread(long id, string account, string? messageId, ulong? gmailThread)
    {
        var joined = new SortedSet<long>();
        void Collect(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = Command(sql, parameters);
            using var reader = command.ExecuteReader();
            while (reader.Read()) joined.Add(reader.GetInt64(0));
        }

        Collect("SELECT conversation FROM messages WHERE id = $id AND conversation IS NOT NULL", ("$id", id));
        if (gmailThread is { } thread)
            Collect("""
                SELECT DISTINCT conversation FROM messages
                WHERE account = $account AND gmail_thread = $thread AND conversation IS NOT NULL
                """, ("$account", account), ("$thread", (long)thread));
        // Along what it answers and what answers it. Without Gmail's conversation, with any other message that has none,
        // and, if Uncloud took this one off, with Gmail's too; with Gmail's, only what Uncloud took off Gmail. Not what's
        // only perhaps taken off (put back from its file, until a look finds out): it may still be there, in a
        // conversation of Gmail's that a join here would undo for good. Resolve joins it once it's found to be off.
        // From this message's refs, or the refs naming it, to the messages they lead to: CROSS JOIN holds SQLite to that
        // order, which would otherwise read every message of the account to find the few, for each message threaded.
        var loose = gmailThread is null ? 1 : 0;
        var kept = IsKept(id) ? 1 : 0;
        Collect($"""
            SELECT DISTINCT m.conversation FROM refs r
            CROSS JOIN messages m INDEXED BY ix_messages_message_id ON m.account = $account AND m.message_id = r.ref
            WHERE r.message = $id AND m.conversation IS NOT NULL
              AND (m.removed = {Kept} OR ($loose AND (m.gmail_thread IS NULL OR $kept)))
            """, ("$account", account), ("$id", id), ("$loose", loose), ("$kept", kept));
        if (MessageIdOf(messageId) is { } own)
            Collect($"""
                SELECT DISTINCT m.conversation FROM refs r CROSS JOIN messages m ON m.id = r.message
                WHERE r.ref = $mid AND m.account = $account AND m.conversation IS NOT NULL
                  AND ($kept OR (m.gmail_thread IS NULL AND ($loose OR m.removed = {Kept})))
                """, ("$account", account), ("$mid", own), ("$loose", loose), ("$kept", kept));

        var target = joined.Count == 0 ? id : joined.Min;
        Execute("UPDATE messages SET conversation = $target WHERE id = $id AND conversation IS NOT $target", ("$id", id), ("$target", target));
        foreach (var other in joined.Where(conversation => conversation != target))
            Execute("UPDATE messages SET conversation = $target WHERE conversation = $other", ("$other", other), ("$target", target));
    }

    /// <summary>Which address an account's mail is for, and whether it's Gmail, kept for when the account itself is gone.</summary>
    public void SetAccount(string account, string address, bool gmail) =>
        Execute("""
            INSERT INTO accounts(account, address, gmail) VALUES ($account, $address, $gmail)
            ON CONFLICT(account) DO UPDATE SET address = excluded.address, gmail = excluded.gmail
            WHERE accounts.address IS NOT excluded.address OR accounts.gmail IS NOT excluded.gmail
            """, ("$account", account), ("$address", address), ("$gmail", gmail ? 1 : 0));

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
    /// but Trash goes into Uncloud's Trash, from now, unless Uncloud took it off the server itself; one back in a folder at the provider comes back out; and one the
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
            WHERE account = $account AND {Live} AND (deleted_at IS NOT NULL OR left_from IS NOT NULL) AND {NoneWaiting} AND removed = 0
            """, ("$account", account));
        // A message somebody acted on that the provider hasn't done yet is left as they left it.
        var cleared = Remove(delete, $"""
            account = $account AND deleted_at IS NOT NULL AND left_from = 'junk'
            AND NOT EXISTS (SELECT 1 FROM locations l WHERE l.message = messages.id) AND {NoneWaiting} AND removed = 0
            """, ("$account", account));
        // Not what Uncloud took off the server itself, which is kept: being nowhere there is what it's for.
        Execute($"""
            UPDATE messages SET deleted_at = $now
            WHERE account = $account AND deleted_at IS NULL AND NOT {Live} AND {NoneWaiting} AND removed = 0
            """, ("$account", account), ("$now", now.ToString("O")));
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
            WHERE account = $account AND deleted_at IS NOT NULL AND left_from = 'junk' AND gmail_id IS NOT NULL AND removed = 0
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
        var files = Remove(delete, $"account = $account AND deleted_at IS NOT NULL AND deleted_at < $before AND {NoneWaiting}",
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

    /// <summary>
    /// Says the copy is never to keep the message with this Message-ID, and takes it out if it has: one Uncloud sent
    /// the account itself, to check an address it may send as. Named for as long as a message is kept in Trash, which
    /// is longer than one left at the provider could go unnoticed; then forgotten. Its file, if it has one, is deleted
    /// by <paramref name="delete"/> first, as messages that expire are.
    /// </summary>
    public void Discard(string account, string messageId, DateTimeOffset now, TimeSpan keep, Action<string>? delete = null)
    {
        using var transaction = Begin();
        Execute("DELETE FROM discarded WHERE at < $before", ("$before", (now - keep).ToString("O")));
        Execute("INSERT OR REPLACE INTO discarded(account, message_id, at) VALUES ($account, $mid, $now)",
            ("$account", account), ("$mid", messageId), ("$now", now.ToString("O")));
        Remove(delete, "account = $account AND message_id = $mid", ("$account", account), ("$mid", messageId));
        transaction.Commit();
    }

    /// <summary>A message was sent as this alias: to be looked at once the copy has it.</summary>
    public void SentAs(string account, string messageId, string address, DateTimeOffset now) =>
        Execute("INSERT OR REPLACE INTO sent_as(account, message_id, address, at) VALUES ($account, $mid, $address, $now)",
            ("$account", account), ("$mid", messageId), ("$address", address), ("$now", now.ToString("O")));

    /// <summary>It wasn't sent after all: there's nothing to look at.</summary>
    public void NotSentAs(string account, string messageId) =>
        Execute("DELETE FROM sent_as WHERE account = $account AND message_id = $mid", ("$account", account), ("$mid", messageId));

    /// <summary>
    /// The messages sent as an alias whose copy in Sent the index has now, each with the alias and who that copy is
    /// from; and done with, as are those it hasn't had in <paramref name="keep"/>. A message that shares the Message-ID
    /// but isn't in Sent (one a list sent back, say) is left for a later look.
    /// </summary>
    public IReadOnlyList<(string Alias, string? From)> SentAsSeen(string account, DateTimeOffset now, TimeSpan keep)
    {
        using var transaction = Begin();
        var seen = new List<(string Alias, string? From, string MessageId)>();
        // seen_from is the Sent copy's From, written as it was read. Where the copy was indexed before this row existed,
        // the message's own From is that, and only when the message is in Sent: Gmail's \Sent, or the Sent folder.
        using (var command = Command("""
            SELECT s.address,
                   COALESCE(s.seen_from, (
                       SELECT m.sender FROM messages m
                       WHERE m.account = s.account AND m.message_id = s.message_id AND m.sender IS NOT NULL
                         AND (EXISTS (SELECT 1 FROM labels l WHERE l.message = m.id AND l.label = '\Sent')
                           OR EXISTS (
                               SELECT 1 FROM locations loc
                               JOIN folders f ON f.account = loc.account AND f.name = loc.folder AND f.role = 'sent'
                               WHERE loc.message = m.id))
                       ORDER BY m.id LIMIT 1)),
                   s.message_id
            FROM sent_as s WHERE s.account = $account
            """, ("$account", account)))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                if (!reader.IsDBNull(1))
                    seen.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        foreach (var each in seen)
            Execute("DELETE FROM sent_as WHERE account = $account AND message_id = $mid", ("$account", account), ("$mid", each.MessageId));
        Execute("DELETE FROM sent_as WHERE account = $account AND at < $before", ("$account", account), ("$before", (now - keep).ToString("O")));
        transaction.Commit();
        return [.. seen.Select(each => (each.Alias, each.From))];
    }

    /// <summary>Everything the index says about one account.</summary>
    public void Forget(string account)
    {
        using var transaction = Begin();
        Execute("DELETE FROM search WHERE rowid IN (SELECT id FROM messages WHERE account = $account)", ("$account", account));
        Execute("DELETE FROM messages WHERE account = $account", ("$account", account));
        Execute("DELETE FROM locations WHERE account = $account", ("$account", account));
        Execute("DELETE FROM folders WHERE account = $account", ("$account", account));
        Execute("DELETE FROM allowance WHERE account = $account", ("$account", account));
        Execute("DELETE FROM accounts WHERE account = $account", ("$account", account));
        Execute("DELETE FROM actions WHERE account = $account", ("$account", account));
        Execute("DELETE FROM sending WHERE account = $account", ("$account", account));
        Execute("DELETE FROM discarded WHERE account = $account", ("$account", account));
        Execute("DELETE FROM sent_as WHERE account = $account", ("$account", account));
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
