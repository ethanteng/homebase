import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Uncloud's own calendar on the iPhone (docs/calendar.md, The iPhone app): events made and changed here, who's invited to
// them, and being reminded of them, sent to the host as the web app sends them (calendarDraft.ts, reminding.ts).

/// How long before an event somebody is reminded of it, in minutes before it starts. An all-day event starts as its day
/// does and is reminded of in the morning, so on that day itself that's less than none.
public enum Reminding {
    public static let day = 24 * 60
    public static let week = 7 * day
    public static let morning = 9 * 60
    /// The most one event can have, and the longest before it one can be, as the host has them.
    public static let most = 5
    public static let longest = 4 * week
    /// What a new event has when the host hasn't said what this person's usually do.
    public static let usual = [10]

    /// The ones offered by name, for an event at a time and for one that's all day.
    public static func named(allDay: Bool) -> [Int] {
        allDay ? [-morning, day - morning, 2 * day - morning, week - morning] : [0, 5, 10, 30, 60, day, week]
    }

    /// Each once, the last to come first, as the host keeps them.
    public static func inOrder(_ reminders: [Int]) -> [Int] { Array(Set(reminders)).sorted() }

    /// The same for an event that's now all day, or no longer is: as many days before, in the morning, and back again.
    public static func toward(allDay: Bool, _ reminders: [Int]) -> [Int] {
        inOrder(reminders.map { minutes in
            if allDay { return Int((Double(minutes) / Double(day)).rounded(.down)) * day - morning }
            return minutes > 0 ? Int((Double(minutes) / Double(day)).rounded(.up)) * day : usual[0]
        })
    }

    /// For an all-day event: how many days before, and how many minutes into that day.
    public static func inDays(_ minutes: Int) -> (days: Int, time: Int) {
        let days = max(0, Int((Double(minutes) / Double(day)).rounded(.up)))
        return (days, days * day - minutes)
    }

    /// "30 minutes before", "When it starts", or for an all-day event "1 day before, 9:00 AM".
    public static func words(_ minutes: Int, allDay: Bool, locale: Locale = .current) -> String {
        func many(_ amount: Int, _ unit: String) -> String { "\(amount) \(amount == 1 ? unit : unit + "s")" }
        func units(_ minutes: Int) -> String {
            for (size, unit) in [(week, "week"), (day, "day"), (60, "hour")] where minutes >= size && minutes % size == 0 {
                return many(minutes / size, unit)
            }
            return many(minutes, "minute")
        }
        if allDay {
            let (days, time) = inDays(minutes)
            let at = clock(time, locale: locale)
            return days == 0 ? "On the day, \(at)" : "\(units(days * day)) before, \(at)"
        }
        return minutes == 0 ? "When it starts" : "\(units(minutes)) before"
    }

    /// "9:00 AM", for so many minutes into a day, as this iPhone says times.
    public static func clock(_ minutes: Int, locale: Locale = .current) -> String {
        let utc = TimeZone(secondsFromGMT: 0)!
        var style = Date.FormatStyle(date: .omitted, time: .shortened, locale: locale, timeZone: utc)
        style.timeZone = utc
        return Date(timeIntervalSince1970: TimeInterval(minutes * 60)).formatted(style)
    }
}

/// Somebody invited to an event of the person's own, as it's sent: somebody at home by who they are there, or anybody by
/// their address.
public struct GuestChoice: Codable, Sendable, Hashable, Identifiable {
    public var email: String?
    public var user: String?
    public var name: String?

    public init(email: String? = nil, user: String? = nil, name: String? = nil) {
        self.email = email
        self.user = user
        self.name = name
    }

    /// Who they are, to tell two apart: somebody at home by who they are here, anybody else by their address.
    public var id: String { user.map { "user:\($0)" } ?? "email:\((email ?? "").trimmingCharacters(in: .whitespaces).lowercased())" }

    public var title: String { name ?? email ?? "Somebody" }

