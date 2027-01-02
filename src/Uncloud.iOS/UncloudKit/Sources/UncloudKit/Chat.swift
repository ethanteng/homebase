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
    /// Whether the person may delete it, with everything in it. Nil from a host from before it said.
    public let canDelete: Bool?
    /// Nil from a host from before it said, as well as for a conversation nothing's been said in.
    public let last: ChatPreview?
    /// What this phone is told of here: `all`, `mentions` or `none`. Nil for a conversation the person isn't in, or
    /// from a host from before notifications.
    public let notify: String?
    /// What groups a channel with others (docs/chat.md, Tags). Nil from a host from before tags.
    public let tags: [String]?
    /// How many are on its call now (docs/calls.md), for whoever is in it. Nil from a host from before calls.
    public let call: Int?
    /// The space a channel is in, by id (docs/chat.md, Spaces).
    public let space: String?
    /// How the person stands with direct messages that have a guest in them: a `ChatDirectState`. Nil for any other
    /// conversation, and from a host from before them.
    public let state: String?

    public var isChannel: Bool { kind == "channel" }

    /// Whether the person can write in it: in it, and, with a guest in it, not waiting on them or cut off from them.
    public var canWrite: Bool {
        joined && !archived && (state == nil || state == ChatDirectState.new || state == ChatDirectState.open)
    }

    /// Whether they can react and call there, which waits for a request to be accepted.
    public var canReach: Bool { canWrite && state != ChatDirectState.new }

    /// Whether they can change or delete what they wrote, which they can while it waits to be accepted too.
    public var canChangeOwn: Bool { canReach || joined && !archived && state == ChatDirectState.waiting }

    enum CodingKeys: String, CodingKey {
        case id, kind, name, topic, everyone, archived, joined, people, readTo, unread, mentions, lastMessage,
             lastMessageAt, closed, canArchive, canDelete, last, notify, tags, call, space, state
        case isPrivate = "private"
    }

    public init(id: String, kind: String = "channel", name: String? = nil, topic: String? = nil, isPrivate: Bool = false,
                everyone: Bool = false, archived: Bool = false, joined: Bool = true, people: [String] = [], readTo: Int64 = 0,
                unread: Int = 0, mentions: Int = 0, lastMessage: Int64 = 0, lastMessageAt: Date? = nil, closed: Bool = false,
                canArchive: Bool = false, canDelete: Bool? = nil, last: ChatPreview? = nil, notify: String? = nil,
                tags: [String]? = nil, call: Int? = nil, space: String? = nil, state: String? = nil) {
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
        self.canDelete = canDelete
        self.last = last
        self.notify = notify
        self.tags = tags
        self.call = call
        self.space = space
        self.state = state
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

/// How the person stands with direct messages that have a guest in them (docs/chat.md, Direct messages with guests), as
/// the host names it.
public enum ChatDirectState {
    /// Nothing written yet: the first message is a request.
    public static let new = "new"
    /// The person's request, not accepted so far.
    public static let waiting = "waiting"
    /// Somebody's request to the person.
    public static let request = "request"
    public static let open = "open"
    /// The other blocked by the person.
    public static let blocked = "blocked"
    /// Over: they share nothing any more, or the other has blocked the person, which isn't said.
    public static let ended = "ended"
}

/// Channels that stand on their own (docs/chat.md, Spaces), as far as the app shows them.
public struct ChatSpace: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// What somebody asking to join is asked, for an administrator.
    public let question: String?
    /// How many have asked to join and haven't been answered, for an administrator; 0 for anybody else.
    public let requests: Int

    public init(id: String, name: String, question: String? = nil, requests: Int = 0) {
        self.id = id
        self.name = name
        self.question = question
        self.requests = requests
    }
}

/// Somebody who has asked to join a space, with what they answered if it asks something.
public struct ChatRequest: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    public let answer: String?
    public let askedAt: Date

    public init(id: String, name: String, answer: String? = nil, askedAt: Date) {
        self.id = id
        self.name = name
        self.answer = answer
        self.askedAt = askedAt
    }
}

