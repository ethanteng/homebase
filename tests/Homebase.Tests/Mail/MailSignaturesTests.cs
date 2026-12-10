using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace Homebase.Tests.Mail;

/// <summary>
/// Signatures (docs/mail.md, Signatures): one for each address, cleaned down to what a signature can hold, with pictures
/// of the person's own that go inside each message rather than as links to the host.
/// </summary>
public sealed class MailSignaturesTests : IAsyncDisposable
{
    private const string Picture = "0123456789abcdef0123456789abcdef";
    private const string Other = "fedcba9876543210fedcba9876543210";

    /// <summary>The smallest PNG there is: one transparent pixel.</summary>
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailSignaturesTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void Only_what_a_signature_can_hold_is_kept()
    {
        var signature = MailSignatures.FromHtml(
            $"""
             <p style="color:red" class="x"><strong>Ada</strong> <span>Lovelace</span><script>alert(1)</script></p>
             <p><a href="https://engines.example" onclick="steal()">engines.example</a> <a href="javascript:alert(1)">no</a></p>
             <p><img src="/api/mail/pictures/{Picture}" width="9000" alt="Logo" onerror="x()"></p>
             <p><img src="https://tracker.example/pixel.gif"><img src="/api/mail/pictures/{Other}"></p>
             <table><tr><td>Cell</td></tr></table>
             """,
            replies: false, exists: id => id == Picture);

        Assert.Contains("<strong>Ada</strong>", signature.Html);
        Assert.Contains("<a href=\"https://engines.example\">engines.example</a>", signature.Html);
        Assert.DoesNotContain("javascript", signature.Html);
        Assert.DoesNotContain("script", signature.Html);
        Assert.DoesNotContain("style", signature.Html);
        Assert.DoesNotContain("onclick", signature.Html);
        Assert.DoesNotContain("onerror", signature.Html);
        Assert.DoesNotContain("tracker.example", signature.Html);
        Assert.DoesNotContain(Other, signature.Html);
        Assert.DoesNotContain("<table", signature.Html);
        Assert.Equal([new MailSignaturePicture(Picture, MailSignatures.WidestPicture, "Logo")], signature.Pictures);
        Assert.Equal("Ada Lovelace\nengines.example no\nCell", signature.Text);
        Assert.False(signature.Replies);
    }

    [Fact]
    public void Nothing_but_empty_lines_is_no_signature()
    {
        var signature = MailSignatures.FromHtml("<p></p><p> </p><p><br></p>", replies: true, exists: _ => true);
        Assert.True(signature.Empty);
        Assert.Equal("", signature.Html);
    }

    [Fact]
    public void Words_from_the_phone_are_plain_but_words_left_alone_keep_their_link()
    {
        var web = MailSignatures.FromHtml(
            $"<p><strong>Ada</strong></p><p><a href=\"https://engines.example\">engines.example</a></p><p><img src=\"/api/mail/pictures/{Picture}\" width=\"200\" alt=\"\"></p>",
            replies: true, exists: _ => true);

        // Only the picture made larger: the bold and the link stay, and so does where the picture is.
        var resized = MailSignatures.FromText(web, "Ada\nengines.example", [new MailSignaturePicture(Picture, 300, "Engines")], true, _ => true);
        Assert.Contains("<strong>Ada</strong>", resized.Html);
        Assert.Contains("href=\"https://engines.example\"", resized.Html);
        Assert.Equal([new MailSignaturePicture(Picture, 300, "Engines")], resized.Pictures);

        // Another picture in its place, below the words.
        var swapped = MailSignatures.FromText(web, "Ada\nengines.example", [new MailSignaturePicture(Other, 100, "")], true, _ => true);
        Assert.Contains("href=\"https://engines.example\"", swapped.Html);
        Assert.Equal([new MailSignaturePicture(Other, 100, "")], swapped.Pictures);
        Assert.DoesNotContain(Picture, swapped.Html);

        // Words changed: plain lines, written out as they were typed.
        var changed = MailSignatures.FromText(web, "Ada <Lovelace>\n\nTrustee", [], false, _ => true);
        Assert.Equal("<p>Ada &lt;Lovelace&gt;<br>Trustee</p>", changed.Html);
        Assert.Equal("Ada <Lovelace>\nTrustee", changed.Text);
        Assert.Empty(changed.Pictures);
        Assert.False(changed.Replies);
    }

    [Fact]
    public async Task Each_address_has_its_own_and_an_alias_uses_the_accounts_until_it_does()
    {
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);
        var accounts = app.Services.GetRequiredService<MailAccountStore>();
        var account = accounts.Find(Owner(app, id), id)!;
        accounts.AddAlias(account, "shop@family.example", "Family Shop", DateTimeOffset.UtcNow);
        var own = Uri.EscapeDataString(_server.Address);
        var alias = Uri.EscapeDataString("shop@family.example");

