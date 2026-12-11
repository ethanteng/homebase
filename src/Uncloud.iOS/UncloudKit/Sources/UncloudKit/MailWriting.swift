import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Writing mail (docs/mail.md, Writing and sending): drafts kept on the host as they're written, sending
// through the account's own server, and the people to offer as an address is typed. The rules for who a
// reply goes to and from are the web's (mailApi.ts), so a message started on one reads the same on the other.

/// How a message being written started, as a draft remembers it.
public enum MailDraftKind: String, Codable, Sendable, Hashable {
    case new, reply, replyAll, forward
}

/// A file uploaded to go with a message, named by its id when it's sent.
public struct MailUpload: Codable, Sendable, Hashable {
    public let id: String
    public let name: String
    public let type: String
    public let size: Int64
}

/// A message being written, kept on the host until it's sent or thrown away.
public struct MailKeptDraft: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let kind: MailDraftKind
    public let account: String?
    public let to: [String]
    public let cc: [String]
    public let bcc: [String]
    public let subject: String
    public let html: String
    public let text: String
    /// What it answers or passes on, by its number in the copy as it is now.
    public let inReplyTo: Int64?
    public let forward: Int64?
    /// The Message-ID of that message, which finds it again after the copy's index is rebuilt.
    public let answers: String?
    public let attachments: [MailUpload]
    public let saved: Date
    /// What it answers or passes on can't be found any more.
    public let lost: Bool
    /// The address it's to go from, when it isn't the account's own.
    public let from: String?
    /// For a forward, the names of what's attached to the message it passes on, which go with it.
    public let passing: [String?]?
    /// The host is sending it now.
    public let sending: Bool
    /// Why it couldn't go the last time it was sent, within the hour.
    public let notSent: String?

    enum CodingKeys: String, CodingKey {
        case id, kind, account, to, cc, bcc, subject, html, text, inReplyTo, forward, answers, attachments, saved, lost, from,
             passing, sending, notSent
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decode(String.self, forKey: .id)
        kind = try container.decodeIfPresent(MailDraftKind.self, forKey: .kind) ?? .new
        account = try container.decodeIfPresent(String.self, forKey: .account)
        to = try container.decodeIfPresent([String].self, forKey: .to) ?? []
        cc = try container.decodeIfPresent([String].self, forKey: .cc) ?? []
        bcc = try container.decodeIfPresent([String].self, forKey: .bcc) ?? []
        subject = try container.decodeIfPresent(String.self, forKey: .subject) ?? ""
        html = try container.decodeIfPresent(String.self, forKey: .html) ?? ""
        text = try container.decodeIfPresent(String.self, forKey: .text) ?? ""
        inReplyTo = try container.decodeIfPresent(Int64.self, forKey: .inReplyTo)
        forward = try container.decodeIfPresent(Int64.self, forKey: .forward)
        answers = try container.decodeIfPresent(String.self, forKey: .answers)
        attachments = try container.decodeIfPresent([MailUpload].self, forKey: .attachments) ?? []
        saved = try container.decode(Date.self, forKey: .saved)
        lost = try container.decodeIfPresent(Bool.self, forKey: .lost) ?? false
        from = try container.decodeIfPresent(String.self, forKey: .from)
        passing = try container.decodeIfPresent([String?].self, forKey: .passing)
        sending = try container.decodeIfPresent(Bool.self, forKey: .sending) ?? false
        notSent = try container.decodeIfPresent(String.self, forKey: .notSent)
    }
}

/// A kept draft as a list shows it.
public struct MailDraftSummary: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let kind: MailDraftKind
    public let account: String?
    public let to: [String]
    public let subject: String
    public let snippet: String
    public let attachments: Int
    public let saved: Date
    /// The host is sending it now: for another device, or for this app before it was opened again.
    public let sending: Bool

    enum CodingKeys: String, CodingKey {
        case id, kind, account, to, subject, snippet, attachments, saved, sending
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decode(String.self, forKey: .id)
        kind = try container.decode(MailDraftKind.self, forKey: .kind)
        account = try container.decodeIfPresent(String.self, forKey: .account)
        to = try container.decode([String].self, forKey: .to)
        subject = try container.decode(String.self, forKey: .subject)
        snippet = try container.decode(String.self, forKey: .snippet)
        attachments = try container.decode(Int.self, forKey: .attachments)
        saved = try container.decode(Date.self, forKey: .saved)
        // A host from before, and a list this phone kept, don't say.
        sending = try container.decodeIfPresent(Bool.self, forKey: .sending) ?? false
    }
}

