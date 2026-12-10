using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using MimeKit;

namespace Homebase.Core.Mail;

/// <summary>A picture in a signature: kept beside the copy, by its id, and shown this many pixels wide.</summary>
public sealed record MailSignaturePicture(string Id, int Width, string Alt);

/// <summary>
/// What goes below a message written from one address (docs/mail.md, Signatures): as HTML, with bold, italics, links
/// and pictures kept beside the copy; as text; and whether replies and forwards get it too, as new messages always do.
/// Empty, for an alias that has none although its account does.
/// </summary>
public sealed record MailSignature(string Html, string Text, bool Replies, IReadOnlyList<MailSignaturePicture> Pictures)
{
    public bool Empty => Text.Length == 0 && Pictures.Count == 0;
}

/// <summary>
/// Signatures as they're kept and sent. What an app gives is cleaned down to what a signature can hold, so nothing
/// else is ever kept or sent from one; pictures are named by their place on the host, which only the person's own
/// pictures answer to, and go inside each message as it's sent, never as a link to the host.
/// </summary>
public static partial class MailSignatures
{
    /// <summary>More than any signature needs, and small enough to go with every message.</summary>
    public const int LongestHtml = 20_000;

    public const int MostPictures = 5;

    /// <summary>The largest picture kept: it goes inside every message it signs.</summary>
    public const long LargestPicture = 512 * 1024;

    public const int WidestPicture = 600;

    public const int LongestAlt = 200;

    private static readonly string[] Tags = ["p", "div", "br", "strong", "b", "em", "i", "a", "img"];

    /// <summary>The place an app shows a picture of the person's own from, which is also how a signature names it.</summary>
    public static string PictureUrl(string id) => $"/api/mail/pictures/{id}";

    /// <summary>
    /// A signature from what an app wrote as HTML: only paragraphs, lines, bold, italics, links to the web or to write to
    /// somebody, and pictures of the person's own that <paramref name="exists"/> finds, at most five.
    /// </summary>
    public static MailSignature FromHtml(string? html, bool replies, Func<string, bool> exists)
    {
        if ((html ?? "").Length > LongestHtml)
            throw new LibraryException("That signature is too long. Make it shorter.", "too_large");
        var document = Parse(Sanitize(html ?? ""));
        var pictures = new List<MailSignaturePicture>();
        foreach (var image in document.Body!.QuerySelectorAll("img").ToList())
        {
            var id = PictureId(image.GetAttribute("src"));
            if (id is null || !exists(id) || pictures.Count >= MostPictures)
            {
                image.Remove();
                continue;
            }
            var picture = new MailSignaturePicture(id, WidthOf(image.GetAttribute("width")), AltOf(image.GetAttribute("alt")));
            Write(image, picture);
            pictures.Add(picture);
        }
        foreach (var link in document.Body.QuerySelectorAll("a").ToList())
            if (!IsLink(link.GetAttribute("href"))) link.RemoveAttribute("href");
        var text = TextOf(document.Body.InnerHtml);
        return pictures.Count == 0 && text.Length == 0
            ? new MailSignature("", "", replies, [])
            : new MailSignature(document.Body.InnerHtml, text, replies, pictures);
    }

    /// <summary>
    /// A signature from what the iPhone app writes: plain words, and pictures below them. Words left as they were keep
    /// what they were written with in the web app, bold and links, and pictures still in the same order stay where they
    /// were, only resized or described afresh.
    /// </summary>
    public static MailSignature FromText(MailSignature? current, string? text, IReadOnlyList<MailSignaturePicture> pictures, bool replies,
        Func<string, bool> exists)
    {
        var words = Lines(text ?? "");
        var given = pictures.Where(picture => PictureId(PictureUrl(picture.Id ?? "")) is not null && exists(picture.Id!))
            .Take(MostPictures).Select(picture => picture with { Width = Clamp(picture.Width), Alt = AltOf(picture.Alt) })
            .ToList();
        if (current is not null && current.Text == words)
        {
            var document = Parse(current.Html);
            var images = document.Body!.QuerySelectorAll("img").ToList();
            if (images.Select(image => PictureId(image.GetAttribute("src"))).SequenceEqual(given.Select(picture => (string?)picture.Id)))
                foreach (var (image, picture) in images.Zip(given)) Write(image, picture);
            else
            {
                foreach (var image in images)
                {
                    var holder = image.ParentElement;
                    image.Remove();
                    if (holder is not null && holder != document.Body && holder.TextContent.Trim().Length == 0
                        && holder.QuerySelector("img") is null)
                        holder.Remove();
                }
                foreach (var picture in given) document.Body.AppendChild(Paragraph(document, picture));
            }
            return FromHtml(document.Body.InnerHtml, replies, exists);
        }
        // Lines, as the web app writes a signature: one paragraph, a break between, which mail apps don't space apart.
        var html = (words.Length == 0 ? "" : $"<p>{string.Join("<br>", words.Split('\n').Select(WebUtility.HtmlEncode))}</p>")
                   + string.Concat(given.Select(picture =>
                       $"<p><img src=\"{PictureUrl(picture.Id)}\" width=\"{picture.Width}\" alt=\"{WebUtility.HtmlEncode(picture.Alt)}\"></p>"));
        return FromHtml(html, replies, exists);
    }

