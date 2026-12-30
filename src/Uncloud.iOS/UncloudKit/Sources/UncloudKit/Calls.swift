import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Calls (docs/calls.md), as far as the iPhone app takes part in them: what's happening and rooms, and the host's side of
// being on one. The pictures and sound are LiveKit's library's, which only the app has.

/// A call that's going on.
public struct CallNow: Codable, Sendable, Hashable, Identifiable {
    public let title: String
    public let path: String
    public let startedAt: Date
    /// Who's on it, by name.
    public let people: [String]
    public var id: String { path }

    public init(title: String, path: String, startedAt: Date, people: [String]) {
        self.title = title
        self.path = path
        self.startedAt = startedAt
        self.people = people
    }
}

/// An event of today's with a call.
public struct CallToday: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let title: String?
    public let allDay: Bool
    public let start: Date
    public let path: String
    /// Who else is invited.
    public let with: [String]
    /// How many are on it now.
    public let on: Int

    public init(id: String, title: String?, allDay: Bool = false, start: Date, path: String, with: [String] = [], on: Int = 0) {
        self.id = id
        self.title = title
        self.allDay = allDay
        self.start = start
        self.path = path
        self.with = with
        self.on = on
    }
}

/// A room of the person's, there to be opened at any time.
public struct CallRoom: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    /// Nil for the person's own until they give it a name.
    public let name: String?
    public let own: Bool
    /// Whether guests ask to be let in.
    public let ask: Bool
    public let path: String
    /// All of its address, to send to somebody.
    public let link: String
    public let on: Int
    /// Who's asking to be let in, by name.
    public let waiting: [String]

    public init(id: String, name: String?, own: Bool = false, ask: Bool = true, path: String, link: String, on: Int = 0, waiting: [String] = []) {
        self.id = id
        self.name = name
        self.own = own
        self.ask = ask
        self.path = path
        self.link = link
        self.on = on
        self.waiting = waiting
    }
}

/// `GET /api/calls`.
public struct CallsPage: Codable, Sendable, Equatable {
    /// Whether anybody outside the house can open a link to a call here.
    public let reachable: Bool
    public let now: [CallNow]
    public let today: [CallToday]
    public let rooms: [CallRoom]

    public init(reachable: Bool = true, now: [CallNow] = [], today: [CallToday] = [], rooms: [CallRoom] = []) {
        self.reachable = reachable
        self.now = now
        self.today = today
        self.rooms = rooms
    }

    /// The same, with a room as it is now.
    public func with(_ room: CallRoom) -> CallsPage {
        CallsPage(reachable: reachable, now: now, today: today, rooms: rooms.map { $0.id == room.id ? room : $0 })
    }
}

/// Where a call is: a chat conversation's, or whatever link leads to it.
public enum CallRoute: Sendable, Hashable {
    case chat(String)
    case link(String)

    /// From its page's address on the host, such as `/call/maya`.
    public init?(path: String) {
        let parts = path.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        if parts.count == 3, parts[0] == "call", parts[1] == "chat", parts[2].count == 32, parts[2].allSatisfy(\.isHexDigit) {
            self = .chat(parts[2])
        } else if parts.count == 2, parts[0] == "call", (1...60).contains(parts[1].utf8.count), parts[1].utf8.allSatisfy(Self.isPlain) {
            self = .link(parts[1])
        } else {
            return nil
        }
    }

    /// From an event's link, if it's to a call on this Uncloud: opened here, whoever's signed in is themself on it. Nil for
    /// any other link, another Uncloud's among them.
    /// - Parameter at: What the host says links to its calls start with, which can be another address than the app's.
    public init?(link: URL, at: String?, address: HostAddress) {
        let text = link.absoluteString
        guard let base = [at, address.url.absoluteString].compactMap({ $0 }).first(where: { text.lowercased().hasPrefix($0.lowercased() + "/call/") })
        else { return nil }
        var path = text.dropFirst(base.count + "/call/".count)
        if path.last == "/" { path.removeLast() }
        // What an event's always is, which no room's name is taken for.
        guard path.utf8.count == 22, path.utf8.allSatisfy(Self.isPlain) else { return nil }
        self = .link(String(path))
    }

