using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace Homebase.Tests.Mail;

/// <summary>
/// A small IMAP and SMTP server for the mail engine's tests, run inside the test process on loopback. It speaks
/// just enough of each to stand in for Gmail, Zoho and the rest as the spike found them: STARTTLS with a
/// certificate it makes itself (which Uncloud accepts only on loopback, and only pinned), LOGIN, LIST with
/// SPECIAL-USE marks whether or not the capability is advertised, EXAMINE with CONDSTORE, UID SEARCH, UID FETCH
/// with CHANGEDSINCE, Gmail's X-GM-MSGID, X-GM-THRID and X-GM-LABELS, and IDLE.
///
/// A UID range ending in * is read as RFC 3501 has it: "n:*" always includes the newest message, even when its UID
/// is below n. Changes a test makes reach every connected client as a real server sends them, in one batch: a
/// message expunged and another delivered together go out as an EXPUNGE then an EXISTS, so the count is where it
/// was. Nothing here is a mail server anybody should use.
/// </summary>
public sealed class TestMailServer : IAsyncDisposable
{
    public const string BandwidthRefusal = "[ALERT] Account exceeded command or bandwidth limits. (Failure)";

    private readonly Lock _lock = new();
    private readonly TcpListener _imap = new(IPAddress.Loopback, 0);
    private readonly TcpListener _smtp = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _running = [];
    private readonly List<ImapSession> _sessions = [];
    private readonly List<TestFolder> _folders = [];
    private ulong _modSeq = 1;
    private uint _nextValidity = 1000;

    public TestMailServer()
    {
        Certificate = MakeCertificate();
        Fingerprint = Convert.ToHexString(SHA256.HashData(Certificate.RawData));
        AddFolder("INBOX");
        _imap.Start();
        _smtp.Start();
        _running.Add(AcceptAsync(_imap, client => new ImapSession(this, client).RunAsync(_stop.Token)));
        _running.Add(AcceptAsync(_smtp, client => new SmtpSession(this, client).RunAsync(_stop.Token)));
    }

    public X509Certificate2 Certificate { get; }
    /// <summary>The certificate's SHA-256, as Uncloud's configuration pins it.</summary>
    public string Fingerprint { get; }
    public int ImapPort => ((IPEndPoint)_imap.LocalEndpoint).Port;
    public int SmtpPort => ((IPEndPoint)_smtp.LocalEndpoint).Port;

    public string Address { get; set; } = "someone@example.test";
    public string Password { get; set; } = "an app password";
    /// <summary>Advertises X-GM-EXT-1 and answers Gmail's own fetch items.</summary>
    public bool Gmail { get; set; }
    public bool AdvertiseSpecialUse { get; set; } = true;
    public bool CondStore { get; set; } = true;
    public bool Idle { get; set; } = true;
    /// <summary>Answers FETCH without RFC822.SIZE, as a server that doesn't say how big its messages are.</summary>
    public bool OmitSizes { get; set; }
    /// <summary>Advertises NAMESPACE and answers that there's no personal namespace, as some servers do.</summary>
    public bool NoPersonalNamespace { get; set; }
    /// <summary>Never answers a request for whole messages, as a server that has stalled.</summary>
    public bool StallBodies { get; set; }

    /// <summary>When set, a command already read waits here before it is answered.</summary>
    public Task? HoldCommands { get; set; }
    /// <summary>
    /// When set, called with a folder's name as a client opens it, before it's answered: for mail that arrives part way
    /// through a look, after some folders have been read and before others.
    /// </summary>
    public Action<string>? Opening { get; set; }
    /// <summary>Refuses a details FETCH when the callback returns true, given the folder and message set.</summary>
    public Func<string, string, bool>? RefuseDetails { get; set; }
    /// <summary>When set, LOGIN is answered NO with this, whatever the password: how providers refuse for a reason.</summary>
    public string? ImapRefusal { get; set; }
    /// <summary>When set, AUTH is answered 535 with this, whatever the password.</summary>
    public string? SmtpRefusal { get; set; }
    /// <summary>Answers STORE, MOVE, COPY and EXPUNGE with NO, as a server that won't let a message be changed.</summary>
    public bool RefuseChanges { get; set; }
    /// <summary>Answers NO to this many of those commands, then does them. For a refusal in the middle of a queue.</summary>
    public int RefuseNextChanges
    {
        get { lock (_lock) return _refuseNext; }
        set { lock (_lock) _refuseNext = value; }
    }
    /// <summary>
    /// Closes the connection before the next command after this many STORE, MOVE, COPY or EXPUNGE commands have
    /// succeeded, once. A look can die between two actions.
    /// </summary>
    public int DropAfterChanges { get; set; }
    private int _refuseNext;
    private int _changesDone;
    private bool _dropNext;

    internal bool TakeRefusal()
    {
        lock (_lock)
        {
            if (_refuseNext <= 0) return false;
            _refuseNext--;
            return true;
        }
    }

    internal void NoteChange()
    {
        lock (_lock)
        {
            if (DropAfterChanges <= 0) return;
            if (++_changesDone >= DropAfterChanges) _dropNext = true;
        }
    }

    internal bool TakeDrop()
    {
        lock (_lock)
        {
            if (!_dropNext) return false;
            _dropNext = false;
            DropAfterChanges = 0;
            return true;
        }
    }
    /// <summary>Moves without saying where the messages went (no COPYUID), as a server without UIDPLUS does.</summary>
    public bool OmitCopyUid { get; set; }
    /// <summary>Once this many bytes of messages have been served, fetching more is answered as Gmail does.</summary>
    public long? BodyAllowance { get; set; }

    /// <summary>
    /// The next UID SEARCH answers as things stood, then changes this message's flags and reports the folder's new
    /// mod-sequence on that same reply: a change that arrived while the search was being answered.
    /// </summary>
    public (string Folder, uint Uid, string[] Flags)? ChangeDuringSearch { get; set; }

    /// <summary>UIDs whose bodies are left out of any answer, as for a message expunged since its details were read.</summary>
    public ConcurrentDictionary<uint, bool> WithheldBodies { get; } = new();

    public int ImapSignIns { get; private set; }
    public int SmtpSignIns { get; private set; }
    public long BodyBytesServed { get; private set; }
    /// <summary>Every IMAP command clients sent, without tags or passwords.</summary>
    public ConcurrentQueue<string> Commands { get; } = new();
    /// <summary>The same, each with the connection it came on: a copy's IDLE watchers talk to the server beside it.</summary>
    public ConcurrentQueue<(int Session, string Command)> SessionCommands { get; } = new();
    private int _sessionCount;
    /// <summary>The messages accepted through SMTP.</summary>
    public ConcurrentQueue<byte[]> Sent { get; } = new();
    /// <summary>Who each message sent was for, as SMTP was told (RCPT TO), Bcc included.</summary>
    public ConcurrentQueue<string[]> SentTo { get; } = new();
    /// <summary>When set, RCPT TO this address is refused, as for somebody who doesn't exist.</summary>
    public string? RefuseRecipient { get; set; }
    /// <summary>When set, RCPT TO this address is temporarily deferred, as with greylisting.</summary>
    public string? DeferRecipient { get; set; }
    /// <summary>Files a copy of each message sent in Sent itself, as Gmail, Zoho and Proton do; on Gmail, in All Mail labelled \Sent.</summary>
    public bool FilesSent { get; set; }
    /// <summary>Who each message sent was from, as SMTP was told (MAIL FROM), whatever its From says.</summary>
    public ConcurrentQueue<string> SentFrom { get; } = new();
    /// <summary>
    /// When set, the addresses besides <see cref="Address"/> a message's From may be. Any other is refused, as Fastmail
    /// and Zoho do, or with <see cref="RewritesFrom"/> sent from <see cref="Address"/> instead, as Gmail does.
    /// </summary>
    public HashSet<string>? SendsAs { get; set; }
    public bool RewritesFrom { get; set; }
    private readonly Queue<HeldSend> _holds = new();

