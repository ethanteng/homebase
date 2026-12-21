using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Homebase.Server;

/// <summary>
/// /api/photos (docs/ios.md, Backing up photos): what a phone's photos and videos are backed up through, and the screen that
/// shows them by day. Always the session's own camera roll: nothing here takes a path but the thumbnail, which is held to it.
/// </summary>
internal static class PhotoEndpoints
{
    /// <summary>Some photos, as a phone says which it means: about to be sent, or all sent.</summary>
    public sealed record PhonePhotos(IReadOnlyList<PhonePhoto>? Photos);

    public static void MapPhotos(this WebApplication app)
    {
        // The whole camera roll, the last taken first. It's asked for each time the app comes to the front and is mostly as it
        // was, so it's only sent when it isn't, and small.
        app.MapGet("/api/photos", async (HttpContext context, CurrentUser user, UserWorkspaces workspaces, PhotoThumbnails thumbnails,
            CancellationToken cancellationToken) =>
        {
            var library = workspaces.For(user.Account).Library;
            var photos = library.CameraRoll(cancellationToken);
            thumbnails.Tidy(library.Root, photos);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { library = library.LibraryMark(), photos }, Json);
            var tag = $"W/\"{Convert.ToHexStringLower(SHA256.HashData(body))[..32]}\"";
            context.Response.Headers.ETag = tag;
            context.Response.Headers.CacheControl = "private, no-cache";
            context.Response.Headers.Vary = "Accept-Encoding";
            if (context.Request.Headers.IfNoneMatch.ToString() == tag) return Results.StatusCode(StatusCodes.Status304NotModified);
            if (!StringWithQualityHeaderValue.TryParseList(context.Request.Headers.AcceptEncoding, out var takes)
                || !takes.Any(one => one.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) && one.Quality is not 0))
                return Results.Bytes(body, "application/json");
            using var small = new MemoryStream();
            await using (var gzip = new GZipStream(small, CompressionLevel.Fastest, leaveOpen: true)) await gzip.WriteAsync(body, cancellationToken);
            context.Response.Headers.ContentEncoding = "gzip";
            return Results.Bytes(small.ToArray(), "application/json");
        });

        // What's here already of some photos about to be sent: all, some, or none.
        app.MapPost("/api/photos/begin", async (PhonePhotos request, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(new { photos = await workspaces.For(user.Account).Library.BeginPhotosAsync(request.Photos, cancellationToken) }));

        // One file of one, as the request's body, from an offset on: a long video comes a piece at a time.
        app.MapPut("/api/photos/{id}", async (string id, string? name, long? taken, long? offset, long size, HttpContext context, CurrentUser user,
            UserWorkspaces workspaces, CancellationToken cancellationToken) =>
        {
            // The drive's room is what decides whether a video fits, which is checked as it arrives.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
            var bytes = await workspaces.For(user.Account).Library.ReceivePhotoAsync(
                id, name, context.Request.Body, context.Request.ContentLength, taken, offset ?? 0, size, cancellationToken);
            return Results.Ok(new { bytes });
        });

        // Puts those that have all arrived in the camera roll, and says where. One that hasn't is said to be nowhere.
        app.MapPost("/api/photos/finish", async (PhonePhotos request, CurrentUser user, UserWorkspaces workspaces, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var kept = await workspace.Library.KeepPhotosAsync(request.Photos, cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(new { photos = kept });
        });

        app.MapGet("/api/photos/thumbnail", async (string path, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            PhotoThumbnails thumbnails, CancellationToken cancellationToken) =>
        {
            var library = workspaces.For(user.Account).Library;
            if (!path.StartsWith(LibraryService.CameraRollFolder + "/", StringComparison.Ordinal))
                throw new LibraryException("That isn’t in your camera roll.", "not_found");
            var (stream, _) = await library.OpenFileAsync(path, cancellationToken);
            await using (stream)
                if (await thumbnails.ForAsync(library.Root, stream, cancellationToken) is { } jpeg)
                    try
                    {
                        context.Response.Headers.CacheControl = "private, max-age=31536000";
                        return Results.File(new FileStream(jpeg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), "image/jpeg");
                    }
                    // Let go of between being found and being opened.
                    catch (FileNotFoundException) { }
            throw new LibraryException("There’s no small picture of this.", "not_found");
        });
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
