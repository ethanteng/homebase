using System.ComponentModel;
using Homebase.Core.Apps;
using ModelContextProtocol.Server;

namespace Homebase.Server;

/// <summary>What a connected app can do with files (docs/connected-apps.md, What an app can do): find them, and nothing else.</summary>
[McpServerToolType]
internal sealed class AppFileTools(FilesForApps files, IHttpContextAccessor context)
{
    [McpServerTool(Name = "search_files", Title = "Search files", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Finds the person's files and folders by name and, where it's been allowed, by what's in them: documents, PDFs, text, and words in scans "
        + "and photos. Every word has to be in the name, or in what the file says as a word or the start of one, so a few distinctive words find more "
        + "than a whole sentence. Gives the parts of each that have those words, never a whole file: to learn more, search again for what else it would "
        + "say. Files can't be opened or changed here; give the person the link to one.")]
    public Task<AppFilesFound> Search(
        [Description("Words to look for.")] string query,
        [Description("Only in this folder and those in it, such as House/Roof.")] string? folder = null,
        [Description("How many to list, up to 50. 20 unless said.")] int? limit = null,
        [Description("The next of an earlier answer, with everything else the same, for the page after it.")] string? next = null,
        CancellationToken cancellationToken = default) =>
        AppTools.Told(() => files.SearchAsync(AppTools.Caller(context), query, folder, limit, next, cancellationToken));
}

/// <summary>Keeps up with what's in the files of people who let an app look inside them (docs/connected-apps.md, What's inside files).</summary>
internal sealed class FilesHost(FilesForApps files, ILogger<FilesHost> logger) : BackgroundService
{
    /// <summary>How often the files are looked through when nobody is searching them, so there's little to wait for when somebody does.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await files.KeepUpAsync(stoppingToken)) await files.SleepAsync(Every, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning(error, "Reading what’s in people’s files stopped, and will be tried again");
                await files.SleepAsync(TimeSpan.FromMinutes(10), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
