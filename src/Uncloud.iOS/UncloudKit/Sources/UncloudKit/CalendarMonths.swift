import Foundation

/// The schedule as it's been read, a month at a time. When something changes every month is kept, to be shown while it's
/// read again, but none is taken over one read since: not by an answer that comes late, nor for an event that's in both.
public struct CalendarMonths: Sendable {
    public enum Coverage: Hashable, Sendable {
        case loading, failed, partial, complete
    }

    private struct Month: Sendable {
        let schedule: CalendarSchedule
        /// Which change it was asked for after.
        let asked: Int
    }

    private var months: [CalendarDay: Month] = [:]
    private var failed: Set<CalendarDay> = []
    /// Goes up with each change. A month is asked for at one, and says so when it's taken.
    public private(set) var epoch = 0
    /// What was asked for before this isn't wanted at all.
    private var oldest = 0

    public init() {}

    /// Whether a month, by its first day, has been read since anything last changed.
    public func isCurrent(_ month: CalendarDay) -> Bool { months[month]?.asked == epoch }

    public func coverage(of month: CalendarDay) -> Coverage {
        if failed.contains(month) { return .failed }
        if months[month]?.schedule.truncated == true { return .partial }
        return isCurrent(month) ? .complete : .loading
    }

    /// Something has changed, so every month is to be read again.
    public mutating func changed() {
        epoch += 1
        failed.removeAll()
    }

    /// None of it is to be shown any more, nor anything still on its way.
    public mutating func clear() {
        changed()
        oldest = epoch
        months = [:]
    }

    /// Takes a month that was asked for at `asked`. One asked for before a change is still better than nothing, or than
    /// one older, so it's shown until it has been read again.
    public mutating func take(_ schedule: CalendarSchedule, for month: CalendarDay, asked: Int) {
        guard asked >= max(oldest, months[month]?.asked ?? 0) else { return }
        months[month] = Month(schedule: schedule, asked: asked)
        if asked == epoch { failed.remove(month) }
    }

    public mutating func fail(_ month: CalendarDay, asked: Int) {
        guard asked == epoch, !isCurrent(month) else { return }
        failed.insert(month)
    }

    /// Everything there is, where it falls somewhere, each event once, in the host's order.
    public func placed(in zone: TimeZone) -> [PlacedEvent] {
        var seen = Set<String>()
        var kept: [CalendarDay: [PlacedEvent]] = [:]
        // The newest first, so an event that's in several months is as the newest has it.
        for (day, month) in months.sorted(by: { ($1.value.asked, $0.key) < ($0.value.asked, $1.key) }) {
            let newer = months.filter { $0.value.asked > month.asked && !$0.value.schedule.truncated }.keys
            kept[day] = month.schedule.events.filter { seen.insert($0.id).inserted }.map { PlacedEvent($0, in: zone) }
                // Missing from a complete month read since, it's been deleted, or is some other time now.
                .filter { event in !newer.contains { event.isIn(month: $0) } }
        }
        return kept.keys.sorted().flatMap { kept[$0]! }
    }
}

extension PlacedEvent {
    func isIn(month: CalendarDay) -> Bool { first < month.month(adding: 1) && month <= last }
}
