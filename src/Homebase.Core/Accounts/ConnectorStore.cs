namespace Homebase.Core.Accounts;

/// <summary>
/// Each account's own provider connections. A refresh token reaches somebody's whole Dropbox,
/// so it is sealed under the host key and bound to the user and provider it was stored for.
/// </summary>
public sealed class ConnectorStore(ControlDatabase database, SecretProtector protector)
{
    public string? LoadSecret(string userId, string provider)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM connectors WHERE user_id = $user AND provider = $provider";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return protector.Open((byte[])reader["secret"], Context(userId, provider));
    }

    public string? LoadAccountName(string userId, string provider)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT account_name FROM connectors WHERE user_id = $user AND provider = $provider";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        using var reader = command.ExecuteReader();
        return reader.Read() && !reader.IsDBNull(0) ? reader.GetString(0) : null;
    }

    public void Save(string userId, string provider, string secret, string? accountName)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO connectors(user_id, provider, account_name, secret, connected_at)
            VALUES ($user, $provider, $name, $secret, $connected)
            ON CONFLICT(user_id, provider) DO UPDATE SET
                account_name = excluded.account_name, secret = excluded.secret,
                connected_at = excluded.connected_at
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$name", (object?)accountName ?? DBNull.Value);
        command.Parameters.AddWithValue("$secret", protector.Seal(secret, Context(userId, provider)));
        command.Parameters.AddWithValue("$connected", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>Somebody's connections to one provider where they can have several, in the order they were made: the one
    /// called by its name alone, and those with more after a colon.</summary>
    public IReadOnlyList<(string Provider, string? AccountName)> Held(string userId, string provider)
    {
        var held = new List<(string, string?)>();
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, account_name FROM connectors
            WHERE user_id = $user AND (provider = $provider OR substr(provider, 1, length($provider) + 1) = $provider || ':')
            ORDER BY rowid
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        using var reader = command.ExecuteReader();
        while (reader.Read()) held.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        return held;
    }

    public void Rename(string userId, string provider, string accountName)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE connectors SET account_name = $name WHERE user_id = $user AND provider = $provider";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$name", accountName);
        command.ExecuteNonQuery();
    }

    public void Clear(string userId, string provider)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM connectors WHERE user_id = $user AND provider = $provider";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$provider", provider);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Drops the connections to one provider held by the accounts <paramref name="affected"/> picks
    /// out. Used when the app an account signs in through changes: tokens issued to the old app
    /// cannot be refreshed against the new one, so keeping them would only fail later, somewhere
    /// nobody is looking. A predicate rather than clearing the table, because only the accounts
    /// whose app actually changed are affected.
    /// </summary>
    public int ClearAll(string provider, Func<string, bool> affected)
    {
        var holders = new List<string>();
        using var connection = database.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT user_id FROM connectors WHERE provider = $provider";
            command.Parameters.AddWithValue("$provider", provider);
            using var reader = command.ExecuteReader();
            while (reader.Read()) holders.Add(reader.GetString(0));
        }
        var cleared = 0;
        foreach (var userId in holders.Where(affected))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM connectors WHERE user_id = $user AND provider = $provider";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$provider", provider);
            cleared += command.ExecuteNonQuery();
        }
        return cleared;
    }

    /// <summary>
    /// Authenticated alongside the token but never encrypted. Moving a row between accounts
    /// therefore breaks the seal rather than handing the new owner somebody else's Dropbox.
    /// </summary>
    private static string Context(string userId, string provider) => $"{userId}:{provider}";
}
