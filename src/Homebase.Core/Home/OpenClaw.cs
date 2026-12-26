using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Home;

public sealed class OpenClawOptions
{
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>The computer somebody's OpenClaw is on.</summary>
/// <param name="Here">Whether it's in touch now.</param>
/// <param name="SeenAt">When it was last in touch.</param>
public sealed record OpenClawLink(string Name, bool Here, DateTimeOffset SeenAt);

/// <summary>Something said, by them or by it, or a command it's asked to run.</summary>
/// <param name="Kind">mine, reply or ask.</param>
/// <param name="State">
/// For one of theirs: waiting, working, stopping, done, stopped, failed, interrupted or unsent. For a reply: writing, done
/// or cut. For a command: waiting, allowing, denying, allowed, denied, expired or unconfirmed.
/// </param>
/// <param name="Doing">What it's doing, before it has said anything.</param>
public sealed record OpenClawMessage(long Number, string Id, string Kind, string Text, DateTimeOffset At, string State, string? Folder, string? Doing = null);

/// <param name="Cursor">To ask with the next time, for what's changed since.</param>
/// <param name="Reset">Whether this is the end of the conversation from the start, rather than what's changed.</param>
/// <param name="Pending">Messages and approvals outside the latest history page that someone can still act on.</param>
public sealed record OpenClawChanges(string Cursor, bool Reset, OpenClawLink? Link, IReadOnlyList<OpenClawMessage> Messages,
    IReadOnlyList<OpenClawMessage>? Pending = null);

/// <summary>Everything OpenClaw has to do: what to answer, what to stop, and what it may and may not run.</summary>
public sealed record OpenClawNext(string Seen, IReadOnlyList<string> Messages, IReadOnlyList<string> Stops, IReadOnlyList<OpenClawDecision> Decisions);
public sealed record OpenClawDecision(string Id, bool Allow);

/// <summary>An OpenClaw asking for something, and whose it is.</summary>
public sealed record OpenClawCaller(string UserId, string PersonName, string KeyHash);

/// <summary>
/// Talking to one's own OpenClaw from Home (docs/openclaw.md). It runs on another computer, and always does the asking: it
/// keeps a request waiting here, which is answered when there's something for it. It connects once with a code, for a key
/// that's good for this one conversation and opens nothing else on the host. Everything here belongs to one person, whose id
/// every query has in it.
/// </summary>
/// <remarks>
/// OpenClaw can run commands, so a message is handed to it once and never again (<see cref="Take"/>): one that was cut short
/// says so, and is theirs to send again. What it's still writing is kept in memory, where it changes a few times a second,
/// and in the database once it's whole.
/// </remarks>
public sealed partial class OpenClaw(ControlDatabase database, OpenClawOptions options)
{
    public static readonly TimeSpan CodeLasts = TimeSpan.FromMinutes(10);
    /// <summary>How long a message waits for OpenClaw to be back. One it got much later could be about something long past.</summary>
    public static readonly TimeSpan WaitsFor = TimeSpan.FromHours(1);
    /// <summary>How long after it was last in touch it's still counted as here, which covers it starting again.</summary>
    private static readonly TimeSpan Lately = TimeSpan.FromSeconds(20);

    public const int LongestMessage = 20_000;
    public const int LongestReply = 100_000;
    public const int PageSize = 40;
    /// <summary>The most kept of one conversation, the newest.</summary>
    public const int MostKept = 2000;
    /// <summary>The most messages that can be waiting to be answered.</summary>
    public const int MostWaiting = 20;
    public const int RequestsAMinute = 600;
    /// <summary>The most wrong codes from one address in a minute.</summary>
    private const int TriesAMinute = 10;
    private const int MostChanges = 200;

    /// <summary>Without those that look like another: 32, so that eight are far too many to guess in ten minutes.</summary>
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>Tells what's counted since the host started from what was counted before it.</summary>
    private readonly string _start = Ids.New()[..8];
    private readonly ConcurrentDictionary<string, Live> _live = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Until)> _counted = new(StringComparer.Ordinal);

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{43}\z")]
    private static partial Regex Key();

