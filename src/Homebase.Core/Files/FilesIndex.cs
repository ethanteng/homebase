using System.Globalization;
using System.IO.Compression;
using System.Text;
using Homebase.Core.Chat;
using Homebase.Core.Mail;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Files;

/// <summary>A file with the words somebody looked for in it.</summary>
/// <param name="Held">Why its words can't be given to an app, when they can't.</param>
internal sealed record FileFound(string Path, long Size, DateTimeOffset Changed, string? Held);

/// <summary>
/// What one account's files say, kept so they can be searched (docs/connected-apps.md, What's inside files). The files are
/// what's true: they're all looked at, though not opened, each time this is brought up to date, and only those that aren't as
/// they were are read. It's a file of its own in the account's hidden folder, made when an app is first let look inside files
/// and deleted when none may any more; it's left out of backups, since it can be made again.
/// </summary>
internal sealed class FilesIndex(LibraryService library, FileReader reader) : IDisposable
{
    public const string FileName = "files.db";

    /// <summary>What's changed when reading changes, so that everything is read again.</summary>
    private const int Version = 2;
    /// <summary>What read_by says of a file that couldn't be read just then.</summary>
    private const int NotJustNow = -1;
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromHours(1);
    /// <summary>A file changed this shortly before it was read may have been changed again in the same moment.</summary>
    private static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly SemaphoreSlim _reading = new(1, 1);
    private long _lookedAt = long.MinValue / 2;

    /// <summary>How soon the files are looked through again for what's changed.</summary>
    public TimeSpan LookEvery { get; set; } = TimeSpan.FromSeconds(10);

    private string Database => Path.Combine(Path.GetDirectoryName(PathPolicy.PrepareMetadata(library.Root))!, FileName);

    private SqliteConnection Open()
    {
        var path = Database;
        PathPolicy.RejectLink(path);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Sql.Run(connection, null, """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS files (
                    id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, size INTEGER NOT NULL, changed INTEGER NOT NULL,
                    read_by INTEGER NOT NULL DEFAULT 0, read_at INTEGER NOT NULL DEFAULT 0, rank INTEGER NOT NULL,
                    held TEXT, words BLOB
                );
                CREATE INDEX IF NOT EXISTS ix_files_unread ON files(read_by, rank, changed);
                -- What to find a file by. What it says is kept beside it, packed, for showing where that was found.
                CREATE VIRTUAL TABLE IF NOT EXISTS file_search USING fts5(
                    name, words, content = '', contentless_delete = 1, tokenize = 'unicode61 remove_diacritics 2'
                );
                """);
            // It holds what's in their files, which nobody else on the host has any business reading.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Brings the list of files up to date with the folder, and says how many are still to be read.</summary>
    public async Task<int> LookAsync(CancellationToken cancellationToken) => (await LookAsync(_ => true, cancellationToken)).All;

    /// <param name="may">Whether whoever asks may have a file.</param>
    /// <returns>How many are still to be read of all there are, and of those they may have.</returns>
    public async Task<(int All, int Allowed)> LookAsync(Func<string, bool> may, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            if (Environment.TickCount64 - _lookedAt >= LookEvery.TotalMilliseconds)
            {
                Match(connection, cancellationToken);
                _lookedAt = Environment.TickCount64;
            }
            return Unread(connection, may);
        }
        finally { _turn.Release(); }
    }

    private static (int All, int Allowed) Unread(SqliteConnection connection, Func<string, bool> may)
    {
        var unread = Sql.Rows(connection, null, $"SELECT path FROM files WHERE {StillToRead}", row => row.GetString(0),
            ("$by", Version), ("$not", NotJustNow), ("$then", (DateTimeOffset.UtcNow - TryAgainAfter).ToUnixTimeMilliseconds()));
        return (unread.Count, unread.Count(may));
    }

    private const string StillToRead = "(read_by / 10 != $by AND (read_by != $not OR read_at < $then))";

