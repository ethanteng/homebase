import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// The person's calendars (docs/calendar.md, The API), as far as the iPhone app reads and acts on them. Anything a newer
// host says that this doesn't know is ignored, and anything a later host added is optional.

/// When an event is: from one moment to another, or whole days, the second of them the day after its last.
public enum CalendarWhen: Hashable, Sendable {
    case moments(Date, Date)
    case days(CalendarDay, CalendarDay)
}

/// What somebody has said to being asked to an event.
public enum CalendarAnswer: String, Codable, Sendable, Hashable, CaseIterable {
    case accepted, tentative, declined, none

    /// One this app doesn't know is as good as no answer.
    public init(from decoder: any Decoder) throws {
        self = Self(rawValue: try decoder.singleValueContainer().decode(String.self)) ?? .none
    }
}

/// An event in the schedule, or one time of an event that repeats.
public struct CalendarEvent: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let calendar: Int64
    public let title: String?
    public let when: CalendarWhen
    /// As the host wrote them, which is how it's told which version of an event is being answered.
    public let start: String
    public let end: String
    /// Its own time zone, by its IANA name.
    public let timeZone: String?
    public let location: String?
    public let busy: Bool
    public let tentative: Bool
    /// What the person has answered; nil for an event nobody asked them to.
    public let answer: CalendarAnswer?
    public let repeating: Bool
    /// Booked through one of the person's links.
    public let booking: Bool
    /// A video call's address.
    public let video: String?

    public var allDay: Bool { if case .days = when { true } else { false } }

    /// Asked to it, and not answered yet, or only maybe: drawn in outline until it's settled, as on the web.
    public var unsettled: Bool { answer == CalendarAnswer.none || answer == .tentative || (answer == nil && tentative) }
    public var declined: Bool { answer == .declined }

    enum CodingKeys: CodingKey {
        case id, calendar, title, allDay, start, end, timeZone, location, busy, tentative, answer, repeating, booking, video
    }

    public init(from decoder: any Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(String.self, forKey: .id)
        calendar = try values.decode(Int64.self, forKey: .calendar)
        title = try values.decodeIfPresent(String.self, forKey: .title)
        start = try values.decode(String.self, forKey: .start)
        end = try values.decode(String.self, forKey: .end)
        guard let when = Self.when(start, end, allDay: try values.decode(Bool.self, forKey: .allDay)) else {
            throw DecodingError.dataCorruptedError(forKey: .start, in: values, debugDescription: "Not when an event is: \(start) – \(end)")
        }
        self.when = when
        timeZone = try values.decodeIfPresent(String.self, forKey: .timeZone)
        location = try values.decodeIfPresent(String.self, forKey: .location)
        busy = try values.decodeIfPresent(Bool.self, forKey: .busy) ?? true
        tentative = try values.decodeIfPresent(Bool.self, forKey: .tentative) ?? false
        answer = try values.decodeIfPresent(CalendarAnswer.self, forKey: .answer)
        repeating = try values.decodeIfPresent(Bool.self, forKey: .repeating) ?? false
        booking = try values.decodeIfPresent(Bool.self, forKey: .booking) ?? false
        video = try values.decodeIfPresent(String.self, forKey: .video)
    }

    private static func when(_ start: String, _ end: String, allDay: Bool) -> CalendarWhen? {
        if allDay {
            guard let first = CalendarDay(start), let after = CalendarDay(end) else { return nil }
            return .days(first, after)
        }
        guard let from = Timestamp.parse(start), let to = Timestamp.parse(end) else { return nil }
        return .moments(from, to)
    }
}

/// Somebody asked to an event.
public struct CalendarGuest: Decodable, Sendable, Hashable {
    public let name: String?
    public let email: String?
    public let answer: CalendarAnswer
    public let organizer: Bool
    /// The person themself.
    public let `self`: Bool
    /// Somebody at home, who has it in their own calendar: who they are there.
    public let user: String?
    /// Why their invitation couldn't be emailed, in the person's own calendar.
    public let unsent: String?

    public var title: String { name ?? email ?? "Somebody" }
}

/// Where an event of the person's own calendar was before it was only there.
public struct CalendarKeptFrom: Decodable, Sendable, Hashable {
    public let calendar: String
    /// What its service is called: Google, say.
    public let provider: String
}

/// An event opened to all it is.
public struct CalendarEventWhole: Decodable, Sendable, Hashable, Identifiable {
    public struct Notes: Decodable, Sendable, Hashable {
        /// Cleaned by the host.
        public let html: String
        public let text: String
    }

