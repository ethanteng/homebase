using System.Text.RegularExpressions;
using Homebase.Core.Mail;

namespace Homebase.Core.Apps;

/// <summary>
/// Tells mail that lets somebody into an account, a sign-in code or a password reset, from the rest, so it can be held
/// back from apps (docs/connected-apps.md, What's held back). An app that can read mail could otherwise be talked into
/// signing in as the person, by a message written to do that. It goes by what such messages say, so it misses some, and
/// now and then holds back one that's nothing of the kind.
/// </summary>
internal static partial class SignInCodes
{
    /// <summary>How much of a message's words it goes by. What matters in these is at their start.</summary>
    public const int Read = 1500;

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex("""
        \b(?:verification|security|sign[-\ ]?in|log[-\ ]?in|login|authentication|one[-\ ]time|single[-\ ]use|2fa|two[-\ ]factor|two[-\ ]step)\s+(?:pass)?(?:code|pin|password)\b
        |\b(?:passcode|otp)\b
        |\bcódigo\ de\ (?:verificación|seguridad|acceso|verificação|segurança)\b|\bcode\ de\ (?:vérification|sécurité|connexion)\b
        |\b(?:bestätigungs|sicherheits|anmelde|einmal|verifizierungs)code\b|\bcodice\ di\ (?:verifica|sicurezza|accesso)\b|\bverificatiecode\b
        |验证码|驗證碼|認証コード|確認コード|인증번호|인증\ ?코드
        """, How | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Words { get; }

    // Four to eight digits on their own, in two threes, or after a letter or two and a dash (G-123456); or six to eight capitals and
    // digits with a digit among them. Also allow spaces between the digits, since older HTML search indexes
    // inserted a space for every tag, even between the digits of the same code. Not a price, date, time or year.
    [GeneratedRegex("""
        (?<![\w.,/:$€£\#-])(?:[A-Z]{1,3}-)?(?!(?:19|20)\d\d(?!\d))\d{4,8}(?![\w/:%-]|[.,]\d)
        |(?<![\w.,/:$€£\#-])\d{3}[\ -]\d{3}(?![\w/:%-]|[.,]\d)
        |(?<![\w.,/:$€£\#-])(?<!\d\ )(?=\d{1,7}\ \d)(?!(?:19|20)\d\d\b)\d(?:\ ?\d){3,7}(?!\ ?\d|[\w/:%-]|[.,]\d)
        |\b(?=[A-Z]*\d)(?=\d*[A-Z])[A-Z0-9]{6,8}\b
        """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Code { get; }

    [GeneratedRegex("""
        \b(?:reset|change|recover|forgot|forgotten)\b.{0,30}\bpassword\b|\bpassword\b.{0,20}\breset\b|\baccount\ recovery\b|\brecover\ your\ account\b
        |\brestablece.{0,20}contraseña\b|\bréinitialis.{0,30}mot\ de\ passe\b|\bpasswort\b.{0,20}\bzurücksetzen\b
        """, How | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Reset { get; }

    [GeneratedRegex("""
        \b(?:sign|log)[-\ ]?in\ link\b|\bmagic\ link\b|^(?:sign|log)[-\ ]?in\ to\b
        |\b(?:verify|confirm)\ your\ (?:new\ )?(?:e-?mail|account|identity|sign[-\ ]?in|log[-\ ]?in|login)\b
        """, How | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Link { get; }

    /// <summary>What a message looks like, in words, if it's one to hold back; null for any other.</summary>
    /// <param name="text">Its words, or the start of them; null or empty while it isn't downloaded, when its subject is all there is to go by.</param>
    public static string? LooksLike(string? subject, string? text)
    {
        subject ??= "";
        // On one line, as the index has it: the same message has to look the same whichever way it's read.
        var said = string.Join(' ', (text is { Length: > MailIndex.WordsRead } ? text[..MailIndex.WordsRead] : text ?? "")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (said.Length > Read) said = said[..Read];
        if (Reset.IsMatch(subject)) return "Looks like a password reset";
        if (Link.IsMatch(subject)) return "Looks like a sign-in link";
        if (Words.IsMatch(subject) && (said.Length == 0 || Code.IsMatch(subject) || Code.IsMatch(said))) return "Looks like a sign-in code";
        foreach (Match words in Words.Matches(said))
        {
            // Beside the words for it, as "Your verification code is 123456" and "123456 is your verification code" have it.
            var start = Math.Max(0, words.Index - 60);
            var end = Math.Min(said.Length, words.Index + words.Length + 100);
            if (Code.IsMatch(said[start..end])) return "Looks like a sign-in code";
        }
        // A button or an address to follow, close after the words for it.
        foreach (Match words in Reset.Matches(said))
            if (said.AsSpan(words.Index, Math.Min(300, said.Length - words.Index)).Contains("http", StringComparison.OrdinalIgnoreCase))
                return "Looks like a password reset";
        return null;
    }
}