    /// Somebody's address as it's typed, with or without their name before it: "Dana Park <dana@parkfamily.net>".
    public init?(typed text: String) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if let named = text.wholeMatch(of: /"?([^"<]*?)"?\s*<\s*([^<>\s]+@[^<>\s]+\.[^<>\s]+)\s*>/) {
            let name = String(named.output.1).trimmingCharacters(in: .whitespaces)
            self.init(email: String(named.output.2), name: name.isEmpty ? nil : name)
            return
        }
        let plain = text.trimmingCharacters(in: CharacterSet(charactersIn: ",;"))
        guard plain.wholeMatch(of: /[^\s@<>,;]+@[^\s@<>,;]+\.[^\s@<>,;]+/) != nil else { return nil }
        self.init(email: plain)
    }
}

/// Somebody offered while a name is typed: at home, with a user, or from the person's mail.
public struct GuestOffer: Decodable, Sendable, Hashable, Identifiable {
    public let name: String?
    public let email: String?
    public let user: String?

    public var id: String { choice.id }
    public var choice: GuestChoice { GuestChoice(email: email, user: user, name: name) }
}

/// An address invitations can go from.
public struct GuestSender: Decodable, Sendable, Hashable {
    public let address: String
    public let name: String?
}

/// Which of a repeating event's times something is done to: one, that and every later one, or all of them.
public enum EventWhich: String, Sendable {
    case one, later, all
}

/// An event of the person's own calendar while it's being made or changed, by the clock in its zone: days, and minutes into
/// them.
public struct EventDraft: Equatable, Sendable {
    /// How an event repeats when there are no words for it here: it's left as it is, or said afresh.
    public static let unsaid = "UNSAID"

    public var title = ""
    public var allDay = false
    public var day: CalendarDay
    /// Minutes into its first day.
    public var time: Int
    /// Its last day, which for one that isn't all day is the day it ends on.
    public var endDay: CalendarDay
    public var endTime: Int
    /// Whose clock that's by: the one here, but for an event that repeats and was made elsewhere, whose days are the ones there.
    public var zone: String
    /// How it repeats (`Repeat`), or nil when it doesn't.
    public var `repeat`: String?
    public var location = ""
    public var notes = ""
    public var busy = true
    /// Minutes before it starts to be reminded of it: none for not at all, and nil for as new events usually are, which the host knows.
    public var reminders: [Int]?
    /// Who's invited, but for the person.
    public var guests: [GuestChoice] = []
    /// Where their invitations go from, or nil for where they went from before, or the first there is.
    public var from: String?

    /// A new event, an hour long, so many minutes into a day.
    public init(on day: CalendarDay, at minutes: Int, in zone: TimeZone, reminders: [Int]? = nil) {
        self.day = day
        time = minutes
        let end = minutes + 60
        endDay = day + end / Reminding.day
        endTime = end % Reminding.day
        self.zone = zone.identifier
        self.reminders = reminders
    }

    /// A new event on the day being looked at: at the next hour if that's today, or else in the morning.
    public init(on day: CalendarDay, now: Date = Date(), in zone: TimeZone, reminders: [Int]? = nil) {
        guard day == CalendarDay(now, in: zone) else {
            self.init(on: day, at: 9 * 60, in: zone, reminders: reminders)
            return
        }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        self.init(on: day, at: min(calendar.component(.hour, from: now) + 1, 23) * 60, in: zone, reminders: reminders)
    }

    /// An event that's there, to change.
    public init(of whole: CalendarEventWhole, here: TimeZone) {
        let event = whole.event
        switch event.when {
        case .days(let first, let after):
            self.init(on: first, at: 9 * 60, in: here)
            allDay = true
            endDay = after - 1
        case .moments(let from, let to):
            // One that repeats is by the clock where it was made, which its days are of.
            let zone = event.repeating ? event.timeZone.flatMap(TimeZone.init(identifier:)) ?? here : here
            let (start, end) = (Self.clock(from, in: zone), Self.clock(to, in: zone))
            self.init(on: start.day, at: start.minutes, in: zone)
            endDay = end.day
            endTime = end.minutes
        }
        title = event.title ?? ""
        `repeat` = whole.repeat ?? (event.repeating ? Self.unsaid : nil)
        location = event.location ?? ""
        notes = whole.notes?.text ?? ""
        busy = event.busy
        reminders = whole.reminders
        guests = whole.guests.filter { !$0.organizer && !$0.`self` }.map { GuestChoice(email: $0.email, user: $0.user, name: $0.name) }
        from = whole.guests.first { $0.organizer }?.email
    }

