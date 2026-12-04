using System.Net;
using System.Text.RegularExpressions;
using MimeKit;

namespace Homebase.Core.Mail;

/// <summary>What a message says, as plain words for search: its text, or its HTML reduced to text, and its attachments' names.</summary>
internal static partial class MailText
{
    /// <summary>More than enough of any one message to find it by; the file keeps the rest.</summary>
    private const int Longest = 200_000;

    public static async Task<(string Body, string Attachments)> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var read = await ReadAllAsync(path, cancellationToken);
        return (read.Body, read.Attachments);
    }

    /// <summary>A message kept in the copy, read from its file alone: its details as the index keeps them, and its words.</summary>
    public static async Task<(MessageDetails? Details, string Body, string Attachments)> ReadAllAsync(string path,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var message = await MimeMessage.LoadAsync(stream, cancellationToken);
            // Zoho's and Proton's newest messages came as HTML with no text beside them, so the HTML is read too.
            var body = message.TextBody ?? FromHtml(message.HtmlBody) ?? "";
            var attachments = string.Join(' ', message.Attachments
                .Select(attachment => attachment is MimePart part ? part.FileName : attachment.ContentType.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)));
            static string? Join(params InternetAddressList[] lists) =>
                string.Join(", ", lists.SelectMany(list => list).Select(address => address.ToString())) is { Length: > 0 } joined ? joined : null;
            var sent = message.Headers.Contains(HeaderId.Date) ? message.Date : (DateTimeOffset?)null;
            var details = new MessageDetails(0, message.MessageId, message.InReplyTo, null, null, message.Subject, Join(message.From),
                Join(message.To, message.Cc), sent, sent ?? File.GetLastWriteTimeUtc(path), stream.Length,
                MailKit.MessageFlags.None, null, null);
            return (details, body.Length > Longest ? body[..Longest] : body, attachments);
        }
        catch (FormatException)
        {
            // A message MimeKit can't read is kept as it came all the same; only its words aren't searchable.
            return (null, "", "");
        }
    }

    public static string? FromHtml(string? html)
    {
        if (html is null) return null;
        var text = Hidden().Replace(html, " ");
        text = Tag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        return Space().Replace(text, " ").Trim();
    }

    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