    [GeneratedRegex(@"\A[A-Za-z0-9:_-]{1,100}\z")]
    private static partial Regex AskId();

    /// <summary>What's only true while the host runs: who's waiting to hear, and what's still being written.</summary>
    private sealed class Live
    {
        public readonly Lock Lock = new();
        public long Version = 1, ForIt = 1, Forgotten;
        public readonly Dictionary<string, long> Changed = new(StringComparer.Ordinal);
        public readonly Dictionary<string, (string Text, string? Doing)> Writing = new(StringComparer.Ordinal);
        public TaskCompletionSource PersonNext = New(), ItsNext = New();
        public int Waiting;
        public DateTimeOffset? Seen, Kept;

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Tells their browsers that something's different: these messages, or only whether it's here.</summary>
        public void TellPerson(params IEnumerable<string> ids)
        {
            TaskCompletionSource done;
            lock (Lock)
            {
                Version++;
                foreach (var id in ids) Changed[id] = Version;
                // Whoever last asked before this is given the end of the conversation afresh.
                if (Changed.Count > MostChanges) { Changed.Clear(); Forgotten = Version; }
                (done, PersonNext) = (PersonNext, New());
            }
            done.TrySetResult();
        }

        public void TellIt()
        {
            TaskCompletionSource done;
            lock (Lock)
            {
                ForIt++;
                (done, ItsNext) = (ItsNext, New());
            }
            done.TrySetResult();
        }
    }

    private Live For(string userId) => _live.GetOrAdd(userId, _ => new Live());

    /// <summary>Finishes the next time there's something new for them. Asked for before looking, so nothing in between is missed.</summary>
    public Task NextForPerson(string userId)
    {
        var live = For(userId);
        lock (live.Lock) return live.PersonNext.Task;
    }

    /// <summary>The same, for their OpenClaw.</summary>
    public Task NextForIt(string userId)
    {
        var live = For(userId);
        lock (live.Lock) return live.ItsNext.Task;
    }

    // ───────────────────────────── For the person ─────────────────────────────

    public OpenClawLink? Link(string userId)
    {
        using var connection = database.Open();
        return Link(connection, userId);
    }

    private OpenClawLink? Link(SqliteConnection connection, string userId)
    {
        var live = For(userId);
        return Sql.Rows(connection, null, "SELECT name, seen_at FROM openclaw_links WHERE user_id = $user", row =>
        {
            lock (live.Lock)
            {
                var seen = live.Seen is { } lately && lately > row.Time(1) ? lately : row.Time(1)!.Value;
                return new OpenClawLink(row.GetString(0), live.Waiting > 0 || Now - seen < Lately, seen);
            }
        }, ("$user", userId)).SingleOrDefault();
    }

    /// <summary>What's different since a cursor, or the end of the conversation without one that's still good.</summary>
    public OpenClawChanges Changes(string userId, string? cursor)
    {
        using var connection = database.Open();
        Tidy(connection, userId);
        var live = For(userId);
        // Whether it's here is part of the cursor: it goes away without telling anybody.
        var link = Link(connection, userId);
        var here = link is { Here: true } ? "1" : "0";
        long version;
        List<string>? changed = null;
        lock (live.Lock)
        {
            version = live.Version;
            if (cursor?.Split('.') is [var start, var number, _] && start == _start && long.TryParse(number, out var since)
                && since <= version && since >= live.Forgotten)
                changed = live.Changed.Where(pair => pair.Value > since).Select(pair => pair.Key).ToList();
        }
        var messages = changed is null
            ? Read(connection, userId, "ORDER BY number DESC LIMIT $most", ("$most", PageSize))
            : changed.SelectMany(id => Read(connection, userId, "AND id = $id", ("$id", id))).ToList();
        var pending = changed is null && messages.Count == PageSize
            ? Read(connection, userId, """
                AND number < $before AND (
                    kind = 'mine' AND state IN ('waiting', 'working', 'stopping')
                    OR kind = 'ask' AND state = 'waiting'
                ) ORDER BY number
                """, ("$before", messages[^1].Number))
            : null;
        return new OpenClawChanges($"{_start}.{version}.{here}", changed is null, link,
            [.. messages.OrderBy(message => message.Number)], pending);
    }

