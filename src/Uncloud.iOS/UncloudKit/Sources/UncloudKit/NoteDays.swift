import Foundation

/// A to-do's day, in words (docs/notes.md, Days), as the web app says it. A day has no time and no time zone: what's
/// today, tomorrow or overdue is worked out here, where the person is.
public struct NoteDays: Sendable {
    public let today: CalendarDay
    /// The day weeks start on, 0 for Sunday.
    let first: Int
    let locale: Locale

    public init(today: CalendarDay = .today(), first: Int = Calendar.current.firstWeekday - 1, locale: Locale = .current) {
        self.today = today
        self.first = first
        self.locale = locale
    }

    public func isOverdue(_ day: CalendarDay) -> Bool { day < today }

    /// A day beside a to-do: "Today", "Friday", "Dec 21". One gone by in the last week is its weekday.
    public func name(_ day: CalendarDay) -> String {
        switch day - today {
        case 0: return String(localized: "Today")
        case 1: return String(localized: "Tomorrow")
        case -1: return String(localized: "Yesterday")
        case let away where (away < 0 && away > -7) || (away > 0 && isThisWeek(day)): return weekday(day)
        default: return words(day, style.month(.abbreviated).day())
        }
    }

    /// A day over the to-dos for it: "Today", "Friday", "Monday, December 21".
    public func heading(_ day: CalendarDay) -> String {
        switch day - today {
        case 0: return String(localized: "Today")
        case 1: return String(localized: "Tomorrow")
        case let away where away > 0 && isThisWeek(day): return weekday(day)
        default: return words(day, style.weekday(.wide).month(.wide).day())
        }
    }

    /// When a note was changed, as short as it can be said: the time today, then the day.
    public func changed(_ date: Date, in zone: TimeZone = .current) -> String {
        let day = CalendarDay(date, in: zone)
        guard day == today else { return name(day) }
        return date.formatted(Date.FormatStyle(locale: locale, timeZone: zone).hour().minute())
    }

    /// The days offered first: today, tomorrow, and the end of the week, which is its Friday until that's as good as
    /// here and then the start of the next one.
    public var quick: [(name: String, day: CalendarDay)] {
        let next = today.weekday >= 4 ? today + (8 - today.weekday) : today + (5 - today.weekday)
        return [(String(localized: "Today"), today), (String(localized: "Tomorrow"), today + 1), (weekday(next), next)]
    }

    /// Later this week, where its weekday alone says which day it is.
    private func isThisWeek(_ day: CalendarDay) -> Bool { day.week(startingOn: first) == today.week(startingOn: first) }

    private static let utc = TimeZone(secondsFromGMT: 0)!
    private var style: Date.FormatStyle { Date.FormatStyle(locale: locale, timeZone: Self.utc) }
    private func weekday(_ day: CalendarDay) -> String { day.start(in: Self.utc).formatted(style.weekday(.wide)) }
    private func words(_ day: CalendarDay, _ style: Date.FormatStyle) -> String {
        day.start(in: Self.utc).formatted(day.civil.year == today.civil.year ? style : style.year())
    }
}
