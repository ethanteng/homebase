using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.IO;
using MimeKit.Utils;

namespace Homebase.Core.Mail;

/// <summary>
/// A message to send, as an app writes it: from which account, to whom, what it says, and what it answers or passes
/// on. Its attachments were uploaded first and are named by what the upload gave back.
/// </summary>
/// <param name="Account">Which account to send from. Left out, a reply or forward goes from the account its message came to.</param>
/// <param name="Text">What it says, as text. Left out, it's made from <paramref name="Html"/>.</param>
/// <param name="Html">What it says, as HTML, sent beside the text.</param>
/// <param name="InReplyTo">The message, by its id in the copy, that this answers.</param>
/// <param name="Forward">The message, by its id in the copy, that this passes on with its attachments.</param>
/// <param name="Draft">The kept draft this was written in, which goes once it's sent.</param>
/// <param name="From">The address to send it as: the account's own, when left out, or one of its aliases that works.</param>
public sealed record MailDraft(
    string? Account = null,
    IReadOnlyList<string>? To = null,
    IReadOnlyList<string>? Cc = null,
    IReadOnlyList<string>? Bcc = null,
    string? Subject = null,
    string? Text = null,
    string? Html = null,
    long? InReplyTo = null,
    long? Forward = null,
    IReadOnlyList<string>? Attachments = null,
    string? Draft = null,
    string? From = null);

/// <summary>What was sent: from which account, under which Message-ID, and to whom.</summary>
public sealed record MailSent(string Account, string MessageId, IReadOnlyList<string> Recipients);

/// <summary>A file uploaded to be attached to a message.</summary>
public sealed record MailUpload(string Id, string Name, string Type, long Size);

/// <summary>Files waiting to be attached, beside the copy, until they're sent or a day has gone by.</summary>
public sealed partial class MailStore
{
    public const string UploadsName = "uploads";

    /// <summary>
    /// Keeps a file to attach to a message, up to <paramref name="most"/> bytes, and within the room
    /// <paramref name="space"/> says is left. The drive is asked again as the file grows, as other uploads are.
    /// </summary>
    public async Task<MailUpload> UploadAsync(Stream content, string? name, string? type, long most,
        Func<string, StorageReport?> space, CancellationToken cancellationToken)
    {
        var directory = Uploads();
        var id = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var path = Path.Combine(directory, id);
        var called = NameOf(name);
        long size = 0;
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            var sinceAsked = 0L;
            var free = space(directory)?.FreeBytes;
            var room = Storage.Room(free);
            // What the drive's answer has to stay above: the room held back so the disk is never run down to nothing.
            var keep = free - room;
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                size += read;
                sinceAsked += read;
                if (size > most)
                    throw new LibraryException($"That file is bigger than {Storage.Describe(most)}, the most a message can hold.", "too_large");
                var full = room is { } left && size > left;
                if (sinceAsked >= 1024 * 1024)
                {
                    sinceAsked = 0;
                    var now = space(directory)?.FreeBytes;
                    full |= keep is { } held && now - read < held;
                }
                if (full)
                    throw new LibraryException(
                        $"There isn’t room on your Uncloud drive for “{called}”. Make some room, or add less at once.", "unavailable");
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        var upload = new MailUpload(id, called, TypeOf(type), size);
        await File.WriteAllTextAsync(path + ".json", JsonSerializer.Serialize(upload), cancellationToken);
        return upload;
    }

    /// <summary>An uploaded file, by the id the upload gave back.</summary>
    internal (string Path, MailUpload Upload) Upload(string id)
    {
        if (!UploadId().IsMatch(id)) throw new LibraryException("That attachment isn’t here any more. Upload it again.", "not_found");
        var path = Path.Combine(Uploads(), id);
        PathPolicy.RejectLink(path);
        if (!File.Exists(path) || !File.Exists(path + ".json"))
            throw new LibraryException("That attachment isn’t here any more. Upload it again.", "not_found");
        return (path, JsonSerializer.Deserialize<MailUpload>(File.ReadAllText(path + ".json"))!);
    }

    /// <summary>Lets go of an uploaded file, once it's sent.</summary>
    internal void Forget(MailUpload upload)
    {
        var path = Path.Combine(Uploads(), upload.Id);
        File.Delete(path);
        File.Delete(path + ".json");
    }

