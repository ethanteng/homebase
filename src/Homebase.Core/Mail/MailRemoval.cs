using System.Text;
using System.Text.Json;

namespace Homebase.Core.Mail;

/// <summary>
/// Whether an account's mail is taken off the provider's server once Uncloud has a safe copy of it (docs/mail.md,
/// Removing mail from the provider): never, or this long after each message arrived, 0 being right away.
/// </summary>
/// <param name="Unit">never, hours, days, weeks, months or years.</param>
/// <param name="Since">When it was last changed to what it is: nothing leaves until a backup that started later.</param>
public sealed record MailRemoval(string Unit, int Amount, DateTimeOffset? Since)
{
    public const string Never = "never";
    /// <summary>The most of any unit: a thousand years is as good as never, and a thousand hours is six weeks.</summary>
    public const int Most = 1000;

    public static readonly MailRemoval Off = new(Never, 0, null);
    public static readonly IReadOnlyList<string> Units = ["hours", "days", "weeks", "months", "years"];

    public bool On => Unit != Never;

    /// <summary>Messages that arrived by then are old enough to leave. Months and years are the calendar's.</summary>
    public DateTimeOffset Cutoff(DateTimeOffset now) => Unit switch
    {
        "hours" => now.AddHours(-Amount),
        "days" => now.AddDays(-Amount),
        "weeks" => now.AddDays(-7 * Amount),
        "months" => now.AddMonths(-Amount),
        "years" => now.AddYears(-Amount),
        _ => DateTimeOffset.MinValue,
    };

    /// <summary>What somebody chose, checked, without its time. Right away is 0 of any unit, kept as 0 hours.</summary>
    public static MailRemoval Choose(string? unit, int? amount)
    {
        var chosen = (unit ?? "").Trim().ToLowerInvariant();
        if (chosen == Never) return Off;
        if (!Units.Contains(chosen))
            throw new LibraryException("Choose how long after it arrives: hours, days, weeks, months or years, or never.", "invalid");
        if (amount is not (>= 0 and <= Most))
            throw new LibraryException($"Enter a number from 0 (right away) to {Most}.", "invalid");
        return amount == 0 ? new MailRemoval("hours", 0, null) : new MailRemoval(chosen, amount.Value, null);
    }

    /// <summary>Whether two settings take the same mail off, whenever each was chosen.</summary>
    public bool Same(MailRemoval other) => Unit == other.Unit && Amount == other.Amount;
}

/// <summary>
/// The host's backups, as taking mail off a provider's server needs them: whether they're on now, and when the last
/// backup that read every file started, in the storage they go to now. Null when there hasn't been one there.
/// </summary>
public sealed record MailBackups(bool On, DateTimeOffset? LastComplete);

/// <summary>Where a message Uncloud took off the server was then: a folder, and what it's for.</summary>
internal sealed record KeptPlace(string Folder, string? Role);

/// <summary>
/// A line of an account's removal list: a message Uncloud may take off the server, with the mailboxes it was in, its
/// Gmail labels and its flags, for an index rebuilt from the files to put it back where it was.
/// </summary>
internal sealed record RemovalEntry(string File, IReadOnlyList<KeptPlace> Places, IReadOnlyList<string> Labels, long Flags);

/// <summary>
/// A message Uncloud is taking off the server: its file here, where it is there, and what finds it if the server
/// doesn't say.
/// </summary>
internal sealed record RemovingMessage(long Id, string File, ulong? GmailId, string? MessageId, IReadOnlyList<MailPlace> Places);

/// <summary>
/// The list beside each account's messages, <c>removal.jsonl</c>, of every message Uncloud may take off its server. It
/// is in the backup with the messages, and the index isn't: an index rebuilt from the files reads it, so a message that
/// is only in Uncloud isn't taken for one deleted at the provider and thrown away 30 days later.
/// </summary>
public sealed partial class MailStore
{
    internal const string RemovalListName = "removal.jsonl";
    private static readonly JsonSerializerOptions ListJson = new(JsonSerializerDefaults.Web);

    private string RemovalListOf(string accountId)
    {
        var account = Path.GetDirectoryName(MessagesOf(accountId))!;
        var path = Path.Combine(account, RemovalListName);
        PathPolicy.RejectLink(path);
        return path;
    }

