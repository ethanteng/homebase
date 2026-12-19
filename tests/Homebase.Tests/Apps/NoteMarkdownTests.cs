using Homebase.Core.Notes;
using Homebase.Core.Pages;

namespace Homebase.Tests.Apps;

/// <summary>A note as an app reads it and writes it: what Markdown can say goes there and back, and what it can't is known to be left.</summary>
public sealed class NoteMarkdownTests
{
    /// <summary>What the editor sends, as the page keeps it.</summary>
    private static string Kept(string sent) => PageMarkup.Render(sent);

    private static string There(string sent) => NoteMarkdown.Text(NoteMarkdown.Parts(Kept(sent)));

    [Theory]
    [InlineData("<h1>Lisbon in March</h1><p>We land at 10:40.</p>", "# Lisbon in March\n\nWe land at 10:40.")]
    [InlineData("<p>Two<br/>lines</p>", "Two\nlines")]
    [InlineData("<p><strong>Bold</strong>, <em>slanted</em>, <u>under</u>, <s>gone</s> and <code>a*b</code></p>",
        "**Bold**, *slanted*, <u>under</u>, ~~gone~~ and `a*b`")]
    [InlineData("<p><strong>Bold </strong>then not</p>", "**Bold** then not")]
    [InlineData("<ul><li><p>One</p><ul><li><p>Under it</p></li></ul></li><li><p>Two</p></li></ul>", "- One\n  - Under it\n- Two")]
    [InlineData("<ol start=\"3\"><li><p>Three</p></li><li><p>Four</p></li></ol>", "3. Three\n4. Four")]
    [InlineData("<ul><li data-checked=\"true\" data-done=\"2026-12-01T10:00:00Z\"><p>Done</p></li><li data-checked=\"false\"><p>Not</p></li></ul>", "- [x] Done\n- [ ] Not")]
    [InlineData("<ul><li data-checked=\"false\" data-day=\"2026-12-20\" data-time=\"15:00\" data-repeat=\"FREQ=WEEKLY;BYDAY=SU\"><p>Bins out</p></li></ul>",
        "- [ ] Bins out {2026-12-20 15:00 FREQ=WEEKLY;BYDAY=SU}")]
    [InlineData("<blockquote><p>Said</p><p>Twice</p></blockquote>", "> Said\n> \n> Twice")]
    [InlineData("<pre><code>a\n  b</code></pre>", "```\na\n  b\n```")]
    [InlineData("<hr/>", "---")]
    [InlineData("<p><a href=\"Lisbon%20files/Boarding%20passes.pdf\">Boarding passes.pdf</a></p>", "[Boarding passes.pdf](Lisbon%20files/Boarding%20passes.pdf)")]
    [InlineData("<p><img src=\"Lisbon%20files/tram.jpg\" alt=\"A tram\"/></p>", "![A tram](Lisbon%20files/tram.jpg)")]
    [InlineData("<table><tbody><tr><th data-colwidth=\"120\"><p>What</p></th><th><p>Cost</p></th></tr><tr><td><p>Tram | bus</p></td><td><p>€3</p></td></tr></tbody></table>",
        "| What | Cost |\n| --- | --- |\n| Tram \\| bus | €3 |")]
    [InlineData("<p>snake_case and 2 * 3 * 4 = 24</p>", "snake_case and 2 * 3 * 4 = 24")]
    [InlineData("<p># not a heading</p>", "\\# not a heading")]
    [InlineData("<p>1. not a list</p>", "1\\. not a list")]
    [InlineData("<p>- nor this</p>", "\\- nor this")]
    [InlineData("<p>a &lt;b&gt; &amp;amp; c</p>", "a \\<b\\> \\&amp; c")]
    [InlineData("<p>*starred*</p>", "\\*starred\\*")]
    public void A_note_reads_as_Markdown_that_says_the_same(string sent, string markdown)
    {
        var parts = NoteMarkdown.Parts(Kept(sent));
        Assert.Equal(markdown, NoteMarkdown.Text(parts));
        Assert.All(parts, part => Assert.True(part.Exact));
        Assert.Equal(NoteMarkdown.Signature(Kept(sent)), NoteMarkdown.Signature(NoteMarkdown.ToBody(markdown, Kept(sent))));
    }

    [Fact]
    public void Paragraphs_with_nothing_in_them_and_where_parts_start_and_end_stay_with_the_page()
    {
        const string sent = "<h1>T</h1><p></p><p>One</p><p></p><p></p><hr/><p>Two</p>";
        Assert.Equal("# T\n\nOne\n\n---\n\nTwo", There(sent));
        Assert.Equal(Kept(sent), string.Concat(NoteMarkdown.Parts(Kept(sent)).Select(part => part.Html)));
    }

