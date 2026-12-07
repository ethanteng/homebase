using System.Globalization;
using System.Text;

namespace Homebase.Core.Chat;

/// <summary>
/// What the host takes as a reaction (docs/chat.md, Reactions): one emoji, as one character on screen, made only of the
/// characters Unicode uses for emoji. That's the pictures themselves, the flags' letters, the digits and signs a keycap
/// is made from, and what joins and colours them: the zero-width joiner, the variation selector that asks for a picture,
/// skin tones, and the tags a region's flag is spelled with. Words, letters and anything that turns text around can't
/// get in. Which emoji to offer is the apps' to say, from Unicode's own list.
/// </summary>
internal static class ChatEmoji
{
    /// <summary>How many different emoji one message can have.</summary>
    public const int MostOnAMessage = 20;

    /// <summary>Longer than any emoji Unicode has, a family of four with skin tones included.</summary>
    private const int Longest = 40;

    /// <summary>The emoji as it's kept, or null when it isn't one.</summary>
    public static string? Check(string? emoji)
    {
        var text = (emoji ?? "").Trim();
        if (text.Length is 0 or > Longest || !text.IsNormalized(NormalizationForm.FormC)) return null;
        if (new StringInfo(text).LengthInTextElements != 1) return null;
        var pictures = 0;
        var keycap = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (Picture(value) || value is >= 0x1F1E6 and <= 0x1F1FF) pictures++;
            else if (value is (>= '0' and <= '9') or '#' or '*') keycap = true;
            else if (value is not (0x200D or 0xFE0F or 0x20E3 or (>= 0x1F3FB and <= 0x1F3FF) or (>= 0xE0020 and <= 0xE007F)))
                return null;
        }
        // A digit or sign is only an emoji as a keycap, framed by U+20E3.
        if (keycap && (pictures > 0 || !text.EndsWith('⃣'))) return null;
        return pictures > 0 || keycap ? text : null;
    }

    /// <summary>
    /// The blocks Unicode's emoji pictures are in, and the few symbols elsewhere that are drawn as emoji.
    /// </summary>
    private static bool Picture(int value) => value switch
    {
        0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x24C2 or 0x3030 or 0x303D or 0x3297 or 0x3299 => true,
        >= 0x2190 and <= 0x21FF => true,   // arrows
        >= 0x2300 and <= 0x23FF => true,   // watch, hourglass, keyboard and media buttons
        >= 0x25A0 and <= 0x25FF => true,   // squares and triangles
        >= 0x2600 and <= 0x27BF => true,   // weather, signs, dingbats
        >= 0x2900 and <= 0x297F => true,   // curving arrows
        >= 0x2B00 and <= 0x2BFF => true,   // stars, circles, arrows
        >= 0x1F000 and <= 0x1F1E5 => true, // mahjong, dominoes, cards, enclosed letters
        >= 0x1F200 and <= 0x1F3FA => true, // enclosed ideographs, and pictures from the weather to sport
        >= 0x1F400 and <= 0x1FAFF => true, // animals, people, objects, symbols and everything since
        _ => false
    };
}