    /// <summary>
    /// Adds these to the account's list, and makes sure they're on the drive before anything is taken off the server:
    /// a backup that starts afterwards holds them.
    /// </summary>
    internal void NoteRemovable(string accountId, IReadOnlyCollection<RemovalEntry> entries)
    {
        if (entries.Count == 0) return;
        using var file = new FileStream(RemovalListOf(accountId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // A line cut short when the host stopped is ended first, so the next isn't joined to it.
        if (file.Length > 0)
        {
            file.Seek(-1, SeekOrigin.End);
            if (file.ReadByte() != '\n') file.WriteByte((byte)'\n');
        }
        file.Seek(0, SeekOrigin.End);
        var lines = new StringBuilder();
        foreach (var entry in entries) lines.Append(JsonSerializer.Serialize(entry, ListJson)).Append('\n');
        file.Write(new UTF8Encoding(false).GetBytes(lines.ToString()));
        file.Flush(flushToDisk: true);
    }

    /// <summary>What the account's list says of each message it names, the latest line for each.</summary>
    internal Dictionary<string, RemovalEntry> RemovalEntries(string accountId)
    {
        var entries = new Dictionary<string, RemovalEntry>(StringComparer.Ordinal);
        if (!MailAccount.IsId(accountId)) return entries;
        var path = Path.Combine(_root, accountId, RemovalListName);
        if (!File.Exists(path)) return entries;
        PathPolicy.RejectLink(path);
        foreach (var line in File.ReadLines(path))
        {
            try
            {
                if (JsonSerializer.Deserialize<RemovalEntry>(line, ListJson) is { File: { } name } entry && FileName().IsMatch(name))
                    entries[name] = entry with { Places = entry.Places ?? [], Labels = entry.Labels ?? [] };
            }
            catch (JsonException)
            {
                // Cut short when the host stopped: the line before it, written earlier, still says.
            }
        }
        return entries;
    }
}

/// <summary>
/// What Uncloud takes off a provider's server, in the index (docs/mail.md, Removing mail from the provider). A message
/// taken off is <see cref="Kept"/>: nowhere on the server is no longer deleted, and what somebody does to it is done in
/// the copy alone. It stays in the mailboxes it was in when it left (<c>kept</c>).
/// </summary>
internal sealed partial class MailIndex
{
    /// <summary>Uncloud took it off the server, or is taking it off, and keeps it whatever the server says.</summary>
    internal const int Kept = 1;

    /// <summary>Put back from its file, which the account's list names: the next look finds whether Uncloud took it off.</summary>
    internal const int Unsure = 2;

    /// <summary>Somewhere on the server, as the copy last read it.</summary>
    private const string OnServer = "EXISTS (SELECT 1 FROM locations l WHERE l.message = messages.id)";

    /// <summary>In a folder on the server, not only in its Trash, where taking it off may have got to before it stopped.</summary>
    private const string InAFolder = """
        EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                WHERE l.message = messages.id AND IFNULL(f.role, '') != 'trash')
        """;

    /// <summary>In Drafts, which stays on the server: the provider's own apps keep working on what's there.</summary>
    private const string InDrafts = """
        (EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                 WHERE l.message = messages.id AND f.role = 'drafts')
         OR EXISTS (SELECT 1 FROM labels lb WHERE lb.message = messages.id AND lb.label IN ('\Draft', '\Drafts')))
        """;

    /// <summary>Whether Uncloud took this message off the server and keeps it.</summary>
    public bool IsKept(long id) => Scalar($"SELECT 1 FROM messages WHERE id = $id AND removed = {Kept}", ("$id", id)) is not null;

    /// <summary>Whether Uncloud took it off the server, or may have: what's done to it is then done in the copy alone.</summary>
    public bool Removed(long id) => Scalar("SELECT 1 FROM messages WHERE id = $id AND removed != 0", ("$id", id)) is not null;

    /// <summary>
    /// Messages put back from their files that the list names, now every followed folder has been read: one found in a
    /// folder on the server follows it again, and is listed afresh, so it waits for a backup like anything else; one
    /// found nowhere, or only in the provider's Trash, where taking it off got to, was taken off by Uncloud, and is kept.
    /// That one joins the conversations of what it answers and what answers it, as what Uncloud took off Gmail does,
    /// which the look couldn't do while it might still have been there.
    /// </summary>
    public void Resolve(string account)
    {
        using var transaction = Begin();
        Execute($"""
            DELETE FROM kept WHERE message IN (SELECT id FROM messages WHERE account = $account AND removed = {Unsure} AND {InAFolder})
            """, ("$account", account));
        Execute($"UPDATE messages SET removed = 0, listed_at = NULL WHERE account = $account AND removed = {Unsure} AND {InAFolder}",
            ("$account", account));
        var off = new List<(long Id, string? MessageId, long? Thread)>();
        using (var command = Command($"""
                   UPDATE messages SET removed = {Kept} WHERE account = $account AND removed = {Unsure}
                   RETURNING id, message_id, gmail_thread
                   """, ("$account", account)))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                off.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
        foreach (var message in off) Thread(message.Id, account, message.MessageId, (ulong?)message.Thread);
        transaction.Commit();
    }

    /// <summary>
    /// Messages of the account, whole and out of Uncloud's Trash, that the list doesn't name yet, oldest first, with
    /// what it keeps of each.
    /// </summary>
    public IReadOnlyList<(long Id, RemovalEntry Entry)> Unlisted(string account, int count) => Entries($"""
        SELECT id, file, flags FROM messages
        WHERE account = $account AND downloaded = 1 AND removed = 0 AND deleted_at IS NULL AND listed_at IS NULL
        ORDER BY received, id LIMIT $count
        """, ("$account", account), ("$count", count));

    /// <summary>These are in the list, on the drive, from this time.</summary>
    public void Listed(IReadOnlyCollection<long> ids, DateTimeOffset at) =>
        Execute("UPDATE messages SET listed_at = $at WHERE id IN (SELECT value FROM json_each($ids)) AND listed_at IS NULL",
            ("$ids", JsonSerializer.Serialize(ids)), ("$at", at.ToUnixTimeMilliseconds()));

    /// <summary>What the list keeps of these, as they are now: written again as they leave, with where they were last.</summary>
    public IReadOnlyList<RemovalEntry> EntriesOf(IReadOnlyCollection<long> ids) =>
        [.. Entries("SELECT id, file, flags FROM messages WHERE id IN (SELECT value FROM json_each($ids))",
            ("$ids", JsonSerializer.Serialize(ids))).Select(each => each.Entry)];

    private List<(long Id, RemovalEntry Entry)> Entries(string sql, params (string Name, object? Value)[] parameters)
    {
        var rows = new List<(long Id, string File, long Flags)>();
        using (var command = Command(sql, parameters))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
        if (rows.Count == 0) return [];
        var ids = JsonSerializer.Serialize(rows.Select(row => row.Id));
        var places = new Dictionary<long, List<KeptPlace>>();
        using (var command = Command("""
                   SELECT l.message, l.folder, f.role FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                   WHERE l.message IN (SELECT value FROM json_each($ids)) AND IFNULL(f.role, '') != 'trash'
                   UNION
                   SELECT message, folder, role FROM kept WHERE message IN (SELECT value FROM json_each($ids))
                   ORDER BY 1, 2
                   """, ("$ids", ids)))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                if (!places.TryGetValue(reader.GetInt64(0), out var list)) places[reader.GetInt64(0)] = list = [];
                list.Add(new KeptPlace(reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        var labels = LabelsOf([.. rows.Select(row => row.Id)]);
        return [.. rows.Select(row => (row.Id, new RemovalEntry(row.File,
            places.TryGetValue(row.Id, out var at) ? at.DistinctBy(place => place.Folder).ToList() : [],
            labels.TryGetValue(row.Id, out var given) ? given : [], row.Flags)))];
    }

    /// <summary>
    /// Messages Uncloud is taking off the server that are still there (a look stopped partway, or the server kept one),
    /// and that may still go as <see cref="MarkForRemoval"/> says: named before the backup, and old enough.
    /// </summary>
    public IReadOnlyList<RemovingMessage> StillOnServer(string account, long cutoff, long backedUp, int count) =>
        Removing(Ids($"""
            SELECT id FROM messages
            WHERE account = $account AND removed = {Kept} AND {OnServer}
              AND listed_at IS NOT NULL AND listed_at < $backedUp AND received <= $cutoff
            ORDER BY id LIMIT $count
            """, ("$account", account), ("$cutoff", cutoff), ("$backedUp", backedUp), ("$count", count)));

    /// <summary>
    /// Messages Uncloud was taking off the server that are still in a folder there, and that the setting no longer
    /// takes off (turned off, or made longer): they follow the server again, as if they'd never been marked. One that
    /// had got as far as the provider's Trash stays kept: it's nowhere else there.
    /// </summary>
    public void Unmark(string account, long cutoff)
    {
        using var transaction = Begin();
        var ids = JsonSerializer.Serialize(Ids($"""
            SELECT id FROM messages WHERE account = $account AND removed = {Kept} AND {InAFolder} AND received > $cutoff
            """, ("$account", account), ("$cutoff", cutoff)));
        Execute("DELETE FROM kept WHERE message IN (SELECT value FROM json_each($ids))", ("$ids", ids));
        Execute("UPDATE messages SET removed = 0 WHERE id IN (SELECT value FROM json_each($ids))", ("$ids", ids));
        transaction.Commit();
    }

    /// <summary>
    /// Their files aren't here, though the index says they're whole: they're copied again, and nothing is taken off the
    /// server meanwhile. One Uncloud was taking off follows the server again.
    /// </summary>
    public void Lost(IReadOnlyCollection<long> ids)
    {
        using var transaction = Begin();
        var json = JsonSerializer.Serialize(ids);
        Execute($"DELETE FROM kept WHERE message IN (SELECT value FROM json_each($ids)) AND message IN (SELECT id FROM messages WHERE {OnServer})",
            ("$ids", json));
        Execute($"""
            UPDATE messages SET downloaded = 0, listed_at = NULL, removed = CASE WHEN {OnServer} THEN 0 ELSE removed END
            WHERE id IN (SELECT value FROM json_each($ids))
            """, ("$ids", json));
        transaction.Commit();
    }

    /// <summary>
    /// Marks to take off the server, oldest first, at most <paramref name="count"/> of the account's messages that may go:
    /// whole, named in the list before a backup that read every file started (<paramref name="backedUp"/>), arrived by
    /// <paramref name="cutoff"/>, on the server, not in Drafts, not in Uncloud's Trash, and with nothing somebody did
    /// still waiting for the provider. Each stays in the mailboxes it's in now. Times in milliseconds since 1970 in UTC.
    /// </summary>
    public IReadOnlyList<RemovingMessage> MarkForRemoval(string account, long cutoff, long backedUp, int count)
    {
        using var transaction = Begin();
        var ids = Ids($"""
            UPDATE messages SET removed = {Kept}
            WHERE id IN (
                SELECT id FROM messages
                WHERE account = $account AND removed = 0 AND downloaded = 1 AND deleted_at IS NULL
                  AND listed_at IS NOT NULL AND listed_at < $backedUp AND received <= $cutoff
                  AND {OnServer} AND NOT {InDrafts} AND {NoneWaiting}
                ORDER BY received, id LIMIT $count)
            RETURNING id
            """, ("$account", account), ("$backedUp", backedUp), ("$cutoff", cutoff), ("$count", count));
        Execute("""
            INSERT OR IGNORE INTO kept(message, folder, role)
            SELECT l.message, l.folder, f.role FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
            WHERE l.message IN (SELECT value FROM json_each($ids)) AND IFNULL(f.role, '') != 'trash'
            """, ("$ids", JsonSerializer.Serialize(ids)));
        var removing = Removing(ids);
        transaction.Commit();
        return removing;
    }

    /// <summary>Taken out of these places on the server. With none left there, it's in Uncloud alone.</summary>
    public void TakenOff(IReadOnlyCollection<(long Message, MailPlace Place)> places)
    {
        using var transaction = Begin();
        foreach (var (message, place) in places)
            Execute($"""
                DELETE FROM locations WHERE message = $id AND folder = $folder AND uid = $uid
                  AND message IN (SELECT id FROM messages WHERE id = $id AND removed = {Kept})
                """, ("$id", message), ("$folder", place.Folder), ("$uid", (long)place.Uid));
        transaction.Commit();
    }

    /// <summary>
    /// How many of the account's messages a setting would take off the server: those copied, which go after the next
    /// backup, and those still to copy, which follow once they're copied and backed up.
    /// </summary>
    public (long Copied, long NotCopied) RemovalCount(string account, long cutoff)
    {
        using var command = Command($"""
            SELECT COALESCE(SUM(downloaded = 1), 0), COALESCE(SUM(downloaded = 0), 0) FROM messages
            WHERE account = $account AND removed = 0 AND deleted_at IS NULL AND received <= $cutoff AND {OnServer} AND NOT {InDrafts}
            """, ("$account", account), ("$cutoff", cutoff));
        using var reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    /// <summary>How many of the account's messages Uncloud took off the server, which are in Uncloud alone, Trash and all.</summary>
    public long OnlyInUncloud(string account) =>
        Scalar("SELECT COUNT(*) FROM messages WHERE account = $account AND removed != 0", ("$account", account)) ?? 0;

    /// <summary>
    /// The account's folders as the server last listed them, and those that only mail Uncloud took off the server is in
    /// still: the mailboxes to show. A copy of a disconnected account put back from a backup has no others.
    /// </summary>
    public IReadOnlyList<(string Name, string? Role)> MailboxFolders(string account)
    {
        using var command = Command("""
            SELECT name, role, 0 FROM folders WHERE account = $account
            UNION
            SELECT DISTINCT k.folder, k.role, 1 FROM kept k JOIN messages m ON m.id = k.message WHERE m.account = $account
            ORDER BY 3
            """, ("$account", account));
        using var reader = command.ExecuteReader();
        var folders = new List<(string Name, string? Role)>();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            // As the server lists it, where it still does.
            if (folders.All(folder => folder.Name != name)) folders.Add((name, reader.IsDBNull(1) ? null : reader.GetString(1)));
        }
        return folders;
    }

    /// <summary>Where a message Uncloud took off the server was: the mailboxes it's in.</summary>
    private List<MailPlace> KeptPlaces(long id)
    {
        using var command = Command("SELECT folder, role FROM kept WHERE message = $id ORDER BY folder", ("$id", id));
        using var reader = command.ExecuteReader();
        var places = new List<MailPlace>();
        while (reader.Read()) places.Add(new MailPlace(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), 0, 0));
        return places;
    }

    /// <summary>The account's folder for this role, as the server last listed it.</summary>
    private string? FolderFor(string account, string role)
    {
        using var command = Command("SELECT name FROM folders WHERE account = $account AND role = $role ORDER BY name LIMIT 1",
            ("$account", account), ("$role", role));
        return command.ExecuteScalar() as string;
    }

    /// <summary>A message put back from its file that the list names: kept where the list says, until a look finds out.</summary>
    private void KeepRestored(long id, RemovalEntry entry)
    {
        Execute($"UPDATE messages SET removed = {Unsure}, flags = $flags WHERE id = $id", ("$id", id), ("$flags", entry.Flags));
        foreach (var place in entry.Places)
            Execute("INSERT OR IGNORE INTO kept(message, folder, role) VALUES ($id, $folder, $role)",
                ("$id", id), ("$folder", place.Folder), ("$role", place.Role));
        foreach (var label in entry.Labels)
            Execute("INSERT OR IGNORE INTO labels(message, label) VALUES ($id, $label)", ("$id", id), ("$label", label));
    }

    private List<long> Ids(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    private List<RemovingMessage> Removing(IReadOnlyCollection<long> ids)
    {
        var found = new List<(long Id, string File, ulong? GmailId, string? MessageId)>();
        using (var command = Command("""
                   SELECT id, file, gmail_id, message_id FROM messages WHERE id IN (SELECT value FROM json_each($ids)) ORDER BY id
                   """, ("$ids", JsonSerializer.Serialize(ids))))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                found.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : (ulong)reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
        return [.. found.Select(each => new RemovingMessage(each.Id, each.File, each.GmailId, each.MessageId, Places(each.Id)))];
    }
}