    private static func clock(_ moment: Date, in zone: TimeZone) -> (day: CalendarDay, minutes: Int) {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = calendar.dateComponents([.hour, .minute], from: moment)
        return (CalendarDay(moment, in: zone), (parts.hour ?? 0) * 60 + (parts.minute ?? 0))
    }

    /// When it starts and ends, as moments, for one at a time.
    public func moments() -> (start: Date, end: Date)? {
        guard !allDay, let zone = TimeZone(identifier: zone) else { return nil }
        let at = { (day: CalendarDay, minutes: Int) -> Date in
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = zone
            let civil = day.civil
            return calendar.date(from: DateComponents(year: civil.year, month: civil.month, day: civil.day, hour: minutes / 60, minute: minutes % 60))
                ?? day.start(in: zone).addingTimeInterval(TimeInterval(minutes * 60))
        }
        return (at(day, time), at(endDay, endTime))
    }

    /// It, starting at another time: it's as long as it was, and goes by its new day where it went by the old one.
    public func starting(on day: CalendarDay, at minutes: Int? = nil) -> EventDraft {
        var moved = self
        let length = (endDay - self.day) * Reminding.day + endTime - time
        moved.day = day
        moved.time = minutes ?? time
        if allDay {
            moved.endDay = day + (endDay - self.day)
        } else {
            let end = moved.time + length
            moved.endDay = day + Int((Double(end) / Double(Reminding.day)).rounded(.down))
            moved.endTime = ((end % Reminding.day) + Reminding.day) % Reminding.day
        }
        moved.repeat = Repeat(`repeat`).map { $0.following(self.day, to: day).text } ?? `repeat`
        return moved
    }

    /// Why it can't be kept as it is, or nil when it can.
    public var problem: String? {
        let ends = allDay ? endDay >= day : endDay > day || (endDay == day && endTime > time)
        return ends ? nil : "It has to end after it starts."
    }

    private static func clockText(_ minutes: Int) -> String { String(format: "%02d:%02d", minutes / 60, minutes % 60) }

    /// When it is, as the host takes it.
    private var when: (allDay: Bool, start: String, end: String, zone: String?) {
        allDay ? (true, day.description, (endDay + 1).description, nil)
            : (false, "\(day)T\(Self.clockText(time))", "\(endDay)T\(Self.clockText(endTime))", zone)
    }

    /// All of a new one, with an id of the app's own, the same each time it's sent.
    public func body(id: String) -> EventBody {
        let when = when
        return EventBody(id: id, title: title, location: location, notes: notes, busy: busy, repeat: `repeat` ?? "",
                         reminders: reminders.map(Reminding.inOrder), guests: guests.isEmpty ? nil : guests,
                         from: guests.isEmpty ? nil : from, allDay: when.allDay, start: when.start, end: when.end, zone: when.zone)
    }

    /// Whether somebody has changed how it repeats, rather than only the day it goes by.
    public func repeatsOtherwise(than was: EventDraft) -> Bool {
        `repeat` != (Repeat(was.repeat).map { $0.following(was.day, to: day).text } ?? was.repeat)
    }