/// What's saved of a message being written. What it answers or passes on is named by its number, and by
/// its Message-ID, which the host finds it by again when the number can't be trusted.
public struct MailDraftWrite: Encodable, Sendable, Equatable {
    public var kind: MailDraftKind
    public var account: String
    public var to: [String]
    public var cc: [String]
    public var bcc: [String]
    public var subject: String
    public var html: String
    public var text: String
    public var inReplyTo: Int64?
    public var forward: Int64?
    public var answers: String?
    /// Uploads, by their ids.
    public var attachments: [String]
    /// The address to go from, when it isn't the account's own.
    public var from: String?

    public init(kind: MailDraftKind, account: String, to: [String], cc: [String], bcc: [String], subject: String,
                html: String, text: String, inReplyTo: Int64? = nil, forward: Int64? = nil, answers: String? = nil,
                attachments: [String] = [], from: String? = nil) {
        self.kind = kind
        self.account = account
        self.to = to
        self.cc = cc
        self.bcc = bcc
        self.subject = subject
        self.html = html
        self.text = text
        self.inReplyTo = inReplyTo
        self.forward = forward
        self.answers = answers
        self.attachments = attachments
        self.from = from
    }
}

/// A message to send now, as one of the person's accounts: a new one, a reply (`inReplyTo`), or a forward
/// (`forward`), whose attachments the host passes on with it. It's kept as a draft until it has gone, which the host
/// ends then, so one that can't go is still there.
public struct MailOutgoing: Encodable, Sendable, Equatable {
    public var account: String
    public var to: [String]
    public var cc: [String]
    public var bcc: [String]
    public var subject: String
    public var text: String
    public var html: String
    public var inReplyTo: Int64?
    public var forward: Int64?
    public var attachments: [String]
    public var from: String?
    public var draft: String

    public init(account: String, to: [String], cc: [String], bcc: [String], subject: String, text: String, html: String,
                inReplyTo: Int64? = nil, forward: Int64? = nil, attachments: [String] = [], from: String? = nil,
                draft: String) {
        self.account = account
        self.to = to
        self.cc = cc
        self.bcc = bcc
        self.subject = subject
        self.text = text
        self.html = html
        self.inReplyTo = inReplyTo
        self.forward = forward
        self.attachments = attachments
        self.from = from
        self.draft = draft
    }
}

/// What sending did: which account sent it, and to whom.
public struct MailSent: Decodable, Sendable, Equatable {
    public let account: String
    public let messageId: String
    public let recipients: [String]
}

/// Messages on their way (docs/mail.md, Writing and sending). A big one takes as long as the host's connection takes
/// to upload it, and the server to answer, so nobody waits for it: kept as a draft, its sheet closes and it goes from
/// here, as the web app's does (`Mail.tsx`). A draft being sent is out of Drafts while it goes. One that can't go
/// opens again as it was kept, saying why, unless something else is being written by then: that stays open, and this
/// one waits in Drafts, which is said. One whose answer was lost, to a phone put away or a connection dropped, is
/// waited for while the host is still sending it, so it isn't opened again to be sent twice.
public struct MailOutbox: Sendable, Equatable {
    /// What came of a send.
    public enum Outcome: Sendable, Equatable {
        /// It went: what to say.
        case sent(String)
        /// It didn't: the draft as it was kept, to open again, and why.
        case reopen(MailKeptDraft, failure: String)
        /// It didn't, and isn't opened again: what to say.
        case notSent(String)
        /// The session ended, or the send was stopped, before it was answered: nothing to say.
        case stopped
    }

    /// The drafts being sent, by id.
    public private(set) var going: [String] = []

    public init() {}

    public var isSending: Bool { !going.isEmpty }

    /// A draft starts going: it's out of Drafts until it has an answer.
    public mutating func begin(_ draft: String) {
        going.append(draft)
    }

    /// A draft's send has an answer.
    public mutating func end(_ draft: String) {
        if let at = going.firstIndex(of: draft) { going.remove(at: at) }
    }

