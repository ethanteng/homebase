using Microsoft.Extensions.Logging;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// Answering events the person was asked to (docs/calendar.md, Answering invitations), in their own calendar at its
/// provider, which tells whoever asked them. An answer is to what they were looking at: one whose time has changed
/// since is shown to them again instead.
/// </summary>
public sealed class CalendarInvitations(CalendarAccountStore accounts, CalendarEngine engine, CalendarWriter writer, CalendarOptions options,
    OwnGuests home, ILogger<CalendarInvitations> logger)
{
    /// <param name="id">The event as the schedule has it, which for a repeating one says which time.</param>
    /// <param name="answer"><c>accepted</c>, <c>tentative</c> or <c>declined</c>.</param>
    /// <param name="all">For a repeating event, whether it's every time of it that's answered, or only this one.</param>
    /// <param name="start">When it started as the person saw it, and <paramref name="end"/> when it ended, for a page that says.</param>
    public async Task<CalendarEventWhole> AnswerAsync(string userId, string id, string? answer, bool all, string? start, string? end, string? zone)
    {
        if (answer is not (CalendarAnswers.Accepted or CalendarAnswers.Tentative or CalendarAnswers.Declined))
            throw new LibraryException("Answer accepted, tentative or declined.", "invalid");
        var viewer = CalendarReader.Viewer(zone);
        using var index = engine.StoreFor(userId).Open();
        var (row, series, seen) = CalendarReader.Find(index, id, viewer);
        var calendar = index.Calendar(row.Calendar) ?? throw CalendarReader.Missing();
        // From somebody else at home, it's in their event that it's answered.
        if (calendar.Account == CalendarAccount.OwnId && CalendarReader.CanAnswer(calendar, seen.Event))
        {
            if ((start is not null && start != CalendarReader.Said(seen.Start, seen.From)) || (end is not null && end != CalendarReader.Said(seen.End, seen.To))) throw Changed();
            index.Dispose();
            return home.Answer(userId, id, answer, zone);
        }
        if (!CalendarReader.CanAnswer(calendar, seen.Event) || accounts.Find(userId, calendar.Account) is not { } account)
            throw new LibraryException("This event can’t be answered from here.", "invalid");
        // The copy can have heard it moved before the page did.
        if ((start is not null && start != CalendarReader.Said(seen.Start, seen.From)) || (end is not null && end != CalendarReader.Said(seen.End, seen.To))) throw Changed();
        var own = index.Account(calendar.Account)?.Addresses ?? [account.Address];

        // Some times of a repeating event Google keeps on their own, once they've been changed.
        var changed = index.ChangedTimes(row.Calendar, row.Remote);
        var apart = seen.Original is { } original
            ? changed.FirstOrDefault(time => time.Read.Changed.Any(each => each.Original is { } other && other.ToInstant(viewer) == original.ToInstant(viewer)))
            : null;
        // Asked to one time of an event and not the rest of it, there's only the one to answer.
        var one = seen.Original is not null && (!all || series.Main is null);

        var seriesAnswered = false;
        try
        {
            await writer.DoAsync(account, async (writing, limit) =>
            {
                index.Keep(calendar.Id, await Answered(writing, one ? apart?.Remote ?? row.Remote : row.Remote, one ? seen : null, limit));
                if (one || series.Main is null) return true;
                seriesAnswered = true;
                // The edited occurrences have answers of their own. Past occurrences keep their answers.
                var now = Instant.FromDateTimeOffset(options.Clock.GetUtcNow());
                var incomplete = false;
                foreach (var time in changed.Where(time => time.Read.Changed.Any(each => !each.Cancelled
                    && each.Guests.Any(guest => guest.Self && guest.Answer != answer) && each.End.ToInstant(viewer) > now)))
                {
                    limit.ThrowIfCancellationRequested();
                    try { index.Keep(calendar.Id, await Answered(writing, time.Remote, null, limit)); }
                    catch (LibraryException error) when (error.Code == "not_found")
                    {
                        // A removed occurrence has no separate answer to update.
                    }
                    catch (LibraryException error)
                    {
                        incomplete = true;
                        logger.LogWarning(error, "One time of a repeating event couldn't be answered with the rest of it");
                    }
                }
                if (incomplete) throw new LibraryException("Some occurrences couldn’t be updated.", "calendar_unreachable");
                return true;
            });
        }
        catch (LibraryException error) when (seriesAnswered)
        {
            logger.LogWarning(error, "An invitation answer was only partially applied");
            throw new LibraryException("Your answer was saved for the series, but some occurrences couldn’t be updated. Try again to finish.", "calendar_unreachable");
        }
        finally
        {
            engine.Changed(userId);
            engine.Poke(account.Id);
        }
        return engine.ReaderFor(userId).Event(id, zone);

        async Task<RemoteEvent> Answered(CalendarWriting writing, string remote, Happening? only, CancellationToken limit)
        {
            for (var tries = 0; tries < 3; tries++)
            {
                if (await writing.ReadAsync(calendar.Remote, remote, limit) is not { } now)
                {
                    index.Drop(calendar.Id, remote);
                    throw CalendarReader.Missing();
                }
                // The one time itself, where it's kept as an event of its own: it can be at another time than the rest say.
                if (only?.Original is { } which && now.Series is null && await writing.TimeAsync(calendar.Remote, now, which, limit) is { } time) now = time;
                var read = CalendarReading.Read(now.Format, now.Body, own, calendar.Zone);
                var there = only?.Original is { } at && now.Series is null && read is not null ? CalendarRepeats.Find(read, at, viewer) : null;
                if (read is null || !Same(read, there))
                {
                    index.Keep(calendar.Id, now);
                    throw Changed();
                }
                // Retrying after a partial update must not notify the organizer again for answers already saved: all of them
                // that are in this, which over CalDAV is every time of it that's kept apart as well.
                if (only is null && read.All.Where(part => ReferenceEquals(part, read.Main) || (!part.Cancelled && part.End.ToInstant(viewer) > Instant.FromDateTimeOffset(options.Clock.GetUtcNow())))
                        .SelectMany(part => part.Guests).Where(guest => guest.Self).ToList() is { Count: > 0 } mine && mine.All(guest => guest.Answer == answer))
                    return now;
                if (await writing.AnswerAsync(calendar.Remote, now, own, answer, there, there is not null && !ReferenceEquals(there.Event, read.Main), limit) is { } kept)
                    return kept;
            }
            throw new LibraryException("This event is being changed. Try again in a moment.", "calendar_unreachable");

            // When it is, as far as the person knew: that's what they were answering.
            bool Same(ReadSeries read, Happening? there)
            {
                if (only is not null) return At(read, there) is { } time && time.From == only.From && time.To == only.To;
                var was = remote == row.Remote ? row.Read.All.First() : changed.First(time => time.Remote == remote).Read.All.First();
                var now = read.All.First();
                return !now.Cancelled && now.Start.ToInstant(viewer) == was.Start.ToInstant(viewer) && now.End.ToInstant(viewer) == was.End.ToInstant(viewer)
                    && now.Rules.SequenceEqual(was.Rules);
            }

            (Instant From, Instant To)? At(ReadSeries read, Happening? there) => there is not null
                ? (there.From, there.To)
                : read.Changed.FirstOrDefault(each => !each.Cancelled) is { } alone ? (alone.Start.ToInstant(viewer), alone.End.ToInstant(viewer)) : null;
        }
    }

    private static LibraryException Changed() => new("This event has changed. Look at it again, then answer.", "stale");
}
