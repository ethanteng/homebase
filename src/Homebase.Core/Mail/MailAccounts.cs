using System.Globalization;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Mail;

/// <summary>
/// One mail account somebody has connected: an address they already have, at a provider, read and sent through its
/// own servers. It belongs to one Uncloud account. Its id names the folder its copy is kept in, so it is opaque.
/// </summary>
/// <param name="Color">What the apps mark it with, one of <see cref="MailColors"/>.</param>
public sealed record MailAccount(
    string Id,
    string UserId,
    string Address,
    string ProviderId,
    string Username,
    MailServer Imap,
    MailServer Smtp,
    DateTimeOffset AddedAt,
    string Color = "blue")
{
    public string ProviderName => MailProviders.Find(ProviderId)?.Name ?? ProviderId;

    /// <summary>The provider as a sentence names it: "Remove from Gmail", "from Zoho Mail", "from the mail server".</summary>
    public string ServiceName => ProviderId switch
    {
        "zoho-domain" => "Zoho Mail",
        MailProviders.Custom => "the mail server",
        _ => ProviderName,
    };

    /// <summary>Whether this could be the id of a mail account: 32 lower-case hex digits, safe to name a folder with.</summary>
    public static bool IsId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>
/// Everybody's mail accounts, in the control database. A password reaches somebody's whole mailbox, so it is sealed
/// with host.key and bound to the person and the account it was stored for: moved to another row, it no longer opens.
/// Nothing here answers for anybody but the person asking; another person's account is simply not found.
/// </summary>
public sealed partial class MailAccountStore(ControlDatabase database, SecretProtector protector)
{
    private const string Columns =
        "id, user_id, address, provider, username, imap_host, imap_port, imap_security, smtp_host, smtp_port, smtp_security, added_at, color";

    /// <summary>This person's mail accounts, in the order they were connected.</summary>
    public IReadOnlyList<MailAccount> For(string userId) =>
        Read("WHERE user_id = $user ORDER BY added_at, id", command => command.Parameters.AddWithValue("$user", userId));

    /// <summary>One of this person's mail accounts, or null for one that is somebody else's or doesn't exist.</summary>
    public MailAccount? Find(string userId, string? id) =>
        MailAccount.IsId(id)
            ? Read("WHERE user_id = $user AND id = $id", command =>
            {
                command.Parameters.AddWithValue("$user", userId);
                command.Parameters.AddWithValue("$id", id);
            }).FirstOrDefault()
            : null;

    /// <summary>
    /// Every account the engine should be copying: those of people whose Uncloud account is turned on, and who have
    /// mail turned on (<see cref="MailPeople"/>).
    /// </summary>
    public IReadOnlyList<MailAccount> Active() =>
        Read($"""
            WHERE user_id IN (SELECT id FROM users WHERE disabled_at IS NULL)
              AND user_id IN (SELECT user_id FROM user_settings WHERE key = '{MailPeople.Key}')
            ORDER BY added_at, id
            """, _ => { });

    public MailAccount Add(string userId, string address, string providerId, string username, MailServer imap, MailServer smtp,
        string password)
    {
        // Marked with a color none of their other accounts has, so each stands apart until they choose otherwise.
        var color = MailColors.Next(For(userId).Select(other => (string?)other.Color).ToList());
        var account = new MailAccount(Guid.NewGuid().ToString("N"), userId, address, providerId, username, imap, smtp,
            DateTimeOffset.UtcNow, color);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO mail_accounts({Columns}, secret)
            VALUES ($id, $user, $address, $provider, $username, $imapHost, $imapPort, $imapSecurity,
                    $smtpHost, $smtpPort, $smtpSecurity, $added, $color, $secret)
            """;
        command.Parameters.AddWithValue("$color", color);
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$address", address);
        command.Parameters.AddWithValue("$provider", providerId);
        command.Parameters.AddWithValue("$username", username);
        command.Parameters.AddWithValue("$imapHost", imap.Host);
        command.Parameters.AddWithValue("$imapPort", imap.Port);
        command.Parameters.AddWithValue("$imapSecurity", imap.Security.ToString());
        command.Parameters.AddWithValue("$smtpHost", smtp.Host);
        command.Parameters.AddWithValue("$smtpPort", smtp.Port);
        command.Parameters.AddWithValue("$smtpSecurity", smtp.Security.ToString());
        command.Parameters.AddWithValue("$added", account.AddedAt.ToString("O"));
        command.Parameters.AddWithValue("$secret", protector.Seal(password, Context(userId, account.Id)));
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new LibraryException($"{address} is already connected.", "conflict");
        }
        return account;
    }

    /// <summary>The account's password, or null when it no longer opens for this person and this account.</summary>
    public string? Password(MailAccount account)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM mail_accounts WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", account.UserId);
        command.Parameters.AddWithValue("$id", account.Id);
        return command.ExecuteScalar() is byte[] secret ? protector.Open(secret, Context(account.UserId, account.Id)) : null;
    }

    /// <summary>
    /// Every account at this provider, everybody's: for what serves them all from this computer, Proton's Bridge, which
    /// an administrator looks after for the household.
    /// </summary>
    public IReadOnlyList<MailAccount> At(string providerId) =>
        Read("WHERE provider = $provider ORDER BY added_at, id", command => command.Parameters.AddWithValue("$provider", providerId));

    /// <summary>Reaches every account at this provider through these servers from now on: where Bridge has moved to.</summary>
    public int MoveTo(string providerId, MailServer imap, MailServer smtp)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE mail_accounts SET imap_host = $imapHost, imap_port = $imapPort, imap_security = $imapSecurity,
                                     smtp_host = $smtpHost, smtp_port = $smtpPort, smtp_security = $smtpSecurity
            WHERE provider = $provider
            """;
        command.Parameters.AddWithValue("$provider", providerId);
        command.Parameters.AddWithValue("$imapHost", imap.Host);
        command.Parameters.AddWithValue("$imapPort", imap.Port);
        command.Parameters.AddWithValue("$imapSecurity", imap.Security.ToString());
        command.Parameters.AddWithValue("$smtpHost", smtp.Host);
        command.Parameters.AddWithValue("$smtpPort", smtp.Port);
        command.Parameters.AddWithValue("$smtpSecurity", smtp.Security.ToString());
        return command.ExecuteNonQuery();
    }

    /// <summary>Whether the account's mail is taken off its provider's server, and how long after it arrives.</summary>
    public MailRemoval RemovalOf(string accountId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT remove_unit, remove_amount, remove_since FROM mail_accounts WHERE id = $id";
        command.Parameters.AddWithValue("$id", accountId);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetString(0) == MailRemoval.Never) return MailRemoval.Off;
        return new MailRemoval(reader.GetString(0), reader.GetInt32(1),
            reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Changes whether one of this person's accounts has its mail taken off the server. Changed to anything but never,
    /// it's from now: nothing more leaves until a backup that starts after this. The same again changes nothing.
    /// </summary>
    public MailRemoval SetRemoval(string userId, string accountId, MailRemoval chosen, DateTimeOffset now)
    {
        var current = RemovalOf(accountId);
        if (current.Same(chosen)) return current;
        var saved = chosen.On ? chosen with { Since = now } : MailRemoval.Off;
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE mail_accounts SET remove_unit = $unit, remove_amount = $amount, remove_since = $since
            WHERE user_id = $user AND id = $id
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", accountId);
        command.Parameters.AddWithValue("$unit", saved.Unit);
        command.Parameters.AddWithValue("$amount", saved.Amount);
        command.Parameters.AddWithValue("$since", (object?)saved.Since?.ToString("O") ?? DBNull.Value);
        if (command.ExecuteNonQuery() == 0) throw new LibraryException("There’s no such mail account.", "not_found");
        return saved;
    }

    /// <summary>Marks one of this person's accounts with another of <see cref="MailColors"/>.</summary>
    public MailAccount SetColor(MailAccount account, string? color)
    {
        if (!MailColors.IsColor(color))
            throw new LibraryException($"Choose one of these colors: {string.Join(", ", MailColors.All)}.", "invalid");
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE mail_accounts SET color = $color WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", account.UserId);
        command.Parameters.AddWithValue("$id", account.Id);
        command.Parameters.AddWithValue("$color", color);
        if (command.ExecuteNonQuery() == 0) throw new LibraryException("There’s no such mail account.", "not_found");
        return account with { Color = color! };
    }

    /// <summary>Forgets one of this person's accounts and its password. False when there was no such account of theirs.</summary>
    public bool Remove(string userId, string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM mail_accounts WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    private List<MailAccount> Read(string where, Action<SqliteCommand> parameters)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM mail_accounts {where}";
        parameters(command);
        using var reader = command.ExecuteReader();
        var accounts = new List<MailAccount>();
        while (reader.Read())
        {
            accounts.Add(new MailAccount(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                new MailServer(reader.GetString(5), reader.GetInt32(6), Enum.Parse<MailSecurity>(reader.GetString(7))),
                new MailServer(reader.GetString(8), reader.GetInt32(9), Enum.Parse<MailSecurity>(reader.GetString(10))),
                DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture),
                reader.IsDBNull(12) ? MailColors.All[0] : reader.GetString(12)));
        }
        return accounts;
    }

    /// <summary>
    /// Authenticated alongside the password but never encrypted: the person and the account it belongs to. Moving a
    /// row to another person, or another account's id, breaks the seal instead of lending them the mailbox.
    /// </summary>
    private static string Context(string userId, string accountId) => $"{userId}:mail:{accountId}";
}