/// What this app searches GIPHY with while GIFs are on: its own key, and the highest rating to ask for (docs/chat.md, GIFs).
public struct ChatGifSettings: Codable, Sendable, Equatable {
    public let key: String
    /// g, pg, pg-13 or r.
    public let rating: String

    public init(key: String, rating: String) {
        self.key = key
        self.rating = rating
    }
}

/// `GET /api/chat`.
public struct ChatOverview: Codable, Sendable, Equatable {
    public let cursor: Int64
    public let me: ChatPerson
    public let conversations: [ChatConversation]
    /// Open channels the person isn't in, to look in on and join.
    public let channels: [ChatConversation]
    public let people: [ChatPerson]
    /// How many threads the person follows have replies they haven't seen. Nil from a host from before threads.
    public let threads: Int?
    /// What to search GIPHY with, while GIFs are on here and this host has the iPhone's key; nil otherwise.
    public let gifs: ChatGifSettings?
    /// Whether conversations here have calls. Nil from a host from before them.
    public let calls: Bool?
    /// The spaces the person is in; for an administrator, every one. Nil from a host from before spaces.
    public let spaces: [ChatSpace]?
    /// Whether they let people into spaces.
    public let admin: Bool?
    /// Who they can write to, by id, the guests they share something with included. Nil from a host from before those could be.
    public let canMessage: [String]?
    /// Who they've blocked, by id. Nil from a host from before blocking.
    public let blocked: [String]?

    public init(cursor: Int64, me: ChatPerson, conversations: [ChatConversation], channels: [ChatConversation] = [],
                people: [ChatPerson], threads: Int? = nil, gifs: ChatGifSettings? = nil, calls: Bool? = nil,
                spaces: [ChatSpace]? = nil, admin: Bool? = nil, canMessage: [String]? = nil, blocked: [String]? = nil) {
        self.cursor = cursor
        self.me = me
        self.conversations = conversations
        self.channels = channels
        self.people = people
        self.threads = threads
        self.gifs = gifs
        self.calls = calls
        self.spaces = spaces
        self.admin = admin
        self.canMessage = canMessage
        self.blocked = blocked
    }

    /// The same list with something changed: conversations, or how many threads have something new.
    public func with(conversations: [ChatConversation]? = nil, threads: Int? = nil) -> ChatOverview {
        ChatOverview(cursor: cursor, me: me, conversations: conversations ?? self.conversations, channels: channels,
                     people: people, threads: threads ?? self.threads, gifs: gifs, calls: calls, spaces: spaces, admin: admin,
                     canMessage: canMessage, blocked: blocked)
    }

    /// The accounts with Chat, but for the person: who can be added to a channel.
    public var accounts: [ChatPerson] { people.filter { $0.active && !$0.guest && $0.id != me.id } }

    /// Who the person can write to, in the host's order, which is by name: every account, and the guests they share a channel or a space with.
    public var writable: [ChatPerson] {
        guard let canMessage else { return accounts }
        let ids = Set(canMessage)
        return people.filter { ids.contains($0.id) }
    }

    public func canWrite(to person: ChatPerson) -> Bool {
        canMessage.map { $0.contains(person.id) } ?? (person.active && !person.guest && person.id != me.id)
    }

    /// Whether the person can block somebody, or stop: only guests are blocked by an account.
    public func canBlock(_ person: ChatPerson) -> Bool { blocked != nil && person.guest && person.active && person.id != me.id }

    public func hasBlocked(_ person: ChatPerson) -> Bool { blocked?.contains(person.id) ?? false }

    /// The name of the space a channel is in, where the person is shown it.
    public func spaceName(of conversation: ChatConversation) -> String? {
        conversation.space.flatMap { id in spaces?.first { $0.id == id }?.name }
    }

    /// The spaces somebody is waiting to be let into, for an administrator.
    public var spacesAsked: [ChatSpace] { admin == true ? (spaces ?? []).filter { $0.requests > 0 } : [] }

