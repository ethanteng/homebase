using Homebase.Core.Mail;

namespace Homebase.Server;

/// <summary>Runs the mail engine with the host: every connected account is copied, and kept current, while Uncloud is up.</summary>
public sealed class MailHost(MailEngine engine) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        engine.StartAll();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await engine.DisposeAsync();
}
