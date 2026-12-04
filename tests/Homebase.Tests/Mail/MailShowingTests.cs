using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using MimeKit;

namespace Homebase.Tests.Mail;

/// <summary>
/// Showing a message: its HTML cleaned, in a page with a policy of its own; the pictures it was sent with, and its
/// attachments, from the copy; and pictures from the internet only when asked for, fetched by the host, and only from
/// the internet.
/// </summary>
public sealed class MailShowingTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Logo = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
    private static readonly byte[] Invoice = "%PDF-1.4 a pretend invoice"u8.ToArray();
    private static readonly byte[] Gif = "GIF89a pretend"u8.ToArray();

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();
    private readonly TcpListener _pictures = new(IPAddress.Loopback, 0);
    private readonly List<string> _asked = [];

    public MailShowingTests()
    {
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _pictures.Start();
        _ = ServePicturesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _pictures.Stop();
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private int PicturePort => ((IPEndPoint)_pictures.LocalEndpoint).Port;

    /// <summary>
    /// A web server that keeps what each request said, with a picture (any path), one too big that doesn't say how big
    /// (/huge.gif), and one that starts and then stalls (/stall.gif). Each request is answered on its own.
    /// </summary>
    private async Task ServePicturesAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _pictures.AcceptTcpClientAsync(); }
            catch (Exception) { return; }
            _ = AnswerAsync(client);
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = new StringBuilder();
                var buffer = new byte[4096];
                while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read == 0) break;
                    request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }
                var asked = request.ToString();
                lock (_asked) _asked.Add(asked);
                if (asked.StartsWith("GET /huge.gif", StringComparison.Ordinal))
                {
                    // No length, so it's read until the connection closes: eleven megabytes.
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: image/gif\r\nConnection: close\r\n\r\n"u8.ToArray());
                    var chunk = new byte[1024 * 1024];
                    for (var sent = 0; sent < 11; sent++) await stream.WriteAsync(chunk);
                }
                else if (asked.StartsWith("GET /stall.gif", StringComparison.Ordinal))
                {
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: image/gif\r\nContent-Length: 1000\r\n\r\nGIF89a"u8.ToArray());
                    await Task.Delay(TimeSpan.FromSeconds(60));
                }
                else
                {
                    var head = $"HTTP/1.1 200 OK\r\nContent-Type: image/gif\r\nContent-Length: {Gif.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head).Concat(Gif).ToArray());
                }
            }
            catch (IOException) { /* The other end stopped reading, as it should. */ }
        }
    }

    private TestHost CreateApp(bool picturesFromHere) => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        PicturesFromThisNetwork = picturesFromHere,
    });

    private MimeMessage Newsletter()
    {
        var message = TestMailServer.Message("Our news", Monday, from: "Shop <shop@elsewhere.test>", messageId: "news@shop.test");
        var body = new BodyBuilder
        {
            TextBody = "Our news, in words.",
            HtmlBody = $"""
                <p onclick="track()">Our news<script>track()</script></p>
                <img src="cid:logo@shop.test" alt="Logo"><img src="http://127.0.0.1:{PicturePort}/open.gif?who=ada" alt="Opened">
                <meta http-equiv="refresh" content="0;url=https://elsewhere.test/">
                """,
        };
        body.LinkedResources.Add("logo.png", Logo, new ContentType("image", "png")).ContentId = "logo@shop.test";
        body.Attachments.Add("invoice.pdf", Invoice, new ContentType("application", "pdf"));
        message.Body = body.ToMessageBody();
        return message;
    }

    private async Task<(HttpClient Client, JsonElement Message)> ConnectAsync(TestHost app)
    {
        _server.Deliver("INBOX", Newsletter());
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
        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var message = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0];
        return (client, message);
    }

    [Fact]
    public async Task A_message_is_shown_cleaned_in_a_page_with_a_policy_of_its_own()
    {
        await using var app = CreateApp(picturesFromHere: false);
        var (client, message) = await ConnectAsync(app);
        var id = message.GetProperty("id").GetInt64();
        Assert.True(message.GetProperty("html").GetBoolean());
        Assert.Equal(1, message.GetProperty("pictures").GetInt32());
        var attachment = Assert.Single(message.GetProperty("attachments").EnumerateArray());
        Assert.Equal("invoice.pdf", attachment.GetProperty("name").GetString());

        var response = await client.GetAsync($"/api/mail/messages/{id}/body");
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.StartsWith("sandbox ", policy);
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("frame-ancestors 'self'", policy);
        Assert.DoesNotContain("allow-scripts", policy);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("Our news", page);
        foreach (var gone in new[] { "script", "track()", "onclick", "127.0.0.1", "refresh", "elsewhere.test/" })
            Assert.DoesNotContain(gone, page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"src=\"/api/mail/messages/{id}/attachments/2\"", page);
        Assert.Contains("alt=\"Opened\"", page);

        // The picture the message was sent with, and its attachment, come from the copy as they were sent.
        Assert.Equal(Logo, await client.GetByteArrayAsync($"/api/mail/messages/{id}/attachments/2"));
        var download = await client.GetAsync($"/api/mail/messages/{id}/attachments/{attachment.GetProperty("part").GetInt32()}");
        Assert.Equal(Invoice, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("invoice.pdf", download.Content.Headers.ContentDisposition!.FileName);
        Assert.StartsWith("sandbox;", download.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("Cookie", download.Headers.Vary);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/messages/{id}/attachments/99")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/messages/{id}/attachments/-1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/mail/messages/999999/body")).StatusCode);

        // Asked to show its pictures, the page points them at the host, which won't fetch from this computer.
        var withPictures = await client.GetStringAsync($"/api/mail/messages/{id}/body?pictures=true");
        Assert.Contains($"src=\"/api/mail/messages/{id}/pictures/0\"", withPictures);
        Assert.DoesNotContain("127.0.0.1", withPictures);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/mail/messages/{id}/pictures/0")).StatusCode);
        lock (_asked) Assert.Empty(_asked);
    }

    [Fact]
    public async Task Pictures_from_the_internet_are_fetched_by_the_host_without_saying_who_asked()
    {
        await using var app = CreateApp(picturesFromHere: true);
        var (client, message) = await ConnectAsync(app);
        var id = message.GetProperty("id").GetInt64();
        lock (_asked) Assert.Empty(_asked);

        var response = await client.GetAsync($"/api/mail/messages/{id}/pictures/0");
        Assert.Equal(Gif, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/gif", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("Cookie", response.Headers.Vary);
        string asked;
        lock (_asked) asked = Assert.Single(_asked);
        Assert.StartsWith("GET /open.gif?who=ada ", asked);
        Assert.DoesNotContain("Cookie", asked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Referer", asked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Uncloud", asked, StringComparison.OrdinalIgnoreCase);

        // Only a picture the message itself names.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/messages/{id}/pictures/1")).StatusCode);
    }

    [Fact]
    public async Task A_picture_too_big_or_too_slow_is_given_up_on_as_its_read()
    {
        using var pictures = new MailPictures(new MailOptions { PicturesFromThisNetwork = true, PictureDeadline = TimeSpan.FromSeconds(2) });

        var huge = await Assert.ThrowsAsync<LibraryException>(() =>
            pictures.FetchAsync($"http://127.0.0.1:{PicturePort}/huge.gif", CancellationToken.None));
        Assert.Equal("too_large", huge.Code);

        var started = DateTime.UtcNow;
        var stalled = await Assert.ThrowsAsync<LibraryException>(() =>
            pictures.FetchAsync($"http://127.0.0.1:{PicturePort}/stall.gif", CancellationToken.None));
        Assert.Equal("unavailable", stalled.Code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10), "The stalled picture wasn't given up on in time.");

        Assert.Equal(Gif, (await pictures.FetchAsync($"http://127.0.0.1:{PicturePort}/open.gif", CancellationToken.None)).Content);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("100.128.0.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd7a:115c:a1e0::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("2002:c0a8:101::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2002:808:808::1", true)]
    public void Only_addresses_on_the_internet_are_fetched_from(string address, bool internet) =>
        Assert.Equal(internet, MailPictures.IsOnTheInternet(IPAddress.Parse(address)));
}