        var listed = await AccountAsync(client);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("signature").ValueKind);
        Assert.Equal(JsonValueKind.Null, AliasOf(listed).GetProperty("signature").ValueKind);

        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{own}", new { html = "<p><b>Ada</b></p><p>Engines</p>", replies = false }))
            .EnsureSuccessStatusCode();
        listed = await AccountAsync(client);
        Assert.Equal("Ada\nEngines", listed.GetProperty("signature").GetProperty("text").GetString());
        Assert.False(listed.GetProperty("signature").GetProperty("replies").GetBoolean());
        Assert.Equal(JsonValueKind.Null, AliasOf(listed).GetProperty("signature").ValueKind);

        // The account's own address isn't an alias. Removing it as one must leave the signature where it is.
        var notAnAlias = await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{own}");
        Assert.Equal(HttpStatusCode.NotFound, notAnAlias.StatusCode);
        Assert.Equal("Ada\nEngines", (await AccountAsync(client)).GetProperty("signature").GetProperty("text").GetString());

        // The alias's own, then none of its own although the account has one, then the account's again.
        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{alias}", new { text = "Ada\nFamily Shop" })).EnsureSuccessStatusCode();
        Assert.Equal("Ada\nFamily Shop", AliasOf(await AccountAsync(client)).GetProperty("signature").GetProperty("text").GetString());
        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{alias}", new { html = "" })).EnsureSuccessStatusCode();
        Assert.Equal("", AliasOf(await AccountAsync(client)).GetProperty("signature").GetProperty("html").GetString());
        (await client.DeleteAsync($"/api/mail/accounts/{id}/signatures/{alias}")).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, AliasOf(await AccountAsync(client)).GetProperty("signature").ValueKind);

        // Removing an alias takes its signature with it: added again, it starts with the account's.
        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{alias}", new { text = "Shop" })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{alias}")).EnsureSuccessStatusCode();
        accounts.AddAlias(account, "shop@family.example", null, DateTimeOffset.UtcNow);
        Assert.Equal(JsonValueKind.Null, AliasOf(await AccountAsync(client)).GetProperty("signature").ValueKind);

        // An empty one for the account's own address is none.
        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{own}", new { html = "<p></p>" })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await AccountAsync(client)).GetProperty("signature").ValueKind);

        // Only the account's own addresses have signatures.
        var stranger = await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{Uri.EscapeDataString("else@where.example")}",
            new { text = "No" });
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [Fact]
    public async Task A_picture_is_kept_shown_to_its_owner_and_sent_inside_the_message()
    {
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        var refused = await client.PostAsync("/api/mail/pictures", new ByteArrayContent("<svg onload=alert(1)>"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var tooBig = await client.PostAsync("/api/mail/pictures", new ByteArrayContent([.. Png, .. new byte[MailSignatures.LargestPicture]]));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);

        var uploaded = await (await client.PostAsync("/api/mail/pictures", new ByteArrayContent(Png))).Content.ReadFromJsonAsync<JsonElement>();
        var url = uploaded.GetProperty("url").GetString()!;
        var shown = await client.GetAsync(url);
        shown.EnsureSuccessStatusCode();
        Assert.Equal("image/png", shown.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await shown.Content.ReadAsByteArrayAsync());

        // Somebody else on the host can't see it.
        var other = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);

        (await client.PutAsJsonAsync($"/api/mail/accounts/{id}/signatures/{Uri.EscapeDataString(_server.Address)}",
            new { html = $"<p>Ada</p><p><img src=\"{url}\" width=\"100\" alt=\"Logo\"></p>" })).EnsureSuccessStatusCode();
        var signature = (await AccountAsync(client)).GetProperty("signature");
        Assert.Equal(uploaded.GetProperty("id").GetString(), signature.GetProperty("pictures")[0].GetProperty("id").GetString());

        // The message carries the picture beside its HTML, which names it by its Content-ID, twice shown and once carried.
        (await client.PostAsJsonAsync("/api/mail/send", new
        {
            account = id,
            to = new[] { "grace@elsewhere.test" },
            subject = "Stall",
            html = $"<p>See you at 8.</p><div class=\"mail-signature\"><p>Ada</p><p><img src=\"{url}\" width=\"100\" alt=\"Logo\"><img src=\"{url}\"></p></div>",
            text = "See you at 8.\n\n-- \nAda",
        })).EnsureSuccessStatusCode();
        var message = MimeMessage.Load(new MemoryStream(Assert.Single(_server.Sent)));
        var carried = Assert.Single(message.BodyParts.OfType<MimePart>(), part => part.ContentType.MediaType == "image");
        Assert.Equal("image/png", carried.ContentType.MimeType);
        Assert.DoesNotContain("/api/mail/pictures/", message.HtmlBody);
        Assert.Equal(2, message.HtmlBody!.Split($"cid:{carried.ContentId}").Length - 1);
        Assert.Equal("See you at 8.\n\n-- \nAda", message.TextBody!.Trim().ReplaceLineEndings("\n"));
    }

    private TestHost CreateApp() => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        SentSettle = TimeSpan.FromMilliseconds(300),
    });

    private async Task<(HttpClient Client, string Id)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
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
        return (client, id);
    }

    private static string Owner(TestHost app, string id) =>
        app.Services.GetRequiredService<MailAccountStore>().Active().Single(account => account.Id == id).UserId;

    private static async Task<JsonElement> AccountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single();

    private static JsonElement AliasOf(JsonElement account) => account.GetProperty("aliases").EnumerateArray().Single();
}
