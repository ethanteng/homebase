using System.Text.Json;
using Homebase.Core.Accounts;

namespace Homebase.Core.Chat;

/// <summary>
/// The keys Uncloud's apps search GIPHY with: one for the web and one for the iPhone, since GIPHY asks for a key for each
/// platform. Built into the Mac app's host from secrets in CI, or set in configuration; blank in a host built without
/// them, which then offers no GIFs (docs/chat.md, GIFs).
/// </summary>
public sealed record ChatGifKeys(string? Web, string? Ios)
{
    public bool Any => !string.IsNullOrWhiteSpace(Web) || !string.IsNullOrWhiteSpace(Ios);
}

/// <summary>What the apps search GIPHY with, while GIFs are on: their keys, and the highest rating to ask for.</summary>
public sealed record ChatGifSettings(string? Web, string? Ios, string Rating);

/// <summary>GIFs as Settings shows them: whether this host can have them at all, whether they're on, and their rating.</summary>
public sealed record ChatGifState(bool Available, bool On, string Rating);

/// <summary>
/// GIFs from GIPHY (docs/chat.md, GIFs). Searching and loading them is between each person's browser or phone and GIPHY,
/// never through the host, as GIPHY's rules require. The host keeps whether an administrator has turned them off and
/// the rating chosen, hands the apps the keys to search with, and checks that what's sent as a GIF names a picture at
/// GIPHY and nothing else.
/// </summary>
public sealed class ChatGifs(ControlDatabase database, ChatGifKeys keys)
{
    private const string OffKey = "chat_gifs_off";
    private const string RatingKey = "chat_gifs_rating";

    /// <summary>GIPHY's ratings, from the mildest. Asking for one leaves out anything rated higher.</summary>
    public static readonly IReadOnlyList<string> Ratings = ["g", "pg", "pg-13", "r"];

    /// <summary>The rating GIFs start at, for a household that may have children in it.</summary>
    public const string FirstRating = "pg";

    /// <summary>Where GIPHY's pictures are, and the only places a GIF in a message can be loaded from.</summary>
    public static readonly IReadOnlySet<string> PictureHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "i.giphy.com", "media.giphy.com", "media0.giphy.com", "media1.giphy.com", "media2.giphy.com", "media3.giphy.com",
        "media4.giphy.com",
    };

    /// <summary>Where the apps search.</summary>
    public const string SearchOrigin = "https://api.giphy.com";

    public const int LongestTitle = 200;
    public const int LongestUser = 100;
    private const int LongestUrl = 1000;
    private const int LargestSide = 4096;

    // Read once and kept, since the web app's security policy asks on every response; changed only through Change.
    private volatile ChatGifState? _state;

    /// <summary>Whether this host can have GIFs, whether they're on, and their rating.</summary>
    public ChatGifState State => _state ??= Read();

    /// <summary>Whether GIFs are on: this host has keys, and no administrator has turned them off.</summary>
    public bool On => State.On;

    /// <summary>The keys and rating for the apps, or null while GIFs are off.</summary>
    public ChatGifSettings? ForApps => State is { On: true, Rating: var rating }
        ? new ChatGifSettings(Blank(keys.Web), Blank(keys.Ios), rating)
        : null;

    /// <summary>Turns GIFs on or off for everybody, guests included, and chooses their rating.</summary>
    public ChatGifState Change(bool? on, string? rating)
    {
        if (rating is not null && !Ratings.Contains(rating))
            throw new LibraryException("Choose G, PG, PG-13 or R.", "invalid");
        if (on == true && !keys.Any)
            throw new LibraryException("This copy of Uncloud was built without GIPHY’s keys, so it can’t offer GIFs.", "invalid");
        if (on is { } turn)
        {
            if (turn) database.RemoveSetting(OffKey);
            else database.SetSetting(OffKey, DateTimeOffset.UtcNow.ToString("O"));
        }
        if (rating is not null) database.SetSetting(RatingKey, rating);
        return _state = Read();
    }

    private ChatGifState Read()
    {
        var rating = database.Setting(RatingKey) is { } chosen && Ratings.Contains(chosen) ? chosen : FirstRating;
        return new ChatGifState(keys.Any, keys.Any && database.Setting(OffKey) is null, rating);
    }

    private static string? Blank(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    /// <summary>
    /// What's kept for a GIF sent: its id at GIPHY, the address of a picture at one of GIPHY's own addresses over HTTPS,
    /// unchanged as GIPHY asks, its size, and its title and who put it on GIPHY, made plain and cut to length. Anything
    /// else is refused, so a message can't be made to load anything but a picture at GIPHY.
    /// </summary>
    internal static ChatGif Check(ChatGifInput gif)
    {
        static LibraryException Wrong() => new("That isn’t a GIF from GIPHY. Choose one again.", "invalid");
        if (gif.Id is not { Length: > 0 and <= 64 } id || !id.All(char.IsAsciiLetterOrDigit)) throw Wrong();
        if (gif.Url is not { Length: > 0 and <= LongestUrl } url
            || !Uri.TryCreate(url, UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || !address.IsDefaultPort
            || address.UserInfo.Length > 0
            || !PictureHosts.Contains(address.Host)
            || url.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw Wrong();
        if (gif.Width is not (> 0 and <= LargestSide) || gif.Height is not (> 0 and <= LargestSide)) throw Wrong();
        return new ChatGif(id, url, gif.Width.Value, gif.Height.Value, Cut(gif.Title, LongestTitle), Cut(gif.User, LongestUser));
    }

    private static string? Cut(string? text, int longest)
    {
        var plain = ChatService.Plain(text);
        if (plain.Length == 0) return null;
        return plain.Length <= longest ? plain : plain[..longest].TrimEnd() + "…";
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Keep(ChatGif gif) => JsonSerializer.Serialize(gif, Json);

    internal static ChatGif? Kept(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<ChatGif>(json, Json); }
        catch (JsonException) { return null; }
    }
}