    public let event: CalendarEvent
    public let notes: Notes?
    public let guests: [CalendarGuest]
    /// Where it is at its provider.
    public let link: String?
    /// Whether the person was asked to it and can answer from here.
    public let canAnswer: Bool
    /// Who booked it, when it was booked through one of the person's links.
    public let booked: CalendarBooking?
    /// Whether it's the person's own, in Uncloud's calendar, to change and delete here.
    public let canEdit: Bool
    /// What it was read as, to say with a change to it.
    public let version: String?
    /// How it repeats, as a to-do does (`Repeat`), when it can be said.
    public let `repeat`: String?
    /// How many minutes before it starts the person is reminded of it: less than none for an all-day event's own day.
    public let reminders: [Int]
    public let from: CalendarKeptFrom?

    public var id: String { event.id }

    /// Whether its guests were invited from here, and are told of it from here: not those of one kept from another
    /// calendar, who were asked from there.
    public var invitedHere: Bool {
        !guests.contains { !$0.`self` } || guests.contains { $0.organizer && $0.`self` && $0.user != nil }
    }

    public var linksToGoogleCalendar: Bool {
        guard let link, let host = URL(string: link)?.host()?.lowercased() else { return false }
        return host == "google.com" || host.hasSuffix(".google.com")
    }

    enum CodingKeys: String, CodingKey { case notes, guests, link, canAnswer, booked, canEdit, version, `repeat`, reminders, from }

    public init(from decoder: any Decoder) throws {
        event = try CalendarEvent(from: decoder)
        let values = try decoder.container(keyedBy: CodingKeys.self)
        notes = try values.decodeIfPresent(Notes.self, forKey: .notes)
        guests = try values.decodeIfPresent([CalendarGuest].self, forKey: .guests) ?? []
        link = try values.decodeIfPresent(String.self, forKey: .link)
        canAnswer = try values.decodeIfPresent(Bool.self, forKey: .canAnswer) ?? false
        booked = try values.decodeIfPresent(CalendarBooking.self, forKey: .booked)
        canEdit = try values.decodeIfPresent(Bool.self, forKey: .canEdit) ?? false
        version = try values.decodeIfPresent(String.self, forKey: .version)
        `repeat` = try values.decodeIfPresent(String.self, forKey: .repeat)
        reminders = try values.decodeIfPresent([Int].self, forKey: .reminders) ?? []
        from = try values.decodeIfPresent(CalendarKeptFrom.self, forKey: .from)
    }
}

/// What's on over some days.
public struct CalendarSchedule: Decodable, Sendable {
    public let cursor: Int64
    public let events: [CalendarEvent]
    /// The host had to leave some out, with events that repeat very often.
    public let truncated: Bool

    public init(cursor: Int64, events: [CalendarEvent], truncated: Bool) {
        self.cursor = cursor
        self.events = events
        self.truncated = truncated
    }
}

/// Which calendars have changed since a cursor.
public struct CalendarChanges: Decodable, Sendable {
    public let cursor: Int64
    public let calendars: [Int64]
    /// The copy was put back from a backup: everything is to be read again.
    public let reset: Bool
}

/// One of the person's calendars, with what they've chosen for it.
public struct CalendarView: Decodable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let account: String
    public let name: String
    public let shown: Bool
    /// Whether what's in it stops people booking those times.
    public let busy: Bool
    public let color: String
    /// Why it couldn't be read, if it couldn't.
    public let problem: String?

    public init(id: Int64, account: String, name: String, shown: Bool, busy: Bool, color: String, problem: String? = nil) {
        self.id = id
        self.account = account
        self.name = name
        self.shown = shown
        self.busy = busy
        self.color = color
        self.problem = problem
    }
}

/// An account's calendars, in the order its provider lists them.
public struct CalendarGroup: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let address: String
    /// What the person called a calendar kept by a link.
    public let name: String?
    public let provider: String
    public let providerName: String
    public let calendars: [CalendarView]

    public init(id: String, address: String, name: String?, provider: String, providerName: String, calendars: [CalendarView]) {
        self.id = id
        self.address = address
        self.name = name
        self.provider = provider
        self.providerName = providerName
        self.calendars = calendars
    }
}

/// A calendar account, and how its copy is getting on.
public struct CalendarAccount: Decodable, Sendable, Hashable, Identifiable {
    public struct Copy: Decodable, Sendable, Hashable {
        /// `starting`, `copying`, `current`, `failed`, `signin` when it has to be connected again, or `stopped`.
        public let state: String
        public let events: Int64
        public let problem: String?
    }

