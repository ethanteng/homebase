using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Mail;
using Microsoft.Extensions.Logging;
using MimeKit;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>Somebody invited, as a page says: somebody at home by who they are here, or anybody else by their address.</summary>
public sealed record GuestDraft(string? Email = null, string? User = null, string? Name = null);

/// <summary>Somebody who can be invited, as they're offered while their name is typed.</summary>
/// <param name="User">For somebody at home, who they are here; they're invited in Uncloud rather than by email.</param>
public sealed record GuestOffer(string? Name, string? Email, string? User);

/// <summary>An address invitations can be sent from: one of the person's mail accounts, or an alias of one that works.</summary>
public sealed record GuestSender(string Address, string? Name);

/// <summary>
/// Guests of events of people's own calendars (docs/calendar.md, Guests). Somebody at home has the event in their own
/// calendar, to answer there; anybody else is emailed it from the person's own Mail account, and their mail app's answer
/// comes back in the person's mail. Either way, what each has answered is in the event.
/// </summary>
public sealed class OwnGuests(UserStore users, CalendarPeople people, MailPeople mailPeople, CalendarPreferences preferences, CalendarEngine engine,
    MailEngine mail, CalendarPost post, CalendarOptions options, ILogger<OwnGuests> logger)
{
    /// <summary>The most an event can have, besides the person.</summary>
    public const int Most = 100;

    private Instant Now => Instant.FromDateTimeOffset(options.Clock.GetUtcNow());

    /// <summary>Who to offer while a name is typed: people at home whose calendar is on, then people from the person's mail.</summary>
    public IReadOnlyList<GuestOffer> Offer(string userId, string? typed, int limit = 8)
    {
        var words = (typed ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var on = people.On();
        var home = users.List().Where(person => person.Id != userId && person.IsActive && on.Contains(person.Id)
                && words.All(word => $"{person.DisplayName} {person.Username}".ToLowerInvariant().Split(' ', '.', '-', '_').Any(part => part.StartsWith(word, StringComparison.Ordinal))))
            .Select(person => new GuestOffer(person.DisplayName, null, person.Id)).Take(limit).ToList();
        if (home.Count >= limit || Senders(userId).Count == 0) return home;
        var own = Senders(userId).Select(sender => sender.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. home, .. mail.ReaderFor(userId).People(typed, own, limit - home.Count).Select(person => new GuestOffer(person.Name, person.Address, null))];
    }

    /// <summary>Where invitations can be sent from, the person's first account's own address first. None for somebody without Mail.</summary>
    public IReadOnlyList<GuestSender> Senders(string userId) =>
        mailPeople.IsOn(userId) ? [.. mail.Senders(userId).Select(each => new GuestSender(each.Address, each.Name))] : [];

    /// <summary>
    /// Who's said to be invited, checked: somebody at home whose calendar is on, or a real address, each once and never the
    /// person; and the person as their organizer, sending from where they said, or from where they did, or from their first
    /// account. Null for what isn't said, and changes nothing.
    /// </summary>
    internal (IReadOnlyList<CalendarGuest>? Guests, CalendarGuest? Organizer) Read(string userId, IReadOnlyList<GuestDraft>? said, string? from,
        CalendarGuest? had)
    {
        if (said is null && from is null) return (null, null);
        var senders = Senders(userId);
        var own = senders.Select(sender => sender.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<CalendarGuest>? guests = null;
        if (said is not null)
        {
            if (said.Count > Most) throw Invalid($"Invite at most {Most} people at once.");
            guests = [];
            foreach (var guest in said)
            {
                var name = guest.Name?.Trim() is { Length: > 0 and <= 200 } given ? given : null;
                CalendarGuest made;
                if (guest.User is { } user)
                {
                    if (user == userId) continue;
                    if (users.Find(user) is not { IsActive: true } person || !people.IsOn(user)) throw Invalid("Somebody you invited doesn’t have Calendar any more.");
                    made = new CalendarGuest(person.DisplayName, null, CalendarAnswers.None, false, false, false) { User = user };
                }
                else
                {
                    if (!MailboxAddress.TryParse(guest.Email?.Trim() ?? "", out var mailbox) || !mailbox.Address.Contains('@') || mailbox.Address.Length > 254
                        || mailbox.Address.Any(letter => char.IsControl(letter) || char.IsWhiteSpace(letter)))
                        throw Invalid($"“{guest.Email?.Trim()}” isn’t an email address.");
                    if (own.Contains(mailbox.Address)) continue;
                    made = new CalendarGuest(name ?? (string.IsNullOrWhiteSpace(mailbox.Name) ? null : mailbox.Name.Trim()), mailbox.Address, CalendarAnswers.None, false, false, false);
                }
                if (!guests.Any(made.Is)) guests.Add(made);
            }
        }
        // Where Uncloud sent them from before, while that's still connected: an address that came with an event from somewhere
        // else isn't that, and one that's gone can't send any more.
        var before = had?.User is not null && had.Email is { } was && own.Contains(was) ? was : null;
        var address = from?.Trim() is { Length: > 0 } asked ? asked : before ?? senders.FirstOrDefault()?.Address;
        if (address is not null && !own.Contains(address)) throw Invalid($"You can’t send invitations from {address}.");
        if (address is null && (guests ?? []).Any(guest => guest.User is null)) throw Invalid("To invite people by email, connect an email account.");
        var me = users.Find(userId);
        return (guests, new CalendarGuest(me?.DisplayName, address, CalendarAnswers.Accepted, true, true, false) { User = userId });
    }

    /// <summary>
    /// An event as it's to be kept when its guests are to hear it's changed: one later than what they had, which their
    /// calendars go by. Nothing they'd see changed, it's as it was.
    /// </summary>
    internal static ReadSeries Newer(ReadSeries? was, ReadSeries now)
    {
        // Somebody added or taken off isn't news to the rest, but it's a newer version for whoever it's sent to: one taken off and
        // invited again would have their invitation be older than their being told it was off.
        if (was is null || !was.All.Any(part => part.Guests.Count > 0) && !now.All.Any(part => part.Guests.Count > 0)
            || (Seen(was) == Seen(now) && Who(was) == Who(now))) return now;
        var next = was.All.Max(part => part.Sequence) + 1;
        return new ReadSeries(now.Main is null ? null : now.Main with { Sequence = next }, [.. now.Changed.Select(part => part with { Sequence = next })]);
    }

    /// <summary>
    /// What a guest sees of an event that's told them when it changes: not who else is invited, which is for those who are or
    /// aren't any more to hear, nor what anybody has answered, nor the person's own reminders, nor whether it's busy for them.
    /// </summary>
    private static string Seen(ReadSeries series) => JsonSerializer.Serialize(series.All.Select(part => new
    {
        part.Title, part.Location, part.Notes, part.Start, part.End, part.Original, part.Rules, part.Also, part.Except, part.Cancelled,
    }));

    /// <summary>Who's invited, whatever they've answered.</summary>
    private static string Who(ReadSeries series) =>
        string.Join(' ', series.All.SelectMany(part => part.Guests).Select(guest => guest.User ?? guest.Email?.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));

    /// <summary>
    /// Writes what an event's guests are sent now it's been changed, to go once it's kept: those just invited are invited,
    /// those no longer are told it's off for them, and the rest that it's changed, when that's what the person wants. It's
    /// only of what was or is still to come: nobody's told of what had been. Says who at home has a copy of it to see to then.
    /// </summary>
    /// <param name="was">As it was; null for a new one.</param>
    /// <param name="now">As it is; null once it's gone.</param>
    /// <param name="knew">
    /// For a new one that's the rest of another, what that was: those it had invited have it already, under another name, and are
    /// told of it as of a change.
    /// </param>
    internal IReadOnlySet<string> Tell(CalendarIndex index, string userId, string remote, ReadSeries? was, ReadSeries? now, bool tell, ReadSeries? knew = null)
    {
        // Only of what the person invited people to from here: an event kept from another calendar had its guests invited from
        // there, by another name for it, and anything sent from here would be another event to them; and a copy of somebody
        // else's at home is theirs to tell of.
        if (!Organizes(was, userId) && !Organizes(now, userId)) return new HashSet<string>(StringComparer.Ordinal);
        var home = (was?.All ?? []).Concat(now?.All ?? []).SelectMany(part => part.Guests).Where(guest => !guest.Organizer && guest.User is not null)
            .Select(guest => guest.User!).ToHashSet(StringComparer.Ordinal);
        var who = users.Find(userId)?.DisplayName ?? "Somebody";
        static List<CalendarGuest> Emailed(ReadSeries? series) => [.. (series?.All ?? []).SelectMany(part => part.Guests)
            .Where(guest => guest is { Organizer: false, Self: false, User: null, Email: not null }).DistinctBy(guest => guest.Email!.ToLowerInvariant())];
        var (before, after, had) = (Emailed(was), Emailed(now), Emailed(knew));
        var (wasComing, isComing) = (was is not null && Upcoming(was), now is not null && Upcoming(now));
        var posted = false;
        // Where each address it was or is sent from sends from now: what's off for somebody went from where it was, and what's
        // new from where it is.
        var sending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Post(CalendarGuest guest, ReadSeries series, string method, CalendarLetters.Kind kind)
        {
            if (series.All.SelectMany(part => part.Guests).FirstOrDefault(each => each.Organizer)?.Email is not { } stored) return;
            if (!sending.TryGetValue(stored, out var sender)) sending[stored] = sender = Sending(userId, stored);
            series = From(series, sender);
            index.Post(remote, guest.Email!, guest.Name, method, sender, CalendarLetters.Words(kind, who, series), CalendarIcs.Invitation(remote, series, method, options.Clock.GetUtcNow()), Now);
            posted = true;
        }
        if (now is null)
        {
            index.Unpost(remote);
            if (wasComing) foreach (var guest in before) Post(guest, Off(was!, null), "CANCEL", CalendarLetters.Kind.Cancelled);
        }
        else
        {
            if (wasComing)
                foreach (var gone in before.Where(guest => !after.Any(guest.Is))) Post(gone, Off(was!, gone), "CANCEL", CalendarLetters.Kind.Cancelled);
            foreach (var guest in after)
            {
                if (had.Any(guest.Is)) { if (tell && isComing) Post(guest, now, "REQUEST", CalendarLetters.Kind.Changed); }
                else if (!before.Any(guest.Is)) { if (isComing) Post(guest, now, "REQUEST", CalendarLetters.Kind.New); }
                // One that was still to come and isn't now, such as what's left of a repeating one before the rest is changed, is
                // told it's ended, or it goes on for them.
                else if (tell && (isComing || wasComing) && Seen(was!) != Seen(now)) Post(guest, now, "REQUEST", CalendarLetters.Kind.Changed);
            }
        }
        // Once it's there to be read: before, there'd be nothing to send.
        if (posted) index.Afterwards(() => post.Poke(userId));
        return home;
    }

    /// <summary>
    /// Emails whoever booked a meeting into the person's own calendar, and whoever they invited, from the person's own Mail,
    /// as a provider's invitation would: that it's booked, that it's moved, or that it's off. Its notes have their own link
    /// to it, to change or cancel it there, as the booking wrote them.
    /// </summary>
    /// <param name="title">What it's called for them: what it is, and who with.</param>
    /// <param name="was">For one that's off, as it was, since it's gone from the calendar by then.</param>
    /// <param name="zone">The meeting type's time zone, which its times were offered in and are said in.</param>
    internal void Booked(CalendarIndex index, string userId, string from, string remote, string title, string zone, CalendarLetters.Kind kind, ReadSeries? was)
    {
        if ((was ?? index.Event(index.Own().Id, remote)?.Read) is not { Main: { } main } series) return;
        from = Sending(userId, from);
        var me = users.Find(userId);
        var organizer = new CalendarGuest(me?.DisplayName, from, CalendarAnswers.Accepted, true, false, false);
        var guests = main.Guests.Where(guest => guest is { Organizer: false, Email: not null }).ToList();
        EventTime There(EventTime time) => time.Day || CalendarZones.Find(zone) is null ? time : EventTime.From(time.ToInstant(DateTimeZone.Utc), zone, DateTimeZone.Utc);
        var theirs = new ReadSeries(main with { Title = title, Start = There(main.Start), End = There(main.End), Guests = [organizer, .. guests], Reminders = [] }, []);
        if (kind == CalendarLetters.Kind.Cancelled) theirs = Off(theirs, null);
        var method = kind == CalendarLetters.Kind.Cancelled ? "CANCEL" : "REQUEST";
        foreach (var guest in guests)
            index.Post(remote, guest.Email!, guest.Name, method, from, CalendarLetters.Words(kind, me?.DisplayName ?? "Somebody", theirs, booked: true),
                CalendarIcs.Invitation(remote, theirs, method, options.Clock.GetUtcNow()), Now);
        if (guests.Count > 0) index.Afterwards(() => post.Poke(userId));
    }

    /// <summary>The event as somebody's told it's off: all of it, called off, for them alone or for everybody.</summary>
    private static ReadSeries Off(ReadSeries series, CalendarGuest? only)
    {
        var next = series.All.Max(part => part.Sequence) + 1;
        ReadEvent Called(ReadEvent part) => part with
        {
            Cancelled = true, Sequence = next,
            Guests = only is null ? part.Guests : [.. part.Guests.Where(guest => guest.Organizer || guest.Is(only))],
        };
        return new ReadSeries(series.Main is null ? null : Called(series.Main), [.. series.Changed.Select(Called)]);
    }

    /// <summary>
    /// Where what's sent goes from: where it went from before, while that's still connected, or else the first address there
    /// is; with none, still that, so its guests are said not to have been sent it.
    /// </summary>
    private string Sending(string userId, string stored)
    {
        var senders = Senders(userId);
        return senders.Any(sender => sender.Address.Equals(stored, StringComparison.OrdinalIgnoreCase)) ? stored : senders.FirstOrDefault()?.Address ?? stored;
    }

    /// <summary>The event as it's sent from an address: the person, its organizer, at that.</summary>
    private static ReadSeries From(ReadSeries series, string sender)
    {
        ReadEvent At(ReadEvent part) => part with { Guests = [.. part.Guests.Select(guest => guest.Organizer ? guest with { Email = sender } : guest)] };
        return new ReadSeries(series.Main is null ? null : At(series.Main), [.. series.Changed.Select(At)]);
    }

    /// <summary>Whether the person invited its guests, from here.</summary>
    private static bool Organizes(ReadSeries? series, string userId) =>
        series?.All.SelectMany(part => part.Guests).FirstOrDefault(guest => guest.Organizer) is { } organizer && organizer.User == userId;

    /// <summary>Whether whoever's event it is is here, with Calendar, to be invited by and answered.</summary>
    private bool IsHere(string userId) => users.Find(userId) is { IsActive: true } && people.IsOn(userId) && engine.StoreFor(userId).Exists;

    /// <summary>Whether any of it is still to come.</summary>
    private bool Upcoming(ReadSeries series)
    {
        try { return CalendarRepeats.Between(series, Now, Instant.FromUtc(CalendarRepeats.LastYear, 1, 1, 0, 0), DateTimeZone.Utc).Any(); }
        catch (Exception error) when (error is ArgumentException or OverflowException) { return false; }
    }

    /// <summary>
    /// Keeps the copies of an organizer's event in the calendars of whoever at home is invited to it, as it is now, each
    /// with what they've answered and their own reminders; and takes it from those of anybody who no longer is.
    /// </summary>
    internal void Home(string organizerId, string remote, IReadOnlySet<string> them)
    {
        if (them.Count == 0) return;
        // One at a time for each event, from reading the organizer's to writing the copies, so one read before a change can't be
        // written after it. An organizer who isn't here has nobody to answer, so theirs go.
        lock (Homing(remote))
        {
            ReadSeries? series = null;
            if (IsHere(organizerId))
                using (var index = engine.StoreFor(organizerId).Open()) series = index.Event(index.Own().Id, remote)?.Read;
            foreach (var user in them) HomeFor(organizerId, remote, series, user);
        }
    }

    private readonly object[] _homing = [.. Enumerable.Range(0, 64).Select(_ => new object())];

    private object Homing(string remote) => _homing[(int)((uint)StringComparer.Ordinal.GetHashCode(remote) % (uint)_homing.Length)];

    private void HomeFor(string organizerId, string remote, ReadSeries? series, string user)
    {
        var now = options.Clock.GetUtcNow();
        try
        {
            // Somebody who isn't here can't be written for; somebody whose Calendar is off still has a copy that may have to go.
            if (users.Find(user) is not { } person) return;
            var on = person.IsActive && people.IsOn(user);
            var invited = series is not null && series.All.Any(part => part.Guests.Any(guest => guest.User == user && !guest.Organizer));
            if (invited ? !on : !engine.StoreFor(user).Exists) return;
            using var index = engine.StoreFor(user).Open();
            var own = index.Own();
            var there = index.Event(own.Id, remote)?.Read;
            // Only ever the organizer's: anything else of this name in their calendar is theirs.
            if (there is not null && there.All.FirstOrDefault()?.Inviter != organizerId) return;
            if (!invited)
            {
                if (there is null) return;
                index.Drop(own.Id, remote);
            }
            else
            {
                var usual = preferences.Reminders(user);
                ReadEvent Theirs(ReadEvent part)
                {
                    var had = there?.All.FirstOrDefault(each => Equals(each.Original, part.Original));
                    var previous = had ?? there?.Main;
                    return part with
                    {
                        Inviter = organizerId,
                        Guests = [.. part.Guests.Select(guest => guest with { Self = guest.User == user && !guest.Organizer })],
                        // The invitee has a read-only event with the usual busy default, independent of the organizer.
                        Busy = true,
                        Reminders = previous is null ? Reminding.For(part.Start.Day, false, usual)
                            : Reminding.For(part.Start.Day, previous.Start.Day, previous.Reminders),
                        Saved = had is not null && had.Start == part.Start ? had.Saved : now.ToUnixTimeSeconds(),
                    };
                }
                var copy = new ReadSeries(series!.Main is null ? null : Theirs(series.Main), [.. series.Changed.Select(Theirs)]);
                // As it is already, it's left: the host starting goes over every copy.
                if (there is not null && CalendarIcs.Own(remote, there, now) == CalendarIcs.Own(remote, copy, now)) return;
                index.Keep(own.Id, new RemoteEvent(remote, OwnWriting.NewTag(), CalendarReading.Ics, CalendarIcs.Own(remote, copy, now)));
            }
            engine.Changed(user);
        }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogWarning(error, "Couldn't keep somebody's copy of an event they're invited to");
        }
    }

    /// <summary>
    /// Takes from everybody's calendar the copies there's no longer anybody to keep: those of somebody who's gone, or whose
    /// Calendar is off, or of an event that's gone, or that they're no longer invited to. As the host starts, and as people go.
    /// </summary>
    public void TidySoon()
    {
        lock (_tidyLock)
        {
            _tidyAgain = true;
            if (_tidying) return;
            _tidying = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                lock (_tidyLock)
                {
                    if (!_tidyAgain)
                    {
                        _tidying = false;
                        return;
                    }
                    _tidyAgain = false;
                }
                try { Tidy(); }
                catch (Exception error) { logger.LogWarning(error, "Couldn't tidy copies of events people were invited to"); }
            }
        });
    }

    private readonly object _tidyLock = new();
    private bool _tidying, _tidyAgain;

    /// <summary>The same, at once.</summary>
    internal void Tidy()
    {
        foreach (var person in people.On())
        {
            try
            {
                if (!engine.StoreFor(person).Exists) continue;
                List<(string Remote, string? Inviter)> copies;
                using (var index = engine.StoreFor(person).Open())
                    copies = [.. index.Copies().Select(row => (row.Remote, row.Read.All.FirstOrDefault()?.Inviter))];
                foreach (var (remote, inviter) in copies)
                    lock (Homing(remote))
                    {
                        // Not a copy after all, but the person's own, which says so in its words.
                        if (inviter is null) continue;
                        ReadSeries? series = null;
                        if (IsHere(inviter))
                            using (var index = engine.StoreFor(inviter).Open()) series = index.Event(index.Own().Id, remote)?.Read;
                        if (series is not null && series.All.Any(part => part.Guests.Any(guest => guest.User == person && !guest.Organizer))) continue;
                        using var mine = engine.StoreFor(person).Open();
                        var own = mine.Own();
                        if (mine.Event(own.Id, remote)?.Read.All.FirstOrDefault()?.Inviter != inviter) continue;
                        mine.Drop(own.Id, remote);
                        engine.Changed(person);
                    }
            }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                logger.LogWarning(error, "Couldn't tidy somebody's copies of events they were invited to");
            }
        }
        // And what each has invited people at home to is in their calendars as it is now: somebody back, or back with Calendar,
        // has theirs again, and whoever couldn't be written for meanwhile is.
        foreach (var person in people.On())
        {
            try
            {
                if (!IsHere(person)) continue;
                List<(string Remote, IReadOnlySet<string> Them)> inviting;
                using (var index = engine.StoreFor(person).Open())
                    inviting = [.. index.Inviting().Where(row => Organizes(row.Read, person)).Select(row => (row.Remote, (IReadOnlySet<string>)row.Read.All
                        .SelectMany(part => part.Guests).Where(guest => !guest.Organizer && guest.User is not null).Select(guest => guest.User!)
                        .ToHashSet(StringComparer.Ordinal)))];
                foreach (var (remote, them) in inviting) Home(person, remote, them);
            }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                logger.LogWarning(error, "Couldn't see to the copies of somebody's events at home");
            }
        }
    }

    /// <summary>
    /// Answers an invitation from somebody at home, for the person: in the organizer's event, which every guest's copy
    /// follows. It's to all of it, as a calendar's own answer to a repeating event is unless it says otherwise.
    /// </summary>
    internal CalendarEventWhole Answer(string userId, string id, string answer, string? zone)
    {
        var viewer = CalendarReader.Viewer(zone);
        string remote, organizerId;
        using (var index = engine.StoreFor(userId).Open())
        {
            var (row, series, _) = CalendarReader.Find(index, id, viewer);
            if (row.Calendar != index.Own().Id || series.All.FirstOrDefault()?.Inviter is not { } inviter) throw Invalid("This event can’t be answered from here.");
            (remote, organizerId) = (row.Remote, inviter);
        }
        // Somebody who's gone, or whose Calendar is off, has nobody to answer: their copies go.
        if (!IsHere(organizerId))
        {
            TidySoon();
            throw Invalid("Whoever invited you can’t be answered any more.");
        }
        IReadOnlySet<string> them;
        using (var index = engine.StoreFor(organizerId).Open())
        {
            them = index.Together(() =>
            {
                var own = index.Own();
                if (index.Event(own.Id, remote)?.Read is not { } series) throw CalendarReader.Missing();
                if (!series.All.Any(part => part.Guests.Any(guest => guest.User == userId && !guest.Organizer))) throw Invalid("You aren’t invited to this any more.");
                var now = Now.ToUnixTimeSeconds();
                ReadEvent Answered(ReadEvent part) => part with
                {
                    Guests = [.. part.Guests.Select(guest => guest.User == userId && !guest.Organizer ? guest with { Answer = answer, Answered = now } : guest)],
                };
                Keep(index, own, remote, new ReadSeries(series.Main is null ? null : Answered(series.Main), [.. series.Changed.Select(Answered)]));
                return (IReadOnlySet<string>)series.All.SelectMany(part => part.Guests).Where(guest => guest.User is not null && !guest.Organizer)
                    .Select(guest => guest.User!).ToHashSet(StringComparer.Ordinal);
            });
        }
        engine.Changed(organizerId);
        Home(organizerId, remote, them);
        return engine.ReaderFor(userId).Event(id, zone);
    }

    /// <summary>
    /// Hears an answer that came in the person's mail, to an event of theirs that they invited its sender to. Only from the
    /// guest themself, by the address they were invited at, and only one newer than what they last answered.
    /// </summary>
    public void Replied(string userId, string calendar, string? from)
    {
        if (from is null) return;
        try
        {
            var answers = new List<(string Uid, string Answer, Instant At, EventTime? Original)>();
            var read = Ical.Net.Calendar.Load(calendar);
            if (read is null || !string.Equals(read.Method, "REPLY", StringComparison.OrdinalIgnoreCase)) return;
            foreach (var each in read.Events)
                foreach (var attendee in each.Attendees)
                {
                    var address = attendee.Value?.OriginalString is { } value && value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                        ? Uri.UnescapeDataString(value[7..]).Trim() : null;
                    if (address is null || !address.Equals(from, StringComparison.OrdinalIgnoreCase) || each.Uid is not { Length: > 0 } uid) continue;
                    var answer = CalendarAnswers.Of(attendee.ParticipationStatus);
                    if (answer == CalendarAnswers.None) continue;
                    var at = each.DtStamp is { } stamp ? Instant.FromDateTimeUtc(DateTime.SpecifyKind(stamp.AsUtc, DateTimeKind.Utc)) : Now;
                    answers.Add((uid, answer, at, each.RecurrenceIdentifier?.StartTime is { } original
                        ? new EventTime(DateTime.SpecifyKind(original.Value, DateTimeKind.Unspecified), !original.HasTime, original.IsUtc ? CalendarZones.Utc : CalendarZones.Named(original.TzId))
                        : null));
                }
            if (answers.Count == 0 || !engine.StoreFor(userId).Exists) return;
            var heard = new List<(string Remote, IReadOnlySet<string> Them)>();
            using (var index = engine.StoreFor(userId).Open())
                index.Together(() =>
                {
                    var own = index.Own();
                    foreach (var group in answers.GroupBy(each => each.Uid))
                    {
                        // Uncloud names each of the person's own events by its UID.
                        if (!CalendarAccount.IsId(group.Key) || index.Event(own.Id, group.Key)?.Read is not { } series) continue;
                        if (series.All.FirstOrDefault()?.Inviter is not null) continue;
                        var changed = false;
                        ReadEvent Answered(ReadEvent part)
                        {
                            if (part.Cancelled) return part;
                            // None for this part, such as all of it when only one time of it was answered: nothing.
                            var said = group.Where(each => each.Original is null || (part.Original is { } original && Same(original, each.Original)))
                                .OrderByDescending(each => each.At).FirstOrDefault();
                            if (said.Uid is null || (part.Original is null && said.Original is not null)) return part;
                            return part with
                            {
                                Guests = [.. part.Guests.Select(guest =>
                                {
                                    if (guest.Organizer || guest.User is not null || !string.Equals(guest.Email, from, StringComparison.OrdinalIgnoreCase)
                                        || said.At.ToUnixTimeSeconds() < guest.Answered) return guest;
                                    // The same again is newer all the same, so one from before it that comes later doesn't change it back.
                                    if (guest.Answer == said.Answer && guest.Answered == said.At.ToUnixTimeSeconds()) return guest;
                                    changed = true;
                                    return guest with { Answer = said.Answer, Answered = said.At.ToUnixTimeSeconds() };
                                })],
                            };
                        }
                        var main = series.Main is null ? null : Answered(series.Main);
                        var overrides = series.Changed.Select(Answered).ToList();
                        if (series.Main is { Repeats: true } master)
                            foreach (var original in group.Select(each => each.Original).OfType<EventTime>())
                            {
                                if (original.Day != master.Start.Day || overrides.Any(part => part.Original is { } was && Same(original, was))) continue;
                                if (CalendarRepeats.Find(series, original, DateTimeZone.Utc) is not { Original: { } occurrence } seen) continue;
                                var one = master with { Start = seen.Start, End = seen.End, Original = occurrence, Rules = [], Also = [], Except = [] };
                                var answered = Answered(one);
                                if (!answered.Guests.SequenceEqual(one.Guests)) overrides.Add(answered);
                            }
                        if (!changed) continue;
                        Keep(index, own, group.Key, new ReadSeries(main, overrides));
                        heard.Add((group.Key, series.All.SelectMany(part => part.Guests).Where(guest => guest.User is not null && !guest.Organizer)
                            .Select(guest => guest.User!).ToHashSet(StringComparer.Ordinal)));
                    }
                });
            if (heard.Count == 0) return;
            engine.Changed(userId);
            foreach (var (remote, them) in heard) Home(userId, remote, them);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        {
            logger.LogInformation(error, "An answer to an invitation couldn't be read");
        }
    }

    private void Keep(CalendarIndex index, StoredCalendar own, string remote, ReadSeries series) =>
        index.Keep(own.Id, new RemoteEvent(remote, OwnWriting.NewTag(), CalendarReading.Ics, CalendarIcs.Own(remote, series, options.Clock.GetUtcNow())));

    private static bool Same(EventTime one, EventTime other) => one.Day == other.Day &&
        (one.Day ? one.At.Date == other.At.Date
            : one.Zone is null || other.Zone is null ? one.At == other.At : one.ToInstant(DateTimeZone.Utc) == other.ToInstant(DateTimeZone.Utc));

    private static LibraryException Invalid(string why) => new(why, "invalid");
}
