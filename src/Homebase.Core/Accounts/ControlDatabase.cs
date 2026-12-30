using Homebase.Core.Mail;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Accounts;

/// <summary>
/// The host's own database: who has an account, which sessions are live, which provider
/// connections, mail and calendar accounts, connected apps and synced computers belong to whom, what each account has set for itself,
/// where the host keeps everyone's files, and which folders on this computer files may be
/// brought in from. It lives beside the host's preferences rather than under the storage root,
/// so it is outside the reach of the per-user boundary it helps define, and nothing in it
/// travels with anybody's files.
/// </summary>
public sealed class ControlDatabase(string directory)
{
    /// <summary>Turns at changing who has what of each account's, which files and notes take together.</summary>
    internal Sharing.OwnerTurns Sharing { get; } = new();

    // A new import place and a new storage drive must never claim overlapping folders concurrently.
    internal Lock ImportPlaces { get; } = new();

    private readonly string _path = Path.Combine(directory, "homebase.db");

    /// <summary>
    /// One of the host's own settings — not an account's, and not a file's. The folder everybody's
    /// files live under is kept this way, and so is whether this host can be reached from outside.
    /// </summary>
    public string? Setting(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM host_settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO host_settings(key, value) VALUES ($key, $value)";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    public void RemoveSetting(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM host_settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }

    public SqliteConnection Open()
    {
        System.IO.Directory.CreateDirectory(directory);
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // Foreign keys are per-connection in SQLite, so this has to be said every time: it is
            // what makes deleting an account take its sessions and connector tokens with it.
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA foreign_keys = ON;
                CREATE TABLE IF NOT EXISTS host_settings (
                    key TEXT PRIMARY KEY, value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS users (
                    id TEXT PRIMARY KEY, username TEXT NOT NULL UNIQUE, display_name TEXT NOT NULL,
                    password_hash TEXT NOT NULL, is_admin INTEGER NOT NULL,
                    created_at TEXT NOT NULL, disabled_at TEXT
                );
                CREATE TABLE IF NOT EXISTS sessions (
                    token_hash TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    created_at TEXT NOT NULL, expires_at TEXT NOT NULL, seen_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_sessions_user ON sessions(user_id);
                CREATE TABLE IF NOT EXISTS connectors (
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    provider TEXT NOT NULL, account_name TEXT, secret BLOB NOT NULL,
                    connected_at TEXT NOT NULL,
                    PRIMARY KEY (user_id, provider)
                );
                CREATE TABLE IF NOT EXISTS user_settings (
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    key TEXT NOT NULL, value TEXT NOT NULL,
                    PRIMARY KEY (user_id, key)
                );
                -- A folder on this computer somebody adds files from. It is theirs alone unless they
                -- share it, which is a separate, deliberate step.
                CREATE TABLE IF NOT EXISTS import_places (
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, path TEXT NOT NULL, added_at TEXT NOT NULL,
                    owner_id TEXT REFERENCES users(id) ON DELETE CASCADE,
                    shared INTEGER NOT NULL DEFAULT 0
                );
                -- Syncthing's configuration is the whole host's. These say which account each
                -- paired computer and each synced folder belongs to, which Syncthing can't.
                CREATE TABLE IF NOT EXISTS sync_devices (
                    device_id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    name TEXT NOT NULL, added_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS sync_folders (
                    folder_id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL, added_at TEXT NOT NULL
                );
                -- Short-lived codes that pair a computer without a session. Only hashes are kept.
                CREATE TABLE IF NOT EXISTS pairing_codes (
                    code_hash TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    expires_at TEXT NOT NULL
                );
                -- Links somebody made to files of theirs, which anyone holding one can open without
                -- an account. The link is looked up by its hash; the link itself is kept sealed under
                -- host.key, only so its owner can copy it again. Paths are inside the owner's folder.
                CREATE TABLE IF NOT EXISTS share_links (
                    id TEXT PRIMARY KEY,
                    token_hash TEXT NOT NULL UNIQUE,
                    token BLOB NOT NULL,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    paths TEXT NOT NULL,
                    -- What the page it shares links to that goes with it, which is come to only from there.
                    linked TEXT NOT NULL DEFAULT '[]',
                    -- What people with it can do: view, comment, or edit (and download). can_download
                    -- is kept beside it, true only for edit, for a host taken back to an older version.
                    access TEXT NOT NULL DEFAULT 'view',
                    can_download INTEGER NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_share_links_user ON share_links(user_id);
                -- Comments on somebody's files, left through a link that lets people comment, or by
                -- the owner (docs/technical.md, Comments). They belong to the file, not to a link:
                -- everybody who can comment on it, through whichever link, reads the same ones. The
                -- path is inside the owner's folder and goes with the file when it's moved or renamed
                -- here. A reply names the comment it answers; a comment on a passage of a page keeps
                -- the words it was about, with a little either side, to find them again.
                CREATE TABLE IF NOT EXISTS share_comments (
                    id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    reply_to TEXT REFERENCES share_comments(id) ON DELETE CASCADE,
                    link_id TEXT,
                    author TEXT NOT NULL,
                    by_owner INTEGER NOT NULL,
                    author_key TEXT,
                    body TEXT NOT NULL,
                    quote TEXT, prefix TEXT, suffix TEXT,
                    resolved_at TEXT, resolved_by TEXT,
                    created_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_share_comments_file ON share_comments(user_id, path);

                -- Notes, notebooks and to-do lists somebody shares with other people here (docs/notes.md, Sharing with
                -- people): what, inside its owner's folder, with whom, and what they can do, as a link's access says it.
                -- The path goes with what's shared when it's moved or renamed here. seen_at is when whoever it's shared
                -- with first looked at it; until then it's new to them.
                CREATE TABLE IF NOT EXISTS note_shares (
                    id TEXT PRIMARY KEY,
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    person_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL, kind TEXT NOT NULL, access TEXT NOT NULL,
                    created_at TEXT NOT NULL, seen_at TEXT, in_files INTEGER NOT NULL DEFAULT 0,
                    UNIQUE (owner_id, person_id, path)
                );
                CREATE INDEX IF NOT EXISTS ix_note_shares_person ON note_shares(person_id);

                -- What somebody has made of a note or a list that's another person's: a favorite, put away, or where it
                -- is among their lists. It's theirs alone, so it's kept here and never in the page, as their own is.
                CREATE TABLE IF NOT EXISTS note_marks (
                    person_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    favorite INTEGER NOT NULL DEFAULT 0, archived INTEGER NOT NULL DEFAULT 0, place INTEGER,
                    PRIMARY KEY (person_id, owner_id, path)
                );
                -- Folders beside notes that are known to be the note's own and not only linked to from it, since whoever a
                -- note is shared with can have typed the link (docs/notes.md, Sharing with people).
                CREATE TABLE IF NOT EXISTS note_folders (
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    PRIMARY KEY (owner_id, path)
                );
                -- Files and folders people here share with each other from My files (docs/technical.md, Sharing with people
                -- here), by where each is in its owner's folder, and those of them that whoever has them has made favorites.
                CREATE TABLE IF NOT EXISTS file_shares (
                    id TEXT PRIMARY KEY,
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    person_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL, access TEXT NOT NULL,
                    created_at TEXT NOT NULL, seen_at TEXT,
                    UNIQUE (owner_id, person_id, path)
                );
                CREATE INDEX IF NOT EXISTS ix_file_shares_person ON file_shares(person_id);
                -- Companion folders approved when an owner shares a page. Editing the page cannot add grants.
                CREATE TABLE IF NOT EXISTS file_share_companions (
                    share_id TEXT NOT NULL REFERENCES file_shares(id) ON DELETE CASCADE,
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    PRIMARY KEY (share_id, path)
                );
                CREATE TABLE IF NOT EXISTS file_share_favorites (
                    person_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    owner_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    PRIMARY KEY (person_id, owner_id, path)
                );
                -- What each person has made a favorite of in My files (docs/technical.md, Favorites): where it is in
                -- their own folder, which goes with it when it's moved or renamed here.
                CREATE TABLE IF NOT EXISTS file_favorites (
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    path TEXT NOT NULL, added_at TEXT NOT NULL,
                    PRIMARY KEY (user_id, path)
                );
                -- Whose each account in the password vault is (docs/vault.md). Vaultwarden knows an
                -- account by an id of its own and an email address; this says which person here it
                -- is. Turned off for them, a row keeps when. A person deleted here leaves their row
                -- with nobody, which keeps the account turned off until an administrator deletes it
                -- or turns it on again from Settings.
                CREATE TABLE IF NOT EXISTS vault_accounts (
                    vault_id TEXT PRIMARY KEY,
                    user_id TEXT UNIQUE REFERENCES users(id) ON DELETE SET NULL,
                    email TEXT NOT NULL,
                    added_at TEXT NOT NULL,
                    off_at TEXT
                );
                -- Each person's own mail accounts (docs/mail.md): where to reach them, and the password,
                -- sealed under host.key for that person and that account alone.
                CREATE TABLE IF NOT EXISTS mail_accounts (
                    id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    address TEXT NOT NULL COLLATE NOCASE, provider TEXT NOT NULL, username TEXT NOT NULL,
                    imap_host TEXT NOT NULL, imap_port INTEGER NOT NULL, imap_security TEXT NOT NULL,
                    smtp_host TEXT NOT NULL, smtp_port INTEGER NOT NULL, smtp_security TEXT NOT NULL,
                    secret BLOB NOT NULL, added_at TEXT NOT NULL,
                    -- Whether its mail is taken off the provider's server once Uncloud has a safe copy, and how long
                    -- after it arrived (MailRemoval): never, or hours, days, weeks, months or years; since when.
                    remove_unit TEXT NOT NULL DEFAULT 'never', remove_amount INTEGER NOT NULL DEFAULT 0, remove_since TEXT,
                    -- What the apps mark it with (Mail.MailColors).
                    color TEXT NOT NULL DEFAULT 'blue',
                    UNIQUE (user_id, address)
                );
                -- Other addresses each mail account may send as (docs/mail.md, Sending as an alias), and what the
                -- last check found: works, refused, rewritten (sent from the account's own address instead), or
                -- unchecked; checking while a check runs.
                CREATE TABLE IF NOT EXISTS mail_aliases (
                    account_id TEXT NOT NULL REFERENCES mail_accounts(id) ON DELETE CASCADE,
                    address TEXT NOT NULL COLLATE NOCASE, name TEXT,
                    state TEXT NOT NULL, detail TEXT, checked_at TEXT, added_at TEXT NOT NULL,
                    PRIMARY KEY (account_id, address)
                );
                -- What goes below a message from each address (docs/mail.md, Signatures): the account's own, or one of
                -- its aliases, which uses the account's until it has one. As HTML and as text, and whether replies and
                -- forwards get it too. Pictures in it are named by their place on the host and kept beside the copy.
                CREATE TABLE IF NOT EXISTS mail_signatures (
                    account_id TEXT NOT NULL REFERENCES mail_accounts(id) ON DELETE CASCADE,
                    address TEXT NOT NULL COLLATE NOCASE,
                    html TEXT NOT NULL, text TEXT NOT NULL, replies INTEGER NOT NULL DEFAULT 1, saved_at TEXT NOT NULL,
                    PRIMARY KEY (account_id, address)
                );
                -- The phones each person's new-mail notifications go to (docs/mail.md, Notifications): the push address
                -- Apple gave the app on each, and whether it's a build from Xcode, which Apple's sandbox reaches. One
                -- for each sign-in, and gone with it.
                CREATE TABLE IF NOT EXISTS mail_devices (
                    session TEXT PRIMARY KEY REFERENCES sessions(token_hash) ON DELETE CASCADE,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    token TEXT NOT NULL, sandbox INTEGER NOT NULL, added_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_mail_devices_user ON mail_devices(user_id);
                -- Guests asked into a channel by link (docs/chat.md, Guests): people without an account, who reach
                -- nothing but the channels they're in. Each has a link of their own to come back by, found by its
                -- hash and kept sealed under host.key only so they can see it again. One who gave an email address can
                -- come back by that too: only its hash is kept, and no two guests have the same one.
                CREATE TABLE IF NOT EXISTS chat_guests (
                    id TEXT PRIMARY KEY, display_name TEXT NOT NULL,
                    invited_by TEXT REFERENCES users(id) ON DELETE SET NULL,
                    created_at TEXT NOT NULL, seen_at TEXT NOT NULL,
                    back_hash TEXT NOT NULL UNIQUE, back_token BLOB NOT NULL, email_hash TEXT
                );
                -- A guest's sign-ins, one for each browser, apart from accounts' sessions. Only hashes are kept.
                CREATE TABLE IF NOT EXISTS chat_guest_sessions (
                    token_hash TEXT PRIMARY KEY,
                    guest_id TEXT NOT NULL REFERENCES chat_guests(id) ON DELETE CASCADE,
                    created_at TEXT NOT NULL, expires_at TEXT NOT NULL, seen_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_chat_guest_sessions_guest ON chat_guest_sessions(guest_id);
                -- Links into a channel, made by somebody in it, as a shared link is kept: its hash to find it by, and
                -- a sealed copy for the people in the channel to copy again. The channel is in chat.db, so nothing
                -- cascades from it; one deleted turns its invitations off in code.
                CREATE TABLE IF NOT EXISTS chat_invitations (
                    id TEXT PRIMARY KEY, token_hash TEXT NOT NULL UNIQUE, token BLOB NOT NULL,
                    conversation_id TEXT NOT NULL,
                    created_by TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    created_at TEXT NOT NULL, expires_at TEXT, max_people INTEGER,
                    joined INTEGER NOT NULL DEFAULT 0, turned_off_at TEXT
                );
                CREATE INDEX IF NOT EXISTS ix_chat_invitations_conversation ON chat_invitations(conversation_id);
                -- The phones each person's chat notifications go to (docs/chat.md, Notifications): the push address Mail
                -- registers, kept apart so each can be turned off on its own. One for each sign-in, and gone with it.
                CREATE TABLE IF NOT EXISTS chat_devices (
                    session TEXT PRIMARY KEY REFERENCES sessions(token_hash) ON DELETE CASCADE,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    token TEXT NOT NULL, sandbox INTEGER NOT NULL, added_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_chat_devices_user ON chat_devices(user_id);
                -- Each person's own calendar accounts (docs/calendar.md): whose each is at its provider, where its CalDAV
                -- starts, and what unlocks it, sealed under host.key for that person and that account alone: an app
                -- password, Google's refresh token, or the link to a calendar, which is as good as a password. name is
                -- what the person called a calendar kept by a link. google_app is desktop or ios, the app of Uncloud's a
                -- Google token was given to, which alone can refresh it. status is ok, or sign_in once the provider stops
                -- taking what's here, until the account is connected again.
                CREATE TABLE IF NOT EXISTS calendar_accounts (
                    id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    provider TEXT NOT NULL, address TEXT NOT NULL COLLATE NOCASE, name TEXT,
                    server TEXT NOT NULL DEFAULT '', username TEXT,
                    sealed_secret BLOB NOT NULL, google_app TEXT, created_at TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'ok'
                );
                -- One of each account for a person. Not of calendars kept by a link: several can be at one site.
                CREATE UNIQUE INDEX IF NOT EXISTS ix_calendar_accounts_address ON calendar_accounts(user_id, server, address)
                    WHERE provider NOT IN ('proton', 'feed');
                -- What each person's booking pages are under (docs/calendar.md, Names in the address): /book/<name>, lower
                -- case. current is the one links are made with; any they had before leads to it. One is never anybody
                -- else's, even once its owner has gone, so a link sent out long ago never books with the wrong person.
                CREATE TABLE IF NOT EXISTS booking_names (
                    name TEXT PRIMARY KEY,
                    user_id TEXT REFERENCES users(id) ON DELETE SET NULL,
                    current INTEGER NOT NULL, created_at TEXT NOT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ix_booking_names_current ON booking_names(user_id) WHERE current = 1;
                -- Each booker's link to their own booking, by its hash: whose calendar it's in, and which one it is there.
                CREATE TABLE IF NOT EXISTS booking_manage (
                    token_hash TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    booking_id TEXT NOT NULL
                );
                -- Sign-ins to Google still to be taken back (docs/calendar.md, Signing in through Google), each written down
                -- before the account it was for goes, and gone once Google has been told. Nobody's here, since whoever it was
                -- may have been deleted: which Google account it is, is sealed along with the token.
                CREATE TABLE IF NOT EXISTS google_leaving (
                    id TEXT PRIMARY KEY, sealed BLOB NOT NULL, created_at TEXT NOT NULL
                );
                -- The phones each person is told on of what's booked with them (docs/calendar.md, The iPhone app): as Mail's
                -- and Chat's are, kept apart so each can be turned off on its own. One for each sign-in, and gone with it.
                CREATE TABLE IF NOT EXISTS calendar_devices (
                    session TEXT PRIMARY KEY REFERENCES sessions(token_hash) ON DELETE CASCADE,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    token TEXT NOT NULL, sandbox INTEGER NOT NULL, added_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_calendar_devices_user ON calendar_devices(user_id);
                -- The phones each person is told on of somebody at a room of theirs (docs/calls.md, The iPhone app). As the
                -- rest are, one for each sign-in, and gone with it.
                CREATE TABLE IF NOT EXISTS call_devices (
                    session TEXT PRIMARY KEY REFERENCES sessions(token_hash) ON DELETE CASCADE,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    token TEXT NOT NULL, sandbox INTEGER NOT NULL, added_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_call_devices_user ON call_devices(user_id);
                -- The phones that remind each person themselves (docs/calendar.md, Reminders), to have look again when what's
                -- coming changes. As the rest are, one for each sign-in, and gone with it.
                CREATE TABLE IF NOT EXISTS reminder_devices (
                    session TEXT PRIMARY KEY REFERENCES sessions(token_hash) ON DELETE CASCADE,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    token TEXT NOT NULL, sandbox INTEGER NOT NULL, added_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_reminder_devices_user ON reminder_devices(user_id);
                -- When each person last looked at Mail, Chat and Calendar, in milliseconds since 1970: the number on the
                -- iPhone app's icon is of what has come since (docs/ios.md, The number on the icon).
                CREATE TABLE IF NOT EXISTS looked (
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    section TEXT NOT NULL, looked_at INTEGER NOT NULL,
                    PRIMARY KEY (user_id, section)
                );
                -- Apps each person has let use something of theirs, Claude and others like it (docs/connected-apps.md): which
                -- app it is (client_id, the address of the document that describes it), what it's called, whose site it's
                -- from, and what it may do with their notes (none, read or change) and files (none, names or contents).
                CREATE TABLE IF NOT EXISTS connected_apps (
                    id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    client_id TEXT NOT NULL, name TEXT NOT NULL, host TEXT NOT NULL,
                    connected_at TEXT NOT NULL, used_at TEXT,
                    notes TEXT NOT NULL DEFAULT 'none', files TEXT NOT NULL DEFAULT 'none',
                    UNIQUE (user_id, client_id)
                );
                -- Folders in My files that each is kept out of, when it may search files. One that's renamed here is followed;
                -- one that's deleted stays, so that it's still left out if it's put back.
                CREATE TABLE IF NOT EXISTS connected_app_left_out (
                    app_id TEXT NOT NULL REFERENCES connected_apps(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    PRIMARY KEY (app_id, path)
                );
                -- The mail accounts each may read. One that's disconnected goes from here too, its kept copy with it.
                CREATE TABLE IF NOT EXISTS connected_app_mail (
                    app_id TEXT NOT NULL REFERENCES connected_apps(id) ON DELETE CASCADE,
                    account_id TEXT NOT NULL REFERENCES mail_accounts(id) ON DELETE CASCADE,
                    PRIMARY KEY (app_id, account_id)
                );
                -- Each place an app is connected from (two computers with Claude Code are two), by the key it renews with,
                -- which changes every time it's used; the one before it is kept to tell a lost answer from a stolen key.
                -- Only hashes are kept.
                CREATE TABLE IF NOT EXISTS connected_app_keys (
                    id TEXT PRIMARY KEY,
                    app_id TEXT NOT NULL REFERENCES connected_apps(id) ON DELETE CASCADE,
                    renew_hash TEXT NOT NULL UNIQUE, before_hash TEXT,
                    renewed_at TEXT NOT NULL, expires_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_connected_app_keys_app ON connected_app_keys(app_id);
                CREATE INDEX IF NOT EXISTS ix_connected_app_keys_before ON connected_app_keys(before_hash);
                -- Every spent renewing key stays recognizable until its connection is gone, including superseded answers.
                CREATE TABLE IF NOT EXISTS connected_app_spent (
                    token_hash TEXT PRIMARY KEY,
                    key_id TEXT NOT NULL REFERENCES connected_app_keys(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS ix_connected_app_spent_key ON connected_app_spent(key_id);
                -- What an app reads with, for an hour at a time.
                CREATE TABLE IF NOT EXISTS connected_app_access (
                    token_hash TEXT PRIMARY KEY,
                    key_id TEXT NOT NULL REFERENCES connected_app_keys(id) ON DELETE CASCADE,
                    expires_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_connected_app_access_key ON connected_app_access(key_id);
                -- What each app has looked for, read and changed, for the person whose it is, for 30 days: in their mail,
                -- their notes or their files (area), and which change it was, for one that can be undone.
                CREATE TABLE IF NOT EXISTS connected_app_activity (
                    id INTEGER PRIMARY KEY,
                    app_id TEXT NOT NULL REFERENCES connected_apps(id) ON DELETE CASCADE,
                    at TEXT NOT NULL, kind TEXT NOT NULL, what TEXT NOT NULL, detail TEXT NOT NULL,
                    area TEXT NOT NULL DEFAULT 'mail', change_id TEXT
                );
                CREATE INDEX IF NOT EXISTS ix_connected_app_activity_app ON connected_app_activity(app_id, id);
                -- What each has done to the person's notes and notebooks, for undoing it: where the thing is now (path),
                -- what it takes to put it back (back, as JSON), how the app left the note (left_as, a hash of what it says),
                -- and what was different (diff). What a note said before is in Trash, and nowhere else.
                CREATE TABLE IF NOT EXISTS connected_app_changes (
                    id TEXT PRIMARY KEY,
                    app_id TEXT NOT NULL REFERENCES connected_apps(id) ON DELETE CASCADE,
                    at TEXT NOT NULL, kind TEXT NOT NULL, path TEXT NOT NULL, back TEXT NOT NULL,
                    left_as TEXT, diff TEXT, undone INTEGER NOT NULL DEFAULT 0, seen INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS ix_connected_app_changes_app ON connected_app_changes(app_id, at);
                -- What each person's folder on the added drive is called in their files (AddedDrive). The drive itself is in host_settings.
                CREATE TABLE IF NOT EXISTS drive_folders (
                    user_id TEXT PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
                    name TEXT NOT NULL
                );
                -- Each person's OpenClaw (docs/openclaw.md): the computer it's on, and which start of it was here last (run).
                -- Only hashes are kept, of its key and of the code it connected with, which it can send twice.
                CREATE TABLE IF NOT EXISTS openclaw_links (
                    user_id TEXT PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
                    key_hash TEXT NOT NULL UNIQUE, code_hash TEXT NOT NULL,
                    name TEXT NOT NULL, version TEXT NOT NULL,
                    connected_at TEXT NOT NULL, seen_at TEXT NOT NULL, run TEXT
                );
                CREATE TABLE IF NOT EXISTS openclaw_codes (
                    user_id TEXT PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
                    code_hash TEXT NOT NULL UNIQUE, expires_at TEXT NOT NULL
                );
                -- What they and it have said (kind mine or reply), and what it's asked to run (ask, with where in folder and
                -- until when in expires_at). answers is the message a reply is to, for one that is.
                CREATE TABLE IF NOT EXISTS openclaw_messages (
                    number INTEGER PRIMARY KEY AUTOINCREMENT,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    id TEXT NOT NULL, kind TEXT NOT NULL, text TEXT NOT NULL, at TEXT NOT NULL, state TEXT NOT NULL,
                    answers TEXT, folder TEXT, expires_at TEXT,
                    UNIQUE (user_id, id)
                );
                -- Rooms for calls (docs/calls.md, Rooms and links): each person's own (own), and any they've added. path is
                -- what its link ends in, and ask whether guests are let in one by one. name is null for one's own until it's given one.
                CREATE TABLE IF NOT EXISTS call_rooms (
                    id TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    name TEXT, path TEXT NOT NULL UNIQUE, ask INTEGER NOT NULL DEFAULT 1,
                    own INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ix_call_rooms_own ON call_rooms(user_id) WHERE own = 1;
                CREATE INDEX IF NOT EXISTS ix_call_rooms_user ON call_rooms(user_id);
                -- Links to calls that aren't a room's: an event's or a booking's (event), which lasts as long as an event of its
                -- maker's has it, and one started there and then (now), which lasts a day. Only hashes are kept.
                CREATE TABLE IF NOT EXISTS call_links (
                    token_hash TEXT PRIMARY KEY,
                    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                    kind TEXT NOT NULL, created_at TEXT NOT NULL
                );
                PRAGMA user_version = 27;
                """;
            command.ExecuteNonQuery();
            OwnPlaces(connection);
            LinkLevels(connection);
            KeepMailOn(connection);
            RemoveMail(connection);
            ColorMail(connection);
            MoreForApps(connection);
            NotesInFiles(connection);
            LinkedToo(connection);
            GuestEmails(connection);
            // Password hashes and sealed tokens live here; nobody else on the host needs to read it.
            if (!OperatingSystem.IsWindows() && File.Exists(_path))
                File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Folders on this computer used to belong to nobody and be open to everybody. A host from then
    /// gets the columns that say whose each one is, and every folder already there is given to the
    /// longest-standing administrator and left shared: adding one then came with the warning that
    /// everyone here could read it, so sharing was what whoever added it chose. Taking it away from
    /// people who may be halfway through bringing it home is not a decision to make for them.
    /// </summary>
    private static void OwnPlaces(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('import_places') WHERE name = 'owner_id'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock: two requests opening the database at once would
        // otherwise both find the column missing, and the second to add it would fail.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            ALTER TABLE import_places ADD COLUMN owner_id TEXT REFERENCES users(id) ON DELETE CASCADE;
            ALTER TABLE import_places ADD COLUMN shared INTEGER NOT NULL DEFAULT 0;
            UPDATE import_places SET shared = 1, owner_id = (
                SELECT id FROM users WHERE is_admin = 1 AND disabled_at IS NULL ORDER BY created_at, id LIMIT 1);
            """;
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Links from before they had levels could only be looked at, or looked at and downloaded. Each
    /// becomes a Viewer link: downloading is an editor's now, and nobody chose to let those people
    /// edit, so a link that let them download no longer does (docs/technical.md, Sharing by link).
    /// </summary>
    private static void LinkLevels(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('share_links') WHERE name = 'access'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            ALTER TABLE share_links ADD COLUMN access TEXT NOT NULL DEFAULT 'view';
            UPDATE share_links SET can_download = 0;
            """;
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Mail accounts from before Uncloud could take mail off a provider's server get the setting, as never: nothing
    /// leaves anybody's server until they say so (docs/mail.md, Removing mail from the provider).
    /// </summary>
    private static void RemoveMail(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('mail_accounts') WHERE name = 'remove_unit'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            ALTER TABLE mail_accounts ADD COLUMN remove_unit TEXT NOT NULL DEFAULT 'never';
            ALTER TABLE mail_accounts ADD COLUMN remove_amount INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE mail_accounts ADD COLUMN remove_since TEXT;
            """;
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Apps could only read mail at first. One connected then may do no more until its person says so, and all it had done
    /// was in their mail.
    /// </summary>
    private static void MoreForApps(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('connected_apps') WHERE name = 'notes'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            ALTER TABLE connected_apps ADD COLUMN notes TEXT NOT NULL DEFAULT 'none';
            ALTER TABLE connected_apps ADD COLUMN files TEXT NOT NULL DEFAULT 'none';
            ALTER TABLE connected_app_activity ADD COLUMN area TEXT NOT NULL DEFAULT 'mail';
            ALTER TABLE connected_app_activity ADD COLUMN change_id TEXT;
            """;
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// A notebook shared before it was kept whether that was from My files may have been, and is a folder, so it's in My files
    /// for whoever has it from now on, except a root notebook which only shares notes straight in the folder. A note or a
    /// list by itself is most likely from Notes, and stays there.
    /// </summary>
    private static void NotesInFiles(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('note_shares') WHERE name = 'in_files'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            ALTER TABLE note_shares ADD COLUMN in_files INTEGER NOT NULL DEFAULT 0;
            UPDATE note_shares SET in_files = 1 WHERE kind = 'notebook' AND instr(path, '/') > 0;
            """;
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>A link from before what a page links to could go with it has only what it shares.</summary>
    private static void LinkedToo(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('share_links') WHERE name = 'linked'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = "ALTER TABLE share_links ADD COLUMN linked TEXT NOT NULL DEFAULT '[]'";
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Chat's guests from before they could give an email address have none, and come back by their links as they did.
    /// The index is made here, not with the table, since a host from then has no column for it until now.
    /// </summary>
    private static void GuestEmails(SqliteConnection connection)
    {
        using var made = connection.CreateCommand();
        made.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ix_chat_guests_email'";
        if (Convert.ToInt64(made.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        made.Transaction = transaction;
        if (Convert.ToInt64(made.ExecuteScalar()) > 0) return;
        using var columns = connection.CreateCommand();
        columns.Transaction = transaction;
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('chat_guests') WHERE name = 'email_hash'";
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = (Convert.ToInt64(columns.ExecuteScalar()) > 0 ? "" : "ALTER TABLE chat_guests ADD COLUMN email_hash TEXT;")
            + "CREATE UNIQUE INDEX ix_chat_guests_email ON chat_guests(email_hash)";
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Mail accounts from before their color could be chosen keep the one the web app gave them: each person's in the
    /// order they were connected, round again after six (Mail.MailColors.Before).
    /// </summary>
    private static void ColorMail(SqliteConnection connection)
    {
        using var columns = connection.CreateCommand();
        columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('mail_accounts') WHERE name = 'color'";
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        columns.Transaction = transaction;
        if (Convert.ToInt64(columns.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = "ALTER TABLE mail_accounts ADD COLUMN color TEXT NOT NULL DEFAULT 'blue'";
        migrate.ExecuteNonQuery();
        var accounts = new List<(string Id, string UserId)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, user_id FROM mail_accounts ORDER BY user_id, added_at, id";
            using var reader = read.ExecuteReader();
            while (reader.Read()) accounts.Add((reader.GetString(0), reader.GetString(1)));
        }
        using var color = connection.CreateCommand();
        color.Transaction = transaction;
        color.CommandText = "UPDATE mail_accounts SET color = $color WHERE id = $id";
        var id = color.Parameters.Add("$id", SqliteType.Text);
        var chosen = color.Parameters.Add("$color", SqliteType.Text);
        foreach (var group in accounts.GroupBy(account => account.UserId))
            foreach (var (account, index) in group.Select((account, index) => (account, index)))
            {
                id.Value = account.Id;
                chosen.Value = MailColors.All[index % MailColors.Before];
                color.ExecuteNonQuery();
            }
        transaction.Commit();
    }

    /// <summary>
    /// Mail used to be open to everybody, before People could turn it on for a person (Mail.MailPeople). A host from
    /// then keeps it on for whoever had already connected an account, so a copy partway through doesn't stop for
    /// want of a switch nobody had; everybody else starts with it off. Done once, and said so in the host's settings,
    /// so somebody an administrator turns it off for stays off.
    /// </summary>
    private static void KeepMailOn(SqliteConnection connection)
    {
        using var done = connection.CreateCommand();
        done.CommandText = "SELECT COUNT(*) FROM host_settings WHERE key = 'mail_people'";
        if (Convert.ToInt64(done.ExecuteScalar()) > 0) return;
        // Checked again under the write lock, as OwnPlaces is.
        using var transaction = connection.BeginTransaction(deferred: false);
        done.Transaction = transaction;
        if (Convert.ToInt64(done.ExecuteScalar()) > 0) return;
        using var migrate = connection.CreateCommand();
        migrate.Transaction = transaction;
        migrate.CommandText = """
            INSERT OR IGNORE INTO user_settings(user_id, key, value) SELECT DISTINCT user_id, 'mail', $now FROM mail_accounts;
            INSERT INTO host_settings(key, value) VALUES ('mail_people', $now);
            """;
        migrate.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        migrate.ExecuteNonQuery();
        transaction.Commit();
    }
}