    /// Only what's been changed of one that's there. When it is stays in its own time zone unless that's what changed.
    public func changes(from was: EventDraft) -> EventBody {
        let often = repeatsOtherwise(than: was)
        let moved = allDay != was.allDay || day != was.day || endDay != was.endDay
            || (!allDay && (time != was.time || endTime != was.endTime || (often && was.repeat == nil)))
        let when = when
        var changes = EventBody()
        if title != was.title { changes.title = title }
        if location != was.location { changes.location = location }
        if notes != was.notes { changes.notes = notes }
        if busy != was.busy { changes.busy = busy }
        // All day, or no longer, the same minutes mean something else.
        if let reminders, allDay != was.allDay || Reminding.inOrder(reminders) != was.reminders.map(Reminding.inOrder) {
            changes.reminders = Reminding.inOrder(reminders)
        }
        if Set(guests.map(\.id)) != Set(was.guests.map(\.id)) { changes.guests = guests }
        if from != was.from, let from { changes.from = from }
        if often { changes.repeat = `repeat` ?? "" }
        if moved {
            changes.allDay = when.allDay
            changes.start = when.start
            changes.end = when.end
            changes.zone = when.zone
        }
        return changes
    }

    /// What's been changed here since a new one was sent whose answer never came (`submitted`), as it's to be changed in the one
    /// that was made (`current`, as it is now): only what's changed here, and nothing changed elsewhere meanwhile is undone. Nil
    /// when the same thing was changed there too.
    public func retryChanges(submitted: EventDraft, current: EventDraft) -> EventBody? {
        var changes = changes(from: submitted)
        func line(_ text: String) -> String {
            text.unicodeScalars.map { CharacterSet.controlCharacters.contains($0) ? " " : String($0) }.joined()
                .split(separator: " ", omittingEmptySubsequences: true).joined(separator: " ")
        }
        func notes(_ text: String) -> String {
            text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n").unicodeScalars
                .filter { $0 == "\n" || $0 == "\t" || !CharacterSet.controlCharacters.contains($0) }
                .map(String.init).joined().trimmingCharacters(in: .whitespacesAndNewlines)
        }
        // Each by what the host keeps of it.
        let words: [(changed: Bool, value: (EventDraft) -> String, drop: (inout EventBody) -> Void, usual: Bool)] = [
            (changes.title != nil, { line($0.title) }, { $0.title = nil }, false),
            (changes.location != nil, { line($0.location) }, { $0.location = nil }, false),
            (changes.notes != nil, { notes($0.notes) }, { $0.notes = nil }, false),
            (changes.busy != nil, { "\($0.busy)" }, { $0.busy = nil }, false),
            (changes.reminders != nil, { "\($0.allDay) \(Reminding.inOrder($0.reminders ?? []))" }, { $0.reminders = nil }, true),
            (changes.guests != nil, { $0.guests.map(\.id).sorted().joined(separator: ",") }, { $0.guests = nil }, false),
        ]
        for each in words where each.changed {
            if each.value(current) == each.value(self) {
                each.drop(&changes)
            } else if each.usual && submitted.reminders == nil {
                // Sent as new events usually are, whatever it has is the host's doing and nobody's change.
                continue
            } else if each.value(current) != each.value(submitted) {
                return nil
            }
        }
        if changes.start != nil || changes.repeat != nil {
            // How it repeats and when it is go together, so a rule isn't put on a day somebody else chose.
            func schedule(_ of: EventDraft) -> String {
                let when = of.when
                return "\(of.repeat ?? "") \(when.allDay) \(when.start) \(when.end) \(when.zone ?? "")"
            }
            if schedule(current) == schedule(self) {
                (changes.repeat, changes.allDay, changes.start, changes.end, changes.zone) = (nil, nil, nil, nil, nil)
            } else if schedule(current) != schedule(submitted) {
                return nil
            }
        }
        return changes
    }

    /// What guests would see that's changed: when it is and how it repeats, what it's called, where, and its notes.
    public func seenChanges(from was: EventDraft) -> Bool {
        let changes = changes(from: was)
        return changes.title != nil || changes.location != nil || changes.notes != nil || changes.start != nil || changes.repeat != nil
    }

    /// Those invited now who weren't, who are sent an invitation.
    public func newGuests(than was: EventDraft?) -> [GuestChoice] {
        guests.filter { guest in !(was?.guests.contains { $0.id == guest.id } ?? false) }
    }
}

