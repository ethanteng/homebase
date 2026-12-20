using System.Globalization;
using System.Text.Json;
using Homebase.Core.Chat;
using Homebase.Core.Mail;
using Homebase.Core.Pages;
using Homebase.Core.Providers;
using Homebase.Core.Sharing;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Notes;

/// <summary>A note as a list shows it.</summary>
/// <param name="Words">How it goes on after its title.</param>
/// <param name="Notebook">Its notebook's folder, or null for one in none.</param>
/// <param name="Changed">When it was last changed, as it says itself, or as its file does.</param>
/// <param name="Kind">Where it came from, as a page's kind is sent.</param>
/// <param name="Conflict">Whether it's the copy Syncthing keeps of a note changed in two places.</param>
/// <param name="Favorite">Whether the person has made it a favorite.</param>
public sealed record Note(string Path, string Title, string Words, string? Notebook, DateTimeOffset Changed, string Kind, bool Editable,
    bool Conflict, bool Favorite);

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
/// <param name="Time">When on its day, as 15:00, or null for any time.</param>
/// <param name="Repeat">How it comes back once it's done, as a page says it, or null when it doesn't.</param>
/// <param name="Next">The day it would come back on, done now.</param>
/// <param name="Turn">The day its repeat has it on, when it's been moved to another by itself; null when that's its day.</param>
/// <param name="Line">Which checklist line of its page it is, which is the order a list has them in.</param>
public sealed record Todo(string Id, string Text, bool Done, DateTimeOffset? DoneAt, DateOnly? Day, string Path, string? List, string? Note,
    string? Time = null, string? Repeat = null, DateOnly? Next = null, int Line = 0, DateOnly? Turn = null);

/// <param name="Open">How many to-dos in it are still to do, with a day or without.</param>
/// <param name="NoList">Whether it's where to-dos go that aren't in any list, as far as whoever added them is concerned.</param>
public sealed record TodoList(string Path, string Name, int Open, bool NoList);

/// <param name="Lists">In the order the person has them, with the one that's no list first.</param>
/// <param name="Archived">Those that have been put away, by name. Nothing in them is among the to-dos.</param>
public sealed record TodoPage(IReadOnlyList<Todo> Todos, IReadOnlyList<TodoList> Lists, IReadOnlyList<TodoList> Archived, int Reading);

public sealed record DonePage(IReadOnlyList<Todo> Todos, string? Next);

/// <summary>What to change about a to-do. What's null, or for its day, time and repeat isn't said, stays as it is.</summary>
/// <param name="List">The list to move it to, by its page, or nothing between the quotes for no list.</param>
public sealed record TodoChange(bool? Done, bool ChangesDay, DateOnly? Day, string? Text, string? List)
{
    public bool ChangesTime { get; init; }
    public string? Time { get; init; }
    public bool ChangesRepeat { get; init; }
    public string? Repeat { get; init; }
    /// <summary>
    /// Whether it's said which day its repeat has it on: null for the day it's for, so that it and all after it go by that.
    /// Not said, another day moves only this one.
    /// </summary>
    public bool ChangesTurn { get; init; }
    public DateOnly? Turn { get; init; }
    /// <summary>The day it is where the person is, for one that repeats to come back after.</summary>
    public DateOnly? Today { get; init; }
    /// <summary>Whether <see cref="List"/> can be one its owner has put away: whoever it's shared with can still have it out.</summary>
    internal bool EvenArchived { get; init; }
}

/// <summary>Where to put a to-do among others: on a day, or in a list whatever its day, beside one that's there.</summary>
/// <param name="Day">The day, or null for a list.</param>
/// <param name="List">The list's page, for a list, or empty for no list; null for the one it's in.</param>
/// <param name="After">The to-do it goes after, or null when it's first, or the only one.</param>
/// <param name="Before">The one it goes ahead of, where there's none for it to go after.</param>
public sealed record TodoPlace(DateOnly? Day, string? List, string? After, string? Before, DateOnly? Today)
{
    internal bool EvenArchived { get; init; }
}

/// <summary>Which notes to list, of one account's.</summary>
/// <param name="After">Where to go on from: the date and the row of the last one before, as the index has them.</param>
/// <param name="Only">Only these, for somebody else they're shared with, or null for whoever's they are.</param>
internal sealed record NotesAsked(string? Notebook, string? Query, bool Favorites, int Most, (long At, long Id)? After = null, NotesReached? Only = null);

/// <summary>What of an account's notes somebody else is shown: some by themselves, and all there is in some notebooks.</summary>
/// <param name="Among">Only those of them that are among these, or null for all.</param>
internal sealed record NotesReached(
    IReadOnlyCollection<string> Pages, IReadOnlyCollection<string> Notebooks, IReadOnlyCollection<string>? Among = null);

internal sealed record NoteRow(Note Note, long At, long Id);

/// <summary>One account's to-dos, with where each is among a day's, and its lists, with whether each is put away and where it is.</summary>
internal sealed record TodosSeen(
    IReadOnlyList<(Todo Todo, LineOrder? Order)> Rows, IReadOnlyList<(TodoList List, bool Archived, long? Place)> Lists, int Reading);

/// <summary>Where some of a day's to-dos are: somebody's own, or lists that are shared with them.</summary>
/// <param name="Only">The lists, by their pages, or null for all that's whoever's this is.</param>
/// <param name="Known">What a to-do of theirs is known by here, which for another person's isn't what it's known by there.</param>
/// <param name="CanChange">Whether one of theirs can be changed, by the page it's in.</param>
internal sealed record TodosFrom(NotesService Notes, IReadOnlyCollection<string>? Only, Func<Todo, string> Known, Func<string, bool> CanChange);