    /// Drafts as Drafts shows them: not those being sent, from here or as the host says.
    public func shown(_ drafts: [MailDraftSummary]) -> [MailDraftSummary] {
        drafts.filter { !$0.sending && !going.contains($0.id) }
    }

    /// Sends a message kept as a draft, and says what came of it. Once a send has failed its draft is read back: while
    /// the host is still sending it, it's read again after `pause`. `writing` says whether something else is being
    /// written now, asked once the draft is read back, so a sheet opened meanwhile is never put aside for this one.
    public static func send(
        _ message: MailOutgoing,
        sending: (MailOutgoing) async throws -> MailSent,
        reading: (String) async throws -> MailKeptDraft,
        writing: () -> Bool,
        pause: () async throws -> Void = { try await Task.sleep(for: .seconds(3)) },
        isolation: isolated (any Actor)? = #isolation
    ) async -> Outcome {
        let failure: any Error
        do {
            return .sent(said(try await sending(message)))
        } catch UncloudError.signedOut {
            return .stopped
        } catch is CancellationError {
            return .stopped
        } catch {
            failure = error
        }
        let why = (failure as? LocalizedError)?.errorDescription ?? "Couldn’t send that message."
        // The host said no to this send itself. Anything else (no answer) and the host may be sending it still, as it may
        // be if it's sent from elsewhere meanwhile.
        let refused = if case UncloudError.refused(let status, _) = failure, status < 500 { true } else { false }
        var waited = false
        while true {
            let draft: MailKeptDraft
            do {
                draft = try await reading(message.draft)
            } catch UncloudError.refused(status: 404, _) {
                // The host ends a draft once its message has gone. Said no to this send, and not seen going since, it
                // was thrown away meanwhile.
                return refused && !waited ? .notSent("Not sent: \(why)") : .sent("Sent.")
            } catch UncloudError.signedOut {
                return .stopped
            } catch is CancellationError {
                return .stopped
            } catch {
                return .notSent(waiting(why))
            }
            if draft.sending {
                waited = true
                do { try await pause() } catch { return .stopped }
                continue
            }
            // Unless the host said no to this send, it says why it couldn't go: this phone only knows it lost the answer.
            let because = refused ? why : draft.notSent ?? why
            return writing() ? .notSent(waiting(because)) : .reopen(draft, failure: because)
        }
    }

    /// What's said once a message has gone.
    public static func said(_ sent: MailSent) -> String {
        sent.recipients.count == 1 ? "Sent to \(sent.recipients[0])." : "Sent to \(sent.recipients.count) people."
    }

    /// What's said of one that couldn't go, and waits in Drafts.
    public static func waiting(_ why: String) -> String {
        "Not sent: \(why) It’s in Drafts."
    }
}

extension UncloudClient {
    /// The drafts kept on the host, newest first.
    public func mailDrafts() async throws -> [MailDraftSummary] {
        try await exchange(request("GET", "/api/mail/drafts"))
    }

    /// One kept draft, whole. The host finds what it answers again if the copy's index was rebuilt.
    public func mailDraft(_ id: String) async throws -> MailKeptDraft {
        try await exchange(request("GET", "/api/mail/drafts/\(Self.encode(id))"))
    }

    /// Keeps what's written: as a new draft, or in place of the one named.
    public func saveMailDraft(_ draft: MailDraftWrite, as id: String?) async throws -> MailKeptDraft {
        let body = try JSONEncoder().encode(draft)
        if let id {
            return try await exchange(request("PUT", "/api/mail/drafts/\(Self.encode(id))", body: body))
        }
        return try await exchange(request("POST", "/api/mail/drafts", body: body))
    }

    /// Throws a kept draft away.
    public func deleteMailDraft(_ id: String) async throws {
        struct Deleted: Decodable { let deleted: Bool }
        let _: Deleted = try await exchange(request("DELETE", "/api/mail/drafts/\(Self.encode(id))"))
    }

    /// Sends a message through the account's own server, with the person's name on it.
    public func sendMail(_ message: MailOutgoing) async throws -> MailSent {
        var request = request("POST", "/api/mail/send", body: try JSONEncoder().encode(message))
        // The host gives the server 10 minutes to take the message once it has it, and uploading a large one comes
        // first. The session otherwise gives up after a minute, while the host is still sending: the sheet would say
        // it hadn't gone, and sending it again would deliver it twice.
        request.timeoutInterval = 20 * 60
        return try await exchange(request)
    }