/// An event as it's sent to the host: all of a new one, or what's changed of one that's there. Whatever's nil isn't sent.
public struct EventBody: Encodable, Equatable, Sendable {
    public var id: String?
    public var title: String?
    public var location: String?
    public var notes: String?
    public var busy: Bool?
    /// Empty for once.
    public var `repeat`: String?
    public var reminders: [Int]?
    public var guests: [GuestChoice]?
    public var from: String?
    public var allDay: Bool?
    public var start: String?
    public var end: String?
    public var zone: String?
    /// For a change: which of a repeating event's times, the version it was read as, and whether its guests are told.
    public var which: String?
    public var version: String?
    public var tell: Bool?

    public init(id: String? = nil, title: String? = nil, location: String? = nil, notes: String? = nil, busy: Bool? = nil,
                repeat: String? = nil, reminders: [Int]? = nil, guests: [GuestChoice]? = nil, from: String? = nil,
                allDay: Bool? = nil, start: String? = nil, end: String? = nil, zone: String? = nil) {
        self.id = id
        self.title = title
        self.location = location
        self.notes = notes
        self.busy = busy
        self.repeat = `repeat`
        self.reminders = reminders
        self.guests = guests
        self.from = from
        self.allDay = allDay
        self.start = start
        self.end = end
        self.zone = zone
    }

    /// Nothing changed.
    public var isEmpty: Bool { self == EventBody() }
}

/// A reminder whose time has come, or that's coming.
public struct CalendarReminder: Decodable, Sendable, Hashable {
    public let event: CalendarEvent
    /// How many minutes before the event it is.
    public let minutes: Int
    /// When it's for, as the host wrote it.
    public let at: String

    public var date: Date? { Timestamp.parse(at) }

    /// What the system says it by: one for each event, at each time it's for.
    public var key: String { "\(event.id) \(at)" }

    /// When the event is, to somebody being reminded of it at the reminder's time: "8:30 AM, in 30 minutes", or "Tomorrow".
    public func coming(in zone: TimeZone, locale: Locale = .current) -> String {
        let now = date ?? Date()
        let today = CalendarDay(now, in: zone)
        func named(_ day: CalendarDay) -> String {
            if day == today { return "Today" }
            if day == today + 1 { return "Tomorrow" }
            var style = Date.FormatStyle(locale: locale, timeZone: zone)
            style.timeZone = zone
            return day.start(in: zone).formatted(style.weekday(.wide).month(.wide).day())
        }
        switch event.when {
        case .days(let first, _): return first <= today ? "Today" : named(first)
        case .moments(let start, _):
            var style = Date.FormatStyle(date: .omitted, time: .shortened, locale: locale, timeZone: zone)
            style.timeZone = zone
            let on = CalendarDay(start, in: zone)
            let clock = start.formatted(style)
            let when = on == today ? clock : "\(named(on)), \(clock)"
            let minutes = Int((start.timeIntervalSince(now) / 60).rounded())
            if on != today && abs(minutes) >= 120 { return when }
            if minutes == 0 { return "\(when), now" }
            let (hours, rest) = (abs(minutes) / 60, abs(minutes) % 60)
            let length = [hours > 0 ? "\(hours) \(hours == 1 ? "hour" : "hours")" : nil, rest > 0 ? "\(rest) \(rest == 1 ? "minute" : "minutes")" : nil]
                .compactMap(\.self).joined(separator: " ")
            return minutes > 0 ? "\(when), in \(length)" : "\(when), started \(length) ago"
        }
    }

    /// Where it is, in as few words as will do: a call's address is only the site it's on.
    public var place: String? {
        guard let location = event.location?.trimmingCharacters(in: .whitespacesAndNewlines), !location.isEmpty else { return nil }
        if let url = URL(string: location), let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http", let host = url.host() {
            return host
        }
        return location
    }
}

/// What to remind the person of: those whose time has come, and those coming.
public struct CalendarRemindersDue: Decodable, Sendable {
    /// The host's clock.
    public let now: String
    public let reminders: [CalendarReminder]
}

extension UncloudClient {
    // MARK: Uncloud's own calendar

