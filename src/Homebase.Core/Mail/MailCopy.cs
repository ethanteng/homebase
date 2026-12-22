using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>Where one account's copy has got to.</summary>
public enum MailCopyState
{
    Starting,
    /// <summary>Reading every followed folder's details: who, when, subject, flags, size.</summary>
    Reading,
    /// <summary>Downloading messages whole, newest first.</summary>
    Downloading,
    /// <summary>Caught up: everything known is copied, and it's waiting for more.</summary>
    Current,
    /// <summary>
    /// Read through, but copying messages has stopped for now, said in <see cref="MailCopyStatus.Problem"/>: Gmail's
    /// daily allowance is used up, or there isn't room on the drive. New mail's details are still read. When only the
    /// part of the allowance for older mail is used up, new mail is still copied from the part kept back for it.
    /// </summary>
    Paused,
    /// <summary>Something went wrong, said in <see cref="MailCopyStatus.Problem"/>; it will try again.</summary>
    Failed,
    Stopped,
}

/// <summary>What one account's copy is doing, for the person whose it is to see.</summary>
public sealed class MailCopyStatus
{
    private volatile string? _problem;
    private int _passes;
    private int _failures;

    public MailCopyState State { get; internal set; } = MailCopyState.Starting;
    public string? Problem
    {
        get => _problem;
        internal set => _problem = value;
    }
    /// <summary>When copying messages may carry on, if Gmail's daily allowance has stopped it.</summary>
    public DateTimeOffset? PausedUntil { get; internal set; }
    public DateTimeOffset? CheckedAt { get; internal set; }
    /// <summary>How many times the account has been read through and found current.</summary>
    public int Passes => Volatile.Read(ref _passes);
    /// <summary>How many times a look went wrong and had to be started again.</summary>
    public int Failures => Volatile.Read(ref _failures);

    internal void Failed(string problem)
    {
        State = MailCopyState.Failed;
        Problem = problem;
        Interlocked.Increment(ref _failures);
    }

    internal void Passed(DateTimeOffset at, bool paused)
    {
        CheckedAt = at;
        State = paused ? MailCopyState.Paused : MailCopyState.Current;
        Interlocked.Increment(ref _passes);
    }
}

/// <summary>
/// Copies one mail account, and keeps the copy current. One connection does all of it, in turn, so everything this
/// account writes to the index is written in order: first every followed folder's details, which are small, so lists
/// and searching by sender work within minutes; then the messages themselves, newest first, several to a request.
///
/// For Gmail (it offers X-GM-EXT-1), All Mail and Spam are followed, each message once, with its labels from Gmail's
/// own label data. For everybody else, every folder, each holding its own messages, with what each is for read from
/// the marks in the folder list or else its name. Trash isn't copied.
/// </summary>
internal sealed class MailCopy : IAsyncDisposable
{
    private readonly MailAccount _account;
    private readonly MailAccountStore _accounts;
    private readonly Func<MailStore> _store;
    private readonly MailOptions _options;
    /// <summary>How much room is left where the copy is kept: the host's allotment, as uploads and imports ask.</summary>
    private readonly Func<string, StorageReport?> _space;
    private readonly ILogger _logger;
    /// <summary>Told after anything is written to the index, so somebody waiting on what changed hears at once.</summary>
    private readonly Action _changed;
    /// <summary>Told when new mail has come into the inbox, so the person's phones can be (docs/mail.md, Notifications).</summary>
    private readonly Action _arrived;
    /// <summary>Told of each answer to an invitation in a message as it's downloaded.</summary>
    private readonly Action<string, string?> _answered;
    /// <summary>
    /// Messages first recorded during this look. A message that lives in two folders, as Proton keeps the same one in
    /// All Mail and the inbox, is new to the copy from whichever folder is read first. It is still new mail when the
    /// inbox's copy is the other, which is read later in the same look.
    /// </summary>
    private readonly HashSet<long> _newThisPass = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<string> _alerts = [];
    private TaskCompletionSource _poked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, MailWatcher> _watchers = new(StringComparer.Ordinal);
    /// <summary>When each folder's UIDs were last compared with the copy's.</summary>
    private readonly Dictionary<string, DateTimeOffset> _compared = new(StringComparer.Ordinal);
    /// <summary>How many messages each folder held when last read, for Trash, whose count isn't the copy's.</summary>
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    /// <summary>When each folder's flags were last read in full, for a folder without mod-sequences.</summary>
    private readonly Dictionary<string, DateTimeOffset> _flagsRead = new(StringComparer.Ordinal);
    /// <summary>
    /// Messages Trash held at the last look that the copy didn't know of, under the UIDVALIDITY they were read under, to
    /// be read once more at the next (<see cref="ReadAsync"/>).
    /// </summary>
    private readonly Dictionary<string, (uint Validity, List<UniqueId> Uids)> _unlinked = new(StringComparer.Ordinal);
    /// <summary>Gmail's Trash, which isn't read, only asked whether spam the copy lost track of went there.</summary>
    private IMailFolder? _gmailTrash;
    /// <summary>Every folder the server listed at this look, followed or not, for what somebody does to move mail.</summary>
    private List<IMailFolder> _listed = [];
    private ImapClient? _imap;
    private Task? _running;
    /// <summary>Why this look stopped copying messages, if it did: Gmail's allowance, or no room on the drive.</summary>
    private string? _note;
    /// <summary>
    /// Messages somebody has opened that are still to download, in the order they were opened, which go before
    /// everything else (<see cref="Open"/>): a batch of them at a time, the rest waiting their turn. One that stops
    /// waiting, downloaded or gone, is forgotten.
    /// </summary>
    private readonly List<long> _opened = [];
    private bool _rebuilt;

    public MailCopy(MailAccount account, MailAccountStore accounts, Func<MailStore> store, MailOptions options, ILogger logger,
        Func<string, StorageReport?>? space = null, Action? changed = null, Action? arrived = null, Action<string, string?>? answered = null)
    {
        _answered = answered ?? ((_, _) => { });
        _space = space ?? Storage.For;
        _changed = changed ?? (() => { });
        _arrived = arrived ?? (() => { });
        _account = account;
        _accounts = accounts;
        _store = store;
        _options = options;
        _logger = logger;
    }

    public MailCopyStatus Status { get; } = new();

    private DateTimeOffset Now => _options.Clock.GetUtcNow();
    private MailProvider Provider => MailProviders.Find(_account.ProviderId) ?? MailProviders.Find(MailProviders.Custom)!;

    public void Start() => _running ??= Task.Run(() => RunAsync(_stop.Token));

    /// <summary>Asks the copy to look now rather than at its next turn.</summary>
    public void Poke() => _poked.TrySetResult();

    internal const string OnItsWay = "Uncloud is downloading this message. It will show here once it’s done.";
    internal const string CantReachYet = "Uncloud can’t reach this account right now. It will download this message first once it can.";
    internal const string GmailRefused = "Gmail won’t let Uncloud download any more from this account right now. Read it in " +
                                         "Gmail for now. It will be copied here once Gmail allows it.";
    internal const string TodaysUsedUp = "Uncloud has reached today’s download limit for this Gmail account, so your phone and " +
                                         "other mail apps keep working. Read it in Gmail for now. It will be copied here when " +
                                         "the limit resets.";
    internal const string NoRoomForIt = "There isn’t room on your Uncloud drive for this message. Make some room and it will be copied.";