    /// People to offer while an address is typed: from the person's own mail, whose name or address starts with
    /// each word typed, those they've written to first. Never their own addresses.
    public func mailPeople(matching typed: String, limit: Int = 6) async throws -> [MailPerson] {
        try await exchange(request("GET", "/api/mail/people", items: [("q", typed), ("limit", String(limit))]))
    }

    private func exchange<Value: Decodable>(_ request: URLRequest) async throws -> Value {
        let (data, response) = try await send(request)
        return try decode(data, response)
    }
}

/// The rules for writing, as the web app has them.
public enum MailWriting {
    /// As much of a message as a reply quotes: more than anybody reads below a reply, and said where it stops.
    public static let quotedMost = 20_000

    /// Where the addresses in what's typed are separated: each comma, semicolon or line break outside a quoted
    /// name and outside angle brackets. A line break counts because the field takes more than one line, and a
    /// list pasted from elsewhere is one address to a line.
    public static func separators(_ typed: String) -> [String.Index] {
        var found: [String.Index] = []
        var quoted = false
        var bracketed = false
        var at = typed.startIndex
        while at < typed.endIndex {
            let character = typed[at]
            let next = typed.index(after: at)
            if quoted && character == "\\" && next < typed.endIndex {
                at = typed.index(after: next)
                continue
            }
            if character == "\"" && !bracketed {
                quoted.toggle()
            } else if character == "<" && !quoted {
                bracketed = true
            } else if character == ">" && !quoted {
                bracketed = false
            } else if (character == "," || character == ";" || character.isNewline) && !quoted && !bracketed {
                found.append(at)
            }
            at = next
        }
        return found
    }

    /// The addresses typed, a comma, a semicolon or a line break between: but not one inside a quoted name
    /// (`"Doe, Jane" <jane@example.test>`) or inside the angle brackets around an address.
    public static func addresses(_ typed: String) -> [String] {
        var found: [String] = []
        var start = typed.startIndex
        for separator in separators(typed) {
            found.append(String(typed[start..<separator]))
            start = typed.index(after: separator)
        }
        found.append(String(typed[start...]))
        return found.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
    }

    /// The address being typed at a place in what's typed (the end, unless one is given): between the separators
    /// either side of it, as the web's field reads it (MailAddressField.tsx), so editing an earlier address offers
    /// people for that one.
    public static func typing(_ typed: String, at caret: String.Index? = nil) -> (range: Range<String.Index>, text: String) {
        let caret = caret ?? typed.endIndex
        let at = separators(typed)
        let start = at.last(where: { $0 < caret }).map { typed.index(after: $0) } ?? typed.startIndex
        let end = at.first(where: { $0 >= caret }) ?? typed.endIndex
        return (start..<end, typed[start..<end].trimmingCharacters(in: .whitespacesAndNewlines))
    }

