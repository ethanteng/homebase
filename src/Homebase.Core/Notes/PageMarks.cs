using System.Net;

namespace Homebase.Core.Notes;

internal enum PageMarkKind { Text, Start, End }

/// <summary>A run of text or a tag in a page, by where it is in the page's markup.</summary>
/// <param name="Name">A tag's name, in lowercase; empty for text.</param>
/// <param name="At">Where it starts.</param>
/// <param name="End">Just past where it ends.</param>
internal readonly record struct PageMark(PageMarkKind Kind, string Name, int At, int End)
{
    public bool Opens(string name) => Kind == PageMarkKind.Start && Name == name;
    public bool Closes(string name) => Kind == PageMarkKind.End && Name == name;
}

/// <summary>An attribute of a tag: what it says, and where that is in the markup, without its quotes.</summary>
internal readonly record struct PageAttribute(string Name, string Value, int At, int End);

/// <summary>
/// A page's markup gone through from start to end, for what it says and for changing a small part of it
/// where it is. Nothing is shown from this, so it only has to read a page as a browser mostly would: pages
/// Uncloud wrote are read exactly, and one from anywhere else is at worst listed under odd words. It never
/// goes back over what it has read, however a page is written, so reading one takes time in step with its
/// length.
/// </summary>
internal static class PageMarks
{
    /// <summary>What's in these isn't words, up to their own end tag.</summary>
    private static readonly HashSet<string> Raw = new(StringComparer.Ordinal)
    {
        "script", "style", "xmp", "iframe", "noembed", "noframes"
    };

    /// <summary>What's in these is words, whatever tags it seems to hold.</summary>
    private static readonly HashSet<string> OnlyText = new(StringComparer.Ordinal) { "title", "textarea" };

    public static IEnumerable<PageMark> Read(string html)
    {
        var at = 0;
        while (at < html.Length)
        {
            var open = NextTag(html, at);
            if (open > at) yield return new PageMark(PageMarkKind.Text, "", at, open);
            if (open >= html.Length) yield break;

            if (html[open + 1] is '!' or '?')
            {
                var comment = string.CompareOrdinal(html, open, "<!--", 0, 4) == 0;
                var close = comment
                    ? html.IndexOf("-->", open + 4, StringComparison.Ordinal)
                    : html.IndexOf('>', open + 2);
                if (close < 0) yield break;
                at = close + (comment ? 3 : 1);
                continue;
            }

            var ending = html[open + 1] == '/';
            var from = open + (ending ? 2 : 1);
            var to = from;
            while (to < html.Length && !char.IsWhiteSpace(html[to]) && html[to] is not ('>' or '/')) to++;
            var name = html[from..to].ToLowerInvariant();
            var end = TagEnd(html, to);
            if (end < 0) yield break;
            yield return new PageMark(ending ? PageMarkKind.End : PageMarkKind.Start, name, open, end);
            at = end;
            if (ending || !(Raw.Contains(name) || OnlyText.Contains(name))) continue;

            var finish = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
            if (finish < 0) finish = html.Length;
            if (OnlyText.Contains(name) && finish > at) yield return new PageMark(PageMarkKind.Text, "", at, finish);
            at = finish;
        }
    }

    /// <summary>A tag's attributes, the first of each name, as a browser takes them.</summary>
    public static List<PageAttribute> Attributes(string html, PageMark tag)
    {
        var attributes = new List<PageAttribute>();
        var named = new HashSet<string>(StringComparer.Ordinal);
        var at = tag.At + 1 + tag.Name.Length;
        var end = tag.End - 1;
        while (at < end)
        {
            while (at < end && (char.IsWhiteSpace(html[at]) || html[at] == '/')) at++;
            var from = at;
            while (at < end && !char.IsWhiteSpace(html[at]) && html[at] is not ('=' or '/')) at++;
            if (at == from) { at++; continue; }
            var name = html[from..at].ToLowerInvariant();
            while (at < end && char.IsWhiteSpace(html[at])) at++;
            int valueAt = at, valueEnd = at;
            if (at < end && html[at] == '=')
            {
                at++;
                while (at < end && char.IsWhiteSpace(html[at])) at++;
                if (at < end && html[at] is '"' or '\'')
                {
                    var quote = html[at];
                    valueAt = at + 1;
                    valueEnd = html.IndexOf(quote, valueAt, end - valueAt);
                    if (valueEnd < 0) valueEnd = end;
                    at = valueEnd + 1;
                }
                else
                {
                    valueAt = at;
                    while (at < end && !char.IsWhiteSpace(html[at])) at++;
                    valueEnd = at;
                }
            }
            if (named.Add(name))
                attributes.Add(new PageAttribute(name, WebUtility.HtmlDecode(html[valueAt..valueEnd]), valueAt, valueEnd));
        }
        return attributes;
    }

    public static string? Value(this List<PageAttribute> attributes, string name)
    {
        foreach (var attribute in attributes)
            if (attribute.Name == name) return attribute.Value;
        return null;
    }

    /// <summary>Where the next tag starts, or the end of the page. A “&lt;” that starts no tag is only a character.</summary>
    private static int NextTag(string html, int at)
    {
        while (true)
        {
            var open = html.IndexOf('<', at);
            if (open < 0 || open + 1 >= html.Length) return html.Length;
            var next = html[open + 1];
            if (char.IsAsciiLetter(next) || next is '!' or '?'
                || (next == '/' && open + 2 < html.Length && char.IsAsciiLetter(html[open + 2]))) return open;
            at = open + 1;
        }
    }

    /// <summary>Just past a tag's “&gt;”, which a quoted attribute can hold without ending it; -1 when it never ends.</summary>
    private static int TagEnd(string html, int at)
    {
        var afterEquals = false;
        while (at < html.Length)
        {
            var character = html[at];
            if (character == '>') return at + 1;
            if (afterEquals && (character is '"' or '\''))
            {
                var close = html.IndexOf(character, at + 1);
                if (close < 0) return -1;
                at = close + 1;
                afterEquals = false;
                continue;
            }
            if (!char.IsWhiteSpace(character)) afterEquals = character == '=';
            at++;
        }
        return -1;
    }
}