    private void Match(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var known = Sql.Rows(connection, null, "SELECT id, path, size, changed, read_by FROM files",
            row => (Id: row.GetInt64(0), Path: row.GetString(1), Size: row.GetInt64(2), Changed: row.GetInt64(3), ReadBy: row.GetInt64(4)))
            .ToDictionary(file => file.Path, StringComparer.Ordinal);
        // Pages in these are notes and lists, which apps have by other means, if at all.
        var areas = Notes.NotesService.Areas.Select(area => library.TopFolder(area.Folder)).OfType<string>().ToArray();
        var added = new List<(string Path, long Size, long Changed)>();
        var changed = new List<(long Id, long Size, long Changed)>();
        var there = new HashSet<string>(StringComparer.Ordinal);
        var drive = DriveFolders.At(library.Root);
        var away = drive?.Connected == false;
        foreach (var file in library.Files(cancellationToken))
        {
            if (!reader.Reads(file.Path)) continue;
            if (Pages.PageSource.IsPage(file.Path) && areas.Any(area => Pages.PageSource.Inside(file.Path, area))) continue;
            there.Add(file.Path);
            if (!known.TryGetValue(file.Path, out var was)) added.Add(file);
            else if (was.Size != file.Size || was.Changed != file.Changed) changed.Add((was.Id, file.Size, file.Changed));
            // This host can read it better than it could when it did.
            else if (was.ReadBy > 0 && was.ReadBy != ReadBy(file.Path)) changed.Add((was.Id, file.Size, file.Changed));
        }
        // A drive unplugged partway looks like everything having been deleted.
        library.FullPath("");
        away |= drive?.Connected == false;
        // And what's on the added one hasn't gone because that isn't connected.
        var gone = known.Values.Where(file => !there.Contains(file.Path) && !(away && drive!.HoldsRelative(file.Path))).ToList();
        if (added.Count + changed.Count + gone.Count == 0) return;

        using var transaction = connection.BeginTransaction();
        // Size and modification time don't establish a file's identity. A new path is read anew.
        foreach (var file in added)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sql.Run(connection, transaction, "INSERT INTO files(path, size, changed, rank) VALUES ($path, $size, $changed, $rank)",
                ("$path", file.Path), ("$size", file.Size), ("$changed", file.Changed), ("$rank", Rank(file.Path)));
        }
        foreach (var file in changed)
        {
            Sql.Run(connection, transaction, "UPDATE files SET size = $size, changed = $changed, read_by = 0, read_at = 0, held = NULL, words = NULL WHERE id = $id",
                ("$size", file.Size), ("$changed", file.Changed), ("$id", file.Id));
            Sql.Run(connection, transaction, "DELETE FROM file_search WHERE rowid = $id", ("$id", file.Id));
        }
        foreach (var file in gone)
        {
            Sql.Run(connection, transaction, "DELETE FROM files WHERE id = $id", ("$id", file.Id));
            Sql.Run(connection, transaction, "DELETE FROM file_search WHERE rowid = $id", ("$id", file.Id));
        }
        transaction.Commit();
    }

    /// <summary>Documents before pictures, which take longer and mostly say nothing.</summary>
    private static int Rank(string path) => FileWords.KindOf(path) switch { FileKind.Picture => 2, FileKind.Pdf => 1, _ => 0 };

    /// <summary>What read_by says of a file that's been read: the version that did, and how this host reads that kind.</summary>
    private long ReadBy(string path) => Version * 10 + reader.Version(path);

    /// <summary>
    /// Reads files that haven't been, the plainest and newest first, for about so long, and says whether there are more.
    /// Nothing waits for it but another that would do the same: searching goes on meanwhile, with what's been read so far.
    /// </summary>
    public async Task<bool> ReadAsync(TimeSpan about, CancellationToken cancellationToken)
    {
        var until = Environment.TickCount64 + (long)about.TotalMilliseconds;
        await _reading.WaitAsync(cancellationToken);
        try
        {
            while (await ReadOneAsync(cancellationToken))
                if (Environment.TickCount64 >= until) return true;
            return false;
        }
        finally { _reading.Release(); }
    }

    private async Task<bool> ReadOneAsync(CancellationToken cancellationToken)
    {
        (long Id, string Path, long Size, long Changed) next;
        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            next = Sql.Rows(connection, null, $"SELECT id, path, size, changed FROM files WHERE {StillToRead} ORDER BY rank, changed DESC LIMIT 1",
                row => (row.GetInt64(0), row.GetString(1), row.GetInt64(2), row.GetInt64(3)),
                ("$by", Version), ("$not", NotJustNow), ("$then", (DateTimeOffset.UtcNow - TryAgainAfter).ToUnixTimeMilliseconds())).FirstOrDefault();
        }
        finally { _turn.Release(); }
        if (next.Path is null || !library.HasRoomFor(next.Size)) return false;

        var started = DateTimeOffset.UtcNow;
        FileRead read;
        try { read = await reader.ReadAsync(library.FullPath(next.Path), cancellationToken); }
        catch (LibraryException) { read = new FileRead(null, Again: true); }
        var text = read.Text;
        var held = text is null ? null : SecretFiles.LooksLike(next.Path, text);
        // Read in the moment it was changed, there may be more to come.
        var settled = started.UtcTicks - next.Changed > SameMoment.Ticks;

        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            // Not if it's changed or gone since: it's read again then, or never.
            if (Sql.Run(connection, transaction, """
                UPDATE files SET read_by = $by, read_at = $at, held = $held, words = $words WHERE id = $id AND path = $path AND size = $size AND changed = $changed
                """, ("$by", read.Again || !settled ? NotJustNow : ReadBy(next.Path)),
                ("$at", settled ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0), ("$held", held),
                ("$words", string.IsNullOrWhiteSpace(text) ? null : Packed(text)), ("$id", next.Id), ("$path", next.Path), ("$size", next.Size), ("$changed", next.Changed)) > 0)
            {
                Sql.Run(connection, transaction, "DELETE FROM file_search WHERE rowid = $id", ("$id", next.Id));
                // One that's held back is found by its name alone: told that something in it matched, an app could find out what's in it by asking.
                Sql.Run(connection, transaction, "INSERT INTO file_search(rowid, name, words) VALUES ($id, $name, $words)",
                    ("$id", next.Id), ("$name", Named(next.Path)), ("$words", held is null ? text ?? "" : ""));
            }
            transaction.Commit();
        }
        finally { _turn.Release(); }
        if (!settled) await Task.Delay(SameMoment, cancellationToken);
        return true;
    }

    /// <summary>
    /// Files that say every one of these words, or are called them, the best first. Each word is looked for as the start of
    /// one, as in Mail and Notes.
    /// </summary>
    /// <param name="may">Whether whoever asks may have a file. Only those count, so that nothing is said of the rest by what's left out.</param>
    public async Task<IReadOnlyList<FileFound>> FindAsync(string query, Func<string, bool> may, int most, CancellationToken cancellationToken)
    {
        if (MailReader.Match(query) is not { } match) return [];
        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            connection.CreateFunction("may_have", may);
            return Sql.Rows(connection, null, """
                SELECT f.path, f.size, f.changed, f.held FROM file_search s JOIN files f ON f.id = s.rowid
                WHERE file_search MATCH $match AND f.read_by != 0 AND may_have(f.path)
                ORDER BY bm25(file_search, 4.0, 1.0), f.changed DESC LIMIT $most
                """, row => new FileFound(row.GetString(0), row.GetInt64(1), new DateTimeOffset(row.GetInt64(2), TimeSpan.Zero),
                    row.Text(3)), ("$match", match), ("$most", most));
        }
        finally { _turn.Release(); }
    }

    /// <summary>Reads the words of a single result on the requested page, if it's still the same indexed version.</summary>
    public async Task<string?> TextAsync(FileFound found, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            return Sql.Rows(connection, null, """
                SELECT words FROM files WHERE path = $path AND size = $size AND changed = $changed
                    AND held IS NULL AND words IS NOT NULL AND read_by != 0
                """, row => Unpacked((byte[])row.GetValue(0)), ("$path", found.Path), ("$size", found.Size),
                    ("$changed", found.Changed.UtcTicks)).SingleOrDefault();
        }
        finally { _turn.Release(); }
    }

    /// <summary>A file's name as words: what's between its dashes and dots too.</summary>
    private static string Named(string path) => Path.GetFileName(path).Replace('_', ' ');

    private static byte[] Packed(string text)
    {
        using var packed = new MemoryStream();
        using (var packing = new BrotliStream(packed, CompressionLevel.Fastest)) packing.Write(Encoding.UTF8.GetBytes(text));
        return packed.ToArray();
    }

    private static string Unpacked(byte[] words)
    {
        using var unpacking = new StreamReader(new BrotliStream(new MemoryStream(words), CompressionMode.Decompress), Encoding.UTF8);
        return unpacking.ReadToEnd();
    }

    /// <summary>Forgets what every file says: no app may look inside them any more.</summary>
    public async Task DeleteAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            var path = Database;
            foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            {
                PathPolicy.RejectLink(file);
                File.Delete(file);
            }
            _lookedAt = long.MinValue / 2;
        }
        finally { _turn.Release(); }
    }

    /// <summary>Whether there's anything kept of what's in the files of an account whose folder this is.</summary>
    public static bool IsIn(string root) => File.Exists(Path.Combine(root, ".homebase", FileName));

    public void Dispose()
    {
        _turn.Dispose();
        _reading.Dispose();
    }
}

