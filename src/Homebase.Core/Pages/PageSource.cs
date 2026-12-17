using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Homebase.Core.Pages;

/// <summary>Where a page came from, which decides whether Uncloud may change it.</summary>
public enum PageKind
{
    /// <summary>A note Uncloud made from an Evernote export.</summary>
    Evernote,
    /// <summary>A page from a Notion export, as Notion wrote it with Uncloud's policy added.</summary>
    Notion,
    /// <summary>A page saved by Uncloud's own editor.</summary>
    Uncloud,
    /// <summary>A photo album page an export wrote. A newer export rewrites it, so it's never edited.</summary>
    Album,
    /// <summary>Any other web page somebody put in their folder.</summary>
    Other
}

/// <summary>A page as it was read: its text, where it came from, and a tag for exactly these bytes.</summary>
public sealed record PageRead(string Html, PageKind Kind, string Tag)
{
    /// <summary>Whether Uncloud's editor may change it: only the pages Uncloud itself brought in or saved.</summary>
    public bool Editable => PageSource.IsEditable(Kind);
}

/// <summary>
/// Web pages in somebody's folder, read so the app can show them. A page is never sent to a browser
/// as a page: the app is given its text, and shows only what its editor knows how to show, so nothing
/// a page holds can run on Uncloud's address whatever it says it is. What it says it is only decides
/// whether it may be changed.
/// </summary>
public static partial class PageSource
{
    /// <summary>The most a page can be and still be opened here. Anything larger is only downloaded.</summary>
    public const long Largest = 8 * 1024 * 1024;

    /// <summary>The policy every page Uncloud writes carries in its head: nothing in it may run.</summary>
    public const string Policy = "script-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'";

    /// <summary>What the editor says it is, in the pages it saves.</summary>
    public const string Generator = "Uncloud";

    private const string EvernoteGenerator = "Uncloud, from an Evernote export";
    private const string AlbumGenerator = "Uncloud, from an export of ";

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Whether a page from here is one Uncloud's editor may change: one it brought in, or saved.</summary>
    public static bool IsEditable(PageKind kind) => kind is PageKind.Evernote or PageKind.Notion or PageKind.Uncloud;

    /// <summary>Whether a file of this name is a web page.</summary>
    public static bool IsPage(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".html" or ".htm";

    /// <summary>
    /// A page's bytes as text, with where it came from. Text that isn't UTF-8 is refused rather than
    /// guessed at, since a page saved from a wrong guess would lose whatever was guessed wrong.
    /// </summary>
    public static PageRead Read(byte[] bytes)
    {
        if (bytes.LongLength > Largest)
            throw new LibraryException("This page is too long to open here. Download it instead.", "too_large");
        string html;
        try { html = Strict.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            throw new LibraryException("This page can’t be opened here. Download it instead.", "unreadable");
        }
        if (html.StartsWith('﻿')) html = html[1..];
        return new PageRead(html, KindOf(html), Tag(bytes));
    }

    /// <summary>
    /// Where a page came from, from what its head says. The words of a generator are only a label —
    /// anybody can write them — so they decide what may be changed, never what may be shown.
    /// </summary>
    public static PageKind KindOf(string html)
    {
        var head = Head(html);
        var generator = GeneratorMeta().Match(head) is { Success: true } match ? match.Groups[1].Value : null;
        return generator switch
        {
            EvernoteGenerator => PageKind.Evernote,
            Generator => PageKind.Uncloud,
            { } other when other.StartsWith(AlbumGenerator, StringComparison.Ordinal) => PageKind.Album,
            null when head.Contains($"content=\"{Policy}\"", StringComparison.Ordinal) => PageKind.Notion,
            _ => PageKind.Other
        };
    }

    /// <summary>A tag for exactly these bytes, as an HTTP entity tag: the page hasn't changed while it matches.</summary>
    public static string Tag(ReadOnlySpan<byte> bytes) => $"\"{Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}\"";

    /// <summary>
    /// Where a link in a page leads, from the page's own place in the folder, or null when it leads
    /// nowhere a page can reach: out of the folder, to a hidden name, or to anything that isn't a
    /// path beside it. Each part is decoded once, as a browser would.
    /// </summary>
    public static string? Resolve(string pagePath, string? link)
    {
        if (string.IsNullOrEmpty(link)) return null;
        var cut = link.IndexOfAny(['?', '#']);
        var path = cut < 0 ? link : link[..cut];
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\\') || path.Any(char.IsControl)) return null;
        // A colon before the first slash makes it an address with a scheme, not a path.
        var colon = path.IndexOf(':');
        var firstSlash = path.IndexOf('/');
        if (colon >= 0 && (firstSlash < 0 || colon < firstSlash)) return null;

        var parts = new List<string>(pagePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries));
        if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        foreach (var raw in path.Split('/'))
        {
            string part;
            try { part = Uri.UnescapeDataString(raw); }
            catch (UriFormatException) { return null; }
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            if (part.StartsWith('.') || part.Contains('/') || part.Contains('\\') || part.Any(char.IsControl)) return null;
            parts.Add(part);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>
    /// The folders a page keeps its own pictures and files in: “Title files” beside an Evernote note,
    /// and “Title” beside a Notion page. Shared on its own, a page can still show what's in these.
    /// </summary>
    public static IReadOnlyList<string> Companions(string pagePath)
    {
        var path = pagePath.Trim('/');
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? "" : path[..(slash + 1)];
        var stem = Path.GetFileNameWithoutExtension(path[(slash + 1)..]);
        return [folder + stem, folder + stem + " files"];
    }

    /// <summary>
    /// Whether <paramref name="path"/> is inside <paramref name="folder"/>, which it can't be and also be
    /// it. Capitals count: on a drive where “Recipes” and “recipes” are two folders, sharing one must
    /// never reach the other, and on one where they're the same, a path written differently is only
    /// turned away.
    /// </summary>
    public static bool Inside(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>The page's head, or as much of its start as a head could be when it doesn't say where its head ends.</summary>
    internal static string Head(string html)
    {
        var end = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html[..Math.Min(html.Length, 65536)] : html[..end];
    }

    [GeneratedRegex(@"<meta\s+name\s*=\s*""generator""\s+content\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratorMeta();
}
