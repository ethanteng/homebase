using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html.Dom;
using Ganss.Xss;

namespace Homebase.Core.Mail;

/// <summary>A message's HTML made safe to show, and the pictures from the internet it asks for, in order.</summary>
/// <param name="Pictures">Each distinct picture from the internet, numbered by its place here, whether or not it's shown.</param>
internal sealed record CleanMail(string Html, IReadOnlyList<string> Pictures);

/// <summary>
/// Somebody else's HTML, written to be shown and to find out when and where it was, cleaned before it's shown: no
/// scripts, forms, frames, objects, media, event handlers or styles from elsewhere. Pictures sent in the message
/// (<c>cid:</c>) come from the copy. Pictures from the internet are left out until the person asks for them, and then
/// come from the host, which fetches them, so a tracking picture learns the host's address at most. Links open on
/// their own, away from the message. Anything given as a place on this host itself is dropped, so a message can't
/// make the app ask the host for anything. The page the web app shows it in has a policy of its own as well, which
/// lets nothing load from anywhere but the host, should anything get past this.
/// </summary>
internal static partial class MailHtml
{
    /// <summary>
    /// The most pictures from the internet one message is shown with. A message that's little but a list of addresses
    /// would otherwise keep the host fetching for as long as its reader has it open; the rest are left out.
    /// </summary>
    public const int MostPictures = 50;

    /// <summary>
    /// What a message is laid out in: the page's own few rules, before the message's. A word too long for its line
    /// breaks, but only where it would otherwise run off the side: breaking anywhere would also let a table squeeze a
    /// column down to a letter a line, which stacks a receipt's amount one figure under another. A message laid out
    /// wider than the frame is shrunk to fit by the app instead.
    /// </summary>
    private const string Head = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><meta name="referrer" content="no-referrer"><style>
        body { margin: 0; padding: 12px; font: 15px/1.45 -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; overflow-wrap: break-word; }
        img { max-width: 100%; height: auto; }
        pre.text { margin: 0; white-space: pre-wrap; font: inherit; }
        </style></head><body>
        """;

    private static readonly string[] Dropped =
    [
        "form", "input", "button", "select", "textarea", "option", "optgroup", "datalist", "keygen", "output",
        "audio", "video", "source", "track",
    ];

    /// <summary>The page to show a message in: its HTML cleaned, or its text as text.</summary>
    /// <param name="parts">Each part the message names by Content-ID, to the number its pictures are served by.</param>
    public static CleanMail Page(long message, string? html, string? text, IReadOnlyDictionary<string, int> parts, bool pictures)
    {
        if (html is null)
            return new CleanMail($"{Head}<pre class=\"text\">{FromText(text ?? "")}</pre></body></html>", []);
        var clean = Clean(message, html, parts, pictures);
        return clean with { Html = $"{Head}{clean.Html}</body></html>" };
    }

    /// <summary>A message's HTML cleaned, without the page around it.</summary>
    public static CleanMail Clean(long message, string html, IReadOnlyDictionary<string, int> parts, bool pictures)
    {
        var found = new List<string>();
        // The sanitizer doesn't say which attribute a URL belongs to. It cleans a link's href before that element's
        // style, so the first time an address is the href, it's the link; a later one, the same address in a style,
        // is something the message loads.
        var linked = new Dictionary<object, string>();
        var sanitizer = new HtmlSanitizer();
        foreach (var tag in Dropped) sanitizer.AllowedTags.Remove(tag);
        // Newsletters are laid out with style sheets of their own; what's in them is cleaned as styles are.
        sanitizer.AllowedTags.Add("style");
        // A link that tells somebody else it was followed.
        sanitizer.AllowedAttributes.Remove("ping");
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("cid");
        sanitizer.AllowedSchemes.Add("data");
        sanitizer.FilterUrl += (_, e) =>
        {
            var original = e.OriginalUrl.Trim();
            var href = e.Tag.GetAttribute("href")?.Trim();
            var link = e.Tag is IHtmlAnchorElement or IHtmlAreaElement && href is not null
                && string.Equals(href, original, StringComparison.Ordinal)
                && linked.TryAdd(e.Tag, original);
            e.SanitizedUrl = link ? Link(e.SanitizedUrl) : Resource(message, e.SanitizedUrl, e.Tag is IHtmlImageElement, parts, pictures, found);
        };
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is IHtmlAnchorElement anchor && anchor.HasAttribute("href"))
            {
                anchor.SetAttribute("target", "_blank");
                anchor.SetAttribute("rel", "noopener noreferrer");
            }
        };
        return new CleanMail(sanitizer.Sanitize(html), found);
    }

    /// <summary>A link: to the web, or to write to somebody. Nothing relative, which would lead into the host.</summary>
    private static string? Link(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? url : null;

    /// <summary>
    /// Something the message loads: a picture of its own, by Content-ID; a picture written into it, for an
    /// <c>img</c>; or a picture from the internet, counted, and shown only as the host's own copy, when asked for.
    /// </summary>
    private static string? Resource(long message, string? url, bool image, IReadOnlyDictionary<string, int> parts, bool pictures,
        List<string> found)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        switch (uri.Scheme)
        {
            case "cid":
                var id = WebUtility.UrlDecode(url[4..]).Trim().TrimStart('<').TrimEnd('>');
                return parts.TryGetValue(id, out var part) ? $"/api/mail/messages/{message}/attachments/{part}" : null;
            case "data":
                return image && url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? url : null;
            case "http" or "https":
                var number = found.IndexOf(url);
                if (number < 0)
                {
                    if (found.Count >= MostPictures) return null;
                    number = found.Count;
                    found.Add(url);
                }
                return pictures ? $"/api/mail/messages/{message}/pictures/{number}" : null;
            default:
                return null;
        }
    }

    /// <summary>Plain text as HTML: every character as it is, and addresses on the web as links.</summary>
    internal static string FromText(string text)
    {
        var html = new StringBuilder();
        var at = 0;
        foreach (Match match in WebAddress().Matches(text))
        {
            // A sentence's full stop or closing bracket after an address isn't part of it.
            var address = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '\'', '"');
            html.Append(WebUtility.HtmlEncode(text[at..match.Index]));
            html.Append($"<a href=\"{WebUtility.HtmlEncode(address)}\" target=\"_blank\" rel=\"noopener noreferrer\">")
                .Append(WebUtility.HtmlEncode(address)).Append("</a>");
            at = match.Index + address.Length;
        }
        html.Append(WebUtility.HtmlEncode(text[at..]));
        return html.ToString();
    }

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
