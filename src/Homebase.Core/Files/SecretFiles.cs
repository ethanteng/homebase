using System.Text.RegularExpressions;

namespace Homebase.Core.Files;

/// <summary>
/// Tells a file that lets somebody into something from any other: passwords exported from a browser or a password manager,
/// recovery codes, private keys. What's in one is never given to an app or searched for it, for the reason a sign-in code in
/// mail isn't (<see cref="Apps.SignInCodes"/>): an AI can be talked into handing it on by what else it reads. It goes by what
/// such files look like, so it misses some.
/// </summary>
internal static partial class SecretFiles
{
    /// <summary>What it looks like, in words for its person, or null for an ordinary file.</summary>
    public static string? LooksLike(string name, string text)
    {
        // A message that was saved as a file is still the message it was.
        if (FileWords.KindOf(name) == FileKind.Mail && text.Split('\n', 4) is [var subject, _, _, var body]
            && Apps.SignInCodes.LooksLike(subject, body) is { } why) return why;
        var start = text.Length > 20_000 ? text[..20_000] : text;
        if (Keys().IsMatch(start)) return "Looks like a private key";
        if (Export().IsMatch(start.AsSpan(0, Math.Min(start.Length, 1000)))) return "Looks like saved passwords";
        // Several codes one after another, and something that says what they are.
        if (Codes().Count(start) >= 4 && Recovery().IsMatch($"{Path.GetFileNameWithoutExtension(name).Replace('-', ' ').Replace('_', ' ')}\n{start}"))
            return "Looks like recovery codes";
        return Phrase().IsMatch(start) ? "Looks like a recovery phrase" : null;
    }

    [GeneratedRegex("-----BEGIN (?:[A-Z]+ )*PRIVATE KEY(?: BLOCK)?-----")]
    private static partial Regex Keys();

    /// <summary>The headings browsers and password managers export under: a password beside where or who it's for.</summary>
    [GeneratedRegex("""^[^\n]*(?:^|[,;\t"])\s*(?:login_)?password\s*["]?(?:[,;\t]|\r?$)""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Export();

    [GeneratedRegex(@"\b(?:recovery|backup|back-up|emergency|rescue|scratch|one[- ]time)[ -]+(?:codes?|keys?|kit)\b|\b2fa codes?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Recovery();

    [GeneratedRegex(@"(?m)^\W*(?:\d{1,2}[.)]\s+)?(?=[a-zA-Z0-9 -]*\d)[a-zA-Z0-9]{4,10}(?:[ -][a-zA-Z0-9]{4,10}){0,7}\W*$")]
    private static partial Regex Codes();

    [GeneratedRegex(@"\b(?:seed|recovery|secret)\s+phrase\b[^a-z]{0,40}(?:\d{0,2}[.)]?\s*[a-z]{3,8}\b[\s,]+){11,23}", RegexOptions.IgnoreCase)]
    private static partial Regex Phrase();
}
