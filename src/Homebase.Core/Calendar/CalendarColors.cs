using Homebase.Core.Mail;

namespace Homebase.Core.Calendar;

/// <summary>
/// The colors a calendar can be marked with (docs/calendar.md, Connecting calendars): the eight a mail account has, and
/// eight more, since somebody has more calendars than accounts. White words read on every one, in light and dark alike.
/// A new calendar takes the first none of the person's others has, Mail's first.
/// </summary>
public static class CalendarColors
{
    public static readonly IReadOnlyList<string> All =
        [.. MailColors.All, "red", "sky", "olive", "indigo", "magenta", "brown", "lavender", "plum"];

    public static bool IsColor(string? color) => color is not null && All.Contains(color);

    /// <summary>The first color none of these has; once every one is taken, round again.</summary>
    public static string Next(IReadOnlyCollection<string> taken) =>
        All.FirstOrDefault(color => !taken.Contains(color)) ?? All[taken.Count % All.Count];
}