    /// Somebody put in place of the address being typed at a place (the end, unless one is given), with a comma
    /// after them for the next; and where the caret goes, after that comma.
    public static func taking(_ person: MailPerson, into typed: String, at caret: String.Index? = nil)
        -> (text: String, caret: String.Index) {
        let range = typing(typed, at: caret).range
        let head = String(typed[..<range.lowerBound])
        var before = head.replacingOccurrences(of: #"\s+$"#, with: "", options: .regularExpression)
        // A line break is a separator, and it's whitespace: trimmed off with the rest, it would glue this person
        // onto the address before them. A comma stands in for it, as between every other address.
        if head.dropFirst(before.count).contains(where: \.isNewline), let last = before.last, last != ",", last != ";" {
            before.append(",")
        }
        let after = String(typed[range.upperBound...])
            .replacingOccurrences(of: #"^[,;\r\n]?\s*"#, with: "", options: .regularExpression)
        let chosen = (before.isEmpty ? "" : "\(before) ") + written(person) + ", "
        let text = chosen + after
        return (text, text.index(text.startIndex, offsetBy: chosen.count))
    }

    /// Somebody as they're written to: "Name <address>", or just the address. A name with a comma or the like in
    /// it is quoted, so it isn't read as two people.
    public static func written(_ person: MailPerson) -> String {
        let name = (person.name ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return person.address }
        let needsQuoting = name.contains { ",;<>@\"".contains($0) }
        let shown = needsQuoting
            ? "\"" + name.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\""
            : name
        return "\(shown) <\(person.address)>"
    }

    /// A subject with Re: or Fwd: in front, unless it already starts with one.
    public static func prefixed(_ prefix: String, _ subject: String?) -> String {
        let plain = (subject ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if plain.lowercased().hasPrefix(prefix.lowercased()) { return plain }
        return "\(prefix) \(plain)".trimmingCharacters(in: .whitespaces)
    }

    /// The addresses an account can send from: its own, then its aliases that work.
    public static func sendsFrom(_ account: MailAccount) -> [String] {
        [account.address] + account.aliases.filter { $0.state == "works" }.map(\.address)
    }

    /// The person's own addresses, their aliases among them, lower-cased: a reply never goes back to them.
    public static func ownAddresses(_ accounts: [MailAccount]) -> Set<String> {
        Set(accounts.flatMap { [$0.address] + $0.aliases.map(\.address) }.map { $0.lowercased() })
    }

    /// Who a reply goes to: whoever the message asks replies to go to, or else who it's from; and for reply all,
    /// everybody else it went to as well. Never the person's own addresses: a reply to what they sent themselves
    /// goes on to whoever they sent it to.
    public static func answerRecipients(_ message: MailMessage, ours: Set<String>, everybody: Bool)
        -> (to: [MailPerson], cc: [MailPerson]) {
        var seen: Set<String> = []
        func others(_ people: [MailPerson]) -> [MailPerson] {
            people.filter { person in
                let address = person.address.lowercased()
                guard !ours.contains(address), !seen.contains(address) else { return false }
                seen.insert(address)
                return true
            }
        }
        var to = others(message.replyTo.isEmpty ? message.from : message.replyTo)
        if to.isEmpty { to = others(message.to) }
        let cc = everybody ? others(message.to + message.cc) : []
        return (to, cc)
    }

    /// Whether reply all would reach somebody a reply doesn't, other than the person themselves.
    public static func repliesToMore(_ message: MailMessage, ours: Set<String>) -> Bool {
        let all = answerRecipients(message, ours: ours, everybody: true)
        return all.to.count + all.cc.count > answerRecipients(message, ours: ours, everybody: false).to.count
    }

    /// The address a reply goes from (docs/mail.md, Sending as an alias): the one the message was sent to, when
    /// that's one of the account's aliases that works, To before Cc before Delivered-To; otherwise the account's own.
    public static func replyFrom(_ message: MailMessage, account: MailAccount) -> String {
        var working: [String: String] = [:]
        for alias in account.aliases where alias.state == "works" { working[alias.address.lowercased()] = alias.address }
        let named = message.to.map(\.address) + message.cc.map(\.address) + message.deliveredTo
        return named.lazy.compactMap { working[$0.lowercased()] }.first ?? account.address
    }

    /// How a message starts, in plain text: empty, or with what it answers quoted below, marked with `>` as the
    /// web marks a quote in text, or what it passes on. `when` writes a date out in full.
    public static func start(_ kind: MailDraftKind, answering message: MailMessage?, when: (Date) -> String) -> String {
        guard let message, kind != .new else { return "" }
        var text = message.text ?? ""
        if text.count > quotedMost {
            text = String(text.prefix(quotedMost)) + "\n\n[The rest of this message isn’t quoted.]"
        }
        let quote = text.isEmpty ? "" : quoted(text)
        if kind == .forward {
            let heading = [
                "---------- Forwarded message ----------",
                "From: \(message.from.map(written).joined(separator: ", "))",
                "Date: \(when(message.date))",
                "Subject: \(message.subject ?? "")",
                "To: \(message.to.map(written).joined(separator: ", "))",
            ].joined(separator: "\n")
            return "\n\n" + heading + (quote.isEmpty ? "" : "\n\n" + quote)
        }
        guard !quote.isEmpty else { return "" }
        let sender = message.from.first?.shown ?? "Somebody"
        return "\n\nOn \(when(message.date)), \(sender) wrote:\n\n" + quote
    }

    /// Text quoted a line at a time.
    public static func quoted(_ text: String) -> String {
        text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
            .split(separator: "\n", omittingEmptySubsequences: false)
            .map { $0.isEmpty ? ">" : "> \($0)" }
            .joined(separator: "\n")
    }
}
