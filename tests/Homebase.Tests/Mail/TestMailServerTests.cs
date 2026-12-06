using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Homebase.Tests.Mail;

/// <summary>
/// The test mail server itself, where what it's sent isn't what a mail client sends. Looking for Proton Mail Bridge
/// starts TLS at once, so a server that greets in plain text, as this one does, is sent a TLS hello: random bytes,
/// which may hold a ')' with no list open.
/// </summary>
public sealed class TestMailServerTests
{
    [Theory]
    [InlineData(")\r\n", "* BAD")]
    [InlineData("a1 )\r\n", "a1 NO")]
    [InlineData("\u0016\u0003\u0001) (\")\r\n", "* BAD")]
    public async Task A_parenthesis_with_no_list_open_is_answered_and_the_server_still_stops(string line, string answer)
    {
        var server = new TestMailServer();
        using (var client = new TcpClient())
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(IPAddress.Loopback, server.ImapPort, limit.Token);
            using var reader = new StreamReader(client.GetStream(), Encoding.Latin1);
            Assert.StartsWith("* OK", await reader.ReadLineAsync(limit.Token));

            await client.GetStream().WriteAsync(Encoding.Latin1.GetBytes(line), limit.Token);

            Assert.StartsWith(answer, await reader.ReadLineAsync(limit.Token));
        }

        // Every session has to end for the server to: one still parsing would keep it, and the test, waiting.
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }
}
