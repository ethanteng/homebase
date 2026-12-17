using System.Globalization;
using Homebase.Core.Chat;
using Homebase.Core.Mail;
using Homebase.Core.Pages;
using Homebase.Core.Providers;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Notes;

/// <summary>A note as a list shows it.</summary>
/// <param name="Words">How it goes on after its title.</param>
/// <param name="Notebook">Its notebook's folder, or null for one in none.</param>
/// <param name="Changed">When it was last changed, as it says itself, or as its file does.</param>
/// <param name="Kind">Where it came from, as a page's kind is sent.</param>
/// <param name="Conflict">Whether it's the copy Syncthing keeps of a note changed in two places.</param>
public sealed record Note(
    string Path, string Title, string Words, string? Notebook, DateTimeOffset Changed, string Kind, bool Editable, bool Conflict);

/// <param name="Next">Where the next page starts, or null when this is the last.</param>
/// <param name="Reading">How many pages are still to be read, and listed by their files' names until they are.</param>
public sealed record NotesPage(IReadOnlyList<Note> Notes, string? Next, int Reading);

/// <param name="From">Whose it is: notes, evernote or notion.</param>
public sealed record Notebook(string Path, string Name, string From, int Notes);

/// <param name="Notes">How many notes there are, in notebooks or not.</param>
public sealed record NotebookList(IReadOnlyList<Notebook> Notebooks, int Notes, int Reading);

/// <summary>A to-do: a line of a list, or a line with a day in a note.</summary>
/// <param name="Path">The page it's in.</param>
/// <param name="List">The list it's in, by name, or null for one in a note.</param>
/// <param name="Note">The note it's in, by title, or null for one in a list.</param>
public sealed record Todo(
    string Id, string Text, bool Done, DateTimeOffset? DoneAt, DateOnly? Day, string Path, string? List, string? Note);

/// <param name="Open">How many to-dos in it are still to do, with a day or without.</param>
public sealed record TodoList(string Path, string Name, int Open);

public sealed record TodoPage(IReadOnlyList<Todo> Todos, IReadOnlyList<TodoList> Lists, int Reading);

public sealed record DonePage(IReadOnlyList<Todo> Todos, string? Next);

/// <summary>What to change about a to-do. What's null, or for its day isn't said, stays as it is.</summary>
public sealed record TodoChange(bool? Done, bool ChangesDay, DateOnly? Day, string? Text, string? List);

/// <summary>
/// One account's notes and to-dos (docs/notes.md): the pages in Notes, Evernote and Notion at the top of their files,
/// and in To-dos. What there is comes from the index, checked against the files each time; every change is made to the
/// files, by the library, and nothing is kept anywhere else.
/// </summary>
public sealed class NotesService : IDisposable
{
    public const string NotesFolder = "Notes";
    public const string ListsFolder = "To-dos";

    /// <summary>The list a to-do goes into when nobody says which.</summary>
    public const string FirstList = "To-dos";

    /// <summary>As many notes, or done to-dos, as one answer has.</summary>
    public const int MostAtOnce = 500;

    private const int LongestTodo = 1000;

    internal static readonly IReadOnlyList<(string Area, string Folder)> Areas =
    [
        (NoteAreas.Notes, NotesFolder), (NoteAreas.Evernote, EvernoteSource.FolderName),
        (NoteAreas.Notion, NotionExport.Folder), (NoteAreas.Lists, ListsFolder)
    ];

    private readonly LibraryService _library;
    private readonly NotesIndex _index;
    private readonly SemaphoreSlim _creating = new(1, 1);

    /// <summary>How many of the to-dos added lately are remembered at once.</summary>
    private const int AddedKept = 500;

    /// <summary>The to-dos added lately, as they were then, by what each was asked for as. Only with a turn at adding.</summary>
    private readonly Dictionary<string, Todo> _added = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _adding = new(1, 1);

    public NotesService(LibraryService library)
    {
        _library = library;
        _index = new NotesIndex(library);
    }

