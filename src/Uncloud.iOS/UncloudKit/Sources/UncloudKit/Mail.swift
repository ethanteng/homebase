import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Mail (docs/mail.md, The API), as far as the iPhone app reads and acts on it. Everything is the
// person's own copy on the host: the host answers for nobody else's.

/// A mailbox to list: every account's inbox together, or one account's folder or Gmail label. Its id is
/// given back as it came, to ask for its conversations.
public struct MailMailbox: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// What it's for: inbox, starred, sent, drafts, junk, trash, all or archive; nil for a folder or label.
    public let role: String?
    /// Conversations in it with something unread, where that's worth showing.
    public let unread: Int?

    public init(id: String, name: String, role: String?, unread: Int?) {
        self.id = id
        self.name = name
        self.role = role
        self.unread = unread
    }

    /// The folder's name at the provider, for a mailbox that's one, as moving something there names it.
    public var folder: String? { Self.named(id, "folder") }
    /// The Gmail label's name, for a mailbox that's one.
    public var label: String? { Self.named(id, "label") }

    private static func named(_ id: String, _ kind: String) -> String? {
        guard let marker = id.range(of: ":\(kind):") else { return nil }
        return String(id[marker.upperBound...])
    }
}

/// One account's own mailboxes.
public struct MailAccountMailboxes: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let address: String?
    /// False for a copy kept after its account was disconnected: it can be read, and its Trash emptied.
    public let connected: Bool
    public let gmail: Bool
    public let mailboxes: [MailMailbox]
}

/// `GET /api/mail/mailboxes`.
public struct MailMailboxes: Codable, Sendable, Equatable {
    /// Where to ask what's changed from.
    public let cursor: Int64
    public let together: [MailMailbox]
    public let accounts: [MailAccountMailboxes]
}

/// A conversation as a list shows it.
public struct MailConversationSummary: Codable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let account: String
    public let subject: String?
    /// Who it's from, by name, as few as say who wrote.
    public let from: [String]
    public let snippet: String?
    public let messages: Int
    public let unread: Bool
    /// Starred: the \Flagged mark, which Gmail shows as a star.
    public let flagged: Bool
    public let attachments: Bool
    public let latest: Date
    public let labels: [String]

    public init(id: Int64, account: String, subject: String?, from: [String], snippet: String?, messages: Int, unread: Bool,
                flagged: Bool, attachments: Bool, latest: Date, labels: [String]) {
        self.id = id
        self.account = account
        self.subject = subject
        self.from = from
        self.snippet = snippet
        self.messages = messages
        self.unread = unread
        self.flagged = flagged
        self.attachments = attachments
        self.latest = latest
        self.labels = labels
    }
}

/// A page of a mailbox's conversations, newest first.
public struct MailConversationPage: Codable, Sendable {
    public let cursor: Int64
    public let conversations: [MailConversationSummary]
    /// What to give as `before` for the page after this one, or nil at the end.
    public let next: String?
}

/// Somebody a message is from or to.
public struct MailPerson: Codable, Sendable, Hashable {
    public let name: String?
    public let address: String

    public init(name: String?, address: String) {
        self.name = name
        self.address = address
    }

    /// Their name, or else their address: a name of nothing but spaces is no name, as on the web (`personName`).
    public var shown: String {
        let trimmed = (name ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? address : trimmed
    }
}

/// Something attached to a message, by its number among all the message's parts.
public struct MailAttachment: Codable, Sendable, Hashable, Identifiable {
    public let part: Int
    public let name: String?
    public let type: String
    public let size: Int64?

    public var id: Int { part }
}

/// One message of a conversation, as it's read.
public struct MailMessage: Codable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let account: String
    public let messageId: String?
    public let from: [MailPerson]
    public let to: [MailPerson]
    public let cc: [MailPerson]
    /// Who it asks replies to go to, where that isn't who it's from.
    public let replyTo: [MailPerson]
    /// The addresses the provider delivered it to (Delivered-To), which say which alias it came to.
    public let deliveredTo: [String]
    public let subject: String?
    public let date: Date
    public let unread: Bool
    public let flagged: Bool
    public let labels: [String]
    /// Where it is at the provider, by folder name.
    public let folders: [String]
    /// When it went into Uncloud's Trash, if it's there.
    public let deletedAt: Date?
    /// Whether the copy has it whole yet: its details come first, the message itself after.
    public let downloaded: Bool
    /// Its words, as text; nil until it's downloaded.
    public let text: String?
    /// Whether it was written in HTML, which is shown as the host's cleaned page rather than this text.
    public let html: Bool
    public let attachments: [MailAttachment]
    /// How many pictures from the internet it asks for, shown only when asked.
    public let pictures: Int
    /// Until it's downloaded, what's happening to it, in words: on its way, since opening it asked for it, or why it
    /// can't be just now. Nil once it's here, and from a host older than this.
    public var waiting: String? = nil
    /// Uncloud took it off the provider's server once it had a safe copy (docs/mail.md, Removing mail from the
    /// provider): it's in Uncloud alone, and what's done to it is done there alone. False from a host older than this.
    public var onlyInUncloud = false

