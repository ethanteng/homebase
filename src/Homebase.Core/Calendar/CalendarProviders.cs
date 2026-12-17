namespace Homebase.Core.Calendar;

/// <summary>How a calendar service is reached.</summary>
public enum CalendarKind
{
    /// <summary>Google's Calendar API, signed in to through Google.</summary>
    Google,
    /// <summary>CalDAV, with an app password.</summary>
    CalDav,
    /// <summary>A link to the whole calendar as an iCalendar file, read only.</summary>
    Feed,
    /// <summary>Uncloud's own, kept here and nowhere else.</summary>
    Own,
}

/// <summary>A calendar service people already have, and how Uncloud reaches it.</summary>
/// <param name="Server">Where its CalDAV starts, for one Uncloud knows; null for one to type in.</param>
/// <param name="Hint">What it wants to connect, and where that's made, said when it refuses.</param>
public sealed record CalendarProvider(string Id, string Name, CalendarKind Kind, Uri? Server, string Hint)
{
    /// <summary>What it's called beside what's in it: Google, rather than Google Calendar.</summary>
    public string Short => Name.EndsWith(" Calendar", StringComparison.Ordinal) ? Name[..^" Calendar".Length] : Name;
}

/// <summary>The services Uncloud knows how to reach (docs/calendar.md, Connecting calendars).</summary>
public static class CalendarProviders
{
    public const string Google = "google";
    internal const string ICloud = "icloud";
    public const string Proton = "proton";
    public const string Feed = "feed";
    public const string Custom = "custom";
    public const string Uncloud = "uncloud";

    public static readonly IReadOnlyList<CalendarProvider> All =
    [
        new(Google, "Google Calendar", CalendarKind.Google, null, "Sign in with Google."),
        new(ICloud, "iCloud Calendar", CalendarKind.CalDav, new Uri("https://caldav.icloud.com/"),
            "iCloud needs an app-specific password. Make one at account.apple.com, under Sign-In and Security."),
        new("fastmail", "Fastmail", CalendarKind.CalDav, new Uri("https://caldav.fastmail.com/"),
            "Fastmail needs an app password that’s allowed to use calendars. Make one in Fastmail’s Settings, under Privacy & Security."),
        // Other regions are served from other domains (calendar.zoho.eu, calendar.zoho.in…), typed in as the server.
        new("zoho", "Zoho Calendar", CalendarKind.CalDav, new Uri("https://calendar.zoho.com/caldav/"),
            "Zoho needs your account password, or an application-specific password if you use two-factor " +
            "authentication. Make one in Zoho’s account settings, under Security."),
        new(Proton, "Proton Calendar", CalendarKind.Feed, null,
            "In Proton Calendar’s settings, open the calendar, choose Share with anyone, and copy the link it makes."),
        new(Feed, "Calendar link", CalendarKind.Feed, null, "Paste the calendar’s iCal address, which usually ends in .ics."),
        new(Custom, "Other", CalendarKind.CalDav, null, "Check the address, the password and the server."),
    ];

    /// <summary>What everybody's own calendar is kept by. It isn't among the rest, since there's nothing to connect.</summary>
    internal static readonly CalendarProvider Own = new(Uncloud, "Uncloud", CalendarKind.Own, null, "");

    /// <summary>The provider with this id, or null.</summary>
    public static CalendarProvider? Find(string? id) =>
        All.FirstOrDefault(provider => provider.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The service whose own CalDAV server this is, or null for one Uncloud doesn't know: typed in, it's still that
    /// service, with what's known about how it works.
    /// </summary>
    internal static CalendarProvider? At(Uri server) => CalDav.IsICloudOrigin(server)
        ? Find(ICloud)
        : All.FirstOrDefault(provider => provider.Server is { } known && CalendarHttp.SameOrigin(known, server));

    /// <summary>The service an address is plainly at, with the guesses Mail makes, or null when its domain doesn't say.</summary>
    public static CalendarProvider? ForAddress(string address) => Mail.MailProviders.ForAddress(address)?.Id switch
    {
        Mail.MailProviders.Gmail => Find(Google),
        Mail.MailProviders.Proton => Find(Proton),
        ICloud => Find(ICloud),
        "fastmail" => Find("fastmail"),
        "zoho" => Find("zoho"),
        _ => null,
    };
}
