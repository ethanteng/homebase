using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Files;

/// <summary>The programs that read what .NET can't, where this host has them.</summary>
/// <param name="Reader">uncloud-reader, which the Mac app brings (tools/uncloud-reader): PDFs, scans and photos, with what's in macOS.</param>
/// <param name="Home">A folder for it to keep what macOS prepares for it, and nothing else.</param>
/// <param name="PdfToText">Poppler's pdftotext, on a Linux host that has it.</param>
public sealed record FileReaderPrograms(string? Reader, string? Home, string? PdfToText)
{
    /// <summary>What there is beside the server, or installed.</summary>
    public static FileReaderPrograms Find(string beside, string config)
    {
        var reader = Path.Combine(beside, "uncloud-reader");
        return new FileReaderPrograms(
            OperatingSystem.IsMacOS() && File.Exists(reader) ? reader : null, Path.Combine(config, "reader"),
            OperatingSystem.IsLinux() ? new[] { "/usr/bin/pdftotext", "/usr/local/bin/pdftotext" }.FirstOrDefault(File.Exists) : null);
    }
}

/// <summary>What came of reading a file.</summary>
/// <param name="Text">What it says, with a form feed at the end of each page, or null when that can't be known.</param>
/// <param name="Again">Whether it's worth trying another time: what went wrong wasn't the file's doing.</param>
public sealed record FileRead(string? Text, bool Again = false);

/// <summary>
/// Reads the words in files. What this host can't read in .NET is read by a program of its own, one file at a time: a file
/// made to break whatever opens it breaks only that, which is stopped when it takes too long, and which on a Mac can reach
/// neither the network nor anything it could change.
/// </summary>
public sealed class FileReader(FileReaderPrograms programs, ILogger<FileReader> logger) : IDisposable
{
    /// <summary>How long one file may take.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>The first it's asked for, when macOS has first to prepare what it recognizes words with, which takes it a minute or more.</summary>
    public TimeSpan FirstPatience { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How many files one go of the program reads, so that whatever it's kept of them goes.</summary>
    private const int FilesAGo = 500;

    /// <summary>
    /// Everything but the network, starting other programs, and changing anything outside its own folder. Reading isn't
    /// held to the one file: it's only ever asked for files that are the person's own, and answers to nobody but this.
    /// </summary>
    private const string Shut = "(version 1)(allow default)(deny network*)(deny process-fork)(deny file-write*)(allow file-write* (literal \"/dev/null\") (subpath (param \"HOME\")))";
    private const string Sandbox = "/usr/bin/sandbox-exec";

    private readonly SemaphoreSlim _turn = new(1, 1);
    private Process? _process;
    private int _read;
    private bool _warm;

    /// <summary>Whether this host can read a file of this name, whatever's in it.</summary>
    public bool Reads(string name) => FileWords.KindOf(name) switch
    {
        FileKind.None => false,
        FileKind.Pdf => programs.Reader is not null || programs.PdfToText is not null,
        FileKind.Picture => programs.Reader is not null,
        _ => true
    };

    /// <summary>A number for how this host reads a file, which is different once it can read it better: whatever was read before is read again.</summary>
    internal int Version(string name) => FileWords.KindOf(name) is FileKind.Pdf && programs.Reader is null ? 2 : 1;

    public async Task<FileRead> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var kind = FileWords.KindOf(path);
        try
        {
            if (!Reads(path) || new FileInfo(path).Length > FileWords.Largest(kind)) return new FileRead(null);
            return kind switch
            {
                FileKind.Pdf or FileKind.Picture when programs.Reader is not null => await AskAsync(path, cancellationToken),
                FileKind.Pdf => await PdfToTextAsync(path, cancellationToken),
                _ => new FileRead(await FileWords.ReadAsync(path, kind, cancellationToken))
            };
        }
        // Gone, or on a drive that's gone or asleep. If it's gone for good it won't be asked for again.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new FileRead(null, Again: true); }
    }

    private sealed record Answer(string? Text, string? Problem);
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web);

    private async Task<FileRead> AskAsync(string path, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            if (_process is null || _process.HasExited || _read >= FilesAGo) Start();
            var process = _process!;
            _read++;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(_warm ? Patience : FirstPatience);
            string? said;
            try
            {
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { path }).AsMemory(), limit.Token);
                await process.StandardInput.FlushAsync(limit.Token);
                said = await process.StandardOutput.ReadLineAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Stop();
                cancellationToken.ThrowIfCancellationRequested();
                logger.LogInformation("A file took too long to read, so it’s found only by its name");
                return new FileRead(null);
            }
            if (said is null)
            {
                Stop();
                return new FileRead(null);
            }
            var answer = JsonSerializer.Deserialize<Answer>(said, Format);
            // This Mac can't recognize words at all just now, which is nothing to do with the file.
            if (answer?.Problem == "recognition") return new FileRead(null, Again: true);
            _warm = true;
            return new FileRead(FileWords.Tidy(answer?.Text));
        }
        catch (JsonException)
        {
            Stop();
            return new FileRead(null);
        }
        finally { _turn.Release(); }
    }

    private void Start()
    {
        Stop();
        var start = new ProcessStartInfo
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        if (programs.Home is { } home)
        {
            Directory.CreateDirectory(home);
            // The real one, since that's what it's held to: /tmp is a link to /private/tmp.
            var real = PathPolicy.NormalizeRoot(home);
            start.Environment["HOME"] = real;
            start.Environment["CFFIXED_USER_HOME"] = real;
            if (File.Exists(Sandbox))
            {
                start.FileName = Sandbox;
                foreach (var argument in new[] { "-D", $"HOME={real}", "-p", Shut, programs.Reader! }) start.ArgumentList.Add(argument);
            }
        }
        if (start.FileName.Length == 0) start.FileName = programs.Reader!;
        _process = Process.Start(start) ?? throw new IOException("uncloud-reader didn’t start.");
        _process.ErrorDataReceived += (_, said) =>
        {
            // Why, never what was in the file.
            if (!string.IsNullOrWhiteSpace(said.Data)) logger.LogWarning("{Said}", said.Data);
        };
        _process.BeginErrorReadLine();
        _read = 0;
    }

    /// <summary>Lets the program go, with nothing left to read.</summary>
    public async Task RestAsync()
    {
        await _turn.WaitAsync();
        try { Stop(); }
        finally { _turn.Release(); }
    }

    private void Stop()
    {
        if (_process is null) return;
        if (!_process.HasExited) ProcessTree.Kill(_process);
        _process.Dispose();
        _process = null;
    }

    private async Task<FileRead> PdfToTextAsync(string path, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(programs.PdfToText!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in new[] { "-enc", "UTF-8", "-q", "--", path, "-" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("pdftotext didn’t start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            var text = new StringBuilder();
            var some = new char[16384];
            while (text.Length < FileWords.Longest && await process.StandardOutput.ReadAsync(some, limit.Token) is > 0 and var length) text.Append(some, 0, length);
            if (text.Length >= FileWords.Longest) return new FileRead(FileWords.Tidy(text.ToString()));
            await process.WaitForExitAsync(limit.Token);
            await errors;
            return new FileRead(process.ExitCode == 0 ? FileWords.Tidy(text.ToString()) : null);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new FileRead(null);
        }
        finally
        {
            if (!process.HasExited) ProcessTree.Kill(process);
        }
    }

    public void Dispose()
    {
        Stop();
        _turn.Dispose();
    }
}
