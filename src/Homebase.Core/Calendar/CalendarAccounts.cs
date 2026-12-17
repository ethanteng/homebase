using System.Globalization;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Calendar;

/// <summary>
/// One calendar account somebody has connected: their Google account, their calendars at a CalDAV service, or one
/// calendar they pasted the link of. It belongs to one Uncloud account.
/// </summary>
/// <param name="Address">Whose it is at the provider; for a calendar kept by a link, the site the link is at.</param>
/// <param name="Name">What the person called it, for a calendar kept by a link.</param>
/// <param name="Server">Where its CalDAV starts; null for the rest.</param>
/// <param name="GoogleApp">Which of Uncloud's Google apps its token was given to, which alone can refresh it.</param>
/// <param name="NeedsSignIn">The provider no longer takes what Uncloud has, so it isn't tried until it's connected again.</param>
public sealed record CalendarAccount(
    string Id,
    string UserId,
    string ProviderId,
    string Address,
    string? Name,
    Uri? Server,
    string? Username,
    string? GoogleApp,
    DateTimeOffset AddedAt,
    bool NeedsSignIn = false)
{
    /// <summary>What everybody's own Uncloud calendar is under, where a connected one has its account's id.</summary>
    public const string OwnId = CalendarProviders.Uncloud;

    /// <summary>
    /// Whose own calendar this is, as an account for what books into one and writes to it. Nobody connected it, nothing
    /// unlocks it, and it isn't in the control database.
    /// </summary>
    public static CalendarAccount Own(string userId) =>
        new(OwnId, userId, CalendarProviders.Uncloud, "", null, null, null, null, DateTimeOffset.UnixEpoch);

    public CalendarProvider Provider => ProviderId == CalendarProviders.Uncloud ? CalendarProviders.Own
        : CalendarProviders.Find(ProviderId) ?? CalendarProviders.Find(CalendarProviders.Custom)!;

    public CalendarKind Kind => Provider.Kind;

    /// <summary>What to call where its events are: Google, say, or a server's own name for one nobody knows. Nothing for a link.</summary>
    public string Service => ProviderId switch
    {
        CalendarProviders.Feed => "",
        CalendarProviders.Custom => Server?.Host ?? "",
        _ => Provider.Short,
    };

    /// <summary>Whether this could be the id of a calendar account: 32 lower-case hex digits.</summary>
    public static bool IsId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>A sign-in to Google to take back, its account here having gone.</summary>
/// <param name="Address">Whose it is at Google, or null when that was never found out.</param>
/// <param name="Token">Null once it no longer opens, as with another host.key.</param>
internal sealed record GoogleLeaving(string Id, string? Address, string? Token, DateTimeOffset Since);

/// <summary>
/// Everybody's calendar accounts, in the control database. What unlocks each — an app password, Google's refresh
/// token, or the link to a calendar, which is a secret too — is sealed with host.key and bound to the person and the
/// account it was stored for: moved to another row, it no longer opens. Nothing here answers for anybody but the
/// person asking; another person's account is simply not found.
/// </summary>
public sealed class CalendarAccountStore(ControlDatabase database, SecretProtector protector)
{
    private const string Columns = "id, user_id, provider, address, name, server, username, google_app, created_at, status";
    private const string Ok = "ok";
    private const string SignIn = "sign_in";

    /// <summary>The calendar accounts this person has connected, in the order they were. Their own calendar isn't one.</summary>
    public IReadOnlyList<CalendarAccount> For(string userId) =>
        Read("WHERE user_id = $user ORDER BY created_at, id", command => command.Parameters.AddWithValue("$user", userId));

    /// <summary>
    /// One of this person's calendar accounts, their own calendar's included, or null for one that is somebody else's or
    /// doesn't exist.
    /// </summary>
    public CalendarAccount? Find(string userId, string? id) => id == CalendarAccount.OwnId ? CalendarAccount.Own(userId)
        : CalendarAccount.IsId(id)
            ? Read("WHERE user_id = $user AND id = $id", command =>
            {
                command.Parameters.AddWithValue("$user", userId);
                command.Parameters.AddWithValue("$id", id);
            }).FirstOrDefault()
            : null;

    /// <summary>
    /// Every account the engine should be copying: those of people whose Uncloud account is turned on, and who have a
    /// calendar turned on (<see cref="CalendarPeople"/>).
    /// </summary>
    public IReadOnlyList<CalendarAccount> Active() =>
        Read($"""
            WHERE user_id IN (SELECT id FROM users WHERE disabled_at IS NULL)
              AND user_id IN (SELECT user_id FROM user_settings WHERE key = '{CalendarPeople.Key}')
            ORDER BY created_at, id
            """, _ => { });

    /// <summary>Everybody with an Uncloud account here.</summary>
    internal IReadOnlyList<string> People()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM users";
        using var reader = command.ExecuteReader();
        var people = new List<string>();
        while (reader.Read()) people.Add(reader.GetString(0));
        return people;
    }

    public CalendarAccount Add(string userId, CalendarProvider provider, string address, string secret, string? name = null,
        Uri? server = null, string? username = null, string? googleApp = null)
    {
        var account = new CalendarAccount(Guid.NewGuid().ToString("N"), userId, provider.Id, address, name, server, username,
            googleApp, DateTimeOffset.UtcNow);
        using var connection = database.Open();
        // Compare the sealed links under the same write lock as the insert. The provider fetch is already complete.
        using var transaction = provider.Kind == CalendarKind.Feed ? connection.BeginTransaction(deferred: false) : null;
        if (transaction is not null) CheckLink(connection, transaction, userId, address, secret);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO calendar_accounts({Columns}, sealed_secret)
            VALUES ($id, $user, $provider, $address, $name, $server, $username, $app, $created, $status, $secret)
            """;
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider.Id);
        command.Parameters.AddWithValue("$address", address);
        command.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
        command.Parameters.AddWithValue("$server", server?.AbsoluteUri ?? "");
        command.Parameters.AddWithValue("$username", (object?)username ?? DBNull.Value);
        command.Parameters.AddWithValue("$app", (object?)googleApp ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", account.AddedAt.ToString("O"));
        command.Parameters.AddWithValue("$status", Ok);
        command.Parameters.AddWithValue("$secret", protector.Seal(secret, Context(userId, account.Id)));
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new LibraryException($"{address} is already connected.", "conflict");
        }
        transaction?.Commit();
        return account;
    }

    /// <summary>Checks for a link that's already connected before fetching from its provider.</summary>
    internal void CheckLink(string userId, Uri link)
    {
        using var connection = database.Open();
        CheckLink(connection, null, userId, link.Host, link.AbsoluteUri);
    }

    private void CheckLink(SqliteConnection connection, SqliteTransaction? transaction, string userId, string host, string link)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, sealed_secret FROM calendar_accounts
            WHERE user_id = $user AND address = $host AND provider IN ($feed, $proton)
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$host", host);
        command.Parameters.AddWithValue("$feed", CalendarProviders.Feed);
        command.Parameters.AddWithValue("$proton", CalendarProviders.Proton);
        using var reader = command.ExecuteReader();
        var unreadable = false;
        while (reader.Read())
        {
            var existing = protector.Open((byte[])reader.GetValue(1), Context(userId, reader.GetString(0)));
            if (existing == link) throw new LibraryException("That calendar is already connected.", "conflict");
            unreadable |= existing is null;
        }
        if (unreadable)
            throw new LibraryException("An existing calendar link at this site couldn’t be read. Restore the host key or disconnect that link and try again.", "host_key");
    }

    /// <summary>
    /// An account connected again, which keeps its copy and its calendars' settings: what unlocks it now, and for
    /// Google the app that was given to.
    /// </summary>
    public CalendarAccount Renew(CalendarAccount account, string secret, string? username, string? googleApp)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE calendar_accounts SET sealed_secret = $secret, username = $username, google_app = $app, status = $status
            WHERE user_id = $user AND id = $id
            """;
        command.Parameters.AddWithValue("$user", account.UserId);
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$username", (object?)username ?? DBNull.Value);
        command.Parameters.AddWithValue("$app", (object?)googleApp ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", Ok);
        command.Parameters.AddWithValue("$secret", protector.Seal(secret, Context(account.UserId, account.Id)));
        if (command.ExecuteNonQuery() == 0) throw Missing();
        return account with { Username = username, GoogleApp = googleApp, NeedsSignIn = false };
    }

    /// <summary>What unlocks the account, or null when it no longer opens for this person and this account.</summary>
    public string? Secret(CalendarAccount account)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sealed_secret FROM calendar_accounts WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", account.UserId);
        command.Parameters.AddWithValue("$id", account.Id);
        return command.ExecuteScalar() is byte[] secret ? protector.Open(secret, Context(account.UserId, account.Id)) : null;
    }

    /// <summary>Says the provider no longer takes what Uncloud has for this account, unless it was connected again meanwhile.</summary>
    internal void Refused(CalendarAccount account, string secret)
    {
        // Compared and written under one write lock, so a new password just kept isn't marked as the old one refused.
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT sealed_secret FROM calendar_accounts WHERE user_id = $user AND id = $id";
        read.Parameters.AddWithValue("$user", account.UserId);
        read.Parameters.AddWithValue("$id", account.Id);
        if (read.ExecuteScalar() is not byte[] current || protector.Open(current, Context(account.UserId, account.Id)) != secret) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE calendar_accounts SET status = $status WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", account.UserId);
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$status", SignIn);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Whether anybody here is signed in to this Google account, or to any when it isn't known which: taking back one
    /// sign-in to an account takes back every one of Uncloud's to it.
    /// </summary>
    internal bool HasGoogle(string? address) =>
        Read("WHERE provider = $provider AND ($address IS NULL OR address = $address)", command =>
        {
            command.Parameters.AddWithValue("$provider", CalendarProviders.Google);
            command.Parameters.AddWithValue("$address", (object?)address ?? DBNull.Value);
        }).Count > 0;

    /// <summary>Writes down a sign-in to Google to take back, so that it's done however long Google can't be reached.</summary>
    internal void Leave(GoogleLeaving leaving)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO google_leaving(id, sealed, created_at) VALUES ($id, $sealed, $created)";
        command.Parameters.AddWithValue("$id", leaving.Id);
        command.Parameters.AddWithValue("$sealed", protector.Seal($"{leaving.Address}\n{leaving.Token}", LeavingContext(leaving.Id)));
        command.Parameters.AddWithValue("$created", leaving.Since.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>The requested sign-in to take back, or all pending sign-ins when no ID is given.</summary>
    internal IReadOnlyList<GoogleLeaving> Leaving(string? wanted = null)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, sealed, created_at FROM google_leaving"
            + (wanted is null ? " ORDER BY created_at, id" : " WHERE id = $id");
        if (wanted is not null) command.Parameters.AddWithValue("$id", wanted);
        using var reader = command.ExecuteReader();
        var leaving = new List<GoogleLeaving>();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var parts = protector.Open((byte[])reader.GetValue(1), LeavingContext(id))?.Split('\n');
            leaving.Add(new GoogleLeaving(id, parts is [{ Length: > 0 } address, _] ? address : null, parts is [_, var token] ? token : null,
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        }
        return leaving;
    }

    /// <summary>Forgets a sign-in to Google that's been taken back, or no longer should be.</summary>
    internal void Left(string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM google_leaving WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Forgets one of this person's accounts and what unlocks it. False when there was no such account of theirs.</summary>
    public bool Remove(string userId, string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM calendar_accounts WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    internal static LibraryException Missing() => new("There’s no such calendar account.", "not_found");

    private List<CalendarAccount> Read(string where, Action<SqliteCommand> parameters)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM calendar_accounts {where}";
        parameters(command);
        using var reader = command.ExecuteReader();
        var accounts = new List<CalendarAccount>();
        while (reader.Read())
        {
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            accounts.Add(new CalendarAccount(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), Text(4),
                Uri.TryCreate(Text(5), UriKind.Absolute, out var server) ? server : null, Text(6), Text(7),
                DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture), reader.GetString(9) == SignIn));
        }
        return accounts;
    }

    /// <summary>
    /// Authenticated alongside the secret but never encrypted: the person and the account it belongs to. Moving a row to
    /// another person, or another account's id, breaks the seal instead of lending them the calendar.
    /// </summary>
    private static string Context(string userId, string accountId) => $"{userId}:calendar:{accountId}";

    private static string LeavingContext(string id) => $"google_leaving:{id}";
}