    /// Whether it's in the inbox: on Gmail, labelled so; elsewhere, in the INBOX folder.
    public var inInbox: Bool {
        labels.contains(#"\Inbox"#) || folders.contains { $0.uppercased() == "INBOX" }
    }
}

extension MailMessage {
    enum CodingKeys: String, CodingKey {
        case id, account, messageId, from, to, cc, replyTo, deliveredTo, subject, date, unread, flagged, labels, folders,
             deletedAt, downloaded, text, html, attachments, pictures, waiting, onlyInUncloud
    }

    /// Reply-To, Delivered-To and what's happening to one not downloaded are newer than the rest: a host from before
    /// them leaves them out.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.init(
            id: try container.decode(Int64.self, forKey: .id),
            account: try container.decode(String.self, forKey: .account),
            messageId: try container.decodeIfPresent(String.self, forKey: .messageId),
            from: try container.decode([MailPerson].self, forKey: .from),
            to: try container.decode([MailPerson].self, forKey: .to),
            cc: try container.decode([MailPerson].self, forKey: .cc),
            replyTo: try container.decodeIfPresent([MailPerson].self, forKey: .replyTo) ?? [],
            deliveredTo: try container.decodeIfPresent([String].self, forKey: .deliveredTo) ?? [],
            subject: try container.decodeIfPresent(String.self, forKey: .subject),
            date: try container.decode(Date.self, forKey: .date),
            unread: try container.decode(Bool.self, forKey: .unread),
            flagged: try container.decode(Bool.self, forKey: .flagged),
            labels: try container.decode([String].self, forKey: .labels),
            folders: try container.decode([String].self, forKey: .folders),
            deletedAt: try container.decodeIfPresent(Date.self, forKey: .deletedAt),
            downloaded: try container.decode(Bool.self, forKey: .downloaded),
            text: try container.decodeIfPresent(String.self, forKey: .text),
            html: try container.decode(Bool.self, forKey: .html),
            attachments: try container.decode([MailAttachment].self, forKey: .attachments),
            pictures: try container.decode(Int.self, forKey: .pictures),
            waiting: try container.decodeIfPresent(String.self, forKey: .waiting),
            onlyInUncloud: try container.decodeIfPresent(Bool.self, forKey: .onlyInUncloud) ?? false)
    }

    /// The same message, marked read or unread, starred or not, as an action changes it before the host says.
    public func with(unread: Bool? = nil, flagged: Bool? = nil) -> MailMessage {
        MailMessage(id: id, account: account, messageId: messageId, from: from, to: to, cc: cc, replyTo: replyTo,
                    deliveredTo: deliveredTo, subject: subject, date: date, unread: unread ?? self.unread,
                    flagged: flagged ?? self.flagged, labels: labels, folders: folders, deletedAt: deletedAt,
                    downloaded: downloaded, text: text, html: html, attachments: attachments, pictures: pictures,
                    waiting: waiting, onlyInUncloud: onlyInUncloud)
    }
}

/// `GET /api/mail/conversations/{id}`: its messages, oldest first.
public struct MailConversation: Codable, Sendable, Hashable, Identifiable {
    public let id: Int64
    public let account: String
    public let subject: String?
    public let messages: [MailMessage]

    public init(id: Int64, account: String, subject: String?, messages: [MailMessage]) {
        self.id = id
        self.account = account
        self.subject = subject
        self.messages = messages
    }
}

/// `GET /api/mail/changes`: what changed since the cursor given.
public struct MailChanges: Decodable, Sendable, Equatable {
    public let cursor: Int64
    /// Conversations to read again; one that can't be found has gone.
    public let conversations: [Int64]
    /// More changed than are listed: read everything shown again.
    public let many: Bool
    /// The copy's record of changes started again: read everything again.
    public let reset: Bool
}