    /// <summary>The pictures a message's or a signature's HTML names, by id.</summary>
    public static IEnumerable<string> PicturesIn(string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains("/api/mail/pictures/", StringComparison.Ordinal)) yield break;
        foreach (Match match in PictureSource().Matches(html)) yield return match.Groups[1].Value;
    }

    /// <summary>
    /// A message's HTML with the person's own pictures in it, as the message carries them: each one once, beside the
    /// HTML, named by a Content-ID. One that isn't kept any more is left out.
    /// </summary>
    internal static string? Embed(string? html, Func<string, (string Path, string Type)?> picture, BodyBuilder body, string domain)
    {
        if (html is null || !PicturesIn(html).Any()) return html;
        var document = Parse(html);
        var carried = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in document.Body!.QuerySelectorAll("img").ToList())
        {
            if (PictureId(image.GetAttribute("src")) is not { } id) continue;
            if (!carried.TryGetValue(id, out var contentId))
            {
                if (picture(id) is not { } kept)
                {
                    image.Remove();
                    continue;
                }
                var resource = body.LinkedResources.Add($"{id}{Extension(kept.Type)}", File.ReadAllBytes(kept.Path), ContentType.Parse(kept.Type));
                contentId = resource.ContentId = MimeKit.Utils.MimeUtils.GenerateMessageId(domain);
                carried[id] = contentId;
            }
            image.SetAttribute("src", $"cid:{contentId}");
        }
        return document.Body.InnerHtml;
    }

    /// <summary>A picture's type from its first bytes: PNG, JPEG or GIF, which every mail app shows, or null.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> start) => start switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        _ => null,
    };

    public static string Extension(string type) => type switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        _ => ".gif",
    };

    /// <summary>The signature's words as the text part has them: a line each, and no gaps.</summary>
    private static string TextOf(string html) => Lines(MailText.LinesFromHtml(html) ?? "");

    private static string Lines(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0));

    /// <summary>The pictures a signature kept here shows, in order.</summary>
    internal static IReadOnlyList<MailSignaturePicture> PicturesOf(string html) =>
        [.. Parse(html).Body!.QuerySelectorAll("img").Select(image => PictureId(image.GetAttribute("src")) is { } id
                ? new MailSignaturePicture(id, WidthOf(image.GetAttribute("width")), AltOf(image.GetAttribute("alt")))
                : null)
            .OfType<MailSignaturePicture>()];

    /// <summary>Taken out with everything in them: what they hold isn't words to keep.</summary>
    private const string Unread = "script, style, template, noscript, iframe, object, embed, head, title, textarea, select, svg, math";

    private static string Sanitize(string html)
    {
        var document = Parse(html);
        foreach (var element in document.QuerySelectorAll(Unread).ToList()) element.Remove();
        // Anything else that can't be in a signature gives up its words to the paragraph it's in.
        var sanitizer = new HtmlSanitizer { KeepChildNodes = true };
        sanitizer.AllowedTags.Clear();
        foreach (var tag in Tags) sanitizer.AllowedTags.Add(tag);
        sanitizer.AllowedAttributes.Clear();
        foreach (var attribute in (string[])["href", "src", "alt", "width"]) sanitizer.AllowedAttributes.Add(attribute);
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedAtRules.Clear();
        sanitizer.AllowedClasses.Clear();
        sanitizer.AllowedSchemes.Clear();
        foreach (var scheme in (string[])["http", "https", "mailto"]) sanitizer.AllowedSchemes.Add(scheme);
        // A picture is named by its place on the host, and only that; a link goes to the web or to an address.
        sanitizer.FilterUrl += (_, e) =>
            e.SanitizedUrl = e.Tag is IHtmlImageElement
                ? PictureId(e.OriginalUrl) is null ? null : e.OriginalUrl.Trim()
                : IsLink(e.OriginalUrl) ? e.OriginalUrl.Trim() : null;
        return sanitizer.Sanitize(document.Body!.InnerHtml);
    }

    private static IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument($"<!DOCTYPE html><html><body>{html}</body></html>");

    private static IElement Paragraph(IDocument document, MailSignaturePicture picture)
    {
        var paragraph = document.CreateElement("p");
        var image = document.CreateElement("img");
        image.SetAttribute("src", PictureUrl(picture.Id));
        Write(image, picture);
        paragraph.AppendChild(image);
        return paragraph;
    }

    private static void Write(IElement image, MailSignaturePicture picture)
    {
        image.SetAttribute("width", picture.Width.ToString(CultureInfo.InvariantCulture));
        image.SetAttribute("alt", picture.Alt);
    }

    private static string? PictureId(string? source) =>
        source is not null && PictureSource().Match(source.Trim()) is { Success: true } match && match.Length == source.Trim().Length
            ? match.Groups[1].Value
            : null;

    private static bool IsLink(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

    /// <summary>As wide as it was asked to be, from a little to <see cref="WidestPicture"/>; 200 when it doesn't say.</summary>
    private static int WidthOf(string? width) =>
        int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) ? Clamp(pixels) : 200;

    private static int Clamp(int pixels) => pixels <= 0 ? 200 : Math.Clamp(pixels, 16, WidestPicture);

    private static string AltOf(string? alt)
    {
        var plain = new string([.. (alt ?? "").Where(character => !char.IsControl(character))]).Trim();
        return plain.Length > LongestAlt ? plain[..LongestAlt] : plain;
    }

    [GeneratedRegex("/api/mail/pictures/([0-9a-f]{32})")]
    private static partial Regex PictureSource();
}

