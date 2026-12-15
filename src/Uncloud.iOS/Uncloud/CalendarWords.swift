import Foundation
import UncloudKit

/// Days and times in words, as this iPhone writes them.
enum CalendarWords {
    private static func style(_ zone: TimeZone) -> Date.FormatStyle { Date.FormatStyle(timeZone: zone) }

    /// "2:00 PM".
    static func time(_ date: Date, in zone: TimeZone) -> String {
        date.formatted(style(zone).hour().minute())
    }

    /// "9 AM" down the side of a day, with "Noon" where the clock says AM and PM.
    static func hour(_ hour: Int) -> String {
        let utc = TimeZone(identifier: "UTC")!
        let words = Date(timeIntervalSince1970: Double(hour) * 3600).formatted(style(utc).hour())
        return hour == 12 && words.contains(where: \.isLetter) ? String(localized: "Noon") : words
    }

    /// "Tuesday, December 15", with its year when that isn't this one.
    static func day(_ day: CalendarDay, today: CalendarDay = .today(), weekday: Date.FormatStyle.Symbol.Weekday = .wide,
                    month: Date.FormatStyle.Symbol.Month = .wide) -> String {
        let zone = TimeZone.current
        var format = style(zone).weekday(weekday).month(month).day()
        if day.civil.year != today.civil.year { format = format.year() }
        return day.start(in: zone).formatted(format)
    }

    /// "Today", "Tomorrow", or the day.
    static func near(_ day: CalendarDay, today: CalendarDay, weekday: Date.FormatStyle.Symbol.Weekday = .wide,
                     month: Date.FormatStyle.Symbol.Month = .wide) -> String {
        switch day - today {
        case 0: String(localized: "Today")
        case 1: String(localized: "Tomorrow")
        default: Self.day(day, today: today, weekday: weekday, month: month)
        }
    }

    /// "December", with its year when that isn't this one.
    static func month(_ day: CalendarDay, today: CalendarDay = .today()) -> String {
        let zone = TimeZone.current
        let date = day.start(in: zone)
        return day.civil.year == today.civil.year ? date.formatted(style(zone).month(.wide)) : date.formatted(style(zone).month(.wide).year())
    }

    /// "December 13 – 19".
    static func days(_ first: CalendarDay, _ last: CalendarDay, today: CalendarDay) -> String {
        let zone = TimeZone.current
        let range = first.start(in: zone)..<last.start(in: zone)
        let format = Date.IntervalFormatStyle(timeZone: zone).month(.wide).day()
        return range.formatted(first.civil.year == today.civil.year && last.civil.year == today.civil.year ? format : format.year())
    }

    /// "T", over a day's number.
    static func letter(_ day: CalendarDay) -> String { day.start(in: .current).formatted(style(.current).weekday(.narrow)) }
    static func short(_ day: CalendarDay) -> String { day.start(in: .current).formatted(style(.current).weekday(.abbreviated)) }

    /// "10:00 – 11:00 AM".
    static func times(_ start: Date, _ end: Date, in zone: TimeZone) -> String {
        guard start < end else { return time(start, in: zone) }
        return (start..<end).formatted(Date.IntervalFormatStyle(timeZone: zone).hour().minute())
    }

    /// When an event is, a line or two: its day or days, and its times.
    static func when(_ placed: PlacedEvent, in zone: TimeZone, today: CalendarDay) -> [String] {
        switch placed.event.when {
        case .days:
            return placed.first == placed.last ? [day(placed.first, today: today)]
                : ["\(day(placed.first, today: today)) – \(day(placed.last, today: today))"]
        case .moments(let start, let end):
            if placed.first == placed.last { return [day(placed.first, today: today), times(start, end, in: zone)] }
            return ["\(day(placed.first, today: today)), \(time(start, in: zone)) –",
                    "\(day(CalendarDay(end, in: zone), today: today)), \(time(end, in: zone))"]
        }
    }

    /// "1:00 – 2:00 PM in New York": when an event is in its own time zone, if the clocks there say something else.
    static func elsewhere(_ event: CalendarEvent, here: TimeZone) -> String? {
        guard case .moments(let start, let end) = event.when, let name = event.timeZone, let there = TimeZone(identifier: name),
              there.secondsFromGMT(for: start) != here.secondsFromGMT(for: start) || there.secondsFromGMT(for: end) != here.secondsFromGMT(for: end)
        else { return nil }
        let place = name.split(separator: "/").last.map { $0.replacingOccurrences(of: "_", with: " ") } ?? name
        // Another day there than here is said too.
        let sameDay = CalendarDay(start, in: there) == CalendarDay(start, in: here)
        let words = times(start, end, in: there)
        return sameDay ? "\(words) in \(place)" : "\(start.formatted(style(there).weekday(.abbreviated))), \(words) in \(place)"
    }

    /// When an event is on a day of the list: the two lines beside it.
    static func listed(_ placed: PlacedEvent, on day: CalendarDay, in zone: TimeZone) -> (String, String?) {
        guard case .moments(let start, let end) = placed.event.when, day == placed.first || day == placed.last
        else { return (String(localized: "All day"), nil) }
        if placed.first == placed.last { return (time(start, in: zone), start < end ? time(end, in: zone) : nil) }
        return day == placed.first ? (time(start, in: zone), nil) : (String(localized: "Until"), time(end, in: zone))
    }

    /// The same, read out.
    static func spoken(_ placed: PlacedEvent, in zone: TimeZone, calendar: String?) -> String {
        var words = [placed.event.title ?? String(localized: "No title")]
        if case .moments(let start, let end) = placed.event.when { words.append(times(start, end, in: zone)) } else { words.append(String(localized: "All day")) }
        if placed.event.declined { words.append(String(localized: "Declined")) } else if placed.event.answer == CalendarAnswer.none { words.append(String(localized: "Not answered")) }
        if let calendar { words.append(calendar) }
        return words.joined(separator: ", ")
    }
}
