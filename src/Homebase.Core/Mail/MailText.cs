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
        try
        {
            await using var stream = File.OpenRead(path);
            using var message = await MimeMessage.LoadAsync(stream, cancellationToken);
            // Zoho's and Proton's newest messages came as HTML with no text beside them, so the HTML is read too.
            var body = message.TextBody ?? FromHtml(message.HtmlBody) ?? "";
            var attachments = string.Join(' ', message.Attachments
                .Select(attachment => attachment is MimePart part ? part.FileName : attachment.ContentType.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)));
            return (body.Length > Longest ? body[..Longest] : body, attachments);
        }
        catch (FormatException)
        {
            // A message MimeKit can't read is kept as it came all the same; only its words aren't searchable.
            return ("", "");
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