    /// What becomes of its events (docs/calendar.md, Keeping events): whether they're added to Uncloud's own calendar, and
    /// how long after they end past ones are deleted from the provider.
    public struct Keeping: Decodable, Sendable, Hashable {
        public let adding: Bool
        public let deleting: CalendarDeleting
        /// How many there are to add: those of calendars that are the person's own.
        public let events: Int64
        /// How many of the account's are only in Uncloud now.
        public let kept: Int64
        /// Whether any can be deleted at the provider.
        public let canDelete: Bool
        /// Whether backups are on, which deleting needs.
        public let backups: Bool

        enum CodingKeys: CodingKey { case adding, deleting, events, kept, canDelete, backups }

        public init(from decoder: any Decoder) throws {
            let values = try decoder.container(keyedBy: CodingKeys.self)
            adding = try values.decode(Bool.self, forKey: .adding)
            deleting = try values.decodeIfPresent(CalendarDeleting.self, forKey: .deleting) ?? .never
            events = try values.decodeIfPresent(Int64.self, forKey: .events) ?? 0
            kept = try values.decodeIfPresent(Int64.self, forKey: .kept) ?? 0
            canDelete = try values.decodeIfPresent(Bool.self, forKey: .canDelete) ?? false
            backups = try values.decodeIfPresent(Bool.self, forKey: .backups) ?? false
        }
    }

    public let id: String
    public let address: String
    public let name: String?
    public let provider: String
    public let providerName: String
    /// `google`, `caldav` or `feed`.
    public let kind: String
    public let server: String?
    public let username: String?
    public let copy: Copy
    /// Nil from a host too old to keep them.
    public let keeping: Keeping?
    /// What to call where its events are: Google, iCloud.
    public let service: String?

    /// Its address, or for a calendar kept by a link, what it's called: only its site is kept in the clear.
    public func title(_ calendars: [CalendarView] = []) -> String {
        name ?? (address.contains("@") ? address : calendars.first?.name ?? address)
    }

    public var needsSignIn: Bool { copy.state == "signin" }
    /// Whether it's only just been connected, and there's more to come.
    public var filling: Bool { copy.state == "starting" || copy.state == "copying" }
}

/// A service Uncloud knows how to reach.
public struct CalendarProvider: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// `google`, `caldav` or `feed`.
    public let kind: String
    public let server: String?
    public let hint: String
    public let ready: Bool
    /// For Google: the kinds of sign-in the host can start.
    public let apps: [String]?

    /// Whether this app can connect it: Google only as its iPhone app, which the host has to know.
    public var connectsHere: Bool { kind == "google" ? apps?.contains("ios") == true : ready }
}

/// Connecting an account: an address and an app password, or a calendar's link.
public struct CalendarConnection: Encodable, Sendable, Equatable {
    public var provider: String
    public var address: String?
    public var password: String?
    public var server: String?
    public var username: String?
    public var link: String?
    public var name: String?

    public init(provider: String, address: String? = nil, password: String? = nil, server: String? = nil, username: String? = nil,
                link: String? = nil, name: String? = nil) {
        self.provider = provider
        self.address = address
        self.password = password
        self.server = server
        self.username = username
        self.link = link
        self.name = name
    }
}

/// A sign-in through Google that's been started.
public struct CalendarSignIn: Decodable, Sendable, Equatable {
    /// Google's page.
    public let url: String
    public let state: String
    /// Where Google sends the browser afterwards: an address only this app opens.
    public let redirect: String

    /// What begins that address, for the system's sign-in window to wait for.
    public var scheme: String? { redirect.split(separator: ":", maxSplits: 1).first.map(String.init) }
}

/// Something the person can be booked for (docs/calendar.md, Booking links).
public struct MeetingType: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    public let minutes: Int
    /// `meet`, `address` or `phone`.
    public let `where`: String
    public let address: String?
    /// Whether it can be booked.
    public let on: Bool
    /// Its whole address, once the person has a name for theirs.
    public let link: String?
    /// What's to be put right before it can be booked as it's meant to be.
    public let problem: String?

    /// "45 min", "1 hr", "1 hr 30 min".
    public var length: String {
        let parts = [minutes / 60 > 0 ? "\(minutes / 60) hr" : nil, minutes % 60 > 0 ? "\(minutes % 60) min" : nil]
        return parts.compactMap(\.self).joined(separator: " ")
    }

    /// Where it is, in a word or two. A call's own address is for whoever books.
    public var place: String? {
        switch `where` {
        case "meet": "Google Meet"
        case "phone": "Phone"
        default:
            switch address {
            case nil, "": nil
            case let address? where address.lowercased().hasPrefix("http"): "Video call"
            case let address?: address
            }
        }
    }
}

