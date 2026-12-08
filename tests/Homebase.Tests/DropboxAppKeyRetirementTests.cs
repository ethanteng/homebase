using Homebase.Core.Accounts;
using Homebase.Core.Providers;

namespace Homebase.Tests;

/// <summary>
/// Putting away the Dropbox app keys people could once set for the host or for themselves, now
/// that every account signs in through Uncloud's own app.
/// </summary>
public sealed class DropboxAppKeyRetirementTests : IDisposable
{
    private const string BuiltIn = "uncloud-own-app-key";

    private readonly string _config = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _database;
    private readonly ConnectorStore _connectors;
    private readonly UserStore _users;

    public DropboxAppKeyRetirementTests()
    {
        Directory.CreateDirectory(_config);
        _database = new ControlDatabase(_config);
        _connectors = new ConnectorStore(_database, new SecretProtector(_config));
        _users = new UserStore(_database);
    }

    private string Person(string name, string? ownKey = null, bool connected = true)
    {
        var id = _users.Create(name, name, "a long enough password", isAdmin: false).Id;
        if (ownKey is not null) SetOwn(id, ownKey);
        if (connected) _connectors.Save(id, DropboxApi.ProviderName, $"refresh-for-{name}", name);
        return id;
    }

    private void SetOwn(string userId, string key)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO user_settings(user_id, key, value) VALUES ($user, 'dropbox_app_key', $value)";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$value", key);
        command.ExecuteNonQuery();
    }

    private int StoredOwnKeys()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_settings WHERE key = 'dropbox_app_key'";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private bool Connected(string userId) => _connectors.LoadSecret(userId, DropboxApi.ProviderName) is not null;

    [Fact]
    public void Connections_made_through_a_key_somebody_set_are_signed_out_and_the_keys_go()
    {
        _database.SetSetting("dropbox_app_key", "the-hosts-key");
        var onTheHosts = Person("ada");
        var onTheirOwn = Person("bob", ownKey: "bobs-own-key");
        // Somebody whose own key was Uncloud's own all along: nothing they connected stops working.
        var ownWasBuiltIn = Person("cyd", ownKey: BuiltIn);

        var signedOut = DropboxAppKeyRetirement.Run(_database, _connectors, BuiltIn, environment: null);

        Assert.Equal(2, signedOut);
        Assert.False(Connected(onTheHosts));
        Assert.False(Connected(onTheirOwn));
        Assert.True(Connected(ownWasBuiltIn));
        Assert.Null(_database.Setting("dropbox_app_key"));
        Assert.Equal(0, StoredOwnKeys());
    }

    [Fact]
    public void A_host_key_that_was_Uncloud_s_own_signs_nobody_out()
    {
        // Somebody pasted Uncloud's own key into the host's box. Every connection was already made
        // through Uncloud's own app, so every one of them still refreshes.
        _database.SetSetting("dropbox_app_key", BuiltIn);
        var ada = Person("ada");

        Assert.Equal(0, DropboxAppKeyRetirement.Run(_database, _connectors, BuiltIn, environment: null));
        Assert.True(Connected(ada));
        Assert.Null(_database.Setting("dropbox_app_key"));
    }

    [Fact]
    public void Nothing_set_anywhere_leaves_every_connection_alone()
    {
        var ada = Person("ada");

        Assert.Equal(0, DropboxAppKeyRetirement.Run(_database, _connectors, BuiltIn, environment: null));
        Assert.True(Connected(ada));
    }

    [Fact]
    public void A_key_from_the_environment_signs_its_connections_out_once_and_only_once()
    {
        var ada = Person("ada");

        Assert.Equal(1, DropboxAppKeyRetirement.Run(_database, _connectors, BuiltIn, environment: "from-the-environment"));
        Assert.False(Connected(ada));

        // Connected again, through Uncloud's own app. The host still starts with the variable set,
        // and that must not sign them out a second time.
        _connectors.Save(ada, DropboxApi.ProviderName, "refresh-again", "ada");
        Assert.Equal(0, DropboxAppKeyRetirement.Run(_database, _connectors, BuiltIn, environment: "from-the-environment"));
        Assert.True(Connected(ada));
    }

    public void Dispose()
    {
        try { Directory.Delete(_config, true); } catch (IOException) { }
    }
}
