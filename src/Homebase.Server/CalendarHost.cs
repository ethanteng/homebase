using Homebase.Core.Calendar;

namespace Homebase.Server;

/// <summary>
/// Runs the calendar engine with the host: every connected account is copied, and kept current, while Uncloud is up, and
/// the time of what's booked is blocked out on people's other calendars.
/// </summary>
public sealed class CalendarHost(CalendarEngine engine, BookingBlocks blocks) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        engine.StartAll();
        blocks.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // What it's writing ends by being kept in the copy, so it stops first.
        await blocks.DisposeAsync();
        await engine.DisposeAsync();
    }
}
