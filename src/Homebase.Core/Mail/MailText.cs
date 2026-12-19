using System.Net;
using System.Text.RegularExpressions;
using MimeKit;

namespace Homebase.Core.Mail;

/// <summary>A kept message read from its file: its details as the index keeps them, its words, and what it answers.</summary>
/// <param name="Answer">An answer to an invitation in it, as a calendar writes one (iTIP's REPLY), and the address it's from.</param>
internal sealed record MailRead(MessageDetails? Details, string Body, string Attachments, IReadOnlyList<string> References,
    (string Calendar, string? From)? Answer = null);

/// <summary>A kept message read from its file for somebody to read: who, when, its words, and what's attached.</summary>
internal sealed record MailView(
    IReadOnlyList<MailPerson> From,
    IReadOnlyList<MailPerson> To,
    IReadOnlyList<MailPerson> Cc,
    IReadOnlyList<MailPerson> ReplyTo,
    IReadOnlyList<string> DeliveredTo,
    string? Subject,
    DateTimeOffset? Date,
    string Text,
    bool Html,
    IReadOnlyList<MailAttachment> Attachments,
    int Pictures);

/// <summary>What a message says, as plain words for search: its text, or its HTML reduced to text, and its attachments' names.</summary>
internal static partial class MailText
{
    /// <summary>More than enough of any one message to find it by; the file keeps the rest.</summary>
    private const int Longest = 200_000;

    /// <summary>More than anybody reads of one message in a conversation. The file keeps the rest.</summary>
    private const int LongestShown = 500_000;

