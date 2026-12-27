using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Uncloud.Cli;
using Uncloud.Desktop;

namespace Homebase.Tests;

/// <summary>
/// The uncloud command: what it says and what it refuses. That it installs, connects and syncs on a real Linux
/// computer is for scripts/smoke-linux.sh.
/// </summary>
public sealed class LinuxCommandTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly DesktopPaths _paths;
    private readonly StringWriter _said = new();
    private readonly StringWriter _complained = new();
    private readonly NoService _service = new();

    public LinuxCommandTests()
    {
        Directory.CreateDirectory(_temporary);
        _paths = new DesktopPaths(Path.Combine(_temporary, "AppData"), Path.Combine(_temporary, "Home", "Uncloud"));
    }

    [Fact]
    public async Task What_it_does_not_know_is_an_error_and_help_is_not()
    {
        Assert.Equal(Commands.Fine, await RunAsync("help"));
        Assert.Contains("uncloud connect ADDRESS", _said.ToString());
        Assert.Equal(Commands.Misused, await RunAsync("start", "now"));
        Assert.Contains("“start now”", _complained.ToString());

        foreach (var wrong in new string[][] { ["connect"], ["connect", "ftp://a"], ["connect", "https://a.example", "--code"], ["connect", "https://a.example", "https://b.example"],
            ["connect", "https://a.example", "--folder"], ["sync"], ["unsync"], ["sync", "--all"], ["sync", "a", "b"] })
            Assert.Equal(Commands.Misused, await RunAsync(wrong));
        Assert.False(Directory.Exists(_paths.AppData));
    }

    [Fact]
    public async Task Unconnected_it_says_so_with_a_code_of_its_own()
    {
        // scripts/linux/install.sh goes by it before uninstalling, and systemd so as not to start it again.
        foreach (var command in new[] { "status", "pause", "resume", "disconnect", "run", "sync .", "unsync ." })
            Assert.Equal(Commands.NotConnected, await RunAsync(command.Split(' ')));
        Assert.Equal(3, Commands.NotConnected);
    }

    [Fact]
    public async Task Connected_already_it_does_not_connect_again()
    {
        Connected();

        Assert.Equal(Commands.Failed, await RunAsync("connect", "https://other.example"));

        Assert.Contains("https://home.example", _complained.ToString());
        Assert.Equal("https://home.example", DesktopSettings.Load(_paths).Address);
    }

    [Fact]
    public async Task A_folder_another_Syncthing_keeps_is_left_to_it()
    {
        Directory.CreateDirectory(Path.Combine(_paths.Files, ".stfolder"));

        Assert.Equal(Commands.Failed, await RunAsync("connect", "https://home.example"));

        Assert.Contains("Another Syncthing", _complained.ToString());
        Assert.False(DesktopSettings.Load(_paths).IsPaired);
    }

    [Fact]
    public async Task Connect_rejects_a_link_at_the_sync_root()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary, "Elsewhere")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.Files)!);
        Directory.CreateSymbolicLink(_paths.Files, elsewhere);

        Assert.Equal(Commands.Failed, await RunAsync("connect", "https://home.example"));

        Assert.Contains("symbolic links", _complained.ToString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Assert.False(DesktopSettings.Load(_paths).IsPaired);
    }

    [Fact]
    public async Task A_folder_that_cannot_sync_stops_connecting_before_anybody_is_asked()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "Home", "projects", "inner")).Parent!.FullName;
        foreach (var (folders, why) in new (string[], string)[]
        {
            ([Path.Combine(_temporary, "nowhere")], "no folder"),
            ([Path.Combine(_temporary, "Home")], "Uncloud’s own files"),
            ([projects, Path.Combine(projects, "inner")], "inside the other")
        })
        {
            _complained.GetStringBuilder().Clear();
            Assert.Equal(Commands.Failed, await RunAsync(["connect", "https://home.example", .. folders.SelectMany(folder => new[] { "--folder", folder })]));
            Assert.Contains(why, _complained.ToString());
        }
        Assert.False(DesktopSettings.Load(_paths).IsPaired);
        Assert.False(Directory.Exists(_paths.Files));
        Assert.Empty(Directory.EnumerateFiles(projects, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Syncing_a_folder_needs_Uncloud_running()
    {
        Connected();
        Assert.Equal(Commands.Failed, await RunAsync("sync", _temporary));
        Assert.Contains("isn’t running", _complained.ToString());
    }

    [Fact]
    public async Task One_thing_at_a_time_works_on_this_computers_Uncloud()
    {
        Directory.CreateDirectory(_paths.AppData);
        using var running = new FileStream(Path.Combine(_paths.AppData, "app.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(Commands.Failed, await RunAsync("connect", "https://home.example"));

        Assert.Contains("already running", _complained.ToString());
    }

    [Fact]
    public async Task Status_says_when_it_is_not_running_and_when_there_is_a_newer_one()
    {
        Connected("0.600");

        Assert.Equal(Commands.Failed, await RunAsync("status"));

        Assert.Contains("isn’t running", _said.ToString());
        Assert.Contains("Ada at https://home.example", _said.ToString());
        Assert.Contains("Uncloud 0.600 is available", _said.ToString());
        Assert.Contains(Commands.Installer, _said.ToString());

        // Updated since it was told of that one.
        _said.GetStringBuilder().Clear();
        Assert.Equal(Commands.Failed, await RunAsync(["status"], "0.600 (abc1234)"));
        Assert.DoesNotContain("is available", _said.ToString());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("""{"state":"idle"}""", false)]
    [InlineData("""{"state":"idle","localFiles":4,"localBytes":42}""", true)]
    public async Task Status_requires_current_folder_counts_and_state(string? folderStatus, bool known)
    {
        Connected();
        Directory.CreateDirectory(_paths.Syncthing);
        await File.WriteAllTextAsync(Path.Combine(_paths.Syncthing, "config.xml"), "<configuration><gui><apikey>test</apikey></gui></configuration>");
        using var http = new HttpClient(new Asked(folderStatus));
        var command = new Commands(_paths, _temporary, null, http, NullLoggerFactory.Instance, _service, _said, _complained);

        Assert.Equal(known ? Commands.Fine : Commands.Failed, await command.RunAsync(["status"], CancellationToken.None));
        if (known)
        {
            Assert.Contains("Up to date", _said.ToString());
            Assert.Contains("4 files, 42 bytes", _said.ToString());
        }
        else
        {
            Assert.Contains("Couldn’t check sync status for Documents", _said.ToString());
            Assert.DoesNotContain("Up to date", _said.ToString());
            Assert.DoesNotContain("0 files", _said.ToString());
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("""{"remoteState":"unknown"}""", false)]
    [InlineData("""{"remoteState":"valid","completion":100,"needBytes":0,"needItems":0,"needDeletes":0}""", true)]
    public async Task Status_requires_the_hosts_progress_for_offered_folders(string? progress, bool known)
    {
        Connected();
        Directory.CreateDirectory(_paths.Syncthing);
        await File.WriteAllTextAsync(Path.Combine(_paths.Syncthing, "config.xml"), "<configuration><gui><apikey>test</apikey></gui></configuration>");
        var offered = JsonSerializer.Serialize(new[] { new { id = "from-self-docs", label = "Documents", path = Path.Combine(_temporary, "Documents") } });
        using var http = new HttpClient(new Asked("""{"state":"idle","localFiles":4,"localBytes":42}""", offered, progress));
        var command = new Commands(_paths, _temporary, null, http, NullLoggerFactory.Instance, _service, _said, _complained);

        Assert.Equal(known ? Commands.Fine : Commands.Failed, await command.RunAsync(["status"], CancellationToken.None));
        if (known) Assert.Contains("Up to date", _said.ToString());
        else
        {
            Assert.Contains("Couldn’t check sync progress on Uncloud for Documents", _said.ToString());
            Assert.DoesNotContain("Up to date", _said.ToString());
        }
    }

    [Fact]
    public async Task Disconnecting_that_cannot_stop_the_service_changes_nothing()
    {
        Connected();
        _service.Available = _service.Running = true;
        _service.StopProblem = "Access denied";

        Assert.Equal(Commands.Failed, await RunAsync("disconnect"));

        Assert.Contains("Access denied", _complained.ToString());
        Assert.True(DesktopSettings.Load(_paths).IsPaired);
        Assert.True(_service.Running);
    }

    [Fact]
    public async Task Told_to_stop_while_it_is_starting_the_service_ends_well()
    {
        Connected();
        using var stopping = new CancellationTokenSource();
        stopping.Cancel();

        Assert.Equal(Commands.Fine, await RunAsync(["run"], "0.498 (abc1234)", stopping.Token));
    }

    [Fact]
    public async Task Run_exits_unsuccessfully_when_Syncthing_cannot_read_its_configuration()
    {
        Connected();
        Directory.CreateDirectory(_paths.Syncthing);
        await File.WriteAllTextAsync(Path.Combine(_paths.Syncthing, "config.xml"), "<configuration>");
        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(Commands.Failed, await RunAsync(["run"], "0.498", stopping.Token));
        Assert.NotEmpty(_complained.ToString());
    }

    [Fact]
    public void The_code_to_scan_is_drawn_black_on_white_and_square()
    {
        var lines = Commands.Qr(new Uri("https://home.example.ts.net/?pair=AbCdEfGhIjKlMnOpQrStUv")).TrimEnd('\n').Split('\n');

        var drawn = lines.Select(line => line.Replace("  \e[38;5;16;48;5;231m", "").Replace("\e[0m", "")).ToArray();
        Assert.All(drawn, line => Assert.Equal(drawn[0].Length, line.Length));
        Assert.Equal((drawn[0].Length + 1) / 2, drawn.Length);
        // A phone needs the white margin around it to find it at all.
        Assert.All(drawn, line => Assert.True(line.StartsWith("    ") && line.EndsWith("    ")));
        Assert.True(string.IsNullOrWhiteSpace(drawn[0]) && string.IsNullOrWhiteSpace(drawn[^1]));
        // Fits a terminal of the usual width.
        Assert.True(drawn[0].Length + 2 <= 80);
    }

    [Fact]
    public async Task The_Linux_command_hears_of_its_own_releases_and_not_the_Macs()
    {
        var asked = new Asked();
        var update = await UpdateCheck.ForLinux(new HttpClient(asked), "0.498").CheckAsync(CancellationToken.None);

        Assert.Equal("0.512", update!.Version);
        Assert.Equal(UpdateCheck.LinuxFeed, Assert.Single(asked.For));
        Assert.Contains("/linux-latest/", UpdateCheck.LinuxFeed.ToString());
        Assert.Contains("/mac-latest/", UpdateCheck.Feed.ToString());
    }

    private void Connected(string? announced = null) => new DesktopSettings
    {
        Mode = DesktopMode.Computer, Address = "https://home.example", AccountName = "Ada", HostDeviceId = FakeSyncthing.Self, AnnouncedUpdate = announced
    }.Save(_paths);

    private Task<int> RunAsync(params string[] args) => RunAsync(args, "0.498 (abc1234)");

    private Task<int> RunAsync(string[] args, string version, CancellationToken cancellationToken = default) => new Commands(_paths, _temporary, version,
        new HttpClient(new Asked()), NullLoggerFactory.Instance, _service, _said, _complained) { Draws = false }
        .RunAsync(args, cancellationToken);

    private sealed class NoService : IBackgroundService
    {
        public bool Available { get; set; }
        public bool Running { get; set; }
        public string? StopProblem { get; set; }

        public Task<bool> IsAvailableAsync() => Task.FromResult(Available);
        public Task<bool> IsRunningAsync() => Task.FromResult(Running);
        public Task<string?> StartAsync() { Running = true; return Task.FromResult<string?>(null); }
        public Task<string?> StopAsync() { if (StopProblem is null) Running = false; return Task.FromResult(StopProblem); }
        public Task<bool> OutlastSignOutAsync() => Task.FromResult(true);
    }

    private sealed class Asked(string? folderStatus = null, string? folders = null, string? progress = null) : HttpMessageHandler
    {
        public List<Uri> For { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            For.Add(request.RequestUri!);
            var content = request.RequestUri!.AbsolutePath switch
            {
                "/rest/system/status" => """{"myID":"self"}""",
                "/rest/system/connections" => $$"""{"connections":{"{{FakeSyncthing.Self}}":{"connected":true} } }""",
                "/rest/config/devices" => $$"""[{"deviceID":"{{FakeSyncthing.Self}}","name":"Host"}]""",
                "/rest/config/folders" => folders ?? """[{"id":"documents","label":"Documents"}]""",
                "/rest/db/status" => folderStatus,
                "/rest/db/completion" => progress,
                _ => null
            };
            if (content is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
            return Task.FromResult(request.RequestUri.AbsolutePath.EndsWith("/version.json", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { version = "0.512", build = "abc1234" }) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}
