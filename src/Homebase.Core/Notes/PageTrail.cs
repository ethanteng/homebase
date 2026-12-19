namespace Homebase.Core.Notes;

/// <summary>What became of a page saved.</summary>
/// <param name="Tag">The version it is now.</param>
/// <param name="Merged">
/// Whether lines ticked or changed elsewhere meanwhile were changed in what was sent too, so that the page isn't
/// quite what the editor has.
/// </param>
public sealed record SavedPage(string Tag, bool Merged);

/// <summary>A copy of a page that's kept beside it.</summary>
/// <param name="Made">Whether it was made just now, and not found to have been when the same was asked for before.</param>
public sealed record KeptCopy(string Path, bool Made);

/// <summary>
/// The versions of one page Uncloud has written lately and why, so that a save from an earlier one can tell a real
/// conflict from the same editor's own saves, and from a line ticked elsewhere (docs/notes.md, Saving as it's typed).
/// Kept in memory only, and only ever what Uncloud itself wrote: a version that came any other way ends the trail,
/// and a save from before it is refused as it always was.
/// </summary>
internal sealed class PageTrail(string tag)
{
    /// <summary>More than an editor left open falls behind by; past this its save is refused, and nothing is lost.</summary>
    private const int Longest = 500;

    /// <param name="Sitting">The open editor that saved it, or null for a save that didn't say.</param>
    /// <param name="Changes">What was done to single lines, when that's all that was; none when it was nothing an editor has.</param>
    private sealed record Step(string From, string To, string? Sitting, IReadOnlyList<LineChange>? Changes);

    private readonly List<Step> _steps = [];
    private string? _sitting;
    private long _number;
    private string _sent = "";
    private DateTimeOffset _keptAt;

    /// <summary>The version the page was when Uncloud last wrote it.</summary>
    public string Tag { get; private set; } = tag;

    /// <summary>When it was last looked up, in <see cref="Environment.TickCount64"/>, to let go of the oldest.</summary>
    public long Used { get; set; }

    /// <summary>
    /// The changes made to single lines since the version a save started from, for making again to what it sent, or
    /// null when anything else has happened to the page since and the save has to be refused.
    /// </summary>
    /// <param name="sent">A fingerprint of what was sent, by which the same save sent twice is known.</param>
    public IReadOnlyList<LineChange>? Since(string expected, string? sitting, long number, string sent)
    {
        if (expected == Tag) return sitting is not null && Late(sitting, number, sent) ? null : [];
        if (sitting is null) return null;
        // A page ticked and unticked is the same version twice. From the later one there's less to make again.
        var from = _steps.FindLastIndex(step => step.From == expected);
        if (from < 0) return null;
        var since = _steps.Skip(from).ToArray();
        if (since.Any(step => step.Changes is null && step.Sitting != sitting)) return null;
        // This editor has saved since, so unless this save is a newer one it's one it gave up on.
        if (since.Any(step => step.Changes is null) && Late(sitting, number, sent)) return null;
        return since.SelectMany(step => step.Changes ?? []).ToArray();
    }

    /// <summary>
    /// Whether a save is one its sitting gave up on, arriving after one it sent later. Its last one again isn't: a phone
    /// can send it twice by itself, never having heard the first had arrived, and it says nothing new.
    /// </summary>
    public bool Late(string sitting, long number, string sent) =>
        sitting == _sitting && number <= _number && (number != _number || sent != _sent);

    /// <summary>
    /// Whether the version about to be replaced may be one to keep: anything but what this same sitting wrote within
    /// the hour.
    /// </summary>
    public bool Keeps(string? sitting, DateTimeOffset now) =>
        sitting is null || sitting != _sitting || now - _keptAt >= LibraryService.KeepOneOfASittingPer;

    /// <param name="kept">Whether the version it replaced was looked at for keeping, from which the next hour counts.</param>
    public void Saved(string tag, string? sitting, long number, string sent, DateTimeOffset now, bool kept)
    {
        Add(new Step(Tag, tag, sitting, null));
        if (kept || sitting != _sitting) _keptAt = now;
        _number = sitting is not null && sitting == _sitting ? Math.Max(_number, number) : number;
        _sitting = sitting;
        _sent = sent;
    }

    /// <summary>Whether the version there is now is one this sitting wrote, or ticked lines of it.</summary>
    public bool Ends(string sitting) => _sitting == sitting;

    public void Changed(string tag, IReadOnlyList<LineChange> changes) => Add(new Step(Tag, tag, null, changes));

    /// <summary>The page is under another name, and says so inside, which no editor still at the old name can know.</summary>
    public void Renamed(string tag)
    {
        _steps.Clear();
        Tag = tag;
    }

    private void Add(Step step)
    {
        if (_steps.Count == Longest) _steps.RemoveAt(0);
        _steps.Add(step);
        Tag = step.To;
    }
}