/// The person's name in their booking addresses.
public struct BookingName: Decodable, Sendable, Equatable {
    public let name: String?
    /// What every link here starts with.
    public let at: String
    /// Whether anybody outside the house can open one.
    public let reachable: Bool

    /// The page with everything they can be booked for.
    public var page: String? { name.map { at + $0 } }
}

/// A booking, as the person it's with sees it.
public struct CalendarBooking: Decodable, Sendable, Hashable, Identifiable {
    public struct Answer: Decodable, Sendable, Hashable {
        public let question: String
        public let answer: String
    }

    public let id: String
    public let type: String
    public let start: Date
    public let end: Date
    public let name: String
    public let email: String
    public let phone: String?
    public let answers: [Answer]
    /// `booked` or `cancelled`.
    public let state: String
    /// `booker` or `person`.
    public let cancelledBy: String?
    public let reason: String?
    /// What to open it in the schedule by, while it's there.
    public let event: String?
    /// Whether the calendar it's in emails whoever booked it. Nil from a host too old to say, where each one does.
    public let invited: Bool?

    public var cancelled: Bool { state == "cancelled" }
}

/// The day the person's weeks start on; nil until they've said. And how many minutes before a new event they're reminded
/// of it, none for not at all; nil from a host too old to remind.
public struct CalendarSettings: Decodable, Sendable, Equatable {
    public let weekStart: String?
    public let reminders: [Int]?
}

/// How long after past events end they're deleted from their provider: never, or so many hours, days, weeks, months or years.
public struct CalendarDeleting: Codable, Sendable, Hashable {
    /// `never`, `hours`, `days`, `weeks`, `months` or `years`.
    public var unit: String
    public var amount: Int

    public init(unit: String, amount: Int) {
        self.unit = unit
        self.amount = amount
    }

    public static let never = CalendarDeleting(unit: "never", amount: 0)
    public var isNever: Bool { unit == "never" }
}

extension UncloudClient {
    // MARK: The schedule

    /// What's on from one day to another, the second not included, in every calendar that's shown. A range the host had to
    /// cut short, with events that repeat very often, is asked for again in halves, down to single days.
    public func calendarSchedule(from: CalendarDay, to: CalendarDay, in zone: TimeZone) async throws -> CalendarSchedule {
        // The most requests one look makes, besides the first.
        var left = 15
        func read(_ from: CalendarDay, _ to: CalendarDay) async throws -> CalendarSchedule {
            let whole: CalendarSchedule = try await get("/api/calendar/events",
                                                        query: ["from": from.description, "to": to.description, "zone": zone.identifier])
            guard whole.truncated, to - from > 1, left >= 2 else { return whole }
            // Both halves are counted before either is asked for, which may be cut short itself.
            left -= 2
            let middle = from + (to - from + 1) / 2
            let earlier = try await read(from, middle)
            let later = try await read(middle, to)
            var seen = Set<String>()
            // The cursor is from before any of it was read, so nothing that changed meanwhile is missed.
            return CalendarSchedule(cursor: whole.cursor,
                                    events: (earlier.events + later.events + whole.events).filter { seen.insert($0.id).inserted },
                                    truncated: earlier.truncated || later.truncated)
        }
        return try await read(from, to)
    }

    public func calendarEvent(_ id: String, in zone: TimeZone) async throws -> CalendarEventWhole {
        try await get(request("GET", "/api/calendar/events/\(Self.encode(id))", items: [("zone", zone.identifier)]))
    }

    /// Answers an event the person was asked to: that one time of it, or all of one that repeats. What they're answering is
    /// what they see: one that has moved since is refused (412).
    public func answerCalendarEvent(_ event: CalendarEvent, _ answer: CalendarAnswer, all: Bool, in zone: TimeZone) async throws -> CalendarEventWhole {
        struct Answer: Encodable { let answer: String; let all: Bool; let start: String; let end: String }
        let body = try JSONEncoder().encode(Answer(answer: answer.rawValue, all: all, start: event.start, end: event.end))
        var request = request("POST", "/api/calendar/events/\(Self.encode(event.id))/answer", items: [("zone", zone.identifier)], body: body)
        // The host waits for the calendar's provider, up to 45 seconds.
        request.timeoutInterval = 70
        return try await get(request)
    }