    /// The list as the app shows it: what's been used most recently first, without direct messages that were closed.
    public var recent: [ChatConversation] {
        conversations.filter { !$0.closed }.sorted { ($0.lastMessage, $0.id) > ($1.lastMessage, $1.id) }
    }

    /// The conversations in an earlier reading of the list that aren't in this one: deleted, or ones the person was
    /// taken out of. A channel left that can still be looked in on hasn't gone.
    public func gone(since before: ChatOverview) -> Set<String> {
        Set((before.conversations + before.channels).map(\.id)).subtracting((conversations + channels).map(\.id))
    }

    /// Orders overlapping reads of the list. The host's cursor can go backwards after a restore, so order
    /// the requests here instead of rejecting an answer by its cursor.
    public struct Refreshes {
        private var requested = 0
        private var applied = 0

        public init() {}

        public mutating func begin() -> Int {
            requested += 1
            return requested
        }

        /// The conversations that have gone, or nil if a newer request's answer was already applied.
        public mutating func accept(_ request: Int, now: ChatOverview, before: ChatOverview?) -> Set<String>? {
            guard request > applied else { return nil }
            applied = request
            return before.map { now.gone(since: $0) } ?? []
        }
    }

    /// For the Chat tab on a phone whose icon doesn't count Chat: new direct messages, mentions, and threads with
    /// something new.
    public var attention: Int { conversations.reduce(threads ?? 0) { $0 + $1.attention } }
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

/// A message's thread, as the person asking sees it (docs/chat.md, Threads): how many replies, when the last came, who
/// last replied (the most recent first, up to three), whether they follow it, and how many they haven't seen.
public struct ChatReplies: Codable, Sendable, Hashable {
    public let count: Int
    public let lastAt: Date?
    public let people: [String]
    public let following: Bool
    public let unread: Int

    public init(count: Int, lastAt: Date? = nil, people: [String] = [], following: Bool = false, unread: Int = 0) {
        self.count = count
        self.lastAt = lastAt
        self.people = people
        self.following = following
        self.unread = unread
    }
}

/// One emoji on a message, and who reacted with it, the first first.
public struct ChatReaction: Codable, Sendable, Hashable, Identifiable {
    public let emoji: String
    public let people: [String]
    public var id: String { emoji }

    public init(emoji: String, people: [String]) {
        self.emoji = emoji
        self.people = people
    }
}

/// A GIF, as GIPHY gave it: its id there, its size, its title, and who put it on GIPHY. Never the address of its picture,
/// which GIPHY's rules don't allow keeping: the app asks GIPHY for it by id when it shows the GIF.
public struct ChatGif: Codable, Sendable, Hashable {
    public let id: String
    public let width: Int
    public let height: Int
    public let title: String?
    public let user: String?

    public init(id: String, width: Int, height: Int, title: String? = nil, user: String? = nil) {
        self.id = id
        self.width = width
        self.height = height
        self.title = title
        self.user = user
    }
}

/// A message, with mentions in its body as `<@id>`. A deleted one keeps its place, with nothing in it, and its thread.
public struct ChatMessage: Codable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let conversation: String
    public let author: String
    public let body: String
    public let createdAt: Date
    public let editedAt: Date?
    public let deleted: Bool
    public let attachments: [ChatAttachment]
    /// For a reply, the message its thread is on.
    public let thread: Int64?
    /// For a reply, whether it was sent to the conversation too. Nil from a host from before threads.
    public let shown: Bool?
    /// For a message with replies, its thread as the person asking sees it.
    public let replies: ChatReplies?
    /// Each emoji somebody reacted with, in the order first chosen. Nil from a host from before reactions.
    public let reactions: [ChatReaction]?
    /// For a message that's a GIF.
    public let gif: ChatGif?
    /// For a reply shown in the conversation too, the start of what it answers.
    public let answers: ChatPreview?
    /// That somebody started a call there. Nil from a host from before calls.
    public let call: Bool?

