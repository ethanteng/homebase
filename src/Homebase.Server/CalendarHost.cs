using Homebase.Core.Calendar;

namespace Homebase.Server;

/// <summary>
/// Runs the calendar engine with the host: every connected account is copied, and kept current, while Uncloud is up, and
/// the time of what's booked is blocked out on people's other calendars. Guests of people's own events are emailed, and
/// what they answer in their mail is heard.
/// </summary>
public sealed class CalendarHost(CalendarEngine engine, BookingBlocks blocks, CalendarPost post, OwnGuests guests, Homebase.Core.Mail.MailAnswers answers)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        engine.StartAll();
        blocks.Start();
        answers.Arrived += guests.Replied;
        post.Start();
        // What was left by somebody who went while the host was stopped.
        guests.TidySoon();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        answers.Arrived -= guests.Replied;
        await post.DisposeAsync();
        // What it's writing ends by being kept in the copy, so it stops first.
        await blocks.DisposeAsync();
        await engine.DisposeAsync();
    }
}