    public func calendarChanges(since cursor: Int64, wait: Int = 25) async throws -> CalendarChanges {
        var request = request("GET", "/api/calendar/changes", items: [("since", String(cursor)), ("wait", String(wait))])
        // The host holds the answer while nothing changes; the request waits longer than it does.
        request.timeoutInterval = TimeInterval(wait + 20)
        return try await get(request)
    }

    public func calendarSettings() async throws -> CalendarSettings { try await get("/api/calendar/settings") }

    // MARK: Calendars and accounts

    public func calendarGroups() async throws -> [CalendarGroup] { try await get("/api/calendar/calendars") }

    /// Changes what's chosen for a calendar; what's left out stays.
    public func chooseCalendar(_ id: Int64, shown: Bool? = nil, busy: Bool? = nil, color: String? = nil) async throws -> CalendarView {
        struct Choice: Encodable { let shown: Bool?; let busy: Bool?; let color: String? }
        return try await get(request("PATCH", "/api/calendar/calendars/\(id)",
                                     body: try JSONEncoder().encode(Choice(shown: shown, busy: busy, color: color))))
    }

    public func calendarAccounts() async throws -> [CalendarAccount] { try await get("/api/calendar/accounts") }

    public func calendarProviders() async throws -> [CalendarProvider] { try await get("/api/calendar/providers") }

    /// Connects an account, or connects one again whose provider stopped taking what Uncloud had.
    public func connectCalendar(_ connection: CalendarConnection) async throws -> CalendarAccount {
        var request = request("POST", "/api/calendar/accounts", body: try JSONEncoder().encode(connection))
        // Its calendars are found before anything is kept, which some servers are slow to say.
        request.timeoutInterval = 90
        return try await get(request)
    }

    /// Starts signing in through Google as this app, which hands what comes back to the host to finish.
    public func startGoogleCalendar() async throws -> CalendarSignIn {
        struct Start: Encodable { let app: String }
        return try await get(request("POST", "/api/calendar/accounts/google", body: try JSONEncoder().encode(Start(app: "ios"))))
    }

    public func finishGoogleCalendar(address: String, state: String) async throws -> CalendarAccount {
        struct Finish: Encodable { let address: String; let state: String }
        var request = request("POST", "/api/calendar/accounts/google/finish", body: try JSONEncoder().encode(Finish(address: address, state: state)))
        request.timeoutInterval = 60
        return try await get(request)
    }

    /// Disconnects an account, and deletes its copy. Nothing is deleted at its provider.
    public func disconnectCalendar(_ id: String) async throws {
        struct Disconnected: Decodable { let disconnected: Bool }
        let _: Disconnected = try await get(request("DELETE", "/api/calendar/accounts/\(Self.encode(id))"))
    }

    // MARK: Booking links

    public func meetingTypes() async throws -> [MeetingType] { try await get("/api/calendar/meeting-types") }

    public func turnMeetingType(_ id: String, on: Bool) async throws -> MeetingType {
        struct Change: Encodable { let on: Bool }
        return try await get(request("PATCH", "/api/calendar/meeting-types/\(Self.encode(id))", body: try JSONEncoder().encode(Change(on: on))))
    }

    public func bookingName() async throws -> BookingName { try await get("/api/calendar/name") }

    /// What's been booked from now on, cancelled ones too.
    public func bookings() async throws -> [CalendarBooking] { try await get("/api/calendar/bookings") }

    public func cancelBooking(_ id: String) async throws {
        struct Cancel: Encodable {}
        var request = request("POST", "/api/calendar/bookings/\(Self.encode(id))/cancel", body: try JSONEncoder().encode(Cancel()))
        request.timeoutInterval = 70
        let _: CalendarBooking = try await get(request)
    }

    // MARK: This iPhone

    /// Says this iPhone is to be told when somebody books a time, as Mail's is of new mail.
    public func registerCalendarDevice(token: String, sandbox: Bool) async throws {
        struct Device: Encodable { let token: String; let sandbox: Bool }
        struct Registered: Decodable { let registered: Bool }
        let _: Registered = try await get(request("PUT", "/api/calendar/device", body: try JSONEncoder().encode(Device(token: token, sandbox: sandbox))))
    }

    public func forgetCalendarDevice() async throws {
        struct Removed: Decodable { let removed: Bool }
        let _: Removed = try await get(request("DELETE", "/api/calendar/device"))
    }
}
