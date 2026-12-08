using Homebase.Core.Accounts;

namespace Homebase.Core.Providers;

/// <summary>
/// Puts away the Dropbox app keys people could once set for the whole host or for themselves.
///
/// Every account now signs in through Uncloud's own Dropbox app. A key somebody registered was only
/// ever a way to skip copying a code back from Dropbox, and keeping it working meant a second way
/// back from every sign-in, a settings screen per account and a host-wide one, and a way to break
/// Dropbox for everybody by pasting in a key whose app had the wrong address registered.
///
/// A connection made through one of those keys holds a refresh token issued to that app, which
/// Uncloud's own cannot refresh. Left in place it would look connected and then fail on the next
/// import with nothing on screen to explain why, so it is signed out here instead, and connecting
/// again goes through Uncloud's own app like everybody else's. Done once: a host that went on
/// setting <c>Homebase__Dropbox__AppKey</c> in its environment would otherwise be signed out of
/// Dropbox on every start.
/// </summary>
public static class DropboxAppKeyRetirement
{
    private const string SettingKey = "dropbox_app_key";
    private const string Done = "dropbox_app_keys_retired";

    /// <param name="builtIn">Uncloud's own app key, which every account uses from now on.</param>
    /// <param name="environment">
    /// What <c>Homebase__Dropbox__AppKey</c> says, which was the host's key whenever nobody had set
    /// one in the app.
    /// </param>
    /// <returns>How many Dropbox connections were signed out.</returns>
    public static int Run(ControlDatabase database, ConnectorStore connectors, string? builtIn, string? environment)
    {
        if (database.Setting(Done) is not null) return 0;

        var host = Trimmed(database.Setting(SettingKey));
        var own = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT user_id, value FROM user_settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", SettingKey);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (Trimmed(reader.GetString(1)) is { } key) own[reader.GetString(0)] = key;
        }

        // The key each account was connecting through, in the order it used to be chosen. Only a
        // connection made under something other than Uncloud's own key stops working.
        var fallback = host ?? Trimmed(environment) ?? Trimmed(builtIn);
        var signedOut = connectors.ClearAll(DropboxApi.ProviderName,
            userId => !string.Equals(own.GetValueOrDefault(userId) ?? fallback, Trimmed(builtIn), StringComparison.Ordinal));

        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM user_settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", SettingKey);
            command.ExecuteNonQuery();
        }
        database.RemoveSetting(SettingKey);
        database.SetSetting(Done, "1");
        return signedOut;
    }

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
