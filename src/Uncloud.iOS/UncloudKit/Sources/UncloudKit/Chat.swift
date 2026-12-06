import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Chat (docs/chat.md, The API), as far as the iPhone app reads and acts on it. Everything is as the person signed in
// sees it: the host answers for no conversation they can't see.

/// Somebody as the chat shows them: the name their account shows, never their username.
public struct ChatPerson: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// Somebody without an account, asked into a channel by link.
    public let guest: Bool
    /// False once they can't be written to or added: turned off, deleted, or Chat off for them.
    public let active: Bool

    public init(id: String, name: String, guest: Bool = false, active: Bool = true) {
        self.id = id
        self.name = name
        self.guest = guest
        self.active = active
    }
}

/// What a conversation last said: who, the start of it on one line, and how many files came with it.
public struct ChatPreview: Codable, Sendable, Hashable {
    public let author: String
    /// With mentions as `<@id>`, to be shown with names.
    public let text: String
    public let attachments: Int

    public init(author: String, text: String, attachments: Int = 0) {
        self.author = author
        self.text = text
        self.attachments = attachments
    }
}

/// A channel or direct messages, as the person sees it.
public struct ChatConversation: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    /// `channel` or `direct`.
    public let kind: String
    public let name: String?
    public let topic: String?
    public let isPrivate: Bool
    /// #general, which everybody with Chat is in.
    public let everyone: Bool
    public let archived: Bool
    /// In it, rather than looking in at an open channel.
    public let joined: Bool
    public let people: [String]
    public let readTo: Int64
    public let unread: Int
    public let mentions: Int
    public let lastMessage: Int64
    public let lastMessageAt: Date?
    /// Direct messages taken out of the list until somebody writes in them again.
    public let closed: Bool
    public let canArchive: Bool
    /// Nil from a host from before it said, as well as for a conversation nothing's been said in.
    public let last: ChatPreview?
    /// What this phone is told of here: `all`, `mentions` or `none`. Nil for a conversation the person isn't in, or
    /// from a host from before notifications.
    public let notify: String?

    public var isChannel: Bool { kind == "channel" }

    enum CodingKeys: String, CodingKey {
        case id, kind, name, topic, everyone, archived, joined, people, readTo, unread, mentions, lastMessage,
             lastMessageAt, closed, canArchive, last, notify
        case isPrivate = "private"
    }

    public init(id: String, kind: String = "channel", name: String? = nil, topic: String? = nil, isPrivate: Bool = false,
                everyone: Bool = false, archived: Bool = false, joined: Bool = true, people: [String] = [], readTo: Int64 = 0,
                unread: Int = 0, mentions: Int = 0, lastMessage: Int64 = 0, lastMessageAt: Date? = nil, closed: Bool = false,
                canArchive: Bool = false, last: ChatPreview? = nil, notify: String? = nil) {
        self.id = id
        self.kind = kind
        self.name = name
        self.topic = topic
        self.isPrivate = isPrivate
        self.everyone = everyone
        self.archived = archived
        self.joined = joined
        self.people = people
        self.readTo = readTo
        self.unread = unread
        self.mentions = mentions
        self.lastMessage = lastMessage
        self.lastMessageAt = lastMessageAt
        self.closed = closed
        self.canArchive = canArchive
        self.last = last
        self.notify = notify
    }

    /// What it's called: a channel's name, or for direct messages who else is in it.
    public func title(me: String, people known: [String: ChatPerson]) -> String {
        if isChannel { return name ?? "channel" }
        let others = people.filter { $0 != me }.map { known[$0]?.name ?? "Somebody" }
        if others.isEmpty { return known[me].map { "\($0.name) (you)" } ?? "Just you" }
        if others.count == 1 { return others[0] }
        // As the web app's nameTogether does: up to three named, and how many more after that. Joined by hand, since
        // Linux's Foundation, which builds this package too, has no ListFormatter.
        if others.count <= 3 { return others.dropLast().joined(separator: ", ") + " and " + others[others.count - 1] }
        return others.prefix(2).joined(separator: ", ") + " and \(others.count - 2) more"
    }

    /// What needs the person's attention in it: new direct messages, and in a channel what mentions them. A closed one
    /// isn't in the list, so it counts for nothing until somebody writes in it again.
    public var attention: Int { closed ? 0 : isChannel ? mentions : unread }
}

