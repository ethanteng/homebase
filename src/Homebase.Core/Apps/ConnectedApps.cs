using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Apps;

/// <summary>How connected apps behave, apart from what's kept about them.</summary>
public sealed class AppOptions
{
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Answers in place of the internet when an app's description is fetched, in tests.</summary>
    public HttpMessageHandler? Descriptions { get; init; }
}

/// <summary>
/// An app somebody has let read their mail: Claude, or another AI (docs/connected-apps.md).
/// </summary>
/// <param name="Client">The address of the document that describes it, which is its name to every server it connects to.</param>
/// <param name="Host">The site it's from, which the document can't make up.</param>
/// <param name="Mail">The ids of the mail accounts it may read, each one of the person's own.</param>
public sealed record ConnectedApp(
    string Id, string UserId, string Client, string Name, string Host, DateTimeOffset ConnectedAt, DateTimeOffset? UsedAt,
    IReadOnlyList<string> Mail);

/// <summary>Something an app did: a search, a conversation it read, or a message held back from it.</summary>
public sealed record AppActivity(DateTimeOffset At, string Kind, string What, string Detail)
{
    public const string Searched = "search";
    public const string Read = "read";
    public const string HeldBack = "held";
}

/// <summary>What an app is handed when it connects, and each time it renews: only their hashes are kept here.</summary>
/// <param name="Access">What it reads with, until it runs out.</param>
/// <param name="Renew">What it gets the next pair with, once.</param>
public sealed record AppKeys(string Access, TimeSpan Lasts, string Renew);

/// <summary>An app asking for something, and the person whose app it is.</summary>
public sealed record AppCaller(ConnectedApp App, UserAccount Person);

/// <summary>
/// The apps each person has connected, what each may read, and the keys they read with (docs/connected-apps.md). A key
/// opens only what's under /mcp: it's never a session, so nothing else on the host knows it from a stranger. Off for the
/// host until an administrator turns it on, and while it's off no key opens anything.
/// </summary>
public sealed class ConnectedApps(ControlDatabase database, AppOptions options)
{
    /// <summary>How long a key reads for before the app has to renew it. A copied one is no use for longer.</summary>
    public static readonly TimeSpan AccessLasts = TimeSpan.FromHours(1);
    /// <summary>How long an app nobody uses stays connected.</summary>
    public static readonly TimeSpan UnusedLasts = TimeSpan.FromDays(90);
    /// <summary>How long the renewing key before this one still works, for an app whose answer was lost on its way.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ActivityKept = TimeSpan.FromDays(30);
    /// <summary>The most things one app's activity holds, so an app left searching all night can't fill the database.</summary>
    public const int MostActivity = 2000;
    /// <summary>The most requests an app may make in a minute.</summary>
    public const int RequestsAMinute = 120;
    /// <summary>The most places one app stays connected from for one person, the ones used last.</summary>
    private const int MostKeys = 20;
    /// <summary>A connection can keep this many spent token hashes before it must connect again.</summary>
    private const int MostRenewals = 100_000;

    private const string OnKey = "connected_apps";

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _asked = new(StringComparer.Ordinal);

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    // ───────────────────────────── For the host ─────────────────────────────

    public bool On => database.Setting(OnKey) is not null;

    /// <summary>
    /// Lets people here connect apps, or stops every app at once. What's connected is kept while it's off, as mail
    /// accounts are while Mail is, and works again once it's on.
    /// </summary>
    public void Turn(bool on)
    {
        if (on) database.SetSetting(OnKey, Sql.Time(Now));
        else database.RemoveSetting(OnKey);
    }