/// One of the person's mail accounts, and how far its copy has got.
public struct MailAccount: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let address: String
    public let providerName: String
    /// The provider as a sentence names it: "Remove from Gmail", "from the mail server".
    public let serviceName: String
    public let copy: Copy
    /// Other addresses it sends as (docs/mail.md, Sending as an alias).
    public let aliases: [Alias]
    /// Whether its mail is taken off the provider's server once Uncloud has a safe copy.
    public let removal: MailRemoval
    /// What goes below a message from its own address, or nil for nothing (docs/mail.md, Signatures).
    public let signature: MailSignature?

    public struct Copy: Codable, Sendable, Hashable {
        /// starting, reading, downloading, current, paused, failed or stopped.
        public let state: String
        public let messages: Int64
        public let downloaded: Int64
        public let problem: String?
        /// Taken off the provider's server by Uncloud, so in Uncloud alone. Nil from a host older than this.
        public let onlyInUncloud: Int64?
    }

    public struct Alias: Codable, Sendable, Hashable {
        public let address: String
        /// unchecked, checking, works, refused or rewritten: only one that works is sent from.
        public let state: String
        /// Its own signature, empty for none; nil while it uses its account's.
        public let signature: MailSignature?

        public init(address: String, state: String, signature: MailSignature? = nil) {
            self.address = address
            self.state = state
            self.signature = signature
        }
    }

    enum CodingKeys: String, CodingKey { case id, address, providerName, serviceName, copy, aliases, removal, signature }

    /// Aliases and removal are newer than the rest: a host from before them leaves them out.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decode(String.self, forKey: .id)
        address = try container.decode(String.self, forKey: .address)
        providerName = try container.decode(String.self, forKey: .providerName)
        serviceName = try container.decodeIfPresent(String.self, forKey: .serviceName) ?? providerName
        copy = try container.decode(Copy.self, forKey: .copy)
        aliases = try container.decodeIfPresent([Alias].self, forKey: .aliases) ?? []
        removal = try container.decodeIfPresent(MailRemoval.self, forKey: .removal) ?? .never
        signature = try container.decodeIfPresent(MailSignature.self, forKey: .signature)
    }
}

/// What goes below a message from one address (docs/mail.md, Signatures): as HTML, as the web app writes it, with
/// bold, italics, links and pictures; as text, a line each; and whether replies and forwards get it too.
public struct MailSignature: Codable, Sendable, Hashable {
    public let html: String
    public let text: String
    public let replies: Bool
    public let pictures: [Picture]

    /// A picture kept on the host, and how wide it's shown.
    public struct Picture: Codable, Sendable, Hashable, Identifiable {
        public let id: String
        public var width: Int
        public var alt: String

        public init(id: String, width: Int, alt: String) {
            self.id = id
            self.width = width
            self.alt = alt
        }
    }

    public init(html: String, text: String, replies: Bool, pictures: [Picture]) {
        self.html = html
        self.text = text
        self.replies = replies
        self.pictures = pictures
    }

    /// Nothing to add: an alias's way of having none although its account has one.
    public var isEmpty: Bool { text.isEmpty && pictures.isEmpty }
}

/// What can be done to a conversation (docs/mail.md, What people do in Uncloud).
public enum MailAction: String, Sendable, CaseIterable {
    case read, unread, flag, unflag, archive, delete, restore, forget, spam, notspam, move, label, unlabel
}

extension UncloudClient {
    /// The person's mail accounts, each with how far its copy has got.
    public func mailAccounts() async throws -> [MailAccount] {
        try await get("/api/mail/accounts")
    }

    /// Every inbox together, with Starred, Sent and the rest, then each account's own.
    public func mailboxes() async throws -> MailMailboxes {
        try await get("/api/mail/mailboxes")
    }

    /// A page of a mailbox's conversations, newest first; `before` is the `next` of the page before.
    public func conversations(in mailbox: String, before: String? = nil) async throws -> MailConversationPage {
        try await get(request("GET", "/api/mail/conversations", items: [("mailbox", mailbox), ("before", before)]))
    }

    /// The conversations that match what's typed, across every account, or within one mailbox.
    public func search(_ query: String, in mailbox: String? = nil, before: String? = nil) async throws -> MailConversationPage {
        try await get(request("GET", "/api/mail/search", items: [("q", query), ("mailbox", mailbox), ("before", before)]))
    }

    /// Those conversations alone, if they're still in the mailbox or still match, as they are now: how a list
    /// catches up on what changed further down than its first page. The host takes 100 at a time, so more are
    /// asked about 100 at a time, and the answers put together.
    public func conversations(_ ids: [Int64], in mailbox: String?, matching query: String? = nil) async throws -> MailConversationPage {
        var found: [MailConversationSummary] = []
        var cursor: Int64 = 0
        for start in stride(from: 0, to: ids.count, by: Self.mostAskedAbout) {
            let listed = ids[start..<min(start + Self.mostAskedAbout, ids.count)].map(String.init).joined(separator: ",")
            let page: MailConversationPage = if let query {
                try await get(request("GET", "/api/mail/search", items: [("q", query), ("mailbox", mailbox), ("ids", listed)]))
            } else {
                try await get(request("GET", "/api/mail/conversations", items: [("mailbox", mailbox), ("ids", listed)]))
            }
            found += page.conversations
            cursor = max(cursor, page.cursor)
        }
        return MailConversationPage(cursor: cursor, conversations: found, next: nil)
    }

