using MailKit;
using MailKit.Net.Imap;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>
/// Waits on one folder with IDLE, on a connection of its own, and tells the account's copy whenever the server says
/// something changed there. It reads nothing itself: the copy does, so everything an account writes is written in
/// one place, in order. A push that comes late or not at all is caught anyway, because the copy also asks every
/// couple of minutes. MailKit's idle session restarts IDLE every 9 minutes, before servers or routers drop it.
/// </summary>
internal sealed class MailWatcher : IAsyncDisposable
{
    private readonly MailAccount _account;
    private readonly string _folder;
    private readonly Func<string?> _password;
    private readonly MailOptions _options;
    private readonly Action _changed;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;

    public MailWatcher(MailAccount account, string folder, Func<string?> password, MailOptions options, Action changed, ILogger logger)
    {
        _account = account;
        _folder = folder;
        _password = password;
        _options = options;
        _changed = changed;
        _logger = logger;
    }

    public string Folder => _folder;

    public void Start() => _running ??= Task.Run(() => RunAsync(_stop.Token));

    public async ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested) await _stop.CancelAsync();
        if (_running is not null)
        {
            try { await _running; }
            catch (OperationCanceledException) { /* Stopped, as asked. */ }
        }
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var retry = _options.RetryAfter;
        while (!stop.IsCancellationRequested)
        {
            using var imap = new ImapClient();
            try
            {
                var password = _password() ?? throw new LibraryException("The account's password can't be read.", "host_key");
                await MailSignIn.ConnectAsync(imap,
                    MailProviders.Find(_account.ProviderId) ?? MailProviders.Find(MailProviders.Custom)!, _account.Imap, _options, stop);
                IMailFolder folder;
                // Signing in and opening the folder get the same limit as reaching the server: a server that stalls
                // here would otherwise leave this watcher waiting for good instead of trying again.
                using (var opening = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    opening.CancelAfter(_options.Timeout);
                    try
                    {
                        await imap.AuthenticateAsync(_account.Username, password, opening.Token);
                        folder = _folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase)
                            ? imap.Inbox
                            : await imap.GetFolderAsync(_folder, opening.Token);
                        await folder.OpenAsync(FolderAccess.ReadOnly, opening.Token);
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        throw new TimeoutException($"{_account.Imap.Host} didn't respond in time.");
                    }
                }
                // Whatever arrived while this connection was being made is looked for at once, not after the next push.
                _changed();
                retry = _options.RetryAfter;
                var session = imap.CreateIdleSession(new ImapIdleOptions());
                while (!stop.IsCancellationRequested)
                {
                    await session.WaitForChangesAsync(stop);
                    _changed();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                // The copy says what's wrong with the account; this only waits and tries again.
                _logger.LogInformation(error, "Lost the IDLE connection to {Folder} of mail account {Account}", _folder, _account.Id);
                try { await Task.Delay(retry, stop); }
                catch (OperationCanceledException) { break; }
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromMinutes(10).Ticks));
            }
            finally
            {
                if (imap.IsConnected) await MailSignIn.Quietly(() => imap.DisconnectAsync(quit: true, CancellationToken.None));
            }
        }
    }
}
