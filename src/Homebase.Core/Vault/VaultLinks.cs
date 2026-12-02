using System.Globalization;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Vault;

/// <summary>Which person here an account in the password vault is.</summary>
/// <param name="VaultId">Vaultwarden's id for the account.</param>
/// <param name="UserId">Whose it is, or null once that person was deleted here.</param>
/// <param name="Email">The address they sign in to the vault with, as Vaultwarden has it.</param>
/// <param name="OffAt">When Passwords was turned off for them, if it is.</param>
public sealed record VaultLink(string VaultId, string? UserId, string Email, DateTimeOffset AddedAt, DateTimeOffset? OffAt)
{
    public bool IsOff => OffAt is not null;
}

/// <summary>
/// Whose each account in the vault is, kept in <c>homebase.db</c> (<c>vault_accounts</c>), because
/// Vaultwarden knows nothing of Uncloud's people. What it says is what each account ought to be:
/// on for a person who has Passwords and can sign in here, and off otherwise.
/// </summary>
public sealed class VaultLinks(ControlDatabase database)
{
    public IReadOnlyList<VaultLink> List()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT vault_id, user_id, email, added_at, off_at FROM vault_accounts ORDER BY added_at, vault_id";
        return Read(command);
    }

    public VaultLink? ForUser(string userId) => List().FirstOrDefault(link => link.UserId == userId);

    public VaultLink? ForVault(string vaultId) => List().FirstOrDefault(link => link.VaultId == vaultId);

    /// <summary>
    /// Makes <paramref name="vaultId"/> <paramref name="userId"/>'s account, on. One that was
    /// somebody's who was deleted here becomes theirs.
    /// </summary>
    public VaultLink Link(string vaultId, string userId, string email)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO vault_accounts(vault_id, user_id, email, added_at, off_at)
            VALUES ($vault, $user, $email, $now, NULL)
            ON CONFLICT(vault_id) DO UPDATE SET user_id = $user, email = $email, off_at = NULL
            """;
        command.Parameters.AddWithValue("$vault", vaultId);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$email", email);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        try { command.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new LibraryException("They already have an account in the vault.", "exists");
        }
        return ForVault(vaultId)!;
    }

    /// <summary>Passwords turned off for somebody, or on again. Their account, and everything in it, stays.</summary>
    public void SetOff(string userId, bool off)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = off
            ? "UPDATE vault_accounts SET off_at = COALESCE(off_at, $now) WHERE user_id = $user"
            : "UPDATE vault_accounts SET off_at = NULL WHERE user_id = $user";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>The address an account signs in with, changed in the web vault since.</summary>
    public void SetEmail(string vaultId, string email)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE vault_accounts SET email = $email WHERE vault_id = $vault";
        command.Parameters.AddWithValue("$vault", vaultId);
        command.Parameters.AddWithValue("$email", email);
        command.ExecuteNonQuery();
    }

    /// <summary>The account is gone from the vault, or is nobody's business here any more.</summary>
    public void Forget(string vaultId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM vault_accounts WHERE vault_id = $vault";
        command.Parameters.AddWithValue("$vault", vaultId);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Vaultwarden's <c>ORG_CREATION_USERS</c>: the addresses of administrators here who have
    /// Passwords and can sign in, or <c>none</c>. Vaultwarden compares an address in lower case with
    /// each it's given as it is, so they're given in lower case; one with a comma in it would be read
    /// as two, so it isn't given at all.
    /// </summary>
    public string OrganizationCreators()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT v.email FROM vault_accounts v JOIN users u ON u.id = v.user_id
            WHERE u.is_admin = 1 AND u.disabled_at IS NULL AND v.off_at IS NULL
            """;
        var addresses = new SortedSet<string>(StringComparer.Ordinal);
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var email = reader.GetString(0).Trim().ToLowerInvariant();
                if (email.Length > 0 && !email.Contains(',')) addresses.Add(email);
            }
        return addresses.Count == 0 ? "none" : string.Join(',', addresses);
    }

    private static List<VaultLink> Read(SqliteCommand command)
    {
        var links = new List<VaultLink>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            links.Add(new VaultLink(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)));
        return links;
    }
}
