using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Providers;

namespace Homebase.Core.Pages;

/// <summary>
/// A page as Uncloud's editor saves it: a whole web page that opens in any browser on its own, like
/// the notes Uncloud makes from Evernote, saying it's Uncloud's so it can be edited again, and saying
/// to the browser that nothing in it may run.
/// </summary>
public static partial class PageDocument
{
    /// <summary>
    /// What Evernote's notes look like, with a checklist item's box set in front of its text, on the same line, and its
    /// day at the end of it: made from the line, which is what says it.
    /// </summary>
    private static readonly string Css = EvernotePage.Css
        + "li.task{list-style:none}li.task>input{margin:0 .45em 0 -1.35em}li.task>input+p{display:inline}"
        + "li.task[data-day]::before{content:attr(data-day);float:right;margin:.15em 0 0 .75em;padding:.05em .6em;border-radius:1em;"
        + "background:#eaeef3;color:#4f5766;font-size:.8em;white-space:nowrap}"
        + "li.task[data-time]::before{content:attr(data-day) ' 'attr(data-time)}";

    /// <summary>
    /// What somebody has said of a page, apart from what's in it, which it keeps in its head as everything else about it
    /// is kept in it: a note they've made a favorite; a to-do list they've archived; and where a list is among the others.
    /// </summary>
    internal const string Favorite = "favorite", Archived = "archived", Place = "place";
    private static readonly string[] Labels = [Favorite, Archived, Place];

    /// <param name="body">The page's content, from <see cref="PageMarkup.Render"/>.</param>
    /// <param name="before">The page as it was, whose dates and tags it keeps.</param>
    /// <param name="name">The page's file name, its title when it has no heading.</param>
    /// <param name="created">When it was made, for a page that wasn't there before.</param>
    /// <param name="named">
    /// The name Uncloud gave its file after its title, kept in the page so that a name somebody chose since is never
    /// taken for one of Uncloud's. Not said, the page keeps what it had.
    /// </param>
    /// <param name="copied">Whether this is another page beside the one before, which isn't a favorite because that one is.</param>
    public static string Write(
        string body, string before, string name, DateTimeOffset now, DateTimeOffset? created = null, string? named = null, bool copied = false)
    {
        var head = PageSource.Head(before);
        var page = new StringBuilder(body.Length + 2048)
            .Append("<!doctype html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(PageSource.Policy).Append("\">\n")
            .Append("<meta name=\"referrer\" content=\"no-referrer\">\n")
            .Append("<meta name=\"generator\" content=\"").Append(PageSource.Generator).Append("\">\n");
        if ((created is { } made ? Moment(made) : Meta(head, "created")) is { } since)
            page.Append("<meta name=\"created\" content=\"").Append(since).Append("\">\n");
        page.Append("<meta name=\"updated\" content=\"").Append(Moment(now)).Append("\">\n");
        if (Meta(head, "keywords") is { } keywords) page.Append("<meta name=\"keywords\" content=\"").Append(keywords).Append("\">\n");
        if ((named is null ? Meta(head, "filename") : PageMarkup.Escape(named)) is { } filename)
            page.Append("<meta name=\"filename\" content=\"").Append(filename).Append("\">\n");
        foreach (var label in Labels)
            if (!copied && Meta(head, label) is { } said) page.Append(Label(label, said));
        page.Append("<title>").Append(PageMarkup.Escape(Title(body) ?? Path.GetFileNameWithoutExtension(name))).Append("</title>\n")
            .Append("<style>").Append(Css).Append("</style>\n</head>\n<body>\n<article class=\"page\">\n")
            .Append(body)
            .Append("\n</article>\n</body>\n</html>\n");
        return page.ToString();
    }

    /// <summary>What a meta tag in a page's head says, or null when it has none of that name.</summary>
    internal static string? Said(string head, string name) =>
        Meta(head, name) is { } content ? WebUtility.HtmlDecode(content) : null;

    /// <summary>A page with the name Uncloud has given its file said in its head, in place of the one it had.</summary>
    internal static string Renamed(string page, string named)
    {
        var head = PageSource.Head(page);
        foreach (Match tag in MetaTag().Matches(head))
            if (tag.Groups[1].Value.Equals("filename", StringComparison.OrdinalIgnoreCase))
                return string.Concat(page.AsSpan(0, tag.Groups[2].Index), PageMarkup.Escape(named),
                    page.AsSpan(tag.Groups[2].Index + tag.Groups[2].Length));
        return page;
    }

    /// <summary>
    /// A page with one of these said of it in its head, or no longer said, and nothing else in it changed. As it was when
    /// it has no head to say it in, as no page Uncloud lets anybody edit is without one.
    /// </summary>
    /// <param name="said">What's said, which holds nothing a page would have to escape, or null for nothing.</param>
    internal static string Labelled(string page, string label, string? said)
    {
        var head = PageSource.Head(page);
        if (Meta(head, label) is { } before)
        {
            if (before == said) return page;
            var there = Label(label, before);
            var at = head.IndexOf(there, StringComparison.Ordinal);
            // Not written by Uncloud, so not Uncloud's to take out.
            if (at < 0) return page;
            return string.Concat(page.AsSpan(0, at), said is null ? "" : Label(label, said), page.AsSpan(at + there.Length));
        }
        return said is null || !page.AsSpan(head.Length).StartsWith("</head>", StringComparison.OrdinalIgnoreCase)
            ? page
            : page.Insert(head.Length, Label(label, said));
    }

    /// <summary>A page without what its owner has made of it, for somebody else to have.</summary>
    public static string Unlabelled(string page) => Labels.Aggregate(page, (now, label) => Labelled(now, label, null));

    private static string Label(string name, string said) => $"<meta name=\"{name}\" content=\"{said}\">\n";

    private static string Moment(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// A meta tag the page had, as written, when it can be carried over: written as it was by Uncloud,
    /// so only text that's already escaped and holds no quote.
    /// </summary>
    private static string? Meta(string head, string name) =>
        MetaTag().Matches(head).FirstOrDefault(match => match.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
            is { } found && !found.Groups[2].Value.Contains('<')
            ? found.Groups[2].Value
            : null;

    /// <summary>The words of the page's first heading, or null when it has none with any.</summary>
    private static string? Title(string body)
    {
        var heading = FirstHeading().Match(body);
        if (!heading.Success) return null;
        var text = WebUtility.HtmlDecode(AnyTag().Replace(heading.Groups[1].Value, "")).Trim();
        return text.Length == 0 ? null : Regex.Replace(text, @"\s+", " ");
    }

    [GeneratedRegex(@"<meta\s+name\s*=\s*""([a-z]+)""\s+content\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTag();

    [GeneratedRegex("<h[1-3]>(.*?)</h[1-3]>", RegexOptions.Singleline)]
    private static partial Regex FirstHeading();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex AnyTag();
}
