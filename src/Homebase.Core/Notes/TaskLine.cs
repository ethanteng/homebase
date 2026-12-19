using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Pages;

namespace Homebase.Core.Notes;

/// <summary>A checklist line of a page, and where its parts are in the page's markup.</summary>
/// <param name="Number">Which checklist line of the page it is, from 0.</param>
/// <param name="Words">What it says, on one line and without its formatting.</param>
/// <param name="Nth">Which of the page's lines saying exactly that it is, from 0, and <paramref name="Same"/> how many do.</param>
/// <param name="Marks">Its day and all that goes with it, and whether it's done.</param>
internal sealed record TaskLine(int Number, string Words, int Nth, int Same, LineMarks Marks, int Depth, TaskLine.Places At)
{
    public bool Done => Marks.Done;
    public DateTimeOffset? DoneAt => Marks.DoneAt;
    public DateOnly? Day => Marks.Day;

    /// <param name="Item">The line's own tag, and <paramref name="Box"/> the one of the box ahead of its words.</param>
    /// <param name="Words">What's between the tags around its words.</param>
    /// <param name="InParagraph">Whether its words are in a paragraph of their own, as the editor has them.</param>
    /// <param name="Whole">The line from its first character to its last, with any lines under it.</param>
    /// <param name="End">Where its own end tag starts.</param>
    /// <param name="Lists">Each list directly under it, with its tags, and <paramref name="Under"/> what's inside them.</param>
    internal sealed record Places(
        Range Item, Range Box, Range Words, bool InParagraph, Range Whole, int End, IReadOnlyList<Range> Lists, IReadOnlyList<Range> Under);

    /// <param name="all">Every line of its page.</param>
    public LineKey Key(IReadOnlyList<TaskLine> all) => new(Words, Nth, Same, Day, Number, TaskLines.Others(all, Number),
        all.Count(line => line.Words == Words && line.Day == Day), Marks.Repeat, Marks.Turn);
}

/// <summary>
/// Where somebody put a to-do among the rest for a day. It's for that day only: one left over is first the day after, and
/// one given another day is put among that day's as a new one is.
/// </summary>
/// <param name="On">The day it was put in order on, and <paramref name="At"/> where, from the least.</param>
internal readonly record struct LineOrder(DateOnly On, long At);

/// <summary>What a checklist line's own tags say of it.</summary>
/// <param name="Time">When on its day, as 15:00, and <paramref name="Repeat"/> how it comes back, as a <see cref="RepeatRule"/> is written.</param>
/// <param name="Turn">
/// The day its repeat has it on, for one that's been moved to another by itself; null when that's the day it's for. What
/// comes after it is counted from this, so the rest are when they would have been.
/// </param>
internal sealed record LineMarks(
    bool Done = false, DateTimeOffset? DoneAt = null, DateOnly? Day = null, string? Time = null, string? Repeat = null, LineOrder? Order = null,
    DateOnly? Turn = null)
{
    /// <summary>The day it comes back on, done now; null when it doesn't.</summary>
    /// <param name="today">The day it is where the person is, or null when nobody said.</param>
    public DateOnly? Next(DateOnly? today) => (Turn ?? Day) is { } day ? RepeatRule.Of(Repeat)?.Next(day, today) : null;

    /// <summary>
    /// As it is once its day, its time, its repeat and whose turn it is have been changed. Given another day and nothing
    /// else, it's only this one that's moved, and it's still for the turn it was.
    /// </summary>
    public LineMarks With(LineChange change)
    {
        var now = this;
        // Where it was among one day's says nothing of where it is among another's.
        if (change.ChangesDay && change.Day != Day) now = now with { Day = change.Day, Order = null };
        if (change.ChangesTime) now = now with { Time = change.Time };
        if (change.ChangesRepeat) now = now with { Repeat = change.Repeat };
        return (now with { Turn = change.ChangesTurn ? change.Turn : now.Day == Day && now.Repeat == Repeat ? Turn : now.Kept(this) }).Meant();
    }

    /// <summary>The turn this is still for, having been something else; null when it's for its day's own.</summary>
    private DateOnly? Kept(LineMarks was)
    {
        if (Day is not { } day || (was.Turn ?? was.Day) is not { } turn || RepeatRule.Of(Repeat) is not { } rule) return null;
        if (RepeatRule.Of(was.Repeat) is not { } before || !rule.SameDays(before)) return null;
        // On a later day of its repeat it's that one's turn, as when one is skipped.
        return day > turn && rule.Next(turn, day.AddDays(-1)) == day ? null : turn;
    }

    /// <summary>
    /// Only what means something: a time, a repeat and an order go with a day, when it was done with being done, and a
    /// turn with a repeat, where it isn't the day's own.
    /// </summary>
    public LineMarks Meant() => this with
    {
        DoneAt = Done ? DoneAt : null,
        Time = Day is null ? null : Time,
        Repeat = Day is null ? null : Repeat,
        Order = Day is null ? null : Order,
        Turn = Day is null || Repeat is null || Turn == Day ? null : Turn
    };
}

