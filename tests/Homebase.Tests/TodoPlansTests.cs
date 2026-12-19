using Homebase.Core;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Providers;
using Microsoft.Data.Sqlite;

namespace Homebase.Tests;

/// <summary>
/// When a to-do is for, how it comes back, the order they're in, which notes are favorites and which lists are put away
/// (docs/notes.md). All of it is in the pages themselves, so what matters is that each is said there and nowhere else,
/// that saying it loses nothing somebody is typing, and that what repeats comes back once however it was ticked.
/// </summary>
public sealed class TodoPlansTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly LibraryService _library;
    private readonly NotesService _notes;
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A Wednesday.</summary>
    private static readonly DateOnly Today = new(2026, 12, 16);
    private const string Wednesdays = "FREQ=WEEKLY;BYDAY=WE";

    public TodoPlansTests()
    {
        _root = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Library")).FullName);
        _library = new LibraryService(_root, new MetadataIndex());
        _library.Initialize();
        _notes = new NotesService(_library) { ReadFor = TimeSpan.FromSeconds(30) };
    }

    public void Dispose()
    {
        _notes.Dispose();
        _library.Dispose();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Local(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    private string Text(string relative) => File.ReadAllText(Local(relative));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Local(relative))!);
        File.WriteAllText(Local(relative), text);
    }

    private static DateOnly Day(int date) => new(2026, 12, date);

    private Task<TodoPage> Page(DateOnly? today = null) => _notes.TodosAsync(DateTimeOffset.UtcNow.AddHours(-1), None, today ?? Today);

    /// <summary>What's still to do, as it's shown: each with its day of the month if it has one.</summary>
    private async Task<string[]> Shown(DateOnly? today = null) =>
        (await Page(today)).Todos.Where(todo => !todo.Done).Select(todo => todo.Day is { } day ? $"{day.Day} {todo.Text}" : todo.Text).ToArray();

    private async Task<Todo> One(string text) => Assert.Single((await Page()).Todos, todo => todo.Text == text && !todo.Done);

    private Task<Todo> Add(string text, int? day = null, string? list = null, string? time = null, string? repeat = null) =>
        _notes.AddAsync(text, day is { } date ? Day(date) : null, list, None, null, time, repeat);

    private Task<Todo> Tick(Todo todo, DateOnly? today = null, bool done = true) =>
        _notes.ChangeAsync(todo.Id, new TodoChange(done, false, null, null, null) { Today = today ?? Today }, None);

    private async Task Put(string text, int? day = null, string? list = null, string? after = null, string? before = null) =>
        await _notes.PlaceAsync((await One(text)).Id, new TodoPlace(day is { } date ? Day(date) : null, list,
            after is null ? null : (await One(after)).Id, before is null ? null : (await One(before)).Id, Today), None);

    private static string Line(string words, string rest = "", bool done = false) =>
        $"<li data-checked=\"{(done ? "true" : "false")}\"{rest}><p>{words}</p></li>";

    private static async Task<LibraryException> Refused(Func<Task> action) => await Assert.ThrowsAsync<LibraryException>(action);

    // ───────────────────────────── How it comes back ─────────────────────────────

    [Theory]
    [InlineData("FREQ=DAILY", "2026-12-16", "2026-12-16", "2026-12-17")]
    [InlineData("FREQ=DAILY;INTERVAL=3", "2026-12-17", "2026-12-16", "2026-12-20")]
    // Missed for a week, it isn't there seven times, and it keeps to the days it would have been on.
    [InlineData("FREQ=DAILY", "2026-12-09", "2026-12-16", "2026-12-17")]
    [InlineData("FREQ=DAILY;INTERVAL=3", "2026-12-09", "2026-12-16", "2026-12-18")]
    [InlineData("FREQ=WEEKLY;BYDAY=WE", "2026-12-16", "2026-12-16", "2026-12-23")]
    [InlineData("FREQ=WEEKLY;BYDAY=WE", "2026-12-02", "2026-12-17", "2026-12-23")]
    // Moved to another day once, it goes back to its own.
    [InlineData("FREQ=WEEKLY;BYDAY=WE", "2026-12-17", "2026-12-17", "2026-12-23")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", "2026-12-18", "2026-12-18", "2026-12-21")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR", "2026-12-16", "2026-12-16", "2026-12-18")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR", "2026-12-18", "2026-12-18", "2026-12-30")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE", "2026-12-16", "2027-01-20", "2027-01-27")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=18", "2026-12-18", "2026-12-18", "2027-01-18")]
    // The end of a month is the end of the next, however long that is, and the 31st again after.
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=31", "2027-01-31", "2027-01-31", "2027-02-28")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=31", "2027-02-28", "2027-02-28", "2027-03-31")]
    [InlineData("FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=1", "2026-10-01", "2026-12-16", "2027-01-01")]
    [InlineData("FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=16", "2026-12-16", "2026-12-16", "2027-12-16")]
    [InlineData("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29", "2024-02-29", "2024-02-29", "2025-02-28")]
    [InlineData("FREQ=DAILY;UNTIL=20261217", "2026-12-16", "2026-12-16", "2026-12-17")]
    [InlineData("FREQ=DAILY;UNTIL=20261216", "2026-12-16", "2026-12-16", null)]
    [InlineData("FREQ=DAILY", "9999-12-31", "2026-12-16", null)]
    [InlineData("FREQ=WEEKLY;BYDAY=MO", "0001-01-01", "2026-12-16", "2026-12-21")]
    // Nobody said what day it is.
    [InlineData("FREQ=DAILY", "2026-12-09", null, "2026-12-10")]
    public void What_repeats_comes_back_on_its_next_day(string rule, string day, string? today, string? next)
    {
        var said = RepeatRule.Of(rule)!;
        Assert.Equal(rule, said.Text);
        Assert.Equal(next is null ? null : DateOnly.Parse(next), said.Next(DateOnly.Parse(day), today is null ? null : DateOnly.Parse(today)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("FREQ=HOURLY")]
    [InlineData("FREQ=DAILY;INTERVAL=0")]
    [InlineData("FREQ=DAILY;BYDAY=MO")]
    [InlineData("FREQ=WEEKLY")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=32")]
    [InlineData("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30")]
    [InlineData("FREQ=DAILY;UNTIL=20261332")]
    [InlineData("FREQ=DAILY\n")]
    [InlineData("FREQ=DAILY\" onclick=\"x")]
    public void Anything_else_is_no_repeat(string rule) => Assert.Null(RepeatRule.Of(rule));

    [Fact]
    public void Days_are_kept_in_one_order_however_they_were_said() =>
        Assert.Equal("FREQ=WEEKLY;BYDAY=MO,FR,SU", RepeatRule.Of("FREQ=WEEKLY;INTERVAL=1;BYDAY=SU,FR,MO,FR")!.Text);

    [Fact]
    public async Task Ticking_one_that_repeats_marks_it_done_and_puts_the_next_after_it()
    {
        var house = (await _notes.CreateListAsync("House", None)).Path;
        var bins = await Add("Take the bins out", 16, house, "19:00", Wednesdays);
        await Add("Sweep", null, house);
        Assert.Equal(("19:00", Wednesdays, Day(23)), (bins.Time, bins.Repeat, (await One("Take the bins out")).Next));

        var done = await Tick(bins);
        Assert.Equal((true, Day(16), "19:00", null, null), (done.Done, done.Day, done.Time, done.Repeat, done.Next));
        var next = await One("Take the bins out");
        Assert.Equal((Day(23), "19:00", Wednesdays, Day(30)), (next.Day, next.Time, next.Repeat, next.Next));
        Assert.Matches("data-day=\"2026-12-16\" data-time=\"19:00\" data-done=\"[^\"]+\"><input type=\"checkbox\" disabled checked> <p>Take the bins out</p></li>"
            + "<li class=\"task\" data-day=\"2026-12-23\" data-time=\"19:00\" data-repeat=\"FREQ=WEEKLY;BYDAY=WE\"><input type=\"checkbox\" disabled> <p>Take the bins out</p></li>"
            + "<li class=\"task\"><input type=\"checkbox\" disabled> <p>Sweep</p></li>", Text(house));

        // Put back, it's one more to do this once. What comes next goes on from where it is.
        done = Assert.Single((await Page()).Todos, todo => todo.Done);
        await Tick(done, done: false);
        Assert.Equal(["16 Take the bins out", "23 Take the bins out", "Sweep"], await Shown());
        await Tick((await Page()).Todos[0]);
        Assert.Equal(["23 Take the bins out", "Sweep"], await Shown());
    }

    [Fact]
    public async Task One_missed_comes_back_once_and_one_that_has_ended_doesnt()
    {
        await Add("Vitamins", 9, repeat: "FREQ=DAILY");
        var forms = await Add("Forms", 16, repeat: "FREQ=DAILY;UNTIL=20261216");
        Assert.Null((await One("Forms")).Next);
        await Tick(await One("Vitamins"));
        await Tick(forms);
        Assert.Equal(["17 Vitamins"], await Shown());
    }

    [Fact]
    public async Task What_comes_back_holds_what_the_line_did_but_the_lines_under_it()
    {
        var made = await _notes.CreateAsync(null, "<h1>House</h1><ul>"
            + Line("<strong>Bins</strong> and <a href=\"https://example.com/\">boxes</a>", $" data-day=\"2026-12-16\" data-repeat=\"{Wednesdays}\"").Replace("</li>", $"<ul>{Line("Rinse")}</ul></li>")
            + "</ul><p>After</p>", null, 0, None);
        await Tick(await One("Bins and boxes"));
        Assert.Contains($"<ul><li class=\"task\"><input type=\"checkbox\" disabled> <p>Rinse</p></li></ul></li><li class=\"task\" data-day=\"2026-12-23\" data-repeat=\"{Wednesdays}\">"
            + "<input type=\"checkbox\" disabled> <p><strong>Bins</strong> and <a href=\"https://example.com/\" rel=\"noopener noreferrer\">boxes</a></p></li></ul>", Text(made.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_repeating_to_do_is_moved_and_completed_in_separate_requests(bool useDefaultList)
    {
        var house = await _notes.CreateListAsync("House", None);
        var destination = useDefaultList ? null : await _notes.CreateListAsync("Garden", None);
        var todo = await Add("Bins", 16, house.Path, repeat: Wednesdays);
        var sourceBefore = Text(house.Path);
        var destinationBefore = destination is null ? null : Text(destination.Path);
        var move = new TodoChange(null, false, null, null, destination?.Path ?? "") { Today = Today };

        Assert.Equal("conflict", (await Refused(() => _notes.ChangeAsync(todo.Id, move with { Done = true }, None))).Code);
        Assert.Equal(sourceBefore, Text(house.Path));
        if (destination is not null) Assert.Equal(destinationBefore, Text(destination.Path));
        else Assert.DoesNotContain((await Page()).Lists, list => list.NoList);

        var moved = await _notes.ChangeAsync(todo.Id, move, None);
        await Tick(moved);
        var next = await One("Bins");
        Assert.Equal((moved.Path, Day(23), Wednesdays), (next.Path, next.Day!.Value, next.Repeat));
    }

    [Theory]
    [InlineData(" data-time=\"09:00\"")]
    [InlineData(" data-repeat=\"FREQ=DAILY\"")]
    [InlineData(" data-order=\"2026-12-16/1\"")]
    public async Task An_older_editor_cannot_strip_task_plans_on_a_full_save(string plan)
    {
        var oldLine = Line("Bins", " data-day=\"2026-12-16\"");
        var plannedLine = Line("Bins", $" data-day=\"2026-12-16\"{plan}");
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{plannedLine}</ul>", null, 0, None);
        var before = Text(made.Path);
        var content = $"<h1>House</h1><ul>{oldLine}</ul><p>Other edit</p>";

        var refused = await Refused(() =>
            _library.SavePageAsync(made.Path, content, made.Tag, "phone", 1, None, supportsTaskPlans: false));
        Assert.Equal("conflict", refused.Code);
        Assert.Equal(before, Text(made.Path));

        var saved = await _library.SavePageAsync(made.Path, content, made.Tag, "web", 1, None, supportsTaskPlans: true);
        Assert.Contains("Other edit", Text(made.Path));
        // It has no newer activity to preserve, so an older editor can save it now.
        await _library.SavePageAsync(made.Path, content.Replace("Other edit", "Phone edit"), saved.Tag, "phone", 2, None,
            supportsTaskPlans: false);
        Assert.Contains("Phone edit", Text(made.Path));
    }

    [Fact]
    public async Task One_ticked_in_an_editor_comes_back_once_however_often_the_save_is_sent()
    {
        var open = Line("Bins", $" data-day=\"2026-12-16\" data-repeat=\"{Wednesdays}\"");
        var ticked = Line("Bins", $" data-day=\"2026-12-16\" data-repeat=\"{Wednesdays}\" data-done=\"2026-12-17T03:30:00Z\"", done: true);
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{open}</ul>", "laptop", 1, None);

        Task<SavedPage> Save(string content, string tag, long number) =>
            _library.SavePageAsync(made.Path, content, tag, "laptop", number, None, today: Today);
        var saved = await Save($"<h1>House</h1><ul>{ticked}</ul>", made.Tag, 2);
        // It isn't quite what the editor has, which reads it again before its next save.
        Assert.True(saved.Merged);
        Assert.Equal(["23 Bins"], await Shown());

        // The answer never came, and it's sent again, with more typed.
        saved = await Save($"<h1>House</h1><ul>{ticked}</ul><p>More</p>", made.Tag, 3);
        Assert.True(saved.Merged);
        Assert.Equal(["23 Bins"], await Shown());

        // Having read it again, it's as any page is.
        var page = await _library.ReadPageAsync(made.Path, None);
        var lines = TaskLines.Read(page.Html);
        Assert.Equal([(true, Day(16), null), (false, Day(23), Wednesdays)], lines.Select(line => (line.Done, line.Day!.Value, line.Marks.Repeat)));
        saved = await Save($"<h1>House</h1><ul>{Line("Bins", " data-day=\"2026-12-16\" data-done=\"2026-12-17T03:30:00Z\"", done: true)}"
            + $"{Line("Bins", $" data-day=\"2026-12-23\" data-repeat=\"{Wednesdays}\"")}</ul><p>More</p>", saved.Tag, 4);
        Assert.False(saved.Merged);
        Assert.Equal(["23 Bins"], await Shown());
    }

    /// <summary>Each is changed in the middle of the one it's under, which is still to be changed itself.</summary>
    [Fact]
    public async Task Ones_under_each_other_ticked_in_one_save_all_come_back_and_nothing_else_is_different()
    {
        static string Ticked(string words, string rest, string under = "") =>
            $"<li data-checked=\"true\" data-done=\"2026-12-17T03:30:00Z\" data-day=\"2026-12-16\"{rest}><p>{words}</p>{under}</li>";
        const string daily = " data-repeat=\"FREQ=DAILY\"";
        var deepest = $"<ul>{Ticked("Rinse", daily)}{Ticked("Last", " data-repeat=\"FREQ=DAILY;UNTIL=20261216\"")}</ul>";
        var content = $"<h1>House</h1><ul>{Ticked("Clean", $" data-time=\"19:00\" data-repeat=\"{Wednesdays}\"", $"<ul>{Ticked("Mop", daily, deepest)}{Line("Dust")}</ul>")}"
            + $"{Ticked("Bins", daily)}{Line("Post")}</ul><p>After <strong>all</strong> that</p>";
        var made = await _notes.CreateAsync(null, "<h1>House</h1>", "laptop", 1, None);
        Assert.True((await _library.SavePageAsync(made.Path, content, made.Tag, "laptop", 2, None, today: Today)).Merged);

        Assert.Equal(
            [
                "0 ✓ 16 Clean", "1 ✓ 16 Mop", "2 ✓ 16 Rinse", "2 17 Rinse FREQ=DAILY", "2 ✓ 16 Last", "1 17 Mop FREQ=DAILY", "1 Dust",
                $"0 23 Clean {Wednesdays}", "0 ✓ 16 Bins", "0 17 Bins FREQ=DAILY", "0 Post"
            ],
            TaskLines.Read(Text(made.Path)).Select(line =>
                $"{line.Depth}{(line.Done ? " ✓" : "")}{(line.Day is { } day ? $" {day.Day}" : "")} {line.Words} {line.Marks.Repeat}".TrimEnd()));
        Assert.Contains("</ul><p>After <strong>all</strong> that</p>", Text(made.Path), StringComparison.Ordinal);
        // The same again once it's been read and saved by an editor, so there's nothing in it that isn't a page.
        var page = await _library.ReadPageAsync(made.Path, None);
        Assert.Equal(page.Html, TaskLines.Settle(page.Html, Today));
        Assert.Equal("19:00", Assert.Single(TaskLines.Read(page.Html), line => line is { Words: "Clean", Done: false }).Marks.Time);
    }

    [Fact]
    public async Task One_ticked_on_a_phone_comes_back_in_what_an_open_editor_saves()
    {
        var bins = Line("Bins", $" data-day=\"2026-12-16\" data-time=\"19:00\" data-repeat=\"{Wednesdays}\"");
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{bins}</ul>", "laptop", 1, None);
        await Tick(await One("Bins"));
        var saved = await _library.SavePageAsync(made.Path, $"<h1>House</h1><ul>{bins}</ul><p>Half a sen</p>", made.Tag, "laptop", 2, None, today: Today);
        Assert.True(saved.Merged);
        Assert.Equal(["23 Bins"], await Shown());
        Assert.Contains("<p>Half a sen</p>", Text(made.Path));
        Assert.Equal((1, 2), (TaskLines.Read(Text(made.Path)).Count(line => line.Done), TaskLines.Read(Text(made.Path)).Count));
    }

    // ───────────────────────────── When ─────────────────────────────

    [Fact]
    public async Task A_time_and_a_repeat_go_with_a_day_and_go_when_it_does()
    {
        Assert.Equal("Choose a day for that time.", (await Refused(() => Add("Dentist", time: "15:00"))).Message);
        Assert.Equal("Choose the first day it’s for.", (await Refused(() => Add("Dentist", repeat: Wednesdays))).Message);
        var dentist = await Add("Dentist", 18, time: "15:00", repeat: "FREQ=MONTHLY;BYMONTHDAY=18");
        dentist = await _notes.ChangeAsync(dentist.Id, new TodoChange(null, true, Day(21), null, null), None);
        Assert.Equal((Day(21), "15:00", "FREQ=MONTHLY;BYMONTHDAY=18"), (dentist.Day, dentist.Time, dentist.Repeat));
        dentist = await _notes.ChangeAsync(dentist.Id, new TodoChange(null, false, null, null, null) { ChangesTime = true, Time = "09:30", ChangesRepeat = true }, None);
        Assert.Equal((Day(21), "09:30", null), (dentist.Day, dentist.Time, dentist.Repeat));
        dentist = await _notes.ChangeAsync(dentist.Id, new TodoChange(null, true, null, null, null), None);
        Assert.Equal((null, null, null), (dentist.Day, dentist.Time, dentist.Repeat));
        await Refused(() => _notes.ChangeAsync(dentist.Id, new TodoChange(null, false, null, null, null) { ChangesTime = true, Time = "09:30" }, None));
        Assert.DoesNotContain("data-time=", Text(dentist.Path));

        // It goes along to another list, as it is.
        var work = (await _notes.CreateListAsync("Work", None)).Path;
        var quote = await Add("Quote", 18, time: "15:00", repeat: Wednesdays);
        quote = await _notes.ChangeAsync(quote.Id, new TodoChange(null, false, null, null, work), None);
        Assert.Equal((work, Day(18), "15:00", Wednesdays), (quote.Path, quote.Day, quote.Time, quote.Repeat));
    }

    [Theory]
    [InlineData(" data-time=\"25:00\"")]
    [InlineData(" data-time=\"9:00\"")]
    [InlineData(" data-repeat=\"FREQ=NOW\"")]
    [InlineData(" data-order=\"2026-12-16\"")]
    [InlineData(" data-order=\"2026-12-16/x\"")]
    public async Task What_a_line_says_of_itself_is_what_it_should_be_or_the_page_is_refused(string said) =>
        await Refused(() => _notes.CreateAsync(null, $"<ul>{Line("Bins", " data-day=\"2026-12-16\"" + said)}</ul>", null, 0, None));

    // ───────────────────────────── Moving only one ─────────────────────────────

    private const string Monthly = "FREQ=MONTHLY;BYMONTHDAY=23";

    private Task<Todo> Move(Todo todo, DateOnly day) =>
        _notes.ChangeAsync(todo.Id, new TodoChange(null, true, day, null, null) { Today = Today }, None);

    [Theory]
    // Done early, on the day it was moved to, on its own and long after: what follows is when it would have been.
    [InlineData(21, "2026-12-18", "2027-01-23")]
    [InlineData(21, "2026-12-21", "2027-01-23")]
    [InlineData(21, "2026-12-23", "2027-01-23")]
    [InlineData(21, "2027-01-25", "2027-02-23")]
    [InlineData(28, "2026-12-18", "2027-01-23")]
    [InlineData(28, "2026-12-28", "2027-01-23")]
    public async Task One_moved_by_itself_leaves_the_rest_when_they_were(int to, string ticked, string next)
    {
        var rent = await Move(await Add("Rent", 23, time: "09:00", repeat: Monthly), Day(to));
        Assert.Equal((Day(to), Monthly, Day(23), new DateOnly(2027, 1, 23)), (rent.Day!.Value, rent.Repeat, rent.Turn!.Value, rent.Next!.Value));
        Assert.Contains($"data-day=\"2026-12-{to}\" data-time=\"09:00\" data-repeat=\"{Monthly}\" data-turn=\"2026-12-23\">", Text(rent.Path));
        // As it's read again, from the page alone.
        Assert.Equal(Day(23), (await One("Rent")).Turn);

        var done = await Tick(rent, DateOnly.Parse(ticked));
        Assert.Equal((Day(to), null, null), (done.Day!.Value, done.Repeat, done.Turn));
        var after = await One("Rent");
        Assert.Equal((DateOnly.Parse(next), "09:00", Monthly, null), (after.Day!.Value, after.Time, after.Repeat, after.Turn));
        Assert.DoesNotContain("data-turn", Text(rent.Path));
    }

    [Fact]
    public async Task One_dragged_to_another_day_is_moved_by_itself()
    {
        await Add("Rent", 23, repeat: Monthly);
        await Put("Rent", 21);
        Assert.Equal((Day(21), Day(23)), ((await One("Rent")).Day!.Value, (await One("Rent")).Turn!.Value));
        // Moved again it's for the same turn, and back where it was it's only itself.
        await Put("Rent", 22);
        Assert.Equal(Day(23), (await One("Rent")).Turn);
        await Put("Rent", 23);
        Assert.Null((await One("Rent")).Turn);
        await Put("Rent", 21);
        await Tick(await One("Rent"));
        Assert.Equal(new DateOnly(2027, 1, 23), (await One("Rent")).Day);
    }

    [Fact]
    public async Task Dragging_one_to_the_day_of_its_next_turn_does_not_skip_that_turn()
    {
        await Add("Bins", 18, repeat: "FREQ=DAILY");
        await Put("Bins", 19);
        var bins = await One("Bins");
        Assert.Equal((Day(19), Day(18)), (bins.Day!.Value, bins.Turn!.Value));
        await Tick(bins, Day(18));
        Assert.Equal(Day(19), (await One("Bins")).Day);
    }

    [Fact]
    public async Task One_moved_and_then_skipped_is_for_its_next_turn()
    {
        var rent = await Move(await Add("Rent", 23, repeat: Monthly), Day(21));
        rent = await Move(rent, rent.Next!.Value);
        Assert.Equal((new DateOnly(2027, 1, 23), null, new DateOnly(2027, 2, 23)), (rent.Day!.Value, rent.Turn, rent.Next!.Value));
    }

    [Fact]
    public async Task All_of_them_move_when_thats_what_is_said()
    {
        Task<Todo> All(Todo todo, int to, string? repeat = null) => _notes.ChangeAsync(todo.Id,
            new TodoChange(null, true, Day(to), null, null) { ChangesRepeat = repeat is not null, Repeat = repeat, ChangesTurn = true, Today = Today }, None);
        // Nothing about every three days says which, so only this can.
        var plants = await All(await Add("Plants", 18, repeat: "FREQ=DAILY;INTERVAL=3"), 19);
        Assert.Equal((null, Day(22)), (plants.Turn, plants.Next));
        var bins = await Move(await Add("Bins", 18, repeat: "FREQ=DAILY;INTERVAL=3"), Day(19));
        Assert.Equal((Day(18), Day(21)), (bins.Turn, bins.Next));
        bins = await All(bins, 19);
        Assert.Equal((null, Day(22)), (bins.Turn, bins.Next));

        var rent = await All(await Add("Rent", 23, repeat: Monthly), 21, "FREQ=MONTHLY;BYMONTHDAY=21");
        Assert.Equal((null, new DateOnly(2027, 1, 21)), (rent.Turn, rent.Next!.Value));
    }

    [Fact]
    public async Task Its_turn_stays_while_its_on_the_same_days_and_goes_with_them()
    {
        Task<Todo> Repeats(Todo todo, string? repeat) =>
            _notes.ChangeAsync(todo.Id, new TodoChange(null, false, null, null, null) { ChangesRepeat = true, Repeat = repeat, Today = Today }, None);
        var rent = await Move(await Add("Rent", 23, repeat: Monthly), Day(21));
        rent = await Repeats(rent, "FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=23;UNTIL=20271231");
        Assert.Equal((Day(23), new DateOnly(2027, 2, 23)), (rent.Turn!.Value, rent.Next!.Value));
        rent = await Repeats(rent, "FREQ=MONTHLY;BYMONTHDAY=21");
        Assert.Equal((null, new DateOnly(2027, 1, 21)), (rent.Turn, rent.Next!.Value));

        // Nor is there one for what doesn't come back, or has no day. It goes along to another list.
        rent = await Move(rent, Day(20));
        Assert.Equal(Day(21), rent.Turn);
        var work = (await _notes.CreateListAsync("Work", None)).Path;
        rent = await _notes.ChangeAsync(rent.Id, new TodoChange(null, false, null, null, work), None);
        Assert.Equal((work, Day(20), Day(21)), (rent.Path, rent.Day!.Value, rent.Turn!.Value));
        Assert.Null((await Repeats(rent, null)).Turn);
        Assert.DoesNotContain("data-turn", Text(work));
    }

    [Fact]
    public async Task One_moved_and_ticked_in_an_editor_comes_back_when_it_would_have()
    {
        const string moved = $" data-day=\"2026-12-21\" data-repeat=\"{Monthly}\" data-turn=\"2026-12-23\"";
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{Line("Rent", moved)}</ul>", "laptop", 1, None);
        Assert.Equal((Day(21), Day(23)), ((await One("Rent")).Day!.Value, (await One("Rent")).Turn!.Value));
        Assert.True((await _library.SavePageAsync(made.Path, $"<h1>House</h1><ul>{Line("Rent", moved, done: true)}</ul>", made.Tag, "laptop", 2, None, today: Today)).Merged);
        Assert.Equal((new DateOnly(2027, 1, 23), null), ((await One("Rent")).Day!.Value, (await One("Rent")).Turn));
        await Refused(() => _notes.CreateAsync(null, $"<ul>{Line("Bins", moved.Replace("12-23", "12-32"))}</ul>", null, 0, None));
    }

    [Fact]
    public async Task One_moved_on_a_phone_is_moved_in_what_an_open_editor_saves()
    {
        var rent = Line("Rent", $" data-day=\"2026-12-23\" data-repeat=\"{Monthly}\"");
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{rent}</ul>", "laptop", 1, None);
        await Move(await One("Rent"), Day(21));
        Assert.True((await _library.SavePageAsync(made.Path, $"<h1>House</h1><ul>{rent}</ul><p>Half a sen</p>", made.Tag, "laptop", 2, None, today: Today)).Merged);
        Assert.Equal((Day(21), Day(23)), ((await One("Rent")).Day!.Value, (await One("Rent")).Turn!.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_editor_that_doesnt_know_of_turns_loses_none(bool ticked)
    {
        const string known = $" data-day=\"2026-12-21\" data-repeat=\"{Monthly}\"";
        var made = await _notes.CreateAsync(null, $"<h1>House</h1><ul>{Line("Rent", $"{known} data-turn=\"2026-12-23\"")}{Line("Bins", $"{known} data-turn=\"2026-12-23\"")}</ul>", null, 0, None);
        var content = $"<h1>House</h1><ul>{Line("First")}{Line("Rent", known, ticked)}{Line("Bins", known.Replace("12-21", "12-22"))}</ul>";
        // Only a tick makes it other than what was sent, as far as that editor has to know.
        var saved = await _library.SavePageAsync(made.Path, content, made.Tag, "phone", 1, None, today: Today, supportsTaskTurns: false);
        Assert.Equal(ticked, saved.Merged);
        Assert.Equal(ticked ? (new DateOnly(2027, 1, 23), null) : (Day(21), Day(23)), ((await One("Rent")).Day!.Value, (await One("Rent")).Turn));
        // Given another day there, it's as that editor has it.
        Assert.Null((await One("Bins")).Turn);

        // One that knows of them takes one away by leaving it out.
        await _library.SavePageAsync(made.Path, content, saved.Tag, "web", 1, None, today: Today);
        Assert.DoesNotContain("data-turn", Text(made.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_older_editor_can_reword_a_moved_line_or_delete_an_earlier_occurrence(bool reword)
    {
        const string known = $" data-day=\"2026-12-21\" data-repeat=\"{Monthly}\"";
        var previous = Line("Rent", " data-day=\"2026-11-23\"", done: true);
        var made = await _notes.CreateAsync(null,
            $"<h1>House</h1><ul>{(reword ? "" : previous)}{Line("Rent", $"{known} data-turn=\"2026-12-23\"")}{Line("Bins")}</ul>", null, 0, None);
        var words = reword ? "Pay rent" : "Rent";
        var content = $"<h1>House</h1><ul>{Line(words, known, done: true)}{Line("Bins")}</ul>";
        await _library.SavePageAsync(made.Path, content, made.Tag, "phone", 1, None, today: Today, supportsTaskTurns: false);
        Assert.Equal(new DateOnly(2027, 1, 23), (await One(words)).Day);
    }

    [Fact]
    public async Task An_older_editor_keeps_the_turn_of_a_line_moved_again_while_it_was_open()
    {
        const string known = $" data-day=\"2026-12-21\" data-repeat=\"{Monthly}\"";
        var made = await _notes.CreateAsync(null,
            $"<h1>House</h1><ul>{Line("Rent", $"{known} data-turn=\"2026-12-23\"")}</ul>", "phone", 1, None);
        await Move(await One("Rent"), Day(22));
        await _library.SavePageAsync(made.Path, $"<h1>House</h1><ul>{Line("Rent", known, done: true)}</ul>",
            made.Tag, "phone", 2, None, today: Today, supportsTaskTurns: false);
        Assert.Equal(new DateOnly(2027, 1, 23), (await One("Rent")).Day);
        Assert.Equal(Day(22), Assert.Single(TaskLines.Read(Text(made.Path)), line => line.Done).Day);
    }

    [Fact]
    public async Task An_older_editor_is_not_given_the_turn_of_an_indistinguishable_deleted_line()
    {
        const string known = $" data-day=\"2026-12-21\" data-repeat=\"{Monthly}\"";
        var made = await _notes.CreateAsync(null,
            $"<h1>House</h1><ul>{Line("Rent", $"{known} data-turn=\"2026-12-23\"")}{Line("Rent", known)}</ul>", null, 0, None);
        await _library.SavePageAsync(made.Path, $"<h1>House</h1><ul>{Line("Rent", known)}</ul>",
            made.Tag, "phone", 1, None, today: Today, supportsTaskTurns: false);
        Assert.Null((await One("Rent")).Turn);
    }

    // ───────────────────────────── In order ─────────────────────────────

    [Fact]
    public async Task A_day_is_in_the_order_somebody_puts_it_whichever_pages_its_in()
    {
        var house = (await _notes.CreateListAsync("House", None)).Path;
        await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Passport", " data-day=\"2026-12-14\"")}</ul>", null, 0, None);
        await Add("Parcel", 16, house);
        await Add("Plumber", 16, house, "10:00");
        await Add("Cleaning", 16);
        await Add("Flights", 17);
        // What's overdue, then the rest as they were added, with nothing that has a time after something later.
        Assert.Equal(["14 Passport", "16 Parcel", "16 Plumber", "16 Cleaning", "17 Flights"], await Shown());

        await Put("Cleaning", 16, after: "Passport");
        Assert.Equal(["14 Passport", "16 Cleaning", "16 Parcel", "16 Plumber", "17 Flights"], await Shown());
        await Put("Passport", 16, after: "Plumber");
        Assert.Equal(["16 Cleaning", "16 Parcel", "16 Plumber", "14 Passport", "17 Flights"], await Shown());
        // With everything in order already, only the one that moves is written.
        var before = Text(house);
        await Put("Passport", 16, before: "Cleaning");
        Assert.Equal(before, Text(house));
        Assert.Equal(["14 Passport", "16 Cleaning", "16 Parcel", "16 Plumber", "17 Flights"], await Shown());

        // New ones go at the end, or where their time puts them, and stay out of everybody else's way.
        await Add("Bins", 16, house, "19:00");
        await Add("Quote", 16, time: "15:00");
        await Add("Early", 16, time: "08:00");
        Assert.Equal(["14 Passport", "16 Cleaning", "16 Parcel", "16 Early", "16 Plumber", "16 Quote", "16 Bins", "17 Flights"], await Shown());

        // To another day, where it's put among that one's.
        await Put("Parcel", 17, before: "Flights");
        Assert.Equal(["17 Parcel", "17 Flights"], (await Shown())[^2..]);
        // Given a day the other way, it's new there.
        await _notes.ChangeAsync((await One("Cleaning")).Id, new TodoChange(null, true, Day(17), null, null), None);
        Assert.Equal(["17 Parcel", "17 Flights", "17 Cleaning"], (await Shown())[^3..]);
    }

    [Fact]
    public async Task What_is_left_over_is_first_the_day_after_in_the_order_it_had()
    {
        foreach (var name in new[] { "One", "Two", "Three" }) await Add(name, 16);
        await Add("Tomorrow", 17);
        await Put("Three", 16, before: "One");
        await Put("Tomorrow", 17);
        Assert.Equal(["16 Three", "16 One", "16 Two", "17 Tomorrow"], await Shown());
        Assert.Equal(["16 Three", "16 One", "16 Two", "17 Tomorrow"], await Shown(Day(17)));
    }

    [Fact]
    public async Task There_is_always_room_between_two()
    {
        await Add("A", 16);
        await Add("B", 16);
        await Add("C", 16);
        for (var time = 0; time < 30; time++)
        {
            // Always between the first two, which halves the room there every time.
            var last = (await Shown())[2][3..];
            await Put(last, 16, after: (await Shown())[0][3..]);
            Assert.Equal(last, (await Shown())[1][3..]);
        }
        Assert.Equal(3, (await Shown()).Length);
    }

    [Fact]
    public async Task In_a_list_a_to_do_moves_on_its_page_with_what_is_under_it()
    {
        Write("To-dos/House.html", PageDocument.Write("<p>About the house</p><ul><li class=\"task\"><input type=\"checkbox\" disabled> <p>Latch</p></li>"
            + "<li class=\"task\"><input type=\"checkbox\" disabled> <p>Shed</p><ul><li class=\"task\"><input type=\"checkbox\" disabled> <p>Hinges</p></li></ul></li>"
            + "<li class=\"task\"><input type=\"checkbox\" disabled> <p>Door</p></li></ul>", "", "House.html", DateTimeOffset.UtcNow));
        await Put("Shed", after: "Door");
        Assert.Equal(["Latch", "Door", "Shed", "Hinges"], await Shown());
        await Put("Door", before: "Latch");
        Assert.Equal(["Door", "Latch", "Shed", "Hinges"], await Shown());
        // The only one in its list, which goes with it.
        await Put("Hinges", after: "Latch");
        Assert.Equal(["Door", "Latch", "Hinges", "Shed"], await Shown());
        Assert.DoesNotContain("<ul></ul>", Text("To-dos/House.html"));
        // Under itself is nowhere.
        await Put("Hinges", after: "Shed");
        Assert.Contains("<p>About the house</p>", Text("To-dos/House.html"));

        var garden = (await _notes.CreateListAsync("Garden", None)).Path;
        await Add("Garlic", null, garden);
        await Add("Frame", null, garden);
        await Put("Latch", list: garden, before: "Frame");
        Assert.Equal(["Garlic", "Latch", "Frame", "Door", "Shed", "Hinges"], await Shown());
        // One with a day is in its list too, and keeps it wherever it goes there.
        await Add("Beans", 16, "To-dos/House.html", "19:00");
        await Put("Beans", list: garden, after: "Garlic");
        var there = (await Page()).Todos.Where(todo => todo.Path == garden).OrderBy(todo => todo.Line);
        Assert.Equal([("Garlic", null), ("Beans", Day(16)), ("Latch", null), ("Frame", (DateOnly?)null)], there.Select(todo => (todo.Text, todo.Day)));
        await Put("Beans", list: garden, after: "Frame");
        Assert.Equal(("19:00", 3), ((await One("Beans")).Time, (await One("Beans")).Line));
    }

    /// <summary>Several can say the same, for the same day, and only their times and where they are tell them apart.</summary>
    [Fact]
    public async Task One_of_several_that_say_the_same_is_the_one_thats_moved_and_moved_beside()
    {
        var list = (await _notes.CreateListAsync("Pills", None)).Path;
        async Task<Todo> At(string time) => Assert.Single((await Page()).Todos, todo => todo.Time == time);
        async Task<string[]> Order() => (await Page()).Todos.Where(todo => todo.Path == list).OrderBy(todo => todo.Line).Select(todo => todo.Time ?? todo.Text).ToArray();
        foreach (var time in new[] { "09:00", "13:00", "17:00" }) await Add("Take one", 18, list, time);
        await Add("Refill", list: list);

        // Moved, it's the one that was asked for, by the id it has then.
        var moved = await _notes.PlaceAsync((await At("17:00")).Id, new TodoPlace(null, list, null, (await At("13:00")).Id, Today), None);
        Assert.Equal(["09:00", "17:00", "13:00", "Refill"], await Order());
        Assert.Equal(("17:00", (await At("17:00")).Id), (moved.Time, moved.Id));
        // And going down past the rest of them.
        moved = await _notes.PlaceAsync((await At("09:00")).Id, new TodoPlace(null, list, (await One("Refill")).Id, null, Today), None);
        Assert.Equal(("09:00", (await At("09:00")).Id), (moved.Time, moved.Id));
        // Put beside one of them, it's beside that one.
        await _notes.PlaceAsync((await One("Refill")).Id, new TodoPlace(null, list, (await At("13:00")).Id, null, Today), None);
        Assert.Equal(["17:00", "13:00", "Refill", "09:00"], await Order());

        // From another list, where it's one more that says the same.
        var other = (await _notes.CreateListAsync("Cat", None)).Path;
        await Add("Take one", 18, other, "08:00");
        moved = await _notes.PlaceAsync((await At("08:00")).Id, new TodoPlace(null, list, (await At("13:00")).Id, null, Today), None);
        Assert.Equal(["17:00", "13:00", "08:00", "Refill", "09:00"], await Order());
        Assert.Equal(("08:00", (await At("08:00")).Id), (moved.Time, moved.Id));
        await Tick(moved);
        Assert.Equal("08:00", Assert.Single((await Page()).Todos, todo => todo.Done).Time);
    }

    [Fact]
    public async Task Being_moved_while_the_list_is_open_elsewhere_is_kept_and_so_is_the_typing()
    {
        var house = await _notes.CreateListAsync("House", None);
        await Add("Latch", null, house.Path);
        await Add("Door", null, house.Path);
        var tag = (await _library.ReadPageAsync(house.Path, None)).Tag;
        await Put("Door", before: "Latch");
        var saved = await _library.SavePageAsync(house.Path, $"<ul>{Line("Latch")}{Line("Door")}{Line("Win")}</ul>", tag, "laptop", 1, None);
        Assert.True(saved.Merged);
        Assert.Equal(["Door", "Latch", "Win"], await Shown());
    }

    [Fact]
    public async Task Beside_one_that_has_gone_or_in_a_note_is_refused()
    {
        await Add("Parcel", 16);
        var gone = await Add("Gone", 16);
        await _notes.RemoveAsync(gone.Id, None);
        Assert.Equal("not_found", (await Refused(async () => await _notes.PlaceAsync((await One("Parcel")).Id, new TodoPlace(Today, null, gone.Id, null, Today), None))).Code);
        await _notes.CreateAsync(null, $"<h1>Trip</h1><ul>{Line("Passport", " data-day=\"2026-12-14\"")}</ul>", null, 0, None);
        var list = (await One("Parcel")).Path;
        Assert.Equal("conflict", (await Refused(async () => await _notes.PlaceAsync((await One("Passport")).Id, new TodoPlace(null, list, null, null, Today), None))).Code);
    }

    // ───────────────────────────── Favorites ─────────────────────────────

    [Fact]
    public async Task A_favorite_is_said_in_the_note_and_is_no_change_to_it()
    {
        var trip = await _notes.CreateAsync(null, "<h1>Lisbon</h1><p>March</p>", "laptop", 1, None);
        Write("Notion/Home/Trip.html", $"<html><head><meta http-equiv=\"Content-Security-Policy\" content=\"{PageSource.Policy}\"><title>Trip</title></head><body><article><h1>Trip</h1><p>Pack</p></article></body></html>");
        var old = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Local("Notion/Home/Trip.html"), old);
        Write("Evernote/Recipes/Soup.html", EvernotePage.Render(new EnexNote("Soup", null, null, [], null, null, "<en-note><div>Leeks</div></en-note>", [], []), "Recipes", "Recipes.enex", []));
        Write("Notes/Saved.html", "<html><head><title>A recipe</title></head><body><p>Soup</p></body></html>");
        var before = Text(trip.Path);
        async Task<string[]> Favorites() => (await _notes.NotesAsync(null, null, null, null, None, favorites: true)).Notes.Select(note => note.Path).Order().ToArray();

        foreach (var path in new[] { trip.Path, "Notion/Home/Trip.html", "Evernote/Recipes/Soup.html" }) await _notes.FavoriteAsync(path, true, None);
        Assert.Equal(["Evernote/Recipes/Soup.html", trip.Path, "Notion/Home/Trip.html"], await Favorites());
        var notes = (await _notes.NotesAsync(null, null, null, null, None)).Notes;
        // Listed where it was: it goes by its file's date, which is what it was.
        Assert.Equal(new DateTimeOffset(old), Assert.Single(notes, note => note.Path.StartsWith("Notion")).Changed);
        Assert.Equal(("notion", "evernote"), (notes.Single(note => note.Title == "Trip").Kind, notes.Single(note => note.Title == "Soup").Kind));
        // One from elsewhere isn't Uncloud's to write in.
        Assert.Equal("forbidden", (await Refused(() => _notes.FavoriteAsync("Notes/Saved.html", true, None))).Code);

        // The editor it's open in goes on from the version it has, and the note is still a favorite.
        var saved = await _library.SavePageAsync(trip.Path, "<h1>Lisbon</h1><p>March, or April</p>", trip.Tag, "laptop", 2, None);
        Assert.False(saved.Merged);
        Assert.Contains(trip.Path, await Favorites());
        // Kept as a copy beside it, the copy isn't one; moved, it still is.
        await _library.SavePageCopyAsync(trip.Path, "<h1>Lisbon</h1>", None);
        await _notes.CreateNotebookAsync("Travel", None);
        var moved = await _notes.MoveAsync(trip.Path, "Notes/Travel", [], None);
        Assert.Equal(["Evernote/Recipes/Soup.html", moved.Path, "Notion/Home/Trip.html"], await Favorites());
        // An Evernote note is still one once it's been saved as Uncloud's own.
        var soup = await _library.ReadPageAsync("Evernote/Recipes/Soup.html", None);
        await _library.SavePageAsync("Evernote/Recipes/Soup.html", "<h1>Soup</h1>", soup.Tag, None);
        Assert.Contains("Evernote/Recipes/Soup.html", await Favorites());

        foreach (var path in await Favorites()) await _notes.FavoriteAsync(path, false, None);
        Assert.Empty(await Favorites());
        Assert.DoesNotContain("favorite", Text(moved.Path));
        Assert.DoesNotContain("favorite", before);
    }

    // ───────────────────────────── Lists ─────────────────────────────

    [Fact]
    public async Task To_dos_in_no_list_are_first_and_nobody_else_can_have_that_name()
    {
        await _notes.CreateListAsync("Garden", None);
        Assert.DoesNotContain((await Page()).Lists, list => list.NoList);
        await Add("Find the key");
        Assert.Equal([("To-dos", true), ("Garden", false)], (await Page()).Lists.Select(list => (list.Name, list.NoList)));
        // Out of a list is into none, which is made for it when there isn't one yet.
        await _notes.DeleteListAsync("To-dos/To-dos.html", [], _ => { }, None);
        var garlic = await Add("Garlic", null, "To-dos/Garden.html");
        garlic = await _notes.ChangeAsync(garlic.Id, new TodoChange(null, false, null, null, ""), None);
        Assert.Equal("To-dos/To-dos.html", garlic.Path);
        Assert.Equal("conflict", (await Refused(() => _notes.CreateListAsync(" to-dos", None))).Code);
        Assert.Equal("conflict", (await Refused(() => _notes.RenameListAsync("To-dos/Garden.html", "To-Dos", [], None))).Code);
        Assert.Equal("conflict", (await Refused(() => _notes.ArchiveListAsync("To-dos/To-dos.html", true, None))).Code);
    }

    [Fact]
    public async Task Lists_are_by_name_until_somebody_puts_them_in_order_and_a_new_one_is_last()
    {
        foreach (var name in new[] { "Car", "Films", "House", "Books" }) await _notes.CreateListAsync(name, None);
        await Add("Find the key");
        async Task<string[]> Names() => (await Page()).Lists.Select(list => list.Name).ToArray();
        Assert.Equal(["To-dos", "Books", "Car", "Films", "House"], await Names());
        await _notes.PlaceListAsync("To-dos/House.html", null, None);
        await _notes.PlaceListAsync("To-dos/Books.html", "To-dos/Car.html", None);
        Assert.Equal(["To-dos", "House", "Car", "Books", "Films"], await Names());
        await _notes.CreateListAsync("Art", None);
        Assert.Equal(["To-dos", "House", "Car", "Books", "Films", "Art"], await Names());
        // Where it is goes with it under another name.
        await _notes.RenameListAsync("To-dos/House.html", "Zoo", [], None);
        Assert.Equal(["To-dos", "Zoo", "Car", "Books", "Films", "Art"], await Names());
        Assert.Equal("not_found", (await Refused(() => _notes.PlaceListAsync("To-dos/Art.html", "To-dos/Gone.html", None))).Code);
    }

    /// <summary>A list's place is as long to say as the one it had, and it keeps its date, so nothing about the file says it's changed.</summary>
    [Fact]
    public async Task Lists_put_in_order_again_stay_where_they_are_put()
    {
        var lists = new List<string>();
        foreach (var name in new[] { "A", "B", "C" }) lists.Add((await _notes.CreateListAsync(name, None)).Path);
        async Task<string> Order() => string.Concat((await Page()).Lists.Select(list => list.Name));
        await _notes.PlaceListAsync(lists[2], null, None);
        // As they'd be a while after.
        foreach (var path in lists) File.SetLastWriteTimeUtc(Local(path), DateTime.UtcNow.AddHours(-1));
        Assert.Equal("CAB", await Order());
        await _notes.PlaceListAsync(lists[0], null, None);
        Assert.Equal("ACB", await Order());
        await _notes.PlaceListAsync(lists[1], lists[0], None);
        Assert.Equal("ABC", await Order());
    }

    [Fact]
    public async Task An_archived_list_is_out_of_sight_with_everything_in_it_until_it_is_put_back()
    {
        var party = (await _notes.CreateListAsync("Party", None)).Path;
        await Add("Candles", null, party);
        await Add("Cake", 16, party);
        var balloons = await Add("Balloons", null, party);
        await Tick(balloons);
        await Add("Find the key");
        var before = Text(party);

        await _notes.ArchiveListAsync(party, true, None);
        Assert.Equal(["Find the key"], await Shown());
        var page = await Page();
        Assert.Equal(["To-dos"], page.Lists.Select(list => list.Name));
        Assert.Equal([("Party", 2)], page.Archived.Select(list => (list.Name, list.Open)));
        Assert.Empty((await _notes.DoneAsync(null, null, None)).Todos);
        Assert.Equal(["Candles", "Cake"], (await _notes.ListTodosAsync(party, None)).Select(todo => todo.Text));
        // Nothing can go where nobody would see it.
        Assert.Equal("conflict", (await Refused(() => Add("Music", null, party))).Code);
        Assert.Equal("conflict", (await Refused(async () => await _notes.ChangeAsync((await One("Find the key")).Id, new TodoChange(null, false, null, null, party), None))).Code);

        await _notes.ArchiveListAsync(party, false, None);
        Assert.Equal(before, Text(party));
        Assert.Equal(["16 Cake", "Candles", "Find the key"], (await Shown()).Order().ToArray());
        Assert.Single((await _notes.DoneAsync(null, null, None)).Todos);
    }

    [Fact]
    public async Task What_is_done_can_be_asked_for_by_list_or_by_having_had_a_day()
    {
        var house = (await _notes.CreateListAsync("House", None)).Path;
        foreach (var todo in new[] { await Add("Latch", null, house), await Add("Bins", 16, house), await Add("Key"), await Add("Parcel", 16) }) await Tick(todo);
        await Add("Door", null, house);
        async Task<string[]> Done(string? list = null, bool dated = false) =>
            (await _notes.DoneAsync(null, null, None, list, dated)).Todos.Select(todo => todo.Text).Order().ToArray();
        Assert.Equal(["Bins", "Key", "Latch", "Parcel"], await Done());
        Assert.Equal(["Bins", "Latch"], await Done(house));
        Assert.Equal(["Bins", "Parcel"], await Done(dated: true));
        Assert.Empty(await Done("Notes/House.html"));
    }

    // ───────────────────────────── What was there before ─────────────────────────────

    [Fact]
    public async Task An_index_from_before_there_were_these_is_brought_up_to_date()
    {
        await Add("Bins", 16, time: "19:00", repeat: Wednesdays);
        var path = (await One("Bins")).Path;
        await _notes.FavoriteAsync((await _notes.CreateAsync(null, "<p>Boiler</p>", null, 0, None)).Path, true, None);
        using (var connection = MetadataIndex.Open(_root))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                ALTER TABLE note_pages DROP COLUMN favorite; ALTER TABLE note_pages DROP COLUMN archived; ALTER TABLE note_pages DROP COLUMN place;
                ALTER TABLE note_todos DROP COLUMN time; ALTER TABLE note_todos DROP COLUMN repeat; ALTER TABLE note_todos DROP COLUMN placed;
                UPDATE note_pages SET read_by = 1;
                """;
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        using var notes = new NotesService(_library) { ReadFor = TimeSpan.FromSeconds(30) };
        var bins = Assert.Single((await notes.TodosAsync(null, None, Today)).Todos);
        Assert.Equal((path, "19:00", Wednesdays, Day(23)), (bins.Path, bins.Time, bins.Repeat, bins.Next));
        Assert.Single((await notes.NotesAsync(null, null, null, null, None, favorites: true)).Notes);
    }
}