    /// <summary>
    /// Asks for these messages, which somebody has opened, to be downloaded before anything else: past Uncloud's own
    /// share of Gmail's daily allowance, by <see cref="MailOptions.GmailOpenedExtra"/>, but not once Gmail has refused,
    /// nor past the room on the drive. Gives back, for each still to download, what's happening to it, in words.
    /// </summary>
    internal IReadOnlyDictionary<long, string> Open(IReadOnlyCollection<long> ids)
    {
        var said = new Dictionary<long, string>();
        var store = _store();
        using var index = store.OpenIndex();
        var still = index.StillToDownload(_account.Id, ids);
        if (still.Count == 0) return said;
        var gmail = index.IsGmail(_account.Id);
        var (spent, paused) = gmail ? index.Allowance(_account.Id, Today) : (0, null);
        var left = gmail ? _options.GmailAllowance + Math.Max(_options.GmailOpenedExtra, 0) - spent : long.MaxValue;
        var room = Storage.Room(_space(store.Root)?.FreeBytes) ?? long.MaxValue;
        var added = false;
        foreach (var (id, size) in still)
        {
            // A size the server didn't give is taken as the most a batch holds, as downloading takes it.
            var need = size > 0 ? size : _options.BatchBytes;
            if (paused > Now) said[id] = GmailRefused;
            else if (need > left) said[id] = TodaysUsedUp;
            else if (need > room) said[id] = NoRoomForIt;
            else
            {
                lock (_opened)
                    if (!_opened.Contains(id))
                    {
                        _opened.Add(id);
                        added = true;
                    }
                said[id] = Status.State == MailCopyState.Failed ? CantReachYet : OnItsWay;
            }
        }
        // Asked for afresh, not each time the conversation is read again while it's on its way.
        if (added) Poke();
        return said;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested) await _stop.CancelAsync();
        if (_running is not null)
        {
            try { await _running; }
            catch (OperationCanceledException) { /* Stopped, as asked. */ }
        }
        foreach (var watcher in _watchers.Values) await watcher.DisposeAsync();
        _watchers.Clear();
        Status.State = MailCopyState.Stopped;
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var retry = _options.RetryAfter;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                _note = null;
                bool more;
                // However a server stalls, partway through a request or between them, a look ends in the end, and is
                // tried again as anything else that went wrong is.
                using (var look = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    look.CancelAfter(_options.LookLimit);
                    try { more = await PassAsync(look.Token); }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        throw new TimeoutException($"{_account.Imap.Host} didn't respond in time.");
                    }
                }
                // What the look had to say: why copying is paused, if it is. Anything that was wrong before has passed.
                Status.Problem = _note;
                Status.Passed(Now, paused: _note is not null);
                retry = _options.RetryAfter;
                if (more)
                {
                    // The look already spent its interval downloading, or was asked to look now. Read details
                    // again and carry on, rather than waiting the interval out while the past is still to copy.
                    if (_poked.Task.IsCompleted)
                        _poked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                else
                    await WaitAsync(_options.AskEvery, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                Status.Failed(Words(error));
                _logger.LogWarning(error, "Couldn't copy mail account {Account}", _account.Id);
                // What's been opened was said to be on its way; now it waits for the account to be reached.
                try
                {
                    using var index = _store().OpenIndex();
                    Retell(index, Opened());
                }
                catch (Exception telling) when (telling is IOException or UnauthorizedAccessException or LibraryException
                                                    or Microsoft.Data.Sqlite.SqliteException)
                {
                    _logger.LogWarning(telling, "Couldn't say why opened messages of mail account {Account} wait", _account.Id);
                }
                await DisconnectAsync();
                try { await Task.Delay(retry, stop); }
                catch (OperationCanceledException) { break; }
                retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, TimeSpan.FromMinutes(30).Ticks));
            }
        }
        await DisconnectAsync();
    }

    /// <summary>Waits until it's time to look again, or something says to look now.</summary>
    private async Task WaitAsync(TimeSpan longest, CancellationToken stop)
    {
        var poked = _poked.Task;
        if (!poked.IsCompleted)
        {
            // The timer is put away when a poke comes first, rather than left running for each one.
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
            await Task.WhenAny(poked, Task.Delay(longest, waiting.Token));
            await waiting.CancelAsync();
        }
        stop.ThrowIfCancellationRequested();
        if (poked.IsCompleted) _poked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// One look through the account: what's new, changed and gone in each followed folder; then what that means for
    /// Uncloud's Trash; then bodies still to download. True when bodies are still waiting and the look stopped so
    /// details can be read again.
    /// </summary>
    private async Task<bool> PassAsync(CancellationToken stop)
    {
        var store = _store();
        // An attachment uploaded and never sent is only meant to wait a day, whether or not another is uploaded.
        store.ForgetUploadsBefore(Now.UtcDateTime.AddDays(-1));
        // A picture kept for a signature, the same: one neither a signature nor a draft names is let go of a day after
        // it was kept, not only the next time another picture is uploaded (docs/mail.md, Signatures). Every account's
        // signatures: this look is one account's, and the pictures belong to the person.
        var keptPictures = _accounts.SignaturesFor(_account.UserId).Values.SelectMany(signatures => signatures.Values)
            .SelectMany(signature => signature.Pictures).Select(picture => picture.Id).ToHashSet(StringComparer.Ordinal);
        store.ForgetPicturesBefore(Now.UtcDateTime.AddDays(-1), keptPictures);
        // Before the first look: whatever is kept here and the index doesn't know of is put back from its file, so
        // it's matched to the server rather than downloaded again.
        if (!_rebuilt)
        {
            await store.RebuildAsync(_account.Id, stop);
            _rebuilt = true;
        }
        var imap = await ConnectedAsync(stop);
        var gmail = imap.Capabilities.Contains("X-GM-EXT-1");
        using var index = store.OpenIndex();
        index.SetAccount(_account.Id, _account.Address, gmail);

        var folders = await FoldersAsync(imap, gmail, stop);
        index.SetFolders(_account.Id, folders.Select(folder => (folder.Folder.FullName, folder.Role)).ToList());

        // What people did in Uncloud first, so what's read next is the provider having done it.
        await ActAsync(index, imap, gmail, stop);

        Status.State = MailCopyState.Reading;
        // A message recorded from another folder earlier in this look can still be new mail when its inbox copy is read.
        _newThisPass.Clear();
        // Junk after the other folders, whatever order the server lists them in. Where a folder of all mail holds Junk
        // too (Proton's), a message that comes to Junk after Junk was read and before All Mail is would otherwise be
        // known only from All Mail when it's downloaded, and taken for mail that isn't junk: an answer to an invitation
        // in it would be heard.
        foreach (var followed in folders.Where(folder => folder.Copied).OrderBy(folder => folder.Role == MailRoles.Junk))
        {
            await ReadAsync(index, imap, followed, gmail, stop);
            _changed();
        }
        // Trash last, so a message moved there during this pass is already known from where it was.
        foreach (var followed in folders.Where(folder => !folder.Copied))
            await ReadAsync(index, imap, followed, gmail, stop);

        // Spam gone from Gmail's Spam went either nowhere (Gmail cleared it) or into Gmail's Trash (somebody deleted it),
        // which isn't read. Asked by Gmail's own id, so what somebody deleted keeps its 30 days.
        if (gmail && _gmailTrash is not null) await KeepTrashedSpamAsync(index, _gmailTrash, stop);

        // What's deleted at the provider goes into Uncloud's Trash; what's been there 30 days goes for good.
        index.Settle(_account.Id, Now, file => DeleteFile(store, file));
        index.Expire(_account.Id, Now - _options.KeepDeleted, file => DeleteFile(store, file));
        _changed();
        NoticeSentAs(index, gmail);

        // What's copied and backed up leaves the provider's server, where the account says so.
        var removing = await RemoveAsync(store, index, imap, gmail, stop);

        Status.State = MailCopyState.Downloading;
        var more = await DownloadAsync(store, index, imap, folders.Where(folder => folder.Copied).Select(folder => folder.Folder).ToList(),
            gmail, stop);

        if (imap.Capabilities.Contains(ImapCapability.Idle))
            await WatchAsync(folders.Where(folder => folder.Watched).Select(folder => folder.Folder.FullName).ToHashSet());
        return more || removing;
    }

    /// <summary>The folder of this name the server listed, or null.</summary>
    private IMailFolder? Listed(ImapClient imap, string name) =>
        name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? imap.Inbox : _listed.FirstOrDefault(folder => folder.FullName == name);

    /// <summary>The provider wouldn't do what was asked, or can't: there's nowhere to do it.</summary>
    private sealed class Refused(string message) : Exception(message);

    /// <summary>Not to be done yet: left waiting, without holding up what comes after it.</summary>
    private sealed class NotYet : Exception;

    /// <summary>
    /// Does at the provider, in the order they were done, what people did in Uncloud, which the copy shows done
    /// already. One the provider refuses is given up on, and the folders it touched are read again, so the copy goes
    /// back to how the provider has it. A connection that fails leaves the rest waiting for the next look.
    /// </summary>
    private async Task ActAsync(MailIndex index, ImapClient imap, bool gmail, CancellationToken stop)
    {
        var pending = index.Pending(_account.Id);
        if (pending.Count == 0) return;
        var known = index.Folders(_account.Id).ToDictionary(folder => folder.Name, StringComparer.Ordinal);
        bool Current(MailPlace place) =>
            known.TryGetValue(place.Folder, out var folder) && folder.UidValidity == place.Validity && Listed(imap, place.Folder) is not null;
        // Where each message is after what this look has done to it so far: an action asked for after another, before
        // either was done, acts on the message where the first left it, not where it was when it was asked for.
        var now = new Dictionary<long, List<MailPlace>>();
        foreach (var action in pending)
        {
            // Uncloud took it off the server since it was asked for: there's nothing there to do it to, and it was done
            // in the copy already.
            if (action.Kind is not (MailActionKinds.File or MailActionKinds.Forget) && index.Removed(action.Message))
            {
                index.Finished(action.Id);
                continue;
            }
            List<MailPlace> places;
            if (gmail && action.GmailId is { } gmailId)
                places = await GmailPlacesAsync(gmailId, stop);
            else if (now.TryGetValue(action.Message, out var left))
                places = left;
            else
                // Where it was when asked for, which this action may have taken it out of in the copy already, and
                // where the copy has read it to be since, as after an earlier action done at an earlier look.
                places = action.Places.Concat(index.PlacesOf(action.Message)).Where(Current)
                    .DistinctBy(place => (place.Folder, place.Uid)).ToList();
            try
            {
                if (action.Kind == MailActionKinds.File)
                    await FileAsync(index, gmail, action, stop);
                else
                {
                    var at = await DoAsync(index, imap, gmail, action, places, stop);
                    // Kept before this one is forgotten, so a look that stops here still does the next where the message
                    // is. Forget leaves it nowhere. A move that couldn't say where it went doesn't wipe a place already known.
                    if (action.Kind == MailActionKinds.Forget)
                    {
                        now[action.Message] = at;
                        index.Carry(action.Message, at);
                    }
                    else if (at.Count > 0)
                    {
                        now[action.Message] = at;
                        index.Carry(action.Message, at);
                    }
                    // In Junk in the copy before the action is dropped. All Mail treats a waiting spam action as
                    // already out; dropping it first would put the message back until Junk is read.
                    if (action.Kind == MailActionKinds.Spam)
                    {
                        index.SpamFinished(_account.Id, action.Message, action.Id, at);
                        continue;
                    }
                }
                index.Finished(action.Id);
            }
            catch (NotYet)
            {
            }
            catch (Exception error) when (error is ImapCommandException or Refused && action.Kind == MailActionKinds.File)
            {
                // Sent all the same; only the copy in Sent couldn't be filed.
                _logger.LogWarning(error, "{Host} wouldn't file a sent message of mail account {Account} in Sent", _account.Imap.Host,
                    _account.Id);
                index.Finished(action.Id);
                DeleteOutgoing(action);
            }
            catch (Exception error) when (error is ImapCommandException or Refused)
            {
                _logger.LogWarning(error, "{Host} wouldn't {Kind} a message of mail account {Account}", _account.Imap.Host, action.Kind,
                    _account.Id);
                // The provider left it where it was. What's still waiting has to look there: the copy may already have
                // taken that place away, so the next action's own snapshot can be empty.
                if (places.Count > 0)
                {
                    now[action.Message] = places;
                    index.Carry(action.Message, places);
                }
                index.Finished(action.Id);
                index.ReadAgain(_account.Id, action.Places.Concat(places).Select(place => place.Folder));
                await RereadFlagsAsync(index, imap, gmail, places, stop);
            }
        }
        _changed();
    }

    /// <summary>
    /// Files a sent message in Sent where the provider doesn't keep a copy itself. Gmail always does. Elsewhere, the
    /// first time an account sends, the copy waits a while, then looks in Sent for it: found, the provider keeps its own
    /// and is left to; not found, the copy files it, and does so from then on without looking.
    /// </summary>
    private async Task FileAsync(MailIndex index, bool gmail, PendingAction action, CancellationToken stop)
    {
        var path = Outgoing(action);
        if (path is null || !File.Exists(path)) return;
        var keeps = gmail ? true : index.KeepsSent(_account.Id);
        if (keeps == true)
        {
            File.Delete(path);
            return;
        }
        var sent = _listed.FirstOrDefault(folder => MailRoles.Of(folder) == MailRoles.Sent)
                   ?? throw new Refused($"{Provider.Named(_account.Imap)} has no Sent folder.");
        using var message = await MimeKit.MimeMessage.LoadAsync(path, stop);
        if (keeps is null)
        {
            if (Now - action.CreatedAt < _options.SentSettle) throw new NotYet();
            await sent.OpenAsync(FolderAccess.ReadOnly, stop);
            var found = await WithMessageIdAsync(sent, message.MessageId ?? "", stop);
            if (found.Count > 0)
            {
                index.SetKeepsSent(_account.Id, true);
                File.Delete(path);
                return;
            }
        }
        await sent.AppendAsync(new AppendRequest(message, MessageFlags.Seen, message.Date), stop);
        // Only once the copy has filed one: a filing the provider refused leaves the next send to look again.
        if (keeps is null) index.SetKeepsSent(_account.Id, false);
        File.Delete(path);
    }

    /// <summary>The file a sent message waits in, named by what the sending queued, never by anything else.</summary>
    private string? Outgoing(PendingAction action) =>
        action.Target is { } name && System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9a-f]{32}$")
            ? Path.Combine(_store().OutgoingOf(_account.Id), name + ".eml")
            : null;

    private void DeleteOutgoing(PendingAction action)
    {
        if (Outgoing(action) is { } path && File.Exists(path)) File.Delete(path);
    }

    /// <summary>Where a Gmail message is now, found by Gmail's own id: in All Mail, in Spam, or in Trash.</summary>
    private async Task<List<MailPlace>> GmailPlacesAsync(ulong gmailId, CancellationToken stop)
    {
        var places = new List<MailPlace>();
        foreach (var role in new[] { MailRoles.All, MailRoles.Junk, MailRoles.Trash })
        {
            if (_listed.FirstOrDefault(folder => MailRoles.Of(folder) == role) is not { } folder) continue;
            if (!folder.IsOpen) await folder.OpenAsync(FolderAccess.ReadOnly, stop);
            foreach (var uid in await folder.SearchAsync(SearchQuery.GMailMessageId(gmailId), stop))
                places.Add(new MailPlace(folder.FullName, role, folder.UidValidity, uid.Id));
        }
        return places;
    }

    /// <summary>Does one action at the provider. Returns where the message is now.</summary>
    private async Task<List<MailPlace>> DoAsync(MailIndex index, ImapClient imap, bool gmail, PendingAction action, List<MailPlace> places,
        CancellationToken stop)
    {
        IMailFolder Need(string role) =>
            (role == MailRoles.Inbox ? imap.Inbox : _listed.FirstOrDefault(folder => MailRoles.Of(folder) == role))
            ?? throw new Refused($"{Provider.Named(_account.Imap)} has no {role} folder.");
        async Task<IMailFolder> OpenAsync(IMailFolder folder)
        {
            if (!folder.IsOpen || folder.Access != FolderAccess.ReadWrite) await folder.OpenAsync(FolderAccess.ReadWrite, stop);
            return folder;
        }
        static List<UniqueId> Uids(IEnumerable<MailPlace> at) => at.Select(place => new UniqueId(place.Validity, place.Uid)).ToList();
        IEnumerable<IGrouping<string, MailPlace>> In(Func<MailPlace, bool> where) => places.Where(where).GroupBy(place => place.Folder);

        async Task StoreAsync(Func<MailPlace, bool> where, IStoreFlagsRequest request)
        {
            foreach (var group in In(where)) await (await OpenAsync(Listed(imap, group.Key)!)).StoreAsync(Uids(group), request, stop);
        }
        async Task LabelAsync(StoreAction how, string label)
        {
            // Gmail's labels are on the message, whichever of its places they're asked of; All Mail holds it once.
            foreach (var group in In(place => place.Role == MailRoles.All))
                await (await OpenAsync(Listed(imap, group.Key)!)).StoreAsync(Uids(group), new StoreLabelsRequest(how, [label]) { Silent = true }, stop);
        }
        // Moves what's where it says to the destination, and says where the message is then: the UIDs the server gave
        // (UIDPLUS), or else found there by its Message-ID.
        async Task<List<MailPlace>> MoveAsync(Func<MailPlace, bool> where, IMailFolder destination)
        {
            var after = places.Where(place => !where(place) || place.Folder == destination.FullName).ToList();
            var unknown = false;
            foreach (var group in In(where).Where(group => group.Key != destination.FullName))
            {
                var map = await (await OpenAsync(Listed(imap, group.Key)!)).MoveToAsync(Uids(group), new MoveRequest(destination), stop);
                foreach (var uid in Uids(group))
                {
                    if (map.TryGetValue(uid, out var to))
                        after.Add(new MailPlace(destination.FullName, MailRoles.Of(destination), to.Validity, to.Id));
                    else
                        unknown = true;
                }
            }
            if (unknown && index.MessageIdOf(action.Message) is { } messageId)
            {
                if (!destination.IsOpen) await destination.OpenAsync(FolderAccess.ReadOnly, stop);
                foreach (var uid in await WithMessageIdAsync(destination, messageId, stop))
                    after.Add(new MailPlace(destination.FullName, MailRoles.Of(destination), destination.UidValidity, uid.Id));
            }
            return after;
        }
        async Task<(IMailFolder Trash, IList<UniqueId> Found)> InGmailTrashAsync()
        {
            var trash = await OpenAsync(Need(MailRoles.Trash));
            return (trash, action.GmailId is { } id ? await trash.SearchAsync(SearchQuery.GMailMessageId(id), stop) : []);
        }
        async Task ExpungeAsync(IMailFolder folder, IList<UniqueId> uids)
        {
            if (uids.Count == 0) return;
            await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, stop);
            await folder.ExpungeAsync(uids, new ExpungeRequest(), stop);
        }

        switch (action.Kind)
        {
            case MailActionKinds.Read or MailActionKinds.Unread or MailActionKinds.Flag or MailActionKinds.Unflag:
                var flag = action.Kind is MailActionKinds.Read or MailActionKinds.Unread ? MessageFlags.Seen : MessageFlags.Flagged;
                var how = action.Kind is MailActionKinds.Read or MailActionKinds.Flag ? StoreAction.Add : StoreAction.Remove;
                await StoreAsync(_ => true, new StoreFlagsRequest(how, flag) { Silent = true });
                return places;
            case MailActionKinds.Archive when gmail:
                await LabelAsync(StoreAction.Remove, @"\Inbox");
                return places;
            case MailActionKinds.Archive:
                return await MoveAsync(place => place.Role == MailRoles.Inbox, Need(MailRoles.Archive));
            case MailActionKinds.Delete:
                // On Gmail, out of All Mail (or Spam); elsewhere, out of every folder but All Mail, which follows them.
                var trash = Need(MailRoles.Trash);
                if (gmail) return await MoveAsync(place => place.Role is MailRoles.All or MailRoles.Junk, trash);
                if (places.Any(place => place.Role is not (MailRoles.All or MailRoles.Trash)))
                    return await MoveAsync(place => place.Role is not (MailRoles.All or MailRoles.Trash), trash);
                return await MoveAsync(place => place.Role == MailRoles.All, trash);
            case MailActionKinds.Restore when gmail:
                var (bin, found) = await InGmailTrashAsync();
                if (found.Count == 0) throw new Refused("Gmail no longer has it in its Trash.");
                await bin.MoveToAsync(found, new MoveRequest(imap.Inbox), stop);
                return action.GmailId is { } restored ? await GmailPlacesAsync(restored, stop) : [];
            case MailActionKinds.Restore:
                return await MoveAsync(place => place.Role == MailRoles.Trash, imap.Inbox);
            case MailActionKinds.Forget when gmail:
                var (emptied, gone) = await InGmailTrashAsync();
                await ExpungeAsync(emptied, gone);
                return [];
            case MailActionKinds.Forget:
                foreach (var group in In(place => place.Role == MailRoles.Trash))
                    await ExpungeAsync(await OpenAsync(Listed(imap, group.Key)!), Uids(group));
                // Where the copy knew it to be in Trash, and wherever it is there by its Message-ID: deleted moments ago,
                // it may be in Trash before the copy has read where.
                if (action.Target is { Length: > 0 } messageId
                    && _listed.FirstOrDefault(folder => MailRoles.Of(folder) == MailRoles.Trash) is { } trashFolder)
                {
                    var opened = await OpenAsync(trashFolder);
                    await ExpungeAsync(opened, await WithMessageIdAsync(opened, messageId, stop));
                }
                return [];
            case MailActionKinds.Spam:
                return await MoveAsync(
                    place => gmail ? place.Role == MailRoles.All : place.Role is not (MailRoles.Junk or MailRoles.All or MailRoles.Trash),
                    Need(MailRoles.Junk));
            case MailActionKinds.NotSpam:
                return await MoveAsync(place => place.Role == MailRoles.Junk, imap.Inbox);
            case MailActionKinds.Move:
                var into = Listed(imap, action.Target ?? "") ?? throw new Refused($"{Provider.Named(_account.Imap)} has no folder {action.Target}.");
                return await MoveAsync(place => place.Role is not (MailRoles.All or MailRoles.Trash), into);
            case MailActionKinds.Label or MailActionKinds.Unlabel:
                await LabelAsync(action.Kind == MailActionKinds.Label ? StoreAction.Add : StoreAction.Remove, action.Target ?? "");
                return places;
            default:
                return places;
        }
    }

    /// <summary>
    /// Takes off the provider's server what the account says to, once Uncloud has a safe copy of it (docs/mail.md,
    /// Removing mail from the provider): its file whole, and named in the account's removal list, before a backup that
    /// read every file started; and that backup in the storage backups go to now. First, though, what an index rebuilt
    /// from the files put back is settled, now every folder has been read; and while the setting is on, what's newly
    /// whole is named in the list, which is on the drive before any backup that lets it go. Whatever was being taken off
    /// and is still on the server is taken off before anything more. True when there's more to take off now.
    /// </summary>
    private async Task<bool> RemoveAsync(MailStore store, MailIndex index, ImapClient imap, bool gmail, CancellationToken stop)
    {
        index.Resolve(_account.Id);
        var setting = _accounts.RemovalOf(_account.Id);
        var cutoff = setting.Cutoff(Now).ToUnixTimeMilliseconds();
        // Turned off, or made longer, partway through taking some off: those still in a folder there stay.
        index.Unmark(_account.Id, cutoff);
        if (!setting.On) return false;
        while (index.Unlisted(_account.Id, ListChunk) is { Count: > 0 } unlisted)
        {
            stop.ThrowIfCancellationRequested();
            // Only what's really here: a file gone from the drive is copied again, and listed once it's back.
            var here = unlisted.Where(each => Whole(store, each.Entry.File)).ToList();
            if (here.Count < unlisted.Count) Lose(index, [.. unlisted.Where(each => !here.Contains(each)).Select(each => each.Id)]);
            store.NoteRemovable(_account.Id, [.. here.Select(each => each.Entry)]);
            index.Listed([.. here.Select(each => each.Id)], Now);
        }

        // Nothing leaves, nor goes on leaving, without a backup that read every file since the list named it and since
        // the setting was chosen, in the storage backups go to now.
        if (_options.BackupsNow() is not { On: true, LastComplete: { } complete } || setting.Since is not { } since || complete <= since)
            return false;
        var backedUp = complete.ToUnixTimeMilliseconds();
        var batch = index.StillOnServer(_account.Id, cutoff, backedUp, _options.RemoveBatch);
        if (batch.Count == 0)
        {
            batch = index.MarkForRemoval(_account.Id, cutoff, backedUp, _options.RemoveBatch);
            // Where each is as it leaves, for an index rebuilt from the files to put it back there. Before it leaves.
            store.NoteRemovable(_account.Id, index.EntriesOf([.. batch.Select(message => message.Id)]));
            _changed();
        }
        // Its file checked once more, last of all: one gone from the drive is copied again rather than taken off.
        var missing = batch.Where(message => !Whole(store, message.File)).Select(message => message.Id).ToList();
        if (missing.Count > 0)
        {
            Lose(index, missing);
            batch = [.. batch.Where(message => !missing.Contains(message.Id))];
        }
        if (batch.Count == 0) return false;

        IReadOnlyList<(long Message, MailPlace Place)> taken;
        try
        {
            taken = await TakeOffAsync(imap, gmail, batch, stop);
        }
        catch (ImapCommandException error)
        {
            // Kept, and taken off again at the next look, once the folders it's in have been read through again.
            _logger.LogWarning(error, "{Host} wouldn't let Uncloud take messages of mail account {Account} off it", _account.Imap.Host,
                _account.Id);
            index.ReadAgain(_account.Id, batch.SelectMany(message => message.Places).Select(place => place.Folder));
            return false;
        }
        index.TakenOff(taken);
        _changed();
        return batch.Count == _options.RemoveBatch;
    }

    /// <summary>How many messages are named in the removal list at a time.</summary>
    private const int ListChunk = 2000;

    /// <summary>Whether a message's file is here, with something in it.</summary>
    private bool Whole(MailStore store, string file)
    {
        var path = store.FileOf(_account.Id, file);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    /// <summary>Files the index says are whole and aren't: copied again, and none of them taken off meanwhile.</summary>
    private void Lose(MailIndex index, IReadOnlyCollection<long> ids)
    {
        _logger.LogWarning("{Count} messages of mail account {Account} were missing from the drive; copying them again",
            ids.Count, _account.Id);
        index.Lost(ids);
    }

    /// <summary>
    /// Takes messages off the server for good: moved to the provider's Trash, as deleting does, then expunged there, as
    /// deleting forever does, so the room is free at once rather than when the provider empties its Trash. On Gmail,
    /// out of All Mail and Spam; elsewhere, out of every folder but one of all mail, which follows them, and out of
    /// Trash where a message is there too. Without a Trash, expunged where it is. Returns the places it was taken out
    /// of. Any other, such as a folder of all mail that kept it, is found at the next look and taken off then.
    /// </summary>
    private async Task<IReadOnlyList<(long Message, MailPlace Place)>> TakeOffAsync(ImapClient imap, bool gmail,
        IReadOnlyList<RemovingMessage> messages, CancellationToken stop)
    {
        var taken = new List<(long Message, MailPlace Place)>();
        var trash = gmail ? _gmailTrash : _listed.FirstOrDefault(folder => MailRoles.Of(folder) == MailRoles.Trash);
        var moving = new List<(MailPlace Place, RemovingMessage Message)>();
        var inTrash = new List<(MailPlace Place, RemovingMessage Message)>();
        foreach (var message in messages)
        {
            var away = message.Places.Where(place => place.Role != MailRoles.Trash).ToList();
            if (!gmail && away.Any(place => place.Role != MailRoles.All)) away = [.. away.Where(place => place.Role != MailRoles.All)];
            moving.AddRange(away.Select(place => (place, message)));
            inTrash.AddRange(message.Places.Where(place => place.Role == MailRoles.Trash).Select(place => (place, message)));
        }

        var expunging = new List<UniqueId>();
        var unsaid = new List<RemovingMessage>();
        foreach (var group in moving.GroupBy(each => each.Place.Folder))
        {
            if (Listed(imap, group.Key) is not { } folder) continue;
            await folder.OpenAsync(FolderAccess.ReadWrite, stop);
            // Numbered afresh since it was read: the next look reads it again, and finds what's still there.
            var current = group.Where(each => each.Place.Validity == folder.UidValidity).ToList();
            if (current.Count == 0) continue;
            var uids = current.Select(each => new UniqueId(folder.UidValidity, each.Place.Uid)).ToList();
            if (trash is null)
            {
                await DeleteForeverAsync(folder, uids, stop);
                taken.AddRange(current.Select(each => (each.Message.Id, each.Place)));
                continue;
            }
            var moved = await folder.MoveToAsync(uids, new MoveRequest(trash), stop);
            foreach (var (place, message) in current)
            {
                if (moved.TryGetValue(new UniqueId(folder.UidValidity, place.Uid), out var to)) expunging.Add(to);
                else unsaid.Add(message);
            }
            taken.AddRange(current.Select(each => (each.Message.Id, each.Place)));
        }
        if (trash is null) return taken;

        await trash.OpenAsync(FolderAccess.ReadWrite, stop);
        var emptied = inTrash.Where(each => each.Place.Validity == trash.UidValidity).ToList();
        expunging.AddRange(emptied.Select(each => new UniqueId(trash.UidValidity, each.Place.Uid)));
        taken.AddRange(emptied.Select(each => (each.Message.Id, each.Place)));
        // Moved, but the server didn't say where it put it: found in Trash by Gmail's own id, or exactly by its
        // Message-ID, and then only when it's the one message there with it. Two might be another message somebody
        // deleted, with the same Message-ID, which is left in the provider's Trash, and this one with it.
        foreach (var message in unsaid.Distinct())
        {
            if (gmail && message.GmailId is { } gmailId)
                expunging.AddRange(await trash.SearchAsync(SearchQuery.GMailMessageId(gmailId), stop));
            else if (message.MessageId is { Length: > 0 } messageId
                     && await WithMessageIdAsync(trash, messageId, stop) is { Count: 1 } found)
                expunging.AddRange(found);
        }
        await DeleteForeverAsync(trash, [.. expunging.Distinct()], stop);
        return taken;
    }

    /// <summary>Marks these deleted in an open folder and expunges them, and nothing else there.</summary>
    private static async Task DeleteForeverAsync(IMailFolder folder, IList<UniqueId> uids, CancellationToken stop)
    {
        if (uids.Count == 0) return;
        await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, stop);
        await folder.ExpungeAsync(uids, new ExpungeRequest(), stop);
    }

    /// <summary>
    /// The messages in an open folder whose Message-ID is this one exactly. IMAP searches for a header that contains it,
    /// so one whose Message-ID merely contains this one (ba@… for a@…) is passed over: it isn't to be moved, nor
    /// deleted forever, in this one's place.
    /// </summary>
    internal static async Task<IList<UniqueId>> WithMessageIdAsync(IMailFolder folder, string messageId, CancellationToken stop)
    {
        var found = await folder.SearchAsync(SearchQuery.HeaderContains("Message-ID", messageId), stop);
        if (found.Count == 0) return found;
        var wanted = messageId.Trim().TrimStart('<').TrimEnd('>').Trim();
        var summaries = await folder.FetchAsync(found, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope), stop);
        return summaries.Where(summary => string.Equals(summary.Envelope?.MessageId, wanted, StringComparison.Ordinal))
            .Select(summary => summary.UniqueId).ToList();
    }

    /// <summary>A message's flags and labels read again where it is, after the provider refused to change them.</summary>
    private async Task RereadFlagsAsync(MailIndex index, ImapClient imap, bool gmail, List<MailPlace> places, CancellationToken stop)
    {
        foreach (var group in places.GroupBy(place => place.Folder))
        {
            if (Listed(imap, group.Key) is not { } folder) continue;
            await folder.OpenAsync(FolderAccess.ReadOnly, stop);
            UpdateFlags(index, folder, await folder.FetchAsync(group.Select(place => new UniqueId(place.Validity, place.Uid)).ToList(),
                FlagsRequest(gmail, null), stop));
        }
    }

    private async Task KeepTrashedSpamAsync(MailIndex index, IMailFolder trash, CancellationToken stop)
    {
        var candidates = index.ClearedSpam(_account.Id);
        if (candidates.Count == 0) return;
        await trash.OpenAsync(FolderAccess.ReadOnly, stop);
        var deleted = new List<long>();
        foreach (var (id, gmailId) in candidates)
            if ((await trash.SearchAsync(MailKit.Search.SearchQuery.GMailMessageId(gmailId), stop)).Count > 0) deleted.Add(id);
        index.LeftFrom(deleted, MailRoles.Trash);
    }

    private void DeleteFile(MailStore store, string file)
    {
        var path = store.FileOf(_account.Id, file);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Keeps a connection waiting with IDLE on each folder new mail arrives in, and on no others.</summary>
    private async Task WatchAsync(HashSet<string> folders)
    {
        foreach (var gone in _watchers.Keys.Where(folder => !folders.Contains(folder)).ToList())
        {
            await _watchers[gone].DisposeAsync();
            _watchers.Remove(gone);
        }
        foreach (var folder in folders.Where(folder => !_watchers.ContainsKey(folder)))
        {
            var watcher = new MailWatcher(_account, folder, () => _accounts.Password(_account), _options, Poke, _logger);
            _watchers[folder] = watcher;
            watcher.Start();
        }
    }

    /// <summary>
    /// Messages sent as an alias that the copy now has in Sent (on Gmail, All Mail labelled Sent): one from another
    /// address means the provider stopped sending as the alias (Gmail does so without a word when its Send mail as is
    /// taken away), so the alias is marked as sent from the account's own address instead, and isn't sent from until
    /// it's checked again. A message that only shares the Message-ID, such as one a list sent back, isn't that copy.
    /// Only an alias still said to work is changed: one checked again meanwhile has newer news.
    /// </summary>
    private void NoticeSentAs(MailIndex index, bool gmail)
    {
        foreach (var (alias, from) in index.SentAsSeen(_account.Id, Now, TimeSpan.FromDays(7)))
        {
            var address = MimeKit.InternetAddressList.TryParse(from ?? "", out var list)
                ? list.Mailboxes.FirstOrDefault()?.Address
                : null;
            if (address is null || address.Equals(alias, StringComparison.OrdinalIgnoreCase)) continue;
            var detail = gmail
                ? $"Gmail sent a message from {address} instead, so it no longer sends as {alias}. Add {alias} in Gmail’s settings, " +
                  "under Accounts, “Send mail as”, then check again."
                : $"{Provider.Name} sent a message from {address} instead, so it no longer sends as {alias}.";
            _accounts.SetAlias(_account.Id, alias, MailAliasStates.Rewritten, detail, Now, was: MailAliasStates.Works);
        }
    }

    private async Task<ImapClient> ConnectedAsync(CancellationToken stop)
    {
        if (_imap is { IsConnected: true, IsAuthenticated: true }) return _imap;
        await DisconnectAsync();
        var password = _accounts.Password(_account)
            ?? throw new LibraryException(
                "Uncloud can no longer read the password it saved for this account. Disconnect the account and connect it again.", "host_key");
        var imap = new ImapClient();
        try
        {
            imap.Alert += (_, e) =>
            {
                lock (_alerts) _alerts.Add(e.Message);
            };
            await MailSignIn.ConnectAsync(imap, Provider, _account.Imap, _options, stop);
            await imap.AuthenticateAsync(_account.Username, password, stop);
        }
        catch
        {
            imap.Dispose();
            throw;
        }
        _imap = imap;
        return imap;
    }

    private async Task DisconnectAsync()
    {
        if (_imap is null) return;
        var imap = _imap;
        _imap = null;
        if (imap.IsConnected) await MailSignIn.Quietly(() => imap.DisconnectAsync(quit: true, CancellationToken.None));
        imap.Dispose();
    }

    /// <param name="Copied">Whether its messages are copied. Trash is followed but not copied.</param>
    /// <param name="Watched">Whether new mail arrives in it, so it's waited on with IDLE as well as asked.</param>
    private sealed record Followed(IMailFolder Folder, string? Role, bool Copied, bool Watched);

    private async Task<List<Followed>> FoldersAsync(ImapClient imap, bool gmail, CancellationToken stop)
    {
        var listed = await imap.GetFoldersAsync(MailSignIn.Personal(imap, Provider, _account.Imap), StatusItems.None, subscribedOnly: false, stop);
        var selectable = listed
            .Where(folder => !folder.Attributes.HasFlag(FolderAttributes.NoSelect) && !folder.Attributes.HasFlag(FolderAttributes.NonExistent))
            .ToList();
        if (!selectable.Any(folder => folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase))) selectable.Insert(0, imap.Inbox);
        _listed = selectable;

        if (gmail && selectable.FirstOrDefault(folder => folder.Attributes.HasFlag(FolderAttributes.All)) is { } allMail)
        {
            // Labels are folders in IMAP, so one message appears in several. All Mail holds each once, except Spam and
            // Trash, which are folders of their own. Leaving All Mail is how a message is deleted, so Trash isn't read.
            // Two of the fifteen connections Gmail allows wait on All Mail and Spam.
            var followed = new List<Followed> { new(allMail, MailRoles.All, Copied: true, Watched: true) };
            if (selectable.FirstOrDefault(folder => folder.Attributes.HasFlag(FolderAttributes.Junk)) is { } spam)
                followed.Add(new Followed(spam, MailRoles.Junk, Copied: true, Watched: true));
            _gmailTrash = selectable.FirstOrDefault(folder => folder.Attributes.HasFlag(FolderAttributes.Trash));
            return followed;
        }

        // Elsewhere new mail arrives in the inbox and Junk, which are waited on; every other folder changes by what
        // people do, and is caught by asking.
        return selectable.Select(folder =>
        {
            var role = MailRoles.Of(folder);
            return new Followed(folder, role, Copied: role != MailRoles.Trash, Watched: role is MailRoles.Inbox or MailRoles.Junk);
        }).ToList();
    }

    private static FetchRequest DetailsRequest(ImapClient imap, bool gmail)
    {
        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate |
                    MessageSummaryItems.Size | MessageSummaryItems.Flags;
        if (gmail) items |= MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId | MessageSummaryItems.GMailLabels;
        if (imap.Capabilities.Contains(ImapCapability.CondStore)) items |= MessageSummaryItems.ModSeq;
        return new FetchRequest(items);
    }

    /// <summary>
    /// Brings the copy's idea of one folder up to date, tracking every message by its UID, never by counting: a count
    /// that went up by one and down by one looks like no change. New UIDs' details are read; with CONDSTORE, only the
    /// flags that changed are read again; and what's gone is learned by comparing UIDs, whenever the server holds a
    /// different number of messages than the copy knows of and every so often anyway. A folder numbered afresh (a new
    /// UIDVALIDITY) is read again from the start. Trash is read only to see which known messages are in it.
    /// </summary>
    private async Task ReadAsync(MailIndex index, ImapClient imap, Followed followed, bool gmail, CancellationToken stop)
    {
        var folder = followed.Folder;
        var linkOnly = !followed.Copied;
        await folder.OpenAsync(FolderAccess.ReadOnly, stop);
        // The mark from opening the folder. One learned later, from a change that arrives while this look is still
        // reading, isn't what's kept: the next look would see no difference and never ask for that change.
        var seenModSeq = folder.HighestModSeq;
        var stored = index.Folder(_account.Id, folder.FullName)!;
        var validity = folder.UidValidity;
        var last = stored.LastUid;
        var modSeq = stored.HighestModSeq;
        if (stored.UidValidity != 0 && stored.UidValidity != validity)
        {
            // The UIDs known for this folder mean nothing now. Its messages are matched again by Gmail's id or their
            // Message-ID as it's read, and only what isn't found again counts as deleted.
            index.ForgetPlaces(_account.Id, folder.FullName);
            last = 0;
            modSeq = 0;
        }

        // CONDSTORE is the server's, but a folder can still have no mod-sequences (NOMODSEQ): then it's read as without.
        var condStore = imap.Capabilities.Contains(ImapCapability.CondStore) && seenModSeq > 0;
        var request = DetailsRequest(imap, gmail);
        var compareDue = !_compared.TryGetValue(folder.FullName, out var compared) || Now - compared >= _options.CompareEvery;
        // Without CONDSTORE every message's flags are read again instead, as often as UIDs are compared, on a clock of
        // their own: a comparison a changed count brought on mustn't put the next reading of flags off again.
        var flagsDue = !condStore && (!_flagsRead.TryGetValue(folder.FullName, out var flagsRead) || Now - flagsRead >= _options.CompareEvery);
        if (folder.Count == 0)
        {
            index.RemovePlaces(_account.Id, folder.FullName, followed.Role, index.Uids(_account.Id, folder.FullName));
            _compared[folder.FullName] = Now;
        }
        else if (last == 0)
        {
            // The first read of a folder, newest first, a chunk at a time. Resumable: what's already known is skipped.
            var all = await folder.SearchAsync(MailKit.Search.SearchQuery.All, stop);
            var present = all.Select(uid => uid.Id).ToHashSet();
            var known = index.Uids(_account.Id, folder.FullName);
            index.RemovePlaces(_account.Id, folder.FullName, followed.Role, known.Where(uid => !present.Contains(uid)));
            var missing = all.Where(uid => !known.Contains(uid.Id)).OrderByDescending(uid => uid.Id).ToList();
            // Read through before and empty then, which leaves no last UID: whatever is in it now has come since.
            var arriving = stored.UidValidity == validity ? followed : null;
            var arrived = 0;
            var unlinked = linkOnly ? new List<UniqueId>() : null;
            foreach (var chunk in missing.Chunk(_options.DetailsChunk))
                arrived += Record(index, folder, validity, await folder.FetchAsync(chunk, request, stop), linkOnly, arriving, unlinked);
            Unlinked(folder, validity, unlinked);
            if (arrived > 0) _arrived();
            last = all.Count == 0 ? 0 : all.Max(uid => uid.Id);
            _compared[folder.FullName] = Now;
            _flagsRead[folder.FullName] = Now;
        }
        else
        {
            // Trash is read only to see which known messages are in it, but one can come to it after the other folders
            // were read: on Proton, to Trash and All Mail at once, and so known only from All Mail at the next look. What
            // it held last time that wasn't known yet is read again, once, now that the others have been read since.
            if (linkOnly && _unlinked.Remove(folder.FullName, out var again) && again.Validity == validity && again.Uids.Count > 0)
                Record(index, folder, validity, await folder.FetchAsync(again.Uids, request, stop), linkOnly);
            // "n:*" always answers with the newest message, even one already known, so only UIDs above the last count.
            var summaries = await folder.FetchAsync(new UniqueIdRange(new UniqueId(validity, last + 1), UniqueId.MaxValue), request, stop);
            var fresh = summaries.Where(summary => summary.UniqueId.Id > last).ToList();
            var unlinked = linkOnly ? new List<UniqueId>() : null;
            // Only here, past a folder's first read, is anything new mail: what a first read finds was there already.
            if (Record(index, folder, validity, fresh, linkOnly, arriving: followed, unlinked) > 0) _arrived();
            Unlinked(folder, validity, unlinked);
            if (fresh.Count > 0) last = fresh.Max(summary => summary.UniqueId.Id);

            if (condStore && modSeq == 0)
            {
                // The folder had no mod-sequences last time. Read every flag once before keeping a mark, or the
                // changes since then are skipped.
                UpdateFlags(index, folder, await folder.FetchAsync(UniqueIdRange.All, FlagsRequest(gmail, null), stop));
            }
            else if (condStore && modSeq > 0 && seenModSeq != modSeq)
                UpdateFlags(index, folder, await folder.FetchAsync(UniqueIdRange.All, FlagsRequest(gmail, modSeq), stop));

            // Gone from the server, or something moved: a count unlike the copy's says so at once, even when an arrival
            // and a removal came together. Trash holds more than the copy follows there, so its count is held against
            // what it was last time instead: a message put back from it is noticed at the next look, not in 30 minutes.
            var known = index.Uids(_account.Id, folder.FullName);
            var countChanged = linkOnly
                ? !_counts.TryGetValue(folder.FullName, out var before) || before != folder.Count
                : folder.Count != known.Count;
            if (countChanged || compareDue)
            {
                var present = (await folder.SearchAsync(MailKit.Search.SearchQuery.All, stop)).Select(uid => uid.Id).ToHashSet();
                index.RemovePlaces(_account.Id, folder.FullName, followed.Role, known.Where(uid => !present.Contains(uid)));
                _compared[folder.FullName] = Now;
            }
            if (flagsDue)
            {
                UpdateFlags(index, folder, await folder.FetchAsync(UniqueIdRange.All, FlagsRequest(gmail, null), stop));
                _flagsRead[folder.FullName] = Now;
            }
        }
        index.SetFolderState(_account.Id, folder.FullName, validity, last, condStore ? seenModSeq : 0);
        _counts[folder.FullName] = folder.Count;
    }

    private static FetchRequest FlagsRequest(bool gmail, ulong? changedSince)
    {
        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags;
        if (gmail) items |= MessageSummaryItems.GMailLabels;
        if (changedSince is not null) items |= MessageSummaryItems.ModSeq;
        return new FetchRequest(items) { ChangedSince = changedSince };
    }

    private void UpdateFlags(MailIndex index, IMailFolder folder, IEnumerable<IMessageSummary> summaries)
    {
        using var transaction = index.Begin();
        foreach (var summary in summaries)
            index.UpdateFlags(_account.Id, folder.FullName, summary.UniqueId.Id, summary.Flags ?? MessageFlags.None,
                summary.Keywords is { Count: > 0 } keywords ? string.Join(' ', keywords) : null, summary.GMailLabels?.ToList());
        transaction.Commit();
    }

    /// <summary>
    /// Keeps the newest of what a Trash read found that the copy didn't know of, as many as one request reads, to read
    /// again at the next look. Most of a Trash that only ever held its own messages is never known, and needn't be read
    /// twice over; what came to it during this look is the newest there.
    /// </summary>
    private void Unlinked(IMailFolder folder, uint validity, List<UniqueId>? unlinked)
    {
        if (unlinked is null) return;
        if (unlinked.Count == 0) _unlinked.Remove(folder.FullName);
        else _unlinked[folder.FullName] = (validity, [.. unlinked.OrderByDescending(uid => uid.Id).Take(_options.DetailsChunk)]);
    }

    /// <summary>
    /// Records messages' details, and says how many of them are new mail, when they've come into <paramref name="arriving"/>.
    /// With <paramref name="linkOnly"/>, the UIDs of those the copy doesn't know of go in <paramref name="unlinked"/>.
    /// </summary>
    private int Record(MailIndex index, IMailFolder folder, uint validity, IEnumerable<IMessageSummary> summaries, bool linkOnly,
        Followed? arriving = null, List<UniqueId>? unlinked = null)
    {
        var arrived = 0;
        var fresh = new List<long>();
        HashSet<string>? own = null;
        using var transaction = index.Begin();
        foreach (var summary in summaries)
        {
            var details = Details(summary);
            var id = index.Record(_account.Id, folder.FullName, validity, details, out var added, linkOnly);
            if (id == 0 && linkOnly) unlinked?.Add(summary.UniqueId);
            // Added in another folder earlier this look, or added here: either way this is its first look.
            if (arriving is not null && id != 0 && (added || _newThisPass.Contains(id))
                && IsNewMail(arriving, details, own ??= OwnAddresses()))
            {
                index.MarkNewMail(id, Now);
                arrived++;
            }
            if (added && id != 0) fresh.Add(id);
        }
        transaction.Commit();
        foreach (var id in fresh) _newThisPass.Add(id);
        return arrived;
    }

    /// <summary>
    /// Whether a message new to the copy is new mail to tell the person about: in the inbox (on Gmail, All Mail with
    /// the inbox label), not read already somewhere else, not from one of their own addresses, and come recently.
    /// Mail filed elsewhere by a rule, Spam, and what they sent themselves aren't. Nor is old mail moved into the
    /// inbox, which a server other than Gmail gives a new UID: one found again from an earlier look isn't new to the
    /// copy, and one from before is caught by its date.
    /// </summary>
    private bool IsNewMail(Followed followed, MessageDetails details, HashSet<string> own)
    {
        var inInbox = followed.Role == MailRoles.Inbox
            || (followed.Role == MailRoles.All && details.Labels?.Contains(@"\Inbox", StringComparer.OrdinalIgnoreCase) == true);
        if (!inInbox || details.Flags.HasFlag(MessageFlags.Seen) || details.ReceivedAt < Now - NewMailAge) return false;
        return !IsFrom(details.Sender, own);
    }

    /// <summary>Whether a message's From, as the copy keeps it, has one of these addresses.</summary>
    internal static bool IsFrom(string? sender, IReadOnlySet<string> addresses) =>
        sender is not null && MimeKit.InternetAddressList.TryParse(sender, out var from)
            && from.Mailboxes.Any(mailbox => addresses.Contains(mailbox.Address));

    /// <summary>How long ago a message may have come and still be new mail.</summary>
    internal static readonly TimeSpan NewMailAge = TimeSpan.FromDays(1);

    /// <summary>The account's own address and the aliases it may send as: mail from them is the person's own.</summary>
    private HashSet<string> OwnAddresses()
    {
        var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _account.Address };
        foreach (var alias in _accounts.Aliases(_account.Id)) own.Add(alias.Address);
        return own;
    }

    private MessageDetails Details(IMessageSummary summary)
    {
        var envelope = summary.Envelope;
        return new MessageDetails(
            summary.UniqueId.Id,
            envelope?.MessageId,
            envelope?.InReplyTo,
            summary.GMailMessageId,
            summary.GMailThreadId,
            envelope?.Subject,
            Join(envelope?.From),
            Join(envelope?.To),
            envelope?.Date,
            summary.InternalDate ?? envelope?.Date ?? Now,
            (long)(summary.Size ?? 0),
            summary.Flags ?? MessageFlags.None,
            summary.Keywords is { Count: > 0 } keywords ? string.Join(' ', keywords) : null,
            summary.GMailLabels?.ToList(),
            Join(envelope?.Cc));
    }

    private static string? Join(params MimeKit.InternetAddressList?[] lists)
    {
        var joined = string.Join(", ", lists.OfType<MimeKit.InternetAddressList>().SelectMany(list => list).Select(address => address.ToString()));
        return joined.Length > 0 ? joined : null;
    }

    /// <summary>
    /// Downloads messages whole, newest first, several to a request, keeping within Gmail's daily allowance. The past
    /// stops short of the part kept back for new mail, so what arrives later in the day is still copied that day. What
    /// somebody has opened goes before both, and a little past the allowance (<see cref="Open"/>).
    /// True when it stopped with bodies still waiting, so the next look can start at once.
    /// </summary>
    private async Task<bool> DownloadAsync(MailStore store, MailIndex index, ImapClient imap, IReadOnlyList<IMailFolder> folders,
        bool gmail, CancellationToken stop)
    {
        var started = Now;
        var names = folders.Select(folder => folder.FullName).ToList();
        // Asked for in this look and not given: gone since its details were read, most likely. Passed over until the
        // next look compares UIDs, so they don't stand in front of everything older.
        var passedOver = new HashSet<long>();
        Status.PausedUntil = null;
        while (!stop.IsCancellationRequested)
        {
            // What's left of the day's allowance for new mail, for older mail, which leaves the part kept back, and for
            // what somebody has opened, which goes a little past it.
            var allowance = long.MaxValue;
            var older = long.MaxValue;
            var forOpened = long.MaxValue;
            if (gmail)
            {
                var (spent, paused) = index.Allowance(_account.Id, Today);
                if (paused > Now)
                {
                    Pause(paused.Value, "Gmail says today's download limit is used up");
                    return false;
                }
                allowance = _options.GmailAllowance - spent;
                older = allowance - Math.Clamp(_options.GmailNewMailReserve, 0, _options.GmailAllowance);
                forOpened = allowance + Math.Max(_options.GmailOpenedExtra, 0);
            }
            var newSince = (Now - _options.NewMailFor).ToUnixTimeMilliseconds();

            // The first batch of what's been opened, which comes before the rest; any of it not among what's waiting isn't
            // waiting any more: downloaded, gone, passed over in this look, or nowhere the copy reads. Only those are
            // forgotten: the rest of the queue, and anything opened since, still wait their turn.
            // Asked again until the first batch is all still waiting, so the next opened come up as soon as those before
            // them are done with.
            HashSet<long> opened;
            IReadOnlyList<WaitingMessage> waiting;
            while (true)
            {
                lock (_opened) opened = [.. _opened.Take(_options.BatchMessages)];
                waiting = index.Waiting(_account.Id, _options.BatchMessages, names, passedOver, opened);
                var gone = opened.Except(waiting.Select(message => message.Id)).ToHashSet();
                if (gone.Count == 0) break;
                lock (_opened) _opened.RemoveAll(gone.Contains);
            }
            if (waiting.Count == 0) return false;

            // Several to a request, but not more than a batch's bytes, nor past what's left of the day's allowance (for
            // older mail, short of what's kept back for new), nor past the room left on the drive. A size the server
            // didn't give is taken as the most a batch holds, alone. What somebody opened first, then newest first, so
            // new mail comes before older.
            var free = _space(store.Root)?.FreeBytes;
            var room = Storage.Room(free) ?? long.MaxValue;
            var batch = new List<WaitingMessage>();
            long bytes = 0;
            var full = false;
            // Set aside, because it was opened and no longer fits even alone. The rest of this look is asked again,
            // so it doesn't stay in front of mail that does fit, and this look doesn't pause for the wrong reason.
            var deferred = false;
            foreach (var message in waiting)
            {
                var size = message.Size > 0 ? message.Size : _options.BatchBytes;
                if (batch.Count > 0 && (message.Size <= 0 || bytes + size > _options.BatchBytes)) break;
                var isOpened = opened.Contains(message.Id);
                if (bytes + size > (isOpened ? forOpened : message.Received >= newSince ? allowance : older))
                {
                    // Opened, and more than is left for it even alone: it waits its turn with the rest, rather than
                    // standing in front of new mail that does fit, and says so to whoever has it open.
                    if (isOpened && size > forOpened)
                    {
                        lock (_opened) _opened.Remove(message.Id);
                        Retell(index, [message.Id]);
                        deferred = true;
                        if (batch.Count == 0) continue;
                    }
                    break;
                }
                if (bytes + size > room)
                {
                    // Likewise for the drive. Opened messages are asked for before everything else, so one that no
                    // longer fits on its own would stand in front of every look until it did, including new mail
                    // that does fit. It goes back to the ordinary queue and whoever has it open is told why.
                    if (isOpened && size > room)
                    {
                        lock (_opened) _opened.Remove(message.Id);
                        Retell(index, [message.Id]);
                        deferred = true;
                        if (batch.Count == 0) continue;
                    }
                    full = true;
                    break;
                }
                batch.Add(message);
                bytes += size;
                if (message.Size <= 0) break;
            }
            if (batch.Count == 0)
            {
                if (deferred) continue;
                if (full)
                    NoRoom(waiting[0].Size > 0 ? waiting[0].Size : _options.BatchBytes, free);
                else if (waiting[0].Received < newSince && allowance > 0 && allowance > older)
                    // Only the past waits: new mail still comes, from what's kept back for it.
                    Pause(Tomorrow, "Uncloud has reached its daily limit for downloading this Gmail account's older mail, so " +
                                    "your phone and other mail apps keep working", olderOnly: true);
                else
                    Pause(Tomorrow, "Uncloud has reached its daily download limit for this Gmail account, so your phone and " +
                                    "other mail apps keep working");
                return false;
            }

            foreach (var group in batch.GroupBy(message => message.Folder))
            {
                var folder = folders.First(candidate => candidate.FullName == group.Key);
                var given = await FetchAsync(store, index, folder, group.ToList(), gmail, stop);
                _changed();
                if (given is null) return false;
                passedOver.UnionWith(group.Where(message => !given.Contains(message.Id)).Select(message => message.Id));
            }

            // New mail's details come before more of the past: after a while, or when told to look, the pass ends
            // while bodies remain, so the next one starts at once instead of waiting the interval out.
            if ((_poked.Task.IsCompleted || Now - started > _options.AskEvery)
                && index.Waiting(_account.Id, 1, names, passedOver).Count > 0)
                return true;
        }
        return false;
    }

    private void Answered(MailIndex index, long id, MailRead read)
    {
        if (read.Answer is not { } answer) return;
        try
        {
            if (index.MayApplyCalendarReply(id)) _answered(answer.Calendar, answer.From);
        }
        // Whatever becomes of it, the message is kept as it came.
        catch (Exception error) when (error is not OperationCanceledException) { _logger.LogWarning(error, "Couldn't hear an answer to an invitation"); }
    }

    /// <returns>The ids of the messages now whole, or null when Gmail refused for its allowance and copying is paused.</returns>
    private async Task<HashSet<long>?> FetchAsync(MailStore store, MailIndex index, IMailFolder folder, List<WaitingMessage> messages,
        bool gmail, CancellationToken stop)
    {
        var given = new HashSet<long>();
        // A message whose file is already here (the index was rebuilt) isn't downloaded again.
        var wanted = new Dictionary<uint, WaitingMessage>();
        foreach (var message in messages)
        {
            var path = store.FileOf(_account.Id, message.File);
            if (File.Exists(path))
            {
                var read = await MailText.ReadAsync(path, stop);
                index.Downloaded(message.Id, read.Body, read.Attachments, new FileInfo(path).Length, read.References);
                Answered(index, message.Id, read);
                given.Add(message.Id);
            }
            else
            {
                wanted[message.Uid] = message;
            }
        }
        if (wanted.Count == 0) return given;

        if (!folder.IsOpen) await folder.OpenAsync(FolderAccess.ReadOnly, stop);
        // The UIDs were read under the folder's UIDVALIDITY of then. Numbered afresh since, they'd name other messages:
        // the next look reads the folder again first.
        if (index.Folder(_account.Id, folder.FullName)?.UidValidity != folder.UidValidity) return given;
        lock (_alerts) _alerts.Clear();
        try
        {
            await ((ImapFolder)folder).GetStreamsAsync(wanted.Keys.Select(uid => new UniqueId(folder.UidValidity, uid)).ToList(),
                async (_, _, uid, stream, cancellation) =>
                {
                    if (!wanted.TryGetValue(uid.Id, out var message)) return;
                    var path = store.FileOf(_account.Id, message.File);
                    var partial = path + ".part";
                    long length;
                    await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await stream.CopyToAsync(file, cancellation);
                        await file.FlushAsync(cancellation);
                        length = file.Length;
                    }
                    File.Move(partial, path, overwrite: true);
                    var read = await MailText.ReadAsync(path, cancellation);
                    index.Downloaded(message.Id, read.Body, read.Attachments, length, read.References);
                    Answered(index, message.Id, read);
                    given.Add(message.Id);
                    if (gmail) index.Spent(_account.Id, Today, length);
                }, stop);
        }
        catch (Exception error) when (gmail && error is ImapCommandException or ImapProtocolException && OverAllowance(error))
        {
            index.Pause(_account.Id, Today, Now.AddDays(1));
            Pause(Now.AddDays(1), "Gmail says today's download limit is used up");
            // What's been opened and was on its way now waits for Gmail, which whoever has it open is told.
            Retell(index, Opened());
            await DisconnectAsync();
            return null;
        }
        return given;
    }

    private bool OverAllowance(Exception error)
    {
        string said;
        lock (_alerts) said = string.Join(' ', _alerts.Append(error.Message).Append((error as ImapCommandException)?.ResponseText ?? ""));
        return said.Contains("bandwidth", StringComparison.OrdinalIgnoreCase)
               || said.Contains("OVERQUOTA", StringComparison.OrdinalIgnoreCase)
               || said.Contains("exceeded", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The messages somebody has opened that are still to download, as they stand.</summary>
    private List<long> Opened()
    {
        lock (_opened) return [.. _opened];
    }

    /// <summary>
    /// Tells apps showing these opened messages to read them again: what's said of them (<see cref="Open"/>) has changed,
    /// though nothing in the index about them has.
    /// </summary>
    private void Retell(MailIndex index, IReadOnlyCollection<long> messages)
    {
        if (messages.Count == 0) return;
        index.Retell(messages);
        _changed();
    }

    private void Pause(DateTimeOffset until, string why, bool olderOnly = false)
    {
        Status.PausedUntil = until;
        Status.Problem = _note = olderOnly
            ? $"{why}. Copying older mail resumes after {until:yyyy-MM-dd HH:mm} UTC. New mail is still copied as it arrives."
            : $"{why}. Copying messages resumes after {until:yyyy-MM-dd HH:mm} UTC. You'll still see who new mail is from and its subject.";
    }

    /// <summary>Copying stops short of filling the drive, as uploads and imports do, and carries on when there's room.</summary>
    private void NoRoom(long needed, long? free) =>
        Status.Problem = _note =
            $"There isn't room on your Uncloud drive for more of {_account.Address}'s mail. The next message is {Storage.Describe(needed)}" +
            (free is { } bytes ? $" and {Storage.Describe(bytes)} is free" : "") +
            ". Make some room and copying resumes by itself. You'll still see who new mail is from and its subject.";

    private string Today => Now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private DateTimeOffset Tomorrow => new(Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);

    private string Words(Exception error)
    {
        if (error is LibraryException library) return library.Message;
        List<string> alerts;
        lock (_alerts) alerts = [.. _alerts];
        if (error is AuthenticationException)
            return $"{Provider.Named(_account.Imap)} no longer accepts the password Uncloud saved for {_account.Address}, so copying has " +
                   $"stopped. {Provider.SignInHint} Then disconnect the account and connect it again.";
        return MailSignIn.Explain(error, Provider, _account.Imap, "reading", alerts).Message;
    }
}
