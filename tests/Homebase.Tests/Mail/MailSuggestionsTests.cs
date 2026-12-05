using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace Homebase.Tests.Mail;

/// <summary>
/// Addresses offered while To, Cc or Bcc is typed (docs/mail.md, Addresses to write to): drawn from the person's own
/// mail, best first, and never their own addresses, their aliases, or whoever only ever wrote from Junk.
/// </summary>
public sealed class MailSuggestionsTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailSuggestionsTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private TestHost CreateApp() => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
    });

    private async Task<(HttpClient Client, string Id, string Root)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var response = await client.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = _server.Address,
            password = _server.Password,
            provider = "custom",
            imap = new { host = "127.0.0.1", port = _server.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = _server.SmtpPort, security = "starttls" },
        });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await MailCopyTests.PassesAsync(app, id, 1);
        return (client, id, root);
    }

    private static async Task<string[]> OfferedAsync(HttpClient client, string typed) =>
        [.. (await client.GetFromJsonAsync<JsonElement[]>($"/api/mail/people?q={Uri.EscapeDataString(typed)}"))!
            .Select(person => person.GetProperty("name").GetString() is { } name
                ? $"{name} <{person.GetProperty("address").GetString()}>"
                : person.GetProperty("address").GetString()!)];

    private MimeMessage Message(string subject, int day, string from, string to, string? cc = null)
    {
        var message = TestMailServer.Message(subject, Monday.AddDays(day), from: from, to: to);
        if (cc is not null) message.Cc.AddRange(InternetAddressList.Parse(cc));
        return message;
    }

    [Fact]
    public void Somebody_written_to_once_comes_before_any_number_of_messages_from_somebody_else()
    {
        const string me = "me@example.test";
        // Bea has written 1,999 times, Ben has only been written to once; Bo was only ever copied in.
        var messages = Enumerable.Range(0, 1999).Select(_ => ((string?)"Bea <bea@example.test>", (string?)me, (string?)"Bo <bo@example.test>"))
            .Append(((string?)me, (string?)"Ben <ben@example.test>", (string?)null))
            .ToList();
        var offered = MailSuggestions.Rank(messages, MailSuggestions.Words("b"), new HashSet<string>([me], StringComparer.OrdinalIgnoreCase), 8);
        Assert.Equal(["ben@example.test", "bea@example.test", "bo@example.test"], offered.Select(person => person.Address));
    }

    [Fact]
    public async Task People_are_offered_from_ones_own_mail_those_written_to_first()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.AddFolder("Junk", "\\Junk");
        var me = _server.Address;
        // Ada wrote twice; Adam was written to once, which counts for more; Adèle was copied in; Adware only ever wrote
        // from Junk; and the person's own alias is in the mix too.
        _server.Deliver("INBOX", Message("Tea", 1, "Ada Lovelace <ada@lovelace.test>", me, cc: "Adèle <adele@club.test>"));
        _server.Deliver("INBOX", Message("Tea again", 2, "Ada <ADA@lovelace.test>", "Shop <shop@alias.test>"));
        _server.Deliver("Sent", Message("Plans", 0, $"Me <{me}>", "Adam Smith <adam@smith.test>"));
        _server.Deliver("Junk", Message("Prize", 3, "Adware <win@adware.test>", me));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var store = app.Services.GetRequiredService<MailAccountStore>();
        store.AddAlias(store.Find(Path.GetFileName(root), id)!, "shop@alias.test", "Shop", DateTimeOffset.UtcNow);

        Assert.Equal(["Adam Smith <adam@smith.test>", "Ada <ada@lovelace.test>", "Adèle <adele@club.test>"], await OfferedAsync(client, "ad"));
        // Each word starts a word of the name or address, accents or not.
        Assert.Equal(["Ada <ada@lovelace.test>"], await OfferedAsync(client, "ada love"));
        Assert.Equal(["Adèle <adele@club.test>"], await OfferedAsync(client, "adele"));
        Assert.Equal(["Adam Smith <adam@smith.test>"], await OfferedAsync(client, "smith.t"));
        Assert.Empty(await OfferedAsync(client, "shop"));
        Assert.Empty(await OfferedAsync(client, "win"));
        Assert.Empty(await OfferedAsync(client, "@"));
        Assert.Empty(await OfferedAsync(client, "someone"));

        // Nobody else's mail is anybody else's to be offered.
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Empty(await OfferedAsync(bo, "ad"));
    }
}
