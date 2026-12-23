using System.Globalization;
using System.Text;

namespace Homebase.Core;

public sealed partial class LibraryService
{
    /// <summary>
    /// The most one search sends back. Past this many, typing more of the name is quicker than
    /// reading on, and a page of thousands of rows helps nobody.
    /// </summary>
    public const int SearchLimit = 500;

    // Case, accents and the width of a character don't count, as in Finder: “resume” finds “Résumé”.
    private const CompareOptions Loosely =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    /// <summary>
    /// Everything in a folder and in every folder under it, however deep, whose name holds each word
    /// of <paramref name="query"/>, in any order. What browsing leaves out — hidden entries, links,
    /// and folders that can't be read — searching leaves out too. Folders are gone through nearest
    /// first, so when there are more than <see cref="SearchLimit"/> it's the deepest that are left out.
    /// Walked afresh each time, as sizes are, since files arrive by routes Uncloud never sees.
    /// </summary>
    /// <param name="may">Whether whoever asks may have something, by where it is. What they may not isn't among the most there are.</param>
    public SearchResults Search(string? path, string? query, CancellationToken cancellationToken, Func<string, bool>? may = null)
    {
        var words = Normalized(query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) throw new LibraryException("Type part of a name to search for.");
        var fullPath = PathPolicy.Resolve(root, path);
        if (!Directory.Exists(fullPath))
            throw File.Exists(fullPath)
                ? new LibraryException("Only a folder can be searched.")
                : new LibraryException("This folder is no longer available.", "not_found");

        var found = new List<LibraryEntry>();
        var folders = new Queue<DirectoryInfo>([new DirectoryInfo(fullPath)]);
        while (folders.TryDequeue(out var folder))
        {
            FileSystemInfo[] children;
            // Moved, deleted or shut away since it was found, by a sync or an edit: skipped, as if it
            // weren't there, rather than losing everything found elsewhere.
            try { children = folder.GetFileSystemInfos("*", Countable); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (Unseen(entry)) continue;
                    var isDirectory = entry is DirectoryInfo;
                    if (isDirectory) folders.Enqueue((DirectoryInfo)entry);
                    if (!Holds(entry.Name, words) || may?.Invoke(Relative(entry.FullName)) == false) continue;
                    if (found.Count == SearchLimit) return new SearchResults(Relative(fullPath), found, Complete: false);
                    found.Add(new(entry.Name, Relative(entry.FullName), isDirectory,
                        isDirectory ? null : ((FileInfo)entry).Length, entry.LastWriteTimeUtc) { DriveConnected = DriveFolders.Listed(entry)?.Connected });
                }
                // Gone, or out of reach, between being listed and being looked at, or a name that isn't
                // text: as if it weren't there.
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
        return new SearchResults(Relative(fullPath), found, Complete: true);
    }

    private static bool Holds(string name, string[] words)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        name = Normalized(name);
        return words.All(word => compare.IndexOf(name, word, Loosely) >= 0);
    }

    // A Mac keeps “é” in a name as “e” and an accent, where it's typed as one character.
    private static string Normalized(string text) => text.Normalize(NormalizationForm.FormC);
}