    /// <summary>The ids of everybody with an app connected, for an administrator, who is told no more than that.</summary>
    public IReadOnlyList<string> People()
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "SELECT DISTINCT user_id FROM connected_apps", reader => reader.GetString(0));
    }

    /// <summary>Clears out what nobody can use or see any more. Called on start, and as keys are made.</summary>
    public void Tidy()
    {
        using var connection = database.Open();
        Tidy(connection, null);
    }

    private void Tidy(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var now = Sql.Time(Now);
        Sql.Run(connection, transaction, "DELETE FROM connected_app_access WHERE expires_at <= $now", ("$now", now));
        Sql.Run(connection, transaction, "DELETE FROM connected_app_keys WHERE expires_at <= $now", ("$now", now));
        Sql.Run(connection, transaction, "DELETE FROM connected_app_activity WHERE at <= $then", ("$then", Sql.Time(Now - ActivityKept)));
    }

    // ───────────────────────────── For each person ─────────────────────────────

    /// <summary>This person's apps, the one used last first.</summary>
    public IReadOnlyList<ConnectedApp> For(string userId)
    {
        using var connection = database.Open();
        return Read(connection, null, "WHERE a.user_id = $user", ("$user", userId))
            .OrderByDescending(app => app.UsedAt ?? app.ConnectedAt).ToList();
    }

    /// <summary>One of this person's apps. Somebody else's is simply not found.</summary>
    public ConnectedApp Find(string userId, string? id)
    {
        using var connection = database.Open();
        return Find(connection, null, userId, id);
    }

    private static ConnectedApp Find(SqliteConnection connection, SqliteTransaction? transaction, string userId, string? id) =>
        (Ids.IsId(id)
            ? Read(connection, transaction, "WHERE a.user_id = $user AND a.id = $id", ("$user", userId), ("$id", id)).FirstOrDefault()
            : null)
        ?? throw new LibraryException("That app isn’t connected any more.", "not_found");

    /// <summary>The app this person has already connected by this name, if they have.</summary>
    public ConnectedApp? FindClient(string userId, string client)
    {
        using var connection = database.Open();
        return Read(connection, null, "WHERE a.user_id = $user AND a.client_id = $client", ("$user", userId), ("$client", client)).FirstOrDefault();
    }

    /// <summary>Changes only the chosen account, so a stale page cannot change the other grants.</summary>
    internal ConnectedApp SetMail(string userId, string id, string account, bool on)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var app = Find(connection, transaction, userId, id);
        if (Sql.Number(connection, transaction, "SELECT COUNT(*) FROM mail_accounts WHERE id = $account AND user_id = $user",
                ("$account", account), ("$user", userId)) == 0)
            throw new LibraryException("That mail account isn’t connected any more.", "not_found");
        Sql.Run(connection, transaction, on
                ? "INSERT OR IGNORE INTO connected_app_mail(app_id, account_id) VALUES ($app, $account)"
                : "DELETE FROM connected_app_mail WHERE app_id = $app AND account_id = $account",
            ("$app", app.Id), ("$account", account));
        var updated = Find(connection, transaction, userId, id);
        transaction.Commit();
        return updated;
    }

    /// <summary>Takes an app off and returns its client id if it was connected.</summary>
    internal string? Disconnect(string userId, string id)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "DELETE FROM connected_apps WHERE id = $id AND user_id = $user RETURNING client_id",
            reader => reader.GetString(0), ("$id", id), ("$user", userId)).SingleOrDefault();
    }

    private static void Allow(SqliteConnection connection, SqliteTransaction transaction, string app, string userId,
        IReadOnlyCollection<string> accounts)
    {
        Sql.Run(connection, transaction, "DELETE FROM connected_app_mail WHERE app_id = $app", ("$app", app));
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
            // Only ever the person's own, whatever was asked for.
            if (Sql.Run(connection, transaction, """
                INSERT INTO connected_app_mail(app_id, account_id)
                SELECT $app, id FROM mail_accounts WHERE id = $account AND user_id = $user
                """, ("$app", app), ("$account", account), ("$user", userId)) == 0)
                throw new LibraryException("One of those mail accounts isn’t connected any more.", "not_found");
    }

    // ───────────────────────────── Keys ─────────────────────────────

    /// <summary>
    /// Connects an app somebody has just said yes to, with the mail accounts they chose, and hands it its first keys.
    /// Connected already, it's the same app with the accounts chosen now, and wherever else it's connected from stays so.
    /// </summary>
    internal (string Key, AppKeys Keys) Connect(string userId, AppClient client, IReadOnlyCollection<string> accounts)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Tidy(connection, transaction);
        Sql.Run(connection, transaction, """
            INSERT INTO connected_apps(id, user_id, client_id, name, host, connected_at) VALUES ($id, $user, $client, $name, $host, $now)
            ON CONFLICT (user_id, client_id) DO UPDATE SET name = excluded.name, host = excluded.host
            """, ("$id", Ids.New()), ("$user", userId), ("$client", client.Id), ("$name", client.Name), ("$host", client.Host),
            ("$now", Sql.Time(Now)));
        var app = Read(connection, transaction, "WHERE a.user_id = $user AND a.client_id = $client", ("$user", userId), ("$client", client.Id)).Single();
        Allow(connection, transaction, app.Id, userId, accounts);
        var key = Ids.New();
        var renew = NewToken();
        Sql.Run(connection, transaction, """
            INSERT INTO connected_app_keys(id, app_id, renew_hash, renewed_at, expires_at) VALUES ($id, $app, $hash, $now, $expires)
            """, ("$id", key), ("$app", app.Id), ("$hash", Fingerprint(renew)), ("$now", Sql.Time(Now)), ("$expires", Sql.Time(Now + UnusedLasts)));
        Sql.Run(connection, transaction, """
            DELETE FROM connected_app_keys WHERE app_id = $app AND id NOT IN (
                SELECT id FROM connected_app_keys WHERE app_id = $app ORDER BY renewed_at DESC, rowid DESC LIMIT $most)
            """, ("$app", app.Id), ("$most", MostKeys));
        var access = NewAccess(connection, transaction, key);
        transaction.Commit();
        return (key, new AppKeys(access, AccessLasts, renew));
    }

    /// <summary>
    /// The next keys for the renewing one an app holds, or null when it's no longer good. Each is used once. The one
    /// before is taken for two minutes more, from an app that never got its answer; after that, somebody else has it, and
    /// everything that came of it stops.
    /// </summary>
    public AppKeys? Renew(string? renew, string? client)
    {
        if (string.IsNullOrEmpty(renew) || !On) return null;
        var hash = Fingerprint(renew);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var key = Sql.Rows(connection, transaction, """
            SELECT k.id, k.renew_hash = $hash, coalesce(k.before_hash = $hash, 0), k.renewed_at, k.expires_at FROM connected_app_keys k
            JOIN connected_apps a ON a.id = k.app_id JOIN users u ON u.id = a.user_id
            WHERE (k.renew_hash = $hash OR k.before_hash = $hash OR k.id = (
                SELECT key_id FROM connected_app_spent WHERE token_hash = $hash))
                AND a.client_id = $client AND u.disabled_at IS NULL
            """, reader => (Id: reader.GetString(0), Latest: reader.GetInt64(1) != 0, Previous: reader.GetInt64(2) != 0,
                Renewed: DateTimeOffset.Parse(reader.GetString(3)), Expires: DateTimeOffset.Parse(reader.GetString(4))), ("$hash", hash), ("$client", client)).FirstOrDefault();
        if (key.Id is null || Now >= key.Expires) return null;
        if ((!key.Latest && (!key.Previous || Now - key.Renewed > Grace)) ||
            Sql.Number(connection, transaction, "SELECT COUNT(*) FROM connected_app_spent WHERE key_id = $id", ("$id", key.Id)) >= MostRenewals)
        {
            Sql.Run(connection, transaction, "DELETE FROM connected_app_keys WHERE id = $id", ("$id", key.Id));
            transaction.Commit();
            return null;
        }
        Tidy(connection, transaction);
        var next = NewToken();
        // A retry within grace may supersede a successor that was received. Retain that hash as well as
        // every previous hash (including the previous one from an older database).
        Sql.Run(connection, transaction, """
            INSERT OR IGNORE INTO connected_app_spent(token_hash, key_id)
            SELECT renew_hash, id FROM connected_app_keys WHERE id = $id
            UNION ALL SELECT before_hash, id FROM connected_app_keys WHERE id = $id AND before_hash IS NOT NULL
            """, ("$id", key.Id));
        Sql.Run(connection, transaction, """
            UPDATE connected_app_keys SET renew_hash = $next, before_hash = $hash, renewed_at = $renewed, expires_at = $expires WHERE id = $id
            """, ("$next", Fingerprint(next)), ("$hash", hash), ("$id", key.Id), ("$expires", Sql.Time(Now + UnusedLasts)),
            // Asked again with the one before, its two minutes are still counted from when it was first used.
            ("$renewed", Sql.Time(key.Latest ? Now : key.Renewed)));
        var access = NewAccess(connection, transaction, key.Id);
        transaction.Commit();
        return new AppKeys(access, AccessLasts, next);
    }

    /// <summary>Stops one place an app is connected from: what it was given was asked for twice.</summary>
    public void Forget(string key)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM connected_app_keys WHERE id = $id", ("$id", key));
    }

    private string NewAccess(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        var access = NewToken();
        Sql.Run(connection, transaction, "INSERT INTO connected_app_access(token_hash, key_id, expires_at) VALUES ($hash, $key, $expires)",
            ("$hash", Fingerprint(access)), ("$key", key), ("$expires", Sql.Time(Now + AccessLasts)));
        return access;
    }

    /// <summary>The app this key is for and whose it is, or null when it opens nothing: never made, run out, taken off, or its person turned off.</summary>
    public AppCaller? Resolve(string? access)
    {
        if (string.IsNullOrEmpty(access) || !On) return null;
        using var connection = database.Open();
        var found = Sql.Rows(connection, null, """
            SELECT a.id, u.id, u.username, u.display_name, u.is_admin, u.created_at FROM connected_app_access t
            JOIN connected_app_keys k ON k.id = t.key_id JOIN connected_apps a ON a.id = k.app_id JOIN users u ON u.id = a.user_id
            WHERE t.token_hash = $hash AND t.expires_at > $now AND k.expires_at > $now AND u.disabled_at IS NULL
            """, reader => (App: reader.GetString(0), Person: new UserAccount(reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt64(4) != 0, DateTimeOffset.Parse(reader.GetString(5)), null)),
            ("$hash", Fingerprint(access)), ("$now", Sql.Time(Now))).FirstOrDefault();
        if (found.App is null) return null;
        // Said once a minute at most, so an app at work isn't a write for every request.
        Sql.Run(connection, null, "UPDATE connected_apps SET used_at = $now WHERE id = $id AND (used_at IS NULL OR used_at < $then)",
            ("$id", found.App), ("$now", Sql.Time(Now)), ("$then", Sql.Time(Now - TimeSpan.FromMinutes(1))));
        return new AppCaller(Find(connection, null, found.Person.Id, found.App), found.Person);
    }

    /// <summary>Counts a request of an app's, and whether it may have it: so many a minute, since the host is somebody's Mac.</summary>
    public bool Count(string app)
    {
        var now = Now;
        var recent = _asked.GetOrAdd(app, _ => new Queue<DateTimeOffset>());
        lock (recent)
        {
            while (recent.Count > 0 && now - recent.Peek() >= TimeSpan.FromMinutes(1)) recent.Dequeue();
            if (recent.Count >= RequestsAMinute) return false;
            recent.Enqueue(now);
            return true;
        }
    }

    // ───────────────────────────── What they did ─────────────────────────────

    /// <summary>Keeps something an app did for its person to see.</summary>
    /// <param name="once">Not again if it's already there from the last day: a message held back from one search is from the next.</param>
    public void Note(string app, string kind, string what, string detail, bool once = false)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (once && Sql.Number(connection, transaction, """
            SELECT COUNT(*) FROM connected_app_activity WHERE app_id = $app AND kind = $kind AND what = $what AND at > $then
            """, ("$app", app), ("$kind", kind), ("$what", Short(what)), ("$then", Sql.Time(Now - TimeSpan.FromDays(1)))) > 0) return;
        // Nothing to keep it for if it was disconnected in between.
        Sql.Run(connection, transaction, """
            INSERT INTO connected_app_activity(app_id, at, kind, what, detail)
            SELECT id, $at, $kind, $what, $detail FROM connected_apps WHERE id = $app
            """, ("$app", app), ("$at", Sql.Time(Now)), ("$kind", kind), ("$what", Short(what)), ("$detail", Short(detail)));
        Sql.Run(connection, transaction, """
            DELETE FROM connected_app_activity WHERE app_id = $app AND id <= (
                SELECT id FROM connected_app_activity WHERE app_id = $app ORDER BY id DESC LIMIT 1 OFFSET $most)
            """, ("$app", app), ("$most", MostActivity));
        transaction.Commit();
    }

    /// <summary>What one of this person's apps has done, the latest first.</summary>
    public IReadOnlyList<AppActivity> Activity(string userId, string id, int most = 200)
    {
        using var connection = database.Open();
        var app = Find(connection, null, userId, id);
        return Sql.Rows(connection, null, """
            SELECT at, kind, what, detail FROM connected_app_activity WHERE app_id = $app AND at > $then ORDER BY id DESC LIMIT $most
            """, reader => new AppActivity(DateTimeOffset.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3)),
            ("$app", app.Id), ("$then", Sql.Time(Now - ActivityKept)), ("$most", most));
    }

    private static string Short(string text) => text.Length > 300 ? text[..300] + "…" : text;

    // ───────────────────────────── Rows ─────────────────────────────

    private static List<ConnectedApp> Read(SqliteConnection connection, SqliteTransaction? transaction, string where,
        params (string Name, object? Value)[] values) =>
        Sql.Rows(connection, transaction, $"""
            SELECT a.id, a.user_id, a.client_id, a.name, a.host, a.connected_at, a.used_at,
                (SELECT group_concat(m.account_id, ' ') FROM connected_app_mail m WHERE m.app_id = a.id)
            FROM connected_apps a {where}
            """, reader => new ConnectedApp(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5)), reader.Text(6) is { } used ? DateTimeOffset.Parse(used) : null,
                reader.Text(7)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []), values);

    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string Fingerprint(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