/// `GET /api/chat`.
public struct ChatOverview: Codable, Sendable, Equatable {
    public let cursor: Int64
    public let me: ChatPerson
    public let conversations: [ChatConversation]
    /// Open channels the person isn't in, to look in on and join.
    public let channels: [ChatConversation]
    public let people: [ChatPerson]

    public init(cursor: Int64, me: ChatPerson, conversations: [ChatConversation], channels: [ChatConversation] = [],
                people: [ChatPerson]) {
        self.cursor = cursor
        self.me = me
        self.conversations = conversations
        self.channels = channels
        self.people = people
    }

    /// The list as the app shows it: what's been used most recently first, without direct messages that were closed.
    public var recent: [ChatConversation] {
        conversations.filter { !$0.closed }.sorted { ($0.lastMessage, $0.id) > ($1.lastMessage, $1.id) }
    }

    /// For the badge on the Chat tab.
    public var attention: Int { conversations.reduce(0) { $0 + $1.attention } }
}

/// A file sent with a message.
public struct ChatAttachment: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    public let size: Int64
    /// image, video, audio, pdf or text, for how it's shown; nil for what's only downloaded.
    public let kind: String?

    public init(id: String, name: String, size: Int64, kind: String?) {
        self.id = id
        self.name = name
        self.size = size
        self.kind = kind
    }
}

/// A message, with mentions in its body as `<@id>`. A deleted one keeps its place, with nothing in it.
public struct ChatMessage: Codable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let conversation: String
    public let author: String
    public let body: String
    public let createdAt: Date
    public let editedAt: Date?
    public let deleted: Bool
    public let attachments: [ChatAttachment]

    public init(id: Int64, conversation: String, author: String, body: String, createdAt: Date, editedAt: Date? = nil,
                deleted: Bool = false, attachments: [ChatAttachment] = []) {
        self.id = id
        self.conversation = conversation
        self.author = author
        self.body = body
        self.createdAt = createdAt
        self.editedAt = editedAt
        self.deleted = deleted
        self.attachments = attachments
    }
}

/// A page of a conversation's messages, oldest first.
public struct ChatMessages: Codable, Sendable {
    public let messages: [ChatMessage]
    /// Everybody who wrote or is mentioned in them.
    public let people: [String: ChatPerson]
    /// Whether there are more in the direction asked.
    public let more: Bool
    public let readTo: Int64
}

/// `GET /api/chat/changes`: the conversations whose messages changed, and whether the list needs reading again.
public struct ChatChanges: Codable, Sendable {
    public let cursor: Int64
    public let conversations: [String]
    public let list: Bool
    public let many: Bool
    public let reset: Bool
}

/// A file on its way to being attached, by the id to send it with.
public struct ChatUpload: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    public let size: Int64
    public let kind: String?
}

extension UncloudClient {
    /// The person's conversations, the open channels they could join, and the people they can see. Opening Chat puts an
    /// account in #general.
    public func chat() async throws -> ChatOverview {
        try await get("/api/chat")
    }

    public func chatConversation(_ id: String) async throws -> ChatConversation {
        try await get("/api/chat/conversations/\(id)")
    }

    /// A page of messages: the newest, or those before or after one.
    public func chatMessages(in conversation: String, before: Int64? = nil, after: Int64? = nil, limit: Int? = nil) async throws
        -> ChatMessages {
        try await get(request("GET", "/api/chat/conversations/\(conversation)/messages",
                              items: [("before", before.map(String.init)), ("after", after.map(String.init)),
                                      ("limit", limit.map(String.init))]))
    }

    public func sendChat(_ body: String, attachments: [String] = [], in conversation: String) async throws -> ChatMessage {
        struct Message: Encodable { let body: String; let attachments: [String] }
        return try await send(json: Message(body: body, attachments: attachments), "POST",
                              "/api/chat/conversations/\(conversation)/messages")
    }

    public func editChat(_ message: Int64, body: String) async throws -> ChatMessage {
        struct Edit: Encodable { let body: String }
        return try await send(json: Edit(body: body), "PATCH", "/api/chat/messages/\(message)")
    }

    public func deleteChat(_ message: Int64) async throws {
        try await acknowledged(request("DELETE", "/api/chat/messages/\(message)"))
    }

    /// How far the person has read.
    public func readChat(_ conversation: String, to message: Int64) async throws {
        struct Read: Encodable { let to: Int64 }
        try await acknowledged(request("POST", "/api/chat/conversations/\(conversation)/read",
                                       body: try JSONEncoder().encode(Read(to: message))))
    }

