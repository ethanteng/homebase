using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Homebase.Core;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Server;

/// <summary>An address of the household's own, as somebody typed it in Settings.</summary>
public sealed record ChooseOwnAddress(string? Name);

/// <summary>
/// An address of the household's own, such as cloud.smithfamily.com, for this Uncloud beside the one its tunnel has
/// (docs/own-address.md). The administrator chooses it and adds one DNS record where they bought the domain. The tunnel
/// does the rest, and says how it's going.
/// </summary>
public sealed class OwnAddress
{
    /// <summary>Where the relay is that answers for these addresses, and what every record leads to a name under.</summary>
    private const string Relay = "go.uncloud.life";
    private const string Tailnets = ".ts.net";

    private readonly RemoteAccess _remote;
    private readonly ControlDatabase _control;
    private readonly string _relay;
    private readonly Lock _settings = new();
    private readonly SemaphoreSlim _looking = new(1);
    private (string Name, bool There, DateTimeOffset Until)? _looked;

    /// <summary>What says whether a name is in DNS, in place of DNS. Only tests set it.</summary>
    internal static Func<string, bool>? InDns { get; set; }

    public OwnAddress(RemoteAccess remote, ControlDatabase control, ILogger<OwnAddress> logger)
    {
        _remote = remote;
        _control = control;
        _relay = remote.Options.OwnRelay ?? Relay;
        remote.OwnOpened += name =>
        {
            lock (_settings)
            {
                try
                {
                    if (Name == name) control.SetSetting(HostPaths.OwnAddressOpenedSetting, name);
                }
                catch (Exception failure) when (failure is SqliteException or IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(failure, "Couldn’t record that this Uncloud’s own address opened");
                }
            }
        };
    }

    private string? Name => _control.Setting(HostPaths.OwnAddressSetting);

    /// <summary>Takes up the address chosen before this Uncloud last stopped.</summary>
    public void Resume() => _remote.CarryOwn(Name);

    /// <summary>
    /// What Settings shows. Nothing is offered until the relay has a place for this home: its own name under the relay's,
    /// which is in the relay's DNS or isn't. So who can have an address of their own is decided there, without a release.
    /// <paramref name="offered"/> is for when that's known already, and not worth asking DNS.
    /// </summary>
    public async Task<object> DescribeAsync(CancellationToken cancellationToken, bool offered = false)
    {
        string? name, value, status;
        bool opened;
        lock (_settings)
        {
            name = Name;
            value = RecordFor(_remote.State.Hostname);
            // Said only while Access from anywhere is on, which is what carries it.
            status = name is null || value is null ? null : _remote.Own?.Status ?? OwnAddressState.Checking;
            opened = name is not null && _control.Setting(HostPaths.OwnAddressOpenedSetting) == name;
        }
        var domain = name is null ? null : Bought(name);
        return new
        {
            offered = value is not null && (offered || name is not null || await HasAPlaceAsync(value, cancellationToken)),
            name,
            status,
            opened,
            domain,
            record = name is null || value is null ? null : new { type = "CNAME", name = name[..^(domain!.Length + 1)], value }
        };
    }

    public async Task ChooseAsync(string? typed, IReadOnlySet<string> taken, CancellationToken cancellationToken)
    {
        if (RecordFor(_remote.State.Hostname) is not { } value || !await HasAPlaceAsync(value, cancellationToken))
            throw new LibraryException("This Uncloud can’t have an address of its own yet. Turn on Access from anywhere first.", "conflict");
        var name = Read(typed);
        if (taken.Contains(name) || name.EndsWith(Tailnets, StringComparison.Ordinal) || Within(name, _relay))
            throw new LibraryException("Use an address on a domain you’ve bought, such as cloud.smithfamily.com.");
        lock (_settings)
        {
            if (name == Name) { Check(); return; }
            SetName(name);
        }
    }

    public void Check() => _remote.CheckOwn();

    public void Forget()
    {
        lock (_settings) SetName(null);
    }

