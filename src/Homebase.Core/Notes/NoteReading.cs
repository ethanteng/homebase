using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Pages;

namespace Homebase.Core.Notes;

/// <summary>What a page says, as a list of notes and a search need it.</summary>
/// <param name="Title">Its first heading, or its first line when it has none; null when it says nothing.</param>
/// <param name="Words">How it goes on, for a list to show under its title.</param>
/// <param name="Text">Everything it says, a paragraph to a line, for searching.</param>
/// <param name="Dated">When it was last changed, if it says.</param>
/// <param name="Lines">Its checklist lines, of a page whose lines can be changed here: one Uncloud saved.</param>
internal sealed record NoteReading(
    PageKind Kind, string? Title, string Words, string Text, DateTimeOffset? Dated, IReadOnlyList<TaskLine> Lines)
{
    /// <summary>Whether somebody has made it a favorite.</summary>
    public bool Favorite { get; init; }

    /// <summary>Whether somebody has put it away, for a to-do list, and where it is among the others if they've said.</summary>
    public bool Archived { get; init; }
    public long? Place { get; init; }

    /// <summary>What's changed when reading changes, so that an index made by an earlier version is read again.</summary>
    public const int Version = 3;

    /// <summary>How much of a note a list shows under its title.</summary>
    public const int ShownWords = 200;

    private const int LongestTitle = 300;

    private const int LongestFirstLine = 100;

    /// <summary>As much of one page as searching keeps: a long book's worth, so no one page fills the index.</summary>
    private const int SearchedText = 1_000_000;

    private static readonly HashSet<string> Breaks = new(StringComparer.Ordinal)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "table", "tr", "td", "th", "pre", "blockquote",
        "hr", "br", "figure", "figcaption", "section", "article", "header", "main", "footer", "aside", "nav", "details",
        "summary", "dl", "dt", "dd", "address", "center", "body"
    };

    public static NoteReading Of(string html)
    {
        var kind = PageSource.KindOf(html);
        string? heading = null, named = null;
        var blocks = new List<(string Text, bool About)>();
        var block = new StringBuilder();
        var inHead = false;
        var inTitle = false;
        var inHeader = false;
        // Where the first heading with any words starts among the blocks, and whether one is open.
        var headingOpen = false;
        var length = 0;

        void EndBlock()
        {
            var text = TaskLines.OneLine(block.ToString());
            block.Clear();
            if (text.Length == 0) return;
            if (headingOpen && heading is null)
            {
                heading = text;
                return;
            }
            if (length >= SearchedText) return;
            length += text.Length;
            // Evernote's notes open with a few lines Uncloud wrote about them: searched, but not how the note starts.
            blocks.Add((text, inHeader && kind == PageKind.Evernote));
        }

        foreach (var mark in PageMarks.Read(html))
        {
            if (mark.Kind == PageMarkKind.Text)
            {
                var text = html.AsSpan(mark.At, mark.End - mark.At);
                if (inTitle) named = TaskLines.OneLine(WebUtility.HtmlDecode(text.ToString()));
                else if (!inHead) block.Append(WebUtility.HtmlDecode(text.ToString()));
                continue;
            }
            var starts = mark.Kind == PageMarkKind.Start;
            switch (mark.Name)
            {
                case "head": inHead = starts; continue;
                case "title": inTitle = starts; continue;
                case "body": inHead = false; break;
            }
            if (inHead || !Breaks.Contains(mark.Name)) continue;
            EndBlock();
            if (mark.Name == "header") inHeader = starts;
            if (mark.Name is "h1" or "h2" or "h3") headingOpen = starts;
        }
        EndBlock();

        var title = heading;
        if (kind == PageKind.Other && !string.IsNullOrEmpty(named))
        {
            // A page from elsewhere often starts with a menu or a banner; what it calls itself is the surer name.
            if (heading is not null && heading != named) blocks.Insert(0, (heading, false));
            title = named;
        }
        if (title is null && blocks.FindIndex(entry => !entry.About) is >= 0 and var first)
        {
            // A first line can be a whole paragraph; what doesn't fit in a title is how the note goes on.
            title = Cut(blocks[first].Text, LongestFirstLine);
            if (blocks[first].Text[title.Length..].Trim() is { Length: > 0 } rest) blocks[first] = (rest, false);
            else blocks.RemoveAt(first);
        }
        title ??= string.IsNullOrEmpty(named) || kind == PageKind.Uncloud ? null : named;

        var words = new StringBuilder();
        foreach (var (text, about) in blocks)
        {
            if (about) continue;
            if (words.Length > 0) words.Append(' ');
            words.Append(text);
            if (words.Length > ShownWords) break;
        }
        return new NoteReading(kind, title is null ? null : Cut(title, LongestTitle), Cut(words.ToString(), ShownWords),
            string.Join('\n', blocks.Select(entry => entry.Text)), Changed(html, kind),
            kind == PageKind.Uncloud ? TaskLines.Read(html) : [])
        {
            Favorite = Says(PageDocument.Favorite) == Yes,
            Archived = Says(PageDocument.Archived) == Yes,
            Place = long.TryParse(Says(PageDocument.Place), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var place) ? place : null
        };

        string? Says(string label) => kind is PageKind.Uncloud or PageKind.Evernote or PageKind.Notion
            ? PageDocument.Said(PageSource.Head(html), label)
            : null;
    }

    /// <summary>What a page says of itself where the only other thing it could say is nothing.</summary>
    internal const string Yes = "yes";

    /// <summary>The title of a page with this content, as it would be listed, or null when it says nothing.</summary>
    public static string? TitleOf(string body) => Of($"<meta name=\"generator\" content=\"{PageSource.Generator}\"><body>{body}").Title;

    /// <summary>
    /// When a page Uncloud wrote says it was last changed. The file's own date won't do for those: a note from
    /// Evernote has the day it was imported, and a page put back from a copy can have any.
    /// </summary>
    private static DateTimeOffset? Changed(string html, PageKind kind)
    {
        if (kind is not (PageKind.Evernote or PageKind.Uncloud)) return null;
        var head = PageSource.Head(html);
        return TaskLines.Moment(PageDocument.Said(head, "updated")) ?? TaskLines.Moment(PageDocument.Said(head, "created"));
    }

    /// <summary>No more than this many characters, ending between words where it can and never inside a character.</summary>
    private static string Cut(string text, int most)
    {
        if (text.Length <= most) return text;
        var end = text.LastIndexOf(' ', most);
        if (end < most * 3 / 4)
        {
            end = most;
            while (end > 0 && char.IsLowSurrogate(text[end])) end--;
        }
        return text[..end].TrimEnd();
    }
}
