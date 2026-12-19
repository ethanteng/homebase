using Homebase.Core.Calendar;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;
using NodaTime;
using NodaTime.Text;

namespace Homebase.Core.Notes;

/// <summary>A time to remind somebody of a to-do, which is its own.</summary>
/// <param name="At">When, in UTC, for where the person is.</param>
/// <param name="Where">The list or the note it's in, by name, or null for one in no list.</param>
public sealed record TodoReminder(Todo Todo, string At, string? Where);

/// <summary>What there is to remind somebody of now and for a little while on, as for events.</summary>
/// <param name="Now">What the time is here, for a page whose own clock is wrong.</param>
public sealed record TodoRemindersDue(string Now, IReadOnlyList<TodoReminder> Reminders);

/// <summary>
/// Being reminded of to-dos (docs/notes.md, Reminders): one with a time, at that time, until it's done, has been seen, or
/// its day is over. One with only a day reminds nobody.
/// </summary>
public sealed partial class NotesService
{
    private static readonly Duration Ahead = Duration.FromHours(1);

    /// <param name="zone">Where the person is, since a to-do's time is by the clock there.</param>
    /// <param name="days">How many days ahead, for a phone to remind of on its own; none for the next hour.</param>
    public Task<TodoRemindersDue> RemindersAsync(string? zone, int? days, CancellationToken cancellationToken)
    {
        if (days is < 1 or > CalendarReader.MostDaysAhead)
            throw new LibraryException($"Ask for reminders up to {CalendarReader.MostDaysAhead} days ahead.", "invalid");
        var viewer = CalendarReader.Viewer(zone);
        var now = Instant.FromDateTimeOffset(_library.Clock.GetUtcNow());
        var last = now + (days is { } ahead ? Duration.FromDays(ahead) : Ahead);
        var today = now.InZone(viewer).Date;
        return _index.AskAsync((connection, _) =>
        {
            // What's of days gone by everywhere has nothing more to say.
            Sql.Run(connection, null, "DELETE FROM todo_reminders WHERE day < $day", ("$day", TaskLines.Text(today.PlusDays(-3).ToDateOnly())));
            var known = Sql.Rows(connection, null, "SELECT id, day, time, known, seen FROM todo_reminders",
                    row => (Key: (row.GetString(0), row.GetString(1), row.GetString(2)), Known: row.GetInt64(3), Seen: row.GetInt64(4) != 0))
                .ToDictionary(one => one.Key, one => (one.Known, one.Seen));
            var due = new List<(Instant At, Todo Todo)>();
            foreach (var todo in Timed(connection))
            {
                var day = LocalDate.FromDateOnly(todo.Day!.Value);
                if (day < today) continue;
                var at = viewer.AtLeniently(day + LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(todo.Time!).Value).ToInstant();
                if (at > last) continue;
                // One whose time had gone by when it was given it has nothing to tell whoever did.
                if (known.TryGetValue((todo.Id, TaskLines.Text(todo.Day.Value), todo.Time!), out var one)
                    && (one.Seen || at < Instant.FromUnixTimeMilliseconds(one.Known))) continue;
                due.Add((at, todo));
            }
            return new TodoRemindersDue(InstantPattern.ExtendedIso.Format(now),
                [.. due.OrderBy(one => one.At).Select(one => new TodoReminder(one.Todo, InstantPattern.ExtendedIso.Format(one.At),
                    one.Todo.Note ?? (one.Todo.List is { } list && !IsFirst(list) ? list : null)))]);
        }, cancellationToken);
    }

    /// <summary>Says somebody has seen a to-do's reminder, so it isn't shown again wherever they look.</summary>
    /// <param name="day">The day and time it was for: given another, it has another reminder.</param>
    public Task RemindedAsync(string? id, DateOnly? day, string? time, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(id) || day is not { } on || time is null) throw new LibraryException("Say which reminder has been seen.", "invalid");
        // One that has gone or changed since has nothing more to show.
        return _index.AskAsync((connection, _) => Sql.Run(connection, null,
            "UPDATE todo_reminders SET seen = 1 WHERE id = $id AND day = $day AND time = $time",
            ("$id", id), ("$day", TaskLines.Text(on)), ("$time", time)), cancellationToken);
    }

    /// <summary>Everything still to do that has a time and whose reminder has not been seen.</summary>
    internal Task<IReadOnlyList<Todo>> UnseenTimedAsync(CancellationToken cancellationToken) =>
        _index.AskAsync((connection, _) => Timed(connection, unseen: true), cancellationToken);

    private static IReadOnlyList<Todo> Timed(SqliteConnection connection, bool unseen = false)
    {
        var where = "t.done = 0 AND t.day IS NOT NULL AND t.time IS NOT NULL AND p.archived = 0";
        if (unseen) where += """
             AND NOT EXISTS (SELECT 1 FROM todo_reminders r WHERE r.id = t.id AND r.day = t.day AND r.time = t.time AND r.seen = 1)
            """;
        return [.. Read(connection, where, InPages, null).Select(row => row.Todo)];
    }
}