/// <summary>
/// Which line of a page something was done to: the one saying exactly this, or, when somebody is rewording it
/// at that moment, the one in its place.
/// </summary>
/// <param name="Nth">
/// Which of <paramref name="Same"/> lines saying that it was, and <paramref name="Day"/> its day, which tell it from the
/// rest where there are several.
/// </param>
/// <param name="Others">
/// What every other line of the page said, in order, as a fingerprint. Only where they all still say that can the one
/// line left be this one reworded; as many lines as before could be one deleted and another typed.
/// </param>
internal sealed record LineKey(string Words, int Nth, int Same, DateOnly? Day, int Number, string Others,
    int SameDay, string? Repeat, DateOnly? Turn);

/// <summary>
/// One thing done to one line of a page from outside its editor, kept so it can be done again to what an open
/// editor sends. What isn't said stays as it is.
/// </summary>
/// <param name="Line">The line, or null for one added at the end of the page's checklist.</param>
internal sealed record LineChange(LineKey? Line)
{
    public bool? Done { get; init; }
    public DateTimeOffset? DoneAt { get; init; }
    public bool ChangesDay { get; init; }
    public DateOnly? Day { get; init; }
    public bool ChangesTime { get; init; }
    public string? Time { get; init; }
    public bool ChangesRepeat { get; init; }
    public string? Repeat { get; init; }
    /// <summary>Whether it's said whose turn it is. If it isn't, that goes by what else is changed (<see cref="LineMarks.With"/>).</summary>
    public bool ChangesTurn { get; init; }
    public DateOnly? Turn { get; init; }
    /// <summary>Where it goes among the rest for its day.</summary>
    public LineOrder? Order { get; init; }
    /// <summary>The day it comes back on, for one that repeats being ticked; null when it doesn't come back.</summary>
    public DateOnly? Next { get; init; }
    public string? Words { get; init; }
    /// <summary>All a line holds, as markup, for one brought from another page Uncloud wrote.</summary>
    public string? Holding { get; init; }
    public bool Removes { get; init; }
    /// <summary>The line of the page it's put beside, lines under it and all: under it, or ahead of it unless <see cref="Below"/>.</summary>
    public LineKey? Beside { get; init; }
    public bool Below { get; init; }
}

/// <summary>
/// The checklist lines of a page as Uncloud writes them: read, and changed one at a time where they are, so the
/// rest of the page stays as it is to the byte.
/// </summary>
internal static partial class TaskLines
{
    private const string MomentFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string DayFormat = "yyyy-MM-dd";

    /// <summary>A line's start: its tag, with its day and what else there is to say of it, and the box ahead of its words.</summary>
    public static string Opening(LineMarks marks) => Tag(marks) + Box(marks.Done) + " ";

    private static string Tag(LineMarks said)
    {
        var marks = said.Meant();
        var tag = new StringBuilder("<li class=\"task\"");
        // None of these can hold a quote: each is checked as it's read.
        void Say(string name, string? value)
        {
            if (value is not null) tag.Append(" data-").Append(name).Append("=\"").Append(value).Append('"');
        }
        Say("day", marks.Day is { } day ? Text(day) : null);
        Say("time", marks.Time);
        Say("repeat", marks.Repeat);
        Say("turn", marks.Turn is { } turn ? Text(turn) : null);
        Say("order", marks.Order is { } order ? Text(order) : null);
        Say("done", marks.DoneAt is { } at ? Text(at) : null);
        return tag.Append('>').ToString();
    }