    public IReadOnlyList<OpenClawMessage> Before(string userId, long number)
    {
        using var connection = database.Open();
        return [.. Read(connection, userId, "AND number < $number ORDER BY number DESC LIMIT $most", ("$number", number), ("$most", PageSize))
            .OrderBy(message => message.Number)];
    }

    /// <param name="id">Made by the browser, and the same when it sends one again, so it's only said once.</param>
    public OpenClawMessage Send(string userId, string? id, string? text)
    {
        text = text?.Trim();
        if (!Ids.IsId(id)) throw new LibraryException("Reload the page and try again.", "invalid");
        if (string.IsNullOrEmpty(text)) throw new LibraryException("Write something to send.", "invalid");
        if (text.Length > LongestMessage) throw new LibraryException($"A message can be up to {LongestMessage:N0} characters.", "invalid");
        using var connection = database.Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_links WHERE user_id = $user", ("$user", userId)) == 0)
                throw new LibraryException("Connect OpenClaw first.", "conflict");
            if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_messages WHERE user_id = $user AND id = $id", ("$user", userId), ("$id", id)) == 0)
            {
                if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_messages WHERE user_id = $user AND kind = 'mine' AND state = 'waiting'",
                        ("$user", userId)) >= MostWaiting)
                    throw new LibraryException("Wait for OpenClaw to answer what you’ve sent.", "conflict");
                Add(connection, transaction, userId, id!, "mine", text, "waiting");
            }
            transaction.Commit();
        }
        var live = For(userId);
        live.TellPerson(id!);
        live.TellIt();
        return Read(connection, userId, "AND id = $id", ("$id", id)).Single();
    }

    /// <summary>Stops the answer to a message, or takes back one that's still waiting.</summary>
    public void Stop(string userId, string? id)
    {
        using var connection = database.Open();
        if (Sql.Run(connection, null, """
            UPDATE openclaw_messages SET state = CASE state WHEN 'waiting' THEN 'stopped' ELSE 'stopping' END
            WHERE user_id = $user AND id = $id AND kind = 'mine' AND state IN ('waiting', 'working')
            """, ("$user", userId), ("$id", id)) == 0) return;
        For(userId).TellPerson(id!);
        For(userId).TellIt();
    }

    /// <summary>Lets it run what it asked to, this once, or not. Answered once: a second answer changes nothing.</summary>
    public void Decide(string userId, string? id, bool allow)
    {
        using var connection = database.Open();
        Tidy(connection, userId);
        if (Sql.Run(connection, null, "UPDATE openclaw_messages SET state = $state WHERE user_id = $user AND id = $id AND kind = 'ask' AND state = 'waiting'",
                ("$user", userId), ("$id", id), ("$state", allow ? "allowing" : "denying")) == 0)
            throw new LibraryException("OpenClaw isn’t waiting for that any more.", "conflict");
        For(userId).TellPerson(id!);
        For(userId).TellIt();
    }

    /// <summary>A new code to connect one with, which takes the place of the last.</summary>
    public (string Code, DateTimeOffset Expires) NewCode(string userId)
    {
        var code = RandomNumberGenerator.GetString(Alphabet, 8);
        var expires = Now + CodeLasts;
        using var connection = database.Open();
        Sql.Run(connection, null, """
            INSERT INTO openclaw_codes(user_id, code_hash, expires_at) VALUES ($user, $hash, $expires)
            ON CONFLICT(user_id) DO UPDATE SET code_hash = excluded.code_hash, expires_at = excluded.expires_at
            """, ("$user", userId), ("$hash", Fingerprint(code)), ("$expires", Sql.Time(expires)));
        return ($"{code[..4]}-{code[4..]}", expires);
    }

    /// <summary>Its key stops working at once. What was said stays.</summary>
    public void Disconnect(string userId)
    {
        List<string> cut;
        using (var connection = database.Open())
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            Sql.Run(connection, transaction, "DELETE FROM openclaw_codes WHERE user_id = $user", ("$user", userId));
            Sql.Run(connection, transaction, "DELETE FROM openclaw_links WHERE user_id = $user", ("$user", userId));
            cut = CutShort(connection, transaction, userId, waitingToo: true);
            transaction.Commit();
        }
        For(userId).TellPerson(cut);
        For(userId).TellIt();
    }

    // ───────────────────────────── For OpenClaw ─────────────────────────────

    /// <summary>
    /// Trades a code for a connection, with a key OpenClaw made. The same two again are taken again, for an answer that was
    /// lost on its way.
    /// </summary>
    /// <param name="address">Where it's asking from, for how many wrong codes it has tried.</param>
    public void Connect(string? code, string? key, string? name, string? version, string address)
    {
        if (key is null || !Key().IsMatch(key)) throw new LibraryException("That isn’t a key.", "invalid");
        if (Over("code:" + address, TriesAMinute, count: false)) throw new LibraryException("Too many codes. Wait a minute and try again.", "too_many_attempts");
        var codeHash = Fingerprint(new string((code ?? "").Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray()));
        var keyHash = Fingerprint(key);
        string? userId;
        List<string> cut;
        using (var connection = database.Open())
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_links WHERE key_hash = $key AND code_hash = $code",
                    ("$key", keyHash), ("$code", codeHash)) > 0) return;
            userId = Sql.Rows(connection, transaction, """
                SELECT c.user_id FROM openclaw_codes c JOIN users u ON u.id = c.user_id
                WHERE c.code_hash = $code AND c.expires_at > $now AND u.disabled_at IS NULL
                """, row => row.GetString(0), ("$code", codeHash), ("$now", Sql.Time(Now))).SingleOrDefault();
            if (userId is null)
            {
                Over("code:" + address, TriesAMinute, count: true);
                throw new LibraryException("That code has been used or has run out. Get a new one from the OpenClaw card on Home.", "not_found");
            }
            Sql.Run(connection, transaction, "DELETE FROM openclaw_codes WHERE user_id = $user", ("$user", userId));
            Sql.Run(connection, transaction, "DELETE FROM openclaw_links WHERE user_id = $user", ("$user", userId));
            Sql.Run(connection, transaction, """
                INSERT INTO openclaw_links(user_id, key_hash, code_hash, name, version, connected_at, seen_at)
                VALUES ($user, $key, $code, $name, $version, $now, $now)
                """, ("$user", userId), ("$key", keyHash), ("$code", codeHash), ("$name", Named(name)), ("$version", Line(version, 40) ?? ""), ("$now", Sql.Time(Now)));
            cut = CutShort(connection, transaction, userId, waitingToo: true);
            transaction.Commit();
        }
        For(userId).TellPerson(cut);
        // One that was connected before is told that it isn't now.
        For(userId).TellIt();
    }

    /// <summary>Whose OpenClaw a key is, or null for one that's no good, or whose person is turned off.</summary>
    public OpenClawCaller? Resolve(string? key)
    {
        if (key is null || !Key().IsMatch(key)) return null;
        using var connection = database.Open();
        var keyHash = Fingerprint(key);
        var caller = Sql.Rows(connection, null, """
            SELECT u.id, u.display_name FROM openclaw_links l JOIN users u ON u.id = l.user_id WHERE l.key_hash = $key AND u.disabled_at IS NULL
            """, row => new OpenClawCaller(row.GetString(0), row.GetString(1), keyHash), ("$key", keyHash)).SingleOrDefault();
        if (caller is null) return null;
        var live = For(caller.UserId);
        bool keep, back;
        lock (live.Lock)
        {
            back = live.Waiting == 0 && (live.Seen is not { } seen || Now - seen >= Lately);
            live.Seen = Now;
            keep = live.Kept is not { } kept || Now - kept >= TimeSpan.FromMinutes(1);
            if (keep) live.Kept = Now;
        }
        if (keep) Sql.Run(connection, null, "UPDATE openclaw_links SET seen_at = $now WHERE user_id = $user AND key_hash = $key",
            ("$now", Sql.Time(Now)), ("$user", caller.UserId), ("$key", caller.KeyHash));
        if (back) live.TellPerson();
        return caller;
    }

    /// <summary>Counts a request, and says whether there haven't been too many in the last minute.</summary>
    public bool Count(OpenClawCaller caller) => !Over("link:" + caller.UserId, RequestsAMinute, count: true);

    /// <summary>Counts it as here for as long as it has a request waiting, until what's given back is disposed of.</summary>
    public IDisposable Waits(OpenClawCaller caller)
    {
        var live = For(caller.UserId);
        lock (live.Lock) live.Waiting++;
        return new Leaving(() => { lock (live.Lock) { live.Waiting--; live.Seen = Now; } });
    }

    private sealed class Leaving(Action leave) : IDisposable
    {
        private Action? _leave = leave;
        public void Dispose() => Interlocked.Exchange(ref _leave, null)?.Invoke();
    }

    /// <summary>What's outstanding for it, or null while that's what it has already seen.</summary>
    /// <param name="run">Which start of it is asking. What an earlier one was doing has stopped, and is said to have.</param>
    public OpenClawNext? Next(OpenClawCaller caller, string? run, string? seen)
    {
        if (!Ids.IsId(run)) throw new LibraryException("Say which start this is.", "invalid");
        var live = For(caller.UserId);
        string now;
        lock (live.Lock) now = $"{_start}.{live.ForIt}";
        using var connection = database.Open();
        IReadOnlyList<string> cut = [];
        Tidy(connection, caller.UserId);
        using var transaction = connection.BeginTransaction(deferred: false);
        RequireLink(connection, transaction, caller);
        if (Sql.Run(connection, transaction, "UPDATE openclaw_links SET run = $run WHERE user_id = $user AND run IS NOT $run",
                ("$run", run), ("$user", caller.UserId)) > 0)
            cut = CutShort(connection, transaction, caller.UserId, waitingToo: false);
        var rows = seen == now ? null : Sql.Rows(connection, transaction, """
            SELECT id, state FROM openclaw_messages WHERE user_id = $user AND state IN ('waiting', 'stopping', 'allowing', 'denying')
                AND NOT (kind = 'ask' AND state = 'waiting') ORDER BY number
            """, row => (Id: row.GetString(0), State: row.GetString(1)), ("$user", caller.UserId));
        transaction.Commit();
        if (cut.Count > 0) live.TellPerson(cut);
        if (rows is null) return null;
        return new OpenClawNext(now,
            [.. rows.Where(row => row.State == "waiting").Select(row => row.Id)],
            [.. rows.Where(row => row.State == "stopping").Select(row => row.Id)],
            [.. rows.Where(row => row.State is "allowing" or "denying").Select(row => new OpenClawDecision(row.Id, row.State == "allowing"))]);
    }

    /// <summary>
    /// Hands over a message to answer, once. One it has already been given is refused, to every start of it but the one that
    /// has it, which can be asking again because the answer was lost.
    /// </summary>
    public string Take(OpenClawCaller caller, string? run, string? id)
    {
        using var connection = database.Open();
        Tidy(connection, caller.UserId);
        string? text;
        bool taken;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            RequireRun(connection, transaction, caller, run);
            taken = Sql.Run(connection, transaction, "UPDATE openclaw_messages SET state = 'working' WHERE user_id = $user AND id = $id AND kind = 'mine' AND state = 'waiting'",
                ("$user", caller.UserId), ("$id", id)) > 0;
            // Anything that was with an earlier start was cut short when this one first asked, so what's being worked on is with this one.
            text = Sql.Rows(connection, transaction, "SELECT text FROM openclaw_messages WHERE user_id = $user AND id = $id AND kind = 'mine' AND state IN ('working', 'stopping')",
                row => row.GetString(0), ("$user", caller.UserId), ("$id", id)).SingleOrDefault();
            transaction.Commit();
        }
        if (text is null) throw new LibraryException("That message isn’t waiting any more.", "conflict");
        if (taken) For(caller.UserId).TellPerson(id!);
        return text;
    }

    /// <summary>What it says: an answer as it's written, the whole of one, or something nobody had just asked for.</summary>
    /// <param name="to">The message it's answering, or null.</param>
    /// <param name="doing">What it's doing while it has said nothing.</param>
    public void Say(OpenClawCaller caller, string? run, string? id, string? to, string? text, string? doing, bool done)
    {
        if (!Ids.IsId(id)) throw new LibraryException("That isn’t a message.", "invalid");
        text = (text ?? "").Trim();
        if (text.Length > LongestReply) text = text[..LongestReply];
        doing = Line(doing, 80);
        // Said by itself, it's only ever said whole.
        if (to is null) done = true;
        if (done && text.Length == 0) return;
        var live = For(caller.UserId);
        var key = id!;
        using var connection = database.Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            if (to is not null)
            {
                RequireRun(connection, transaction, caller, run);
                if (Sql.Number(connection, transaction, """
                    SELECT COUNT(*) FROM openclaw_messages WHERE user_id = $user AND id = $to AND kind = 'mine' AND state IN ('working', 'stopping')
                    """, ("$user", caller.UserId), ("$to", to)) == 0) return;
            }
            else RequireLink(connection, transaction, caller);
            var state = Sql.Rows(connection, transaction, "SELECT state FROM openclaw_messages WHERE user_id = $user AND id = $id",
                row => row.GetString(0), ("$user", caller.UserId), ("$id", key)).SingleOrDefault();
            // Whole already: this one was late, or is being said again.
            if (state is not null and not "writing") return;
            if (state is null) Add(connection, transaction, caller.UserId, key, "reply", done ? text : "", done ? "done" : "writing", to);
            else if (done)
                Sql.Run(connection, transaction, "UPDATE openclaw_messages SET text = $text, state = 'done' WHERE user_id = $user AND id = $id",
                    ("$text", text), ("$user", caller.UserId), ("$id", key));
            transaction.Commit();
            lock (live.Lock)
            {
                if (done) live.Writing.Remove(key);
                else live.Writing[key] = (text, doing);
            }
        }
        live.TellPerson(key);
    }

    /// <summary>There's no more to the answer to a message.</summary>
    /// <param name="how">done, stopped or failed.</param>
    public void Finish(OpenClawCaller caller, string? run, string? id, string? how)
    {
        if (how is not ("done" or "stopped" or "failed")) throw new LibraryException("Say how it ended.", "invalid");
        using var connection = database.Open();
        List<string> changed;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            RequireRun(connection, transaction, caller, run);
            changed = CutReplies(connection, transaction, caller.UserId, id);
            if (Sql.Run(connection, transaction, "UPDATE openclaw_messages SET state = $how WHERE user_id = $user AND id = $id AND kind = 'mine' AND state IN ('working', 'stopping')",
                    ("$how", how), ("$user", caller.UserId), ("$id", id)) > 0) changed.Add(id!);
            transaction.Commit();
        }
        if (changed.Count > 0) For(caller.UserId).TellPerson(changed);
    }

    /// <summary>A command it won't run until they say.</summary>
    /// <param name="seconds">How long it waits for them to.</param>
    public void Ask(OpenClawCaller caller, string? run, string? id, string? command, string? folder, int seconds)
    {
        if (id is null || !AskId().IsMatch(id) || Ids.IsId(id)) throw new LibraryException("That isn’t a question.", "invalid");
        // What's shown has to be all of what would run, or nobody could say yes to it.
        if (string.IsNullOrWhiteSpace(command) || command.Length > LongestMessage) throw new LibraryException("That command can’t be shown.", "invalid");
        using var connection = database.Open();
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            RequireRun(connection, transaction, caller, run);
            if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_messages WHERE user_id = $user AND id = $id", ("$user", caller.UserId), ("$id", id)) > 0) return;
            Add(connection, transaction, caller.UserId, id, "ask", command, "waiting", null, Line(folder, 1000), Now.AddSeconds(Math.Clamp(seconds, 0, 86_400)));
            transaction.Commit();
        }
        For(caller.UserId).TellPerson(id);
    }

    /// <summary>Records the gateway's decision or that the outcome couldn't be confirmed.</summary>
    public void Settle(OpenClawCaller caller, string? id, string? how)
    {
        if (how is not ("allowed" or "denied" or "expired" or "unconfirmed")) throw new LibraryException("Say what came of it.", "invalid");
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        RequireLink(connection, transaction, caller);
        // A timeout after we sent a decision doesn't tell us whether the gateway already applied it.
        var changed = Sql.Run(connection, transaction, """
            UPDATE openclaw_messages
            SET state = CASE WHEN $how = 'expired' AND state IN ('allowing', 'denying') THEN 'unconfirmed' ELSE $how END
            WHERE user_id = $user AND id = $id AND kind = 'ask' AND (
                state IN ('allowing', 'denying')
                OR state = 'waiting' AND $how <> 'unconfirmed'
                OR state = 'unconfirmed' AND $how IN ('allowed', 'denied')
            )
            """, ("$how", how), ("$user", caller.UserId), ("$id", id));
        transaction.Commit();
        if (changed > 0) For(caller.UserId).TellPerson(id!);
    }

    // ───────────────────────────── What both use ─────────────────────────────

    private static void RequireLink(SqliteConnection connection, SqliteTransaction transaction, OpenClawCaller caller)
    {
        if (Sql.Number(connection, transaction, """
            SELECT COUNT(*) FROM openclaw_links l JOIN users u ON u.id = l.user_id
            WHERE l.user_id = $user AND l.key_hash = $key AND u.disabled_at IS NULL
            """, ("$user", caller.UserId), ("$key", caller.KeyHash)) == 0)
            throw new LibraryException("This OpenClaw isn’t connected to Uncloud any more.", "not_connected");
    }

    private static void RequireRun(SqliteConnection connection, SqliteTransaction transaction, OpenClawCaller caller, string? run)
    {
        RequireLink(connection, transaction, caller);
        if (!Ids.IsId(run) || Sql.Number(connection, transaction, "SELECT COUNT(*) FROM openclaw_links WHERE user_id = $user AND run = $run",
                ("$user", caller.UserId), ("$run", run)) == 0)
            throw new LibraryException("OpenClaw has started again since.", "conflict");
    }

    private void Add(SqliteConnection connection, SqliteTransaction transaction, string userId, string id, string kind, string text, string state,
        string? answers = null, string? folder = null, DateTimeOffset? expires = null)
    {
        Sql.Run(connection, transaction, """
            INSERT INTO openclaw_messages(user_id, id, kind, text, at, state, answers, folder, expires_at)
            VALUES ($user, $id, $kind, $text, $now, $state, $answers, $folder, $expires)
            """, ("$user", userId), ("$id", id), ("$kind", kind), ("$text", text), ("$now", Sql.Time(Now)), ("$state", state), ("$answers", answers),
            ("$folder", folder), ("$expires", expires is { } until ? Sql.Time(until) : null));
        Sql.Run(connection, transaction, """
            DELETE FROM openclaw_messages WHERE user_id = $user AND number <= (
                SELECT number FROM openclaw_messages WHERE user_id = $user ORDER BY number DESC LIMIT 1 OFFSET $most)
            """, ("$user", userId), ("$most", MostKept));
    }

    /// <summary>What's waited too long for OpenClaw isn't sent, and what it asked too long ago can't be answered.</summary>
    private void Tidy(SqliteConnection connection, string userId)
    {
        var late = Sql.Rows(connection, null, """
            UPDATE openclaw_messages SET state = CASE kind WHEN 'mine' THEN 'unsent' ELSE 'expired' END
            WHERE user_id = $user AND state = 'waiting' AND (kind = 'mine' AND at <= $since OR kind = 'ask' AND expires_at <= $now) RETURNING id
            """, row => row.GetString(0), ("$user", userId), ("$since", Sql.Time(Now - WaitsFor)), ("$now", Sql.Time(Now)));
        if (late.Count > 0) For(userId).TellPerson(late);
    }

    /// <summary>Everything an OpenClaw that's gone was in the middle of. Nothing of it is done again.</summary>
    private List<string> CutShort(SqliteConnection connection, SqliteTransaction? transaction, string userId, bool waitingToo)
    {
        var changed = CutReplies(connection, transaction, userId, null);
        changed.AddRange(Sql.Rows(connection, transaction, """
            UPDATE openclaw_messages SET state = CASE
                WHEN state IN ('allowing', 'denying') THEN 'unconfirmed'
                WHEN kind = 'ask' THEN 'expired' WHEN state = 'working' THEN 'interrupted' WHEN state = 'stopping' THEN 'stopped' ELSE 'unsent' END
            WHERE user_id = $user AND (state IN ('working', 'stopping', 'allowing', 'denying') OR state = 'waiting' AND (kind = 'ask' OR $waiting)) RETURNING id
            """, row => row.GetString(0), ("$user", userId), ("$waiting", waitingToo ? 1 : 0)));
        return changed;
    }

    /// <summary>Keeps as much as there is of replies that won't be finished: to one message, or all of them.</summary>
    private List<string> CutReplies(SqliteConnection connection, SqliteTransaction? transaction, string userId, string? to)
    {
        var live = For(userId);
        var ids = Sql.Rows(connection, transaction, "SELECT id FROM openclaw_messages WHERE user_id = $user AND kind = 'reply' AND state = 'writing' AND ($to IS NULL OR answers = $to)",
            row => row.GetString(0), ("$user", userId), ("$to", to));
        foreach (var id in ids)
        {
            string text;
            lock (live.Lock) text = live.Writing.Remove(id, out var writing) ? writing.Text : "";
            Sql.Run(connection, transaction, "UPDATE openclaw_messages SET state = 'cut', text = $text WHERE user_id = $user AND id = $id",
                ("$text", text), ("$user", userId), ("$id", id));
        }
        return ids;
    }

    private List<OpenClawMessage> Read(SqliteConnection connection, string userId, string which, params (string, object?)[] values)
    {
        var live = For(userId);
        return Sql.Rows(connection, null, $"SELECT number, id, kind, text, at, state, folder FROM openclaw_messages WHERE user_id = $user {which}", row =>
        {
            var message = new OpenClawMessage(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.Time(4)!.Value, row.GetString(5), row.Text(6));
            if (message.State != "writing") return message;
            lock (live.Lock) return live.Writing.TryGetValue(message.Id, out var writing) ? message with { Text = writing.Text, Doing = writing.Doing } : message;
        }, [("$user", userId), .. values]);
    }

    private bool Over(string what, int most, bool count)
    {
        var now = Now;
        if (_counted.Count > 1000)
            foreach (var (key, each) in _counted) if (each.Until <= now) _counted.TryRemove(key, out _);
        if (!count) return _counted.TryGetValue(what, out var so) && so.Until > now && so.Count >= most;
        return _counted.AddOrUpdate(what, _ => (1, now.AddMinutes(1)), (_, each) => each.Until <= now ? (1, now.AddMinutes(1)) : (each.Count + 1, each.Until)).Count > most;
    }

    /// <summary>A computer's name as it's shown: only the first part of one that has a domain after it.</summary>
    private static string Named(string? name) => Line(name?.Split('.')[0], 60) ?? "your computer";

    /// <summary>One line of something that came from elsewhere, without what a line can't have in it.</summary>
    private static string? Line(string? said, int most)
    {
        var line = new string((said ?? "").Where(character => !char.IsControl(character)).ToArray()).Trim();
        return line.Length == 0 ? null : line.Length > most ? line[..most] : line;
    }

    private static string Fingerprint(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
