import Foundation

// Days and times as the schedule draws them (docs/calendar.md, The schedule), the same way the web app does. A day is
// counted by the calendar rather than by 24 hours, so a change of clocks moves nothing.

/// A day on the calendar, whatever the time zone: "2026-12-14", as the host writes one.
public struct CalendarDay: Hashable, Comparable, Sendable, Codable, CustomStringConvertible {
    /// Days since 1 January 1970.
    public let number: Int

    public init(number: Int) { self.number = number }

    public init(year: Int, month: Int, day: Int) {
        number = Timestamp.daysFromCivil(year, month, day)
    }

    /// Nil for what isn't a day.
    public init?(_ text: some StringProtocol) {
        let parts = text.split(separator: "-", omittingEmptySubsequences: false)
        guard parts.count == 3, parts[0].count == 4, parts[1].count == 2, parts[2].count == 2,
              let year = Int(parts[0]), let month = Int(parts[1]), let day = Int(parts[2]),
              (1...12).contains(month), (1...31).contains(day)
        else { return nil }
        self.init(year: year, month: month, day: day)
        // The 31st of a month with 30 is no day.
        guard civil.month == month else { return nil }
    }

    /// The day it is somewhere at a moment.
    public init(_ date: Date, in zone: TimeZone) {
        let seconds = Int(date.timeIntervalSince1970.rounded(.down)) + zone.secondsFromGMT(for: date)
        number = Int((Double(seconds) / 86_400).rounded(.down))
    }

    public static func today(in zone: TimeZone = .current) -> CalendarDay { CalendarDay(Date(), in: zone) }

    /// Howard Hinnant's `civil_from_days`.
    public var civil: (year: Int, month: Int, day: Int) {
        let z = number + 719_468
        let era = (z >= 0 ? z : z - 146_096) / 146_097
        let dayOfEra = z - era * 146_097
        let yearOfEra = (dayOfEra - dayOfEra / 1460 + dayOfEra / 36_524 - dayOfEra / 146_096) / 365
        let dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100)
        let mp = (5 * dayOfYear + 2) / 153
        let month = mp < 10 ? mp + 3 : mp - 9
        return (yearOfEra + era * 400 + (month <= 2 ? 1 : 0), month, dayOfYear - (153 * mp + 2) / 5 + 1)
    }

    /// 0 for Sunday.
    public var weekday: Int { ((number + 4) % 7 + 7) % 7 }

    public var description: String {
        let civil = civil
        return String(format: "%04d-%02d-%02d", civil.year, civil.month, civil.day)
    }

    /// When it begins somewhere: midnight, or the first moment there is, where the clocks skip that.
    public func start(in zone: TimeZone) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let civil = civil
        let noon = calendar.date(from: DateComponents(year: civil.year, month: civil.month, day: civil.day, hour: 12))!
        return calendar.startOfDay(for: noon)
    }

    public static func < (one: CalendarDay, other: CalendarDay) -> Bool { one.number < other.number }
    public static func + (day: CalendarDay, count: Int) -> CalendarDay { CalendarDay(number: day.number + count) }
    public static func - (day: CalendarDay, count: Int) -> CalendarDay { CalendarDay(number: day.number - count) }
    public static func - (one: CalendarDay, other: CalendarDay) -> Int { one.number - other.number }

    /// The first day of the week it's in, for weeks that start on `first`: 0 for Sunday.
    public func week(startingOn first: Int) -> CalendarDay { self - (weekday - first + 7) % 7 }

    /// The first of the month so many months on.
    public func month(adding count: Int = 0) -> CalendarDay {
        let civil = civil
        let months = civil.year * 12 + civil.month - 1 + count
        return CalendarDay(year: months / 12, month: months % 12 + 1, day: 1)
    }

    /// The days its month's page shows: whole weeks, from the one its first is in to the one its last is in.
    public func monthPage(startingOn first: Int) -> [CalendarDay] {
        let from = month().week(startingOn: first)
        let last = (month(adding: 1) - 1).week(startingOn: first)
        return (0..<(last - from + 7)).map { from + $0 }
    }

    public init(from decoder: any Decoder) throws {
        let text = try decoder.singleValueContainer().decode(String.self)
        guard let day = CalendarDay(text) else {
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "Not a day: \(text)"))
        }
        self = day
    }

    public func encode(to encoder: any Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(description)
    }
}

