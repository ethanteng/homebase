using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Accounts;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>How far one account's copy has got, as its owner sees it.</summary>
/// <param name="OnlyInUncloud">Messages Uncloud took off the provider's server, which are in Uncloud alone.</param>
public sealed record MailProgress(
    MailCopyState State,
    long Messages,
    long Downloaded,
    long Bytes,
    long Deleted,
    string? Problem,
    DateTimeOffset? PausedUntil,
    DateTimeOffset? CheckedAt,
    long OnlyInUncloud = 0);

/// <summary>
/// The host's mail engine: a copy running for every connected account of everybody whose Uncloud account is turned on,
/// each into its owner's own folder. Accounts are copied side by side, so two people's Gmail each get their own daily
/// allowance and their own turn.
/// </summary>
/// <param name="allotment">How much of the drive Uncloud may fill, which mail keeps within as uploads and imports do.</param>
/// <param name="push">What tells people's phones of new mail, if anything does.</param>
public sealed class MailEngine(MailAccountStore accounts, HostService host, MailOptions options, ILoggerFactory loggers, MailPeople people,
    StorageAllotment? allotment = null, MailPush? push = null, MailAnswers? answers = null)
    : IAsyncDisposable
{
    private readonly Dictionary<string, MailCopy> _copies = new(StringComparer.Ordinal);
    /// <summary>For each person, what finishes the next time anything in their copy changes.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _changes = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly MailPictures _pictures = new(options);
    private Task<bool> _rebuilding = Task.FromResult(true);
    /// <summary>The kept copy being put back in its index now, what stops that, and what finishes once it has stopped.</summary>
    private ((string User, string Account) Key, CancellationTokenSource Stop, Task Done)? _restoring;
    /// <summary>The copies being deleted now, which aren't put back in their index meanwhile.</summary>
    private readonly HashSet<(string User, string Account)> _deleting = [];
    /// <summary>Account requests in progress, from checking the account through stopping and deleting its copy.</summary>
    private readonly HashSet<(string User, string Account)> _disconnecting = [];
    /// <summary>The sent messages being kept to file in Sent now, by account, and what finishes once each is.</summary>
    private readonly List<((string User, string Account) Key, Task Done)> _filing = [];
    /// <summary>The checks of addresses to send as running now, by account and address.</summary>
    private readonly Dictionary<string, Task> _checks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// A send of a kept draft, by the person, the draft and the words, while it's going and for a day after it went.
    /// Asking again for those same words — a phone that gave up waiting, a page that lost the answer — joins this one
    /// instead of delivering it twice. Different words are another message.
    /// </summary>
    private readonly Dictionary<string, (Task<MailSent> Task, DateTimeOffset At)> _sends = new(StringComparer.Ordinal);
    /// <summary>Why a draft couldn't go the last time it was sent, and when, by person and draft.</summary>
    private readonly Dictionary<(string User, string Draft), (string Why, DateTimeOffset At)> _notSent = [];

    /// <summary>How many checks of addresses to send as are running now: for tests, which wait for them to be done.</summary>
    internal int ChecksRunning
    {
        get { lock (_lock) return _checks.Count; }
    }
    private bool _disposed;

    /// <summary>
    /// Starts every account that should be running and isn't, and puts the copies of accounts no longer connected back
    /// in their owners' indexes where they're missing, as after the host is put back from a backup.
    /// </summary>
    public void StartAll()
    {
        // Before any copy is written: a folder already syncing would otherwise pick up .mail, including
        // the live index, and a deletion of it on a computer would delete the copy here.
        if (host.RootPath is { } root) SyncService.GuardAccounts(root, loggers.CreateLogger<MailEngine>());
        // Trusting Bridge on other ports and moving its accounts there are two writes; a host stopped between them
        // finishes the move here, before any Proton account starts.
        if (options.Bridge is { IsTrusted: true } bridge)
            accounts.MoveTo(MailProviders.Proton, bridge.Current.Imap, bridge.Current.Smtp);
        foreach (var account in accounts.Active()) Start(account);
        lock (_lock)
            if (!_disposed && _rebuilding.IsCompleted) _rebuilding = Task.Run(() => RebuildKeptAsync(_stop.Token));
    }

    /// <summary>Whether the index can report complete counts for copies kept after disconnecting.</summary>
    public bool KeptCountsReady
    {
        get { lock (_lock) return _rebuilding.IsCompletedSuccessfully && _rebuilding.Result; }
    }

    private async Task<bool> RebuildKeptAsync(CancellationToken stop)
    {
        if (host.RootPath is not { } root) return true;
        var users = Path.Combine(root, UserPaths.UsersDirectory);
        if (!Directory.Exists(users)) return true;
        try
        {
            foreach (var userRoot in Directory.EnumerateDirectories(users))
            {
                var mail = Path.Combine(userRoot, MailStore.DirectoryName);
                var userId = Path.GetFileName(userRoot);
                if (!MailAccount.IsId(userId) || !Directory.Exists(mail)) continue;
                var connected = accounts.For(userId).Select(account => account.Id).ToHashSet();
                var store = new MailStore(userRoot);
                foreach (var kept in Directory.EnumerateDirectories(mail).Select(Path.GetFileName).OfType<string>())
                    if (MailAccount.IsId(kept) && !connected.Contains(kept)) await RestoreAsync(store, (userId, kept), stop);
            }
            return true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException
                                          or Microsoft.Data.Sqlite.SqliteException)
        {
            loggers.CreateLogger<MailEngine>().LogWarning(error, "Couldn't put kept mail back in its index");
        }
        return false;
    }

    /// <summary>Puts one kept copy back in its index, unless it's being deleted, or until it is.</summary>
    private async Task RestoreAsync(MailStore store, (string User, string Account) key, CancellationToken stop)
    {
        using var one = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_deleting.Contains(key)) return;
            _restoring = (key, one, done.Task);
        }
        try
        {
            await store.RebuildAsync(key.Account, one.Token);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        finally
        {
            lock (_lock) _restoring = null;
            done.SetResult();
        }
    }

    /// <summary>Disconnects an owned account, optionally deleting its copy now or after an earlier disconnect.</summary>
    public async Task<(bool Disconnected, bool CopyDeleted)> DisconnectAsync(string userId, string accountId, bool keep)
    {
        if (!MailAccount.IsId(accountId)) throw new LibraryException("There’s no such mail account.", "not_found");
        Task[] filing;
        lock (_lock)
        {
            if (!_disconnecting.Add((userId, accountId)))
                throw new LibraryException("That account is already being disconnected or deleted. Try again shortly.", "conflict");
            filing = [.. _filing.Where(each => each.Key == (userId, accountId)).Select(each => each.Done)];
        }
        try
        {
            // A message just sent may be being written into the copy. None starts to be from here on (FileAsync).
            await Task.WhenAll(filing);
            var connected = accounts.Find(userId, accountId) is not null;
            if (connected)
            {
                await StopAsync(accountId);
                accounts.Remove(userId, accountId);
            }
            var deleted = !keep && await DeleteCopyAsync(userId, accountId);
            if (!connected && !deleted) throw new LibraryException("There’s no such mail account.", "not_found");
            return (connected, !keep);
        }
        finally
        {
            lock (_lock) _disconnecting.Remove((userId, accountId));
        }
    }

    private async Task<bool> DeleteCopyAsync(string userId, string accountId)
    {
        var store = StoreFor(userId);
        if (!store.Keeps(accountId)) return false;
        var key = (User: userId, Account: accountId);
        Task? restoring = null;
        lock (_lock)
        {
            _deleting.Add(key);
            if (_restoring is { } current && current.Key == key)
            {
                current.Stop.Cancel();
                restoring = current.Done;
            }
        }
        try
        {
            if (restoring is not null) await restoring;
            store.Delete(accountId);
        }
        finally
        {
            lock (_lock) _deleting.Remove(key);
        }
        Changed(userId);
        return true;
    }

    public void Start(MailAccount account)
    {
        lock (_lock)
        {
            if (_disposed || _copies.ContainsKey(account.Id) || _disconnecting.Contains((account.UserId, account.Id)) ||
                accounts.Find(account.UserId, account.Id) is null) return;
            var copy = new MailCopy(account, accounts, () => StoreFor(account.UserId), options,
                loggers.CreateLogger<MailCopy>(), options.Space ?? (allotment is null ? Storage.For : allotment.Space),
                () => Changed(account.UserId), () => push?.Arrived(account.UserId), (calendar, from) => answers?.Hear(account.UserId, calendar, from));
            _copies[account.Id] = copy;
            copy.Start();
        }
    }

    /// <summary>Starts this person's accounts, after they're turned on again.</summary>
    public void StartFor(string userId)
    {
        foreach (var account in accounts.Active().Where(account => account.UserId == userId)) Start(account);
    }

    /// <summary>Stops one account's copy, and waits for it to have stopped.</summary>
    public async Task StopAsync(string accountId)
    {
        MailCopy? copy;
        lock (_lock) _copies.Remove(accountId, out copy);
        if (copy is not null) await copy.DisposeAsync();
    }

    /// <summary>Stops everything of this person's, after they're turned off or deleted. What's copied stays.</summary>
    public async Task StopForAsync(string userId)
    {
        var theirs = accounts.For(userId).Select(account => account.Id).ToHashSet();
        List<MailCopy> stopping;
        lock (_lock)
        {
            stopping = _copies.Where(entry => theirs.Contains(entry.Key)).Select(entry => entry.Value).ToList();
            foreach (var id in theirs) _copies.Remove(id);
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
    }

    /// <summary>Starts every copy again, after the host's folder moves: each person's copy is wherever their folder is now.</summary>
    public async Task RestartAllAsync()
    {
        List<MailCopy> stopping;
        lock (_lock)
        {
            stopping = [.. _copies.Values];
            _copies.Clear();
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
        StartAll();
    }

    /// <summary>
    /// Starts again the copy of every account at this provider, everybody's, so each reaches its servers as they are
    /// now: after Proton's Bridge is trusted, moves to other ports, or stops being used.
    /// </summary>
    public async Task RestartAtAsync(string providerId)
    {
        var theirs = accounts.At(providerId).Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        List<MailCopy> stopping;
        lock (_lock)
        {
            stopping = _copies.Where(entry => theirs.Contains(entry.Key)).Select(entry => entry.Value).ToList();
            foreach (var id in theirs) _copies.Remove(id);
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
        foreach (var account in accounts.Active().Where(account => account.ProviderId == providerId)) Start(account);
    }

    /// <summary>How much room is left where this person's mail is kept: the host's allotment, as the copy asks.</summary>
    private StorageReport? Space(string path) =>
        (options.Space ?? (allotment is null ? Storage.For : allotment.Space))(path);

    /// <summary>Asks an account's copy to look now.</summary>
    public void Poke(string accountId)
    {
        lock (_lock)
            if (_copies.TryGetValue(accountId, out var copy)) copy.Poke();
    }

    public MailCopyStatus? Status(string accountId)
    {
        lock (_lock) return _copies.TryGetValue(accountId, out var copy) ? copy.Status : null;
    }

    public MailProgress Progress(MailAccount account)
    {
        var status = Status(account.Id);
        (long Messages, long Downloaded, long Bytes, long Deleted) counts = (0, 0, 0, 0);
        long onlyHere = 0;
        if (host.IsConfigured)
        {
            using var index = StoreFor(account.UserId).OpenIndex();
            counts = index.Counts(account.Id);
            onlyHere = index.OnlyInUncloud(account.Id);
        }
        return new MailProgress(status?.State ?? MailCopyState.Stopped, counts.Messages, counts.Downloaded, counts.Bytes,
            counts.Deleted, status?.Problem, status?.PausedUntil, status?.CheckedAt, onlyHere);
    }

    internal const string BackupsFirst =
        "Uncloud’s backups need to be on first, so there’s always a second copy of mail removed from your provider. An admin " +
        "can turn them on in Settings, under Backup.";

    /// <summary>Whether the host's backups are on, which taking mail off a provider's server needs.</summary>
    public bool BackupsOn => options.BackupsNow().On;

    /// <summary>
    /// How many of an account's messages a setting would take off its server: those copied, which go after the next
    /// backup, and those still to copy, which follow once they're copied and backed up.
    /// </summary>
    public (long Copied, long NotCopied) RemovalCount(MailAccount account, MailRemoval setting)
    {
        if (!setting.On || !host.IsConfigured) return (0, 0);
        using var index = StoreFor(account.UserId).OpenIndex();
        return index.RemovalCount(account.Id, setting.Cutoff(options.Clock.GetUtcNow()).ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Changes whether an account's mail is taken off its provider's server (docs/mail.md, Removing mail from the
    /// provider). Not while the host's backups are off: a message only in Uncloud, and in no backup, has one copy. Turned
    /// off, nothing more is taken off; what was stays in Uncloud alone.
    /// </summary>
    public MailRemoval SetRemoval(MailAccount account, MailRemoval chosen)
    {
        if (chosen.On && !BackupsOn) throw new LibraryException(BackupsFirst, "conflict");
        var saved = accounts.SetRemoval(account.UserId, account.Id, chosen, options.Clock.GetUtcNow());
        Poke(account.Id);
        return saved;
    }

    /// <summary>
    /// Finishes the next time anything in this person's copy changes. Asked for before looking at what has changed
    /// already, so a change in between isn't missed.
    /// </summary>
    public Task NextChange(string userId)
    {
        lock (_lock)
        {
            if (!_changes.TryGetValue(userId, out var next))
                _changes[userId] = next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return next.Task;
        }
    }

    /// <summary>Tells whoever is waiting on this person's copy that it has changed.</summary>
    public void Changed(string userId)
    {
        TaskCompletionSource? next;
        lock (_lock) _changes.Remove(userId, out next);
        next?.TrySetResult();
    }

    /// <summary>The most messages one request may act on.</summary>
    public const int MostActedOn = 1000;

    /// <summary>
    /// Does what this person asked to their messages, and to every message of the conversations named: in the copy
    /// at once, all or none, and at each provider at the next look, which is asked for now. Of a conversation, what's in
    /// Uncloud's Trash for putting back or deleting forever, and what isn't for everything else. A copy kept after its
    /// account was disconnected can only have what's in its Trash deleted forever, which is only in the copy. Everything
    /// is checked first; then it's all done together, except deleting forever, which goes a message at a time.
    /// </summary>
    public MailActed Act(string userId, IReadOnlyList<MailAccount> connected, string kind, IReadOnlyCollection<long> messages,
        IReadOnlyCollection<long> conversations, string? target)
    {
        if (!MailActionKinds.All.Contains(kind)) throw new LibraryException("Uncloud doesn’t know how to do that to mail.", "invalid");
        var store = StoreFor(userId);
        using var index = store.OpenIndex();
        var ids = new HashSet<long>(messages);
        foreach (var conversation in conversations) ids.UnionWith(index.Members(conversation, kind));
        // Of whole conversations, nothing to take means it isn't anywhere the action applies: said, rather than nothing done.
        if (ids.Count == 0 && conversations.Count > 0 && kind == MailActionKinds.NotSpam)
            throw new LibraryException("That isn’t in Junk.", "conflict");
        if (ids.Count > MostActedOn) throw new LibraryException($"That’s more than {MostActedOn} messages at once.", "too_large");

        var live = connected.Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var now = options.Clock.GetUtcNow();
        // Every message checked before anything is done to any: a refusal partway would leave the rest half done, and
        // a file deleted forever can't be put back.
        var order = ids.Order().ToList();
        foreach (var id in order)
        {
            var (account, _, _, _, _) = index.Check(id, kind, target);
            if (!live.Contains(account) && kind != MailActionKinds.Forget)
                throw new LibraryException("That account is disconnected, so you can only read its mail or empty its Trash.", "conflict");
        }
        void Delete(string owner, string file)
        {
            var path = store.FileOf(owner, file);
            if (File.Exists(path)) File.Delete(path);
        }
        if (kind == MailActionKinds.Forget)
        {
            // One message at a time, its file before its row: a file that can't be deleted stops there, with every
            // message before it gone, file and row, and every one after it still whole.
            foreach (var id in order)
            {
                var account = index.AccountOf(id)!;
                using var transaction = index.Begin();
                index.Act(id, kind, target, now, queue: live.Contains(account), delete: Delete);
                transaction.Commit();
                if (live.Contains(account)) touched.Add(account);
            }
        }
        else
        {
            using var transaction = index.Begin();
            foreach (var id in order)
            {
                index.Act(id, kind, target, now, queue: true, delete: Delete);
                touched.Add(index.AccountOf(id)!);
            }
            transaction.Commit();
        }
        foreach (var account in touched) Poke(account);
        Changed(userId);
        return new MailActed(index.Cursor(), ids.Count);
    }

    /// <summary>Keeps a file this person will attach to a message they're writing.</summary>
    public Task<MailUpload> UploadAsync(string userId, Stream content, string? name, string? type, CancellationToken cancellationToken)
    {
        var store = StoreFor(userId);
        store.ForgetUploadsBefore(options.Clock.GetUtcNow().UtcDateTime.AddDays(-1));
        return store.UploadAsync(content, name, type, options.LargestSend, Space, cancellationToken);
    }

    /// <summary>
    /// Keeps a picture for one of this person's signatures (docs/mail.md, Signatures). Pictures neither a signature nor a
    /// draft names, and older than a day, are let go of first.
    /// </summary>
    public Task<MailSignatureFile> SavePictureAsync(string userId, Stream content, CancellationToken cancellationToken)
    {
        var store = StoreFor(userId);
        var kept = accounts.SignaturesFor(userId).Values.SelectMany(account => account.Values)
            .SelectMany(signature => signature.Pictures).Select(picture => picture.Id).ToHashSet(StringComparer.Ordinal);
        store.ForgetPicturesBefore(options.Clock.GetUtcNow().UtcDateTime.AddDays(-1), kept);
        return store.SavePictureAsync(content, MailSignatures.LargestPicture, Space, cancellationToken);
    }

    /// <summary>
    /// Keeps the signature for one of the account's addresses: from HTML, as the web app writes one, or from words and
    /// pictures, as the iPhone app does. Only the person's own pictures go in it.
    /// </summary>
    public void SetSignature(MailAccount account, string address, string? html, string? text,
        IReadOnlyList<MailSignaturePicture>? pictures, bool replies)
    {
        var store = StoreFor(account.UserId);
        bool Exists(string id) => store.Picture(id) is not null;
        MailSignature signature;
        if (html is not null) signature = MailSignatures.FromHtml(html, replies, Exists);
        else
        {
            // What the words were changed from: the address's own, or for an alias without one, its account's.
            var signatures = accounts.Signatures(account);
            var current = signatures.GetValueOrDefault(address.Trim()) ?? signatures.GetValueOrDefault(account.Address);
            signature = MailSignatures.FromText(current, text, pictures ?? [], replies, Exists);
        }
        accounts.SetSignature(account, address, signature, options.Clock.GetUtcNow());
    }

    /// <summary>
    /// Sends a message as one of this person's accounts, through that account's own server, so it passes the same checks
    /// as mail sent from the provider's own app, and only ever as that account's address. A reply or forward goes from
    /// the account its message came to unless another is named. Sent, it's filed in the account's Sent folder by its
    /// copy, where the provider doesn't keep one itself, and found there by the copy at its next look.
    /// </summary>
    public async Task<MailSent> SendAsync(string userId, IReadOnlyList<MailAccount> connected, string? name, MailDraft draft,
        CancellationToken cancellationToken)
    {
        // The send goes on after whoever asked has given up (see DeliverAsync). The same draft asked for again, with
        // the same words, must not go out a second time: the first may still be with the server, or already gone.
        var key = SendKey(userId, draft);
        TaskCompletionSource<MailSent>? gate = null;
        if (key is not null)
        {
            Task<MailSent>? joined;
            lock (_lock)
            {
                DropFinishedSends();
                if (_sends.TryGetValue(key, out var existing))
                    joined = existing.Task;
                else
                {
                    joined = null;
                    gate = new TaskCompletionSource<MailSent>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _sends[key] = (gate.Task, options.Clock.GetUtcNow());
                    _notSent.Remove((userId, draft.Draft!));
                }
            }
            if (joined is not null)
                return await joined.WaitAsync(cancellationToken);
        }

        try
        {
            var sent = await DeliverAsync(userId, connected, name, draft, cancellationToken);
            gate?.TrySetResult(sent);
            return sent;
        }
        catch (Exception error)
        {
            // It didn't go, so the next ask for these words may try again. The caller awaits DeliverAsync, not this
            // task: with nobody waiting on it, the fault would be unobserved once the send is forgotten.
            gate?.TrySetException(error);
            if (gate is not null) _ = gate.Task.Exception;
            if (key is not null)
            {
                var now = options.Clock.GetUtcNow();
                lock (_lock)
                {
                    _sends.Remove(key);
                    // Why, said for an hour to whoever stopped hearing about it: after that, nobody is waiting to be told.
                    foreach (var old in _notSent.Where(entry => now - entry.Value.At > TimeSpan.FromHours(1)).Select(entry => entry.Key)
                                 .ToList())
                        _notSent.Remove(old);
                    if (error is LibraryException refused) _notSent[(userId, draft.Draft!)] = (refused.Message, now);
                }
            }
            throw;
        }
    }

    /// <summary>
    /// A kept draft, saying whether it's being sent now and why it couldn't go the last time, so an app that stopped
    /// hearing about a send knows whether to wait, and what to say (docs/mail.md, Writing and sending).
    /// </summary>
    public MailKeptDraft Draft(string userId, string id)
    {
        var draft = StoreFor(userId).Draft(id);
        var now = options.Clock.GetUtcNow();
        lock (_lock)
        {
            string? why = null;
            if (_notSent.TryGetValue((userId, id), out var notSent))
            {
                // Said for an hour: after that, nobody is waiting to be told.
                if (now - notSent.At <= TimeSpan.FromHours(1)) why = notSent.Why;
                else _notSent.Remove((userId, id));
            }
            return draft with { Sending = SendingNow(userId).Contains(id), NotSent = why };
        }
    }

    /// <summary>
    /// The drafts kept, newest first, saying which are being sent now: another page's or app's, or this one's before it
    /// was opened again. They're out of Drafts while they go.
    /// </summary>
    public IReadOnlyList<MailDraftSummary> Drafts(string userId)
    {
        var drafts = StoreFor(userId).Drafts();
        HashSet<string> sending;
        lock (_lock) sending = SendingNow(userId);
        return [.. drafts.Select(draft => sending.Contains(draft.Id) ? draft with { Sending = true } : draft)];
    }

    /// <summary>The ids of the person's drafts being sent now. Called with <see cref="_lock"/> held.</summary>
    private HashSet<string> SendingNow(string userId)
    {
        var prefix = userId + "\n";
        return
        [
            .. _sends
                .Where(send => !send.Value.Task.IsCompleted && send.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(send => send.Key[prefix.Length..send.Key.LastIndexOf('\n')]),
        ];
    }

    /// <summary>The person, the draft and a digest of the words, or null when the send isn't of a kept draft.</summary>
    private static string? SendKey(string userId, MailDraft draft)
    {
        if (string.IsNullOrEmpty(draft.Draft)) return null;
        static string Listed(IReadOnlyList<string>? values) => values is null ? "" : string.Join('\u001f', values);
        var words = string.Join('\u001e',
            draft.Account ?? "", draft.From ?? "", Listed(draft.To), Listed(draft.Cc), Listed(draft.Bcc),
            draft.Subject ?? "", draft.Text ?? "", draft.Html ?? "", Listed(draft.Attachments),
            draft.InReplyTo?.ToString(CultureInfo.InvariantCulture) ?? "",
            draft.Forward?.ToString(CultureInfo.InvariantCulture) ?? "");
        return userId + "\n" + draft.Draft + "\n" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(words)));
    }

    /// <summary>Forgets sends that finished more than a day ago. Called with <see cref="_lock"/> held.</summary>
    private void DropFinishedSends()
    {
        var cutoff = options.Clock.GetUtcNow().AddDays(-1);
        foreach (var key in _sends.Where(pair => pair.Value.Task.IsCompleted && pair.Value.At < cutoff).Select(pair => pair.Key)
                     .ToArray())
            _sends.Remove(key);
    }

    /// <summary>Sends one message. A second ask for the same draft and the same words is <see cref="SendAsync"/>'s to join.</summary>
    private async Task<MailSent> DeliverAsync(string userId, IReadOnlyList<MailAccount> connected, string? name, MailDraft draft,
        CancellationToken cancellationToken)
    {
        var store = StoreFor(userId);
        // A file uploaded and never sent is only meant to wait a day, so one older than that is already gone.
        store.ForgetUploadsBefore(options.Clock.GetUtcNow().UtcDateTime.AddDays(-1));
        // What it answers or passes on, from the copy.
        MimeKit.MimeMessage? original = null;
        string? from = null;
        string? originalId = null;
        string? originalSubject = null;
        if (draft is { InReplyTo: not null, Forward: not null })
            throw new LibraryException("A message can be a reply or a forward, not both.", "invalid");
        // The draft knows which message this is, which the number alone may not once the index has been rebuilt.
        draft = store.ForSend(draft);
        if ((draft.InReplyTo ?? draft.Forward) is { } answered)
        {
            StoredMessage? stored;
            using (var index = store.OpenIndex()) stored = index.Message(answered);
            if (stored is null) throw new LibraryException("The original message isn’t here any more.", "not_found");
            (from, originalId, originalSubject) = (stored.Account, stored.MessageId, stored.Subject);
            var path = store.FileOf(stored.Account, stored.File);
            if (stored.Downloaded && File.Exists(path))
            {
                try { original = await MimeKit.MimeMessage.LoadAsync(path, cancellationToken); }
                catch (FormatException) { /* Answered all the same, from what the index knows. */ }
            }
            if (draft.Forward is not null && original is null)
                throw new LibraryException("That message hasn’t been downloaded yet, so it can’t be forwarded with its attachments.", "unavailable");
            originalSubject = original?.Subject ?? originalSubject;
        }
        using (original)
        {
            var accountId = draft.Account ?? from ?? throw new LibraryException("Say which account to send it from.", "invalid");
            var account = connected.FirstOrDefault(candidate => candidate.Id == accountId)
                          ?? throw new LibraryException("There’s no such mail account to send from.", "not_found");
            var password = accounts.Password(account) ?? throw new LibraryException(
                "Uncloud can no longer read the password it saved for this account. Disconnect the account and connect it again.", "host_key");
            var uploads = (draft.Attachments ?? []).Distinct().Select(store.Upload).ToList();
            // Before they're read in: several files can each be under the limit and together far over it.
            var attached = uploads.Sum(item => new FileInfo(item.Path).Length);
            if (attached > options.LargestSend)
                throw new LibraryException(
                    $"That message is larger than {Storage.Describe(options.LargestSend)}, the limit for most mail services.", "too_large");
            var sender = Sender(account, draft.From, name);
            var now = options.Clock.GetUtcNow();
            using var message = MailComposer.Compose(account, sender, draft, original, originalId, originalSubject, uploads, now,
                store.Picture);
            if (MailComposer.SizeOf(message) is var size && size > options.LargestSend)
                throw new LibraryException($"That message is {Storage.Describe(size)}, over the {Storage.Describe(options.LargestSend)} " +
                                           "limit for most mail services.", "too_large");

            // Sent as an alias, it's looked at once the copy has the provider's own copy of it in Sent, for a From the
            // provider changed: an alias that worked can stop, and Gmail says nothing when it does. Named before it's sent,
            // so the copy can't read that copy first and leave it unlooked at.
            var asAlias = !sender.Address.Equals(account.Address, StringComparison.OrdinalIgnoreCase);
            if (asAlias)
                using (var index = store.OpenIndex()) index.SentAs(account.Id, message.MessageId!, sender.Address, now);
            // From here it goes, whoever asked: the web app sends in the background, a phone puts an app away, and a page
            // closed or an app suspended mustn't stop it halfway, leaving a message that may have gone and a draft that
            // says it hasn't. Only the host stopping stops it.
            try
            {
                await SendAsync(account, password, message, _stop.Token);
            }
            catch (Exception error)
            {
                if (asAlias)
                {
                    using (var index = store.OpenIndex()) index.NotSentAs(account.Id, message.MessageId!);
                    // Refused outright, it may be that the provider won't send as the alias any more, or only that it won't
                    // take this message: what it says, its size. The alias is checked again with a message of its own,
                    // which says which, and From stops offering it until that check finds it works. A server that only
                    // asks to try later changes nothing.
                    if (error is LibraryException { Code: "mail_refused" })
                    {
                        try { CheckAlias(account, sender.Address, name); }
                        catch (LibraryException) { /* Removed meanwhile: there's nothing to check. */ }
                    }
                }
                throw;
            }

            // Sent. What's left is filing it, which can wait for the account's copy; and the files attached, which can go.
            // Neither is a reason to say it wasn't sent: asked again, it would be sent twice.
            try
            {
                await FileAsync(store, account, message, now);
                foreach (var (_, upload) in uploads) store.Forget(upload);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException
                                              or Microsoft.Data.Sqlite.SqliteException)
            {
                loggers.CreateLogger<MailEngine>().LogWarning(error,
                    "Sent a message from mail account {Account} but couldn't keep it to file in Sent", account.Id);
            }
            // Sent, whatever happened to the copy kept for Sent: the draft goes, so it isn't sent again.
            if (draft.Draft is not null)
            {
                try { store.DeleteDraft(draft.Draft); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    loggers.CreateLogger<MailEngine>().LogWarning(error,
                        "Sent a message from mail account {Account} but couldn't throw away its draft", account.Id);
                }
            }
            Poke(account.Id);
            return new MailSent(account.Id, message.MessageId!,
                [.. message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).Select(mailbox => mailbox.Address)]);
        }
    }

    /// <summary>
    /// Keeps a message that's been sent to be filed in Sent, where the provider doesn't file it itself. Not once its
    /// account is disconnected, which may be while it was being sent: nothing would file it, and its copy may be deleted.
    /// </summary>
    private async Task FileAsync(MailStore store, MailAccount account, MimeKit.MimeMessage message, DateTimeOffset now)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var filing = (Key: (account.UserId, account.Id), Done: (Task)done.Task);
        lock (_lock)
        {
            if (_disconnecting.Contains(filing.Key) || accounts.Find(account.UserId, account.Id) is null) return;
            _filing.Add(filing);
        }
        try { await KeepToFileAsync(store, account, message, now); }
        finally
        {
            lock (_lock) _filing.Remove(filing);
            done.SetResult();
        }
    }

    private async Task KeepToFileAsync(MailStore store, MailAccount account, MimeKit.MimeMessage message, DateTimeOffset now)
    {
        using var index = store.OpenIndex();
        if (index.IsGmail(account.Id) || index.KeepsSent(account.Id) == true) return;
        var file = System.Security.Cryptography.RandomNumberGenerator.GetHexString(32, lowercase: true);
        await message.WriteToAsync(Path.Combine(store.OutgoingOf(account.Id), file + ".eml"), CancellationToken.None);
        index.QueueFiling(account.Id, file, now);
        // The first time, the copy waits to see whether the provider filed it.
        if (index.KeepsSent(account.Id) is null) _ = PokeLaterAsync(account.Id, options.SentSettle);
    }

    /// <summary>
    /// The addresses a person can send from: each account's own, and its aliases that work, with the name each goes out under.
    /// </summary>
    public IReadOnlyList<(MailAccount Account, string Address, string? Name)> Senders(string userId) =>
    [
        .. accounts.For(userId).SelectMany(account => Aliases(account).Where(alias => alias.State == MailAliasStates.Works)
            .Select(alias => (account, alias.Address, alias.Name)).Prepend((account, account.Address, (string?)null))),
    ];

    /// <summary>
    /// Sends a message Uncloud writes for the person rather than one they wrote, such as a calendar invitation: from one of
    /// their addresses, through that account's own server, and filed in Sent as anything else they send is. What goes
    /// wrong is said as sending says it: <c>mail_recipient</c> and <c>mail_refused</c> are for good, and anything else may
    /// pass if it's tried later.
    /// </summary>
    /// <param name="write">Writes it, from who it's to be from.</param>
    public async Task<string> SendWrittenAsync(string userId, string from, string? name, Func<MimeKit.MailboxAddress, MimeKit.MimeMessage> write,
        CancellationToken cancellationToken)
    {
        EnsureMailIsOn(userId);
        var (account, _, _) = Senders(userId).FirstOrDefault(each => each.Address.Equals(from, StringComparison.OrdinalIgnoreCase));
        if (account is null) throw new LibraryException($"There’s no mail account to send from as {from} any more.", "mail_refused");
        var password = accounts.Password(account) ?? throw new LibraryException(
            "Uncloud can no longer read the password it saved for this account. Disconnect the account and connect it again.", "host_key");
        using var message = write(Sender(account, from, name));
        await SendAsync(account, password, message, cancellationToken);
        try { await FileAsync(StoreFor(userId), account, message, options.Clock.GetUtcNow()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException or Microsoft.Data.Sqlite.SqliteException)
        {
            loggers.CreateLogger<MailEngine>().LogWarning(error, "Sent a message from mail account {Account} but couldn't keep it to file in Sent", account.Id);
        }
        Poke(account.Id);
        return message.MessageId!;
    }

    /// <summary>
    /// Who a message goes from: the account's own address, under the person's name, unless another is asked for; and
    /// then only one of its aliases that works, under its own name if it has one. Any other is refused in words, so an
    /// app can't send as an address nobody added, or one the provider refused, rewrote, or hasn't been seen to send as.
    /// </summary>
    private MimeKit.MailboxAddress Sender(MailAccount account, string? from, string? name)
    {
        var own = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var asked = from?.Trim();
        if (string.IsNullOrEmpty(asked) || asked.Equals(account.Address, StringComparison.OrdinalIgnoreCase))
            return new MimeKit.MailboxAddress(own, account.Address);
        var alias = Aliases(account).FirstOrDefault(each => each.Address.Equals(asked, StringComparison.OrdinalIgnoreCase))
            ?? throw new LibraryException($"{account.Address} doesn’t send as {asked}. Add it under Accounts first.", "invalid");
        if (alias.State != MailAliasStates.Works)
            throw new LibraryException(alias.State switch
            {
                MailAliasStates.Checking => $"{alias.Address} is still being checked. Send this once the check is done.",
                MailAliasStates.Refused => $"{account.ProviderName} won’t send as {alias.Address}. Set it up there, then check it again under Accounts.",
                MailAliasStates.Rewritten => $"{account.ProviderName} would send it from {account.Address} instead of {alias.Address}. " +
                                             "Set it up there, then check it again under Accounts.",
                _ => $"{alias.Address} hasn’t been confirmed to work yet. Check it again under Accounts.",
            }, "conflict");
        return new MimeKit.MailboxAddress(alias.Name ?? own, alias.Address);
    }

    /// <summary>
    /// Sends a message through the account's own server. Whatever its From says, the envelope's sender is the account's
    /// own address, which the provider's servers are the ones to send for: bounces come back to the account, and a
    /// message from an alias at another domain isn't sent in that domain's name. Refusing who it's from is
    /// <c>mail_refused</c>; refusing who it's to, <c>mail_recipient</c>. A temporary SMTP refusal is <c>mail_deferred</c>.
    /// </summary>
    private async Task SendAsync(MailAccount account, string password, MimeKit.MimeMessage message, CancellationToken cancellationToken)
    {
        var provider = MailProviders.Find(account.ProviderId) ?? MailProviders.Find(MailProviders.Custom)!;
        using var smtp = new MailKit.Net.Smtp.SmtpClient();
        try
        {
            await MailSignIn.ConnectAsync(smtp, provider, account.Smtp, options, cancellationToken);
            await smtp.AuthenticateAsync(account.Username, password, cancellationToken);
            // Signed in, the message itself is given longer: see MailOptions.SendTimeout.
            smtp.Timeout = (int)Math.Min(options.SendTimeout.TotalMilliseconds, int.MaxValue);
            var recipients = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes)
                .DistinctBy(mailbox => mailbox.Address, StringComparer.OrdinalIgnoreCase).ToList();
            EnsureMailIsOn(account.UserId);
            await smtp.SendAsync(new MailKit.SendRequest(message, new MimeKit.MailboxAddress(null, account.Address), recipients),
                cancellationToken);
            await MailSignIn.Quietly(() => smtp.DisconnectAsync(quit: true, CancellationToken.None));
        }
        catch (MailKit.Net.Smtp.SmtpCommandException error) when (error.ErrorCode is MailKit.Net.Smtp.SmtpErrorCode.RecipientNotAccepted
                                                                      or MailKit.Net.Smtp.SmtpErrorCode.MessageNotAccepted
                                                                      or MailKit.Net.Smtp.SmtpErrorCode.SenderNotAccepted)
        {
            // A 4xx answer only asks for it again later; a 5xx refuses it.
            if ((int)error.StatusCode is >= 400 and < 500)
                throw new LibraryException($"{provider.Named(account.Smtp)} couldn’t send it just now: {error.Message} Try again in a while.", "mail_deferred");
            if (error.ErrorCode == MailKit.Net.Smtp.SmtpErrorCode.RecipientNotAccepted)
                throw new LibraryException($"{provider.Named(account.Smtp)} wouldn’t send to {error.Mailbox?.Address}: {error.Message}", "mail_recipient");
            throw new LibraryException($"{provider.Named(account.Smtp)} wouldn’t send it: {error.Message}", "mail_refused");
        }
        catch (Exception error) when (error is not LibraryException && !cancellationToken.IsCancellationRequested)
        {
            throw MailSignIn.Explain(error, provider, account.Smtp, "sending", []);
        }
    }

    private void EnsureMailIsOn(string userId)
    {
        if (!people.IsOn(userId)) throw new LibraryException("Mail is turned off for this person.", "mail_paused");
    }

    /// <summary>
    /// An account's aliases as they stand. One said to be checking with no check running here was being checked when
    /// the host stopped, and is unchecked.
    /// </summary>
    public IReadOnlyList<MailAlias> Aliases(MailAccount account) => [.. accounts.Aliases(account.Id).Select(Current)];

    /// <summary>Every alias of this person's accounts, by account, as <see cref="Aliases(MailAccount)"/> gives them.</summary>
    public ILookup<string, MailAlias> AliasesFor(string userId) =>
        accounts.AliasesFor(userId).SelectMany(group => group).Select(Current).ToLookup(alias => alias.Account, StringComparer.Ordinal);

    private MailAlias Current(MailAlias alias)
    {
        if (alias.State != MailAliasStates.Checking) return alias;
        lock (_lock) return _checks.ContainsKey(CheckKey(alias)) ? alias : alias with { State = MailAliasStates.Unchecked };
    }

    /// <summary>
    /// Checks in the background whether the account can send as one of its aliases, by sending itself a message from it
    /// (<see cref="MailAliasCheck"/>). Nothing more, while that alias is being checked already. The message is signed
    /// with <paramref name="name"/>, or the alias's own name. Gives back the alias as the check starts: a quick one may
    /// have finished by the time it's read again. An alias removed and added again is a new one, checked afresh while
    /// the old one's check finishes, and that check's news is left out.
    /// </summary>
    public MailAlias CheckAlias(MailAccount account, string address, string? name)
    {
        lock (_lock)
        {
            if (accounts.Alias(account.Id, address) is not { } alias) throw new LibraryException("That account doesn’t send as that address.", "not_found");
            var key = CheckKey(alias);
            if (_disposed || _checks.ContainsKey(key)) return Current(alias);
            var now = options.Clock.GetUtcNow();
            accounts.SetAlias(account.Id, alias.Address, MailAliasStates.Checking, null, now);
            _checks[key] = Task.Run(() => CheckAliasAsync(account, alias, alias.Name ?? name, key));
            return alias with { State = MailAliasStates.Checking, Detail = null, CheckedAt = now };
        }
    }

    private async Task CheckAliasAsync(MailAccount account, MailAlias alias, string? name, string key)
    {
        var (state, detail) = (MailAliasStates.Unchecked, (string?)null);
        try
        {
            var password = accounts.Password(account) ?? throw new LibraryException(
                "Uncloud can no longer read the password it saved for this account. Disconnect the account and connect it again.", "host_key");
            var check = new MailAliasCheck(account, password, alias, name, StoreFor(account.UserId), options,
                (message, stop) => SendAsync(account, password, message, stop));
            (state, detail) = await check.RunAsync(_stop.Token);
            if (!check.Deleted)
                loggers.CreateLogger<MailEngine>().LogWarning("Checked an alias of mail account {Account} but couldn't delete the message it sent", account.Id);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            loggers.CreateLogger<MailEngine>().LogWarning(error, "Couldn't check an alias of mail account {Account}", account.Id);
            var provider = MailProviders.Find(account.ProviderId) ?? MailProviders.Find(MailProviders.Custom)!;
            detail = error is LibraryException said ? said.Message : MailSignIn.Explain(error, provider, account.Imap, "reading", []).Message;
        }
        finally
        {
            // Only onto the alias this check began on, and while it's still said to be checking it.
            try { accounts.SetAlias(account.Id, alias.Address, state, detail, options.Clock.GetUtcNow(), added: alias.AddedAt, was: MailAliasStates.Checking); }
            catch (Microsoft.Data.Sqlite.SqliteException error)
            {
                loggers.CreateLogger<MailEngine>().LogWarning(error, "Couldn't keep what checking an alias of mail account {Account} found", account.Id);
            }
            lock (_lock) _checks.Remove(key);
        }
    }

    /// <summary>One alias as it was added: removed and added again, it's another.</summary>
    private static string CheckKey(MailAlias alias) => $"{alias.Account}/{alias.Address}/{alias.AddedAt.UtcTicks}";

    private async Task PokeLaterAsync(string accountId, TimeSpan after)
    {
        try { await Task.Delay(after, _stop.Token); }
        catch (OperationCanceledException) { return; }
        Poke(accountId);
    }

    /// <summary>Reading this person's copy: their mailboxes, conversations, search and changes.</summary>
    public MailReader ReaderFor(string userId) => new(StoreFor(userId), _pictures);

    internal const string DeletedFirst = "This message went into Trash before it was copied, so there’s no more of it to show.";
    internal const string Disconnected = "This message wasn’t copied before its account was disconnected.";
    internal const string NotCopying = "Uncloud isn’t copying mail from this message’s account right now.";

    /// <summary>
    /// A conversation as somebody opens it. Its messages not downloaded yet are asked of their accounts' copies first,
    /// ahead of everything else, and each says what's happening to it: on its way, or why it can't be just now.
    /// </summary>
    public async Task<MailConversationView> OpenAsync(string userId, long id, CancellationToken cancellationToken)
    {
        var view = await ReaderFor(userId).ConversationAsync(id, cancellationToken);
        if (view.Messages.All(message => message.Downloaded)) return view;
        var connected = accounts.For(userId).Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        var said = new Dictionary<long, string>();
        foreach (var account in view.Messages.Where(message => !message.Downloaded && message.DeletedAt is null)
                     .GroupBy(message => message.Account))
        {
            MailCopy? copy;
            lock (_lock) _copies.TryGetValue(account.Key, out copy);
            if (copy is null)
                foreach (var message in account) said[message.Id] = connected.Contains(account.Key) ? NotCopying : Disconnected;
            else
                foreach (var (message, words) in copy.Open([.. account.Select(message => message.Id)])) said[message] = words;
        }
        return view with
        {
            Messages = [.. view.Messages.Select(message => message.Downloaded ? message : message with
            {
                Waiting = message.DeletedAt is not null ? DeletedFirst : said.GetValueOrDefault(message.Id),
            })],
        };
    }

    /// <summary>
    /// This person's copy of their mail, in their own folder. The folder comes from the account's owner, never from a
    /// request, as every other way into somebody's files does.
    /// </summary>
    public MailStore StoreFor(string userId) => new(UserPaths.RootFor(host.RequireRoot(), userId));

    public async ValueTask DisposeAsync()
    {
        List<MailCopy> stopping;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            stopping = [.. _copies.Values];
            _copies.Clear();
        }
        await _stop.CancelAsync();
        foreach (var copy in stopping) await copy.DisposeAsync();
        await _rebuilding;
        Task[] checks;
        lock (_lock) checks = [.. _checks.Values];
        await Task.WhenAll(checks);
        _stop.Dispose();
        _pictures.Dispose();
    }
}
