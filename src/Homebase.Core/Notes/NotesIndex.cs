using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Chat;
using Homebase.Core.Pages;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Notes;

/// <summary>Which of the folders at the top of My files a page is in, which says what it is here.</summary>
internal static class NoteAreas
{
    public const string Notes = "notes";
    public const string Evernote = "evernote";
    public const string Notion = "notion";
    public const string Lists = "lists";
}

/// <summary>What's in an account's notes and to-do lists, as of now.</summary>
/// <param name="Folders">What each area's folder is called on the drive, for those that are there.</param>
/// <param name="Empty">Folders in Notes with no files in them, which are notebooks though no note is in one.</param>
/// <param name="Reading">How many pages are still to be read, and listed by their names until then.</param>
internal sealed record NotesSeen(IReadOnlyDictionary<string, string> Folders, IReadOnlyList<string> Empty, int Reading);

/// <summary>
/// What notes and to-do lists hold, kept in the account's index so that a list of thousands needn't read them all
/// (docs/notes.md, The index). The files are what's true: each time this is used they're all looked at, though not
/// opened, and only those that aren't as they were are read. It can be thrown away at any time, and is made again.
/// </summary>
internal sealed partial class NotesIndex(LibraryService library) : IDisposable
{
    /// <summary>How long a request reads pages for before it answers with what there is and the rest are read after it.</summary>
    public TimeSpan ReadFor { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// A page changed this shortly before it was read may have been changed again in the same moment, as a drive
    /// tells moments apart, so it's read once more.
    /// </summary>
    private static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(1);

    private const int AtOnce = 50;

    /// <summary>
    /// What read_by says of a page that couldn't be opened just then: a drive that hiccupped, say. What was known of it is
    /// kept, and it's tried again once <see cref="TryAgainAfter"/> has gone by.
    /// </summary>
    private const int NotJustNow = -1;

    /// <summary>How long before a page that couldn't be opened is tried again.</summary>
    public TimeSpan TryAgainAfter { get; set; } = TimeSpan.FromSeconds(30);

    private static readonly EnumerationOptions Readable = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private int _readingOn;

    private sealed record Page(string Path, string Area, string? Notebook, long Size, long Changed, bool Conflict);

    private sealed record Kept(long Id, string Area, string? Notebook, long Size, long Changed, long ReadBy, long ReadAt);

    /// <summary>Brings the index up to the files as they are and asks it something, with nothing else changing it meanwhile.</summary>
    public async Task<T> AskAsync<T>(Func<SqliteConnection, NotesSeen, T> ask, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            var folders = Folders();
            var (pages, empty) = Walk(folders, cancellationToken);
            // A drive unplugged partway looks like everything having been deleted.
            PathPolicy.Resolve(library.Root, "");
            using var connection = Open();
            var changed = Match(connection, pages, cancellationToken);
            var until = Environment.TickCount64 + (long)ReadFor.TotalMilliseconds;
            int read;
            do
            {
                read = ReadSome(connection, AtOnce, until, cancellationToken);
                changed |= read > 0;
            }
            while (read == AtOnce && Environment.TickCount64 < until);
            if (changed) await AttachAsync(connection, cancellationToken);
            KnowTimes(connection);
            var reading = CountReading(connection);
            var answer = ask(connection, new NotesSeen(folders, empty, reading));
            if (reading > 0) ReadOn();
            return answer;
        }
        finally { _turn.Release(); }
    }

    /// <summary>How many pages still need reading, optionally limited to the pages in a share.</summary>
    internal static int CountReading(SqliteConnection connection, string? within = null, params (string, object?)[] values) =>
        (int)Sql.Number(connection, null,
            "SELECT COUNT(*) FROM note_pages WHERE read_by NOT IN ($by, $not)" + (within is null ? "" : " AND " + within),
            [.. values, ("$by", NoteReading.Version), ("$not", NotJustNow)]);

