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
    /// <summary>What Evernote's notes look like, with a checklist item's box set in front of its text.</summary>
    private static readonly string Css = EvernotePage.Css + "li.task{list-style:none}li.task>input{margin:0 .45em 0 -1.35em}";

    /// <param name="body">The page's content, from <see cref="PageMarkup.Render"/>.</param>
    /// <param name="before">The page as it was, whose dates and tags it keeps.</param>
    /// <param name="name">The page's file name, its title when it has no heading.</param>
    public static string Write(string body, string before, string name, DateTimeOffset now)
    {
        var head = PageSource.Head(before);
        var page = new StringBuilder(body.Length + 2048)
            .Append("<!doctype html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(PageSource.Policy).Append("\">\n")
            .Append("<meta name=\"referrer\" content=\"no-referrer\">\n")
            .Append("<meta name=\"generator\" content=\"").Append(PageSource.Generator).Append("\">\n");
        if (Meta(head, "created") is { } created) page.Append("<meta name=\"created\" content=\"").Append(created).Append("\">\n");
        page.Append("<meta name=\"updated\" content=\"")
            .Append(now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("\">\n");
        if (Meta(head, "keywords") is { } keywords) page.Append("<meta name=\"keywords\" content=\"").Append(keywords).Append("\">\n");
        page.Append("<title>").Append(PageMarkup.Escape(Title(body) ?? Path.GetFileNameWithoutExtension(name))).Append("</title>\n")
            .Append("<style>").Append(Css).Append("</style>\n</head>\n<body>\n<article class=\"page\">\n")
            .Append(body)
            .Append("\n</article>\n</body>\n</html>\n");
        return page.ToString();
    }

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
