using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace Homebase.Core.Mail;

/// <summary>
/// The people in the copy's own mail whose name or address starts with what's being typed in To, Cc or Bcc (docs/mail.md,
/// Addresses to write to). Read from the senders and recipients the index already keeps for search, so nothing new is
/// kept: the newest messages that match are read, and the people in them who match are ranked.
/// </summary>
internal sealed partial class MailIndex
{
    /// <summary>
    /// Who the newest messages with somebody of that name or address are from, to and copied to, newest first: at most
    /// <paramref name="scan"/> of them. Nothing deleted, and nothing in Junk, whose senders nobody means to write to.
    /// </summary>
    public IReadOnlyList<(string? From, string? To, string? Cc)> PeopleIn(IReadOnlyList<string> words, int scan)
    {
        // Each word looked for as the start of a word in the sender or recipients, quoted so nothing in it is FTS5's own.
        var match = string.Join(" AND ", words.Select(word => "{sender recipients} : \"" + word.Replace("\"", "\"\"") + "\"*"));
        using var command = Command("""
            SELECT m.sender, m.recipients, m.cc FROM search s JOIN messages m ON m.id = s.rowid
            WHERE search MATCH $match AND m.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM locations l JOIN folders f ON f.account = l.account AND f.name = l.folder
                              WHERE l.message = m.id AND f.role = 'junk')
            ORDER BY m.received DESC LIMIT $scan
            """, ("$match", match), ("$scan", scan));
        using var reader = command.ExecuteReader();
        var rows = new List<(string?, string?, string?)>();
        while (reader.Read())
            rows.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        return rows;
    }
}

internal static partial class MailSuggestions
{
    /// <summary>How many of the newest matching messages are read. Enough for anybody written to in years.</summary>
    public const int Scanned = 2000;

    /// <summary>
    /// The people to offer, best first: those the person has written to before anybody who has only written to them,
    /// and those before anybody only copied alongside; within each, by how many messages. Ties go to whoever was in the
    /// newest message. The person's own addresses aren't offered, and each person comes once, by address (in lower case
    /// where it was ever written so), under the newest name they were given.
    /// </summary>
    public static IReadOnlyList<MailPerson> Rank(IReadOnlyList<(string? From, string? To, string? Cc)> messages,
        IReadOnlyList<string> words, IReadOnlySet<string> own, int limit)
    {
        // How many messages the person wrote to each, how many each wrote to them, and how many each was copied on: kept
        // apart, and compared in that order, so one message written to somebody comes before any number they sent.
        var people = new Dictionary<string, (string Address, string? Name, int Wrote, int WroteHere, int Copied, int First)>(
            StringComparer.OrdinalIgnoreCase);
        for (var at = 0; at < messages.Count; at++)
        {
            var (from, to, cc) = messages[at];
            var senders = Parse(from);
            var recipients = Parse(to).Concat(Parse(cc)).ToList();
            var mine = senders.Any(sender => own.Contains(sender.Address));
            var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Count(MailboxAddress mailbox, int wrote, int wroteHere, int copied)
            {
                var address = mailbox.Address;
                if (own.Contains(address) || !address.Contains('@') || !counted.Add(address) || !Matches(mailbox, words)) return;
                var name = string.IsNullOrWhiteSpace(mailbox.Name) || mailbox.Name.Equals(address, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : mailbox.Name.Trim();
                people[address] = people.TryGetValue(address, out var known)
                    ? known with
                    {
                        Address = address == address.ToLowerInvariant() ? address : known.Address,
                        Name = known.Name ?? name,
                        Wrote = known.Wrote + wrote,
                        WroteHere = known.WroteHere + wroteHere,
                        Copied = known.Copied + copied,
                    }
                    : (address, name, wrote, wroteHere, copied, at);
            }
            if (mine)
            {
                foreach (var recipient in recipients) Count(recipient, 1, 0, 0);
            }
            else
            {
                foreach (var sender in senders) Count(sender, 0, 1, 0);
                foreach (var recipient in recipients) Count(recipient, 0, 0, 1);
            }
        }
        return [.. people.Values
            .OrderByDescending(person => person.Wrote).ThenByDescending(person => person.WroteHere).ThenByDescending(person => person.Copied)
            .ThenBy(person => person.First).Take(limit)
            .Select(person => new MailPerson(person.Name, person.Address))];
    }

    /// <summary>
    /// The words typed, lower case and without accents, as the index keeps them. "ada lo" is two; "ada@ex" is two as
    /// well, since an address is words between its dots and @.
    /// </summary>
    public static IReadOnlyList<string> Words(string? typed) =>
        [.. NonWord().Split(Plain(typed ?? "")).Where(word => word.Length > 0).Distinct().Take(5)];

    /// <summary>Whether every word typed starts a word of the person's name or address.</summary>
    private static bool Matches(MailboxAddress mailbox, IReadOnlyList<string> words)
    {
        var theirs = NonWord().Split(Plain($"{mailbox.Name} {mailbox.Address}")).Where(word => word.Length > 0).ToList();
        return words.All(word => theirs.Any(each => each.StartsWith(word, StringComparison.Ordinal)));
    }

    private static List<MailboxAddress> Parse(string? joined) =>
        joined is not null && InternetAddressList.TryParse(joined, out var list) ? [.. list.Mailboxes] : [];

    private static string Plain(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var kept = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark) kept.Append(character);
        return kept.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();
}
