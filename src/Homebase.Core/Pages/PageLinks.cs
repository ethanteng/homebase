using System.Web;
using Homebase.Core.Notes;

namespace Homebase.Core.Pages;

/// <summary>
/// Where the links in a page lead among its owner's files. A link is a path beside the page, as a page from Notion has, or
/// the address something opens at in Uncloud's own web app, which is what somebody copies and what a connected app gives
/// (docs/connected-apps.md). Either says where a thing is in the folder of whoever wrote it, so it means nothing in anybody
/// else's: whoever the page is shared with has to be led from there to what they have of it. Nothing here says they may go.
/// </summary>
public static class PageLinks
{
    /// <summary>Every address a page links to, each once, in the order they come in it.</summary>
    public static IReadOnlyList<string> In(string html) => !html.Contains("href", StringComparison.OrdinalIgnoreCase) ? []
        : PageMarks.Read(html).Where(mark => mark is { Kind: PageMarkKind.Start, Name: "a" }).SelectMany(mark => PageMarks.Attributes(html, mark))
            .Where(attribute => attribute.Name == "href").Select(attribute => attribute.Value).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>Whether a link is to somewhere that isn't this Uncloud, however much like an address in it that is.</summary>
    public static bool IsWeb(string? href, Func<string, bool> isHere) => PageMarkup.Link(href) is { } link && !PageMarkup.Relative(link)
        && !(Uri.TryCreate(link, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" && isHere(address.Host));

    /// <summary>
    /// The path in its owner's folder that a link in a page leads to, or null when it leads anywhere else: to the web, to
    /// somebody else's files, or to a place in the page. Whether anything's there is for the library to say.
    /// </summary>
    /// <param name="page">Where the page is in that folder.</param>
    /// <param name="isHere">Whether a name is one this Uncloud is reached by.</param>
    public static string? Leads(string page, string? href, Func<string, bool> isHere)
    {
        if (PageMarkup.Link(href) is not { } link) return null;
        if (PageMarkup.Relative(link)) return PageSource.Resolve(page, link);
        if (!Uri.TryCreate(link, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") || !isHere(address.Host)) return null;
        return Plain(address.AbsolutePath switch
        {
            // A note, a file or a folder opened in the web app, which keeps what it is after the hash.
            "/" when address.Query is "" or "?note" or "?note=" or "?file" or "?file=" => Unescaped(address.Fragment.TrimStart('#')),
            // A file opened on its own, whose address is what a browser shows then.
            "/api/files/file" or "/api/files/download" => HttpUtility.ParseQueryString(address.Query)["path"],
            _ => null
        });
    }

    private static string? Unescaped(string text)
    {
        try { return Uri.UnescapeDataString(text); }
        catch (UriFormatException) { return null; }
    }

    /// <summary>
    /// A path somebody could have browsed to in their own files. What other people share with them has an address that
    /// starts with a dot, as hidden names do, and isn't theirs to lead anybody to.
    /// </summary>
    private static string? Plain(string? path)
    {
        var parts = (path ?? "").Trim('/').Split('/');
        return parts.Any(part => part.Length == 0 || part.StartsWith('.') || part.Contains('\\') || part.Any(char.IsControl))
            ? null : string.Join('/', parts);
    }
}