    private static func isPlain(_ byte: UInt8) -> Bool {
        switch byte {
        case UInt8(ascii: "a")...UInt8(ascii: "z"), UInt8(ascii: "A")...UInt8(ascii: "Z"), UInt8(ascii: "0")...UInt8(ascii: "9"),
             UInt8(ascii: "-"), UInt8(ascii: "_"): true
        default: false
        }
    }

    /// Where the host answers for it.
    var api: String {
        switch self {
        case .chat(let id): "/api/chat/conversations/\(id)/call"
        case .link(let path): "/api/call/at/\(path)"
        }
    }
}

/// What a link is to.
public struct CallAbout: Codable, Sendable, Equatable {
    public let title: String
    /// To send to somebody else; nil for a conversation's, which is only for whoever's in it.
    public let link: String?

    public init(title: String, link: String? = nil) {
        self.title = title
        self.link = link
    }
}

/// The way in to a call, once the host has let somebody in.
public struct CallPass: Codable, Sendable, Equatable {
    /// What the app says who it is with from then on.
    public let ticket: String
    /// What the video server knows them by.
    public let id: String
    public let url: String
    public let pass: String
    /// What everything on the call is encrypted with, which the video server is never given.
    public let key: String

    public init(ticket: String, id: String, url: String, pass: String, key: String) {
        self.ticket = ticket
        self.id = id
        self.url = url
        self.pass = pass
        self.key = key
    }
}

public struct CallPerson: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// Somebody without an account here.
    public let guest: Bool

    public init(id: String, name: String, guest: Bool = false) {
        self.id = id
        self.name = name
        self.guest = guest
    }
}

/// Somebody asking to be let in.
public struct CallKnock: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String

    public init(id: String, name: String) {
        self.id = id
        self.name = name
    }
}

/// A call as somebody on it sees it.
public struct CallView: Codable, Sendable, Equatable {
    /// `on`, `over`, `removed` when they've been taken off it, or `left`.
    public let state: String
    /// What to ask again with, to hear when it's different.
    public let version: Int64
    public let people: [CallPerson]
    public let knocking: [CallKnock]
    /// When it ends, once only guests are on it.
    public let endsAt: Date?

    public init(state: String = "on", version: Int64 = 0, people: [CallPerson] = [], knocking: [CallKnock] = [], endsAt: Date? = nil) {
        self.state = state
        self.version = version
        self.people = people
        self.knocking = knocking
        self.endsAt = endsAt
    }
}

/// How calls are put into words, as the web app puts them.
public enum CallWords {
    /// How long one has been going: "6 min", "1 hr 5 min".
    public static func since(_ start: Date, now: Date = Date()) -> String {
        let minutes = max(0, Int(now.timeIntervalSince(start) / 60))
        if minutes < 1 { return "just started" }
        if minutes < 60 { return "\(minutes) min" }
        return "\(minutes / 60) hr" + (minutes % 60 > 0 ? " \(minutes % 60) min" : "")
    }

    /// "Nana and Sam". Up to three are named, and how many more after that.
    public static func together(_ names: [String]) -> String {
        switch names.count {
        case 0: ""
        case 1: names[0]
        case 2, 3: names.dropLast().joined(separator: ", ") + " and " + names[names.count - 1]
        default: names.prefix(2).joined(separator: ", ") + " and \(names.count - 2) more"
        }
    }
}

extension UncloudClient {
    /// What's happening, today's events with a call, by this phone's day and clock, and the person's rooms.
    public func calls(on day: CalendarDay, zone: TimeZone) async throws -> CallsPage {
        try await get(request("GET", "/api/calls", items: [("day", day.description), ("zone", zone.identifier)]))
    }

    /// A call there and then, and where it is.
    public func newCall() async throws -> CallRoute {
        struct Made: Decodable { let path: String }
        let made: Made = try await get(request("POST", "/api/calls"))
        guard let route = CallRoute(path: made.path) else { throw UncloudError.notUncloud }
        return route
    }

