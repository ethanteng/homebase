using System.Text.Json;
using Homebase.Core.Chat;

namespace Homebase.Tests;

/// <summary>
/// What the host takes as a reaction and what the web app's picker offers come from different places: the host's rule
/// is the characters Unicode uses for emoji, and the picker is Unicode's own list (scripts/emoji-data.py). Every emoji
/// the picker offers, in every skin tone, has to get past the host.
/// </summary>
public sealed class ChatEmojiTests
{
    internal static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Homebase.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("The repository isn't above the tests.");
    }

    [Fact]
    public void Every_emoji_the_picker_offers_is_taken_as_a_reaction()
    {
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository(), "src", "homebase-web", "src", "emoji.json")));
        var offered = new List<string>();
        foreach (var group in data.RootElement.GetProperty("groups").EnumerateArray())
            foreach (var entry in group.GetProperty("emoji").EnumerateArray())
            {
                offered.Add(entry[0].GetString()!);
                if (entry.GetArrayLength() > 2) offered.AddRange(entry[2].EnumerateArray().Select(toned => toned.GetString()!));
            }
        Assert.True(offered.Count > 3000, $"Only {offered.Count} emoji were offered.");
        var refused = offered.Where(emoji => ChatEmoji.Check(emoji) != emoji).ToList();
        Assert.True(refused.Count == 0, $"Refused: {string.Join(' ', refused.Take(40))}");
    }
}