    /// <summary>
    /// Lets go of files uploaded and never sent, but for those a draft names, which wait as long as it does. Does nothing
    /// when nobody has uploaded one.
    /// </summary>
    internal void ForgetUploadsBefore(DateTime before)
    {
        var directory = Path.Combine(_root, UploadsName);
        if (!Directory.Exists(directory)) return;
        PathPolicy.RejectLink(directory);
        HashSet<string>? kept = null;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (File.GetLastWriteTimeUtc(path) >= before) continue;
            kept ??= KeptUploads();
            var name = Path.GetFileName(path);
            if (kept.Contains(name.EndsWith(".json", StringComparison.Ordinal) ? name[..^5] : name)) continue;
            File.Delete(path);
        }
    }

    /// <summary>Where an account's sent messages wait to be filed in its Sent folder, made if need be.</summary>
    internal string OutgoingOf(string accountId)
    {
        var messages = MessagesOf(accountId);
        var outgoing = Path.Combine(Path.GetDirectoryName(messages)!, "outgoing");
        PathPolicy.RejectLink(outgoing);
        Directory.CreateDirectory(outgoing);
        return outgoing;
    }

    private string Uploads()
    {
        var directory = Path.Combine(Prepare(), UploadsName);
        PathPolicy.RejectLink(directory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string NameOf(string? name)
    {
        var plain = Path.GetFileName((name ?? "").Replace('\\', '/')).Trim();
        plain = new string([.. plain.Where(character => !char.IsControl(character))]);
        return plain.Length is > 0 and <= 255 ? plain : "Attachment";
    }

    private static string TypeOf(string? type) =>
        type is not null && ContentType.TryParse(type, out var parsed) ? parsed.MimeType.ToLowerInvariant() : "application/octet-stream";

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex UploadId();
}

/// <summary>
/// Builds the message to send, as the account's own: from its address or an alias of it that works, with a Message-ID
/// in the account's domain; its text, and
/// HTML beside it when there is some; for a reply, In-Reply-To and References, so it joins the conversation wherever it
/// arrives; for a forward, the attachments of what it passes on.
/// </summary>
internal static class MailComposer
{
    public const int MostRecipients = 100;

    /// <param name="pictures">The person's own pictures, by id, which go inside the message where its HTML shows one.</param>
    public static MimeMessage Compose(MailAccount account, MailboxAddress from, MailDraft draft, MimeMessage? original, string? originalId,
        string? originalSubject, IReadOnlyList<(string Path, MailUpload Upload)> uploads, DateTimeOffset now,
        Func<string, (string Path, string Type)?>? pictures = null)
    {
        var message = new MimeMessage();
        message.From.Add(from);
        message.To.AddRange(Addresses(draft.To));
        message.Cc.AddRange(Addresses(draft.Cc));
        message.Bcc.AddRange(Addresses(draft.Bcc));
        // A reply with nobody named goes to whoever the message asked replies to go to, or else who it's from.
        if (draft.InReplyTo is not null && message.To.Count + message.Cc.Count + message.Bcc.Count == 0 && original is not null)
            message.To.AddRange(original.ReplyTo.Mailboxes.Any() ? original.ReplyTo.Mailboxes : original.From.Mailboxes);
        var everybody = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).ToList();
        if (everybody.Count == 0) throw new LibraryException("Add somebody to send it to.", "invalid");
        if (everybody.Count > MostRecipients)
            throw new LibraryException($"That’s more than {MostRecipients} people at once.", "invalid");

        message.Subject = draft.Subject ?? (originalSubject is null ? "" : draft switch
        {
            { InReplyTo: not null } => Prefixed("Re:", originalSubject),
            { Forward: not null } => Prefixed("Fwd:", originalSubject),
            _ => "",
        });
        message.Date = now;
        var domain = account.Address[(account.Address.LastIndexOf('@') + 1)..];
        message.MessageId = MimeUtils.GenerateMessageId(domain);
        if (draft.InReplyTo is not null && (original?.MessageId ?? originalId) is { } answered)
        {
            message.InReplyTo = answered;
            if (original is not null) foreach (var reference in original.References) message.References.Add(reference);
            message.References.Add(answered);
        }

        var body = new BodyBuilder { TextBody = draft.Text ?? MailText.LinesFromHtml(draft.Html) ?? "" };
        // A signature's pictures go inside the message, never as a link to the host.
        body.HtmlBody = string.IsNullOrWhiteSpace(draft.Html) ? null : MailSignatures.Embed(draft.Html, pictures ?? (_ => null), body, domain);
        if (draft.Forward is not null && original is not null)
            foreach (var attachment in original.Attachments.ToList()) body.Attachments.Add(attachment);
        foreach (var (path, upload) in uploads)
            body.Attachments.Add(upload.Name, File.ReadAllBytes(path), ContentType.Parse(upload.Type));
        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>How big the message is as it will be sent.</summary>
    public static long SizeOf(MimeMessage message)
    {
        using var measure = new MeasuringStream();
        message.WriteTo(measure);
        return measure.Length;
    }

    private static IEnumerable<MailboxAddress> Addresses(IReadOnlyList<string>? given)
    {
        foreach (var text in given ?? [])
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!MailboxAddress.TryParse(text.Trim(), out var mailbox) || !mailbox.Address.Contains('@'))
                throw new LibraryException($"“{text.Trim()}” isn’t a valid email address.", "invalid");
            yield return mailbox;
        }
    }

    private static string Prefixed(string prefix, string subject) =>
        subject.TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? subject : $"{prefix} {subject}";
}
