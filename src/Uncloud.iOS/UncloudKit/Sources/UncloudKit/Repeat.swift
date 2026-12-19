import Foundation

/// How often a to-do comes back (docs/notes.md, Repeats), as a page says it: "FREQ=WEEKLY;BYDAY=WE". The host works out
/// when that is. Here it's only put in words, chosen and changed, as the web app does it (repeats.ts).
public struct Repeat: Equatable, Sendable {
    public enum Unit: String, CaseIterable, Sendable {
        case days = "DAILY", weeks = "WEEKLY", months = "MONTHLY", years = "YEARLY"
    }

    /// The ones chosen by name. Anything else is a schedule of somebody's own.
    public enum Kind: CaseIterable, Sendable {
        case day, weekday, week, month, year
    }

    public private(set) var unit: Unit
    /// Every so many of them, from 1 to 99.
    public var every: Int
    /// For weeks, the days of them, with Sunday as 0.
    public var weekdays: Set<Int>
    /// For months and years, the date, and for years its month from 1.
    private var date: Int
    private var month: Int
    /// The last day it can be on, or nil for no end.
    public var until: CalendarDay?

    private static let names = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"]
    private static let workdays: Set<Int> = [1, 2, 3, 4, 5]
    /// Weeks are written from Monday, as the host writes them, so two that say the same are the same.
    private var fromMonday: [Int] { weekdays.sorted { ($0 + 6) % 7 < ($1 + 6) % 7 } }

    /// One of these every so often, from a day that says which of them: its weekday, its date or both.
    public init(_ unit: Unit, from day: CalendarDay, every: Int = 1, until: CalendarDay? = nil) {
        self.unit = unit
        self.every = every
        self.until = until
        weekdays = unit == .weeks ? [day.weekday] : []
        date = unit == .months || unit == .years ? day.civil.day : 0
        month = unit == .years ? day.civil.month : 0
    }

    /// The one called that, for a to-do that's first for this day.
    public init(_ kind: Kind, from day: CalendarDay) {
        switch kind {
        case .day: self.init(.days, from: day)
        case .weekday:
            self.init(.weeks, from: day)
            weekdays = Self.workdays
        case .week: self.init(.weeks, from: day)
        case .month: self.init(.months, from: day)
        case .year: self.init(.years, from: day)
        }
    }

    /// Nil for what isn't a repeat.
    public init?(_ text: String?) {
        guard let said = text?.wholeMatch(of: /FREQ=(DAILY|WEEKLY|MONTHLY|YEARLY)(?:;INTERVAL=(\d{1,2}))?(?:;BYDAY=([A-Z,]+))?(?:;BYMONTH=(\d{1,2}))?(?:;BYMONTHDAY=(\d{1,2}))?(?:;UNTIL=(\d{4})(\d\d)(\d\d))?/)?.output,
              let unit = Unit(rawValue: String(said.1))
        else { return nil }
        let on = (said.3?.split(separator: ",") ?? []).map { Self.names.firstIndex(of: String($0)) }
        guard !on.contains(nil), (unit == .weeks) == !on.isEmpty,
              (unit == .months || unit == .years) == (said.5 != nil), (unit == .years) == (said.4 != nil)
        else { return nil }
        self.unit = unit
        every = said.2.flatMap { Int($0) } ?? 1
        weekdays = Set(on.compactMap(\.self))
        month = said.4.flatMap { Int($0) } ?? 0
        date = said.5.flatMap { Int($0) } ?? 0
        until = said.6.flatMap { CalendarDay("\($0)-\(said.7!)-\(said.8!)") }
        // A last day that isn't one is no repeat either.
        if said.6 != nil, until == nil { return nil }
    }

    /// As a page says it.
    public var text: String {
        var parts = ["FREQ=\(unit.rawValue)"]
        if every > 1 { parts.append("INTERVAL=\(every)") }
        if unit == .weeks { parts.append("BYDAY=" + fromMonday.map { Self.names[$0] }.joined(separator: ",")) }
        if unit == .years { parts.append("BYMONTH=\(month)") }
        if unit == .months || unit == .years { parts.append("BYMONTHDAY=\(date)") }
        if let until { parts.append("UNTIL=" + until.description.replacingOccurrences(of: "-", with: "")) }
        return parts.joined(separator: ";")
    }

    /// Which of those with a name it is for a to-do on a day, or nil when it's a schedule of somebody's own.
    public func kind(on day: CalendarDay) -> Kind? { Kind.allCases.first { Repeat($0, from: day) == self } }

    /// Whether it's on a day only because something of that day is: its one weekday, or its date. Then it can follow it.
    public func goes(by day: CalendarDay) -> Bool { self == Repeat(unit, from: day, every: every, until: until) }

    /// For a to-do that's been given another day. What went by the day it had goes by the new one: every Wednesday, moved
    /// to a Friday, is every Friday. Days that were chosen apart from it stay.
    public func following(_ from: CalendarDay?, to day: CalendarDay) -> Repeat {
        guard let from, goes(by: from) else { return self }
        return Repeat(unit, from: day, every: every, until: until)
    }

    /// "Every Wednesday", "Every 2 weeks on Wed, Fri", "Every month on the 18th until Mar 1, 2027".
    public func words(_ locale: Locale = .current) -> String {
        let style = Date.FormatStyle(locale: locale, timeZone: TimeZone(secondsFromGMT: 0)!)
        func on(_ day: CalendarDay, _ style: Date.FormatStyle) -> String { day.start(in: TimeZone(secondsFromGMT: 0)!).formatted(style) }
        // The 4th of January 1970 was a Sunday.
        func weekday(_ day: Int, _ width: Date.FormatStyle.Symbol.Weekday) -> String { on(CalendarDay(number: 3 + day), style.weekday(width)) }
        func many(_ one: String) -> String { every == 1 ? "Every \(one)" : "Every \(every) \(one)s" }
        let said = switch unit {
        case .days: many("day")
        case .weeks where every == 1 && weekdays == Self.workdays: "Every weekday"
        case .weeks:
            if weekdays.count == 1 {
                every == 1 ? "Every \(weekday(fromMonday[0], .wide))" : "\(many("week")) on \(weekday(fromMonday[0], .wide))"
            } else {
                "\(every == 1 ? "Every" : "\(many("week")) on") \(fromMonday.map { weekday($0, .abbreviated) }.joined(separator: ", "))"
            }
        case .months: "\(many("month")) on the \(Self.nth(date))"
        case .years:
            // A leap year, which has every date there is.
            (every == 1 ? "Every " : "\(many("year")) on ") + on(CalendarDay(year: 2024, month: month, day: date), style.month(.wide).day())
        }
        return until.map { "\(said) until \(on($0, style.month(.abbreviated).day().year()))" } ?? said
    }

    private static func nth(_ number: Int) -> String {
        let ending = (11...13).contains(number) ? "th" : [1: "st", 2: "nd", 3: "rd"][number % 10] ?? "th"
        return "\(number)\(ending)"
    }
}
