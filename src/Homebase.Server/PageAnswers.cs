using Homebase.Core.Pages;
using Homebase.Core.Sharing;

namespace Homebase.Server;

/// <summary>What the routes that show and save pages have in common: a person's own, a link's, and those people here share.</summary>
internal static class PageAnswers
{
    public static string Kind(PageKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>An editor left open asks now and then whether its page is still the version it has (docs/notes.md, Saving as it's typed).</summary>
    public static bool AlreadyHas(HttpContext context, string tag) =>
        context.Request.Headers.IfNoneMatch.Any(held => held is not null && held.Split(',', StringSplitOptions.TrimEntries)
            // Marked weak by a proxy that squeezed it on the way, it's the same page.
            .Any(one => (one.StartsWith("W/", StringComparison.Ordinal) ? one[2..] : one) == tag));

    private const string Editable = "-edit\"";

    /// <summary>
    /// A page's version for somebody it's shared with. What they can do with it is part of it, since that can change without
    /// the page changing.
    /// </summary>
    public static string SharedTag(string tag, bool editable) => tag[..^1] + (editable ? Editable : "-read\"");

    /// <summary>The page's own version, from what an editor says it has: one it was shown, or one a save of its answered with.</summary>
    public static string OwnTag(string tag) => tag.EndsWith(Editable, StringComparison.Ordinal) ? tag[..^Editable.Length] + '"' : tag;

    /// <summary>
    /// A comment as somebody reading it sees it. Never where the file is in its owner's folder, nor which link it came by,
    /// nor anything that tells one browser from another: only whether it's theirs.
    /// </summary>
    public static object Comment(ShareComment comment, bool mine) => new
    {
        comment.Id,
        comment.ReplyTo,
        comment.Author,
        comment.ByOwner,
        // Somebody here, under the name of their account, rather than whoever a link was sent to.
        comment.ByPerson,
        mine,
        comment.Body,
        comment.Quote,
        comment.Prefix,
        comment.Suffix,
        comment.ResolvedAt,
        comment.ResolvedBy,
        comment.CreatedAt
    };
}