    /// What changed since the cursor an earlier answer gave. Waits up to `wait` seconds (at most 30) for something to.
    public func chatChanges(since cursor: Int64, wait: Int = 25) async throws -> ChatChanges {
        var request = request("GET", "/api/chat/changes", items: [("since", String(cursor)), ("wait", String(wait))])
        // The host holds the answer while nothing changes; the request waits longer than it does.
        request.timeoutInterval = TimeInterval(wait + 20)
        return try await get(request)
    }

    /// A file to attach, sent as it is, by the name it's to have.
    public func uploadChat(_ data: Data, name: String) async throws -> ChatUpload {
        var request = request("POST", "/api/chat/uploads", query: ["name": name])
        request.httpBody = data
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        // Pictures and videos from the phone can be large, and Funnel is not quick.
        request.timeoutInterval = 300
        return try await get(request)
    }

    /// The request for an attachment, for `Transfers` to carry out or for a picture to be shown.
    public func chatAttachmentRequest(_ id: String, download: Bool = false) -> URLRequest {
        var request = request("GET", "/api/chat/attachments/\(id)", items: [("download", download ? "true" : nil)])
        request.timeoutInterval = 120
        return request
    }

    /// An attachment's bytes, for a picture shown in a conversation.
    public func chatAttachmentData(_ id: String) async throws -> Data {
        let (data, response) = try await send(chatAttachmentRequest(id))
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
        return data
    }

    public func makeChannel(name: String, topic: String? = nil, isPrivate: Bool, people: [String]) async throws -> ChatConversation {
        struct Channel: Encodable {
            let name: String
            let topic: String?
            let `private`: Bool
            let people: [String]
        }
        return try await send(json: Channel(name: name, topic: topic, private: isPrivate, people: people), "POST",
                              "/api/chat/conversations")
    }

    /// Direct messages with these people, the same ones again if there already are some.
    public func startDirect(with people: [String]) async throws -> ChatConversation {
        struct Direct: Encodable { let kind = "direct"; let people: [String] }
        return try await send(json: Direct(people: people), "POST", "/api/chat/conversations")
    }

    public func joinChannel(_ id: String) async throws -> ChatConversation {
        try await get(request("POST", "/api/chat/conversations/\(id)/join"))
    }

    public func leaveChannel(_ id: String) async throws {
        try await acknowledged(request("POST", "/api/chat/conversations/\(id)/leave"))
    }

    /// Takes direct messages out of the list until somebody writes in them again.
    public func closeDirect(_ id: String) async throws {
        try await acknowledged(request("POST", "/api/chat/conversations/\(id)/close"))
    }

    public func addToChannel(_ id: String, people: [String]) async throws -> ChatConversation {
        struct People: Encodable { let people: [String] }
        return try await send(json: People(people: people), "POST", "/api/chat/conversations/\(id)/people")
    }

    /// A channel's name or topic, or whether it's archived; what's nil stays as it is.
    public func changeChannel(_ id: String, name: String? = nil, topic: String? = nil, archived: Bool? = nil) async throws
        -> ChatConversation {
        struct Change: Encodable {
            let name: String?
            let topic: String?
            let archived: Bool?
        }
        return try await send(json: Change(name: name, topic: topic, archived: archived), "PATCH", "/api/chat/conversations/\(id)")
    }

    /// What this phone is told of in a conversation: `all`, `mentions` or `none`.
    public func setChatNotify(_ id: String, to notify: String) async throws -> ChatConversation {
        struct Notify: Encodable { let notify: String }
        return try await send(json: Notify(notify: notify), "PUT", "/api/chat/conversations/\(id)/notify")
    }

    /// Says this iPhone is to be told of new messages: the push address Mail registers too, and whether Apple's sandbox
    /// reaches it.
    public func registerChatDevice(token: String, sandbox: Bool) async throws {
        struct Device: Encodable {
            let token: String
            let sandbox: Bool
        }
        try await acknowledged(request("PUT", "/api/chat/device", body: try JSONEncoder().encode(Device(token: token, sandbox: sandbox))))
    }

    /// Says this iPhone is no longer to be told of new messages.
    public func forgetChatDevice() async throws {
        try await acknowledged(request("DELETE", "/api/chat/device"))
    }

    // MARK: Requests

    private func send<Body: Encodable, Value: Decodable>(json body: Body, _ method: String, _ path: String) async throws -> Value {
        try await get(request(method, path, body: try JSONEncoder().encode(body)))
    }

    private func acknowledged(_ request: URLRequest) async throws {
        let (data, response) = try await send(request)
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
    }
}