    /// <summary>
    /// The next message sent not already held waits, once it has been read and before it's answered, until
    /// <see cref="HeldSend.LetGo"/>: a send still on its way. What it's answered with is decided then, so a test can
    /// change its mind meanwhile. Holds are taken in the order they were asked for.
    /// </summary>
    public HeldSend HoldNextSend()
    {
        var held = new HeldSend();
        lock (_lock) _holds.Enqueue(held);
        return held;
    }

    internal HeldSend? TakeHold()
    {
        lock (_lock) return _holds.TryDequeue(out var held) ? held : null;
    }

    public sealed class HeldSend
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Finishes once a message is being held here.</summary>
        public Task Holding => Started.Task;

        public void LetGo() => Released.TrySetResult();
    }
    /// <summary>A message whose text holds this is refused for what it says, as a spam filter refuses it.</summary>
    public string? RefuseMessagesWith { get; set; }
    /// <summary>A message whose text holds this is turned away for now, to be tried again later.</summary>
    public string? DeferMessagesWith { get; set; }
    /// <summary>Takes the From off every message sent, as a broken server might, so nobody can say who it's from.</summary>
    public bool StripsFrom { get; set; }
    /// <summary>A message sent to <see cref="Address"/> arrives in the inbox; on Gmail, in All Mail labelled \Inbox.</summary>
    public bool DeliversToSelf { get; set; }
    private ulong _nextGmailId = 9000;
    public int OpenSessions
    {
        get { lock (_lock) return _sessions.Count; }
    }

    /// <summary>A folder the server lists. With <paramref name="first"/>, ahead of the ones already there, inbox included.</summary>
    public TestFolder AddFolder(string name, string? use = null, bool first = false)
    {
        lock (_lock)
        {
            var folder = new TestFolder(name, use, _nextValidity++);
            if (first) _folders.Insert(0, folder);
            else _folders.Add(folder);
            return folder;
        }
    }

    public IReadOnlyList<uint> Uids(string folder)
    {
        lock (_lock) return Find(folder).Messages.Select(message => message.Uid).ToArray();
    }

    public IReadOnlyCollection<string> FlagsOf(string folder, uint uid)
    {
        lock (_lock) return [.. Find(folder).Messages.Single(message => message.Uid == uid).Flags];
    }

    public IReadOnlyList<string> LabelsOf(string folder, uint uid)
    {
        lock (_lock) return [.. Find(folder).Messages.Single(message => message.Uid == uid).Labels];
    }

    /// <summary>A message exactly as the server holds it, which is what a copy should hold too.</summary>
    public byte[] Raw(string folder, uint uid)
    {
        lock (_lock) return Find(folder).Messages.Single(message => message.Uid == uid).Raw;
    }

    /// <summary>
    /// Puts one message in several folders, as Proton keeps the same mail in All Mail and the inbox, and tells whoever
    /// is watching once they're all there.
    /// </summary>
    public void Deliver(MimeMessage message, params string[] folders)
    {
        lock (_lock)
        {
            var raw = Raw(message);
            foreach (var folder in folders) Append(Find(folder), raw, null, message.Date, null, null, null);
        }
        Notify();
    }

    /// <summary>Puts a message in a folder, as if it had arrived, and tells whoever is watching.</summary>
    public uint Deliver(string folder, MimeMessage message, IEnumerable<string>? flags = null, DateTimeOffset? received = null,
        ulong? gmailId = null, ulong? gmailThread = null, IEnumerable<string>? labels = null)
    {
        uint uid;
        lock (_lock) uid = Append(Find(folder), Raw(message), flags, received ?? message.Date, gmailId, gmailThread, labels);
        Notify();
        return uid;
    }

    public void Expunge(string folder, uint uid)
    {
        lock (_lock) Remove(Find(folder), uid);
        Notify();
    }

    /// <summary>One message goes and another comes, told to clients together: the count doesn't change.</summary>
    public uint ExpungeAndDeliver(string folder, uint expunged, MimeMessage message, ulong? gmailId = null)
    {
        uint uid;
        lock (_lock)
        {
            var target = Find(folder);
            Remove(target, expunged);
            uid = Append(target, Raw(message), null, message.Date, gmailId, gmailId, null);
        }
        Notify();
        return uid;
    }

    /// <summary>Moves a message as MOVE does: out of one folder, into another under a new UID, Gmail's ids kept.</summary>
    public uint Move(string from, uint uid, string to)
    {
        uint moved;
        lock (_lock)
        {
            var source = Find(from);
            var message = source.Messages.Single(m => m.Uid == uid);
            Remove(source, uid);
            moved = Append(Find(to), message.Raw, message.Flags, message.Received, message.GmailId, message.GmailThread, message.Labels);
        }
        Notify();
        return moved;
    }

    public void SetFlags(string folder, uint uid, params string[] flags)
    {
        lock (_lock)
        {
            var target = Find(folder);
            var message = target.Messages.Single(m => m.Uid == uid);
            message.Flags.Clear();
            foreach (var flag in flags) message.Flags.Add(flag);
            message.ModSeq = target.HighestModSeq = ++_modSeq;
        }
        Notify();
    }

    public void SetLabels(string folder, uint uid, params string[] labels)
    {
        lock (_lock)
        {
            var target = Find(folder);
            var message = target.Messages.Single(m => m.Uid == uid);
            message.Labels.Clear();
            message.Labels.AddRange(labels);
            message.ModSeq = target.HighestModSeq = ++_modSeq;
        }
        Notify();
    }

    /// <summary>The folder is numbered afresh, as a server that rebuilt it would: a new UIDVALIDITY, UIDs from 1.</summary>
    public void Renumber(string folder)
    {
        lock (_lock)
        {
            var target = Find(folder);
            target.UidValidity = _nextValidity++;
            target.UidNext = 1;
            foreach (var message in target.Messages) message.Uid = target.UidNext++;
            target.HighestModSeq = ++_modSeq;
        }
        Notify();
    }

    public static MimeMessage Message(string subject, DateTimeOffset date, string from = "Friend <friend@elsewhere.test>",
        string to = "someone@example.test", string? body = null, string? messageId = null)
    {
        var message = new MimeMessage();
        message.From.Add(InternetAddress.Parse(from));
        message.To.Add(InternetAddress.Parse(to));
        message.Subject = subject;
        message.Date = date;
        message.MessageId = messageId ?? $"{Guid.NewGuid():N}@elsewhere.test";
        message.Body = new TextPart("plain") { Text = body ?? $"About {subject}." };
        return message;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _imap.Stop();
        _smtp.Stop();
        try { await Task.WhenAll(_running).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception) { /* Sessions end however they end once their sockets go. */ }
        Certificate.Dispose();
        _stop.Dispose();
    }

    private TestFolder Find(string name) =>
        _folders.FirstOrDefault(folder => Same(folder.Name, name))
        ?? throw new InvalidOperationException($"The test server has no folder {name}.");

    private TestFolder? Lookup(string name) => _folders.FirstOrDefault(folder => Same(folder.Name, name));

    private static bool Same(string a, string b) =>
        a.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? b.Equals("INBOX", StringComparison.OrdinalIgnoreCase) : a == b;

    private uint Append(TestFolder folder, byte[] raw, IEnumerable<string>? flags, DateTimeOffset received,
        ulong? gmailId, ulong? gmailThread, IEnumerable<string>? labels)
    {
        var message = new TestMessage(raw, received, gmailId, gmailThread)
        {
            Uid = folder.UidNext++,
            ModSeq = ++_modSeq,
        };
        foreach (var flag in flags ?? []) message.Flags.Add(flag);
        message.Labels.AddRange(labels ?? []);
        folder.Messages.Add(message);
        folder.HighestModSeq = message.ModSeq;
        return message.Uid;
    }

    /// <summary>
    /// What a provider that keeps its own copy of what's sent does with a message it sent (<paramref name="filed"/>), and
    /// where one sent to the account itself arrives (<paramref name="arrives"/>): on Gmail, the two are one message.
    /// </summary>
    private void FileSent(byte[] raw, bool filed, bool arrives)
    {
        lock (_lock)
        {
            if (Gmail && _folders.FirstOrDefault(folder => folder.Use == "\\All") is { } all)
            {
                var id = _nextGmailId++;
                string[] labels = [.. filed ? ["\\Sent"] : Array.Empty<string>(), .. arrives ? ["\\Inbox"] : Array.Empty<string>()];
                Append(all, raw, filed ? ["\\Seen"] : [], DateTimeOffset.UtcNow, id, id, labels);
            }
            else
            {
                if (filed && _folders.FirstOrDefault(folder => folder.Use == "\\Sent") is { } sent)
                    Append(sent, raw, ["\\Seen"], DateTimeOffset.UtcNow, null, null, null);
                if (arrives) Append(Find("INBOX"), raw, null, DateTimeOffset.UtcNow, null, null, null);
            }
        }
        Notify();
    }

    /// <summary>A message's From, as <see cref="SendsAs"/> has it: allowed, refused, or rewritten to the account's own.</summary>
    internal byte[]? Allowed(byte[] raw)
    {
        if (StripsFrom)
        {
            var stripped = MimeMessage.Load(new MemoryStream(raw));
            stripped.From.Clear();
            using var written = new MemoryStream();
            stripped.WriteTo(written);
            return written.ToArray();
        }
        if (SendsAs is not { } allowed) return raw;
        var message = MimeMessage.Load(new MemoryStream(raw));
        var from = message.From.Mailboxes.FirstOrDefault();
        if (from is null || from.Address.Equals(Address, StringComparison.OrdinalIgnoreCase)
            || allowed.Contains(from.Address, StringComparer.OrdinalIgnoreCase))
            return raw;
        if (!RewritesFrom) return null;
        message.From.Clear();
        message.From.Add(new MailboxAddress(from.Name, Address));
        using var rewritten = new MemoryStream();
        message.WriteTo(rewritten);
        return rewritten.ToArray();
    }

    private void Remove(TestFolder folder, uint uid)
    {
        folder.Messages.RemoveAll(message => message.Uid == uid);
        folder.HighestModSeq = ++_modSeq;
    }

    private void Notify()
    {
        ImapSession[] sessions;
        lock (_lock) sessions = [.. _sessions];
        foreach (var session in sessions) session.Changed();
    }

    private static byte[] Raw(MimeMessage message)
    {
        var options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        using var stream = new MemoryStream();
        message.WriteTo(options, stream);
        return stream.ToArray();
    }

    private async Task AcceptAsync(TcpListener listener, Func<TcpClient, Task> serve)
    {
        var sessions = new List<Task>();
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(_stop.Token);
                sessions.Add(Task.Run(async () =>
                {
                    using (client)
                    {
                        try { await serve(client); }
                        catch (Exception) { /* A client that goes away mid-command is a client that went away. */ }
                    }
                }));
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        catch (SocketException) { }
        await Task.WhenAll(sessions);
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        // A certificate made in memory can't serve TLS on a Mac until it has been through PKCS #12.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    public sealed class TestFolder(string name, string? use, uint validity)
    {
        public string Name { get; } = name;
        /// <summary>The SPECIAL-USE mark, such as \Sent or \All.</summary>
        public string? Use { get; } = use;
        public uint UidValidity { get; internal set; } = validity;
        public uint UidNext { get; internal set; } = 1;
        public ulong HighestModSeq { get; internal set; } = 1;
        internal List<TestMessage> Messages { get; } = [];
    }

    internal sealed class TestMessage(byte[] raw, DateTimeOffset received, ulong? gmailId, ulong? gmailThread)
    {
        public uint Uid { get; set; }
        public byte[] Raw { get; } = raw;
        public DateTimeOffset Received { get; } = received;
        public ulong? GmailId { get; } = gmailId;
        public ulong? GmailThread { get; } = gmailThread;
        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Labels { get; } = [];
        public ulong ModSeq { get; set; }
    }

    /// <summary>Reads lines and counted bytes from a stream that STARTTLS can swap underneath.</summary>
    private sealed class Wire(Stream stream)
    {
        private readonly byte[] _buffer = new byte[16384];
        private int _start;
        private int _end;

        public Stream Stream { get; private set; } = stream;

        public void Secure(Stream secured)
        {
            if (_start != _end) throw new InvalidOperationException("Bytes arrived before TLS began.");
            Stream = secured;
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellation)
        {
            var line = new List<byte>();
            while (true)
            {
                if (_start == _end && !await FillAsync(cancellation)) return line.Count == 0 ? null : Encoding.UTF8.GetString([.. line]);
                var b = _buffer[_start++];
                if (b == '\n')
                {
                    if (line.Count > 0 && line[^1] == '\r') line.RemoveAt(line.Count - 1);
                    return Encoding.UTF8.GetString([.. line]);
                }
                line.Add(b);
            }
        }

        public async Task<byte[]> ReadBytesAsync(int count, CancellationToken cancellation)
        {
            var result = new byte[count];
            var have = 0;
            while (have < count)
            {
                if (_start == _end && !await FillAsync(cancellation)) throw new EndOfStreamException();
                var take = Math.Min(count - have, _end - _start);
                Array.Copy(_buffer, _start, result, have, take);
                _start += take;
                have += take;
            }
            return result;
        }

        public async Task WriteAsync(string text, CancellationToken cancellation) =>
            await WriteAsync(Encoding.UTF8.GetBytes(text), cancellation);

        public async Task WriteAsync(byte[] bytes, CancellationToken cancellation)
        {
            await Stream.WriteAsync(bytes, cancellation);
            await Stream.FlushAsync(cancellation);
        }

        private async Task<bool> FillAsync(CancellationToken cancellation)
        {
            _start = 0;
            _end = await Stream.ReadAsync(_buffer, cancellation);
            return _end > 0;
        }
    }

    private sealed class ImapSession(TestMailServer server, TcpClient client)
    {
        private readonly int _number = Interlocked.Increment(ref server._sessionCount);
        private readonly Wire _wire = new(client.GetStream());
        private TaskCompletionSource _changes = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _secure;
        private bool _signedIn;
        private TestFolder? _selected;
        private List<uint> _view = [];
        private ulong _viewModSeq;

        public void Changed() => Interlocked.Exchange(ref _changes, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        public async Task RunAsync(CancellationToken stop)
        {
            lock (server._lock) server._sessions.Add(this);
            try
            {
                await _wire.WriteAsync($"* OK [CAPABILITY {Capabilities()}] The test server is ready\r\n", stop);
                while (!stop.IsCancellationRequested)
                {
                    var line = await ReadCommandAsync(stop);
                    if (line is null) return;
                    var tokens = Tokens.Parse(line);
                    if (tokens.Count < 2 || tokens[0] is not string tag || tokens[1] is not string name)
                    {
                        await _wire.WriteAsync("* BAD That isn't a command\r\n", stop);
                        continue;
                    }
                    var command = name.ToUpperInvariant();
                    var arguments = tokens.Skip(2).ToList();
                    var uid = false;
                    if (command == "UID" && arguments.Count > 0 && arguments[0] is string sub)
                    {
                        uid = true;
                        command = sub.ToUpperInvariant();
                        arguments.RemoveAt(0);
                    }
                    var logged = command == "LOGIN" ? "LOGIN" : line[(tag.Length + 1)..];
                    server.Commands.Enqueue(logged);
                    server.SessionCommands.Enqueue((_number, logged));
                    if (server.HoldCommands is { } hold) await hold.WaitAsync(stop);
                    if (!await HandleAsync(tag, command, uid, arguments, stop)) return;
                }
            }
            finally
            {
                lock (server._lock) server._sessions.Remove(this);
            }
        }

        private async Task<bool> HandleAsync(string tag, string command, bool uid, List<object> arguments, CancellationToken stop)
        {
            if (server.TakeDrop())
            {
                client.Close();
                return false;
            }
            switch (command)
            {
                case "CAPABILITY":
                    await _wire.WriteAsync($"* CAPABILITY {Capabilities()}\r\n{tag} OK CAPABILITY completed\r\n", stop);
                    return true;
                case "NOOP" or "CHECK":
                    await FinishAsync(tag, $"{command} completed", stop);
                    return true;
                case "LOGOUT":
                    await _wire.WriteAsync($"* BYE Goodbye\r\n{tag} OK LOGOUT completed\r\n", stop);
                    return false;
                case "STARTTLS":
                    await _wire.WriteAsync($"{tag} OK Begin TLS negotiation now\r\n", stop);
                    var tls = new SslStream(_wire.Stream);
                    await tls.AuthenticateAsServerAsync(server.Certificate);
                    _wire.Secure(tls);
                    _secure = true;
                    return true;
                case "LOGIN":
                    await LoginAsync(tag, arguments, stop);
                    return true;
                case "ENABLE":
                    await _wire.WriteAsync($"* ENABLED\r\n{tag} OK ENABLE completed\r\n", stop);
                    return true;
                case "NAMESPACE":
                    await _wire.WriteAsync((server.NoPersonalNamespace ? "* NAMESPACE NIL NIL NIL\r\n" : "* NAMESPACE ((\"\" \"/\")) NIL NIL\r\n") +
                                           $"{tag} OK NAMESPACE completed\r\n", stop);
                    return true;
            }

            if (!_signedIn)
            {
                await _wire.WriteAsync($"{tag} NO Sign in first\r\n", stop);
                return true;
            }

            switch (command)
            {
                case "LIST" or "LSUB":
                    await ListAsync(tag, command, arguments, stop);
                    return true;
                case "STATUS":
                    await StatusAsync(tag, arguments, stop);
                    return true;
                case "SELECT" or "EXAMINE":
                    await SelectAsync(tag, command, arguments, stop);
                    return true;
                case "APPEND":
                    await AppendAsync(tag, arguments, stop);
                    return true;
                case "CLOSE" or "UNSELECT":
                    _selected = null;
                    await _wire.WriteAsync($"{tag} OK {command} completed\r\n", stop);
                    return true;
            }

            if (_selected is null)
            {
                await _wire.WriteAsync($"{tag} BAD No folder is selected\r\n", stop);
                return true;
            }

            switch (command)
            {
                case "SEARCH":
                    await SearchAsync(tag, uid, arguments, stop);
                    return true;
                case "FETCH":
                    await FetchAsync(tag, uid, arguments, stop);
                    return true;
                case "IDLE" when server.Idle:
                    await IdleAsync(tag, stop);
                    return true;
                case "STORE" or "MOVE" or "COPY" or "EXPUNGE" when server.RefuseChanges || server.TakeRefusal():
                    await _wire.WriteAsync($"{tag} NO This server doesn't let messages be changed\r\n", stop);
                    return true;
                case "STORE":
                    await StoreAsync(tag, uid, arguments, stop);
                    return true;
                case "MOVE" or "COPY":
                    await MoveAsync(tag, uid, command == "MOVE", arguments, stop);
                    return true;
                case "EXPUNGE":
                    await ExpungeAsync(tag, uid, arguments, stop);
                    return true;
                default:
                    await _wire.WriteAsync($"{tag} BAD The test server doesn't know {command}\r\n", stop);
                    return true;
            }
        }

        private string Capabilities()
        {
            if (!_secure) return "IMAP4rev1 STARTTLS LOGINDISABLED";
            var names = new List<string> { "IMAP4rev1", "UIDPLUS", "MOVE" };
            if (server.Idle) names.Add("IDLE");
            if (server.CondStore) names.Add("CONDSTORE");
            if (server.AdvertiseSpecialUse) names.Add("SPECIAL-USE");
            if (server.Gmail) names.Add("X-GM-EXT-1");
            if (server.NoPersonalNamespace) names.Add("NAMESPACE");
            return string.Join(' ', names);
        }

        private async Task<string?> ReadCommandAsync(CancellationToken stop)
        {
            var text = new StringBuilder();
            while (true)
            {
                var line = await _wire.ReadLineAsync(stop);
                if (line is null) return null;
                var literal = Regex.Match(line, @"\{(\d+)(\+?)\}$");
                if (!literal.Success) return text.Append(line).ToString();
                text.Append(line, 0, literal.Index);
                if (literal.Groups[2].Value != "+") await _wire.WriteAsync("+ Ready for more\r\n", stop);
                var bytes = await _wire.ReadBytesAsync(int.Parse(literal.Groups[1].Value, CultureInfo.InvariantCulture), stop);
                text.Append(Tokens.Quote(Encoding.UTF8.GetString(bytes)));
            }
        }

        private async Task LoginAsync(string tag, List<object> arguments, CancellationToken stop)
        {
            if (!_secure)
            {
                await _wire.WriteAsync($"{tag} NO [PRIVACYREQUIRED] Use STARTTLS first\r\n", stop);
                return;
            }
            if (server.ImapRefusal is { } refusal)
            {
                await _wire.WriteAsync($"{tag} NO {refusal}\r\n", stop);
                return;
            }
            if (arguments is [string user, string password, ..]
                && user.Equals(server.Address, StringComparison.OrdinalIgnoreCase) && password == server.Password)
            {
                _signedIn = true;
                lock (server._lock) server.ImapSignIns++;
                await _wire.WriteAsync($"{tag} OK [CAPABILITY {Capabilities()}] Signed in\r\n", stop);
                return;
            }
            await _wire.WriteAsync($"{tag} NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)\r\n", stop);
        }

        private async Task ListAsync(string tag, string command, List<object> arguments, CancellationToken stop)
        {
            var specialOnly = false;
            if (arguments.Count > 0 && arguments[0] is List<object> selection)
            {
                specialOnly = selection.OfType<string>().Any(option => option.Equals("SPECIAL-USE", StringComparison.OrdinalIgnoreCase));
                arguments.RemoveAt(0);
            }
            var patterns = arguments.Count > 1
                ? arguments[1] is List<object> several ? several.OfType<string>().ToList() : [arguments[1] as string ?? ""]
                : [""];
            var reply = new StringBuilder();
            if (patterns is [""])
            {
                reply.Append($"* {command} (\\Noselect) \"/\" \"\"\r\n");
            }
            else
            {
                lock (server._lock)
                {
                    foreach (var folder in server._folders)
                    {
                        if (!patterns.Any(pattern => Matches(pattern, folder.Name))) continue;
                        if (specialOnly && folder.Use is null) continue;
                        var marks = folder.Use is null ? "\\HasNoChildren" : $"\\HasNoChildren {folder.Use}";
                        reply.Append($"* {command} ({marks}) \"/\" {Tokens.Quote(folder.Name)}\r\n");
                    }
                }
            }
            await _wire.WriteAsync(reply.Append($"{tag} OK {command} completed\r\n").ToString(), stop);
        }

        private static bool Matches(string pattern, string name)
        {
            if (pattern.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return name.Equals("INBOX", StringComparison.OrdinalIgnoreCase);
            var expression = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace("%", "[^/]*") + "$";
            return Regex.IsMatch(name, expression);
        }

        private async Task StatusAsync(string tag, List<object> arguments, CancellationToken stop)
        {
            string reply;
            lock (server._lock)
            {
                var folder = server.Lookup(arguments.FirstOrDefault() as string ?? "");
                if (folder is null)
                {
                    reply = $"{tag} NO [NONEXISTENT] No such folder\r\n";
                }
                else
                {
                    var unseen = folder.Messages.Count(m => !m.Flags.Contains("\\Seen"));
                    reply = $"* STATUS {Tokens.Quote(folder.Name)} (MESSAGES {folder.Messages.Count} UIDNEXT {folder.UidNext} " +
                            $"UIDVALIDITY {folder.UidValidity} UNSEEN {unseen}" +
                            (server.CondStore ? $" HIGHESTMODSEQ {folder.HighestModSeq}" : "") + $")\r\n{tag} OK STATUS completed\r\n";
                }
            }
            await _wire.WriteAsync(reply, stop);
        }

        private async Task SelectAsync(string tag, string command, List<object> arguments, CancellationToken stop)
        {
            string reply;
            if (arguments.FirstOrDefault() is string name) server.Opening?.Invoke(name);
            lock (server._lock)
            {
                var folder = server.Lookup(arguments.FirstOrDefault() as string ?? "");
                if (folder is null)
                {
                    _selected = null;
                    reply = $"{tag} NO [NONEXISTENT] No such folder\r\n";
                }
                else
                {
                    _selected = folder;
                    _view = folder.Messages.Select(m => m.Uid).ToList();
                    _viewModSeq = folder.HighestModSeq;
                    reply = "* FLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)\r\n" +
                            (command == "EXAMINE"
                                ? "* OK [PERMANENTFLAGS ()] Nothing can be changed here\r\n"
                                : "* OK [PERMANENTFLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)] Flags can be changed\r\n") +
                            $"* {folder.Messages.Count} EXISTS\r\n* 0 RECENT\r\n" +
                            $"* OK [UIDVALIDITY {folder.UidValidity}] UIDs valid\r\n" +
                            $"* OK [UIDNEXT {folder.UidNext}] Predicted next UID\r\n" +
                            (server.CondStore ? $"* OK [HIGHESTMODSEQ {folder.HighestModSeq}] Highest\r\n" : "") +
                            $"{tag} OK [{(command == "EXAMINE" ? "READ-ONLY" : "READ-WRITE")}] {command} completed\r\n";
                }
            }
            await _wire.WriteAsync(reply, stop);
        }

        private async Task SearchAsync(string tag, bool uid, List<object> arguments, CancellationToken stop)
        {
            await FlushAsync(stop);
            List<uint> found;
            string done = $"{tag} OK SEARCH completed\r\n";
            lock (server._lock)
            {
                if (server.ChangeDuringSearch is { } change && _selected is not null && Same(_selected.Name, change.Folder))
                {
                    var message = _selected.Messages.First(candidate => candidate.Uid == change.Uid);
                    message.Flags.Clear();
                    foreach (var flag in change.Flags) message.Flags.Add(flag);
                    message.ModSeq = _selected.HighestModSeq = ++server._modSeq;
                    server.ChangeDuringSearch = null;
                    // Said on the reply, after the search itself, so the change is not part of what was searched.
                    done = $"{tag} OK [HIGHESTMODSEQ {_selected.HighestModSeq}] SEARCH completed\r\n";
                }
                var present = _view.Where(u => _selected!.Messages.Any(m => m.Uid == u)).ToList();
                var key = arguments.Count >= 2 ? arguments[0] as string : null;
                var range = key is not null && key.Equals("UID", StringComparison.OrdinalIgnoreCase)
                    ? Sequence.Parse((string)arguments[1], present.Count == 0 ? 0 : present.Max())
                    : null;
                ulong? gmailId = key is not null && key.Equals("X-GM-MSGID", StringComparison.OrdinalIgnoreCase)
                    ? ulong.Parse((string)arguments[1], CultureInfo.InvariantCulture)
                    : null;
                // HEADER <field> <text>: the field contains the text.
                var header = key is not null && key.Equals("HEADER", StringComparison.OrdinalIgnoreCase) && arguments.Count >= 3
                    ? ((string)arguments[1], (string)arguments[2])
                    : ((string, string)?)null;
                bool HeaderHas(TestMessage message)
                {
                    using var stream = new MemoryStream(message.Raw);
                    var value = MimeMessage.Load(stream).Headers[header!.Value.Item1];
                    return value is not null && value.Contains(header.Value.Item2, StringComparison.OrdinalIgnoreCase);
                }
                found = present.Where(u => range is null || range.Contains(u))
                    .Where(u => gmailId is null || _selected!.Messages.First(m => m.Uid == u).GmailId == gmailId)
                    .Where(u => header is null || HeaderHas(_selected!.Messages.First(m => m.Uid == u))).ToList();
            }
            var numbers = uid ? found.Select(u => u.ToString(CultureInfo.InvariantCulture))
                : found.Select(u => (_view.IndexOf(u) + 1).ToString(CultureInfo.InvariantCulture));
            var list = string.Join(' ', numbers);
            await _wire.WriteAsync($"* SEARCH{(list.Length == 0 ? "" : " " + list)}\r\n{done}", stop);
        }

        private async Task FetchAsync(string tag, bool uid, List<object> arguments, CancellationToken stop)
        {
            await FlushAsync(stop);
            if (arguments.Count < 2 || arguments[0] is not string set)
            {
                await _wire.WriteAsync($"{tag} BAD FETCH needs a set and items\r\n", stop);
                return;
            }
            var items = (arguments[1] is List<object> list ? list.OfType<string>() : [(string)arguments[1]])
                .SelectMany(Expand).Select(item => item.ToUpperInvariant()).ToList();
            if (items.Contains("ENVELOPE") && server.RefuseDetails?.Invoke(_selected!.Name, set) == true)
            {
                await _wire.WriteAsync($"{tag} NO Couldn't read details\r\n", stop);
                return;
            }
            ulong? changedSince = null;
            if (arguments.Count > 2 && arguments[2] is List<object> modifiers && modifiers.Count >= 2
                && modifiers[0] is string modifier && modifier.Equals("CHANGEDSINCE", StringComparison.OrdinalIgnoreCase))
                changedSince = ulong.Parse((string)modifiers[1], CultureInfo.InvariantCulture);
            if (uid && !items.Contains("UID")) items.Insert(0, "UID");
            if (changedSince is not null && !items.Contains("MODSEQ")) items.Add("MODSEQ");
            var wantsBody = items.Any(item => item.StartsWith("BODY[", StringComparison.Ordinal) || item.StartsWith("BODY.PEEK[", StringComparison.Ordinal) || item == "RFC822");
            if (wantsBody && server.StallBodies) await Task.Delay(Timeout.Infinite, stop);

            var reply = new MemoryStream();
            lock (server._lock)
            {
                var folder = _selected!;
                var present = _view.Select((u, index) => (Uid: u, Seq: index + 1, Message: folder.Messages.FirstOrDefault(m => m.Uid == u)))
                    .Where(entry => entry.Message is not null).ToList();
                var largest = uid ? (present.Count == 0 ? 0 : present.Max(entry => entry.Uid)) : (uint)_view.Count;
                var range = Sequence.Parse(set, largest);
                var chosen = present.Where(entry => range.Contains(uid ? entry.Uid : (uint)entry.Seq))
                    .Where(entry => changedSince is null || entry.Message!.ModSeq > changedSince)
                    .Where(entry => !wantsBody || !server.WithheldBodies.ContainsKey(entry.Uid)).ToList();

                if (wantsBody && server.BodyAllowance is { } allowance
                    && server.BodyBytesServed + chosen.Sum(entry => (long)entry.Message!.Raw.Length) > allowance)
                {
                    Write(reply, $"{tag} NO {BandwidthRefusal}\r\n");
                }
                else
                {
                    foreach (var (u, seq, message) in chosen)
                    {
                        Write(reply, $"* {seq} FETCH (");
                        var parts = items.Select(item => Item(item, message!)).OfType<byte[]>().ToList();
                        for (var index = 0; index < parts.Count; index++)
                        {
                            if (index > 0) Write(reply, " ");
                            reply.Write(parts[index]);
                        }
                        Write(reply, ")\r\n");
                        if (wantsBody) server.BodyBytesServed += message!.Raw.Length;
                    }
                    Write(reply, $"{tag} OK FETCH completed\r\n");
                }
            }
            await _wire.WriteAsync(reply.ToArray(), stop);
        }

        private static IEnumerable<string> Expand(string item) => item.ToUpperInvariant() switch
        {
            "ALL" => ["FLAGS", "INTERNALDATE", "RFC822.SIZE", "ENVELOPE"],
            "FAST" => ["FLAGS", "INTERNALDATE", "RFC822.SIZE"],
            "FULL" => ["FLAGS", "INTERNALDATE", "RFC822.SIZE", "ENVELOPE"],
            _ => [item],
        };

        /// <summary>One item of a FETCH answer, or null for one this server doesn't answer.</summary>
        private byte[]? Item(string item, TestMessage message)
        {
            static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
            switch (item)
            {
                case "UID":
                    return Text($"UID {message.Uid}");
                case "FLAGS":
                    return Text($"FLAGS ({string.Join(' ', message.Flags)})");
                case "INTERNALDATE":
                    return Text($"INTERNALDATE \"{message.Received.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture)} " +
                                $"{(message.Received.Offset < TimeSpan.Zero ? "-" : "+")}{message.Received.Offset:hhmm}\"");
                case "RFC822.SIZE" when !server.OmitSizes:
                    return Text($"RFC822.SIZE {message.Raw.Length}");
                case "ENVELOPE":
                    return Text($"ENVELOPE {Envelope.Of(message.Raw)}");
                case "MODSEQ" when server.CondStore:
                    return Text($"MODSEQ ({message.ModSeq})");
                case "X-GM-MSGID" when server.Gmail:
                    return Text($"X-GM-MSGID {message.GmailId ?? 0}");
                case "X-GM-THRID" when server.Gmail:
                    return Text($"X-GM-THRID {message.GmailThread ?? message.GmailId ?? 0}");
                case "X-GM-LABELS" when server.Gmail:
                    return Text($"X-GM-LABELS ({string.Join(' ', message.Labels.Select(label => label.StartsWith('\\') ? label : Tokens.Quote(label)))})");
                case "BODY[]" or "BODY.PEEK[]" or "RFC822":
                    return [.. Text($"{(item == "RFC822" ? "RFC822" : "BODY[]")} {{{message.Raw.Length}}}\r\n"), .. message.Raw];
                default:
                    return null;
            }
        }

        private static void Write(MemoryStream stream, string text) => stream.Write(Encoding.UTF8.GetBytes(text));

        private async Task IdleAsync(string tag, CancellationToken stop)
        {
            await _wire.WriteAsync("+ idling\r\n", stop);
            var done = _wire.ReadLineAsync(stop);
            while (true)
            {
                var changes = _changes.Task;
                await FlushAsync(stop);
                if (await Task.WhenAny(done, changes) == done) break;
            }
            await done;
            await FinishAsync(tag, "IDLE terminated", stop);
        }

        private async Task FinishAsync(string tag, string text, CancellationToken stop)
        {
            await FlushAsync(stop);
            await _wire.WriteAsync($"{tag} OK {text}\r\n", stop);
        }

        /// <summary>APPEND mailbox [(flags)] [date] message, answering with APPENDUID.</summary>
        private async Task AppendAsync(string tag, List<object> arguments, CancellationToken stop)
        {
            string reply;
            lock (server._lock)
            {
                var folder = server.Lookup(arguments.FirstOrDefault() as string ?? "");
                if (folder is null || arguments.Count < 2 || arguments[^1] is not string raw)
                {
                    reply = $"{tag} NO [TRYCREATE] No such folder\r\n";
                }
                else
                {
                    var flags = arguments.OfType<List<object>>().FirstOrDefault()?.OfType<string>() ?? [];
                    var uid = server.Append(folder, Encoding.UTF8.GetBytes(raw), flags, DateTimeOffset.UtcNow, null, null, null);
                    reply = $"{tag} OK [APPENDUID {folder.UidValidity} {uid}] APPEND completed\r\n";
                }
            }
            server.Notify();
            await _wire.WriteAsync(reply, stop);
        }

        /// <summary>The selected folder's messages a sequence set names, by UID or by number. Called holding the lock.</summary>
        private List<TestMessage> Chosen(bool uid, string set)
        {
            var present = _view.Select((u, index) => (Uid: u, Seq: (uint)index + 1, Message: _selected!.Messages.FirstOrDefault(m => m.Uid == u)))
                .Where(entry => entry.Message is not null).ToList();
            var largest = uid ? (present.Count == 0 ? 0 : present.Max(entry => entry.Uid)) : (uint)_view.Count;
            var range = Sequence.Parse(set, largest);
            return present.Where(entry => range.Contains(uid ? entry.Uid : entry.Seq)).Select(entry => entry.Message!).ToList();
        }

        /// <summary>STORE of flags, or of Gmail's labels: added, taken away, or set.</summary>
        private async Task StoreAsync(string tag, bool uid, List<object> arguments, CancellationToken stop)
        {
            await FlushAsync(stop);
            // A CONDSTORE modifier, (UNCHANGEDSINCE n), may come before the item.
            var at = arguments.Count > 1 && arguments[1] is List<object> ? 2 : 1;
            var item = ((string)arguments[at]).ToUpperInvariant().Replace(".SILENT", "", StringComparison.Ordinal);
            var values = arguments.Count > at + 1
                ? arguments[at + 1] is List<object> list ? list.OfType<string>().ToList() : [(string)arguments[at + 1]]
                : [];
            var name = item.TrimStart('+', '-');
            lock (server._lock)
            {
                foreach (var message in Chosen(uid, (string)arguments[0]))
                {
                    if (name == "FLAGS")
                    {
                        if (item[0] == '+') message.Flags.UnionWith(values);
                        else if (item[0] == '-') message.Flags.ExceptWith(values);
                        else
                        {
                            message.Flags.Clear();
                            message.Flags.UnionWith(values);
                        }
                    }
                    else if (name == "X-GM-LABELS")
                    {
                        if (item[0] != '+') message.Labels.RemoveAll(label => item[0] != '-' || values.Contains(label));
                        if (item[0] != '-') message.Labels.AddRange(values.Where(label => !message.Labels.Contains(label)));
                    }
                    message.ModSeq = _selected!.HighestModSeq = ++server._modSeq;
                }
            }
            server.Notify();
            server.NoteChange();
            await FinishAsync(tag, "STORE completed", stop);
        }

        /// <summary>
        /// MOVE or COPY, telling the new UIDs (UIDPLUS's COPYUID). On Gmail, a message moved to the inbox goes back to
        /// All Mail with the \Inbox label, as Gmail's own inbox is a label there.
        /// </summary>
        private async Task MoveAsync(string tag, bool uid, bool move, List<object> arguments, CancellationToken stop)
        {
            await FlushAsync(stop);
            string said;
            lock (server._lock)
            {
                var destination = server.Lookup(arguments.Count > 1 ? arguments[1] as string ?? "" : "");
                if (destination is null)
                {
                    said = $"{tag} NO [TRYCREATE] No such folder\r\n";
                }
                else
                {
                    var into = destination;
                    var inbox = server.Gmail && Same(destination.Name, "INBOX")
                        && server._folders.FirstOrDefault(folder => folder.Use == "\\All") is { } all;
                    if (inbox) into = server._folders.First(folder => folder.Use == "\\All");
                    var from = new List<uint>();
                    var to = new List<uint>();
                    foreach (var message in Chosen(uid, (string)arguments[0]))
                    {
                        var labels = message.Labels.ToList();
                        if (inbox && !labels.Contains("\\Inbox")) labels.Add("\\Inbox");
                        to.Add(server.Append(into, message.Raw, message.Flags, message.Received, message.GmailId, message.GmailThread, labels));
                        from.Add(message.Uid);
                        if (move) server.Remove(_selected!, message.Uid);
                    }
                    said = from.Count == 0 || server.OmitCopyUid ? ""
                        : $"* OK [COPYUID {into.UidValidity} {string.Join(',', from)} {string.Join(',', to)}] Done\r\n";
                }
            }
            server.Notify();
            if (said.StartsWith(tag + " ", StringComparison.Ordinal))
            {
                await _wire.WriteAsync(said, stop);
                return;
            }
            if (said.Length > 0) await _wire.WriteAsync(said, stop);
            server.NoteChange();
            await FinishAsync(tag, $"{(move ? "MOVE" : "COPY")} completed", stop);
        }

        /// <summary>EXPUNGE, or UID EXPUNGE of a set: what's marked \Deleted goes.</summary>
        private async Task ExpungeAsync(string tag, bool uid, List<object> arguments, CancellationToken stop)
        {
            await FlushAsync(stop);
            lock (server._lock)
            {
                var chosen = uid ? Chosen(true, (string)arguments[0]) : [.. _selected!.Messages];
                foreach (var message in chosen.Where(message => message.Flags.Contains("\\Deleted")))
                    server.Remove(_selected!, message.Uid);
            }
            server.Notify();
            server.NoteChange();
            await FinishAsync(tag, "EXPUNGE completed", stop);
        }

        /// <summary>Tells this client what changed in its folder since it last heard: expunges, flags, then arrivals.</summary>
        private async Task FlushAsync(CancellationToken stop)
        {
            if (_selected is null) return;
            var lines = new StringBuilder();
            lock (server._lock)
            {
                var folder = _selected;
                var uids = folder.Messages.Select(m => m.Uid).ToHashSet();
                for (var index = 0; index < _view.Count;)
                {
                    if (uids.Contains(_view[index])) { index++; continue; }
                    lines.Append($"* {index + 1} EXPUNGE\r\n");
                    _view.RemoveAt(index);
                }
                for (var index = 0; index < _view.Count; index++)
                {
                    var message = folder.Messages.First(m => m.Uid == _view[index]);
                    if (message.ModSeq <= _viewModSeq) continue;
                    lines.Append($"* {index + 1} FETCH (UID {message.Uid} FLAGS ({string.Join(' ', message.Flags)})" +
                                 (server.CondStore ? $" MODSEQ ({message.ModSeq})" : "") + ")\r\n");
                }
                var known = _view.ToHashSet();
                var arrived = folder.Messages.Where(m => !known.Contains(m.Uid)).Select(m => m.Uid).ToList();
                if (arrived.Count > 0)
                {
                    _view.AddRange(arrived);
                    lines.Append($"* {_view.Count} EXISTS\r\n");
                }
                _viewModSeq = folder.HighestModSeq;
            }
            if (lines.Length > 0) await _wire.WriteAsync(lines.ToString(), stop);
        }
    }

    private sealed class SmtpSession(TestMailServer server, TcpClient client)
    {
        private readonly Wire _wire = new(client.GetStream());
        private readonly List<string> _to = [];
        private string _from = "";
        private bool _secure;
        private bool _signedIn;

        private static string Address(string line) =>
            line.IndexOf('<') is var open and >= 0 && line.IndexOf('>', open) is var close and > 0 ? line[(open + 1)..close] : "";

        public async Task RunAsync(CancellationToken stop)
        {
            await _wire.WriteAsync("220 test.example ESMTP ready\r\n", stop);
            while (!stop.IsCancellationRequested)
            {
                var line = await _wire.ReadLineAsync(stop);
                if (line is null) return;
                var verb = line.Split(' ', 2)[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await _wire.WriteAsync(_secure
                            ? "250-test.example\r\n250-AUTH PLAIN\r\n250-8BITMIME\r\n250 SIZE 35882577\r\n"
                            : "250-test.example\r\n250-STARTTLS\r\n250 8BITMIME\r\n", stop);
                        break;
                    case "HELO" or "NOOP" or "RSET":
                        await _wire.WriteAsync("250 OK\r\n", stop);
                        break;
                    case "STARTTLS":
                        await _wire.WriteAsync("220 Go ahead\r\n", stop);
                        var tls = new SslStream(_wire.Stream);
                        await tls.AuthenticateAsServerAsync(server.Certificate);
                        _wire.Secure(tls);
                        _secure = true;
                        break;
                    case "AUTH":
                        await AuthenticateAsync(line, stop);
                        break;
                    case "MAIL" or "RCPT" when !_signedIn:
                        await _wire.WriteAsync("530 5.7.0 Sign in first\r\n", stop);
                        break;
                    case "MAIL":
                        _to.Clear();
                        _from = Address(line);
                        await _wire.WriteAsync("250 OK\r\n", stop);
                        break;
                    case "RCPT" when server.RefuseRecipient is { } refused && Address(line).Equals(refused, StringComparison.OrdinalIgnoreCase):
                        await _wire.WriteAsync("550 5.1.1 Nobody by that name here\r\n", stop);
                        break;
                    case "RCPT" when server.DeferRecipient is { } deferred && Address(line).Equals(deferred, StringComparison.OrdinalIgnoreCase):
                        await _wire.WriteAsync("450 4.7.1 Please try again later\r\n", stop);
                        break;
                    case "RCPT":
                        _to.Add(Address(line));
                        await _wire.WriteAsync("250 OK\r\n", stop);
                        break;
                    case "DATA":
                        await _wire.WriteAsync("354 Go ahead\r\n", stop);
                        var message = new MemoryStream();
                        while (await _wire.ReadLineAsync(stop) is { } data && data != ".")
                            message.Write(Encoding.UTF8.GetBytes((data.StartsWith("..", StringComparison.Ordinal) ? data[1..] : data) + "\r\n"));
                        if (server.TakeHold() is { } held)
                        {
                            held.Started.TrySetResult();
                            await held.Released.Task.WaitAsync(stop);
                        }
                        if (server.Allowed(message.ToArray()) is not { } sending)
                        {
                            await _wire.WriteAsync("550 5.7.1 Not authorised to send from this header address\r\n", stop);
                            break;
                        }
                        var text = Encoding.UTF8.GetString(sending);
                        if (server.RefuseMessagesWith is { } refusing && text.Contains(refusing, StringComparison.Ordinal))
                        {
                            await _wire.WriteAsync("554 5.7.1 Message rejected as spam\r\n", stop);
                            break;
                        }
                        if (server.DeferMessagesWith is { } deferring && text.Contains(deferring, StringComparison.Ordinal))
                        {
                            await _wire.WriteAsync("451 4.7.1 Try again later\r\n", stop);
                            break;
                        }
                        server.Sent.Enqueue(sending);
                        server.SentTo.Enqueue([.. _to]);
                        server.SentFrom.Enqueue(_from);
                        var toSelf = server.DeliversToSelf && _to.Contains(server.Address, StringComparer.OrdinalIgnoreCase);
                        if (server.FilesSent || toSelf) server.FileSent(sending, server.FilesSent, toSelf);
                        await _wire.WriteAsync("250 2.0.0 Accepted\r\n", stop);
                        break;
                    case "QUIT":
                        await _wire.WriteAsync("221 Bye\r\n", stop);
                        return;
                    default:
                        await _wire.WriteAsync("502 5.5.2 Not here\r\n", stop);
                        break;
                }
            }
        }

        private async Task AuthenticateAsync(string line, CancellationToken stop)
        {
            var parts = line.Split(' ');
            if (!_secure || parts.Length < 2 || !parts[1].Equals("PLAIN", StringComparison.OrdinalIgnoreCase))
            {
                await _wire.WriteAsync("504 5.5.4 Only PLAIN, and only after STARTTLS\r\n", stop);
                return;
            }
            var response = parts.Length > 2 ? parts[2] : null;
            if (response is null)
            {
                await _wire.WriteAsync("334 \r\n", stop);
                response = await _wire.ReadLineAsync(stop) ?? "";
            }
            if (server.SmtpRefusal is { } refusal)
            {
                await _wire.WriteAsync($"535 5.7.8 {refusal}\r\n", stop);
                return;
            }
            var fields = Encoding.UTF8.GetString(Convert.FromBase64String(response)).Split('\0');
            if (fields.Length == 3 && fields[1].Equals(server.Address, StringComparison.OrdinalIgnoreCase) && fields[2] == server.Password)
            {
                _signedIn = true;
                server.SmtpSignIns++;
                await _wire.WriteAsync("235 2.7.0 Accepted\r\n", stop);
                return;
            }
            await _wire.WriteAsync("535 5.7.8 Username and Password not accepted.\r\n", stop);
        }
    }

    /// <summary>A set such as 1,4:7,9:* resolved against the largest number in use.</summary>
    private sealed class Sequence(List<(uint Low, uint High)> ranges)
    {
        public bool Contains(uint number) => ranges.Any(range => number >= range.Low && number <= range.High);

        public static Sequence Parse(string set, uint largest)
        {
            uint Number(string text) => text == "*" ? largest : uint.Parse(text, CultureInfo.InvariantCulture);
            var ranges = new List<(uint, uint)>();
            foreach (var part in set.Split(','))
            {
                var ends = part.Split(':');
                var a = Number(ends[0]);
                var b = ends.Length > 1 ? Number(ends[1]) : a;
                ranges.Add((Math.Min(a, b), Math.Max(a, b)));
            }
            return new Sequence(ranges);
        }
    }

    /// <summary>The parts of an IMAP command: atoms and strings as strings, parenthesised lists as lists.</summary>
    private static class Tokens
    {
        public static List<object> Parse(string text)
        {
            var index = 0;
            return ParseList(text, ref index, nested: false);
        }

        public static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static List<object> ParseList(string text, ref int index, bool nested)
        {
            var result = new List<object>();
            while (index < text.Length)
            {
                var c = text[index];
                if (c == ' ') { index++; continue; }
                if (c == ')' && nested) { index++; return result; }
                if (c == '(')
                {
                    index++;
                    result.Add(ParseList(text, ref index, nested: true));
                    continue;
                }
                if (c == '"')
                {
                    var value = new StringBuilder();
                    index++;
                    while (index < text.Length && text[index] != '"')
                    {
                        if (text[index] == '\\' && index + 1 < text.Length) index++;
                        value.Append(text[index++]);
                    }
                    index++;
                    result.Add(value.ToString());
                    continue;
                }
                // An atom always takes the character it starts at. A ')' with no list open is just a character: ending
                // the atom there would end it empty and come back to the same place forever, which a TLS hello sent
                // before the greeting does when it happens to have one (MailBridge.LookAsync tries TLS at once).
                var start = index;
                var depth = 0;
                while (index < text.Length)
                {
                    var d = text[index];
                    if (d == '[') depth++;
                    else if (d == ']') depth--;
                    else if (depth == 0 && (d == ' ' || d == '(' || (d == ')' && nested))) break;
                    index++;
                }
                result.Add(text[start..index]);
            }
            return result;
        }
    }

    /// <summary>The ENVELOPE of a message, made from its own headers.</summary>
    private static class Envelope
    {
        public static string Of(byte[] raw)
        {
            using var stream = new MemoryStream(raw);
            var message = MimeMessage.Load(stream);
            var from = Addresses(message.From);
            var sender = message.Sender is null ? from : Addresses([message.Sender]);
            var replyTo = message.ReplyTo.Count == 0 ? from : Addresses(message.ReplyTo);
            return "(" + string.Join(' ',
                String(message.Headers[HeaderId.Date]), String(message.Subject), from, sender, replyTo,
                Addresses(message.To), Addresses(message.Cc), Addresses(message.Bcc),
                String(message.InReplyTo is null ? null : $"<{message.InReplyTo}>"),
                String(message.MessageId is null ? null : $"<{message.MessageId}>")) + ")";
        }

        private static string Addresses(IEnumerable<InternetAddress> list)
        {
            var mailboxes = list.OfType<MailboxAddress>().ToList();
            return mailboxes.Count == 0
                ? "NIL"
                : "(" + string.Concat(mailboxes.Select(a => $"({String(a.Name)} NIL {String(a.LocalPart)} {String(a.Domain)})")) + ")";
        }

        private static string String(string? value) =>
            string.IsNullOrEmpty(value) ? "NIL"
            : value.Any(c => c > 126 || c == '\r' || c == '\n') ? $"{{{Encoding.UTF8.GetByteCount(value)}}}\r\n{value}"
            : Tokens.Quote(value);
    }
}
