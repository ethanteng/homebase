import Foundation

/// Tags being chosen for a channel (docs/chat.md, Tags): which it had, which it would have, and whose guests the change
/// would let in, and to what. As the web app's details say it.
public struct ChatTagChoice: Equatable, Sendable {
    public let saved: [String]
    public private(set) var tags: [String]

    public init(_ saved: [String]) {
        self.saved = saved
        tags = saved
    }

    /// Whether two lists of tags share one, whatever its case.
    public static func share(_ one: [String], _ other: [String]) -> Bool {
        let keys = Set(other.map { $0.lowercased() })
        return one.contains { keys.contains($0.lowercased()) }
    }

    /// A tag being typed, as the host will keep it (ChatService.Tag): without a leading #, characters that can't be
    /// seen, or more than one space together. Who it lets in is worked out from this, before it's saved.
    static func plain(_ typed: String) -> String {
        let seen = typed.unicodeScalars.filter { scalar in
            switch scalar.value {
            case 0x200E, 0x200F, 0x202A...0x202E, 0x2066...0x2069: false
            default: scalar.properties.generalCategory != .control
            }
        }
        let named = seen.drop { $0.properties.isWhitespace }.drop { $0 == "#" }
        return named.split { $0.properties.isWhitespace }.map { String($0) }.joined(separator: " ")
    }

    /// Adds what was typed, unless it's nothing or there already.
    public mutating func add(_ typed: String) {
        let tag = Self.plain(typed)
        if !tag.isEmpty && !Self.share([tag], tags) { tags.append(tag) }
    }

    /// The same choice with what's being typed added.
    public func adding(_ typed: String) -> ChatTagChoice {
        var next = self
        next.add(typed)
        return next
    }

    public mutating func remove(_ tag: String) { tags.removeAll { $0 == tag } }

    public var changed: Bool { Set(tags.map { $0.lowercased() }) != Set(saved.map { $0.lowercased() }) }

    /// The tags other channels have that this one doesn't, to choose from.
    public func known(in channels: [ChatConversation]) -> [String] {
        var seen = Set(tags.map { $0.lowercased() })
        return channels.flatMap { $0.tags ?? [] }.filter { seen.insert($0.lowercased()).inserted }.sorted()
    }

    /// The tags it would have and didn't, which the host is asked about (`chatTagsUnseen`).
    public var added: [String] { tags.filter { !Self.share([$0], saved) } }

    /// Whose guests the tags would newly let into the channel, and, when it has guests, what they'd be let into. Nothing
    /// is let into a private channel, and nobody new into an archived one. `unseen` is whether guests of channels the
    /// person isn't shown are let in too, which can be said and not named.
    public func notes(for channel: ChatConversation, among channels: [ChatConversation], hasGuests: Bool, unseen: Bool = false)
        -> [String] {
        guard changed else { return [] }
        let joining = channels.filter { $0.id != channel.id && Self.share($0.tags ?? [], tags) && !Self.share($0.tags ?? [], saved) }
        let opened = joining.filter { !$0.isPrivate && !$0.archived }
        let name = "#\(channel.name ?? "")"
        var notes: [String] = []
        if !channel.isPrivate && !joining.isEmpty {
            notes.append("Guests in \(Self.names(joining)) will be able to read and join \(name).")
        }
        if !channel.isPrivate && unseen && !added.isEmpty {
            notes.append("Guests in archived or private channels you aren’t in may be able to read and join \(name).")
        }
        if hasGuests && !opened.isEmpty {
            notes.append("Guests in \(name) will be able to read and join \(Self.names(opened)).")
        }
        return notes
    }

    /// Every one of them, "#meals, #gear and #trails": who a tag lets in is never "and 3 more".
    private static func names(_ channels: [ChatConversation]) -> String {
        let names = channels.map { "#\($0.name ?? "")" }.sorted()
        return names.count <= 1 ? names.joined() : names.dropLast().joined(separator: ", ") + " and " + names[names.count - 1]
    }
}
