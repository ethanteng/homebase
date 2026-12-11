using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Homebase.Core.Mail;

/// <summary>
/// A message being written, kept on the host until it's sent or thrown away (docs/mail.md, Writing and sending): who
/// it's from and to, what it says as HTML and as text, what it answers or passes on, and its attachments.
/// </summary>
/// <param name="Kind">How it started: new, reply, replyAll or forward, for the app to say so.</param>
/// <param name="InReplyTo">The message it answers, by its number in the copy, as it is now.</param>
/// <param name="Forward">The message it passes on, likewise.</param>
/// <param name="Answers">The Message-ID of what it answers or passes on, which finds it again when the copy's index
/// has been rebuilt and numbered everything afresh.</param>
/// <param name="Lost">It answers or passes on a message that can't be found any more.</param>
/// <param name="Source">Where that message is kept in the copy, its account and file, which names it when it has no
/// Message-ID: a rebuilt index reads the files back under the same names.</param>
/// <param name="From">The address it's to go from, when it isn't the account's own: one of its aliases.</param>
/// <param name="Passing">For a forward, the names of what's attached to the message it passes on, which go with it:
/// read from that message when the draft is opened, and not kept. Null until that message is copied whole.</param>
/// <param name="Sending">The host is sending it now. Said when it's read, and not kept.</param>
/// <param name="NotSent">Why it couldn't go the last time it was sent, within the hour. Said when it's read, and not
/// kept.</param>
public sealed record MailKeptDraft(
    string Id,
    string Kind,
    string? Account,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string Html,
    string Text,
    long? InReplyTo,
    long? Forward,
    string? Answers,
    IReadOnlyList<MailUpload> Attachments,
    DateTimeOffset Saved,
    bool Lost = false,
    string? Source = null,
    string? From = null,
    IReadOnlyList<string?>? Passing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Sending = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NotSent = null);

/// <summary>A kept draft as a list shows it. <paramref name="Sending"/>: the host is sending it now.</summary>
public sealed record MailDraftSummary(
    string Id,
    string Kind,
    string? Account,
    IReadOnlyList<string> To,
    string Subject,
    string Snippet,
    int Attachments,
    DateTimeOffset Saved,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Sending = false);

/// <summary>What an app saves of a message being written. Its attachments are named by the ids their uploads gave back.</summary>
public sealed record MailDraftWrite(
    string? Kind = null,
    string? Account = null,
    IReadOnlyList<string>? To = null,
    IReadOnlyList<string>? Cc = null,
    IReadOnlyList<string>? Bcc = null,
    string? Subject = null,
    string? Html = null,
    string? Text = null,
    long? InReplyTo = null,
    long? Forward = null,
    IReadOnlyList<string>? Attachments = null,
    string? Answers = null,
    string? From = null);

/// <summary>
/// Drafts kept beside the copy, a file each, in <c>.mail/drafts</c>: not in the index, which is rebuilt from messages
/// and left out of backups, so a draft outlives both. Their attachments wait as long as they do.
/// </summary>
public sealed partial class MailStore
{
    public const string DraftsName = "drafts";

    /// <summary>More than anybody writes: a draft is refused past this, rather than filling the drive.</summary>
    public const int LongestDraft = 4 * 1024 * 1024;

    /// <summary>At most this many kept at once.</summary>
    public const int MostDrafts = 500;

    private static readonly string[] Kinds = ["new", "reply", "replyAll", "forward"];

    /// <summary>This person's drafts, the one saved last first.</summary>
    public IReadOnlyList<MailDraftSummary> Drafts() =>
        [.. ReadDrafts()
            .OrderByDescending(draft => draft.Saved)
            .Select(draft => new MailDraftSummary(draft.Id, draft.Kind, draft.Account, draft.To, draft.Subject,
                Snippet(draft.Text), draft.Attachments.Count, draft.Saved))];

    /// <summary>
    /// One draft, with what it answers or passes on found again by its Message-ID if the copy's index has numbered it
    /// afresh since it was saved; one that can't be found any more is said to be lost.
    /// </summary>
    public MailKeptDraft Draft(string id)
    {
        var draft = Resolved(ReadDraft(id) ?? throw new LibraryException("That draft isn’t here any more.", "not_found"));
        // A forward opened again lists what it passes on, as it did when it was started.
        return draft.Forward is { } forward ? draft with { Passing = PassingOn(forward) } : draft;
    }

    /// <summary>The names of what's attached to a message, or null when it isn't copied whole.</summary>
    private IReadOnlyList<string?>? PassingOn(long id)
    {
        StoredMessage? stored;
        using (var index = OpenIndex()) stored = index.Message(id);
        if (stored is not { Downloaded: true }) return null;
        var path = FileOf(stored.Account, stored.File);
        if (!File.Exists(path)) return null;
        try
        {
            using var message = MimeKit.MimeMessage.Load(path);
            return [.. message.Attachments.Select(MailText.NameOf)];
        }
        catch (Exception error) when (error is FormatException or IOException) { return null; }
    }