    public init(id: Int64, conversation: String, author: String, body: String, createdAt: Date, editedAt: Date? = nil,
                deleted: Bool = false, attachments: [ChatAttachment] = [], thread: Int64? = nil, shown: Bool? = nil,
                replies: ChatReplies? = nil, reactions: [ChatReaction]? = nil, gif: ChatGif? = nil, answers: ChatPreview? = nil,
                call: Bool? = nil) {
        self.id = id
        self.conversation = conversation
        self.author = author
        self.body = body
        self.createdAt = createdAt
        self.editedAt = editedAt
        self.deleted = deleted
        self.attachments = attachments
        self.thread = thread
        self.shown = shown
        self.replies = replies
        self.reactions = reactions
        self.gif = gif
        self.answers = answers
        self.call = call
    }

    /// That a call was started, said in a line of its own, unless somebody has had something to say to it.
    public var isCallLine: Bool { call == true && !deleted && replies == nil && (reactions ?? []).isEmpty }

    /// A reply sent to the conversation too, shown there with what it answers.
    public var isShownReply: Bool { thread != nil && shown == true }

    /// The message whose thread this is in: its own, or for a reply, the one it replies in.
    public var threadId: Int64 { thread ?? id }
}

/// `GET /api/chat/messages/{id}/thread`: the message a thread is on and a page of its replies, oldest first.
public struct ChatThread: Codable, Sendable {
    public let message: ChatMessage
    public let replies: [ChatMessage]
    public let people: [String: ChatPerson]
    /// Whether there are more in the direction asked.
    public let more: Bool
    public let readTo: Int64
    public let following: Bool
}

/// A thread the person follows: its message and its newest reply.
public struct ChatFollowed: Codable, Sendable, Hashable, Identifiable {
    public let message: ChatMessage
    public let latest: ChatMessage
    public var id: Int64 { message.id }
}

/// `GET /api/chat/threads`: the threads the person follows, the one with the newest reply first.
public struct ChatThreads: Codable, Sendable {
    public let threads: [ChatFollowed]
    public let people: [String: ChatPerson]
    public let more: Bool