    private void SetName(string? name)
    {
        using var connection = _control.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM host_settings WHERE key IN ($nameKey, $openedKey);
            INSERT INTO host_settings(key, value) SELECT $nameKey, $name WHERE $name IS NOT NULL;
            """;
        command.Parameters.AddWithValue("$nameKey", HostPaths.OwnAddressSetting);
        command.Parameters.AddWithValue("$openedKey", HostPaths.OwnAddressOpenedSetting);
        command.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
        command.ExecuteNonQuery();
        transaction.Commit();
        _remote.CarryOwn(name);
    }

    /// <summary>What the record for this home leads to: uncloud.tail1234.ts.net is uncloud.tail1234.go.uncloud.life.</summary>
    private string? RecordFor(string? hostname) =>
        _remote.Options.Provider is RemoteAccessProvider.Builtin && hostname is not null
        && hostname.EndsWith(Tailnets, StringComparison.OrdinalIgnoreCase) && hostname[..^Tailnets.Length] is var labels
        && labels.Count(each => each == '.') == 1
            ? $"{labels.ToLowerInvariant()}.{_relay}"
            : null;

    private async Task<bool> HasAPlaceAsync(string value, CancellationToken cancellationToken)
    {
        await _looking.WaitAsync(cancellationToken);
        try
        {
            if (_looked is { } last && last.Name == value && DateTimeOffset.UtcNow < last.Until) return last.There;
            var there = await Resolves(value, cancellationToken);
            // Settings asks every few seconds while it's open.
            _looked = (value, there, DateTimeOffset.UtcNow + (there ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1)));
            return there;
        }
        finally { _looking.Release(); }
    }

    private static async Task<bool> Resolves(string name, CancellationToken cancellationToken)
    {
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        soon.CancelAfter(TimeSpan.FromSeconds(5));
        // A home it's been taken from has a record of its own that leads nowhere.
        try { return InDns?.Invoke(name) ?? (await Dns.GetHostAddressesAsync(name, soon.Token)).Any(Somewhere); }
        catch (SocketException failure) when (failure.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
        {
            return false;
        }
        catch (Exception failure) when (failure is SocketException
            || failure is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new LibraryException("Uncloud couldn’t check whether it can use an address of its own. Try again in a moment.", "unavailable");
        }
    }

    internal static bool Somewhere(IPAddress address) => !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);

    /// <summary>An address as people type or paste one, down to the name in it.</summary>
    internal static string Read(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.HostNameType is not UriHostNameType.Dns || url.UserInfo.Length > 0)
            throw Unreadable();
        string name;
        // A name in letters other than English ones is written another way in DNS, which is how browsers send it too.
        try { name = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(url.Host.TrimEnd('.')).ToLowerInvariant(); }
        catch (ArgumentException) { throw Unreadable(); }
        if (name.Length > 253 || !Regex.IsMatch(name, @"^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]([a-z0-9-]{0,61}[a-z0-9])\z"))
            throw Unreadable();
        // The kind of record that leads to the relay can't be on the domain itself, only on a name in front of it.
        if (Bought(name) == name)
            throw new LibraryException($"Put a word in front, such as cloud.{name}.");
        return name;

        static LibraryException Unreadable() => new("Enter an address such as cloud.smithfamily.com.");
    }

    /// <summary>
    /// The part of a name somebody buys: smithfamily.com, or smith.co.uk. Only for saying where the record goes, and for
    /// telling a bare domain, so the endings people buy names under in number are enough.
    /// </summary>
    internal static string Bought(string name)
    {
        var labels = name.Split('.');
        var further = labels.Length > 2 && labels[^1].Length == 2
            && (SoldUnder.Contains(labels[^2]) || AlsoSoldUnder.Contains($"{labels[^2]}.{labels[^1]}"));
        return string.Join('.', labels[^(further ? 3 : 2)..]);
    }

    // Under any country's two letters, and under only that one's.
    private static readonly HashSet<string> SoldUnder = new(StringComparer.Ordinal)
        { "ac", "co", "com", "edu", "gov", "ne", "net", "or", "org" };
    private static readonly HashSet<string> AlsoSoldUnder = new(StringComparer.Ordinal)
        { "me.uk", "ltd.uk", "plc.uk", "id.au", "asn.au", "geek.nz", "gen.nz", "kiwi.nz", "maori.nz", "school.nz", "web.za", "gob.mx", "nom.br" };

    private static bool Within(string name, string zone) =>
        name == zone || name.EndsWith("." + zone, StringComparison.Ordinal);
}