    /// <summary>A draft as it's kept, with what it answers or passes on found again if need be (see <see cref="Draft"/>).</summary>
    private MailKeptDraft Resolved(MailKeptDraft draft)
    {
        if (draft.Answers is null && draft.Source is null) return draft;
        using var index = OpenIndex();
        if ((draft.InReplyTo ?? draft.Forward) is { } answered && Names(index, answered, draft.Answers, draft.Source)) return draft;
        var found = Find(index, draft.Answers, draft.Source, draft.Account);
        // Kept while its message couldn't be found, it has no number: what it was started as says which it is.
        var forwarding = draft.Forward is not null || (draft.InReplyTo is null && draft.Kind == "forward");
        // Corrected in the answer only. Writing it back here could put this copy over a newer save.
        return found is null
            ? draft with { InReplyTo = null, Forward = null, Lost = true }
            : draft with { InReplyTo = forwarding ? null : found, Forward = forwarding ? found : null, Lost = false };
    }

    /// <summary>Keeps a message being written, a new one when <paramref name="id"/> is null, or in place of the draft it names.</summary>
    public MailKeptDraft SaveDraft(string? id, MailDraftWrite write, DateTimeOffset now)
    {
        if (id is not null && !DraftId().IsMatch(id)) throw new LibraryException("That draft isn’t here any more.", "not_found");
        var existing = id is null ? null : ReadDraft(id);
        if (id is not null && existing is null) throw new LibraryException("That draft isn’t here any more.", "not_found");
        if (id is null && ReadDrafts().Count() >= MostDrafts)
            throw new LibraryException($"You already have {MostDrafts} saved drafts. Send or delete some first.", "too_large");
        if (write is { InReplyTo: not null, Forward: not null })
            throw new LibraryException("A message can be a reply or a forward, not both.", "invalid");
        var kind = Kinds.Contains(write.Kind) ? write.Kind! : write.InReplyTo is not null ? "reply" : write.Forward is not null ? "forward" : "new";
        var attachments = (write.Attachments ?? []).Distinct().Select(upload => Upload(upload).Upload).ToList();
        var (inReplyTo, forward, answers, source) = AnswerOf(existing, write, kind);
        var draft = new MailKeptDraft(id ?? RandomNumberGenerator.GetHexString(32, lowercase: true), kind, Plain(write.Account),
            Listed(write.To), Listed(write.Cc), Listed(write.Bcc), (write.Subject ?? "").Trim(), write.Html ?? "", write.Text ?? "",
            inReplyTo, forward, answers, attachments, now, Source: source, From: Plain(write.From));
        WriteDraft(draft);
        // Lost is said when a draft is read, and isn't kept in the file: writing that copy back could land over a newer
        // save. Saving answers with the same reading, so a message that can't be found is said to be lost here too.
        return inReplyTo is null && forward is null && (answers is not null || source is not null)
            ? draft with { Lost = true }
            : draft;
    }

    /// <summary>
    /// What a send is for. When it names the draft it was written in, and a message, that message is the one the draft
    /// is for now: the number a sheet still has may belong to another message once the index has been rebuilt. Left
    /// without a number, it's a message of its own, and isn't given one back. A number for a message the draft can no
    /// longer find is refused, rather than sent against whatever has that number now.
    /// </summary>
    public MailDraft ForSend(MailDraft sending)
    {
        if (string.IsNullOrEmpty(sending.Draft) || (sending.InReplyTo ?? sending.Forward) is not { } named) return sending;
        if (!DraftId().IsMatch(sending.Draft) || ReadDraft(sending.Draft) is null) return sending;
        var resolved = Resolved(ReadDraft(sending.Draft)!);
        if (resolved.Lost) throw new LibraryException("The original message isn’t here any more.", "not_found");
        var found = resolved.Forward ?? resolved.InReplyTo;
        // The number still names it, so what the sheet asked (a reply, or a forward) stands.
        if (found is null || found == named) return sending;
        return resolved.Forward is not null
            ? sending with { Forward = resolved.Forward, InReplyTo = null }
            : sending with { InReplyTo = resolved.InReplyTo, Forward = null };
    }

