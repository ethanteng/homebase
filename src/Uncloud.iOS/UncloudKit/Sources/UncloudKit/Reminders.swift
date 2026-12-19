import Foundation

/// A to-do's time to remind somebody of it, which is its own (docs/notes.md, Reminders).
public struct TodoReminder: Decodable, Sendable, Hashable {
    public let todo: Todo
    /// When it's for, as the host wrote it, for where the phone is.
    public let at: String
    /// The list or the note it's in, by name, or nil for one in no list.
    public let place: String?

    private enum CodingKeys: String, CodingKey {
        case todo, at, place = "where"
    }

    public var date: Date? { Timestamp.parse(at) }

    /// What the system says it by: one for each to-do, at each time it's had. A to-do's time is by the clock wherever the
    /// phone is, so this is too.
    public var key: String { "todo \(todo.id) \(todo.day?.description ?? "")T\(todo.time ?? "")" }

    /// Its time on the phone's own clock, wherever that is when it comes. The day is as the phone's own calendar counts it,
    /// which is how iOS reads it: 2026 is 2569 in a Buddhist one.
    public func clock(_ calendar: Calendar = .current) -> DateComponents? {
        guard let day = todo.day?.civil, let time = todo.time?.split(separator: ":"), time.count == 2,
              let hour = Int(time[0]), let minute = Int(time[1])
        else { return nil }
        var gregorian = Calendar(identifier: .gregorian)
        gregorian.timeZone = calendar.timeZone
        // Noon is on that day whatever the clocks do.
        guard let noon = gregorian.date(from: DateComponents(year: day.year, month: day.month, day: day.day, hour: 12)) else { return nil }
        var parts = calendar.dateComponents([.era, .year, .month, .day], from: noon)
        (parts.hour, parts.minute) = (hour, minute)
        return parts
    }
}

/// What there is to remind somebody of among their to-dos.
public struct TodoRemindersDue: Decodable, Sendable {
    /// The host's clock.
    public let now: String
    public let reminders: [TodoReminder]
}

/// What has come since the person last looked, of what this phone's told of (docs/ios.md, The number on the icon).
public struct BadgeCount: Decodable, Sendable, Equatable {
    /// All of it together: the number on the icon.
    public let count: Int
    /// Each one's share of it, for their tabs.
    public let mail: Int
    public let chat: Int
    /// Whether the host counts Chat for this phone. Nil from a host before it reported notification eligibility.
    public let chatNotifications: Bool?
    public let calendar: Int
    /// What others have newly shared in Notes. Nil from a host from before it was in the number.
    public let notes: Int?
    /// The same of files and folders.
    public let files: Int?

    /// What somebody can have looked at.
    public enum Section: String, Encodable, Sendable {
        case mail, chat, calendar
    }
}

extension UncloudClient {
    /// To-dos with a time that has come today and that are still to do, unseen, and those that come within this many days.
    public func todoReminders(days: Int, in zone: TimeZone) async throws -> TodoRemindersDue {
        try await get("/api/notes/reminders", query: ["zone": zone.identifier, "days": String(days)])
    }

    /// One has been seen, so nothing else shows it again.
    public func sawTodoReminder(id: String, day: String, time: String) async throws {
        struct Seen: Encodable { let id: String; let day: String; let time: String }
        struct Said: Decodable { let seen: Bool }
        let _: Said = try await get(request("POST", "/api/notes/reminders/seen", body: try JSONEncoder().encode(Seen(id: id, day: day, time: time))))
    }

    /// This iPhone, to be woken when what it's to remind the person of changes.
    public func registerReminderDevice(token: String, sandbox: Bool) async throws {
        struct Device: Encodable { let token: String; let sandbox: Bool }
        struct Registered: Decodable { let registered: Bool }
        let _: Registered = try await get(request("PUT", "/api/reminders/device", body: try JSONEncoder().encode(Device(token: token, sandbox: sandbox))))
    }

    public func forgetReminderDevice() async throws {
        struct Removed: Decodable { let removed: Bool }
        let _: Removed = try await get(request("DELETE", "/api/reminders/device"))
    }

    /// The number for this phone's icon. Files that are shared are in it, since this app shows them.
    public func badge() async throws -> BadgeCount {
        try await get("/api/badge", query: ["files": "true"])
    }

    /// The person has looked at Mail, Chat or Calendar, and what the number is then.
    public func looked(at section: BadgeCount.Section) async throws -> BadgeCount {
        struct Looked: Encodable { let section: BadgeCount.Section }
        return try await get(request("POST", "/api/badge/looked", query: ["files": "true"], body: try JSONEncoder().encode(Looked(section: section))))
    }
}