/// <summary>Each address's signature, in the control database beside its account. An alias's goes when it does.</summary>
public sealed partial class MailAccountStore
{
    /// <summary>This person's signatures, by account, then by address.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, MailSignature>> SignaturesFor(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT account_id, address, html, text, replies FROM mail_signatures
            WHERE account_id IN (SELECT id FROM mail_accounts WHERE user_id = $user)
            """;
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        var signatures = new Dictionary<string, Dictionary<string, MailSignature>>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (!signatures.TryGetValue(reader.GetString(0), out var account))
                signatures[reader.GetString(0)] = account = new Dictionary<string, MailSignature>(StringComparer.OrdinalIgnoreCase);
            var html = reader.GetString(2);
            account[reader.GetString(1)] = new MailSignature(html, reader.GetString(3), reader.GetInt64(4) != 0,
                MailSignatures.PicturesOf(html));
        }
        return signatures;
    }

    /// <summary>One account's signatures, by address.</summary>
    public IReadOnlyDictionary<string, MailSignature> Signatures(MailAccount account) =>
        SignaturesFor(account.UserId).GetValueOrDefault(account.Id) ?? new Dictionary<string, MailSignature>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Keeps the signature for one of the account's addresses. For its own address an empty one is none; for an alias,
    /// it's none although the account has one.
    /// </summary>
    public void SetSignature(MailAccount account, string address, MailSignature signature, DateTimeOffset now)
    {
        var plain = Owned(account, address);
        if (signature.Empty && plain.Equals(account.Address, StringComparison.OrdinalIgnoreCase))
        {
            RemoveSignature(account, plain);
            return;
        }
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO mail_signatures(account_id, address, html, text, replies, saved_at)
            VALUES ($account, $address, $html, $text, $replies, $saved)
            ON CONFLICT(account_id, address) DO UPDATE SET html = $html, text = $text, replies = $replies, saved_at = $saved
            """;
        command.Parameters.AddWithValue("$account", account.Id);
        command.Parameters.AddWithValue("$address", plain);
        command.Parameters.AddWithValue("$html", signature.Html);
        command.Parameters.AddWithValue("$text", signature.Text);
        command.Parameters.AddWithValue("$replies", signature.Replies ? 1 : 0);
        command.Parameters.AddWithValue("$saved", now.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>The account's own address goes without one; an alias goes back to the account's.</summary>
    public void RemoveSignature(MailAccount account, string address)
    {
        var plain = Owned(account, address);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM mail_signatures WHERE account_id = $account AND address = $address";
        command.Parameters.AddWithValue("$account", account.Id);
        command.Parameters.AddWithValue("$address", plain);
        command.ExecuteNonQuery();
    }

    /// <summary>The account's own address, or one of its aliases, as it's kept.</summary>
    private string Owned(MailAccount account, string address)
    {
        var plain = (address ?? "").Trim();
        if (plain.Equals(account.Address, StringComparison.OrdinalIgnoreCase)) return account.Address;
        return Alias(account.Id, plain)?.Address ?? throw new LibraryException("That account doesn’t send as that address.", "not_found");
    }
}

/// <summary>A picture kept for a signature.</summary>
public sealed record MailSignatureFile(string Id, string Type, long Size);

/// <summary>Pictures for signatures, beside the copy, kept as long as a signature or a draft names them.</summary>
public sealed partial class MailStore
{
    public const string PicturesName = "pictures";

