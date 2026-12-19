using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Homebase.Core.Pages;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Helpers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Table = Markdig.Extensions.Tables.Table;
using TableCell = Markdig.Extensions.Tables.TableCell;
using TableRow = Markdig.Extensions.Tables.TableRow;

namespace Homebase.Core.Notes;

/// <summary>A part of a note's body: a paragraph, a heading, a whole list or a whole table.</summary>
/// <param name="Html">It in the page, to the character, or null for one that's been written just now.</param>
/// <param name="Text">It as Markdown.</param>
/// <param name="Exact">Whether the Markdown says all there is to it, so that it can be written again from that.</param>
internal sealed record NotePart(string? Html, string Text, bool Exact);

/// <summary>
/// A note as Markdown, for an app to read and change (docs/connected-apps.md, Notes as Markdown). An app changes the words
/// it's given, and only the parts of the note those are in are written again: everything else is left to the character,
/// since Markdown can't say all that a note can. A checklist line's day is said after its words, as
/// <c>{2026-12-20 15:00 FREQ=WEEKLY;BYDAY=SU}</c>, and what else it keeps of itself stays with it.
/// </summary>
internal static partial class NoteMarkdown
{
    private static readonly MarkdownPipeline Reader = new MarkdownPipelineBuilder()
        .UsePipeTables().UseTaskLists().UseAutoLinks()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough).Build();

    /// <summary>What a picture that's written into the page itself goes by, since what it's made of isn't words.</summary>
    private const string Embedded = "embedded-picture-";

    /// <summary>Elements with nothing in them, and so no end.</summary>
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal) { "br", "hr", "img", "input" };

    // ───────────────────────────── A note as Markdown ─────────────────────────────

    /// <summary>Everything a page says, whoever wrote it, as Markdown.</summary>
    public static string Of(string html) => Text(Parts(Body(html) ?? Cleaned(html)));

    /// <summary>The parts of a body, for putting together again once some have been changed.</summary>
    public static List<NotePart> Parts(string body)
    {
        var parts = new List<NotePart>();
        var pictures = 0;
        foreach (var html in Split(body))
        {
            var plain = Written(html, escaped: false, pictures);
            // Nearly always what's there reads as what it is. Where it wouldn't, such as a line that starts with a hash, it's
            // written so that it does.
            if (Same(plain, html, pictures)) parts.Add(new NotePart(html, plain, Exact: true));
            else
            {
                var escaped = Written(html, escaped: true, pictures);
                var exact = Same(escaped, html, pictures);
                parts.Add(new NotePart(html, exact ? escaped : plain, exact));
            }
            pictures += EmbeddedPictures(html).Count;
        }
        return parts;
    }

    public static string Text(IEnumerable<NotePart> parts) => string.Join("\n\n", parts.Select(part => part.Text).Where(text => text.Length > 0));

    /// <summary>What's between the marks Uncloud puts around a page's content, or null for a page it didn't save.</summary>
    public static string? Body(string html)
    {
        const string start = "<article class=\"page\">\n", end = "\n</article>";
        var from = html.IndexOf(start, StringComparison.Ordinal);
        var to = html.LastIndexOf(end, StringComparison.Ordinal);
        return PageSource.KindOf(html) == PageKind.Uncloud && from >= 0 && to >= from + start.Length ? html[(from + start.Length)..to] : null;
    }

    /// <summary>A page from somewhere else as its body, with nothing in it that isn't words.</summary>
    private static string Cleaned(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var unseen in document.QuerySelectorAll("script, style, template, noscript, iframe, object, head").ToArray()) unseen.Remove();
        return document.Body?.InnerHtml ?? "";
    }

    /// <summary>A body cut into what's at the top of it, with nothing lost between.</summary>
    private static List<string> Split(string body)
    {
        var parts = new List<string>();
        var depth = 0;
        var from = -1;
        var loose = new StringBuilder();
        void EndLoose()
        {
            // Words in nothing, which only a page from elsewhere has.
            if (loose.ToString().Trim().Length > 0) parts.Add($"<p>{loose}</p>");
            loose.Clear();
        }
        foreach (var mark in PageMarks.Read(body))
        {
            if (mark.Kind == PageMarkKind.Text || (depth == 0 && mark.Kind == PageMarkKind.Start && Inline.Contains(mark.Name)))
            {
                if (depth == 0) loose.Append(body, mark.At, mark.End - mark.At);
                if (mark.Kind == PageMarkKind.Text) continue;
            }
            if (mark.Kind == PageMarkKind.End && depth == 0)
            {
                if (Inline.Contains(mark.Name)) loose.Append(body, mark.At, mark.End - mark.At);
                continue;
            }
            if (depth == 0 && Inline.Contains(mark.Name)) continue;
            if (mark.Kind == PageMarkKind.Start)
            {
                if (depth == 0) { EndLoose(); from = mark.At; }
                if (Void.Contains(mark.Name))
                {
                    if (depth == 0) parts.Add(body[mark.At..mark.End]);
                    continue;
                }
                depth++;
            }
            else if (!Void.Contains(mark.Name) && --depth == 0) parts.Add(body[from..mark.End]);
        }
        // One that's never closed is the rest of the page.
        if (depth > 0) parts.Add(body[from..]);
        EndLoose();
        return parts;
    }

    private static readonly HashSet<string> Inline = new(StringComparer.Ordinal)
    {
        "a", "b", "strong", "i", "em", "u", "s", "del", "strike", "code", "span", "font", "small", "sub", "sup", "mark", "br", "img", "abbr", "time", "label", "input"
    };

    // ───────────────────────────── Writing Markdown ─────────────────────────────

    private static string Written(string html, bool escaped, int pictures)
    {
        return Blocks(Fragment(html), escaped, ref pictures).Trim('\n');
    }

    /// <summary>The embedded pictures in document order, shared between all the parts of the note.</summary>
    internal static List<string> EmbeddedPictures(string html) => Fragment(html).OfType<IElement>()
        .SelectMany(node => new[] { node }.Concat(node.QuerySelectorAll("img")))
        .Where(element => element.LocalName == "img")
        .Select(element => element.GetAttribute("src"))
        .OfType<string>()
        .Where(src => src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)).ToList();

    private static INodeList Fragment(string html)
    {
        var parser = new HtmlParser();
        var document = parser.ParseDocument("");
        return parser.ParseFragment(html, document.Body!);
    }

    private static string Blocks(IEnumerable<INode> nodes, bool escaped, ref int pictures)
    {
        var blocks = new List<string>();
        var words = new List<INode>();
        foreach (var node in nodes)
        {
            if (node is IElement element && !Inline.Contains(element.LocalName))
            {
                End(blocks, ref pictures);
                var block = Block(element, escaped, ref pictures);
                if (block.Trim().Length > 0) blocks.Add(block.Trim('\n'));
            }
            else if (node is IElement or IText) words.Add(node);
        }
        End(blocks, ref pictures);
        return string.Join("\n\n", blocks);

        void End(List<string> into, ref int count)
        {
            if (words.Count == 0) return;
            var line = Line(words, escaped, ref count);
            words.Clear();
            if (line.Length > 0) into.Add(line);
        }
    }

    private static string Block(IElement element, bool escaped, ref int pictures)
    {
        switch (element.LocalName)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                var heading = Line(element.ChildNodes, escaped, ref pictures).Replace('\n', ' ');
                return heading.Length == 0 ? "" : $"{new string('#', element.LocalName[1] - '0')} {heading}";
            case "hr":
                return "---";
            case "pre":
                var code = element.TextContent.TrimEnd('\n');
                var fence = new string('`', Math.Max(3, Longest(code, '`') + 1));
                return $"{fence}\n{code}\n{fence}";
            case "blockquote":
                return Prefixed(Blocks(element.ChildNodes, escaped, ref pictures), "> ", "> ");
            case "ul" or "ol":
                var at = element.LocalName == "ol" ? int.TryParse(element.GetAttribute("start"), out var start) ? start : 1 : 0;
                var items = new List<string>();
                foreach (var item in element.Children.Where(child => child.LocalName == "li"))
                {
                    var marker = element.LocalName == "ol" ? $"{(at++).ToString(CultureInfo.InvariantCulture)}. " : "- ";
                    items.Add(Prefixed(Item(item, escaped, ref pictures), marker, new string(' ', marker.Length)));
                }
                return string.Join('\n', items);
            case "table":
                return Grid(element, escaped, ref pictures);
            case "p":
                return Line(element.ChildNodes, escaped, ref pictures);
            default:
                return Blocks(element.ChildNodes, escaped, ref pictures);
        }
    }

    private static string Item(IElement item, bool escaped, ref int pictures)
    {
        var nodes = item.ChildNodes.ToList();
        var box = nodes.OfType<IElement>().FirstOrDefault(node => node.LocalName == "input" && node.GetAttribute("type") == "checkbox");
        if (box is null) return Tight(nodes, ref pictures);
        nodes.RemoveRange(0, nodes.IndexOf(box) + 1);
        var said = Tight(nodes, ref pictures);
        var mark = box.HasAttribute("checked") ? "[x] " : "[ ] ";
        if (When(item) is not { } when) return mark + said;
        var first = said.IndexOf('\n') is >= 0 and var end ? end : said.Length;
        // Its words can be on several lines, and it's after the last that it's said.
        while (first < said.Length && !said.AsSpan(first).StartsWith("\n\n") && !Starts().IsMatch(said[(first + 1)..]))
            first = said.IndexOf('\n', first + 1) is >= 0 and var more ? more : said.Length;
        return $"{mark}{said[..first].TrimEnd()} {when}{said[first..]}";

        // What's under an item's words follows straight on from them, as lists are usually written.
        string Tight(List<INode> within, ref int count)
        {
            var text = new StringBuilder();
            for (var at = 0; at < within.Count;)
            {
                // Words that are in nothing of their own go together, as far as they go.
                var run = within.Skip(at).TakeWhile(node => node is not IElement element || Inline.Contains(element.LocalName)).ToList();
                var part = run.Count > 0 ? run : [within[at]];
                at += part.Count;
                var block = Blocks(part, escaped, ref count);
                if (block.Length == 0) continue;
                if (text.Length > 0) text.Append(part[0] is IElement { LocalName: "ul" or "ol" } ? "\n" : "\n\n");
                text.Append(block);
            }
            return text.ToString();
        }
    }

    /// <summary>When a checklist line is for, as it's said after its words, or null for one that isn't for a day.</summary>
    private static string? When(IElement item)
    {
        if (TaskLines.Day(item.GetAttribute("data-day")) is not { } day) return null;
        var said = new StringBuilder("{").Append(TaskLines.Text(day));
        if (TaskLines.Time(item.GetAttribute("data-time")) is { } time) said.Append(' ').Append(time);
        if (RepeatRule.Of(item.GetAttribute("data-repeat"))?.Text is { } repeat) said.Append(' ').Append(repeat);
        return said.Append('}').ToString();
    }

    private static string Grid(IElement table, bool escaped, ref int pictures)
    {
        var rows = new List<List<string>>();
        foreach (var row in table.QuerySelectorAll("tr").Where(row => row.Closest("table") == table))
        {
            var cells = new List<string>();
            foreach (var cell in row.Children.Where(child => child.LocalName is "td" or "th"))
                cells.Add(Regex.Replace(Blocks(cell.ChildNodes, escaped, ref pictures), @"(?<!\\)\|", @"\|").Replace("\n\n", "\n").Replace("\n", "<br>"));
            rows.Add(cells);
        }
        if (rows.Count == 0) return "";
        var wide = rows.Max(row => row.Count);
        string Said(List<string> cells) => $"| {string.Join(" | ", cells.Concat(Enumerable.Repeat("", wide - cells.Count)))} |";
        // Markdown's first row is always its headings.
        return string.Join('\n', new[] { Said(rows[0]), $"|{string.Concat(Enumerable.Repeat(" --- |", wide))}" }.Concat(rows.Skip(1).Select(Said)));
    }

    private static string Prefixed(string text, string first, string rest) =>
        first + string.Join('\n', text.Split('\n').Select((line, at) => at == 0 ? line : line.Length == 0 && rest.Trim().Length == 0 ? "" : rest + line));

    /// <summary>Words with their formatting, on as many lines as somebody broke them into.</summary>
    private static string Line(IEnumerable<INode> nodes, bool escaped, ref int pictures)
    {
        var text = new StringBuilder();
        foreach (var node in nodes) Word(node, text, escaped, ref pictures);
        // A break at the end is only where somebody could have typed on from.
        return string.Join('\n', Space().Replace(text.ToString(), " ").Split('\n').Select(line => line.Trim(' '))).Trim('\n');
    }

    private static void Word(INode node, StringBuilder text, bool escaped, ref int pictures)
    {
        if (node is IText words)
        {
            var said = words.Data.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
            text.Append(escaped ? Special().Replace(said, @"\$0") : said);
            return;
        }
        if (node is not IElement element) return;
        switch (element.LocalName)
        {
            case "br":
                text.Append('\n');
                return;
            case "img":
                if (element.GetAttribute("src") is not { Length: > 0 } src) return;
                var where = src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? Embedded + (++pictures).ToString(CultureInfo.InvariantCulture) : src;
                text.Append("![").Append(Named(element.GetAttribute("alt") ?? "")).Append("](").Append(Address(where)).Append(')');
                return;
            case "input":
                return;
            case "code":
                var code = element.TextContent.Replace('\n', ' ');
                if (code.Trim().Length == 0) return;
                var tick = new string('`', Longest(code, '`') + 1);
                text.Append(tick).Append(tick.Length > 1 ? " " : "").Append(code).Append(tick.Length > 1 ? " " : "").Append(tick);
                return;
        }
        var inside = new StringBuilder();
        foreach (var child in element.ChildNodes) Word(child, inside, escaped, ref pictures);
        var (open, close) = element.LocalName switch
        {
            "strong" or "b" => ("**", "**"),
            "em" or "i" => ("*", "*"),
            "s" or "del" or "strike" => ("~~", "~~"),
            "u" => ("<u>", "</u>"),
            "a" when element.GetAttribute("href") is { Length: > 0 } href => ("[", $"]({Address(href)})"),
            _ => ("", "")
        };
        var marked = inside.ToString();
        if (open.Length == 0 || marked.Trim().Length == 0) { text.Append(marked); return; }
        // Formatting that starts or ends with a space isn't read as any, so the space goes outside it.
        var core = marked.Trim(' ', '\n');
        var before = marked[..marked.IndexOf(core, StringComparison.Ordinal)];
        text.Append(before).Append(open).Append(core).Append(close).Append(marked, before.Length + core.Length, marked.Length - before.Length - core.Length);
    }

    private static string Named(string alt) => Special().Replace(Space().Replace(alt.Replace('\n', ' '), " "), @"\$0");

    private static string Address(string href) => href.AsSpan().IndexOfAny(" ()<>") < 0 ? href
        : href.Contains('<') || href.Contains('>') || href.Contains('\n') ? href.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E").Replace("\n", "")
        : $"<{href}>";

    private static int Longest(string text, char character)
    {
        int most = 0, now = 0;
        foreach (var one in text) most = Math.Max(most, now = one == character ? now + 1 : 0);
        return most;
    }

    // ───────────────────────────── Reading Markdown ─────────────────────────────

    /// <summary>
    /// Markdown as a page's body, in what the editor can show and nothing else (<see cref="PageMarkup"/>). What's in it that
    /// a note has no way to show, such as a picture from the web, is words, or a link to it.
    /// </summary>
    /// <param name="before">What it's to take the place of, for what that says that Markdown can't: its pictures, when a line was ticked, how wide a table's columns are.</param>
    public static string ToBody(string markdown, string? before = null) => PageMarkup.Render(new Writer(before, DateTimeOffset.UtcNow).Write(markdown));

    /// <summary>The same as the editor would send it, for making a page with.</summary>
    public static string ToContent(string markdown) => new Writer(null, DateTimeOffset.UtcNow).Write(markdown);

    /// <param name="now">For a line that's ticked here.</param>
    public static string ToBody(string markdown, string? before, DateTimeOffset now, IReadOnlyList<string>? pictures = null) =>
        PageMarkup.Render(new Writer(before, now, pictures).Write(markdown));

    private sealed class Writer
    {
        private readonly IReadOnlyList<string> _embedded;
        private readonly int _pictureOffset;
        private readonly HashSet<string> _pictures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Queue<LineMarks>> _lines = new(StringComparer.Ordinal);
        private readonly Queue<List<string?>> _widths = new();
        private readonly DateTimeOffset _now;
        private readonly StringBuilder _out = new();

        public Writer(string? before, DateTimeOffset now, IReadOnlyList<string>? pictures = null, int pictureOffset = 0)
        {
            _now = now;
            _pictureOffset = pictureOffset;
            _embedded = pictures ?? (string.IsNullOrEmpty(before) ? [] : EmbeddedPictures(before));
            if (string.IsNullOrEmpty(before)) return;
            foreach (var node in Fragment(before).OfType<IElement>())
                foreach (var element in new[] { node }.Concat(node.QuerySelectorAll("*")))
                    switch (element.LocalName)
                    {
                        case "img" when element.GetAttribute("src") is { } src:
                            if (!src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) _pictures.Add(src);
                            break;
                        case "table":
                            _widths.Enqueue(element.QuerySelector("tr")?.Children.Select(cell => cell.GetAttribute("data-colwidth")).ToList() ?? []);
                            break;
                    }
            foreach (var line in TaskLines.Read(before))
            {
                if (!_lines.TryGetValue(line.Words, out var same)) _lines[line.Words] = same = new Queue<LineMarks>();
                same.Enqueue(line.Marks);
            }
        }

        public string Write(string markdown)
        {
            MarkdownDocument document;
            try { document = Markdown.Parse(markdown.Replace("\r\n", "\n").Replace('\r', '\n'), Reader); }
            // Lists inside lists, or quotes inside quotes, hundreds deep.
            catch (ArgumentException) { throw new LibraryException("That’s too tangled to be a note. Write it with fewer things inside one another.", "invalid"); }
            foreach (var block in document) Block(block);
            return _out.ToString();
        }

        private void Block(Block block)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    var level = Math.Min(heading.Level, 3).ToString(CultureInfo.InvariantCulture);
                    _out.Append("<h").Append(level).Append('>');
                    Words(heading.Inline);
                    _out.Append("</h").Append(level).Append('>');
                    break;
                case ThematicBreakBlock:
                    _out.Append("<hr/>");
                    break;
                case HtmlBlock html:
                    var said = string.Join('\n', html.Lines.Lines.Take(html.Lines.Count).Select(line => line.Slice.ToString())).Trim();
                    if (said.Length > 0 && !said.StartsWith("<!--", StringComparison.Ordinal)) Paragraph(() => Lines(said));
                    break;
                case CodeBlock code:
                    _out.Append("<pre><code>").Append(Safe(code.Lines.ToString())).Append("</code></pre>");
                    break;
                case QuoteBlock quote:
                    _out.Append("<blockquote>");
                    Inside(quote);
                    _out.Append("</blockquote>");
                    break;
                case ListBlock list:
                    var ordered = list.IsOrdered;
                    _out.Append(ordered ? "<ol" : "<ul");
                    if (ordered && int.TryParse(list.OrderedStart, out var start) && start > 1)
                        _out.Append(" start=\"").Append(start.ToString(CultureInfo.InvariantCulture)).Append('"');
                    _out.Append('>');
                    foreach (var item in list.OfType<ListItemBlock>()) Item(item);
                    _out.Append(ordered ? "</ol>" : "</ul>");
                    break;
                case Table table:
                    Grid(table);
                    break;
                case LinkReferenceDefinitionGroup:
                    break;
                case ParagraphBlock paragraph:
                    Paragraph(() => Words(paragraph.Inline));
                    break;
                case ContainerBlock container:
                    foreach (var child in container) Block(child);
                    break;
            }
        }

        private void Paragraph(Action words)
        {
            _out.Append("<p>");
            words();
            _out.Append("</p>");
        }

        /// <summary>What's in something that has to hold something.</summary>
        private void Inside(ContainerBlock container)
        {
            var from = _out.Length;
            foreach (var child in container) Block(child);
            if (_out.Length == from) _out.Append("<p></p>");
        }

        private void Item(ListItemBlock item)
        {
            var from = _out.Length;
            // The editor's items start with a paragraph, whatever else they hold.
            if (item.FirstOrDefault() is not ParagraphBlock) _out.Append("<p></p>");
            foreach (var child in item) Block(child);
            var held = _out.ToString(from, _out.Length - from);
            _out.Length = from;
            var task = (item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
            if (task is null)
            {
                _out.Append("<li>").Append(held).Append("</li>");
                return;
            }
            var end = held.IndexOf("</p>", StringComparison.Ordinal);
            var words = held[3..end];
            DateOnly? day = null;
            string? time = null, repeat = null;
            if (Planned().Match(words) is { Success: true } plan && TaskLines.Day(plan.Groups[1].Value) is { } on)
            {
                (day, time) = (on, TaskLines.Time(plan.Groups[2].Value));
                if (plan.Groups[3].Success)
                    repeat = RepeatRule.Of(plan.Groups[3].Value)?.Text ?? throw new LibraryException(
                        $"“{plan.Groups[3].Value}” isn’t a repeat Uncloud has. Say it as FREQ=DAILY, FREQ=WEEKLY;BYDAY=MO,TH, FREQ=MONTHLY or FREQ=YEARLY.", "invalid");
                words = words[..plan.Index];
            }
            words = words.Trim();
            _out.Append("<li").Append(Marks(task.Checked, day, time, repeat, TaskLines.OneLine(System.Net.WebUtility.HtmlDecode(Tags().Replace(words, "")))))
                .Append("><p>").Append(words).Append(held.AsSpan(end)).Append("</li>");
        }

        /// <summary>
        /// A checklist line's marks. What it was here before is known by its words, and goes on being whatever Markdown
        /// doesn't say of it: when it was ticked, where it is among a day's, whose turn it is.
        /// </summary>
        private string Marks(bool done, DateOnly? day, string? time, string? repeat, string words)
        {
            var now = new LineMarks(done, done ? DateTimeOffset.FromUnixTimeSeconds(_now.ToUnixTimeSeconds()) : null, day, time, repeat);
            if (_lines.TryGetValue(words, out var same) && same.TryDequeue(out var was))
                now = was.With(new LineChange(null) { ChangesDay = day != was.Day, Day = day, ChangesTime = time != was.Time, Time = time, ChangesRepeat = repeat != was.Repeat, Repeat = repeat })
                    with { Done = done, DoneAt = done ? was.Done ? was.DoneAt : now.DoneAt : null };
            now = now.Meant();
            var said = new StringBuilder(" data-checked=\"").Append(now.Done ? "true" : "false").Append('"');
            void Say(string name, string? value)
            {
                if (value is not null) said.Append(" data-").Append(name).Append("=\"").Append(value).Append('"');
            }
            Say("day", now.Day is { } on ? TaskLines.Text(on) : null);
            Say("time", now.Time);
            Say("repeat", now.Repeat);
            Say("turn", now.Turn is { } turn ? TaskLines.Text(turn) : null);
            Say("order", now.Order is { } order ? TaskLines.Text(order) : null);
            Say("done", now.DoneAt is { } at ? TaskLines.Text(at) : null);
            return said.ToString();
        }

        private void Grid(Table table)
        {
            var rows = table.OfType<TableRow>().ToList();
            var wide = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            if (wide == 0) return;
            var widths = _widths.TryDequeue(out var had) && had.Count == wide ? had : null;
            _out.Append("<table><tbody>");
            foreach (var (row, index) in rows.Select((row, index) => (row, index)))
            {
                _out.Append("<tr>");
                var tag = row.IsHeader ? "th" : "td";
                for (var at = 0; at < wide; at++)
                {
                    _out.Append('<').Append(tag);
                    if (index == 0 && widths?[at] is { } width) _out.Append(" data-colwidth=\"").Append(Safe(width)).Append('"');
                    _out.Append('>');
                    var from = _out.Length;
                    if (at < row.Count) foreach (var child in (TableCell)row[at]) Block(child);
                    if (_out.Length == from) _out.Append("<p></p>");
                    _out.Append("</").Append(tag).Append('>');
                }
                _out.Append("</tr>");
            }
            _out.Append("</tbody></table>");
        }

        // ───────────── Words ─────────────

        /// <summary>Whether what's being written is underlined, which Markdown has no mark of its own for.</summary>
        private int _underlined;

        private void Words(ContainerInline? words)
        {
            if (words is null) return;
            var before = _underlined;
            foreach (var word in words) Word(word);
            // Never closed, or closed somewhere else: closed here, since nothing can be left open.
            for (; _underlined > before; _underlined--) _out.Append("</u>");
        }

        private void Word(Inline word)
        {
            switch (word)
            {
                case LiteralInline literal:
                    _out.Append(Safe(literal.Content.ToString()));
                    break;
                case LineBreakInline:
                    _out.Append("<br/>");
                    break;
                case CodeInline code:
                    _out.Append("<code>").Append(Safe(code.Content)).Append("</code>");
                    break;
                case TaskList:
                    break;
                case EmphasisInline emphasis:
                    var tag = emphasis.DelimiterChar == '~' ? "s" : emphasis.DelimiterCount >= 2 ? "strong" : "em";
                    _out.Append('<').Append(tag).Append('>');
                    Words(emphasis);
                    _out.Append("</").Append(tag).Append('>');
                    break;
                case LinkInline { IsImage: true } picture:
                    Picture(picture.Url ?? "", Plain(picture));
                    break;
                case LinkInline link:
                    Link(link.Url ?? "", () => Words(link));
                    break;
                case AutolinkInline auto:
                    Link((auto.IsEmail ? "mailto:" : "") + auto.Url, () => _out.Append(Safe(auto.Url)));
                    break;
                case HtmlInline html when html.Tag.Equals("<u>", StringComparison.OrdinalIgnoreCase):
                    _underlined++;
                    _out.Append("<u>");
                    break;
                case HtmlInline html when html.Tag.Equals("</u>", StringComparison.OrdinalIgnoreCase):
                    if (_underlined == 0) break;
                    _underlined--;
                    _out.Append("</u>");
                    break;
                case HtmlInline html when LineBreak().IsMatch(html.Tag):
                    _out.Append("<br/>");
                    break;
                case HtmlInline html when !html.Tag.StartsWith("<!--", StringComparison.Ordinal):
                    _out.Append(Safe(html.Tag));
                    break;
                case HtmlEntityInline entity:
                    _out.Append(Safe(entity.Transcoded.ToString()));
                    break;
                case ContainerInline container:
                    Words(container);
                    break;
            }
        }

        private void Link(string href, Action words)
        {
            var allowed = PageMarkup.Link(href) is not null;
            if (allowed) _out.Append("<a href=\"").Append(Safe(href)).Append("\">");
            words();
            if (allowed) _out.Append("</a>");
        }

        private void Picture(string src, string alt)
        {
            if (src.StartsWith(Embedded, StringComparison.Ordinal) && int.TryParse(src[Embedded.Length..], out var number)
                && number > _pictureOffset && number - _pictureOffset <= _embedded.Count)
                src = _embedded[number - _pictureOffset - 1];
            // One that's in the note already stays in it. Any other is a link: nothing here fetches a picture from the web,
            // and whoever opened the page somewhere else would be telling its site that they had.
            else if (!_pictures.Contains(src))
            {
                Link(src, () => _out.Append(Safe(alt.Length > 0 ? alt : src)));
                return;
            }
            _out.Append("<img src=\"").Append(Safe(src)).Append('"');
            if (alt.Length > 0) _out.Append(" alt=\"").Append(Safe(alt)).Append('"');
            _out.Append("/>");
        }

        private void Lines(string text)
        {
            var first = true;
            foreach (var line in text.Split('\n'))
            {
                if (!first) _out.Append("<br/>");
                first = false;
                _out.Append(Safe(line.Trim()));
            }
        }

        private static string Plain(ContainerInline words) =>
            string.Concat(words.Descendants<Inline>().Select(word => word switch
            {
                LiteralInline literal => literal.Content.ToString(), CodeInline code => code.Content, LineBreakInline => " ", _ => ""
            }));

        /// <summary>Escaped, and without the characters XML can't hold at all.</summary>
        private static string Safe(string text) => PageMarkup.Escape(Unwritable().Replace(text, ""));
    }

    // ───────────────────────────── Whether it's the same ─────────────────────────────

    /// <summary>Whether Markdown, written as a page again, says all that this did.</summary>
    private static bool Same(string markdown, string html, int pictureOffset)
    {
        try { return Signature(PageMarkup.Render(new Writer(html, DateTimeOffset.UtcNow, pictureOffset: pictureOffset).Write(markdown))) == Signature(html); }
        catch (LibraryException) { return false; }
    }

    /// <summary>
    /// What matters about some of a page: its words, how each is formatted, and what each is in. Spaces don't, nor do
    /// paragraphs with nothing in them.
    /// </summary>
    internal static string Signature(string html)
    {
        var said = new StringBuilder();
        var marks = "";
        void Walk(INode node, string with)
        {
            switch (node)
            {
                case IText text:
                    foreach (var character in text.Data)
                    {
                        if (char.IsWhiteSpace(character)) continue;
                        if (marks != with) said.Append('⟨').Append(marks = with).Append('⟩');
                        said.Append(character);
                    }
                    return;
                case IElement element:
                    switch (element.LocalName)
                    {
                        case "br" when element.NextSibling is not null: said.Append("⏎"); return;
                        case "br" or "input": return;
                        case "img": said.Append("⟦img ").Append(element.GetAttribute("src")).Append('|').Append(element.GetAttribute("alt")).Append('⟧'); return;
                        case "strong" or "em" or "u" or "s" or "code" when element.ParentElement?.LocalName != "pre":
                            foreach (var child in element.ChildNodes) Walk(child, In(with, element.LocalName));
                            return;
                        case "a":
                            foreach (var child in element.ChildNodes) Walk(child, In(with, "a=" + element.GetAttribute("href")));
                            return;
                        case "p" when element.TextContent.Trim().Length == 0 && element.QuerySelector("img") is null: return;
                    }
                    said.Append('<').Append(element.LocalName);
                    foreach (var name in Kept)
                        if (element.GetAttribute(name) is { } value) said.Append(' ').Append(name).Append('=').Append(value);
                    if (element.LocalName == "li" && element.Children.FirstOrDefault() is { LocalName: "input" } box)
                        said.Append(box.HasAttribute("checked") ? " done" : " open");
                    said.Append('>');
                    foreach (var child in element.ChildNodes) Walk(child, with);
                    said.Append("</").Append(element.LocalName).Append('>');
                    return;
            }
        }
        foreach (var node in Fragment(html)) Walk(node, "");
        return said.ToString();

        static string In(string with, string mark) =>
            string.Join(' ', with.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(mark).Distinct().Order(StringComparer.Ordinal));
    }

    private static readonly string[] Kept =
        ["start", "colspan", "rowspan", "data-colwidth", "data-day", "data-time", "data-repeat", "data-turn", "data-order", "data-done"];

    [GeneratedRegex(@"[\\`*_\[\]<>#~|{}&]|(?<=^\s*)[-+](?=\s)|(?<=^\s*\d{1,9})[.)](?=\s)|(?<=^\s*)[-=](?=[-=\s]*$)")]
    private static partial Regex Special();

    /// <summary>When a line is for, at the end of its words: its day, and a time and a repeat if it has them.</summary>
    [GeneratedRegex(@"\s*\{(\d{4}-\d{2}-\d{2})(?: (\d{2}:\d{2}))?(?: (FREQ=[A-Z0-9=;,-]+))?\}\s*$")]
    private static partial Regex Planned();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d{1,9}[.)])\s")]
    private static partial Regex Starts();

    [GeneratedRegex(@"^<br\s*/?>$", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[  ]{2,}")]
    private static partial Regex Space();

    [GeneratedRegex(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F￾￿]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]")]
    private static partial Regex Unwritable();
}
