using Homebase.Core;
using Homebase.Core.Notes;
using Homebase.Core.Providers;
using Homebase.Tests.Calendar;

namespace Homebase.Tests;

/// <summary>
/// Being reminded of to-dos (docs/notes.md, Reminders): one with a time, at that time where the person is, until it's
/// done, has been seen, or its day is over.
/// </summary>
public sealed class TodoRemindersTests : IDisposable
{
    private const string Here = "America/Los_Angeles";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly TestClock _clock = new();
    private readonly LibraryService _library;
    private readonly NotesService _notes;

    public TodoRemindersTests()
    {
        _root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName);
        _library = new LibraryService(_root, new MetadataIndex()) { Clock = _clock };
        _library.Initialize();
        _notes = new NotesService(_library) { ReadFor = TimeSpan.FromSeconds(30) };
        // Eight in the morning on a Monday in Los Angeles.
        At("2027-03-01T16:00:00Z");
    }

    public void Dispose()
    {
        _notes.Dispose();
        _library.Dispose();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private void At(string moment) => _clock.Advance(DateTimeOffset.Parse(moment) - _clock.GetUtcNow());

    /// <summary>A list as it was last changed at a moment, which is when its to-dos can be said to have had their times.</summary>
    private void List(string name, string changed, params string[] lines)
    {
        var path = Path.Combine(_root, "To-dos", $"{name}.html");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"""
            <!doctype html><html><head><meta charset="utf-8"><meta name="generator" content="Uncloud"><title>{name}</title></head><body><ul class="tasks">
            {string.Join('\n', lines)}
            </ul></body></html>
            """);
        File.SetLastWriteTimeUtc(path, DateTime.Parse(changed, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
    }

    private static string Line(string words, string? day = null, string? time = null, bool done = false) =>
        $"""<li class="task"{(day is null ? "" : $" data-day=\"{day}\"")}{(time is null ? "" : $" data-time=\"{time}\"")}><input type="checkbox" disabled{(done ? " checked" : "")}> <p>{words}</p></li>""";

    private async Task<string[]> Due(int? days = null, string zone = Here) =>
        [.. (await _notes.RemindersAsync(zone, days, None)).Reminders.Select(each => $"{each.At} {each.Todo.Text}")];

    [Fact]
    public async Task One_with_a_time_is_told_of_at_that_time_and_one_with_only_a_day_never_is()
    {
        List("House", "2027-02-28T00:00:00Z", Line("Call the plumber", "2027-03-01", "09:00"), Line("Buy stamps", "2027-03-01"), Line("Paint"),
            Line("Done already", "2027-03-01", "09:00", done: true), Line("Water the plants", "2027-03-04", "18:30"));

        // What's coming within the hour, to show on time, and a week of it for a phone.
        Assert.Equal(["2027-03-01T17:00:00Z Call the plumber"], await Due());
        Assert.Equal(["2027-03-01T17:00:00Z Call the plumber", "2027-03-05T02:30:00Z Water the plants"], await Due(7));
        // Nine is nine wherever the person is.
        Assert.Equal(["2027-03-01T14:00:00Z Call the plumber"], (await Due(1, "America/New_York")).Take(1));

        // It's there from then until it's done.
        At("2027-03-01T23:00:00Z");
        Assert.Equal(["2027-03-01T17:00:00Z Call the plumber"], await Due());
        var todo = (await _notes.TodosAsync(null, None)).Todos.Single(one => one.Text == "Call the plumber");
        await _notes.ChangeAsync(todo.Id, new TodoChange(true, false, null, null, null), None);
        Assert.Empty(await Due());
    }

    [Fact]
    public async Task It_is_gone_once_seen_or_its_day_is_over_and_back_at_another_time()
    {
        List("House", "2027-02-28T00:00:00Z", Line("Call the plumber", "2027-03-01", "09:00"), Line("Ring Mum", "2027-03-01", "10:00"));
        At("2027-03-01T18:30:00Z");
        var due = (await _notes.RemindersAsync(Here, null, None)).Reminders;
        Assert.Equal(["Call the plumber", "Ring Mum"], due.Select(each => each.Todo.Text));
        Assert.Equal(["House", "House"], due.Select(each => each.Where));
        var plumber = due[0].Todo;
        await _notes.RemindedAsync(plumber.Id, plumber.Day, plumber.Time, None);
        Assert.Equal(["2027-03-01T18:00:00Z Ring Mum"], await Due());
        // Its page read again for something else doesn't bring it back.
        await _notes.AddAsync("Sweep", null, "To-dos/House.html", None);
        Assert.Equal(["2027-03-01T18:00:00Z Ring Mum"], await Due());

        // Nor does another name for its list, which gives it another id.
        await _notes.RenameListAsync("To-dos/House.html", "Home", [], None);
        Assert.Equal(["2027-03-01T18:00:00Z Ring Mum"], await Due());
        plumber = (await _notes.TodosAsync(null, None)).Todos.Single(one => one.Text == "Call the plumber");

        // Put off until later, it's told of again then.
        await _notes.ChangeAsync(plumber.Id, new TodoChange(null, false, null, null, null) { ChangesTime = true, Time = "11:15" }, None);
        Assert.Equal(["2027-03-01T18:00:00Z Ring Mum", "2027-03-01T19:15:00Z Call the plumber"], await Due());

        // What wasn't done is under Today the next day, and isn't told of again.
        At("2027-03-02T08:00:01Z");
        Assert.Empty(await Due());
        // To anybody still in Monday it is.
        Assert.Equal(2, (await Due(zone: "Pacific/Honolulu")).Length);
    }

    [Fact]
    public async Task One_whose_time_had_gone_by_when_it_was_given_it_is_not_told_of()
    {
        At("2027-03-01T20:00:00Z");
        // Changed at noon there: nine had gone by, and one had not.
        List("House", "2027-03-01T20:00:00Z", Line("Write down what was done", "2027-03-01", "09:00"), Line("Ring Mum", "2027-03-01", "13:00"));
        Assert.Equal(["2027-03-01T21:00:00Z Ring Mum"], await Due());
        At("2027-03-01T22:00:00Z");
        Assert.Equal(["2027-03-01T21:00:00Z Ring Mum"], await Due());
        // In no list, as far as whoever added it knows, so it isn't said to be in one.
        List("To-dos", "2027-03-01T22:00:00Z", Line("Post the letter", "2027-03-01", "14:30"));
        Assert.Equal(["House", null], (await _notes.RemindersAsync(Here, null, None)).Reminders.Select(each => each.Where));
    }

    [Fact]
    public async Task Two_that_say_the_same_are_each_seen_for_themselves_and_stay_so_when_moved()
    {
        foreach (var list in new[] { "Home", "Work" }) List(list, "2027-02-28T00:00:00Z", Line("Call the office", "2027-03-01", "09:00"));
        At("2027-03-01T17:30:00Z");
        async Task<string[]> Where() => [.. (await _notes.RemindersAsync(Here, null, None)).Reminders.Select(each => each.Where ?? "")];
        Assert.Equal(["Home", "Work"], await Where());
        var home = (await _notes.RemindersAsync(Here, null, None)).Reminders[0].Todo;
        await _notes.RemindedAsync(home.Id, home.Day, home.Time, None);
        Assert.Equal(["Work"], await Where());

        // In another list, or under another name for it, each is as it was, though neither has the id it had.
        await _notes.CreateListAsync("Errands", None);
        home = (await _notes.TodosAsync(null, None)).Todos.Single(todo => todo.List == "Home");
        await _notes.ChangeAsync(home.Id, new TodoChange(null, false, null, null, "To-dos/Errands.html"), None);
        Assert.Equal(["Work"], await Where());
        await _notes.RenameListAsync("To-dos/Work.html", "Office", [], None);
        Assert.Equal(["Office"], await Where());
        var office = Assert.Single((await _notes.RemindersAsync(Here, null, None)).Reminders).Todo;
        await _notes.RemindedAsync(office.Id, office.Day, office.Time, None);
        Assert.Empty(await Where());
    }

    [Fact]
    public async Task What_is_in_an_archived_list_tells_nobody()
    {
        List("House", "2027-02-28T00:00:00Z", Line("Call the plumber", "2027-03-01", "09:00"));
        Assert.Single(await Due());
        await _notes.ArchiveListAsync("To-dos/House.html", true, None);
        Assert.Empty(await Due());
        await _notes.ArchiveListAsync("To-dos/House.html", false, None);
        Assert.Single(await Due());
    }

    [Fact]
    public async Task An_index_from_before_there_were_reminders_has_them()
    {
        List("House", "2027-02-28T00:00:00Z", Line("Call the plumber", "2027-03-01", "09:00"));
        Assert.Single(await Due());
        using (var connection = MetadataIndex.Open(_root))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE todo_reminders";
            command.ExecuteNonQuery();
        }
        // Nothing has changed its page, so it isn't read again, and yesterday's change is still when it had its time.
        At("2027-03-01T18:00:00Z");
        Assert.Equal(["2027-03-01T17:00:00Z Call the plumber"], await Due());
        var todo = Assert.Single((await _notes.RemindersAsync(Here, null, None)).Reminders).Todo;
        await _notes.RemindedAsync(todo.Id, todo.Day, todo.Time, None);
        Assert.Empty(await Due());
    }

    [Fact]
    public async Task Only_so_far_ahead_and_only_somewhere_there_is()
    {
        await Assert.ThrowsAsync<LibraryException>(() => Due(9));
        await Assert.ThrowsAsync<LibraryException>(() => Due(zone: "Mars/Olympus"));
        await Assert.ThrowsAsync<LibraryException>(() => _notes.RemindedAsync("x", null, "09:00", None));
    }
}
