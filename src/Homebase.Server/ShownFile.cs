using Homebase.Core;
using Homebase.Core.Sharing;

namespace Homebase.Server;

/// <summary>A file answered for showing in the page, rather than for downloading.</summary>
internal static class ShownFile
{
    /// <summary>
    /// A file shown in the page, from My files or a shared link: only the kinds that can't run anything on this
    /// address, sent as what they are. A photo browsers can't draw (HEIC, from an iPhone) is sent as a JPEG of it made
    /// on this host, where the host can make one; otherwise as itself, which Safari draws and other browsers say they
    /// can't.
    /// </summary>
    public static async Task<IResult> AnswerAsync(
        HttpContext context, LibraryService library, string path, PhotoPreviews previews, CancellationToken cancellationToken)
    {
        // Opened first, so a path that isn't allowed is turned away exactly as a download would be.
        var (stream, fileName) = await library.OpenFileAsync(path, cancellationToken);
        // Still ours until the result takes it. Stopping the request while a JPEG is made, or finding
        // the JPEG already trimmed, has to close whatever was opened on the way.
        Stream? owned = stream;
        try
        {
            if (SharePreview.Kind(fileName) is not { } kind || SharePreview.ContentType(fileName) is not { } type)
                return Results.Problem("This kind of file can’t be shown in a browser.", statusCode: StatusCodes.Status415UnsupportedMediaType);
            if (PhotoPreviews.NeedsConverting(fileName) && await previews.JpegForAsync(library.Root, stream, cancellationToken) is { } jpeg)
            {
                FileStream? converted = null;
                try
                {
                    converted = new FileStream(jpeg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Trimmed between being found and being opened. The photo itself is still here.
                }
                if (converted is not null)
                {
                    var photo = owned;
                    owned = converted;
                    await photo!.DisposeAsync();
                    type = "image/jpeg";
                    fileName = Path.ChangeExtension(fileName, ".jpg");
                }
            }
            context.Response.Headers.ContentSecurityPolicy = SharePreview.Policy(kind);
            context.Response.Headers.ContentDisposition =
                new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline") { FileNameStar = fileName }.ToString();
            var result = Results.File(owned!, type, enableRangeProcessing: true);
            owned = null;
            return result;
        }
        finally
        {
            if (owned is not null) await owned.DisposeAsync();
        }
    }
}