    [Theory]
    [InlineData("<table><tbody><tr><th colspan=\"2\"><p>Both</p></th></tr><tr><td><p>a</p></td><td><p>b</p></td></tr></tbody></table>")]
    [InlineData("<table><tbody><tr><td><p>No headings</p></td></tr><tr><td><p>here</p></td></tr></tbody></table>")]
    [InlineData("<table><tbody><tr><th><p>a</p></th></tr><tr><td><ul><li><p>a list</p></li></ul></td></tr></tbody></table>")]
    public void What_Markdown_cant_say_is_known_not_to_be_said(string sent) => Assert.False(Assert.Single(NoteMarkdown.Parts(Kept(sent))).Exact);

    [Fact]
    public void A_picture_in_the_page_itself_goes_by_a_name_and_comes_back_whole()
    {
        var before = Kept("<p><img src=\"data:image/png;base64,iVBORw0KGgo=\" alt=\"Map\"/></p>");
        var markdown = NoteMarkdown.Text(NoteMarkdown.Parts(before));
        Assert.Equal("![Map](embedded-picture-1)", markdown);
        Assert.Equal(before, NoteMarkdown.ToBody(markdown, before));
    }

    [Fact]
    public void Embedded_pictures_have_distinct_placeholders_across_parts_and_survive_edits()
    {
        const string first = "data:image/png;base64,iVBORw0KGgo=";
        const string second = "data:image/png;base64,iVBORw0KGgoA";
        var before = Kept($"<p><img src=\"{first}\" alt=\"Map\"/> Hello</p><p>World <img src=\"{second}\" alt=\"Chart\"/></p>");
        var parts = NoteMarkdown.Parts(before);
        Assert.All(parts, part => Assert.True(part.Exact));
        Assert.Equal("![Map](embedded-picture-1) Hello\n\nWorld ![Chart](embedded-picture-2)", NoteMarkdown.Text(parts));
        var after = Homebase.Core.Apps.NotesForApps.Changed(before,
            [new Homebase.Core.Apps.AppNoteEdit("Hello\n\nWorld", "Goodbye\n\nWorld")], null, DateTimeOffset.UtcNow);
        Assert.Equal(Kept($"<p><img src=\"{first}\" alt=\"Map\"/> Goodbye</p><p>World <img src=\"{second}\" alt=\"Chart\"/></p>"), after);
    }

    [Fact]
    public void A_line_keeps_what_Markdown_doesnt_say_of_it()
    {
        var before = Kept("<ul><li data-checked=\"true\" data-done=\"2026-12-01T10:00:00Z\"><p>Passes</p></li>"
            + "<li data-checked=\"false\" data-day=\"2026-12-21\" data-repeat=\"FREQ=WEEKLY;BYDAY=SU\" data-turn=\"2026-12-20\" data-order=\"2026-12-21/5\"><p>Bins</p></li></ul>");
        var after = NoteMarkdown.ToBody("- [x] Passes\n- [ ] Bins {2026-12-21 FREQ=WEEKLY;BYDAY=SU}\n- [ ] Keys {2026-12-22 09:00}", before);
        Assert.Contains("data-done=\"2026-12-01T10:00:00Z\"", after);
        Assert.Contains("data-turn=\"2026-12-20\" data-order=\"2026-12-21/5\"", after);
        Assert.Contains("data-day=\"2026-12-22\" data-time=\"09:00\"", after);
        Assert.DoesNotContain("{", after);
    }

    [Fact]
    public void What_an_app_writes_is_only_ever_what_a_note_can_hold()
    {
        var body = NoteMarkdown.ToBody("""
            # Title
            #### Deep
            Line one
            line two <script>alert(1)</script> <u>under <b>b</b>
            ![spy](https://evil.test/?q=secret) [bad](javascript:alert(1)) <https://example.test>

            <div onclick="x()">raw</div>

            | a | b |
            |---|---|
            | 1 |
            """);
        Assert.Contains("<h3>Deep</h3>", body);
        Assert.Contains("Line one<br>line two &lt;script&gt;alert(1)&lt;/script&gt; <u>under &lt;b&gt;b&lt;/b&gt;", body);
        Assert.Contains("<a href=\"https://evil.test/?q=secret\" rel=\"noopener noreferrer\">spy</a>", body);
        Assert.DoesNotContain("<img", body);
        Assert.DoesNotContain("javascript:", body);
        Assert.Contains("&lt;div onclick=&quot;x()&quot;&gt;raw&lt;/div&gt;", body);
        Assert.Contains("<td><p>1</p></td><td><p></p></td>", body);
    }

    [Fact]
    public void A_page_from_somewhere_else_is_only_its_words()
    {
        var said = NoteMarkdown.Of("<html><head><title>x</title><style>p{}</style></head><body><nav>Menu</nav>Loose <b>words</b><div><p>In a box</p></div><script>no()</script></body></html>");
        Assert.Equal("Menu\n\nLoose **words**\n\nIn a box", said);
    }
}