    /// <summary>
    /// Which message a draft answers or passes on, by its number now, its Message-ID, and where it's kept in the copy.
    /// What doesn't change wins over the number: a rebuilt index gives that number to another message, and a sheet
    /// that was told not to trust the number leaves it out. The Message-ID names it where it has one, and where it's
    /// kept where it hasn't. A draft whose message can't be found now keeps what names it, and its words, all the same:
    /// opened again, it's said to be lost until the message is found.
    /// </summary>
    private (long? InReplyTo, long? Forward, string? Answers, string? Source) AnswerOf(MailKeptDraft? existing,
        MailDraftWrite write, string kind)
    {
        var known = string.IsNullOrWhiteSpace(write.Answers) ? existing?.Answers : write.Answers.Trim();
        var source = existing?.Source;
        var named = write.InReplyTo ?? write.Forward;
        var forwarding = write.Forward is not null || (write.InReplyTo is null && kind == "forward");
        using var index = OpenIndex();
        // The number, when it's what the draft is for: the first time it's kept, or still the same message.
        if (named is { } id && index.Message(id) is { } stored && (known is null && source is null || Names(index, id, known, source)))
            return (write.InReplyTo, write.Forward, known ?? index.MessageIdOf(id), SourceOf(stored));
        if (known is null && source is null)
        {
            if (named is not null) throw new LibraryException("The original message isn’t here any more.", "not_found");
            return (null, null, null, null);
        }
        if (Find(index, known, source, Plain(write.Account) ?? existing?.Account) is { } found)
        {
            var where = index.Message(found) is { } again ? SourceOf(again) : source;
            return forwarding ? (null, found, known, where) : (found, null, known, where);
        }
        return (null, null, known, source);
    }

    /// <summary>Whether a number still names the message a draft is for: by its Message-ID, or else where it's kept.</summary>
    private static bool Names(MailIndex index, long id, string? answers, string? source) =>
        answers is not null
            ? index.MessageIdOf(id) == answers
            : source is not null && index.Message(id) is { } stored && SourceOf(stored) == source;

    /// <summary>The message a draft is for, found again by its Message-ID, or else by where it's kept.</summary>
    private static long? Find(MailIndex index, string? answers, string? source, string? account)
    {
        if (answers is not null) return index.ByMessageId(answers, account);
        if (source is null || source.Split('/', 2) is not [var owner, var file]) return null;
        return index.ByFile(owner, file);
    }

    private static string SourceOf(StoredMessage stored) => $"{stored.Account}/{stored.File}";

    /// <summary>Throws a draft away. Its attachments go with the next day's clearing of uploads nobody kept.</summary>
    public bool DeleteDraft(string id)
    {
        if (!DraftId().IsMatch(id)) return false;
        var path = Path.Combine(DraftsDirectory(), id + ".json");
        PathPolicy.RejectLink(path);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    /// <summary>The uploads drafts name, which wait as long as their drafts do.</summary>
    internal HashSet<string> KeptUploads() =>
        [.. ReadDrafts().SelectMany(draft => draft.Attachments).Select(upload => upload.Id)];

    private IEnumerable<MailKeptDraft> ReadDrafts()
    {
        var directory = Path.Combine(_root, DraftsName);
        if (!Directory.Exists(directory)) yield break;
        PathPolicy.RejectLink(directory);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
            if (DraftId().IsMatch(Path.GetFileNameWithoutExtension(path)) && ReadDraft(Path.GetFileNameWithoutExtension(path)) is { } draft)
                yield return draft;
    }

    private MailKeptDraft? ReadDraft(string id)
    {
        if (!DraftId().IsMatch(id)) return null;
        var directory = Path.Combine(_root, DraftsName);
        var path = Path.Combine(directory, id + ".json");
        if (!File.Exists(path)) return null;
        PathPolicy.RejectLink(directory);
        PathPolicy.RejectLink(path);
        try
        {
            var draft = JsonSerializer.Deserialize<MailKeptDraft>(File.ReadAllText(path));
            return draft?.Id == id ? draft : null;
        }
        catch (Exception error) when (error is JsonException or IOException) { return null; }
    }

    private void WriteDraft(MailKeptDraft draft)
    {
        var json = JsonSerializer.Serialize(draft with { Lost = false, Passing = null, Sending = false, NotSent = null });
        if (json.Length > LongestDraft) throw new LibraryException("That draft is too long to save.", "too_large");
        var directory = DraftsDirectory();
        var path = Path.Combine(directory, draft.Id + ".json");
        PathPolicy.RejectLink(path);
        // Written beside it and moved into place, so a draft is never half written. Beside it under a name of its own:
        // two saves of one draft at once (two tabs, say) would otherwise write the same file, and one move could take
        // the other's half-written words into place. The save that moves last is the draft.
        var part = $"{path}.{RandomNumberGenerator.GetHexString(16, lowercase: true)}.part";
        try
        {
            File.WriteAllText(part, json);
            File.Move(part, path, overwrite: true);
        }
        finally
        {
            File.Delete(part);
        }
    }

    private string DraftsDirectory()
    {
        var directory = Path.Combine(Prepare(), DraftsName);
        PathPolicy.RejectLink(directory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string? Plain(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Everybody named, kept as they were written: a draft is still being written, so it isn't held to sending's limit
    /// of 100 people, which sending says in words. Cutting the list short here would send to fewer people than were
    /// named, without a word. A draft's size keeps it within reason.
    /// </summary>
    private static List<string> Listed(IReadOnlyList<string>? people) =>
        [.. (people ?? []).Select(person => person.Trim()).Where(person => person.Length > 0)];

    private static string Snippet(string text)
    {
        var line = string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(each => !each.StartsWith('>')));
        return line.Length > 160 ? line[..160] : line;
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex DraftId();
}