/// <summary>
/// One account's notes and to-dos (docs/notes.md): the pages in Notes, Evernote and Notion at the top of their files,
/// and in To-dos. What there is comes from the index, checked against the files each time; every change is made to the
/// files, by the library, and nothing is kept anywhere else.
/// </summary>
public sealed partial class NotesService : IDisposable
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
    /// <param name="favorites">Only those the person has made favorites.</param>
    public async Task<NotesPage> NotesAsync(
        string? notebook, string? query, string? before, int? limit, CancellationToken cancellationToken, bool favorites = false)
    {
        var most = Math.Clamp(limit ?? 200, 1, MostAtOnce);
        var (rows, reading) = await NoteRowsAsync(new NotesAsked(notebook, query, favorites, most + 1, Cursor(before)), cancellationToken);
        return new NotesPage(rows.Take(most).Select(row => row.Note).ToArray(),
            rows.Count > most ? Cursor(rows[most - 1].At, rows[most - 1].Id) : null, reading);
    }

    /// <summary>Notes as the index has them, the last changed first, and how many pages are still to be read.</summary>
    internal Task<(IReadOnlyList<NoteRow> Rows, int Reading)> NoteRowsAsync(NotesAsked asked, CancellationToken cancellationToken)
    {
        var (notebook, query, favorites, most, after, only) = asked;
        var match = string.IsNullOrWhiteSpace(query) ? null : MailReader.Match(query);
        var nothing = match is null && !string.IsNullOrWhiteSpace(query);
        return _index.AskAsync<(IReadOnlyList<NoteRow>, int)>((connection, seen) =>
        {
            var where = new List<string> { "area != $lists", "attached = 0" };
            var values = new List<(string, object?)> { ("$lists", NoteAreas.Lists) };
            if (only is not null)
            {
                where.Add("(path IN (SELECT value FROM json_each($pages)) OR notebook IN (SELECT value FROM json_each($books)))");
                values.Add(("$pages", JsonSerializer.Serialize(only.Pages)));
                values.Add(("$books", JsonSerializer.Serialize(only.Notebooks)));
                if (only.Among is not null)
                {
                    where.Add("path IN (SELECT value FROM json_each($among))");
                    values.Add(("$among", JsonSerializer.Serialize(only.Among)));
                }
            }
            // Only count pages this recipient can see, even before their text has been indexed.
            var reading = only is null ? seen.Reading : NotesIndex.CountReading(connection, string.Join(" AND ", where), [.. values]);
            values.Add(("$most", most));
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
            if (favorites) where.Add("favorite = 1");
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
            if (nothing) return ([], reading);
            return (Sql.Rows(connection, null, $"""
                SELECT path, title, words, notebook, dated, kind, conflict, id, favorite FROM note_pages
                WHERE {string.Join(" AND ", where)} ORDER BY dated DESC, id DESC LIMIT $most
                """, row => new NoteRow(new Note(row.GetString(0), row.GetString(1), row.GetString(2), row.Text(3),
                    DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(4)), row.GetString(5),
                    row.GetString(5) is "evernote" or "notion" or "uncloud", row.GetInt64(6) != 0, row.GetInt64(8) != 0), row.GetInt64(4), row.GetInt64(7)),
                [.. values]), reading);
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

    /// <summary>Gives a notebook another name, and says how it is now and what was moved for it.</summary>
    /// <param name="synced">As for <see cref="NameAsync"/>.</param>
    public async Task<(Notebook Notebook, IReadOnlyList<EditedEntry> Moved)> RenameNotebookAsync(
        string? path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken)
    {
        var asked = (path ?? "").Trim('/');
        var book = await _index.AskAsync((connection, seen) => Notebooks(connection, seen).FirstOrDefault(one => one.Path == asked), cancellationToken)
            ?? throw NoSuchNotebook();
        // Evernote's or Notion's notes that are in none are listed as one: the folder that adding more goes into.
        if (!asked.Contains('/')) throw new LibraryException($"Notes from {book.Name} are added here, so it keeps its name.", "conflict");
        var moved = await _library.RenameNotebookAsync(asked, name, synced, cancellationToken);
        var now = moved.FirstOrDefault(one => one.From == asked)?.To ?? asked;
        return (book with { Path = now, Name = now[(now.LastIndexOf('/') + 1)..] }, moved);
    }

    /// <summary>Makes a note saying what's been typed so far, named for its title.</summary>
    /// <param name="notebook">A notebook's folder, or null for none.</param>
    /// <param name="sitting">
    /// The editor it's open in. One that asks again never heard that its note was made, and gets that one, saying what's
    /// typed now, rather than a second. It's saved as any save from the version it was made as is: after a later try it's
    /// refused, and a line ticked meanwhile stays ticked.
    /// </param>
    /// <param name="onlyThere">
    /// Whether whoever asks may only write in that notebook. A note they made somewhere else, when they could, isn't theirs to
    /// save by asking again.
    /// </param>
    public async Task<PlacedPage> CreateAsync(
        string? notebook, string? content, string? sitting, long number, CancellationToken cancellationToken,
        bool supportsTaskPlans = true, bool supportsTaskTurns = true, bool onlyThere = false, bool supportsColumnWidths = true)
    {
        // Keep the sitting lookup, retry and first creation together. The notebook lookup can use the index
        // without holding the library's edit lock.
        await _creating.WaitAsync(cancellationToken);
        try
        {
            if (await _library.MadeByAsync(sitting, number, cancellationToken) is { } made
                && (!onlyThere || PageSource.Inside(made.Path, notebook!)))
                try
                {
                    var saved = await _library.SavePageAsync(made.Path, content ?? "", made.Tag, sitting, number, cancellationToken,
                        making: true, supportsTaskPlans: supportsTaskPlans, supportsTaskTurns: supportsTaskTurns,
                        supportsColumnWidths: supportsColumnWidths);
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
    /// <param name="takes">As for <see cref="LibraryService.NamePageAsync"/>.</param>
    public async Task<PlacedPage> NameAsync(
        string path, IReadOnlyCollection<string> synced, CancellationToken cancellationToken, Func<string, bool>? takes = null) =>
        await _library.NamePageAsync(await PageAsync(path, list: false, cancellationToken), synced, cancellationToken, takes);

    /// <summary>Moves a note, with its pictures, to a notebook or to none.</summary>
    public async Task<PlacedPage> MoveAsync(
        string path, string? notebook, IReadOnlyCollection<string> synced, CancellationToken cancellationToken) =>
        await _library.MovePageAsync(await PageAsync(path, list: false, cancellationToken), NotesFolder,
            await NotebookFolderAsync(notebook, cancellationToken), synced, cancellationToken);

    /// <summary>Puts a note in Trash, with its pictures.</summary>
    /// <param name="deleted">Told of each thing as it goes, as <see cref="LibraryService.DeleteAsync"/> tells.</param>
    /// <param name="kept">Given what each goes by in Trash, for putting back just those.</param>
    public Task DeleteAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken,
        ICollection<string>? kept = null, Action<IReadOnlyList<string>>? validate = null) =>
        DeletePageAsync(path, list: false, synced, deleted, cancellationToken, kept, validate);

    /// <summary>A note as its page is now, by a path that's known to be one's.</summary>
    internal async Task<PageRead> ReadAsync(string path, CancellationToken cancellationToken) =>
        await _library.ReadPageAsync(await PageAsync(path, list: false, cancellationToken), cancellationToken);

    /// <summary>Gives a note another body (<see cref="LibraryService.WriteBodyAsync"/>).</summary>
    internal async Task<WrittenPage> WriteAsync(
        string path, Func<string, string> write, Func<string, Func<string, string?>, bool> keep, CancellationToken cancellationToken) =>
        await _library.WriteBodyAsync(await PageAsync(path, list: false, cancellationToken), write, keep, cancellationToken);

    /// <summary>One of the person's notebooks, by its folder.</summary>
    internal async Task<Notebook> NotebookAsync(string? path, CancellationToken cancellationToken)
    {
        var asked = (path ?? "").Trim('/');
        return (await NotebooksAsync(cancellationToken)).Notebooks.FirstOrDefault(one => one.Path == asked) ?? throw NoSuchNotebook();
    }

    /// <summary>Puts a notebook in Trash, with everything in it.</summary>
    internal async Task DeleteNotebookAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, ICollection<string> kept, CancellationToken cancellationToken)
    {
        var book = await NotebookAsync(path, cancellationToken);
        if (!book.Path.Contains('/')) throw new LibraryException($"Notes from {book.Name} are added here, so it stays.", "conflict");
        // A page from Notion keeps what's under it in a folder of its own name, and shows its pictures from there.
        if (await _library.IsKeptByPageAsync(book.Path, cancellationToken))
            throw new LibraryException($"This notebook is what’s under the note “{book.Name}”, so it can’t be deleted by itself.", "conflict");
        await _library.DeleteAsync([book.Path], synced, cancellationToken, deleted, kept);
    }

    /// <summary>Makes a note a favorite, or stops it being one, which isn't a change to it.</summary>
    public async Task FavoriteAsync(string path, bool favorite, CancellationToken cancellationToken) =>
        await LabelAsync(await PageAsync(path, list: false, cancellationToken), PageDocument.Favorite,
            favorite ? NoteReading.Yes : null, cancellationToken);

    /// <summary>
    /// Says something of a page in its head, and has it read again: it keeps its date, and can be as long as it was, so
    /// the index wouldn't know that it's changed.
    /// </summary>
    private async Task LabelAsync(string page, string label, string? said, CancellationToken cancellationToken)
    {
        await _library.LabelPageAsync(page, label, said, cancellationToken);
        // It has been written by now, whoever has stopped waiting for it.
        await _index.ReadAgainAsync(page, CancellationToken.None);
    }

    /// <summary>Keeps a picture beside a note.</summary>
    public async Task<NotePicture> AddPictureAsync(
        string path, string? name, Stream content, long? length, CancellationToken cancellationToken, Guid? uploadId = null,
        Func<Task<(FileStream Stream, string Name)>>? openSource = null) =>
        await _library.AddPictureAsync(await PageAsync(path, list: false, cancellationToken), name, content, length, cancellationToken, uploadId, openSource);

    /// <summary>Attaches a file to a note, keeping it beside it.</summary>
    public async Task<NoteFile> AttachFileAsync(
        string path, string? name, Stream content, long? length, CancellationToken cancellationToken, Guid? uploadId = null,
        Func<Task<(FileStream Stream, string Name)>>? openSource = null) =>
        await _library.AttachFileAsync(await PageAsync(path, list: false, cancellationToken), name, content, length, cancellationToken, uploadId, openSource);

    // ───────────────────────────── To-dos ─────────────────────────────

    /// <summary>
    /// Every to-do still to do, and those done since a moment, with a day first and each day's in order, and otherwise as
    /// they are in their pages; and every list.
    /// </summary>
    /// <param name="since">Null for none that are done.</param>
    /// <param name="today">The day it is where the person is, which what's overdue goes with; null to leave each with its own.</param>
    public async Task<TodoPage> TodosAsync(DateTimeOffset? since, CancellationToken cancellationToken, DateOnly? today = null)
    {
        var (rows, lists, reading) = await SeenAsync(since, null, cancellationToken);
        return new TodoPage(
            TodoOrder.Arrange(rows.Select(row => (Upcoming(row.Todo, today), row.Order)), today).ToArray(),
            lists.Where(list => !list.Archived).Select(list => list.List).ToArray(),
            lists.Where(list => list.Archived).Select(list => list.List).OrderBy(list => list.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            reading);
    }

    /// <summary>The to-dos that are out, as they are in their pages, and every list.</summary>
    /// <param name="only">
    /// Only these lists and what's in them, for somebody else they're shared with, whether or not whoever's they are has put
    /// them away. Null for whoever's they are.
    /// </param>
    internal Task<TodosSeen> SeenAsync(DateTimeOffset? since, IReadOnlyCollection<string>? only, CancellationToken cancellationToken) =>
        _index.AskAsync((connection, seen) => new TodosSeen(
            Read(connection, $"(t.done = 0 OR t.done_at >= $since) AND {Out(only)}", InPages, null,
                ("$since", since?.ToUnixTimeMilliseconds() ?? long.MaxValue), Only(only)).Select(row => (row.Todo, row.Order)).ToArray(),
            Lists(connection).Where(list => only is null || only.Contains(list.List.Path)).ToArray(), seen.Reading), cancellationToken);

    /// <summary>Which to-dos somebody has out: all but what's been put away, or what's in the lists they're shown of another person's.</summary>
    private static string Out(IReadOnlyCollection<string>? only) =>
        only is null ? "p.archived = 0" : "p.area = 'lists' AND p.path IN (SELECT value FROM json_each($only))";

    private static (string, object?) Only(IReadOnlyCollection<string>? only) => ("$only", JsonSerializer.Serialize(only ?? []));

    /// <summary>What's still to do in one list, put away or not, as it is in its page.</summary>
    public Task<IReadOnlyList<Todo>> ListTodosAsync(string path, CancellationToken cancellationToken) =>
        _index.AskAsync<IReadOnlyList<Todo>>((connection, _) => Read(connection, "t.done = 0 AND p.path = $path AND p.area = $lists", "t.line", null,
            ("$path", path.Trim('/')), ("$lists", NoteAreas.Lists)).Select(row => row.Todo).ToArray(), cancellationToken);

    /// <summary>As they are in their pages: what's in lists after what's in notes, as a day with both reads best.</summary>
    private const string InPages = "t.day IS NULL, t.day, p.area = 'lists', p.title, p.path, t.line";

    /// <summary>
    /// Every list: the one that's no list, then those somebody has put in order, then the rest by name.
    /// </summary>
    private static List<(TodoList List, bool Archived, long? Place)> Lists(SqliteConnection connection)
    {
        var found = Sql.Rows(connection, null, """
            SELECT p.path, p.title, (SELECT COUNT(*) FROM note_todos t WHERE t.page = p.id AND t.done = 0), p.archived, p.place FROM note_pages p
            WHERE p.area = $lists AND (p.kind = 'uncloud' OR p.read_by = 0)
            """, row => (List: new TodoList(row.GetString(0), row.GetString(1), (int)row.GetInt64(2), NoList: false), Archived: row.GetInt64(3) != 0,
                Place: row.IsDBNull(4) ? (long?)null : row.GetInt64(4)), ("$lists", NoteAreas.Lists))
            .OrderBy(list => list.Place ?? long.MaxValue).ThenBy(list => list.List.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(list => list.List.Path, StringComparer.Ordinal).ToList();
        var first = found.FindIndex(list => !list.Archived && IsFirst(list.List.Name));
        if (first < 0) return found;
        var none = found[first];
        found.RemoveAt(first);
        found.Insert(0, none with { List = none.List with { NoList = true } });
        return found;
    }

    private static bool IsFirst(string name) => name.Equals(FirstList, StringComparison.OrdinalIgnoreCase);

    /// <summary>What's been done, the last first, and those that don't say when at the end.</summary>
    /// <param name="list">Only those in this list.</param>
    /// <param name="dated">Only those that had one.</param>
    public async Task<DonePage> DoneAsync(
        string? before, int? limit, CancellationToken cancellationToken, string? list = null, bool dated = false)
    {
        var most = Math.Clamp(limit ?? 200, 1, MostAtOnce);
        var rows = await DoneRowsAsync(Cursor(before), most + 1, list, dated, null, cancellationToken);
        return new DonePage(rows.Take(most).Select(row => row.Todo).ToArray(), rows.Count > most ? Cursor(rows[most - 1].At, rows[most - 1].Id) : null);
    }

    /// <param name="only">As for <see cref="SeenAsync"/>.</param>
    internal Task<IReadOnlyList<(Todo Todo, long At, long Id)>> DoneRowsAsync(
        (long At, long Id)? after, int most, string? list, bool dated, IReadOnlyCollection<string>? only, CancellationToken cancellationToken) =>
        _index.AskAsync<IReadOnlyList<(Todo, long, long)>>((connection, _) => Read(connection,
                $"t.done = 1 AND {Out(only)}"
                + (after is null ? "" : " AND (IFNULL(t.done_at, 0), t.rowid) < ($at, $row)")
                + (list is null ? "" : " AND p.path = $list AND p.area = 'lists'")
                + (dated ? " AND t.day IS NOT NULL" : ""),
                "IFNULL(t.done_at, 0) DESC, t.rowid DESC", most, ("$at", after?.At), ("$row", after?.Id), ("$list", list?.Trim('/')), Only(only))
            .Select(row => (row.Todo, row.At, row.Row)).ToArray(), cancellationToken);

    /// <summary>Adds a to-do at the end of a list.</summary>
    /// <param name="list">The list's page, or null for <see cref="FirstList"/>, made if it isn't there.</param>
    /// <param name="adding">
    /// What this one to-do is asked for as, the same however often it's asked for, so that asking again, having never
    /// heard the answer, adds one. Whatever else says the same is another.
    /// </param>
    /// <param name="evenArchived">As for <see cref="TodoChange.EvenArchived"/>.</param>
    public async Task<Todo> AddAsync(string? text, DateOnly? day, string? list, CancellationToken cancellationToken, string? adding = null,
        string? time = null, string? repeat = null, bool evenArchived = false)
    {
        var words = Words(text);
        NeedDay(day, time, repeat);
        var line = new LineChange(Line: null) { Words = words, Day = day, Time = time, Repeat = repeat };
        if (LibraryService.Sitting(adding) is not { } asked)
            return await AddAsync(await ListAsync(list, cancellationToken, evenArchived), line, cancellationToken);

        // Whoever asks again can be doing it because the first time is taking so long.
        await _adding.WaitAsync(cancellationToken);
        try
        {
            // Before the list is looked for: it can have been renamed or deleted since.
            if (_added.TryGetValue(asked, out var there)) return there;
            // Finished whether or not anybody is still listening, so that what's remembered is what was done.
            var added = await AddAsync(await ListAsync(list, cancellationToken, evenArchived), line, CancellationToken.None);
            if (_added.Count >= AddedKept) _added.Clear();
            return _added[asked] = added;
        }
        finally { _adding.Release(); }
    }

    /// <summary>
    /// Ticks a to-do, gives it a day, a time or a repeat or takes them away, rewords it, or moves it to another list, and
    /// says how it is now. One that repeats comes back on its next day as it's ticked.
    /// </summary>
    public async Task<Todo> ChangeAsync(string id, TodoChange change, CancellationToken cancellationToken)
    {
        var todo = await TodoAsync(id, cancellationToken);
        var words = change.Text is null ? null : Words(change.Text);
        if (todo.List is null && (words is not null || change.List is not null))
            throw new LibraryException("This to-do is in a note. Open the note to change what it says.", "conflict");
        NeedDay(change.ChangesDay ? change.Day : todo.Day, change.Time, change.Repeat);

        if (change.List is not null)
        {
            var to = string.IsNullOrWhiteSpace(change.List)
                ? await DefaultListAsync(cancellationToken)
                : await OpenListAsync(change.List, cancellationToken, change.EvenArchived);
            if (to != todo.Path)
                return Upcoming(await MoveTodoAsync(todo, this, to, change with { Text = words }, cancellationToken), change.Today);
        }

        TaskLine? line = null;
        var page = await _library.ChangeLineAsync(todo.Path, lines =>
        {
            line = Line(lines, todo);
            return Changed(line, lines, change with { Text = words });
        }, keep: words is not null && words != todo.Text, cancellationToken);
        // It's in the same place, whatever it says now.
        var now = TaskLines.Read(page)[line!.Number];
        return Upcoming(As(todo, now), change.Today);
    }

    /// <summary>
    /// Moves a to-do to a list of somebody else's, or from one of theirs, changed as <see cref="ChangeAsync"/> changes one.
    /// Whether whoever asks may is for the caller to have found out, of both lists.
    /// </summary>
    internal async Task<Todo> MoveAsync(string id, NotesService into, string? list, TodoChange change, CancellationToken cancellationToken)
    {
        var todo = await TodoAsync(id, cancellationToken);
        if (todo.List is null) throw new LibraryException("This to-do is in a note. Open the note to change what it says.", "conflict");
        NeedDay(change.ChangesDay ? change.Day : todo.Day, change.Time, change.Repeat);
        var to = await into.ListAsync(list, cancellationToken, evenArchived: change.EvenArchived);
        return Upcoming(await MoveTodoAsync(todo, into, to, change with { Text = change.Text is null ? null : Words(change.Text) }, cancellationToken),
            change.Today);
    }

    /// <summary>Puts a to-do somewhere among the rest for a day, or of a list, and says how it is now.</summary>
    public async Task<Todo> PlaceAsync(string id, TodoPlace place, CancellationToken cancellationToken) =>
        Upcoming(place.Day is { } day
            ? await PlaceOnAsync([new TodosFrom(this, null, todo => todo.Id, _ => true)], id, day, place, cancellationToken)
            : await PlaceInAsync(id, place, cancellationToken), place.Today);

    /// <summary>
    /// Puts a to-do somewhere among a day's, which can be in several people's lists. Says how it is now, by what it's known by
    /// where it is.
    /// </summary>
    internal static async Task<Todo> PlaceOnAsync(
        IReadOnlyList<TodosFrom> from, string id, DateOnly day, TodoPlace place, CancellationToken cancellationToken)
    {
        // Each with whose it is, since two people's can be in pages of the same name.
        var all = new List<(Todo Todo, LineOrder? Order)>();
        var whose = new Dictionary<Todo, TodosFrom>(ReferenceEqualityComparer.Instance);
        (Todo Todo, LineOrder? Order)? found = null;
        foreach (var source in from)
            foreach (var row in await source.Notes.OnDaysAsync(source.Only, id[(id.LastIndexOf('.') + 1)..], cancellationToken))
            {
                whose[row.Todo] = source;
                if (source.Known(row.Todo) == id) found ??= row;
                else if (row.Todo.Day is { } on && TodoOrder.Under(on, place.Today) == day) all.Add(row);
            }
        if (found is not { } todo) throw NoSuchTodo();
        var rest = TodoOrder.Day(all, day);
        var at = Beside(rest.Select(one => whose[one.Todo].Known(one.Todo)), place);
        rest.Insert(at, todo);

        var now = todo.Todo;
        foreach (var (one, order) in TodoOrder.Places(rest, at, day))
        {
            var moving = ReferenceEquals(one, todo.Todo);
            // One that can't be changed stays where it says it is, and the rest go around it as near as they can.
            if (!moving && !whose[one].CanChange(one.Path)) continue;
            // What's overdue is still for the day it was for, put somewhere else under today.
            var moves = moving && TodoOrder.Under(one.Day ?? DateOnly.MaxValue, place.Today) != day;
            try
            {
                var put = await whose[one].Notes.PutAsync(one, moves ? day : null, order, cancellationToken);
                if (moving) now = put;
            }
            // Another of them has gone since: there's nothing to put anywhere.
            catch (LibraryException error) when (!moving && error.Code == "not_found") { }
        }
        return now;
    }

    /// <summary>
    /// What's still to do, with a day or not, for putting one among a day's: one that has no day can be given one that way.
    /// </summary>
    /// <param name="id">The one that's being put, done or not.</param>
    private Task<IReadOnlyList<(Todo Todo, LineOrder? Order)>> OnDaysAsync(
        IReadOnlyCollection<string>? only, string id, CancellationToken cancellationToken) =>
        _index.AskAsync<IReadOnlyList<(Todo, LineOrder?)>>((connection, _) =>
            Read(connection, $"(t.done = 0 OR t.id = $id) AND {Out(only)}", InPages, null, ("$id", id), Only(only)).Select(row => (row.Todo, row.Order)).ToArray(), cancellationToken);

    /// <summary>Says where a to-do is among its day's, and gives it that day if it's to have another.</summary>
    private async Task<Todo> PutAsync(Todo todo, DateOnly? day, LineOrder order, CancellationToken cancellationToken)
    {
        TaskLine? line = null;
        var page = await _library.ChangeLineAsync(todo.Path, lines =>
        {
            line = Line(lines, todo);
            return new LineChange(line.Key(lines))
            {
                ChangesDay = day is not null,
                Day = day,
                // Dragging moves only this occurrence, even onto a later day of its repeat.
                ChangesTurn = day is not null,
                Turn = line.Marks.Turn ?? line.Day,
                Order = order
            };
        }, keep: false, cancellationToken);
        return As(todo, TaskLines.Read(page)[line!.Number]);
    }

    private async Task<Todo> PlaceInAsync(string id, TodoPlace place, CancellationToken cancellationToken)
    {
        var todo = await TodoAsync(id, cancellationToken);
        if (todo.List is null) throw new LibraryException("This to-do is in a note. Open the note to move it.", "conflict");
        var to = place.List is null ? todo.Path : await ListAsync(place.List, cancellationToken, place.EvenArchived);
        // What it's put beside, by what it says, from before this one is in the same list and can say the same.
        var beside = (place.After ?? place.Before) is { } other ? await TodoAsync(other, cancellationToken) : null;
        if (to != todo.Path) todo = await ChangeAsync(id, new TodoChange(null, false, null, null, to) { EvenArchived = place.EvenArchived }, cancellationToken);
        if (beside is null || beside.Path != to) return todo;
        var number = 0;
        var page = await _library.ChangeLineAsync(to, lines =>
        {
            var line = Line(lines, todo);
            number = line.Number;
            // The one it was, where it was: one that's come from another list is after them all. Failing that, one that says it.
            var others = lines.Where(one => one.Words == beside.Text && !one.Done && one.Number != line.Number && one.Day == beside.Day).ToArray();
            if ((others.FirstOrDefault(one => one.Number == beside.Line) ?? others.FirstOrDefault()) is not { } found) return null;
            number = TaskLines.Moved(lines, line, found, place.After is not null);
            return new LineChange(line.Key(lines)) { Beside = found.Key(lines), Below = place.After is not null };
        }, keep: false, cancellationToken);
        // Others can say the same, so it's known by where it is now.
        return TaskLines.Read(page) is var now && number < now.Count && now[number].Words == todo.Text ? As(todo, now[number]) : todo;
    }

    /// <summary>Where something goes in a run of others: after one, ahead of one, or at the end.</summary>
    private static int Beside(IEnumerable<string> ids, TodoPlace place)
    {
        var all = ids.ToList();
        if (place.After is { } after) return all.IndexOf(after) is >= 0 and var at ? at + 1 : throw NoSuchTodo();
        return place.Before is { } before ? all.IndexOf(before) is >= 0 and var ahead ? ahead : throw NoSuchTodo() : all.Count;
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
        var made = await _library.CreatePageAsync(ListsFolder, null, ListName(name), null, null, 0, cancellationToken);
        return new TodoList(made.Path, Path.GetFileNameWithoutExtension(made.Path), 0, NoList: false);
    }

    public async Task<PlacedPage> RenameListAsync(
        string path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken) =>
        await _library.RenamePageAsync(await PageAsync(path, list: true, cancellationToken), ListName(name), synced, cancellationToken);

    /// <summary>A name for a list somebody makes, which can't be the one that's kept for to-dos in none.</summary>
    private static string ListName(string? name) => !IsFirst((name ?? "").Trim()) ? name ?? ""
        : throw new LibraryException($"“{FirstList}” is where to-dos with no list are kept. Choose another name.", "conflict");

    /// <summary>Puts a list away, with everything in it, or has it back.</summary>
    public async Task ArchiveListAsync(string path, bool archived, CancellationToken cancellationToken)
    {
        var page = await PageAsync(path, list: true, cancellationToken);
        if (archived && IsFirst(Path.GetFileNameWithoutExtension(page)))
            throw new LibraryException("To-dos with no list can’t be archived.", "conflict");
        await LabelAsync(page, PageDocument.Archived, archived ? NoteReading.Yes : null, cancellationToken);
    }

    /// <summary>Puts a list after another, or ahead of all of them.</summary>
    public async Task PlaceListAsync(string path, string? after, CancellationToken cancellationToken)
    {
        var page = await PageAsync(path, list: true, cancellationToken);
        var lists = await _index.AskAsync((connection, _) => Lists(connection).Where(list => !list.Archived && !list.List.NoList).ToList(), cancellationToken);
        if (lists.FindIndex(list => list.List.Path == page) is not (>= 0 and var from)) throw new LibraryException("This list is archived.", "conflict");
        var moving = lists[from];
        lists.RemoveAt(from);
        var at = after is null ? 0 : lists.FindIndex(list => list.List.Path == after.Trim('/')) + 1;
        if (after is not null && at == 0) throw new LibraryException("This list is no longer here.", "not_found");
        lists.Insert(at, moving);
        // There are never so many that each can't simply be numbered, and only those whose number is another are written.
        for (var index = 0; index < lists.Count; index++)
            if (lists[index].Place != index + 1) await NumberListAsync(lists[index].List.Path, index + 1, cancellationToken);
    }

    /// <summary>Says where a list is among the person's.</summary>
    internal Task NumberListAsync(string page, int number, CancellationToken cancellationToken) =>
        LabelAsync(page, PageDocument.Place, number.ToString(CultureInfo.InvariantCulture), cancellationToken);

    /// <summary>Puts a list in Trash.</summary>
    /// <param name="deleted">As for <see cref="DeleteAsync"/>.</param>
    public Task DeleteListAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken) =>
        DeletePageAsync(path, list: true, synced, deleted, cancellationToken);

    // ───────────────────────────── Both ─────────────────────────────

    private async Task DeletePageAsync(
        string path, bool list, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken,
        ICollection<string>? kept = null, Action<IReadOnlyList<string>>? validate = null) =>
        await _library.DeletePageAsync(await PageAsync(path, list, cancellationToken), synced, deleted, cancellationToken, kept, validate);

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

    /// <summary>
    /// What a page or a folder of the person's is here, by its path exactly as the drive has it: a note, a list, or a
    /// notebook. The list for to-dos that are in none is no list to anybody.
    /// </summary>
    internal Task<NoteShareKind> KindAsync(string? path, CancellationToken cancellationToken)
    {
        var asked = (path ?? "").Trim('/');
        return _index.AskAsync((connection, seen) =>
            Sql.Rows(connection, null, "SELECT area, title FROM note_pages WHERE path = $path AND attached = 0",
                    row => row.GetString(0) == NoteAreas.Lists ? IsFirst(row.GetString(1)) ? (NoteShareKind?)null : NoteShareKind.List : NoteShareKind.Note,
                    ("$path", asked)) is [{ } kind] ? kind
            : Notebooks(connection, seen).Any(one => one.Path == asked) ? NoteShareKind.Notebook
            : throw new LibraryException("That’s no longer here.", "not_found"), cancellationToken);
    }

    /// <summary>What notes and lists of the person's are called, by where each is. A page that's neither isn't among them.</summary>
    internal Task<Dictionary<string, string>> TitlesAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken) =>
        _index.AskAsync((connection, _) => Sql.Rows(connection, null, "SELECT path, title FROM note_pages WHERE path IN (SELECT value FROM json_each($paths))",
            row => (Path: row.GetString(0), Title: row.GetString(1)), ("$paths", JsonSerializer.Serialize(paths)))
            .ToDictionary(row => row.Path, row => row.Title, StringComparer.Ordinal), cancellationToken);

    /// <summary>Where each note in one of the person's notebooks is.</summary>
    internal Task<string[]> PathsInAsync(string notebook, CancellationToken cancellationToken) => _index.AskAsync((connection, _) =>
        Sql.Rows(connection, null, "SELECT path FROM note_pages WHERE notebook = $notebook AND attached = 0", row => row.GetString(0),
            ("$notebook", notebook)).ToArray(), cancellationToken);

    /// <summary>
    /// Whether what's at a path in My files is a note, a notebook or a to-do list, and so shared as that. The folder of all of
    /// an app's notes is one to look in like any other, though notes straight in it have it for a notebook.
    /// </summary>
    internal async Task<bool> HasAsync(string path, CancellationToken cancellationToken)
    {
        if (path.IndexOf('/') is not (> 0 and var slash)
            || !Areas.Any(area => area.Folder.Equals(path[..slash], StringComparison.OrdinalIgnoreCase))) return false;
        try
        {
            await KindAsync(path, cancellationToken);
            return true;
        }
        catch (LibraryException error) when (error.Code == "not_found") { return false; }
    }

    /// <summary>
    /// Which notebook a note is in, going only by where it is, as the index has it; whether it's a list instead; or null for
    /// a page that's neither. It says nothing of whether there is one.
    /// </summary>
    internal static (bool List, string? Notebook)? Whereabouts(string path)
    {
        var parts = path.Split('/');
        if (parts.Length < 2 || !PageSource.IsPage(parts[^1])) return null;
        var area = Areas.FirstOrDefault(one => one.Folder.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).Area;
        return area switch
        {
            null => null,
            NoteAreas.Lists => (true, null),
            _ => (false, parts.Length > 2 ? $"{parts[0]}/{parts[1]}" : area == NoteAreas.Notes ? null : parts[0])
        };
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

    private async Task<string?> DefaultListAsync(CancellationToken cancellationToken) =>
        (await TodosAsync(null, cancellationToken)).Lists.FirstOrDefault(one => one.NoList)?.Path;

    private async Task<string> ListAsync(string? list, CancellationToken cancellationToken, bool evenArchived = false)
    {
        if (!string.IsNullOrWhiteSpace(list)) return await OpenListAsync(list, cancellationToken, evenArchived);
        if (await DefaultListAsync(cancellationToken) is { } there) return there;
        try { return (await _library.CreatePageAsync(ListsFolder, null, FirstList, null, null, 0, cancellationToken)).Path; }
        // Two to-dos added at once, with no list yet: the other one made it.
        catch (LibraryException error) when (error.Code == "conflict")
        {
            if (await DefaultListAsync(cancellationToken) is { } made) return made;
            throw;
        }
    }

    /// <summary>A list a request names to put something in, which would be out of sight in one that's been put away.</summary>
    private async Task<string> OpenListAsync(string list, CancellationToken cancellationToken, bool evenArchived = false)
    {
        var page = await PageAsync(list, list: true, cancellationToken);
        return evenArchived || await _index.AskAsync((connection, _) => Sql.Number(connection, null,
                "SELECT archived FROM note_pages WHERE path = $path", ("$path", page)), cancellationToken) == 0
            ? page
            : throw new LibraryException("This list is archived. Put it back first, or choose another.", "conflict");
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
    /// <param name="into">Whose list it goes to.</param>
    private async Task<Todo> MoveTodoAsync(Todo todo, NotesService into, string? to, TodoChange change, CancellationToken cancellationToken)
    {
        var html = (await _library.ReadPageAsync(todo.Path, cancellationToken)).Html;
        var lines = TaskLines.Read(html);
        var line = Line(lines, todo);
        var edit = Changed(line, lines, change);
        // Moving only transfers one line. Completing it afterward keeps its next occurrence in the new list.
        if (edit.Next is not null)
            throw new LibraryException("Move this repeating to-do first, then mark it complete.", "conflict");
        to ??= await into.ListAsync(null, cancellationToken);
        // As it's to be, with everything it holds but the lines under it, which stay.
        var changed = TaskLines.Apply(html, edit, loosely: false);
        var now = TaskLines.Read(changed)[line.Number];
        var added = await into.AddAsync(to, new LineChange(Line: null)
        {
            Holding = into == this ? TaskLines.Holding(changed, now) : Vetted(TaskLines.Holding(changed, now), now),
            Done = now.Done,
            DoneAt = now.DoneAt,
            Day = now.Day,
            Time = now.Marks.Time,
            Repeat = now.Marks.Repeat,
            Turn = now.Marks.Turn,
            Order = now.Marks.Order
        }, cancellationToken);
        try { await RemoveLineAsync(todo, keep: false, cancellationToken, read: line); }
        catch
        {
            await into.RemoveLineAsync(added, keep: false, CancellationToken.None);
            throw;
        }
        return added;
    }

    /// <summary>
    /// What a line from another person's page holds, for putting in one of somebody else's: only what the editor could have
    /// sent, as though they had typed it. What's on a drive can have been written there by anything.
    /// </summary>
    private static string Vetted(string holding, TaskLine line)
    {
        try { return PageMarkup.Render(holding); }
        catch (LibraryException) { return $"<p>{PageMarkup.Escape(line.Words)}</p>"; }
    }

    /// <param name="read">The line as it was read, to take out only if it's still that: ticked since, say, it would be lost.</param>
    private Task<string> RemoveLineAsync(Todo todo, bool keep, CancellationToken cancellationToken, TaskLine? read = null,
        Action<IReadOnlyList<TaskLine>, TaskLine>? removing = null) =>
        _library.ChangeLineAsync(todo.Path, lines =>
        {
            var line = Line(lines, todo);
            if (read is not null && line.Marks with { Order = null } != read.Marks with { Order = null })
                throw new LibraryException("This to-do is being changed somewhere else. Try again in a moment.", "busy");
            removing?.Invoke(lines, line);
            return new LineChange(line.Key(lines)) { Removes = true };
        }, keep, cancellationToken);

    /// <summary>What's to be done to a line for this, and when it was done if that's what it is.</summary>
    private LineChange Changed(TaskLine line, IReadOnlyList<TaskLine> lines, TodoChange change)
    {
        // Ticked already, such as on another phone a moment ago: when it was done stays as it was.
        var ticks = change.Done is { } done && done != line.Done;
        var edit = new LineChange(line.Key(lines))
        {
            Done = ticks ? change.Done : null,
            DoneAt = ticks && change.Done == true ? Second(_library.Clock.GetUtcNow()) : null,
            ChangesDay = change.ChangesDay,
            Day = change.Day,
            ChangesTime = change.ChangesTime,
            Time = change.Time,
            ChangesRepeat = change.ChangesRepeat,
            Repeat = change.Repeat,
            ChangesTurn = change.ChangesTurn,
            Turn = change.Turn,
            Words = change.Text == line.Words ? null : change.Text
        };
        return ticks && change.Done == true ? edit with { Next = line.Marks.With(edit).Next(change.Today) } : edit;
    }

    /// <summary>A to-do with the day it would come back on, if it would.</summary>
    internal static Todo Upcoming(Todo todo, DateOnly? today) =>
        todo.Done ? todo : todo with { Next = new LineMarks(Day: todo.Day, Repeat: todo.Repeat, Turn: todo.Turn).Next(today) };

    private static void NeedDay(DateOnly? day, string? time, string? repeat)
    {
        if (day is null && (time ?? repeat) is not null)
            throw new LibraryException(time is not null ? "Choose a day for that time." : "Choose the first day it’s for.");
    }

    internal async Task<Todo> TodoAsync(string id, CancellationToken cancellationToken) =>
        await _index.AskAsync((connection, _) => Read(connection, "t.id = $id", "t.line", 1, ("$id", id))
            .Select(row => row.Todo).FirstOrDefault(), cancellationToken) ?? throw NoSuchTodo();

    /// <summary>The line a to-do is, of its page as it is at this moment, which may not be as it was when it was asked for.</summary>
    private static TaskLine Line(IReadOnlyList<TaskLine> lines, Todo todo) =>
        lines.FirstOrDefault(line => NotesIndex.TodoId(todo.Path, line) == todo.Id) ?? throw NoSuchTodo();

    private static List<(Todo Todo, long At, long Row, LineOrder? Order)> Read(
        SqliteConnection connection, string where, string order, int? limit, params (string, object?)[] values) =>
        Sql.Rows(connection, null, $"""
            SELECT t.id, t.words, t.done, t.done_at, t.day, p.path, p.area, p.title, t.rowid, t.time, t.repeat, t.placed, t.line, t.turn
            FROM note_todos t JOIN note_pages p ON p.id = t.page WHERE ({where}) ORDER BY {order} LIMIT {limit ?? -1}
            """, row =>
        {
            var list = row.GetString(6) == NoteAreas.Lists;
            var at = row.IsDBNull(3) ? (long?)null : row.GetInt64(3);
            return (new Todo(row.GetString(0), row.GetString(1), row.GetInt64(2) != 0,
                at is { } done ? DateTimeOffset.FromUnixTimeMilliseconds(done) : null, TaskLines.Day(row.Text(4)), row.GetString(5),
                list ? row.GetString(7) : null, list ? null : row.GetString(7), row.Text(9), row.Text(10), Line: (int)row.GetInt64(12),
                Turn: TaskLines.Day(row.Text(13))), at ?? 0, row.GetInt64(8),
                TaskLines.Order(row.Text(11)));
        }, values);

    private static Todo As(Todo todo, TaskLine line) => todo with
    {
        Id = NotesIndex.TodoId(todo.Path, line),
        Text = line.Words,
        Done = line.Done,
        DoneAt = line.DoneAt,
        Day = line.Day,
        Time = line.Marks.Time,
        Repeat = line.Marks.Repeat,
        Turn = line.Marks.Turn,
        Line = line.Number
    };

    /// <summary>A day as a request says it, or null when it isn't one.</summary>
    public static DateOnly? Day(string? text) => TaskLines.Day(text);

    /// <summary>A time of day as a request says it, 15:00, or null when it isn't one.</summary>
    public static string? Time(string? text) => TaskLines.Time(text);

    /// <summary>A repeat as a request says it, written the one way it's kept, or null when it isn't one there is here.</summary>
    public static string? Repeat(string? text) => RepeatRule.Of(text)?.Text;

    private static string Words(string? text)
    {
        var words = TaskLines.OneLine(text ?? "");
        if (words.Length == 0) throw new LibraryException("Type what’s to be done.");
        return words.Length <= LongestTodo ? words : throw new LibraryException("That’s too long for a to-do. Put it in a note instead.");
    }

    private static DateTimeOffset Second(DateTimeOffset time) => DateTimeOffset.FromUnixTimeSeconds(time.ToUnixTimeSeconds());

    internal static string Cursor(long at, long id) => string.Create(CultureInfo.InvariantCulture, $"{at}.{id}");

    internal static (long At, long Id)? Cursor(string? before)
    {
        if (string.IsNullOrEmpty(before)) return null;
        var parts = before.Split('.');
        return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var at)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? (at, id)
                : throw new LibraryException("That page isn’t one Uncloud gave.");
    }

    private static LibraryException NoSuchNotebook() => new("That notebook is no longer here.", "not_found");

    internal static LibraryException NoSuchTodo() =>
        new("That to-do isn’t there any more. It may have been changed or deleted somewhere else.", "not_found");
}