    public init(threads: [ChatFollowed], people: [String: ChatPerson], more: Bool) {
        self.threads = threads
        self.people = people
        self.more = more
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
    /// A thread the person follows changed, or how far they've read in one. Nil from a host from before threads.
    public let threads: Bool?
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
    /// account in #general. Asked as the iPhone app, which is given its own GIPHY key, never the web's.
    public func chat() async throws -> ChatOverview {
        try await get(request("GET", "/api/chat", items: [("app", "iphone")]))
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

    /// Sends a message: words and files, or a GIF on its own. With `thread`, it's a reply in the thread of that message,
    /// sent to the conversation too when `shown`.
    public func sendChat(_ body: String, attachments: [String] = [], gif: ChatGif? = nil, thread: Int64? = nil, shown: Bool = false,
                         in conversation: String) async throws -> ChatMessage {
        struct Message: Encodable {
            let body: String
            let attachments: [String]
            let gif: ChatGif?
            let thread: Int64?
            let shown: Bool?
        }
        return try await send(json: Message(body: body, attachments: attachments, gif: gif, thread: thread,
                                            shown: thread == nil ? nil : shown),
                              "POST", "/api/chat/conversations/\(conversation)/messages")
    }

    /// A thread, from its message or any reply in it: the message and a page of replies, the newest, or those before or
    /// after one.
    public func chatThread(_ message: Int64, before: Int64? = nil, after: Int64? = nil, limit: Int? = nil) async throws
        -> ChatThread {
        try await get(request("GET", "/api/chat/messages/\(message)/thread",
                              items: [("before", before.map(String.init)), ("after", after.map(String.init)),
                                      ("limit", limit.map(String.init))]))
    }

    /// How far the person has read in a thread.
    public func readChatThread(_ message: Int64, to reply: Int64) async throws {
        struct Read: Encodable { let to: Int64 }
        try await acknowledged(request("POST", "/api/chat/messages/\(message)/read", body: try JSONEncoder().encode(Read(to: reply))))
    }

    /// Follows a thread, or stops following it.
    public func followChatThread(_ message: Int64, _ on: Bool) async throws {
        struct Follow: Encodable { let on: Bool }
        try await acknowledged(request("PUT", "/api/chat/messages/\(message)/follow", body: try JSONEncoder().encode(Follow(on: on))))
    }

    /// The threads the person follows, the newest reply first, or the page after a thread whose newest reply is `before`.
    public func chatThreads(before: Int64? = nil) async throws -> ChatThreads {
        try await get(request("GET", "/api/chat/threads", items: [("before", before.map(String.init))]))
    }

    /// Reacts to a message with an emoji, or takes the reaction back; the message as it is now.
    public func reactChat(_ message: Int64, emoji: String, on: Bool) async throws -> ChatMessage {
        struct Reaction: Encodable { let emoji: String; let on: Bool }
        return try await send(json: Reaction(emoji: emoji, on: on), "PUT", "/api/chat/messages/\(message)/reactions")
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

    /// Deletes a channel for everybody, with its messages and their files.
    public func deleteChannel(_ id: String) async throws {
        try await acknowledged(request("DELETE", "/api/chat/conversations/\(id)"))
    }

    /// Takes direct messages out of the list until somebody writes in them again.
    public func closeDirect(_ id: String) async throws {
        try await acknowledged(request("POST", "/api/chat/conversations/\(id)/close"))
    }

    /// Accepts somebody's request to write to the person, or turns it down, which they aren't told.
    public func answerDirect(_ id: String, accept: Bool) async throws -> ChatConversation {
        struct Answer: Encodable { let accept: Bool }
        return try await send(json: Answer(accept: accept), "POST", "/api/chat/conversations/\(id)/answer")
    }

    /// Blocks a guest, so neither can write to the other, or stops blocking them.
    public func blockInChat(_ person: String, _ on: Bool) async throws {
        struct Block: Encodable { let on: Bool }
        try await acknowledged(request("PUT", "/api/chat/people/\(person)/block", body: try JSONEncoder().encode(Block(on: on))))
    }

    /// Who's waiting to be let into a space, the last to ask first. For an administrator.
    public func chatRequests(for space: String) async throws -> [ChatRequest] {
        struct Requests: Decodable { let requests: [ChatRequest] }
        let answer: Requests = try await get("/api/chat/spaces/\(space)/requests")
        return answer.requests
    }

    /// Lets somebody who asked into a space, or turns them away.
    public func answerChatRequest(_ person: String, for space: String, letIn: Bool) async throws {
        struct Answer: Encodable { let letIn: Bool }
        try await acknowledged(request("POST", "/api/chat/spaces/\(space)/requests/\(person)",
                                       body: try JSONEncoder().encode(Answer(letIn: letIn))))
    }

    public func addToChannel(_ id: String, people: [String]) async throws -> ChatConversation {
        struct People: Encodable { let people: [String] }
        return try await send(json: People(people: people), "POST", "/api/chat/conversations/\(id)/people")
    }

    /// A channel's name, topic or tags, or whether it's archived; what's nil stays as it is.
    public func changeChannel(_ id: String, name: String? = nil, topic: String? = nil, archived: Bool? = nil,
                              tags: [String]? = nil, expectedTags: [String]? = nil) async throws -> ChatConversation {
        struct Change: Encodable {
            let name: String?
            let topic: String?
            let archived: Bool?
            let tags: [String]?
            let expectedTags: [String]?
        }
        return try await send(json: Change(name: name, topic: topic, archived: archived, tags: tags, expectedTags: expectedTags),
                              "PATCH", "/api/chat/conversations/\(id)")
    }

    /// Whether tags not saved yet would let in guests of channels this person isn't shown, which aren't named.
    public func chatTagsUnseen(_ tags: [String], for id: String) async throws -> Bool {
        struct Answer: Decodable { let unseen: Bool }
        let answer: Answer = try await get(request("GET", "/api/chat/conversations/\(id)/unseen", items: tags.map { ("tag", $0) }))
        return answer.unseen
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
