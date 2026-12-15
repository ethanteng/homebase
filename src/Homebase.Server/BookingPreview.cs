using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace Homebase.Server;

/// <summary>
/// The web app's page, called what a booking link is for (docs/calendar.md, The booking page). An app that shows a link in a
/// message reads the page without running it, so a name the page only gives itself once it's open is never seen there.
/// </summary>
internal static partial class BookingPreview
{
    private const string About = "Choose a time that works for you.";

    /// <param name="page">The web app's index.html.</param>
    /// <param name="title">Whatever the person called it, so it's written as text and never as HTML.</param>
    public static string Named(string page, string title)
    {
        var said = HtmlEncoder.Default.Encode(title);
        var named = Title().Replace(page, _ =>
            $"""
            <title>{said}</title>
                <meta property="og:site_name" content="Uncloud" />
                <meta property="og:title" content="{said}" />
                <meta property="og:description" content="{About}" />
            """, 1);
        return Description().Replace(named, _ => $"""<meta name="description" content="{About}" />""", 1);
    }

    [GeneratedRegex("<title>[^<]*</title>")]
    private static partial Regex Title();

    [GeneratedRegex("""<meta\s+name="description"\s+content="[^"]*"\s*/?>""")]
    private static partial Regex Description();
}