    private static string Box(bool done) => $"<input type=\"checkbox\" disabled{(done ? " checked" : "")}>";

    public static string Text(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    /// <summary>A day as a page or a request says it, or null when it isn't one.</summary>
    public static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>A time of day as a page or a request says it, 15:00, or null when it isn't one.</summary>
    public static string? Time(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? text : null;

    public static string Text(LineOrder order) => string.Create(CultureInfo.InvariantCulture, $"{Text(order.On)}/{order.At}");

    /// <summary>Where a line was put among a day's, as a page says it, or null when it doesn't say.</summary>
    public static LineOrder? Order(string? text) =>
        text is { Length: > 11 } && text[10] == '/' && Day(text[..10]) is { } on
            && long.TryParse(text.AsSpan(11), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var at) && Math.Abs((double)at) <= 1L << 52
            ? new LineOrder(on, at)
            : null;

    public static string Text(DateTimeOffset moment) => moment.UtcDateTime.ToString(MomentFormat, CultureInfo.InvariantCulture);

    /// <summary>A moment in UTC, to the second or finer, as a browser writes one, or null when it isn't one.</summary>
    public static DateTimeOffset? Moment(string? text) =>
        DateTimeOffset.TryParseExact(text, [MomentFormat, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var moment)
            ? moment
            : null;

    /// <summary>What somebody typed for a to-do, as one line: spaces and breaks as single spaces, and nothing a page can't hold.</summary>
    public static string OneLine(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) kept.Append(' ');
            else if (rune.Value is not (0xFFFE or 0xFFFF or 0xFFFD)) kept.Append(rune.ToString());
        return Spaces().Replace(kept.ToString(), " ").Trim();
    }

    /// <summary>Every checklist line of a page, in the order they're in it.</summary>
    public static List<TaskLine> Read(string html)
    {
        // Null for a list item that's no checklist line, which is only counted.
        var open = new Stack<Reading?>();
        var found = new List<Reading>();
        foreach (var mark in PageMarks.Read(html))
        {
            var line = open.TryPeek(out var innermost) ? innermost : null;
            if (mark.Opens("li"))
            {
                var attributes = PageMarks.Attributes(html, mark);
                var classes = attributes.Value("class")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
                open.Push(!classes.Contains("task") ? null : new Reading
                {
                    Item = mark,
                    Depth = open.Count,
                    Expects = true,
                    Marks = new LineMarks(Done: false, Moment(attributes.Value("data-done")), Day(attributes.Value("data-day")),
                        Time(attributes.Value("data-time")), RepeatRule.Of(attributes.Value("data-repeat"))?.Text, Order(attributes.Value("data-order")),
                        Day(attributes.Value("data-turn")))
                });
                continue;
            }
            if (mark.Closes("li"))
            {
                open.TryPop(out _);
                if (line is null) continue;
                line.EndWords(mark.At);
                line.End = mark.At;
                line.Whole = line.Item.At..mark.End;
                continue;
            }
            if (line is null) continue;
            // The box comes first, or it isn't a checklist line.
            if (line.Expects)
            {
                if (mark.Kind == PageMarkKind.Text && string.IsNullOrWhiteSpace(html[mark.At..mark.End])) continue;
                line.Expects = false;
                if (!mark.Opens("input")) continue;
                var attributes = PageMarks.Attributes(html, mark);
                if (!string.Equals(attributes.Value("type"), "checkbox", StringComparison.OrdinalIgnoreCase)) continue;
                line.Box = mark.At..mark.End;
                line.Done = attributes.Value("checked") is not null;
                line.WordsAt = mark.End;
                found.Add(line);
                continue;
            }
            if (line.Box is null) continue;
            if (mark.Name is "ul" or "ol")
            {
                if (mark.Kind == PageMarkKind.Start)
                {
                    line.EndWords(mark.At);
                    if (line.Nested++ == 0) line.List = mark;
                }
                else if (line.Nested > 0 && --line.Nested == 0)
                {
                    line.Lists.Add(line.List.At..mark.End);
                    line.Under.Add(line.List.End..mark.At);
                }
                continue;
            }
            if (line.WordsEnd is not null) continue;
            if (mark.Opens("p") && !line.InParagraph && string.IsNullOrWhiteSpace(line.Words.ToString()))
            {
                // What's ahead of it is only the space after the box.
                line.InParagraph = true;
                line.Words.Clear();
                line.WordsAt = mark.End;
            }
            else if (mark.Closes("p") || mark.Opens("p")) line.EndWords(mark.At);
            else if (mark.Opens("br")) line.Words.Append(' ');
            else if (mark.Kind == PageMarkKind.Text) line.Words.Append(WebUtility.HtmlDecode(html[mark.At..mark.End]));
        }

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = new List<TaskLine>(found.Count);
        // One whose list never ends isn't one that can be changed, so it isn't a line here either.
        foreach (var line in found.Where(line => line.Whole is not null && line.WordsEnd is not null))
        {
            var words = OneLine(line.Words.ToString());
            var nth = seen.GetValueOrDefault(words);
            seen[words] = nth + 1;
            lines.Add(new TaskLine(lines.Count, words, nth, 0, (line.Marks with { Done = line.Done }).Meant(), line.Depth,
                new TaskLine.Places(line.Item.At..line.Item.End, line.Box!.Value, line.WordsAt..line.WordsEnd!.Value, line.InParagraph,
                    line.Whole!.Value, line.End, line.Lists, line.Under)));
        }
        for (var number = 0; number < lines.Count; number++) lines[number] = lines[number] with { Same = seen[lines[number].Words] };
        return lines;
    }

    /// <summary>
    /// The line this was, by what it says, or null when it isn't there, or when several say it and which of them it was
    /// can't be told: one of them has gone or another has come, and the one now in its place may be for another day.
    /// </summary>
    private static TaskLine? Find(IReadOnlyList<TaskLine> lines, LineKey key)
    {
        var saying = lines.Where(line => line.Words == key.Words).ToArray();
        if (saying.Length == 1 && key.Same == 1) return saying[0];
        var thatDay = saying.Where(line => line.Day == key.Day).ToArray();
        if (thatDay.Length == 1) return thatDay[0];
        return saying.Length == key.Same && saying.Length > 0 && saying[key.Nth].Day == key.Day ? saying[key.Nth] : null;
    }

    private static TaskLine? Reworded(IReadOnlyList<TaskLine> lines, LineKey key) =>
        key.Same == 1 && key.Number < lines.Count && Others(lines, key.Number) == key.Others ? lines[key.Number] : null;

    /// <summary>A fingerprint of what every line but one says, in order.</summary>
    public static string Others(IReadOnlyList<TaskLine> lines, int but)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Nothing a line says has a break in it, so one can't be mistaken for two.
        foreach (var line in lines)
            if (line.Number != but) hash.AppendData(Encoding.UTF8.GetBytes(line.Words + "\n"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>All a line holds, as markup, but for the lines under it.</summary>
    public static string Holding(string html, TaskLine line)
    {
        var held = new StringBuilder(line.At.InParagraph ? "<p>" : "");
        var at = line.At.Words.Start.Value;
        foreach (var list in line.At.Lists)
        {
            held.Append(html, at, list.Start.Value - at);
            at = list.End.Value;
        }
        held.Append(html, at, line.At.End - at);
        return line.At.InParagraph ? held.ToString() : $"<p>{held}</p>";
    }

    /// <summary>
    /// The page with a change made to it, or as it was when the change has nowhere to go: its line isn't there any more.
    /// </summary>
    /// <param name="loosely">
    /// Whether a line being reworded is found by its place, which is right only for what an open editor sent, and only
    /// for a tick or a day: taking out a line somebody is typing in, or writing over it, would lose what they typed.
    /// </param>
    public static string Apply(string html, LineChange change, bool loosely)
    {
        var lines = Read(html);
        if (change.Line is not { } key)
            return (change.Holding ?? (change.Words is { } added ? $"<p>{PageMarkup.Escape(added)}</p>" : null)) is { } holding
                ? Add(html, lines, Opening(new LineMarks(change.Done == true, change.DoneAt, change.Day, change.Time, change.Repeat, change.Order, change.Turn)) + holding + "</li>")
                : html;
        var line = Find(lines, key)
            ?? (loosely && !change.Removes && change.Words is null && change.Beside is null ? Reworded(lines, key) : null);
        if (line is null) return html;
        if (change.Removes) return Remove(html, line);
        if (change.Beside is { } beside) return Find(lines, beside) is { } other ? Move(html, line, other, change.Below) : html;

        var marks = line.Marks.With(change);
        if (change.Done is { } done) marks = marks with { Done = done, DoneAt = change.DoneAt };
        if (change.Order is { } order) marks = marks with { Order = order };
        // From the last of them to the first, so each is still where it was found.
        var page = html;
        if (change.Done == true && !line.Done && marks is { Repeat: not null, Day: not null })
        {
            page = Again(page, line, marks, change.Next);
            marks = marks with { Repeat = null };
        }
        if (change.Words is { } words) page = Replace(page, line.At.Words, PageMarkup.Escape(words));
        page = Replace(page, line.At.Box, Box(marks.Done));
        return Replace(page, line.At.Item, Tag(marks));
    }

    /// <summary>
    /// What an editor sent with each repeating line that was ticked in it come back on its next day, as one ticked in
    /// To-dos does: an editor only ticks a line, and what that brings is worked out here for all of them.
    /// </summary>
    public static string Settle(string html, DateOnly? today)
    {
        // Nearly every page has none, and then there's nothing to go through.
        if (!html.Contains(" data-repeat=", StringComparison.Ordinal)) return html;
        // One can be under another, so all of it is worked out from the page as it was sent, and put in it at once: done
        // one at a time, each would move where the next is.
        var changes = new List<(Range Where, string With)>();
        foreach (var line in Read(html))
            if (line is { Done: true, Day: not null, Marks.Repeat: not null })
            {
                changes.Add((line.At.Item, Tag(line.Marks with { Repeat = null })));
                if (line.Marks.Next(today) is { } next)
                    changes.Add((line.At.Whole.End..line.At.Whole.End, Coming(html, line, line.Marks, next)));
            }
        var page = new StringBuilder();
        var at = 0;
        // One that comes back goes ahead of the line that starts where it ends, which is after it in the page and so here.
        foreach (var (where, with) in changes.OrderBy(change => change.Where.Start.Value))
        {
            page.Append(html, at, where.Start.Value - at).Append(with);
            at = where.End.Value;
        }
        return page.Append(html, at, html.Length - at).ToString();
    }

    /// <summary>
    /// What an editor that doesn't know of turns sent, with those there were on the lines that are as they were. It leaves
    /// them all out, and one that was moved would come back on the very day it was moved from.
    /// </summary>
    public static string KeepTurns(string html, string before, IReadOnlyList<LineChange> changes)
    {
        if (!before.Contains(" data-turn=", StringComparison.Ordinal) && !changes.Any(change => change.Line?.Turn is not null)) return html;
        var lines = Read(html);
        var were = Read(before);
        var turns = new Dictionary<int, DateOnly?>();
        // An editor may still have a line as it was before a change from To-dos. Its turn then is what matters
        // for a tick in that editor, before making the changes again to what it sent.
        var keys = changes.Select(change => change.Line).OfType<LineKey>()
            .Concat(were.Where(line => line.Marks.Turn is not null).Select(line => line.Key(were)));
        foreach (var key in keys)
        {
            if (key.Repeat is null) continue;
            var line = Find(lines, key) ?? Reworded(lines, key);
            if (line is null || line.Day != key.Day || line.Marks.Repeat != key.Repeat) continue;
            // A change in the number of identical lines is safe only if the day told this one from the others.
            if (line.Words == key.Words && line.Same != key.Same && key.SameDay != 1) continue;
            turns.TryAdd(line.Number, key.Turn);
        }
        var page = html;
        // From the last of them to the first, so each is still where it was found.
        foreach (var (number, turn) in turns.OrderByDescending(kept => kept.Key))
            if (turn is not null) page = Replace(page, lines[number].At.Item, Tag(lines[number].Marks with { Turn = turn }));
        return page;
    }

    /// <summary>The page with a line that's done come back after it, for its next day, if it has one.</summary>
    private static string Again(string html, TaskLine line, LineMarks marks, DateOnly? next) =>
        next is { } day ? html.Insert(line.At.Whole.End.Value, Coming(html, line, marks, day)) : html;

    /// <summary>A line as it comes back, for its next day, with all it holds but the lines under it.</summary>
    private static string Coming(string html, TaskLine line, LineMarks marks, DateOnly next) =>
        $"{Opening(marks with { Done = false, Day = next, Order = null, Turn = null })}{Holding(html, line)}</li>";

    /// <summary>The page with a line, and all that's under it, ahead of another or after it, or as it was when that's where it is.</summary>
    private static string Move(string html, TaskLine line, TaskLine beside, bool below)
    {
        var (from, to) = (line.At.Whole.Start.Value, line.At.Whole.End.Value);
        var at = below ? beside.At.Whole.End.Value : beside.At.Whole.Start.Value;
        // A line can't go among those under it.
        if (at >= from && at <= to) return html;
        var moving = html[from..to];
        return at > to ? Cut(html.Insert(at, moving), from, to) : Cut(html, from, to).Insert(at, moving);
    }

    /// <summary>Which line of the page one is once it's been put beside another, with any under it.</summary>
    public static int Moved(IReadOnlyList<TaskLine> lines, TaskLine line, TaskLine beside, bool below)
    {
        int With(TaskLine one) => 1 + lines.Count(other =>
            other.At.Whole.Start.Value > one.At.Whole.Start.Value && other.At.Whole.End.Value < one.At.Whole.End.Value);
        var at = below ? beside.Number + With(beside) : beside.Number;
        // What's moved is no longer ahead of what it was ahead of, and where it is already isn't anywhere else.
        return at <= line.Number ? at : at >= line.Number + With(line) ? at - With(line) : line.Number;
    }

    /// <summary>A line added after the last one of the page's checklist, or a checklist at the end of a page with none.</summary>
    private static string Add(string html, List<TaskLine> lines, string line)
    {
        if (lines.LastOrDefault(existing => existing.Depth == 0) is { } last)
            return html.Insert(last.At.Whole.End.Value, line);
        var end = html.LastIndexOf("</article>", StringComparison.Ordinal);
        if (end < 0) end = html.Length;
        while (end > 0 && html[end - 1] is '\n' or '\r') end--;
        return html.Insert(end, $"<ul>{line}</ul>");
    }

    /// <summary>Takes a line out, leaving any lines under it in its place, and no list with nothing in it.</summary>
    private static string Remove(string html, TaskLine line)
    {
        var under = string.Concat(line.At.Under.Select(list => html[list]));
        var (from, to) = (line.At.Whole.Start.Value, line.At.Whole.End.Value);
        return under.Length == 0 ? Cut(html, from, to) : html[..from] + under + html[to..];
    }

    /// <summary>Takes out a whole line, and the list it's in if that's all there was in it.</summary>
    private static string Cut(string html, int from, int to)
    {
        foreach (var (open, close) in new[] { ("<ul>", "</ul>"), ("<ol>", "</ol>") })
            if (from >= open.Length && string.CompareOrdinal(html, from - open.Length, open, 0, open.Length) == 0
                && string.CompareOrdinal(html, to, close, 0, close.Length) == 0)
                return html[..(from - open.Length)] + html[(to + close.Length)..];
        return html[..from] + html[to..];
    }

    private static string Replace(string html, Range where, string with) =>
        string.Concat(html.AsSpan(0, where.Start.Value), with, html.AsSpan(where.End.Value));

    /// <summary>A line as it's gone through.</summary>
    private sealed class Reading
    {
        public required PageMark Item { get; init; }
        public required int Depth { get; init; }
        public required LineMarks Marks { get; init; }
        /// <summary>Whether its box is still to come.</summary>
        public bool Expects { get; set; }
        public Range? Box { get; set; }
        public bool Done { get; set; }
        public StringBuilder Words { get; } = new();
        public bool InParagraph { get; set; }
        public int WordsAt { get; set; }
        public int? WordsEnd { get; private set; }
        public Range? Whole { get; set; }
        public int End { get; set; }
        /// <summary>How many lists under it are open, and the outermost of them.</summary>
        public int Nested { get; set; }
        public PageMark List { get; set; }
        public List<Range> Lists { get; } = [];
        public List<Range> Under { get; } = [];

        public void EndWords(int at) => WordsEnd ??= at;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