    /// How many conversations the host answers for by their ids at once.
    static let mostAskedAbout = 100

    /// One conversation, its messages oldest first.
    public func conversation(_ id: Int64) async throws -> MailConversation {
        try await get("/api/mail/conversations/\(id)")
    }

    /// What changed since the cursor an earlier answer gave. Waits up to `wait` seconds (at most 30) for
    /// something to, so the app can stay current by asking again each time it's answered.
    public func mailChanges(since cursor: Int64, wait: Int = 25) async throws -> MailChanges {
        var request = request("GET", "/api/mail/changes", items: [("since", String(cursor)), ("wait", String(wait))])
        // The host holds the answer while nothing changes; the request waits longer than it does.
        request.timeoutInterval = TimeInterval(wait + 20)
        return try await get(request)
    }

    /// Does something to whole conversations, and to messages by themselves: in the copy at once, at the
    /// provider at its next look. A move names the folder; a label or unlabel, Gmail's label.
    @discardableResult
    public func act(_ action: MailAction, conversations: [Int64], messages: [Int64] = [], folder: String? = nil,
                    label: String? = nil) async throws -> (cursor: Int64, messages: Int) {
        struct Act: Encodable {
            let action: String
            let conversations: [Int64]
            let messages: [Int64]
            let folder: String?
            let label: String?
        }
        struct Acted: Decodable { let cursor: Int64; let messages: Int }
        let body = try JSONEncoder().encode(Act(action: action.rawValue, conversations: conversations, messages: messages,
                                                folder: folder, label: label))
        let (data, response) = try await send(request("POST", "/api/mail/messages/actions", body: body))
        let acted: Acted = try decode(data, response)
        return (acted.cursor, acted.messages)
    }

    /// Something of a message's from the host, by its path: the page that shows it (`/body`), one of its
    /// parts (`/attachments/{n}`), or a picture it asks for (`/pictures/{n}`). Nothing else is asked for
    /// this way, so a page can't make the app ask the host for anything but its own message's things.
    public func mailPart(_ pathAndQuery: String) async throws -> (data: Data, response: HTTPURLResponse) {
        guard Self.isMessagePart(pathAndQuery) else {
            throw UncloudError.refused(status: 404, message: "That isn’t part of a message.")
        }
        let (path, query) = Self.split(pathAndQuery)
        var request = request("GET", path, items: query)
        request.setValue("*/*", forHTTPHeaderField: "Accept")
        let (data, response) = try await send(request)
        guard (200..<300).contains(response.statusCode) else {
            throw UncloudError.from(status: response.statusCode, body: data)
        }
        return (data, response)
    }

    /// The request that downloads one of a message's attachments, for `Transfers` to carry out.
    public func attachmentRequest(message: Int64, part: Int) -> URLRequest {
        var request = request("GET", "/api/mail/messages/\(message)/attachments/\(part)")
        request.setValue("*/*", forHTTPHeaderField: "Accept")
        request.timeoutInterval = 120
        return request
    }

    /// `/api/mail/messages/{number}/` then `body`, `attachments/{number}` or `pictures/{number}`, and nothing
    /// that could step out of it.
    static func isMessagePart(_ pathAndQuery: String) -> Bool {
        let path = split(pathAndQuery).path
        let pieces = path.split(separator: "/", omittingEmptySubsequences: false)
        guard pieces.count >= 6, pieces[0].isEmpty, pieces[1] == "api", pieces[2] == "mail", pieces[3] == "messages",
              Int64(pieces[4]) != nil
        else { return false }
        switch pieces[5] {
        case "body": return pieces.count == 6
        case "attachments", "pictures": return pieces.count == 7 && Int(pieces[6]) != nil
        default: return false
        }
    }

    /// A path and its query, the query's names and values decoded.
    static func split(_ pathAndQuery: String) -> (path: String, query: [(String, String?)]) {
        guard let mark = pathAndQuery.firstIndex(of: "?") else { return (pathAndQuery, []) }
        let path = String(pathAndQuery[..<mark])
        let query = pathAndQuery[pathAndQuery.index(after: mark)...].split(separator: "&").map { pair -> (String, String?) in
            let parts = pair.split(separator: "=", maxSplits: 1).map { String($0).removingPercentEncoding ?? String($0) }
            return (parts[0], parts.count > 1 ? parts[1] : "")
        }
        return (path, query)
    }

}
