using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using AngleSharp.Html.Parser;
using Homebase.Core.Notes;

namespace Homebase.Core.Pages;

/// <summary>
/// What the editor sends when a page is saved, made into the page's body. The editor only ever sends
/// the few elements it can show, but a request can carry anything, so every element and attribute is
/// checked again here against that same short list, and links and pictures against the addresses a
/// page may use. Anything the list doesn't have is refused rather than passed through, since the
/// editor never makes it.
///
/// The editor sends XHTML, which a plain <see cref="XmlReader"/> reads with no DTD and nothing
/// fetched; what's written back is ordinary HTML, built here, so nothing is copied out as it came.
/// </summary>
public static partial class PageMarkup
{
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal)
    {
        "p", "h1", "h2", "h3", "blockquote", "pre", "code", "ul", "strong", "em", "u", "s", "table", "tbody", "tr"
    };

    /// <summary>As wide as the editor lets a table's column be made, in pixels.</summary>
    private const int WidestColumn = 2000;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        ConformanceLevel = ConformanceLevel.Fragment,
        MaxCharactersInDocument = PageSource.Largest * 2
    };

    /// <summary>The body of a page from what the editor sent, or a refusal saying it can't be saved.</summary>
    public static string Render(string content)
    {
        var html = new StringBuilder(content.Length + 256);
        try
        {
            using var reader = XmlReader.Create(new StringReader(content), Settings);
            // What each open element was written as, so its end is written to match, or skipped.
            var open = new Stack<string?>();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var empty = reader.IsEmptyElement;
                        var written = Start(reader, reader.LocalName, html);
                        if (empty) End(written, html);
                        else open.Push(written);
                        break;
                    }
                    case XmlNodeType.EndElement:
                        End(open.Pop(), html);
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        html.Append(Escape(reader.Value));
                        break;
                }
            }
        }
        catch (XmlException)
        {
            throw Refused();
        }
        return html.ToString();
    }

    /// <summary>
    /// Writes an element's start, and says what its end is: its own name, nothing for one that has no
    /// end, or nothing for a link left out because where it led isn't allowed, whose text stays.
    /// </summary>
    private static string? Start(XmlReader reader, string name, StringBuilder html)
    {
        if (Plain.Contains(name))
        {
            html.Append('<').Append(name).Append('>');
            return name;
        }
        switch (name)
        {
            case "br":
            case "hr":
                html.Append('<').Append(name).Append('>');
                return null;
            case "ol":
                html.Append("<ol");
                if (Number(reader.GetAttribute("start"), 1, 1_000_000) is { } start && start != 1)
                    html.Append(" start=\"").Append(start.ToString(CultureInfo.InvariantCulture)).Append('"');
                html.Append('>');
                return "ol";
            case "li":
                // A checklist item is written the way an Evernote note writes one: a box ahead of its
                // text, which any browser shows, and which Uncloud reads back as a checklist item. One
                // that's a to-do for a day says which and what goes with it, and one that's done, when
                // (docs/notes.md, To-dos).
                html.Append(reader.GetAttribute("data-checked") switch
                {
                    null => "<li>",
                    "true" => TaskLines.Opening(Marks(reader, done: true)),
                    "false" => TaskLines.Opening(Marks(reader, done: false)),
                    _ => throw Refused()
                });
                return "li";
            case "td":
            case "th":
                html.Append('<').Append(name);
                foreach (var span in new[] { "colspan", "rowspan" })
                    if (Number(reader.GetAttribute(span), 1, 1000) is { } count && count != 1)
                        html.Append(' ').Append(span).Append("=\"").Append(count.ToString(CultureInfo.InvariantCulture)).Append('"');
                // How wide the columns it's over have been made, and all of them together for any browser to go by.
                if (Widths(reader.GetAttribute("data-colwidth"), reader.GetAttribute("colspan")) is { } widths)
                    html.Append(" data-colwidth=\"").Append(string.Join(',', widths.Select(width => width.ToString(CultureInfo.InvariantCulture))))
                        .Append("\" width=\"").Append(widths.Sum().ToString(CultureInfo.InvariantCulture)).Append('"');
                html.Append('>');
                return name;
            case "a":
                if (Link(reader.GetAttribute("href")) is not { } href) return "";
                html.Append("<a href=\"").Append(Escape(href)).Append('"');
                if (!Relative(href)) html.Append(" rel=\"noopener noreferrer\"");
                html.Append('>');
                return "a";
            case "img":
                if (Picture(reader.GetAttribute("src")) is { } src)
                {
                    html.Append("<img src=\"").Append(Escape(src)).Append('"');
                    if (reader.GetAttribute("alt") is { Length: > 0 } alt) html.Append(" alt=\"").Append(Escape(alt)).Append('"');
                    html.Append('>');
                }
                return null;
            default:
                throw Refused();
        }
    }

    private static void End(string? written, StringBuilder html)
    {
        if (written is { Length: > 0 }) html.Append("</").Append(written).Append('>');
    }

    /// <summary>What a checklist line says of itself, each thing as it should be said or the page is refused.</summary>
    private static LineMarks Marks(XmlReader reader, bool done)
    {
        return new LineMarks(done, Said("data-done", TaskLines.Moment), Said("data-day", TaskLines.Day), Word("data-time", TaskLines.Time),
            Word("data-repeat", text => RepeatRule.Of(text)?.Text), Said("data-order", TaskLines.Order),
            Said("data-turn", TaskLines.Day));

        T? Said<T>(string name, Func<string?, T?> read) where T : struct =>
            reader.GetAttribute(name) is { } said ? read(said) ?? throw Refused() : null;
        string? Word(string name, Func<string?, string?> read) =>
            reader.GetAttribute(name) is { } said ? read(said) ?? throw Refused() : null;
    }

    /// <summary>How wide a cell's columns are in pixels, one for each it's over, or null when it doesn't say or says anything else.</summary>
    private static int[]? Widths(string? said, string? colspan)
    {
        if (said is null) return null;
        var widths = said.Split(',').Select(width => Number(width, 1, WidestColumn)).ToArray();
        return widths.Length == (Number(colspan, 1, 1000) ?? 1) && widths.All(width => width is not null)
            ? [.. widths.Select(width => width!.Value)]
            : null;
    }

    /// <summary>Whether a page contains column widths an older editor would leave out of its save.</summary>
    internal static bool HasColumnWidths(string html)
    {
        if (!html.Contains("data-colwidth", StringComparison.OrdinalIgnoreCase)) return false;
        var document = new HtmlParser().ParseDocument(html);
        return document.QuerySelectorAll("td[data-colwidth], th[data-colwidth]").Any(cell =>
            Widths(cell.GetAttribute("data-colwidth"), cell.GetAttribute("colspan")) is not null);
    }

    /// <summary>A whole number in range, or null for anything else.</summary>
    private static int? Number(string? value, int least, int most) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= least && number <= most
            ? number
            : null;

    /// <summary>
    /// Where a link may go: the web, an email address, a phone number, or a path beside the page —
    /// to another page or to one of its files. Spaces and control characters are taken out first,
    /// since browsers ignore them inside a scheme and "java script:" would be read as "javascript:".
    /// </summary>
    internal static string? Link(string? value)
    {
        if (value is null) return null;
        var clean = Squash(value);
        if (Scheme(clean, "http:", "https:", "mailto:", "tel:")) return clean;
        return Relative(clean) ? Tidy(value) : null;
    }

    /// <summary>
    /// Where a picture may come from: a file beside the page, a picture written into the page itself,
    /// or the web. Uncloud never loads one from the web — the app shows a placeholder — but the page
    /// keeps it, so a copy opened in a browser still shows what it always did.
    /// </summary>
    internal static string? Picture(string? value)
    {
        if (value is null) return null;
        var clean = Squash(value);
        if (Scheme(clean, "http:", "https:") || EmbeddedPicture().IsMatch(clean)) return clean;
        return Relative(clean) && !clean.StartsWith('#') ? Tidy(value) : null;
    }

    /// <summary>
    /// A path as a browser reads one: tabs and line breaks taken out, spaces at either end trimmed,
    /// and those inside kept, since a file's name can have them. Any other control character and it
    /// isn't one.
    /// </summary>
    private static string? Tidy(string value)
    {
        var path = value.Replace("\t", "").Replace("\n", "").Replace("\r", "").Trim(' ');
        return path.Length == 0 || path.Any(char.IsControl) ? null : path;
    }

    /// <summary>A path from the page to something beside it, or a place in the page itself: no scheme, never from the top.</summary>
    internal static bool Relative(string clean)
    {
        if (clean.Length == 0 || clean.StartsWith('/') || clean.Contains('\\')) return false;
        var colon = clean.IndexOf(':');
        var stop = clean.IndexOfAny(['/', '?', '#']);
        return colon < 0 || (stop >= 0 && stop < colon);
    }

    private static bool Scheme(string clean, params string[] schemes) =>
        schemes.Any(scheme => clean.StartsWith(scheme, StringComparison.OrdinalIgnoreCase));

    private static string Squash(string value)
    {
        var kept = new StringBuilder(value.Length);
        foreach (var character in value)
            if (character > ' ' && !char.IsControl(character)) kept.Append(character);
        return kept.ToString();
    }

    /// <summary>Escaped for HTML text or a quoted attribute.</summary>
    internal static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private static LibraryException Refused() =>
        new("This page couldn’t be saved because it contains something Uncloud pages don’t support. Copy what you changed, then reload the page.");

    [GeneratedRegex("^data:image/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=]+$", RegexOptions.IgnoreCase)]
    private static partial Regex EmbeddedPicture();
}