    /// A new event in Uncloud's own calendar. Sent again with the same id, it's made once.
    public func addCalendarEvent(_ body: EventBody, in zone: TimeZone) async throws -> CalendarEventWhole {
        try await get(request("POST", "/api/calendar/events", items: [("zone", zone.identifier)], body: try JSONEncoder().encode(body)))
    }

    /// Changes one: only what's in the body, for which of its times, as it was when it was read (412 if it isn't now).
    public func changeCalendarEvent(_ id: String, _ body: EventBody, in zone: TimeZone) async throws -> CalendarEventWhole {
        try await get(request("PATCH", "/api/calendar/events/\(Self.encode(id))", items: [("zone", zone.identifier)], body: try JSONEncoder().encode(body)))
    }

    public func deleteCalendarEvent(_ id: String, which: EventWhich?, version: String?, in zone: TimeZone) async throws {
        struct Deleted: Decodable { let deleted: Bool }
        let _: Deleted = try await get(request("DELETE", "/api/calendar/events/\(Self.encode(id))",
                                               items: [("which", which?.rawValue), ("version", version), ("zone", zone.identifier)]))
    }

    /// Who can be invited, as a name is typed: people at home whose Calendar is on, then people from the person's mail.
    public func guestOffers(_ typed: String) async throws -> [GuestOffer] { try await get("/api/calendar/guests", query: ["q": typed]) }

    /// Where invitations can go from: none without Mail.
    public func guestSenders() async throws -> [GuestSender] { try await get("/api/calendar/senders") }

    // MARK: Reminders

    /// What to remind the person of, so many days ahead, for the system to say while the app is closed.
    public func calendarReminders(days: Int, in zone: TimeZone) async throws -> CalendarRemindersDue {
        try await get("/api/calendar/reminders", query: ["zone": zone.identifier, "days": String(days)])
    }

    /// One has been seen, and any before it of the same event, so nothing else shows it again.
    public func sawCalendarReminder(_ reminder: CalendarReminder, in zone: TimeZone) async throws {
        try await sawCalendarReminder(event: reminder.event.id, at: reminder.at, in: zone)
    }

    /// The same, by the event's id and the time it was for, as iOS kept them.
    public func sawCalendarReminder(event: String, at: String, in zone: TimeZone) async throws {
        struct Seen: Encodable { let event: String; let at: String }
        struct Said: Decodable { let seen: Bool }
        let _: Said = try await get(request("POST", "/api/calendar/reminders/seen", items: [("zone", zone.identifier)],
                                            body: try JSONEncoder().encode(Seen(event: event, at: at))))
    }

    /// How many minutes before a new event the person is reminded of it; none for not at all.
    public func setUsualReminders(_ reminders: [Int]) async throws -> CalendarSettings {
        struct Change: Encodable { let reminders: [Int] }
        return try await get(request("PUT", "/api/calendar/settings", body: try JSONEncoder().encode(Change(reminders: Reminding.inOrder(reminders)))))
    }

    // MARK: What becomes of an account's events

    /// Whether its events are added to Uncloud's own calendar, and how long after they end past ones are deleted from the
    /// provider. `lose` says the person knows past ones that aren't added are lost.
    public func keepCalendarAccount(_ id: String, adding: Bool? = nil, deleting: CalendarDeleting? = nil, lose: Bool = false) async throws -> CalendarAccount {
        struct Change: Encodable { let adding: Bool?; let deleting: CalendarDeleting?; let lose: Bool? }
        return try await get(request("PATCH", "/api/calendar/accounts/\(Self.encode(id))",
                                     body: try JSONEncoder().encode(Change(adding: adding, deleting: deleting, lose: lose ? true : nil))))
    }

    /// How many past events deleting would delete now.
    public func pastCalendarEvents(_ id: String, deleting: CalendarDeleting) async throws -> Int64 {
        struct Count: Decodable { let events: Int64 }
        let count: Count = try await get("/api/calendar/accounts/\(Self.encode(id))/past", query: ["unit": deleting.unit, "amount": String(deleting.amount)])
        return count.events
    }
}
