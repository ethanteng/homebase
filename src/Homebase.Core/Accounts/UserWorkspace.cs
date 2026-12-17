using Homebase.Core.Notes;
using Homebase.Core.Providers;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Accounts;

/// <summary>
/// Everything that belongs to one account: their folder, their Dropbox connection, their
/// imports, the folders on this computer they bring files in from. Nothing here is shared with another account, and none of it can be reached without
/// a user id that came from an authenticated session.
/// </summary>
public sealed class UserWorkspace
{
    public string UserId { get; }
    public string Root { get; }
    public LibraryService Library { get; }
    /// <summary>The notes and to-do lists among this account's files.</summary>
    public NotesService Notes { get; }
    public IDropboxConnection Dropbox { get; }
    public ImportService Imports { get; }
    public ImportJobs Jobs { get; }
    /// <summary>Sizes of folders in the places this account brings files in from.</summary>
    public SourceSizes SourceSizes { get; } = new();
    /// <summary>The Evernote export files this account has put in its own files, as somewhere to bring notes in from.</summary>
    public EvernoteSource Evernote { get; }
    /// <summary>The zips this account has downloaded from iCloud, Google and Notion and put in its own files.</summary>
    public IReadOnlyList<ExportSource> Exports { get; }

    private readonly ImportPlaces _places;

    public UserWorkspace(
        string userId,
        string root,
        MetadataIndex index,
        ImportLog log,
        IDropboxConnection dropbox,
        ImportPlaces places,
        ILoggerFactory loggers,
        Func<string, StorageReport?>? space = null)
    {
        UserId = userId;
        Root = root;
        Dropbox = dropbox;
        _places = places;
        // Everybody's room comes out of the one allotment, so it is asked about rather than the drive.
        space ??= Storage.For;
        Library = new LibraryService(root, index) { Space = space };
        Library.Initialize();
        Notes = new NotesService(Library);
        Imports = new ImportService(Library, log, loggers.CreateLogger<ImportService>()) { Space = space };
        // One import at a time per account, rather than one for the whole host: somebody else
        // bringing a folder home is no reason to be told to wait.
        Jobs = new ImportJobs(Imports, loggers.CreateLogger<ImportJobs>());
        Evernote = new EvernoteSource(root, log);
        Exports =
        [
            new ExportSource(root, log, new AppleExport(), space), new ExportSource(root, log, new GoogleTakeout(), space),
            new ExportSource(root, log, new NotionExport(), space),
        ];
        // What was unpacked from zips that have gone since Uncloud last looked takes room nobody can see.
        foreach (var export in Exports)
            try
            {
                export.ForgetUnpacked();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or LibraryException)
            {
                // Tried again whenever the export is next read.
            }
    }

    /// <summary>The export of that name, such as iCloud's, or null.</summary>
    public ExportSource? Export(string? sourceId) =>
        Exports.FirstOrDefault(export => export.ProviderId == sourceId);

    /// <summary>
    /// The place a request names, as something the import engine can read. The id is the only thing
    /// a request gets to choose, and it has to match a folder this account added or one somebody
    /// shared with everyone — which is why no request can ever name a folder of its own.
    /// </summary>
    public IImportSource Source(string? sourceId) =>
        sourceId is null || sourceId.Length == 0 || sourceId == DropboxApi.ProviderName
            ? Dropbox
            : sourceId == EvernoteSource.ProviderName
                ? Evernote
                : Export(sourceId) is { } export
                    ? export
                    : _places.Open(_places.Require(sourceId, UserId));
}
