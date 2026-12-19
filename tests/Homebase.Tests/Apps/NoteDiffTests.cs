using Homebase.Core.Notes;
using Homebase.Core.Pages;

namespace Homebase.Tests.Apps;

/// <summary>What's different between two versions of a note, as its person is shown what an app did to it.</summary>
public sealed class NoteDiffTests
{
    private static string Said(string before, string after) => Said(NoteDiff.Compare(PageMarkup.Render(before), PageMarkup.Render(after)));

    private static string Said(DiffLines lines) => string.Join('\n', lines.Lines.Select(line =>
        $"{line.At}{(line.Gone ? "x" : "")}{(line.Box is { } box ? box ? "[x]" : "[ ]" : "")}{(line.Marked ? "!" : "")} "
        + string.Concat(line.Words.Select(words => words.Op is null ? words.Text : $"{{{words.Op}{words.Text}}}"))));

    [Fact]
    public void A_word_changed_a_sentence_added_and_a_new_line_are_each_said_where_they_are() => Assert.Equal(
        "1 We land at {-10:40}{+11:25} and take the metro.\n3 Keys are downstairs.{+ The address is Rua das Flores 18.}\n6[ ] {+Check in online}",
        Said("<h1>Lisbon</h1><p>We land at 10:40 and take the metro.</p><h2>Flat</h2><p>Keys are downstairs.</p><ul><li data-checked=\"true\"><p>Passes</p></li><li data-checked=\"false\"><p>Sign</p></li></ul>",
            "<h1>Lisbon</h1><p>We land at 11:25 and take the metro.</p><h2>Flat</h2><p>Keys are downstairs. The address is Rua das Flores 18.</p><ul><li data-checked=\"true\"><p>Passes</p></li><li data-checked=\"false\"><p>Sign</p></li><li data-checked=\"false\"><p>Check in online</p></li></ul>"));

    [Theory]
    [InlineData("<p>One</p><p>Two things</p><p>Three</p>", "<p>One</p><p>Three</p>", "1x {-Two things}")]
    [InlineData("<p>Milk</p>", "<p>Something else entirely</p>", "0 {+Something else entirely}\n1x {-Milk}")]
    [InlineData("<ul><li data-checked=\"false\"><p>Sign</p></li></ul>", "<ul><li data-checked=\"true\"><p>Sign</p></li></ul>", "0[x]! Sign")]
    [InlineData("<p>Plan</p>", "<h2>Plan</h2>", "0! Plan")]
    [InlineData("<p>Same</p>", "<p>Same</p>", "")]
    [InlineData("<p>a b c d e f</p>", "<p>a b x y z f</p>", "0 a b {-c d e}{+x y z} f")]
    [InlineData("<p>a b c d</p>", "<p>a d</p>", "0 a {-b c }d")]
    public void Lines_gone_new_and_marked_are_told_apart(string before, string after, string said) => Assert.Equal(said, Said(before, after));

    [Fact]
    public void A_link_destination_change_is_visible_even_when_the_label_is_identical()
    {
        var before = PageMarkup.Render("<p><a href=\"https://bank.example\">Sign in</a></p>");
        var after = PageMarkup.Render("<p><a href=\"https://other.example\">Sign in</a></p>");
        var line = Assert.Single(NoteDiff.Compare(before, after).Lines);
        Assert.True(line.Marked);
        Assert.Equal("Sign in", Assert.Single(line.Words).Text);
        Assert.Collection(line.Details!,
            removed => { Assert.Equal("-", removed.Op); Assert.Contains("https://bank.example", removed.Text); },
            added => { Assert.Equal("+", added.Op); Assert.Contains("https://other.example", added.Text); });
        Assert.Empty(NoteDiff.Compare(before, before).Lines);
    }

    [Fact]
    public void What_it_says_now_is_always_what_the_note_does()
    {
        var random = new Random(7);
        var words = new[] { "a", "bee", "sea", " ", "  ", ",", "dee", "\n" };
        string Text() => string.Concat(Enumerable.Range(0, random.Next(0, 14)).Select(_ => words[random.Next(words.Length)]));
        for (var round = 0; round < 2000; round++)
        {
            var now = Text();
            var before = $"<p>{Text().Replace("\n", "<br/>")}</p>";
            foreach (var line in NoteDiff.Compare(PageMarkup.Render(before), PageMarkup.Render($"<p>{now.Replace("\n", "<br/>")}</p>")).Lines.Where(line => !line.Gone))
                Assert.Equal(now, string.Concat(line.Words.Where(one => one.Op != "-").Select(one => one.Text)));
        }
    }

    [Fact]
    public void A_very_long_note_is_compared_in_no_time_and_kept_short()
    {
        var before = string.Concat(Enumerable.Range(0, 20_000).Select(at => $"<p>Line {at} says {at * 7}</p>"));
        var after = string.Concat(Enumerable.Range(0, 20_000).Select(at => $"<p>Other {at * 3} now {at * 11}</p>"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lines = NoteDiff.Compare(before, after);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        Assert.InRange(lines.Lines.Count, 1, 200);
        Assert.True(lines.More > 10_000);
    }
}
