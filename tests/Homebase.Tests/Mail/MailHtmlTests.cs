using Homebase.Core.Mail;

namespace Homebase.Tests.Mail;

/// <summary>Somebody else's HTML cleaned before it's shown: nothing that runs, nothing that loads from elsewhere unasked.</summary>
public sealed class MailHtmlTests
{
    private static readonly IReadOnlyDictionary<string, int> NoParts = new Dictionary<string, int>();

    private static CleanMail Clean(string html, bool pictures = false, IReadOnlyDictionary<string, int>? parts = null) =>
        MailHtml.Clean(7, html, parts ?? NoParts, pictures);

    [Fact]
    public void Nothing_that_runs_or_sends_is_left()
    {
        var html = Clean("""
            <p onclick="steal()">Hello</p><script>steal()</script>
            <form action="https://elsewhere.test/collect"><input name="password"><button>Sign in</button></form>
            <iframe src="https://elsewhere.test/frame"></iframe><object data="https://elsewhere.test/x"></object>
            <video src="https://elsewhere.test/v.mp4"></video><base href="https://elsewhere.test/">
            <a href="javascript:steal()">Click</a><a href="https://elsewhere.test/page" ping="https://elsewhere.test/ping">Read</a>
            """).Html;

        Assert.Contains("Hello", html);
        foreach (var gone in new[] { "onclick", "script", "steal", "<form", "<input", "<button", "<iframe", "<object", "<video", "<base", "ping" })
            Assert.DoesNotContain(gone, html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("""<a href="https://elsewhere.test/page" target="_blank" rel="noopener noreferrer">Read</a>""", html);
    }

    [Fact]
    public void Pictures_from_the_internet_wait_until_asked_for_then_come_from_the_host()
    {
        const string html = """
            <img src="https://tracker.test/open.gif?who=ada" alt="Logo"><img src="https://tracker.test/open.gif?who=ada">
            <img srcset="https://cdn.test/a.png 1x, https://cdn.test/b.png 2x">
            <table><tr><td background="https://cdn.test/back.png">x</td></tr></table>
            """;

        var held = Clean(html);
        Assert.DoesNotContain("tracker.test", held.Html);
        Assert.DoesNotContain("cdn.test", held.Html);
        Assert.Contains("alt=\"Logo\"", held.Html);
        // A picture by srcset or by a table's background isn't kept at all.
        Assert.Equal(["https://tracker.test/open.gif?who=ada"], held.Pictures);
        Assert.DoesNotContain("srcset", held.Html);
        Assert.DoesNotContain("background", held.Html);

        var shown = Clean(html, pictures: true);
        Assert.DoesNotContain("tracker.test", shown.Html);
        Assert.Equal(2, shown.Html.Split("/api/mail/messages/7/pictures/0").Length - 1);
        Assert.DoesNotContain("cdn.test", shown.Html);
        Assert.Equal(held.Pictures, shown.Pictures);
    }

    [Fact]
    public void A_message_is_shown_with_at_most_fifty_pictures_from_the_internet()
    {
        var html = string.Concat(Enumerable.Range(0, 80).Select(number => $"<img src=\"https://tracker.test/{number}.gif\">"));

        var shown = Clean(html, pictures: true);
        Assert.Equal(MailHtml.MostPictures, shown.Pictures.Count);
        Assert.Contains($"/api/mail/messages/7/pictures/{MailHtml.MostPictures - 1}\"", shown.Html);
        Assert.DoesNotContain($"/api/mail/messages/7/pictures/{MailHtml.MostPictures}\"", shown.Html);
        Assert.DoesNotContain("tracker.test", shown.Html);
    }

    [Fact]
    public void Pictures_sent_in_the_message_come_from_the_copy()
    {
        var parts = new Dictionary<string, int> { ["logo@shop.test"] = 3 };
        var html = Clean("""<img src="cid:logo@shop.test"><img src="cid:missing@shop.test"><img src="data:image/png;base64,iVBORw0KGgo=">""",
            parts: parts).Html;

        Assert.Contains("""src="/api/mail/messages/7/attachments/3""", html);
        Assert.DoesNotContain("missing", html);
        Assert.Contains("data:image/png;base64,iVBORw0KGgo=", html);
    }

    [Fact]
    public void Styles_stay_but_load_nothing_from_elsewhere()
    {
        var clean = Clean("""
            <style>@import url(https://elsewhere.test/more.css); p { color: red; background: url(https://tracker.test/style.png) }</style>
            <p style="color: blue; background-image: url('https://tracker.test/inline.png')">Hi</p>
            """);

        Assert.Contains("color: rgba(255, 0, 0, 1)", clean.Html);
        Assert.Contains("color: rgba(0, 0, 255, 1)", clean.Html);
        Assert.DoesNotContain("elsewhere.test", clean.Html);
        Assert.DoesNotContain("tracker.test", clean.Html);
        Assert.DoesNotContain("@import", clean.Html);
    }

    [Fact]
    public void A_style_does_not_keep_an_address_just_because_the_link_does()
    {
        const string html = """
            <a href="https://tracker.test/pixel.png" style="color: green; background-image: url(https://tracker.test/pixel.png)">Read</a>
            <a href="https://tracker.test/set.png" style="background-image: image-set('https://tracker.test/set.png' 1x)">Also</a>
            """;

        var held = Clean(html);
        Assert.Contains("""href="https://tracker.test/pixel.png" """, held.Html);
        Assert.Contains("""href="https://tracker.test/set.png" """, held.Html);
        Assert.DoesNotContain("background", held.Html);
        Assert.DoesNotContain("image-set", held.Html);
        Assert.Equal(["https://tracker.test/pixel.png", "https://tracker.test/set.png"], held.Pictures);

        var shown = Clean(html, pictures: true);
        Assert.Contains("""href="https://tracker.test/pixel.png" """, shown.Html);
        Assert.Contains("/api/mail/messages/7/pictures/0", shown.Html);
        Assert.Contains("/api/mail/messages/7/pictures/1", shown.Html);
        Assert.DoesNotContain("url(https://tracker.test", shown.Html);
        Assert.Equal(held.Pictures, shown.Pictures);
    }

    [Fact]
    public void Nothing_leads_back_into_the_host()
    {
        var html = Clean("""
            <a href="/api/mail/accounts">Accounts</a><img src="/api/users"><img src="../api/host"><a href="mailto:ada@example.test">Write</a>
            <a href="data:text/html,hello">Data</a>
            <p style="background: url(/api/host/sign-out)">Styled</p><style>p { background-image: url('../api/users/me') }</style>
            """, pictures: true).Html;

        Assert.DoesNotContain("/api/mail/accounts", html);
        Assert.DoesNotContain("/api/users", html);
        Assert.DoesNotContain("api/host", html);
        Assert.DoesNotContain("data:text", html);
        Assert.DoesNotContain("sign-out", html);
        Assert.DoesNotContain("users/me", html);
        Assert.Contains("href=\"mailto:ada@example.test\"", html);
    }

    [Fact]
    public void Plain_text_is_shown_as_it_is_with_its_web_addresses_as_links()
    {
        var page = MailHtml.Page(7, null, "See https://example.test/a?b=1&c=2. <b>Not bold</b>\n  Indented", NoParts, pictures: false);

        Assert.Contains("""<a href="https://example.test/a?b=1&amp;c=2" target="_blank" rel="noopener noreferrer">https://example.test/a?b=1&amp;c=2</a>.""",
            page.Html);
        Assert.Contains("&lt;b&gt;Not bold&lt;/b&gt;\n  Indented", page.Html);
        Assert.StartsWith("<!DOCTYPE html>", page.Html);
    }
}
