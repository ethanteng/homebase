using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Homebase.Core.Notes;

/// <summary>Some of a line's words: there before and after, put in (+), or taken out (-).</summary>
public sealed record DiffWords(string Text, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? Op = null);

/// <summary>A line of a note that's different from how it was.</summary>
/// <param name="At">
/// Which of the note's lines it is now, counting every paragraph, heading and block of code wherever it is, as the editor
/// counts them; for one that's gone, the line it was ahead of.
/// </param>
/// <param name="Box">Whether its box is ticked, for a line of a checklist.</param>
public sealed record DiffLine(
    int At, IReadOnlyList<DiffWords> Words, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Gone = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Box = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Marked = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DiffWords>? Details = null);

/// <param name="More">How many more lines are different than are given.</param>
public sealed record DiffLines(IReadOnlyList<DiffLine> Lines, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int More = 0);

/// <summary>
/// What's different between two versions of a note, a line at a time and then a word at a time, for its person to see what
/// an app did to it.
/// </summary>
public static partial class NoteDiff
{
    /// <summary>The most lines and characters one is kept with. One longer than this says how many more lines there are.</summary>
    private const int MostLines = 200, MostText = 30_000;
    /// <summary>The most one side is compared with the other: past this, lines are taken for gone and new.</summary>
    private const long MostCompared = 4_000_000;

    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web);

    /// <summary>A line, with what else of it can be different: what kind it is, and whether its box is ticked.</summary>
    private sealed record Line(string Text, string Kind, bool? Box, string Details)
    {
        public bool Looks(Line other) => Kind == other.Kind && Box == other.Box && Details == other.Details;
    }

    /// <param name="before">A page's body, or a whole page.</param>
    public static string Of(string before, string after) => JsonSerializer.Serialize(Compare(before, after), Format);

    public static DiffLines Compare(string before, string after)
    {
        var (old, now) = (Lines(before), Lines(after));
        var pairs = Common(old, now, MostCompared);
        // What each line's words are, worked out once however many others it's held against.
        var (oldWords, nowWords) = (new HashSet<string>?[old.Count], new HashSet<string>?[now.Count]);
        var lines = new List<DiffLine>();
        int at = 0, was = 0, text = 0, more = 0;
        foreach (var (from, to) in pairs.Append((old.Count, now.Count)))
        {
            Between(was, from, at, to);
            (was, at) = (from + 1, to + 1);
        }
        return new DiffLines(lines, more);

        void Add(DiffLine line)
        {
            text += line.Words.Sum(words => words.Text.Length) + (line.Details?.Sum(words => words.Text.Length) ?? 0);
            if (Full()) more++;
            else lines.Add(line);
        }

        bool Full() => lines.Count >= MostLines || text > MostText;

        // What's between two lines that are the same: each taken for the one it's most like, in order, as far as they go.
        void Between(int oldFrom, int oldTo, int newFrom, int newTo)
        {
            var i = oldFrom;
            for (var j = newFrom; j < newTo; j++)
            {
                var like = -1;
                for (var k = i; k < oldTo && k < i + 20; k++)
                    if (Alike(oldWords[k] ??= Meaning(old[k].Text), nowWords[j] ??= Meaning(now[j].Text))) { like = k; break; }
                if (like < 0)
                {
                    if (now[j].Text.Trim().Length > 0 || now[j].Details.Length > 0)
                        Add(new DiffLine(j, [new DiffWords(now[j].Text, "+")], Box: now[j].Box, Details: DetailChanges("", now[j].Details)));
                    continue;
                }
                for (; i < like; i++) Gone(i, j);
                i = like + 1;
                // Past what's kept, it's only whether it's different.
                if (Full())
                {
                    if (old[like] != now[j]) more++;
                    continue;
                }
                var words = Words(old[like].Text, now[j].Text);
                if (words.Count > 1 || words.Any(word => word.Op is not null) || !old[like].Looks(now[j]))
                    Add(new DiffLine(j, words, Box: now[j].Box, Marked: words.All(word => word.Op is null),
                        Details: DetailChanges(old[like].Details, now[j].Details)));
            }
            for (; i < oldTo; i++) Gone(i, newTo);
        }

        void Gone(int line, int before)
        {
            if (old[line].Text.Trim().Length > 0 || old[line].Details.Length > 0)
                Add(new DiffLine(before, [new DiffWords(old[line].Text, "-")], Gone: true, Box: old[line].Box, Details: DetailChanges(old[line].Details, "")));
        }
    }

    private static IReadOnlyList<DiffWords>? DetailChanges(string before, string after)
    {
        if (before == after) return null;
        var changes = new List<DiffWords>();
        if (before.Length > 0) changes.Add(new DiffWords(before, "-"));
        if (after.Length > 0) changes.Add(new DiffWords(after, "+"));
        return changes;
    }

    /// <summary>Every paragraph, heading and block of code of a page, in order, as the editor has them.</summary>
    private static List<Line> Lines(string html)
    {
        var lines = new List<Line>();
        foreach (var element in new HtmlParser().ParseDocument(NoteMarkdown.Body(html) ?? html).QuerySelectorAll("p, h1, h2, h3, pre"))
        {
            var text = new StringBuilder();
            var details = new List<string>();
            Read(element, text, details);
            bool? box = element.ParentElement is { LocalName: "li" } item && item.Children.FirstOrDefault() is { LocalName: "input" } input
                && input.NextElementSibling == element ? input.HasAttribute("checked") : null;
            if (box is not null && element.ParentElement is { } checklist)
                foreach (var (attribute, label) in new[] { ("data-day", "Date"), ("data-time", "Time"), ("data-repeat", "Repeat") })
                    if (checklist.GetAttribute(attribute) is { } value) details.Add($"{label}: {value}");
            lines.Add(new Line(text.ToString(), element.LocalName, box, string.Join("\n", details)));
        }
        return lines;

        static void Read(INode node, StringBuilder into, List<string> details)
        {
            foreach (var child in node.ChildNodes)
                if (child is IText words) into.Append(words.Data);
                else if (child is IElement { LocalName: "br" }) into.Append('\n');
                // One character for a picture, as the editor has one place for it.
                else if (child is IElement { LocalName: "img" } picture)
                {
                    into.Append('￼');
                    var src = picture.GetAttribute("src") ?? "";
                    if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        src = "embedded " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(src)))[..12];
                    details.Add($"Picture: {picture.GetAttribute("alt")} ({src})");
                }
                else
                {
                    if (child is IElement { LocalName: "a" } link && link.GetAttribute("href") is { } href)
                        details.Add($"Link: {link.TextContent} ({href})");
                    Read(child, into, details);
                }
        }
    }

    /// <summary>Which lines are the same in both, in order: as many as can be.</summary>
    private static List<(int Old, int New)> Common(List<Line> old, List<Line> now, long most)
    {
        var start = 0;
        while (start < old.Count && start < now.Count && old[start] == now[start]) start++;
        var end = 0;
        while (end < old.Count - start && end < now.Count - start && old[^(end + 1)] == now[^(end + 1)]) end++;
        var pairs = Enumerable.Range(0, start).Select(at => (at, at)).ToList();
        pairs.AddRange(Longest(old.Count - start - end, now.Count - start - end, (i, j) => old[start + i] == now[start + j], most)
            .Select(pair => (pair.Item1 + start, pair.Item2 + start)));
        pairs.AddRange(Enumerable.Range(0, end).Reverse().Select(back => (old.Count - 1 - back, now.Count - 1 - back)));
        return pairs;
    }

    /// <summary>The longest run of things that are the same in both and in the same order, not necessarily next to each other.</summary>
    private static List<(int, int)> Longest(int old, int now, Func<int, int, bool> same, long most)
    {
        var found = new List<(int, int)>();
        if (old == 0 || now == 0 || (long)old * now > most) return found;
        var lengths = new int[old + 1, now + 1];
        for (var i = old - 1; i >= 0; i--)
            for (var j = now - 1; j >= 0; j--)
                lengths[i, j] = same(i, j) ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
        for (int i = 0, j = 0; i < old && j < now;)
            if (same(i, j)) found.Add((i++, j++));
            else if (lengths[i + 1, j] >= lengths[i, j + 1]) i++;
            else j++;
        return found;
    }

    /// <summary>Whether two lines have enough in common to be one that was changed, rather than one gone and another new.</summary>
    private static bool Alike(HashSet<string> before, HashSet<string> after)
    {
        if (before.Count == 0 || after.Count == 0) return false;
        var shared = before.Count(after.Contains);
        return shared * 2 >= Math.Min(before.Count, after.Count) && shared * 4 >= Math.Max(before.Count, after.Count);
    }

    /// <summary>The words of a line that say something, whatever order they're in.</summary>
    private static HashSet<string> Meaning(string text) =>
        Word().Matches(text).Select(match => match.Value.ToLowerInvariant()).Where(word => char.IsLetterOrDigit(word[0])).ToHashSet(StringComparer.Ordinal);

    private static List<DiffWords> Words(string old, string now)
    {
        if (old == now) return [new DiffWords(now)];
        var (before, after) = (Word().Matches(old).Select(match => match.Value).ToArray(), Word().Matches(now).Select(match => match.Value).ToArray());
        var pairs = Longest(before.Length, after.Length, (i, j) => before[i] == after[j], MostCompared);
        // Nothing in common but the spaces isn't anything in common.
        if (!pairs.Any(pair => !string.IsNullOrWhiteSpace(before[pair.Item1]))) pairs.Clear();
        // What changed, and what it changed to, then what stayed after it; over again.
        var runs = new List<(string Was, string Now, string Stays)>();
        int i = 0, j = 0;
        foreach (var (from, to) in pairs.Append((before.Length, after.Length)))
        {
            var (was, said, stays) = (string.Concat(before[i..from]), string.Concat(after[j..to]), from < before.Length ? before[from] : "");
            if (was.Length + said.Length == 0 && runs.Count > 0) runs[^1] = runs[^1] with { Stays = runs[^1].Stays + stays };
            // With only a space between two changes it's one: three new words are one thing, not three.
            else if (runs.Count > 0 && said.Length > 0 && runs[^1] is { Now.Length: > 0, Stays: " " } last)
                runs[^1] = (last.Was.Length + was.Length == 0 ? "" : last.Was + " " + was, last.Now + " " + said, stays);
            else runs.Add((was, said, stays));
            (i, j) = (from + 1, to + 1);
        }
        return runs.SelectMany(run => new[] { new DiffWords(run.Was, "-"), new DiffWords(run.Now, "+"), new DiffWords(run.Stays) })
            .Where(words => words.Text.Length > 0).ToList();
    }

    [GeneratedRegex(@"\w+(?:[:.,'’-]\w+)*|\s+|[^\w\s]", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