/// <summary>Some of what a file says, around the words that were looked for in it.</summary>
public sealed record FileExcerpt(string Text, int? Page);

/// <summary>Finds where in a file the words that were looked for are.</summary>
internal static class FileExcerpts
{
    private const int Around = 320;
    private const int MostHits = 5000;

    /// <summary>Up to so many parts of a file that have most of the words, in the order they're in it.</summary>
    public static IReadOnlyList<FileExcerpt> Of(string text, string query, int most)
    {
        var wanted = MailReader.Words(query).Select(word => Folded(word.Trim('"', '*')).Text).Where(word => word.Length > 0).Distinct().ToArray();
        var (plain, at) = Folded(text);
        var hits = new List<(int At, int Word)>();
        for (var word = 0; word < wanted.Length; word++)
            for (var from = 0; hits.Count < MostHits && (from = plain.IndexOf(wanted[word], from, StringComparison.Ordinal)) >= 0; from += wanted[word].Length)
                if (from == 0 || !char.IsLetterOrDigit(plain[from - 1])) hits.Add((at[from], word));
        if (hits.Count == 0) return [];
        hits.Sort();

        // Each starting at one of the words, and as good as how many different ones are near it.
        var chosen = new List<(int From, int To)>();
        foreach (var (start, _) in hits.Select((hit, index) => (Start: hit.At, Words: Near(index))).OrderByDescending(one => one.Words).ThenBy(one => one.Start))
        {
            if (chosen.Count == most) break;
            var (from, to) = (Math.Max(0, start - Around / 4), Math.Min(text.Length, start + Around * 3 / 4));
            if (chosen.Any(other => from < other.To && other.From < to)) continue;
            chosen.Add((from, to));
        }
        var pages = text.Contains(FileWords.PageEnd);
        return chosen.Order().Select(part => new FileExcerpt(Cut(text, part.From, part.To),
            pages ? text.AsSpan(0, part.From + Around / 4 > text.Length ? text.Length : Math.Min(text.Length, part.From + Math.Min(Around / 4, part.To - part.From))).Count(FileWords.PageEnd) + 1 : null)).ToArray();

        int Near(int index)
        {
            var near = 0L;
            for (var next = index; next < hits.Count && hits[next].At < hits[index].At + Around * 3 / 4; next++) near |= 1L << Math.Min(hits[next].Word, 62);
            return System.Numerics.BitOperations.PopCount((ulong)near);
        }
    }