    /// <summary>How long a request reads new pages for before answering with the rest still to be read.</summary>
    public TimeSpan ReadFor { get => _index.ReadFor; set => _index.ReadFor = value; }

    /// <summary>How long before a page that couldn't be opened is tried again.</summary>
    public TimeSpan TryAgainAfter { get => _index.TryAgainAfter; set => _index.TryAgainAfter = value; }

    /// <summary>Stops reading what's left to read, for an account that's been turned off or deleted.</summary>
    public void Dispose() => _index.Dispose();

    // ───────────────────────────── Notes ─────────────────────────────

    /// <summary>Notes, the last changed first: all of them, those in one notebook, those saying something, or both.</summary>
    /// <param name="notebook">A notebook's folder, or null for every note.</param>
    /// <param name="before">Where an earlier page said the next one starts.</param>
    public Task<NotesPage> NotesAsync(string? notebook, string? query, string? before, int? limit, CancellationToken cancellationToken)
    {
        var most = Math.Clamp(limit ?? 200, 1, MostAtOnce);
        var after = Cursor(before);
        var match = string.IsNullOrWhiteSpace(query) ? null : MailReader.Match(query);
        var nothing = match is null && !string.IsNullOrWhiteSpace(query);
        return _index.AskAsync((connection, seen) =>
        {
            var where = new List<string> { "area != $lists", "attached = 0" };
            var values = new List<(string, object?)> { ("$lists", NoteAreas.Lists), ("$most", most + 1) };
            if (!string.IsNullOrEmpty(notebook))
            {
                var within = notebook.Trim('/');
                if (seen.Folders.GetValueOrDefault(NoteAreas.Notes) == within) where.Add("area = 'notes' AND notebook IS NULL");
                else
                {
                    if (!Notebooks(connection, seen).Any(one => one.Path == within)) throw NoSuchNotebook();
                    where.Add("notebook = $notebook");
                    values.Add(("$notebook", within));
                }
            }
            if (match is not null)
            {
                where.Add("id IN (SELECT rowid FROM note_search WHERE note_search MATCH $match)");
                values.Add(("$match", match));
            }
            if (after is { } from)
            {
                where.Add("(dated, id) < ($dated, $id)");
                values.Add(("$dated", from.At));
                values.Add(("$id", from.Id));
            }
            // Only marks were searched for, which no note is found by.
            if (nothing) return new NotesPage([], null, seen.Reading);
            var rows = Sql.Rows(connection, null, $"""
                SELECT path, title, words, notebook, dated, kind, conflict, id FROM note_pages
                WHERE {string.Join(" AND ", where)} ORDER BY dated DESC, id DESC LIMIT $most
                """, row => (Note: new Note(row.GetString(0), row.GetString(1), row.GetString(2), row.Text(3),
                    DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(4)), row.GetString(5),
                    row.GetString(5) is "evernote" or "notion" or "uncloud", row.GetInt64(6) != 0), At: row.GetInt64(4), Id: row.GetInt64(7)),
                [.. values]);
            var page = rows.Take(most).ToArray();
            return new NotesPage(page.Select(row => row.Note).ToArray(),
                rows.Count > most ? Cursor(page[^1].At, page[^1].Id) : null, seen.Reading);
        }, cancellationToken);
    }

    /// <summary>Every notebook, by where it's from and then by name.</summary>
    public Task<NotebookList> NotebooksAsync(CancellationToken cancellationToken) =>
        _index.AskAsync((connection, seen) => new NotebookList(Notebooks(connection, seen),
            (int)Sql.Number(connection, null, "SELECT COUNT(*) FROM note_pages WHERE area != $lists AND attached = 0", ("$lists", NoteAreas.Lists)),
            seen.Reading), cancellationToken);

    /// <summary>Makes an empty notebook, which is a folder in Notes.</summary>
    public async Task<Notebook> CreateNotebookAsync(string? name, CancellationToken cancellationToken)
    {
        var path = await _library.CreateFolderInAsync(NotesFolder, name, cancellationToken);
        return new Notebook(path, path[(path.LastIndexOf('/') + 1)..], NoteAreas.Notes, 0);
    }

    /// <summary>Makes a note saying what's been typed so far, named for its title.</summary>
    /// <param name="notebook">A notebook's folder, or null for none.</param>
    /// <param name="sitting">
    /// The editor it's open in. One that asks again never heard that its note was made, and gets that one, saying what's
    /// typed now, rather than a second. It's saved as any save from the version it was made as is: after a later try it's
    /// refused, and a line ticked meanwhile stays ticked.
    /// </param>
    public async Task<PlacedPage> CreateAsync(
        string? notebook, string? content, string? sitting, long number, CancellationToken cancellationToken)
    {
        // Keep the sitting lookup, retry and first creation together. The notebook lookup can use the index
        // without holding the library's edit lock.
        await _creating.WaitAsync(cancellationToken);
        try
        {
            if (await _library.MadeByAsync(sitting, number, cancellationToken) is { } made)
                try
                {
                    var saved = await _library.SavePageAsync(made.Path, content ?? "", made.Tag, sitting, number, cancellationToken, making: true);
                    return new PlacedPage(made.Path, saved.Tag, [], saved.Merged);
                }
                catch (LibraryException error) when (error.Code is "stale" or "not_found")
                {
                    // It's been changed or deleted since from somewhere else, so what's typed here is a note of its own.
                }
            return await _library.CreatePageAsync(
                NotesFolder, await NotebookFolderAsync(notebook, cancellationToken), null, content, sitting, number, cancellationToken);
        }
        finally { _creating.Release(); }
    }

    /// <summary>Names a note's file for its title, if the name it has is Uncloud's. Says where it is now, moved or not.</summary>
    public async Task<PlacedPage> NameAsync(string path, IReadOnlyCollection<string> synced, CancellationToken cancellationToken) =>
        await _library.NamePageAsync(await PageAsync(path, list: false, cancellationToken), synced, cancellationToken);

    /// <summary>Moves a note, with its pictures, to a notebook or to none.</summary>
    public async Task<PlacedPage> MoveAsync(
        string path, string? notebook, IReadOnlyCollection<string> synced, CancellationToken cancellationToken) =>
        await _library.MovePageAsync(await PageAsync(path, list: false, cancellationToken), NotesFolder,
            await NotebookFolderAsync(notebook, cancellationToken), synced, cancellationToken);

    /// <summary>Puts a note in Trash, with its pictures.</summary>
    /// <param name="deleted">Told of each thing as it goes, as <see cref="LibraryService.DeleteAsync"/> tells.</param>
    public Task DeleteAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken) =>
        DeletePageAsync(path, list: false, synced, deleted, cancellationToken);

    /// <summary>Keeps a picture beside a note.</summary>
    public async Task<NotePicture> AddPictureAsync(
        string path, string? name, Stream content, long? length, CancellationToken cancellationToken, Guid? uploadId = null) =>
        await _library.AddPictureAsync(await PageAsync(path, list: false, cancellationToken), name, content, length, cancellationToken, uploadId);

    // ───────────────────────────── To-dos ─────────────────────────────

    /// <summary>
    /// Every to-do still to do, and those done since a moment, with a day first and by day, and otherwise as they are in
    /// their pages; and every list.
    /// </summary>
    /// <param name="since">Null for none that are done.</param>
    public Task<TodoPage> TodosAsync(DateTimeOffset? since, CancellationToken cancellationToken) =>
        _index.AskAsync((connection, seen) => new TodoPage(
            Read(connection, "t.done = 0 OR t.done_at >= $since", "t.day IS NULL, t.day, p.area = 'lists', p.title, p.path, t.line", null,
                ("$since", since?.ToUnixTimeMilliseconds() ?? long.MaxValue)).Select(row => row.Todo).ToArray(),
            Sql.Rows(connection, null, """
                SELECT p.path, p.title, (SELECT COUNT(*) FROM note_todos t WHERE t.page = p.id AND t.done = 0) FROM note_pages p
                WHERE p.area = $lists AND (p.kind = 'uncloud' OR p.read_by = 0)
                """, row => new TodoList(row.GetString(0), row.GetString(1), (int)row.GetInt64(2)), ("$lists", NoteAreas.Lists))
                .OrderBy(list => list.Name, StringComparer.OrdinalIgnoreCase).ThenBy(list => list.Path, StringComparer.Ordinal).ToArray(),
            seen.Reading), cancellationToken);

    /// <summary>What's been done, the last first, and those that don't say when at the end.</summary>
    public Task<DonePage> DoneAsync(string? before, int? limit, CancellationToken cancellationToken)
    {
        var most = Math.Clamp(limit ?? 200, 1, MostAtOnce);
        var after = Cursor(before);
        return _index.AskAsync((connection, _) =>
        {
            var rows = Read(connection,
                after is null ? "t.done = 1" : "t.done = 1 AND (IFNULL(t.done_at, 0), t.rowid) < ($at, $row)",
                "IFNULL(t.done_at, 0) DESC, t.rowid DESC", most + 1, ("$at", after?.At), ("$row", after?.Id));
            var page = rows.Take(most).ToArray();
            return new DonePage(page.Select(row => row.Todo).ToArray(), rows.Count > most ? Cursor(page[^1].At, page[^1].Row) : null);
        }, cancellationToken);
    }

    /// <summary>Adds a to-do at the end of a list.</summary>
    /// <param name="list">The list's page, or null for <see cref="FirstList"/>, made if it isn't there.</param>
    /// <param name="adding">
    /// What this one to-do is asked for as, the same however often it's asked for, so that asking again, having never
    /// heard the answer, adds one. Whatever else says the same is another.
    /// </param>
    public async Task<Todo> AddAsync(
        string? text, DateOnly? day, string? list, CancellationToken cancellationToken, string? adding = null)
    {
        var words = Words(text);
        var line = new LineChange(Line: null) { Words = words, Day = day };
        if (LibraryService.Sitting(adding) is not { } asked)
            return await AddAsync(await ListAsync(list, cancellationToken), line, cancellationToken);

        // Whoever asks again can be doing it because the first time is taking so long.
        await _adding.WaitAsync(cancellationToken);
        try
        {
            // Before the list is looked for: it can have been renamed or deleted since.
            if (_added.TryGetValue(asked, out var there)) return there;
            // Finished whether or not anybody is still listening, so that what's remembered is what was done.
            var added = await AddAsync(await ListAsync(list, cancellationToken), line, CancellationToken.None);
            if (_added.Count >= AddedKept) _added.Clear();
            return _added[asked] = added;
        }
        finally { _adding.Release(); }
    }

    /// <summary>Ticks a to-do, gives it a day or takes it away, rewords it, or moves it to another list, and says how it is now.</summary>
    public async Task<Todo> ChangeAsync(string id, TodoChange change, CancellationToken cancellationToken)
    {
        var todo = await TodoAsync(id, cancellationToken);
        var words = change.Text is null ? null : Words(change.Text);
        if (todo.List is null && (words is not null || change.List is not null))
            throw new LibraryException("This to-do is in a note. Open the note to change what it says.", "conflict");

        if (change.List is not null && await PageAsync(change.List, list: true, cancellationToken) is var to && to != todo.Path)
            return await MoveTodoAsync(todo, to, change with { Text = words }, cancellationToken);

        TaskLine? line = null;
        var page = await _library.ChangeLineAsync(todo.Path, lines =>
        {
            line = Line(lines, todo);
            return Changed(line, lines, change with { Text = words });
        }, keep: words is not null && words != todo.Text, cancellationToken);
        // It's in the same place, whatever it says now.
        var now = TaskLines.Read(page)[line!.Number];
        return As(todo, now);
    }

    /// <summary>Takes a to-do out of its list and returns any new IDs for surviving duplicates.</summary>
    public async Task<IReadOnlyDictionary<string, string>?> RemoveAsync(string id, CancellationToken cancellationToken)
    {
        var todo = await TodoAsync(id, cancellationToken);
        if (todo.List is null)
            throw new LibraryException("This to-do is in a note. Open the note to delete it, or take its day away.", "conflict");
        string[] siblings = [];
        var page = await RemoveLineAsync(todo, keep: true, cancellationToken, removing: (lines, line) =>
            siblings = lines.Where(other => other.Number != line.Number && other.Words == line.Words)
                .Select(other => NotesIndex.TodoId(todo.Path, other)).ToArray());
        if (siblings.Length == 0) return new Dictionary<string, string>();
        var remaining = TaskLines.Read(page).Where(line => line.Words == todo.Text).ToArray();
        if (remaining.Length != siblings.Length) return null;
        return siblings.Zip(remaining, (from, line) => (From: from, To: NotesIndex.TodoId(todo.Path, line)))
            .Where(pair => pair.From != pair.To).ToDictionary(pair => pair.From, pair => pair.To);
    }

    /// <summary>Makes an empty list.</summary>
    public async Task<TodoList> CreateListAsync(string? name, CancellationToken cancellationToken)
    {
        var made = await _library.CreatePageAsync(ListsFolder, null, name ?? "", null, null, 0, cancellationToken);
        return new TodoList(made.Path, Path.GetFileNameWithoutExtension(made.Path), 0);
    }

    public async Task<PlacedPage> RenameListAsync(
        string path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken) =>
        await _library.RenamePageAsync(await PageAsync(path, list: true, cancellationToken), name, synced, cancellationToken);

    /// <summary>Puts a list in Trash.</summary>
    /// <param name="deleted">As for <see cref="DeleteAsync"/>.</param>
    public Task DeleteListAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken) =>
        DeletePageAsync(path, list: true, synced, deleted, cancellationToken);

    // ───────────────────────────── Both ─────────────────────────────

    private async Task DeletePageAsync(
        string path, bool list, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken) =>
        await _library.DeletePageAsync(await PageAsync(path, list, cancellationToken), synced, deleted, cancellationToken);

    /// <summary>
    /// A page a request names, once it's known to be a note, or a list. Only one the index has is, by its path exactly
    /// as the drive has it, so nothing else in the account's files can be reached as though it were one.
    /// </summary>
    private async Task<string> PageAsync(string? path, bool list, CancellationToken cancellationToken)
    {
        var asked = (path ?? "").Trim('/');
        var found = await _index.AskAsync((connection, _) => Sql.Number(connection, null,
            $"SELECT COUNT(*) FROM note_pages WHERE path = $path AND attached = 0 AND area {(list ? "=" : "!=")} $lists",
            ("$path", asked), ("$lists", NoteAreas.Lists)), cancellationToken);
        return found > 0 ? asked
            : throw new LibraryException(list ? "This list is no longer here." : "This note is no longer here.", "not_found");
    }

    /// <summary>The folder of a notebook a request names, or null for none.</summary>
    private Task<string?> NotebookFolderAsync(string? notebook, CancellationToken cancellationToken)
    {
        var asked = (notebook ?? "").Trim('/');
        if (asked.Length == 0) return Task.FromResult<string?>(null);
        return _index.AskAsync((connection, seen) =>
            seen.Folders.GetValueOrDefault(NoteAreas.Notes) == asked ? null
            : Notebooks(connection, seen).Any(one => one.Path == asked) ? asked
            : throw NoSuchNotebook(), cancellationToken);
    }

    private static List<Notebook> Notebooks(SqliteConnection connection, NotesSeen seen)
    {
        var found = Sql.Rows(connection, null,
            "SELECT notebook, area, COUNT(*) FROM note_pages WHERE notebook IS NOT NULL AND attached = 0 AND area != $lists GROUP BY notebook, area",
            row => (Path: row.GetString(0), Area: row.GetString(1), Notes: (int)row.GetInt64(2)), ("$lists", NoteAreas.Lists));
        var named = found.Select(one => one.Path).ToHashSet(StringComparer.Ordinal);
        var order = Areas.Select(area => area.Area).ToList();
        return found.Concat(seen.Empty.Where(path => !named.Contains(path)).Select(path => (Path: path, Area: NoteAreas.Notes, Notes: 0)))
            .Select(one => new Notebook(one.Path, one.Path[(one.Path.LastIndexOf('/') + 1)..], one.Area, one.Notes))
            .OrderBy(one => order.IndexOf(one.From)).ThenBy(one => one.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(one => one.Path, StringComparer.Ordinal).ToList();
    }

    private async Task<string> ListAsync(string? list, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(list)) return await PageAsync(list, list: true, cancellationToken);
        async Task<string?> First() => (await TodosAsync(null, cancellationToken)).Lists
            .FirstOrDefault(one => one.Name.Equals(FirstList, StringComparison.OrdinalIgnoreCase))?.Path;
        if (await First() is { } there) return there;
        try { return (await _library.CreatePageAsync(ListsFolder, null, FirstList, null, null, 0, cancellationToken)).Path; }
        // Two to-dos added at once, with no list yet: the other one made it.
        catch (LibraryException error) when (error.Code == "conflict")
        {
            if (await First() is { } made) return made;
            throw;
        }
    }

    private async Task<Todo> AddAsync(string list, LineChange line, CancellationToken cancellationToken)
    {
        var page = await _library.ChangeLineAsync(list, _ => line, keep: false, cancellationToken);
        // It went after the last line that isn't under another, and so is that now.
        var added = TaskLines.Read(page).Last(one => one.Depth == 0);
        return As(new Todo("", "", false, null, null, list, Path.GetFileNameWithoutExtension(list), null), added);
    }

    /// <summary>
    /// Takes a to-do from one list to another, formatting and all. It's put in the new one first and taken out of the
    /// old one after, so whatever stops it partway it's still in one; and if it can't be taken out it isn't left in both.
    /// </summary>
    private async Task<Todo> MoveTodoAsync(Todo todo, string to, TodoChange change, CancellationToken cancellationToken)
    {
        var html = (await _library.ReadPageAsync(todo.Path, cancellationToken)).Html;
        var lines = TaskLines.Read(html);
        var line = Line(lines, todo);
        // As it's to be, with everything it holds but the lines under it, which stay.
        var changed = TaskLines.Apply(html, Changed(line, lines, change), loosely: false);
        var now = TaskLines.Read(changed)[line.Number];
        var added = await AddAsync(to, new LineChange(Line: null)
        {
            Holding = TaskLines.Holding(changed, now),
            Done = now.Done,
            DoneAt = now.DoneAt,
            Day = now.Day
        }, cancellationToken);
        try { await RemoveLineAsync(todo, keep: false, cancellationToken, read: line); }
        catch
        {
            await RemoveLineAsync(added, keep: false, CancellationToken.None);
            throw;
        }
        return added;
    }

    /// <param name="read">The line as it was read, to take out only if it's still that: ticked since, say, it would be lost.</param>
    private Task<string> RemoveLineAsync(Todo todo, bool keep, CancellationToken cancellationToken, TaskLine? read = null,
        Action<IReadOnlyList<TaskLine>, TaskLine>? removing = null) =>
        _library.ChangeLineAsync(todo.Path, lines =>
        {
            var line = Line(lines, todo);
            if (read is not null && (line.Done, line.DoneAt, line.Day) != (read.Done, read.DoneAt, read.Day))
                throw new LibraryException("This to-do is being changed somewhere else. Try again in a moment.", "busy");
            removing?.Invoke(lines, line);
            return new LineChange(line.Key(lines)) { Removes = true };
        }, keep, cancellationToken);

    /// <summary>What's to be done to a line for this, and when it was done if that's what it is.</summary>
    private LineChange Changed(TaskLine line, IReadOnlyList<TaskLine> lines, TodoChange change)
    {
        // Ticked already, such as on another phone a moment ago: when it was done stays as it was.
        var ticks = change.Done is { } done && done != line.Done;
        return new LineChange(line.Key(lines))
        {
            Done = ticks ? change.Done : null,
            DoneAt = ticks && change.Done == true ? Second(_library.Clock.GetUtcNow()) : null,
            ChangesDay = change.ChangesDay,
            Day = change.Day,
            Words = change.Text == line.Words ? null : change.Text
        };
    }

    private async Task<Todo> TodoAsync(string id, CancellationToken cancellationToken) =>
        await _index.AskAsync((connection, _) => Read(connection, "t.id = $id", "t.line", 1, ("$id", id))
            .Select(row => row.Todo).FirstOrDefault(), cancellationToken) ?? throw NoSuchTodo();

    /// <summary>The line a to-do is, of its page as it is at this moment, which may not be as it was when it was asked for.</summary>
    private static TaskLine Line(IReadOnlyList<TaskLine> lines, Todo todo) =>
        lines.FirstOrDefault(line => NotesIndex.TodoId(todo.Path, line) == todo.Id) ?? throw NoSuchTodo();

    private static List<(Todo Todo, long At, long Row)> Read(
        SqliteConnection connection, string where, string order, int? limit, params (string, object?)[] values) =>
        Sql.Rows(connection, null, $"""
            SELECT t.id, t.words, t.done, t.done_at, t.day, p.path, p.area, p.title, t.rowid
            FROM note_todos t JOIN note_pages p ON p.id = t.page WHERE ({where}) ORDER BY {order} LIMIT {limit ?? -1}
            """, row =>
        {
            var list = row.GetString(6) == NoteAreas.Lists;
            var at = row.IsDBNull(3) ? (long?)null : row.GetInt64(3);
            return (new Todo(row.GetString(0), row.GetString(1), row.GetInt64(2) != 0,
                at is { } done ? DateTimeOffset.FromUnixTimeMilliseconds(done) : null, TaskLines.Day(row.Text(4)), row.GetString(5),
                list ? row.GetString(7) : null, list ? null : row.GetString(7)), at ?? 0, row.GetInt64(8));
        }, values);

    private static Todo As(Todo todo, TaskLine line) => todo with
    {
        Id = NotesIndex.TodoId(todo.Path, line),
        Text = line.Words,
        Done = line.Done,
        DoneAt = line.DoneAt,
        Day = line.Day
    };

    /// <summary>A day as a request says it, or null when it isn't one.</summary>
    public static DateOnly? Day(string? text) => TaskLines.Day(text);

    private static string Words(string? text)
    {
        var words = TaskLines.OneLine(text ?? "");
        if (words.Length == 0) throw new LibraryException("Type what’s to be done.");
        return words.Length <= LongestTodo ? words : throw new LibraryException("That’s too long for a to-do. Put it in a note instead.");
    }

    private static DateTimeOffset Second(DateTimeOffset time) => DateTimeOffset.FromUnixTimeSeconds(time.ToUnixTimeSeconds());

    private static string Cursor(long at, long id) => string.Create(CultureInfo.InvariantCulture, $"{at}.{id}");

    private static (long At, long Id)? Cursor(string? before)
    {
        if (string.IsNullOrEmpty(before)) return null;
        var parts = before.Split('.');
        return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var at)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? (at, id)
                : throw new LibraryException("That page isn’t one Uncloud gave.");
    }

    private static LibraryException NoSuchNotebook() => new("That notebook is no longer here.", "not_found");

    private static LibraryException NoSuchTodo() =>
        new("That to-do isn’t there any more. It may have been changed or deleted somewhere else.", "not_found");
}
