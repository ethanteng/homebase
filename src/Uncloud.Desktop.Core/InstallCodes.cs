using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Uncloud.Desktop;

/// <summary>Couldn't find out whether an install code is right: offline, or uncloud.life not answering.</summary>
public sealed class InstallCodeException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks the install code a new host is set up with: the one emailed with every purchase, or one
/// the operator made by hand. www.uncloud.life knows whether a code is one it made
/// (api/install-code.js); only the code is sent, nothing about this Mac.
/// </summary>
public sealed class InstallCodes(HttpClient http)
{
    /// <summary>Fixed in the app, so a copy can't be pointed at something that says yes to everything.</summary>
    public static readonly Uri Endpoint = new("https://www.uncloud.life/api/install-code");

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>Whether this is an install code. Throws <see cref="InstallCodeException"/> when that can't be found out.</summary>
    public async Task<bool> CheckAsync(string code, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        HttpResponseMessage answer;
        try
        {
            answer = await http.PostAsJsonAsync(Endpoint, new { code = code.Trim() }, patience.Token);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new InstallCodeException("Couldn’t check your code. Make sure this Mac is connected to the internet, then try again.", error);
        }
        using (answer)
        {
            if (answer.StatusCode is not HttpStatusCode.OK)
                throw new InstallCodeException("Couldn’t check your code just now. Try again in a few minutes, or email hello@uncloud.life.");
            try
            {
                var said = await answer.Content.ReadFromJsonAsync<JsonElement>(patience.Token);
                return said.TryGetProperty("valid", out var valid) && valid.ValueKind is JsonValueKind.True;
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or HttpRequestException
                || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new InstallCodeException("Couldn’t check your code just now. Try again in a few minutes, or email hello@uncloud.life.", error);
            }
        }
    }
}
