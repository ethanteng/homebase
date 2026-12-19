using System.ComponentModel;
using Homebase.Core.Apps;
using ModelContextProtocol.Server;

namespace Homebase.Server;

/// <summary>
/// What a connected app can do with notes (docs/connected-apps.md, What an app can do). Those that change something say so,
/// for an app that asks its person first.
/// </summary>
[McpServerToolType]
internal sealed class AppNoteTools(NotesForApps notes, IHttpContextAccessor context)
{
    [McpServerTool(Name = "search_notes", Title = "Search notes", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Finds the person's notes, and those other people here share with them, the last changed first. Every word has to be in the note, "
        + "each as a word or the start of one, so a few distinctive words find more than a whole sentence. With nothing given, it lists the newest notes.")]
    public Task<AppNotesFound> Search(
        [Description("Words to look for, all of them in one note.")] string? query = null,
        [Description("Only notes in this notebook, by its id from list_notebooks, or its name.")] string? notebook = null,
        [Description("How many to list, up to 50. 20 unless said.")] int? limit = null,
        [Description("The next of an earlier answer, with everything else the same, for the page after it.")] string? next = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.SearchAsync(AppTools.Caller(context), query, notebook, limit, next, cancellationToken));

    [McpServerTool(Name = "read_note", Title = "Read a note", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Reads a note search_notes found, as Markdown. A checklist line that's for a day says so at its end, as "
        + "{2026-12-20}, {2026-12-20 15:00} or, for one that repeats, {2026-12-20 15:00 FREQ=WEEKLY;BYDAY=SU}. Pictures and attached files are only named: "
        + "they can't be opened here.")]
    public Task<AppNote> Read(
        [Description("The note's id, as search_notes gave it.")] string id,
        [Description("The next of the last answer, to read on from there.")] string? next = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.ReadAsync(AppTools.Caller(context), id, next, cancellationToken));

    [McpServerTool(Name = "create_note", Title = "Make a note", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Makes a new note. Look for one that's there already first, if the person may have one about the same thing.")]
    public Task<AppNoteDone> Create(
        [Description("Its title, on one line.")] string title,
        [Description("What it says under its title, as Markdown: headings, lists, checklists (- [ ] and - [x]), tables, quotes, code, bold, italic and links.")] string? text = null,
        [Description("The notebook to put it in, by its id from list_notebooks, or its name. Leave out for none.")] string? notebook = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.CreateAsync(AppTools.Caller(context), title, text, notebook, cancellationToken));

    [McpServerTool(Name = "edit_note", Title = "Change a note", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Changes some of a note's words, adds to its end, or both. Read it first, then give the words to change exactly as they are there. "
        + "Only those change: everything else in the note stays as it is. Its title is its first heading. The person can undo it.")]
    public Task<AppNoteDone> Edit(
        [Description("The note's id.")] string id,
        [Description("What to change, one after another.")] AppNoteEdit[]? edits = null,
        [Description("What to add after everything else in the note, as Markdown.")] string? add = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.EditAsync(AppTools.Caller(context), id, edits, add, cancellationToken));

    [McpServerTool(Name = "move_note", Title = "Move a note", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Moves a note to another notebook, or to none.")]
    public Task<AppNoteDone> Move(
        [Description("The note's id.")] string id,
        [Description("The notebook to move it to, by its id from list_notebooks, or its name. Leave out for none.")] string? notebook = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.MoveAsync(AppTools.Caller(context), id, notebook, cancellationToken));

    [McpServerTool(Name = "delete_note", Title = "Delete a note", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Puts a note in Trash, where its person can put it back for 30 days. One that's shared, or has comments, can't be deleted here.")]
    public Task<string> Delete([Description("The note's id.")] string id, CancellationToken cancellationToken = default) =>
        AppTools.Told(async () => $"“{await notes.DeleteAsync(AppTools.Caller(context), id, cancellationToken)}” is in Trash.");

    [McpServerTool(Name = "list_notebooks", Title = "List notebooks", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Lists the person's notebooks, and those other people here share with them.")]
    public Task<AppNotebooks> Notebooks(CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.NotebooksAsync(AppTools.Caller(context), cancellationToken));

    [McpServerTool(Name = "create_notebook", Title = "Make a notebook", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Makes a new, empty notebook.")]
    public Task<AppNotebook> CreateNotebook([Description("What to call it.")] string name, CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.CreateNotebookAsync(AppTools.Caller(context), name, cancellationToken));

    [McpServerTool(Name = "rename_notebook", Title = "Rename a notebook", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Gives a notebook another name. The ids of the notes in it change with it.")]
    public Task<AppNotebook> RenameNotebook(
        [Description("The notebook, by its id from list_notebooks, or its name.")] string notebook,
        [Description("What to call it.")] string name, CancellationToken cancellationToken = default) =>
        AppTools.Told(() => notes.RenameNotebookAsync(AppTools.Caller(context), notebook, name, cancellationToken));

    [McpServerTool(Name = "delete_notebook", Title = "Delete a notebook", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Puts a notebook in Trash with every note in it, where its person can put it back for 30 days. One that's shared, or has anything shared "
        + "in it, can't be deleted here.")]
    public Task<string> DeleteNotebook(
        [Description("The notebook, by its id from list_notebooks, or its name.")] string notebook, CancellationToken cancellationToken = default) =>
        AppTools.Told(async () => $"The notebook “{await notes.DeleteNotebookAsync(AppTools.Caller(context), notebook, cancellationToken)}” is in Trash, with what was in it.");
}