    /// <summary>A message kept in the copy, read from its file alone.</summary>
    public static async Task<MailRead> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var message = await MimeMessage.LoadAsync(stream, cancellationToken);
            // Zoho's and Proton's newest messages came as HTML with no text beside them, so the HTML is read too.
            var body = message.TextBody ?? FromHtml(message.HtmlBody) ?? "";
            var attachments = string.Join(' ', message.Attachments.Select(NameOf).OfType<string>());
            var sent = message.Headers.Contains(HeaderId.Date) ? message.Date : (DateTimeOffset?)null;
            var details = new MessageDetails(0, message.MessageId, message.InReplyTo, null, null, message.Subject,
                Join(message.From), Join(message.To), sent, sent ?? File.GetLastWriteTimeUtc(path), stream.Length,
                MailKit.MessageFlags.None, null, null, Join(message.Cc));
            return new MailRead(details, body.Length > Longest ? body[..Longest] : body, attachments, [.. message.References], AnswerIn(message));
        }
        catch (FormatException)
        {
            // A message MimeKit can't read is kept as it came all the same; only its words aren't searchable.
            return new MailRead(null, "", "", []);
        }
    }

    /// <summary>
    /// An answer to an invitation, as a mail app sends one when somebody presses Yes, Maybe or No: a calendar part that
    /// says it's a REPLY. Null for any other message, invitations included, and for one the server it came to says isn't
    /// from who it says it's from.
    /// </summary>
    private static (string Calendar, string? From)? AnswerIn(MimeMessage message)
    {
        if (Disowned(message)) return null;
        foreach (var part in message.BodyParts.OfType<TextPart>())
        {
            if (!part.ContentType.IsMimeType("text", "calendar") && !part.ContentType.IsMimeType("application", "ics")) continue;
            var text = part.Text;
            if (text is null || text.Length > 1_000_000) continue;
            var method = part.ContentType.Parameters["method"];
            if (string.Equals(method, "REPLY", StringComparison.OrdinalIgnoreCase)
                || (method is null && text.Contains("METHOD:REPLY", StringComparison.OrdinalIgnoreCase)))
                return (text, message.From.Mailboxes.FirstOrDefault()?.Address);
        }
        return null;
    }

    /// <summary>
    /// Whether the server that took a message in found it isn't from who it says: DMARC failed, or SPF failed and no DKIM
    /// signature passed. Only by the topmost Authentication-Results, which that server added; any below it could have come
    /// with the message. A server that says nothing leaves it to what else there is: an answer is only heard for an event
    /// whose name was only ever sent to its guests.
    /// </summary>
    internal static bool Disowned(MimeMessage message)
    {
        var said = message.Headers.FirstOrDefault(header => header.Field.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase))?.Value;
        if (said is null) return false;
        return Result(said, "dmarc") == "fail" || (Result(said, "spf") == "fail" && !Results(said, "dkim").Contains("pass"));
    }

    private static string? Result(string said, string method) => Results(said, method).FirstOrDefault();

    private static IEnumerable<string> Results(string said, string method) =>
        AuthenticationResult().Matches(said).Where(match => match.Groups[1].Value.Equals(method, StringComparison.OrdinalIgnoreCase))
            .Select(match => match.Groups[2].Value.ToLowerInvariant());

    [GeneratedRegex(@"(?:^|[;\s])([a-z]+)\s*=\s*([a-z]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthenticationResult();

    /// <summary>A kept message for somebody to read, or null when MimeKit can't read it.</summary>
    public static async Task<MailView?> ViewAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var message = await MimeMessage.LoadAsync(stream, cancellationToken);
            var text = message.TextBody ?? LinesFromHtml(message.HtmlBody) ?? "";
            // Numbered among all the message's parts, as /attachments/{part} serves them.
            var attachments = message.BodyParts.Select((entity, part) => (Entity: entity, Part: part))
                .Where(entry => entry.Entity.IsAttachment)
                .Select(entry => new MailAttachment(entry.Part, NameOf(entry.Entity), entry.Entity.ContentType.MimeType.ToLowerInvariant(),
                    SizeOf(entry.Entity)))
                .ToList();
            var html = message.HtmlBody;
            var pictures = html is null ? 0 : MailHtml.Clean(0, html, new Dictionary<string, int>(), pictures: false).Pictures.Count;
            return new MailView(People(message.From), People(message.To), People(message.Cc), People(message.ReplyTo),
                DeliveredTo(message), message.Subject,
                message.Headers.Contains(HeaderId.Date) ? message.Date : null,
                (text.Length > LongestShown ? text[..LongestShown] : text).TrimEnd(), html is not null, attachments, pictures);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The addresses the provider says it delivered the message to (Delivered-To, which Gmail, Fastmail and others add
    /// as it arrives): the one sign of which alias it came to when it was Bcc'd or came through a list.
    /// </summary>
    private static List<string> DeliveredTo(MimeMessage message) =>
        [.. message.Headers.Where(header => header.Field.Equals("Delivered-To", StringComparison.OrdinalIgnoreCase))
            .Select(header => MailboxAddress.TryParse(header.Value.Trim(), out var mailbox) ? mailbox.Address : null)
            .OfType<string>()
            .Where(address => address.Contains('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)];

    /// <summary>People from the joined addresses the index keeps, for a message not downloaded yet.</summary>
    public static IReadOnlyList<MailPerson> People(string? joined) =>
        joined is not null && InternetAddressList.TryParse(joined, out var list) ? People(list)
        : joined is null ? [] : [new MailPerson(null, joined)];

    private static List<MailPerson> People(InternetAddressList list) =>
        list.Mailboxes.Select(mailbox => new MailPerson(string.IsNullOrWhiteSpace(mailbox.Name) ? null : mailbox.Name, mailbox.Address))
            .ToList();

    private static string? Join(params InternetAddressList[] lists) =>
        string.Join(", ", lists.SelectMany(list => list).Select(address => address.ToString())) is { Length: > 0 } joined ? joined : null;

    internal static string? NameOf(MimeEntity entity)
    {
        var name = entity is MimePart part ? part.FileName : entity.ContentType.Name;
        if (string.IsNullOrWhiteSpace(name) && entity is MessagePart) name = "Forwarded message.eml";
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>
    /// An attachment's size as it will be once decoded: what the message says, or else about three quarters of
    /// base64's, rather than decoding every attachment of every message shown.
    /// </summary>
    private static long? SizeOf(MimeEntity entity)
    {
        if (entity.ContentDisposition?.Size is { } said) return said;
        if (entity is not MimePart { Content.Stream: { CanSeek: true } stream } part) return null;
        var length = stream.Length;
        return part.ContentTransferEncoding == ContentEncoding.Base64 ? length * 3 / 4 : length;
    }

    public static string? FromHtml(string? html)
    {
        // Search and reading must agree about the contents of an inline element, even when
        // a sign-in code has each digit in its own span. Only the layout is flattened here.
        return LinesFromHtml(html) is { } text ? Space().Replace(text, " ").Trim() : null;
    }

    /// <summary>HTML reduced to text to be read, not searched: its paragraphs, breaks and list items stay on lines of their own.</summary>
    public static string? LinesFromHtml(string? html)
    {
        if (html is null) return null;
        var text = Hidden().Replace(html, " ");
        // Lines in HTML's source mean nothing; the elements that end lines say where they end.
        text = text.Replace('\r', ' ').Replace('\n', ' ');
        text = ParagraphEnd().Replace(text, "\n\n");
        text = LineEnd().Replace(text, "\n");
        text = CellEnd().Replace(text, " ");
        // Other elements are within a line, often within a word.
        text = Tag().Replace(text, "");
        text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
        text = Blanks().Replace(text, " ");
        text = string.Join('\n', text.Split('\n').Select(line => line.Trim()));
        return Lines().Replace(text, "\n\n").Trim();
    }

    [GeneratedRegex(@"</(p|h[1-6]|blockquote|table|ul|ol)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ParagraphEnd();

    [GeneratedRegex(@"<(br\b[^>]*|/div\s*|/li\s*|/tr\s*)>", RegexOptions.IgnoreCase)]
    private static partial Regex LineEnd();

    [GeneratedRegex(@"</t[dh]\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex CellEnd();

    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex Blanks();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex Lines();

    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