    /// <summary>Keeps a picture: a PNG, JPEG or GIF of up to <paramref name="most"/> bytes, within the room left.</summary>
    public async Task<MailSignatureFile> SavePictureAsync(Stream content, long most, Func<string, StorageReport?> space,
        CancellationToken cancellationToken)
    {
        using var held = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (held.Length + read > most)
                throw new LibraryException($"That picture is bigger than {Storage.Describe(most)}. Choose a smaller one.", "too_large");
            held.Write(buffer, 0, read);
        }
        var type = MailSignatures.TypeOf(held.GetBuffer().AsSpan(0, (int)held.Length))
                   ?? throw new LibraryException("Choose a PNG, JPEG or GIF picture.", "invalid");
        var directory = Pictures();
        if (Storage.Room(space(directory)?.FreeBytes) is { } room && held.Length > room)
            throw new LibraryException("There isn’t room on your Uncloud drive for that picture.", "unavailable");
        var id = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var path = Path.Combine(directory, id + MailSignatures.Extension(type));
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await file.WriteAsync(held.GetBuffer().AsMemory(0, (int)held.Length), cancellationToken);
        return new MailSignatureFile(id, type, held.Length);
    }

    /// <summary>A picture kept for a signature, or null for one that isn't.</summary>
    public (string Path, string Type)? Picture(string id)
    {
        if (!UploadId().IsMatch(id)) return null;
        var directory = Path.Combine(_root, PicturesName);
        if (!Directory.Exists(directory)) return null;
        PathPolicy.RejectLink(directory);
        foreach (var type in (string[])["image/png", "image/jpeg", "image/gif"])
        {
            var path = Path.Combine(directory, id + MailSignatures.Extension(type));
            if (!File.Exists(path)) continue;
            PathPolicy.RejectLink(path);
            return (path, type);
        }
        return null;
    }

    /// <summary>The pictures the drafts kept here name.</summary>
    internal HashSet<string> KeptPictures() =>
        [.. ReadDrafts().SelectMany(draft => MailSignatures.PicturesIn(draft.Html))];

    /// <summary>Lets go of pictures from before then that neither <paramref name="kept"/> nor a draft names.</summary>
    internal void ForgetPicturesBefore(DateTime before, IReadOnlySet<string> kept)
    {
        var directory = Path.Combine(_root, PicturesName);
        if (!Directory.Exists(directory)) return;
        PathPolicy.RejectLink(directory);
        HashSet<string>? drafts = null;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (File.GetLastWriteTimeUtc(path) >= before) continue;
            var id = Path.GetFileNameWithoutExtension(path);
            if (kept.Contains(id)) continue;
            drafts ??= KeptPictures();
            if (drafts.Contains(id)) continue;
            File.Delete(path);
        }
    }

    private string Pictures()
    {
        var directory = Path.Combine(Prepare(), PicturesName);
        PathPolicy.RejectLink(directory);
        Directory.CreateDirectory(directory);
        return directory;
    }
}
