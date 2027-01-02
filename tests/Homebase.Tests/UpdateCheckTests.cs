using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using Uncloud.Desktop;

namespace Homebase.Tests;

/// <summary>
/// The Mac app finding out there's a newer Uncloud to download: from the version file CI publishes
/// beside the disk images, said once in a window and in the menu after that, and never in the way
/// of anything else the app does when it can't find out.
/// </summary>
public sealed class UpdateCheckTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly DesktopPaths _paths;

    public UpdateCheckTests()
    {
        Directory.CreateDirectory(_temporary);
        _paths = new DesktopPaths(Path.Combine(_temporary, "AppData"), Path.Combine(_temporary, "Home", "Uncloud"));
    }

    [Fact]
    public async Task A_higher_version_is_offered_with_the_download_for_this_Mac()
    {
        var release = new Release("""{"version": "0.512", "build": "abc1234"}""");

        var update = await new UpdateCheck(new HttpClient(release), "0.498", Architecture.Arm64).CheckAsync(CancellationToken.None);

        Assert.Equal(new AvailableUpdate("0.512",
            new Uri("https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-arm64.dmg")), update);
        Assert.Equal([UpdateCheck.Feed], release.Asked);
        Assert.Equal(new Uri("https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-x64.dmg"),
            new UpdateCheck(new HttpClient(release), "0.498", Architecture.X64).Download);
    }

    [Theory]
    // Compared as numbers, not as text: 0.1000 comes after 0.999.
    [InlineData("0.512", "0.512")]
    [InlineData("0.1000", "0.999")]
    [InlineData("0.1000", "0.512")]
    [InlineData("1.1842", "0.1900")]
    public async Task The_same_version_or_an_older_one_is_not_offered(string mine, string published)
    {
        var release = new Release($$"""{"version": "{{published}}", "build": "abc1234"}""");

        Assert.Null(await new UpdateCheck(new HttpClient(release), mine, Architecture.Arm64).CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_build_that_was_not_packaged_never_asks()
    {
        var release = new Release("""{"version": "0.512"}""");
        var fromSource = new UpdateCheck(new HttpClient(release), null, Architecture.Arm64);

        Assert.False(fromSource.CanCheck);
        Assert.Null(await fromSource.CheckAsync(CancellationToken.None));
        Assert.Empty(release.Asked);
    }

    [Fact]
    public async Task No_answer_or_a_broken_one_fails_rather_than_saying_this_is_the_latest()
    {
        var check = (Release release) => new UpdateCheck(new HttpClient(release), "0.498", Architecture.Arm64).CheckAsync(CancellationToken.None);

        // The release part way through being replaced, before it has a version file again.
        await Assert.ThrowsAsync<HttpRequestException>(() => check(new Release("Not Found", HttpStatusCode.NotFound)));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => check(new Release("<html>")));
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => check(new Release("""{"build": "abc1234"}""")));
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => check(new Release("""{"version": "soon"}""")));
    }

    [Fact]
    public async Task A_copy_from_when_versions_began_with_0_is_offered_one_that_begins_with_1()
    {
        var release = new Release("""{"version": "1.1842", "build": "abc1234"}""");

        var update = await new UpdateCheck(new HttpClient(release), "0.1835", Architecture.Arm64).CheckAsync(CancellationToken.None);

        Assert.Equal("1.1842", update?.Version);
    }

    [Theory]
    [InlineData("0.512")]
    [InlineData("0.530")]
    public async Task A_newer_version_is_announced_once_until_an_update_is_installed(string installed)
    {
        var release = new Release("""{"version": "0.512", "build": "abc1234"}""");
        await using (var controller = Controller(release))
        {
            Assert.Null(controller.AvailableUpdate);
            await controller.CheckForUpdateAsync(CancellationToken.None);
            Assert.Equal("0.512", controller.AvailableUpdate?.Version);
            Assert.True(controller.ShouldAnnounceUpdate);

            controller.AnnouncedUpdate();
            Assert.False(controller.ShouldAnnounceUpdate);
            Assert.NotNull(controller.AvailableUpdate);

            // The menu asks every few seconds; the release is asked every few hours.
            await controller.CheckForUpdateAsync(CancellationToken.None);
            Assert.Single(release.Asked);
        }

        // Opened again, the same version isn't announced a second time.
        await using (var reopened = Controller(release))
        {
            await reopened.CheckForUpdateAsync(CancellationToken.None);
            Assert.NotNull(reopened.AvailableUpdate);
            Assert.False(reopened.ShouldAnnounceUpdate);
        }

        // Nor is one newer still, while neither has been installed. It takes the other's place, in
        // the menu and in what `uncloud status` reads.
        await using (var later = Controller(new Release("""{"version": "0.530", "build": "def5678"}""")))
        {
            await later.CheckForUpdateAsync(CancellationToken.None);
            Assert.Equal("0.530", later.AvailableUpdate?.Version);
            Assert.False(later.ShouldAnnounceUpdate);
            Assert.Equal("0.530", later.Settings.AnnouncedUpdate);
        }

        // The first download may have been saved before the next one was published.
        await using (var updated = Controller(new Release("""{"version": "0.541", "build": "0a1b2c3"}"""), installed))
        {
            await updated.CheckForUpdateAsync(CancellationToken.None);
            Assert.True(updated.ShouldAnnounceUpdate);
        }
    }

    [Fact]
    public async Task A_notice_saved_by_an_older_build_is_remembered_until_an_update_is_installed()
    {
        new DesktopSettings { AnnouncedUpdate = "0.512" }.Save(_paths);
        var release = new Release("""{"version": "0.530"}""");

        await using (var reopened = Controller(release))
        {
            await reopened.CheckForUpdateAsync(CancellationToken.None);
            Assert.False(reopened.ShouldAnnounceUpdate);
            Assert.Equal("0.530", reopened.Settings.AnnouncedUpdate);
        }

        await using var updated = Controller(release, "0.512");
        await updated.CheckForUpdateAsync(CancellationToken.None);
        Assert.True(updated.ShouldAnnounceUpdate);
    }

    [Fact]
    public async Task A_withdrawn_update_is_cleared_without_showing_another_notice()
    {
        new DesktopSettings { AnnouncedUpdate = "1.110" }.Save(_paths);
        await using (var controller = Controller(new Release("""{"version": "1.100"}"""), "1.100"))
        {
            await controller.CheckForUpdateAsync(CancellationToken.None);
            Assert.Null(controller.AvailableUpdate);
            Assert.Null(DesktopSettings.Load(_paths).AnnouncedUpdate);
        }

        await using var reopened = Controller(new Release("""{"version": "1.120"}"""), "1.100");
        await reopened.CheckForUpdateAsync(CancellationToken.None);
        Assert.Equal("1.120", reopened.AvailableUpdate?.Version);
        Assert.False(reopened.ShouldAnnounceUpdate);
    }

    [Fact]
    public async Task Not_being_able_to_check_changes_nothing_else()
    {
        await using var offline = Controller(new Release(new HttpRequestException("No route to host")));

        await offline.CheckForUpdateAsync(CancellationToken.None);

        Assert.Null(offline.AvailableUpdate);
        Assert.False(offline.ShouldAnnounceUpdate);
        Assert.Equal(DesktopMode.Unset, offline.Settings.Mode);
    }

    [Fact]
    public async Task Without_an_update_check_the_app_never_offers_one()
    {
        await using var controller = new DesktopController(_paths, _temporary, NullLoggerFactory.Instance, new HttpClient());

        await controller.CheckForUpdateAsync(CancellationToken.None);

        Assert.Null(controller.AvailableUpdate);
    }

    private DesktopController Controller(Release release, string current = "0.498") =>
        new(_paths, _temporary, NullLoggerFactory.Instance, new HttpClient(),
            updates: new UpdateCheck(new HttpClient(release), current, Architecture.Arm64));

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The mac-latest release, answering with a version file, an error, or no connection at all.</summary>
    private sealed class Release : HttpMessageHandler
    {
        private readonly string _body = "";
        private readonly HttpStatusCode _status = HttpStatusCode.OK;
        private readonly Exception? _failure;

        public Release(string body, HttpStatusCode status = HttpStatusCode.OK) => (_body, _status) = (body, status);
        public Release(Exception failure) => _failure = failure;

        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            if (_failure is not null) throw _failure;
            // As GitHub serves release files: not labelled as JSON.
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, System.Text.Encoding.UTF8, "application/octet-stream")
            });
        }
    }
}