    /// <summary>Has a page read again the next time anything is asked, whatever its file looks like.</summary>
    public async Task ReadAgainAsync(string path, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            using var connection = Open();
            Sql.Run(connection, null, "UPDATE note_pages SET read_by = 0 WHERE path = $path", ("$path", path));
        }
        finally { _turn.Release(); }
    }

    /// <summary>
    /// What a to-do is known by: its page and what it says. Where several lines of the page say the same, it's also which
    /// of how many it is and its day, so that when one of them goes, what was asked of it finds nothing rather than another.
    /// </summary>
    public static string TodoId(string path, TaskLine line) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(line.Same == 1
            ? $"{path}\n{line.Words}"
            : string.Create(CultureInfo.InvariantCulture,
                $"{path}\n{line.Words}\n{line.Nth}/{line.Same}\n{(line.Day is { } day ? TaskLines.Text(day) : "")}"))).AsSpan(0, 16));

    public void Dispose() => _stop.Cancel();

    private Dictionary<string, string> Folders()
    {
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (area, name) in NotesService.Areas)
            if (library.TopFolder(name) is { } called) folders[area] = called;
        return folders;
    }

    private static (List<Page> Pages, List<string> Empty) Walk(
        IReadOnlyDictionary<string, string> areas, string root, CancellationToken cancellationToken)
    {
        var pages = new List<Page>();
        var empty = new List<string>();
        var pictures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (area, top) in areas)
        {
            // Notes straight in Evernote or Notion are in a notebook of that name; straight in Notes, in none.
            var folders = new Stack<(string Path, int Depth, string? Notebook)>(
                [(top, 0, area is NoteAreas.Evernote or NoteAreas.Notion ? top : null)]);
            while (folders.TryPop(out var folder))
            {
                FileSystemInfo[] entries;
                // Gone, or shut away, since it was found: as if it weren't there.
                try { entries = new DirectoryInfo(Path.Combine(root, folder.Path)).GetFileSystemInfos("*", Readable); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                var stems = entries.Where(entry => entry is FileInfo && PageSource.IsPage(entry.Name))
                    .Select(entry => Path.GetFileNameWithoutExtension(entry.Name)).ToHashSet(StringComparer.Ordinal);
                var files = false;
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (entry.Name.StartsWith('.') || entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        var path = $"{folder.Path}/{entry.Name}";
                        if (entry is DirectoryInfo)
                        {
                            // An Evernote note's attachments, some of which can be web pages that are no note. Anywhere
                            // else it could be a notebook somebody called that, whose notes are never to go missing.
                            var kept = entry.Name.EndsWith(" files", StringComparison.Ordinal) && stems.Contains(entry.Name[..^6]);
                            if (kept && area == NoteAreas.Evernote) continue;
                            if (kept) pictures.Add(path);
                            folders.Push((path, folder.Depth + 1, folder.Depth == 0 && area != NoteAreas.Lists ? path : folder.Notebook));
                            continue;
                        }
                        files = true;
                        if (!PageSource.IsPage(entry.Name)) continue;
                        pages.Add(new Page(path, area, folder.Notebook, ((FileInfo)entry).Length, entry.LastWriteTimeUtc.Ticks,
                            SyncConflict().IsMatch(entry.Name)));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
                }
                if (area == NoteAreas.Notes && folder.Depth == 1 && !files && !pictures.Contains(folder.Path)) empty.Add(folder.Path);
            }
        }
        return (pages, empty);
    }

    private (List<Page> Pages, List<string> Empty) Walk(IReadOnlyDictionary<string, string> areas, CancellationToken cancellationToken) =>
        Walk(areas, library.Root, cancellationToken);

    /// <summary>
    /// Has the index hold these pages and no others, with any that aren't as they were when read to be read again, and says
    /// whether anything was different.
    /// </summary>
    private bool Match(SqliteConnection connection, List<Page> pages, CancellationToken cancellationToken)
    {
        var kept = new Dictionary<string, Kept>(StringComparer.Ordinal);
        using (var command = Sql.Command(connection, null, "SELECT path, id, area, notebook, size, changed, read_by, read_at FROM note_pages"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                kept[reader.GetString(0)] = new Kept(reader.GetInt64(1), reader.GetString(2), reader.Text(3), reader.GetInt64(4),
                    reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7));

        var different = new List<(Page Page, Kept? Was)>();
        var now = DateTime.UtcNow.Ticks;
        foreach (var page in pages)
        {
            kept.Remove(page.Path, out var was);
            if (was is null || was.Size != page.Size || was.Changed != page.Changed || was.Area != page.Area || was.Notebook != page.Notebook
                || (was.ReadBy == NotJustNow ? now - was.ReadAt >= TryAgainAfter.Ticks
                    : was.ReadBy != 0 && Math.Abs(was.ReadAt - page.Changed) < SameMoment.Ticks))
                different.Add((page, was));
        }
        if (different.Count == 0 && kept.Count == 0) return false;

        using var transaction = connection.BeginTransaction();
        foreach (var gone in kept.Values)
        {
            Sql.Run(connection, transaction, "DELETE FROM note_todos WHERE page = $id", ("$id", gone.Id));
            Sql.Run(connection, transaction, "DELETE FROM note_search WHERE rowid = $id", ("$id", gone.Id));
            Sql.Run(connection, transaction, "DELETE FROM note_pages WHERE id = $id", ("$id", gone.Id));
        }
        foreach (var (page, was) in different)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (was is null)
                // Listed by its file's name and date until it's read. Two names that aren't quite text can come out the
                // same, and then one of them is listed rather than neither.
                Sql.Run(connection, transaction, """
                    INSERT INTO note_pages(path, area, notebook, size, changed, conflict, read_by, read_at, title, words, dated, kind)
                    VALUES ($path, $area, $notebook, $size, $changed, $conflict, 0, 0, $title, '', $dated, 'other')
                    ON CONFLICT(path) DO NOTHING
                    """, ("$path", page.Path), ("$area", page.Area), ("$notebook", page.Notebook), ("$size", page.Size),
                    ("$changed", page.Changed), ("$conflict", page.Conflict ? 1 : 0),
                    ("$title", Path.GetFileNameWithoutExtension(page.Path)), ("$dated", Milliseconds(page.Changed)));
            else
                Sql.Run(connection, transaction, """
                    UPDATE note_pages SET area = $area, notebook = $notebook, size = $size, changed = $changed, read_by = 0 WHERE id = $id
                    """, ("$area", page.Area), ("$notebook", page.Notebook), ("$size", page.Size), ("$changed", page.Changed), ("$id", was.Id));
        }
        transaction.Commit();
        return true;
    }

    /// <summary>
    /// Marks the web pages that are attached to a note, which aren't notes themselves: a note from Evernote can have any
    /// file attached, and takes them along wherever it's moved. Whether they are is the library's to say, so that what's
    /// listed and what goes with the note are never at odds. Those still where Evernote's notes land aren't here at all.
    /// </summary>
    private async Task AttachAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var pages = Sql.Rows(connection, null,
            "SELECT id, path, attached FROM note_pages WHERE area != $lists AND (attached = 1 OR path LIKE '% files/%')",
            row => (Id: row.GetInt64(0), Path: row.GetString(1), Attached: row.GetInt64(2) != 0), ("$lists", NoteAreas.Lists));
        foreach (var folder in pages.GroupBy(page => page.Path[..page.Path.LastIndexOf('/')], StringComparer.Ordinal))
        {
            var attached = false;
            if (folder.Key.EndsWith(" files", StringComparison.Ordinal))
            {
                var note = folder.Key[..^6] + ".";
                foreach (var beside in Sql.Rows(connection, null, "SELECT path FROM note_pages WHERE path COLLATE NOCASE IN ($html, $htm)",
                             row => row.GetString(0), ("$html", note + "html"), ("$htm", note + "htm")))
                    attached |= beside.StartsWith(note, StringComparison.Ordinal) && await library.HasPagesAttachedAsync(beside, cancellationToken);
            }
            foreach (var page in folder.Where(page => page.Attached != attached))
                Sql.Run(connection, null, "UPDATE note_pages SET attached = $attached WHERE id = $id", ("$attached", attached ? 1 : 0), ("$id", page.Id));
        }
    }

    /// <summary>Reads pages the index has yet to, the newest first, and says how many.</summary>
    /// <param name="until">When to stop, in <see cref="Environment.TickCount64"/>; one is read whatever the time.</param>
    private int ReadSome(SqliteConnection connection, int most, long until, CancellationToken cancellationToken)
    {
        var next = Sql.Rows(connection, null,
            "SELECT id, path, area, conflict, changed FROM note_pages WHERE read_by NOT IN ($by, $not) ORDER BY dated DESC, id LIMIT $most",
            row => (Id: row.GetInt64(0), Path: row.GetString(1), Area: row.GetString(2), Conflict: row.GetInt64(3) != 0, Changed: row.GetInt64(4)),
            ("$by", NoteReading.Version), ("$not", NotJustNow), ("$most", most));
        if (next.Count == 0) return 0;
        var read = new List<((long Id, string Path, string Area, bool Conflict, long Changed) Page, long At, NoteReading? Reading)>();
        foreach (var page in next)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (read.Count > 0 && Environment.TickCount64 >= until) break;
            var at = DateTime.UtcNow.Ticks;
            read.Add((page, at, Read(page.Path)));
        }

        // Read first and written after, so the index isn't held from everything else that uses it while pages are read.
        using var transaction = connection.BeginTransaction();
        foreach (var (page, at, reading) in read)
        {
            if (reading is null)
            {
                Sql.Run(connection, transaction, "UPDATE note_pages SET read_by = $not, read_at = $at WHERE id = $id",
                    ("$not", NotJustNow), ("$at", at), ("$id", page.Id));
                continue;
            }
            var dated = reading.Dated?.ToUnixTimeMilliseconds() ?? Milliseconds(page.Changed);
            var title = page.Area == NoteAreas.Lists ? Path.GetFileNameWithoutExtension(page.Path) : reading.Title ?? LibraryService.Untitled;
            Sql.Run(connection, transaction, """
                UPDATE note_pages SET read_by = $by, read_at = $at, title = $title, words = $words, dated = $dated, kind = $kind,
                    favorite = $favorite, archived = $archived, place = $place WHERE id = $id
                """, ("$favorite", reading.Favorite ? 1 : 0), ("$archived", reading.Archived ? 1 : 0), ("$place", reading.Place), ("$by", NoteReading.Version), ("$at", at), ("$title", title), ("$words", reading.Words), ("$dated", dated),
                ("$kind", reading.Kind.ToString().ToLowerInvariant()), ("$id", page.Id));
            Sql.Run(connection, transaction, "DELETE FROM note_todos WHERE page = $id", ("$id", page.Id));
            foreach (var line in reading.Lines)
            {
                if (line.Words.Length == 0) continue;
                // In a note, only a line with a day is a to-do. In the copy Syncthing keeps of a page changed in two places,
                // a line with one would be there twice.
                if (line.Day is null ? page.Area != NoteAreas.Lists : page.Conflict) continue;
                Sql.Run(connection, transaction, """
                    INSERT INTO note_todos(page, line, id, words, done, done_at, day, time, repeat, turn, placed)
                    VALUES ($page, $line, $id, $words, $done, $at, $day, $time, $repeat, $turn, $placed)
                    """, ("$page", page.Id), ("$line", line.Number), ("$id", TodoId(page.Path, line)), ("$words", line.Words),
                    ("$done", line.Done ? 1 : 0), ("$at", line.DoneAt?.ToUnixTimeMilliseconds()),
                    ("$day", line.Day is { } day ? TaskLines.Text(day) : null), ("$time", line.Marks.Time), ("$repeat", line.Marks.Repeat),
                    ("$turn", line.Marks.Turn is { } turn ? TaskLines.Text(turn) : null),
                    ("$placed", line.Marks.Order is { } order ? TaskLines.Text(order) : null));
            }
            Sql.Run(connection, transaction, "DELETE FROM note_search WHERE rowid = $id", ("$id", page.Id));
            Sql.Run(connection, transaction, "INSERT INTO note_search(rowid, title, words) VALUES ($id, $title, $words)",
                ("$id", page.Id), ("$title", title), ("$words", reading.Text));
        }
        transaction.Commit();
        return read.Count;
    }

    /// <summary>
    /// Keeps since when each to-do with a time has had it, which is no later than its page was last changed, for being
    /// reminded of it (TodoReminders.cs). One whose list has been renamed, or that has been moved, is known by another id
    /// and is still the same to-do: it takes over what was kept of one that said the same, for the same time, and is
    /// nowhere any more. Two that say the same and are both there are each their own.
    /// </summary>
    private static void KnowTimes(SqliteConnection connection)
    {
        var unknown = Sql.Rows(connection, null, """
            SELECT t.id, t.words, t.day, t.time, p.changed FROM note_todos t JOIN note_pages p ON p.id = t.page
            WHERE t.done = 0 AND t.day IS NOT NULL AND t.time IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM todo_reminders r WHERE r.id = t.id AND r.day = t.day AND r.time = t.time)
            ORDER BY t.page, t.line
            """, row => (Id: row.GetString(0), Words: row.GetString(1), Day: row.GetString(2), Time: row.GetString(3), Changed: row.GetInt64(4)));
        if (unknown.Count == 0) return;
        using var transaction = connection.BeginTransaction();
        foreach (var (id, words, day, time, changed) in unknown)
        {
            (string, object?)[] values = [("$id", id), ("$words", words), ("$day", day), ("$time", time), ("$known", Milliseconds(changed))];
            // Of several, one that hasn't been seen: better told of twice than not at all.
            if (Sql.Run(connection, transaction, """
                    UPDATE todo_reminders SET id = $id WHERE rowid = (
                        SELECT r.rowid FROM todo_reminders r WHERE r.words = $words AND r.day = $day AND r.time = $time
                            AND NOT EXISTS (SELECT 1 FROM note_todos t WHERE t.id = r.id)
                        ORDER BY r.seen, r.known LIMIT 1)
                    """, values) == 0)
                Sql.Run(connection, transaction,
                    "INSERT OR IGNORE INTO todo_reminders(id, words, day, time, known) VALUES ($id, $words, $day, $time, $known)", values);
        }
        transaction.Commit();
    }

    /// <summary>A page read, only its name where it's too long or isn't text, or null when it can't be opened now.</summary>
    private NoteReading? Read(string path)
    {
        var bytes = Array.Empty<byte>();
        var length = 0;
        var fits = false;
        try
        {
            var fullPath = PathPolicy.Resolve(library.Root, path);
            using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (file.Length <= PageSource.Largest)
            {
                bytes = new byte[file.Length];
                length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                fits = true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { return null; }
        try
        {
            if (fits) return NoteReading.Of(PageSource.Read(bytes[..length]).Html);
        }
        catch (LibraryException) { }
        return new NoteReading(PageKind.Other, Path.GetFileNameWithoutExtension(path), "", "", null, []);
    }

    /// <summary>Reads the rest after a request has been answered, letting other requests in between.</summary>
    private void ReadOn()
    {
        if (_stop.IsCancellationRequested || Interlocked.Exchange(ref _readingOn, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await _turn.WaitAsync(_stop.Token);
                    try
                    {
                        using var connection = Open();
                        if (ReadSome(connection, AtOnce, long.MaxValue, _stop.Token) == 0) return;
                        await AttachAsync(connection, _stop.Token);
                    }
                    finally { _turn.Release(); }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException
                                              or LibraryException or SqliteException)
            {
                // The next request starts from here again, and says what's wrong if something is.
            }
            finally { Volatile.Write(ref _readingOn, 0); }
        });
    }

    private SqliteConnection Open()
    {
        var connection = MetadataIndex.Open(library.Root);
        try
        {
            // Times as ticks or milliseconds in UTC. changed is the file's own; dated is what the page says, or that.
            Sql.Run(connection, null, """
                CREATE TABLE IF NOT EXISTS note_pages (
                    id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, area TEXT NOT NULL, notebook TEXT,
                    size INTEGER NOT NULL, changed INTEGER NOT NULL, conflict INTEGER NOT NULL,
                    read_by INTEGER NOT NULL, read_at INTEGER NOT NULL,
                    title TEXT NOT NULL, words TEXT NOT NULL, dated INTEGER NOT NULL, kind TEXT NOT NULL,
                    attached INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS ix_note_pages_dated ON note_pages(dated, id);
                CREATE TABLE IF NOT EXISTS note_todos (
                    page INTEGER NOT NULL, line INTEGER NOT NULL, id TEXT NOT NULL, words TEXT NOT NULL,
                    done INTEGER NOT NULL, done_at INTEGER, day TEXT,
                    PRIMARY KEY (page, line)
                );
                CREATE INDEX IF NOT EXISTS ix_note_todos_id ON note_todos(id);
                -- Only what's needed to find a note by: what it says is in its file, so a second copy isn't kept here.
                CREATE VIRTUAL TABLE IF NOT EXISTS note_search USING fts5(
                    title, words, content = '', contentless_delete = 1, tokenize = 'unicode61 remove_diacritics 2'
                );
                """);
            // An index from before there were these. What was read of each page is read again, since reading has changed too.
            Columns(connection, "note_pages", "favorite INTEGER NOT NULL DEFAULT 0", "archived INTEGER NOT NULL DEFAULT 0", "place INTEGER");
            Columns(connection, "note_todos", "time TEXT", "repeat TEXT", "placed TEXT", "turn TEXT");
            // Since when each to-do with a time has had it, in milliseconds, and whether its reminder has been seen (KnowTimes).
            // Apart from the to-dos, which are written again each time their page is read.
            Sql.Run(connection, null, """
                CREATE TABLE IF NOT EXISTS todo_reminders (
                    id TEXT NOT NULL, day TEXT NOT NULL, time TEXT NOT NULL, words TEXT NOT NULL,
                    known INTEGER NOT NULL, seen INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (id, day, time)
                );
                """);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Gives a table the columns it hasn't got, each said by its name and what it holds.</summary>
    private static void Columns(SqliteConnection connection, string table, params string[] columns)
    {
        var there = Sql.Rows(connection, null, $"SELECT name FROM pragma_table_info('{table}')", row => row.GetString(0)).ToHashSet(StringComparer.Ordinal);
        foreach (var column in columns)
            if (!there.Contains(column[..column.IndexOf(' ')])) Sql.Run(connection, null, $"ALTER TABLE {table} ADD COLUMN {column}");
    }

    private static long Milliseconds(long ticks) => (ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;

    [GeneratedRegex(@"\.sync-conflict-\d{8}-\d{6}(-[A-Z0-9]+)?\.html?$", RegexOptions.IgnoreCase)]
    private static partial Regex SyncConflict();
}
