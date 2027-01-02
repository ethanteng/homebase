using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Chat;

/// <summary>
/// Where the household's chat is kept: <c>&lt;host root&gt;/.chat/</c>, with <c>chat.db</c> for conversations, who's
/// in them, messages and the numbered record of what changed, <c>files/</c> for attachments, one file each named by
/// its id, and <c>uploads/</c> for attachments still on their way (docs/chat.md, Where it's kept).
/// </summary>
/// <remarks>
/// Under the host's folder, beside <c>users/</c> and never inside anybody's own, because a channel is everybody's.
/// Hidden, so nothing about it can be mistaken for files a library from before accounts left at the top of the host's
/// folder (<see cref="Accounts.UserPaths.Unclaimed"/>), and so nobody's file listing or synced folder reaches it.
/// </remarks>
public sealed class ChatStore
{
    public const string DirectoryName = ".chat";
    public const string DatabaseName = "chat.db";
    public const string FilesName = "files";
    public const string UploadsName = "uploads";

    private readonly string _root;

    public ChatStore(string hostRoot)
    {
        PathPolicy.Resolve(hostRoot, "");
        _root = Path.Combine(hostRoot, DirectoryName);
    }

    public string Root => _root;

    /// <summary>The database, made if need be, in the layout this version reads.</summary>
    public SqliteConnection Open()
    {
        var directory = Prepare();
        foreach (var name in new[] { DatabaseName, DatabaseName + "-wal", DatabaseName + "-shm", DatabaseName + "-journal" })
            PathPolicy.RejectLink(Path.Combine(directory, name));
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, DatabaseName),
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = Schema;
            command.ExecuteNonQuery();
            Upgrade(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Columns a chat from before them doesn't have: what each person's phone is told of in each conversation, from
    /// notifications, and a message's thread, whether a reply is in the conversation too, and its GIF, from threads and
    /// GIFs, and whether it says a call started; the space a channel is in; and whether direct messages are still a request,
    /// and a space lets its people write to each other. Added once, checked again under the write lock so two requests opening the database at once don't both add
    /// them.
    /// </summary>
    private static readonly (string Table, string Column, string Definition)[] Added =
    [
        ("people", "notify", "TEXT"),
        ("messages", "thread", "INTEGER"),
        ("messages", "shown", "INTEGER NOT NULL DEFAULT 0"),
        ("messages", "gif", "TEXT"),
        ("messages", "call", "INTEGER NOT NULL DEFAULT 0"),
        ("conversations", "space", "TEXT"),
        ("people", "pending", "INTEGER NOT NULL DEFAULT 0"),
        ("spaces", "messages", "INTEGER NOT NULL DEFAULT 1"),
    ];

    private static void Upgrade(SqliteConnection connection)
    {
        if (Missing(connection, null).Count > 0)
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            foreach (var (table, column, definition) in Missing(connection, transaction))
            {
                using var add = connection.CreateCommand();
                add.Transaction = transaction;
                add.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
                add.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        // A thread's replies, found from the message they answer. Made here, not with the table, because a chat from
        // before threads has no column to make it on until it's been added.
        using var index = connection.CreateCommand();
        index.CommandText = "CREATE INDEX IF NOT EXISTS ix_messages_thread ON messages(thread, id) WHERE thread IS NOT NULL";
        index.ExecuteNonQuery();
    }

    private static List<(string Table, string Column, string Definition)> Missing(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var missing = new List<(string, string, string)>();
        foreach (var (table, column, definition) in Added)
        {
            using var columns = connection.CreateCommand();
            columns.Transaction = transaction;
            columns.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            if (Convert.ToInt64(columns.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) missing.Add((table, column, definition));
        }
        return missing;
    }

    /// <summary>Where attachments are kept, made if need be.</summary>
    public string Files() => Inside(FilesName);

    /// <summary>Where attachments wait until the message they're for is sent, made if need be.</summary>
    public string Uploads() => Inside(UploadsName);

    /// <summary>An attachment's file. Its name is the id the host gave it, never anything a request or a person chose.</summary>
    public string FileOf(string id)
    {
        if (!Ids.IsId(id)) throw new LibraryException("That attachment isn’t here any more.", "not_found");
        var path = Path.Combine(Files(), id);
        PathPolicy.RejectLink(path);
        return path;
    }

    /// <summary>An upload's file, as <see cref="FileOf"/> is an attachment's.</summary>
    public string UploadOf(string id)
    {
        if (!Ids.IsId(id)) throw new LibraryException("That file is no longer available. Attach it again.", "not_found");
        var path = Path.Combine(Uploads(), id);
        PathPolicy.RejectLink(path);
        return path;
    }

    private string Inside(string name)
    {
        var directory = Path.Combine(Prepare(), name);
        PathPolicy.RejectLink(directory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private string Prepare()
    {
        PathPolicy.RejectLink(_root);
        Directory.CreateDirectory(_root);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return _root;
    }

    /// <summary>
    /// Version 1. Who somebody is lives in the control database (an account, and later a guest), so nothing here
    /// refers to it with a foreign key: <c>person</c> and <c>author</c> are ids from there, and following an account
    /// that's deleted is done in code (<see cref="ChatService.Forget"/>).
    /// </summary>
    private const string Schema = """
        PRAGMA journal_mode = WAL;
        PRAGMA foreign_keys = ON;
        CREATE TABLE IF NOT EXISTS conversations (
            id TEXT PRIMARY KEY,
            -- channel, or direct for direct messages.
            kind TEXT NOT NULL,
            -- A channel's name as shown, and in lower case to keep names apart whatever their case.
            name TEXT, name_key TEXT UNIQUE,
            topic TEXT,
            private INTEGER NOT NULL DEFAULT 0,
            -- The one channel every account with Chat is in, which can't be left, made private, or have guests.
            everyone INTEGER NOT NULL DEFAULT 0,
            -- Direct messages between the same people are one conversation: their ids, in order, a comma between.
            direct_key TEXT UNIQUE,
            created_by TEXT, created_at TEXT NOT NULL, archived_at TEXT,
            -- The newest message's id, to put the most recently used first.
            last_message INTEGER NOT NULL DEFAULT 0,
            -- The space a channel is in, which is at most one, and takes the place of tags (docs/chat.md, Spaces).
            space TEXT
        );
        CREATE TABLE IF NOT EXISTS people (
            conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            guest INTEGER NOT NULL DEFAULT 0,
            joined_at TEXT NOT NULL,
            -- The newest message they've seen here.
            read_to INTEGER NOT NULL DEFAULT 0,
            -- Direct messages taken out of their list until somebody writes in them again.
            closed INTEGER NOT NULL DEFAULT 0,
            -- What their phone is told of here: all, mentions or none; nothing said is the conversation's own
            -- (all for direct messages, mentions for a channel).
            notify TEXT,
            -- Direct messages somebody else started with a guest in them, which this person hasn't accepted yet.
            pending INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (conversation, person)
        );
        CREATE INDEX IF NOT EXISTS ix_people_person ON people(person);
        -- Numbered across the host in the order they were sent, so a message's id says what came before it.
        CREATE TABLE IF NOT EXISTS messages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            author TEXT NOT NULL,
            body TEXT NOT NULL,
            created_at TEXT NOT NULL, edited_at TEXT, deleted_at TEXT,
            -- A reply in a thread: the message it replies to, never itself a reply, and whether it was sent to the
            -- conversation too (docs/chat.md, Threads).
            thread INTEGER, shown INTEGER NOT NULL DEFAULT 0,
            -- A GIF from GIPHY, as what GIPHY gave for it, for a message that's one (docs/chat.md, GIFs).
            gif TEXT,
            -- Whether it says that a call started, which its author did (docs/calls.md, In Chat).
            call INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_messages_conversation ON messages(conversation, id);
        CREATE TABLE IF NOT EXISTS mentions (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            PRIMARY KEY (message, person)
        );
        CREATE INDEX IF NOT EXISTS ix_mentions_person ON mentions(person, message);
        CREATE TABLE IF NOT EXISTS attachments (
            id TEXT PRIMARY KEY,
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            position INTEGER NOT NULL, name TEXT NOT NULL, size INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_attachments_message ON attachments(message);
        -- Who follows a thread, by the message it replies to, and the newest reply they've seen there. Somebody who
        -- stopped following stays, so being in the thread again doesn't follow it again on its own.
        CREATE TABLE IF NOT EXISTS followers (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            read_to INTEGER NOT NULL DEFAULT 0,
            following INTEGER NOT NULL DEFAULT 1,
            PRIMARY KEY (message, person)
        );
        CREATE INDEX IF NOT EXISTS ix_followers_person ON followers(person, following);
        -- Who reacted to a message with which emoji, and when, which orders them.
        CREATE TABLE IF NOT EXISTS reactions (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            emoji TEXT NOT NULL,
            created_at TEXT NOT NULL,
            PRIMARY KEY (message, person, emoji)
        );
        -- Attachments on their way, and whose: only whoever sent one can attach it.
        CREATE TABLE IF NOT EXISTS uploads (
            id TEXT PRIMARY KEY, person TEXT NOT NULL, name TEXT NOT NULL, size INTEGER NOT NULL, created_at TEXT NOT NULL
        );
        -- The last name of everybody who has written here, for their messages once they've gone.
        CREATE TABLE IF NOT EXISTS persons (
            id TEXT PRIMARY KEY, name TEXT NOT NULL, guest INTEGER NOT NULL DEFAULT 0, gone INTEGER NOT NULL DEFAULT 0
        );
        -- The tags that group channels, as typed, and in lower case to match whatever their case (docs/chat.md, Tags).
        CREATE TABLE IF NOT EXISTS tags (
            conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            tag TEXT NOT NULL, tag_key TEXT NOT NULL,
            PRIMARY KEY (conversation, tag_key)
        );
        CREATE INDEX IF NOT EXISTS ix_tags_key ON tags(tag_key);
        -- Guests somebody took out of a channel, so a tag it shares with another of theirs doesn't let them back in.
        -- Asking them in again does.
        CREATE TABLE IF NOT EXISTS removed (
            conversation TEXT NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            PRIMARY KEY (conversation, person)
        );
        -- Channels that stand on their own, at an address people ask to join at or join at (docs/chat.md, Spaces).
        CREATE TABLE IF NOT EXISTS spaces (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            -- What its address ends in, in small letters.
            slug TEXT NOT NULL UNIQUE,
            about TEXT,
            -- Who can join: ask, open or invited.
            joining TEXT NOT NULL,
            question TEXT,
            -- The channel somebody joining starts in, while it can be joined.
            start TEXT,
            created_by TEXT, created_at TEXT NOT NULL,
            -- Whether being in it together is enough to write to each other, where one of the two is a guest.
            messages INTEGER NOT NULL DEFAULT 1
        );
        -- Who has blocked whom. Neither can write to the other (docs/chat.md, Direct messages with guests).
        CREATE TABLE IF NOT EXISTS blocks (
            person TEXT NOT NULL, blocked TEXT NOT NULL, at TEXT NOT NULL,
            PRIMARY KEY (person, blocked)
        );
        -- Guests who have asked to join a space and haven't been answered. Until they are, they're in none of it.
        CREATE TABLE IF NOT EXISTS requests (
            space TEXT NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
            person TEXT NOT NULL,
            name TEXT NOT NULL,
            answer TEXT,
            asked_at TEXT NOT NULL,
            PRIMARY KEY (space, person)
        );
        -- What changed, numbered, so the apps can ask what changed since they last looked. A change is to one
        -- conversation (its messages, or what it is and who's in it), to one person (where they've read to, or what
        -- they're in), or to the list of open channels everybody with Chat sees.
        CREATE TABLE IF NOT EXISTS changes (
            number INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation TEXT, person TEXT, kind TEXT NOT NULL
        );
        PRAGMA user_version = 1;
        """;
}

/// <summary>Ids the chat makes: 32 lower-case hexadecimal digits, as accounts' are.</summary>
internal static class Ids
{
    public static string New() => System.Security.Cryptography.RandomNumberGenerator.GetHexString(32, lowercase: true);

    public static bool IsId(string? id) =>
        id is { Length: 32 } && id.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>A little help with SQLite's commands, so what each one says stays the point of it.</summary>
internal static class Sql
{
    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string text,
        params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public static int Run(SqliteConnection connection, SqliteTransaction? transaction, string text,
        params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, transaction, text, values);
        return command.ExecuteNonQuery();
    }

    public static long Number(SqliteConnection connection, SqliteTransaction? transaction, string text,
        params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, transaction, text, values);
        return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : 0;
    }

    public static List<T> Rows<T>(SqliteConnection connection, SqliteTransaction? transaction, string text,
        Func<SqliteDataReader, T> read, params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, transaction, text, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    public static string? Text(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static string Time(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset? Time(this SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal)
        ? null
        : DateTimeOffset.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
