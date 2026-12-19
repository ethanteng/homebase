using System.Text;
using Homebase.Core.Pages;
using Homebase.Core.Providers;

namespace Homebase.Core.Notes;

/// <summary>A file attached to a note that's there to be opened.</summary>
/// <param name="Href">What the note calls it by, as the note says it.</param>
public sealed record AttachedFile(string Href, long Size);

/// <summary>
/// What a file attached to a note is called. Any kind is taken but a web page: one beside a note is told from a note of
/// somebody's only by what the note links to (<see cref="NotesIndex"/>), and a note is never to go missing for it.
/// </summary>
internal static class NoteFiles
{
    /// <summary>The longest ending that's kept as one, in UTF-8 bytes, dot and all. Anything longer is just a name with a dot in it.</summary>
    private const int LongestEnding = 24;

    /// <summary>What to call it: the name it came with, as a file can be called on any computer it syncs to.</summary>
    public static string Name(string? name, int longest)
    {
        var typed = (name ?? "").Replace('\\', '/');
        typed = EvernoteSource.Clean(typed[(typed.LastIndexOf('/') + 1)..], int.MaxValue);
        var ending = Path.GetExtension(typed);
        if (Encoding.UTF8.GetByteCount(ending) > LongestEnding || ending.Contains(' ')) ending = "";
        var stem = EvernoteSource.Clean(typed[..^ending.Length], longest);
        var called = (stem.Length == 0 ? "File" : stem) + ending;
        return PageSource.IsPage(called)
            ? throw new LibraryException("Web pages can’t be attached to a note. Compress this one, then attach that.", "unreadable")
            : called;
    }
}