    public func makeCallRoom(name: String) async throws -> CallRoom {
        try await get(request("POST", "/api/calls/rooms", body: try JSONEncoder().encode(["name": name])))
    }

    /// What's nil stays as it is.
    public func changeCallRoom(_ id: String, name: String? = nil, ask: Bool? = nil, newLink: Bool = false) async throws -> CallRoom {
        struct Change: Encodable { let name: String?; let ask: Bool?; let newLink: Bool }
        return try await get(request("PATCH", "/api/calls/rooms/\(id)", body: try JSONEncoder().encode(Change(name: name, ask: ask, newLink: newLink))))
    }

    public func deleteCallRoom(_ id: String) async throws { try await done(request("DELETE", "/api/calls/rooms/\(id)")) }

    // MARK: Being on one

    public func aboutCall(_ route: CallRoute) async throws -> CallAbout {
        struct Answer: Decodable { let title: String; let link: String?; let guest: Bool }
        let answer: Answer = try await get(request("GET", route.api))
        // The link opens for anybody, so a session that has ended is a stranger there rather than turned down.
        if answer.guest { throw Self.ended }
        return CallAbout(title: answer.title, link: answer.link)
    }

    /// Joins it, starting it if it isn't going on. Somebody signed in never waits at the door.
    public func joinCall(_ route: CallRoute) async throws -> CallPass {
        try await passed(request("POST", route.api + "/join", body: Data("{}".utf8)))
    }

    /// A new way in for somebody already on it whose line dropped, as who they were.
    public func joinCallAgain(_ ticket: String) async throws -> CallPass { try await passed(ticketed("again", ticket)) }

    private func passed(_ request: URLRequest) async throws -> CallPass {
        struct Answer: Decodable { let state: String; let ticket: String?; let id: String?; let url: String?; let pass: String?; let key: String? }
        let answer: Answer = try await get(request)
        guard answer.state == "in", let ticket = answer.ticket, let id = answer.id, let url = answer.url, let pass = answer.pass, let key = answer.key
        else { throw Self.ended }
        return CallPass(ticket: ticket, id: id, url: url, pass: pass, key: key)
    }

    private static let ended = UncloudError.signedOut("Your session has ended. Sign in again.")

    /// Says this phone is still on it, and answers when who's on or at the door isn't what it was, or in a little while.
    public func beatCall(_ ticket: String, version: Int64) async throws -> CallView {
        struct Beat: Encodable { let ticket: String; let version: Int64 }
        return try await get(request("POST", "/api/call/beat", body: try JSONEncoder().encode(Beat(ticket: ticket, version: version))))
    }

    public func leaveCall(_ ticket: String) async throws { try await done(ticketed("leave", ticket)) }

    /// Lets somebody at the door in, or turns them away.
    public func answerKnock(_ ticket: String, id: String, letIn: Bool) async throws {
        try await done(request("POST", "/api/call/answer", body: try JSONEncoder().encode(Answered(ticket: ticket, id: id, letIn: letIn))))
    }

    /// Takes a guest off it.
    public func removeFromCall(_ ticket: String, id: String) async throws {
        try await done(request("POST", "/api/call/remove", body: try JSONEncoder().encode(Answered(ticket: ticket, id: id, letIn: false))))
    }

    private struct Answered: Encodable { let ticket: String; let id: String; let letIn: Bool }

    private func ticketed(_ what: String, _ ticket: String) throws -> URLRequest {
        request("POST", "/api/call/\(what)", body: try JSONEncoder().encode(["ticket": ticket]))
    }

    // MARK: Notifications

    /// Says this iPhone is to be told when somebody's at the person's room: the push address Mail registers too, and
    /// whether Apple's sandbox reaches it.
    public func registerCallDevice(token: String, sandbox: Bool) async throws {
        struct Device: Encodable { let token: String; let sandbox: Bool }
        try await done(request("PUT", "/api/calls/device", body: try JSONEncoder().encode(Device(token: token, sandbox: sandbox))))
    }

    /// Says this iPhone is no longer to be told.
    public func forgetCallDevice() async throws { try await done(request("DELETE", "/api/calls/device")) }
}
