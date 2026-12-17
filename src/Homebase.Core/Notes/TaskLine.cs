using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Pages;

namespace Homebase.Core.Notes;

/// <summary>A checklist line of a page, and where its parts are in the page's markup.</summary>
/// <param name="Number">Which checklist line of the page it is, from 0.</param>
/// <param name="Words">What it says, on one line and without its formatting.</param>
/// <param name="Nth">Which of the page's lines saying exactly that it is, from 0.</param>
internal sealed record TaskLine(
    int Number, string Words, int Nth, bool Done, DateTimeOffset? DoneAt, DateOnly? Day, int Depth, TaskLine.Places At)
{
    /// <param name="Item">The line's own tag, and <paramref name="Box"/> the one of the box ahead of its words.</param>
    /// <param name="Words">What's between the tags around its words.</param>
    /// <param name="Whole">The line from its first character to its last, with any lines under it.</param>
    /// <param name="Under">What's inside each list directly under it.</param>
    internal sealed record Places(Range Item, Range Box, Range Words, Range Whole, IReadOnlyList<Range> Under);

    public LineKey Key(int of) => new(Words, Nth, Number, of);
}

/// <summary>
/// Which line of a page something was done to: the one saying exactly this, or, when somebody is rewording it
/// at that moment, the one in the same place among as many.
/// </summary>
internal sealed record LineKey(string Words, int Nth, int Number, int Of);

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
    public string? Words { get; init; }
    /// <summary>A line's words with their formatting, for one brought from another page Uncloud wrote.</summary>
    public string? Markup { get; init; }
    public bool Removes { get; init; }
}

/// <summary>
/// The checklist lines of a page as Uncloud writes them: read, and changed one at a time where they are, so the
/// rest of the page stays as it is to the byte.
/// </summary>
internal static partial class TaskLines
{
    private const string MomentFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string DayFormat = "yyyy-MM-dd";

    /// <summary>A line's start: its tag, with its day and when it was done, and the box ahead of its words.</summary>
    public static string Opening(bool done, DateOnly? day, DateTimeOffset? doneAt) =>
        Tag(done, day, doneAt) + Box(done) + " ";

    private static string Tag(bool done, DateOnly? day, DateTimeOffset? doneAt)
    {
        var tag = new StringBuilder("<li class=\"task\"");
        if (day is { } on) tag.Append(" data-day=\"").Append(Text(on)).Append('"');
        if (done && doneAt is { } at)
            tag.Append(" data-done=\"").Append(at.UtcDateTime.ToString(MomentFormat, CultureInfo.InvariantCulture)).Append('"');
        return tag.Append('>').ToString();
    }

    private static string Box(bool done) => $"<input type=\"checkbox\" disabled{(done ? " checked" : "")}>";

    public static string Text(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    /// <summary>A day as a page or a request says it, or null when it isn't one.</summary>
    public static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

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
        var open = new Stack<Reading>();
        var found = new List<Reading>();
        foreach (var mark in PageMarks.Read(html))
        {
            var line = open.TryPeek(out var innermost) ? innermost : null;
            if (mark.Opens("li"))
            {
                var attributes = PageMarks.Attributes(html, mark);
                var classes = attributes.Value("class")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
                open.Push(new Reading
                {
                    Item = mark,
                    Depth = open.Count,
                    Expects = classes.Contains("task"),
                    Day = Day(attributes.Value("data-day")),
                    DoneAt = Moment(attributes.Value("data-done"))
                });
                continue;
            }
            if (line is null) continue;
            if (mark.Closes("li"))
            {
                open.Pop();
                line.EndWords(mark.At);
                line.Whole = line.Item.At..mark.End;
                continue;
            }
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
                    if (line.Lists++ == 0) line.ListAt = mark.End;
                }
                else if (line.Lists > 0 && --line.Lists == 0) line.Under.Add(line.ListAt..mark.At);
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
            lines.Add(new TaskLine(lines.Count, words, nth, line.Done, line.Done ? line.DoneAt : null, line.Day, line.Depth,
                new TaskLine.Places(line.Item.At..line.Item.End, line.Box!.Value, line.WordsAt..line.WordsEnd!.Value,
                    line.Whole!.Value, line.Under)));
        }
        return lines;
    }

    /// <summary>The line saying exactly this, or null.</summary>
    public static TaskLine? Find(IReadOnlyList<TaskLine> lines, string words, int nth) =>
        lines.FirstOrDefault(line => line.Nth == nth && line.Words == words);

    /// <summary>
    /// The page with a change made to it, or as it was when the change has nowhere to go: its line isn't there any more.
    /// </summary>
    /// <param name="loosely">Whether a line being reworded is found by its place, which is right only for what an open editor sent.</param>
    public static string Apply(string html, LineChange change, bool loosely)
    {
        var lines = Read(html);
        if (change.Line is not { } key)
            return (change.Markup ?? (change.Words is { } added ? PageMarkup.Escape(added) : null)) is { } markup
                ? Add(html, lines, $"{Opening(change.Done == true, change.Day, change.DoneAt)}<p>{markup}</p></li>")
                : html;
        var line = Find(lines, key.Words, key.Nth)
            ?? (loosely && lines.Count == key.Of && key.Number < lines.Count ? lines[key.Number] : null);
        if (line is null) return html;
        if (change.Removes) return Remove(html, line);

        var done = change.Done ?? line.Done;
        var doneAt = change.Done is null ? line.DoneAt : change.DoneAt;
        var day = change.ChangesDay ? change.Day : line.Day;
        // From the last of them to the first, so each is still where it was found.
        var page = html;
        if (change.Words is { } words) page = Replace(page, line.At.Words, PageMarkup.Escape(words));
        page = Replace(page, line.At.Box, Box(done));
        return Replace(page, line.At.Item, Tag(done, day, doneAt));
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
        if (under.Length == 0)
            foreach (var (open, close) in new[] { ("<ul>", "</ul>"), ("<ol>", "</ol>") })
                if (from >= open.Length && string.CompareOrdinal(html, from - open.Length, open, 0, open.Length) == 0
                    && string.CompareOrdinal(html, to, close, 0, close.Length) == 0)
                    return html[..(from - open.Length)] + html[(to + close.Length)..];
        return html[..from] + under + html[to..];
    }

    private static string Replace(string html, Range where, string with) =>
        string.Concat(html.AsSpan(0, where.Start.Value), with, html.AsSpan(where.End.Value));

    /// <summary>A line as it's gone through.</summary>
    private sealed class Reading
    {
        public required PageMark Item { get; init; }
        public required int Depth { get; init; }
        public required DateOnly? Day { get; init; }
        public required DateTimeOffset? DoneAt { get; init; }
        /// <summary>Whether its box is still to come.</summary>
        public bool Expects { get; set; }
        public Range? Box { get; set; }
        public bool Done { get; set; }
        public StringBuilder Words { get; } = new();
        public bool InParagraph { get; set; }
        public int WordsAt { get; set; }
        public int? WordsEnd { get; private set; }
        public Range? Whole { get; set; }
        public int Lists { get; set; }
        public int ListAt { get; set; }
        public List<Range> Under { get; } = [];

        public void EndWords(int at) => WordsEnd ??= at;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