/// An event where it falls somewhere: the days it touches, and its times by the clock on the wall there.
public struct PlacedEvent: Hashable, Sendable, Identifiable {
    public let event: CalendarEvent
    /// Drawn along the top as a whole day: one that is, or a timed one as long as a day.
    public let whole: Bool
    public let first: CalendarDay
    public let last: CalendarDay
    /// When it starts on its first day, and ends on its last, in minutes from midnight.
    public let starts: Int
    public let ends: Int

    public var id: String { event.id }

    static let day = 24 * 60

    public init(_ event: CalendarEvent, in zone: TimeZone) {
        self.event = event
        switch event.when {
        case .days(let first, let end):
            whole = true
            self.first = first
            last = max(first, end - 1)
            starts = 0
            ends = Self.day
        case .moments(let start, let end):
            whole = end.timeIntervalSince(start) >= Double(Self.day * 60)
            first = CalendarDay(start, in: zone)
            starts = Self.minutes(start, in: zone)
            let over = CalendarDay(end, in: zone)
            let until = Self.minutes(end, in: zone)
            // Over at midnight is over the day before, not a moment into the next.
            if until == 0, over > first {
                last = over - 1
                ends = Self.day
            } else {
                last = over
                ends = until
            }
        }
    }

    public func isOn(_ day: CalendarDay) -> Bool { first <= day && day <= last }

    /// Where it is among a day's events: whole days first, then what began before, then by when it starts.
    func order(on day: CalendarDay) -> Int { whole ? -1 : first < day ? 0 : starts }

    static func minutes(_ date: Date, in zone: TimeZone) -> Int {
        let seconds = Int(date.timeIntervalSince1970.rounded(.down)) + zone.secondsFromGMT(for: date)
        return ((seconds % 86_400 + 86_400) % 86_400) / 60
    }
}

/// A timed event's part of one day, and which of how many columns it's in beside those it overlaps.
public struct CalendarSlot: Hashable, Sendable, Identifiable {
    public let placed: PlacedEvent
    /// In minutes from midnight.
    public let from: Int
    public let to: Int
    public internal(set) var column = 0
    public internal(set) var columns = 1

    public var id: String { placed.id }
}

extension Array where Element == PlacedEvent {
    /// What's on one day, whole days first, then by when it starts.
    public func on(_ day: CalendarDay) -> [PlacedEvent] {
        filter { $0.isOn(day) }.enumerated()
            .sorted { ($0.element.order(on: day), $0.offset) < ($1.element.order(on: day), $1.offset) }
            .map(\.element)
    }

    /// A day's timed events, those that overlap side by side, none drawn shorter than leaves room for its name.
    public func slots(on day: CalendarDay, shortest: Int = 30) -> [CalendarSlot] {
        let whole = PlacedEvent.day
        var slots = filter { !$0.whole && $0.isOn(day) }.map { placed in
            let from = Swift.min(placed.first == day ? placed.starts : 0, whole - shortest)
            // When the clocks go back an event can end, by the wall, before it starts.
            let to = Swift.min(whole, Swift.max(placed.last == day ? placed.ends : whole, from + shortest))
            return CalendarSlot(placed: placed, from: from, to: to)
        }
        slots.sort { ($0.from, -$0.to) < ($1.from, -$1.to) }
        // Those that overlap, each in the first column that's free by then, all as wide as one another.
        var group: [Int] = []
        var until = -1
        func settle() {
            let columns = (group.map { slots[$0].column }.max() ?? 0) + 1
            for index in group { slots[index].columns = columns }
            group = []
        }
        for index in slots.indices {
            if slots[index].from >= until { settle() }
            let taken = Set(group.filter { slots[$0].to > slots[index].from }.map { slots[$0].column })
            while taken.contains(slots[index].column) { slots[index].column += 1 }
            group.append(index)
            until = Swift.max(until, slots[index].to)
        }
        settle()
        return slots
    }
}