    /// <summary>Text with no capitals or accents, as it's searched, and where each character of it was.</summary>
    private static (string Text, int[] At) Folded(string text)
    {
        var plain = new StringBuilder(text.Length);
        var at = new List<int>(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character < 128)
            {
                plain.Append(char.ToLowerInvariant(character));
                at.Add(index);
                continue;
            }
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            var parts = char.IsSurrogate(character) ? character.ToString() : character.ToString().Normalize(NormalizationForm.FormD);
            plain.Append(char.ToLowerInvariant(parts[0]));
            at.Add(index);
        }
        return (plain.ToString(), [.. at]);
    }

    private static string Cut(string text, int from, int to)
    {
        // At a space, where there's one near, so that no word is cut in two.
        if (from > 0)
            for (var next = from; next < from + 30 && next < to; next++)
                if (char.IsWhiteSpace(text[next])) { from = next + 1; break; }
        if (to < text.Length)
            for (var last = to - 1; last > to - 30 && last > from; last--)
                if (char.IsWhiteSpace(text[last])) { to = last; break; }
        if (from > 0 && char.IsLowSurrogate(text[from])) from++;
        if (to < text.Length && to > from && char.IsLowSurrogate(text[to])) to--;
        var said = string.Join(' ', text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{(from > 0 ? "…" : "")}{said}{(to < text.Length ? "…" : "")}";
    }
}
