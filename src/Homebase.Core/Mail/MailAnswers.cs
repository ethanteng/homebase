namespace Homebase.Core.Mail;

/// <summary>
/// Answers to invitations that come in people's mail (docs/calendar.md, Guests), told to whatever sent the invitations, as
/// each message with one is downloaded. Mail itself does nothing with them: they're messages like any other.
/// </summary>
public sealed class MailAnswers
{
    /// <summary>Somebody's mail has an answer in it: theirs, the answer as a calendar writes it, and who the message is from.</summary>
    public event Action<string, string, string?>? Arrived;

    internal void Hear(string userId, string calendar, string? from) => Arrived?.Invoke(userId, calendar, from);
}
