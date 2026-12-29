import Foundation

/// Emoji typed by name in what's being written, as :wave: for 👋 (docs/chat.md, Messages). The same names and the same
/// rules as the web app's (chatEmoji.ts).
public struct ChatEmojiNames: Sendable {
    /// An emoji to offer, with the name of it that matched.
    public struct Found: Equatable, Identifiable, Sendable {
        public let emoji: String
        public let name: String
        public var id: String { emoji }

        public init(emoji: String, name: String) {
            self.emoji = emoji
            self.name = name
        }
    }

    /// Each emoji with its names, the best known first and Unicode's own last.
    private let all: [(emoji: String, names: [String])]
    private let byName: [String: String]

    /// The names scripts/emoji-names.py keeps, read once and away from the screen; nil if they can't be, and then a name
    /// stays as it was typed.
    public static func load() async -> ChatEmojiNames? { await reading.value }

    private static let reading = Task.detached { () -> ChatEmojiNames? in
        guard let file = Bundle.module.url(forResource: "emojiNames", withExtension: "json"),
              let data = try? Data(contentsOf: file) else { return nil }
        return try? ChatEmojiNames(data)
    }

    private init(_ data: Data) throws {
        /// Its emoji, its names, and for some the skin tones, which aren't used here.
        struct Entry: Decodable {
            let emoji: String
            let names: [String]

            init(from decoder: any Decoder) throws {
                var values = try decoder.unkeyedContainer()
                emoji = try values.decode(String.self)
                names = try values.decode(String.self).split(separator: " ").map(String.init)
            }
        }
        struct File: Decodable { let emoji: [Entry] }
        all = try JSONDecoder().decode(File.self, from: data).emoji.map { ($0.emoji, $0.names) }
        byName = Dictionary(all.flatMap { one in one.names.map { ($0, one.emoji) } }, uniquingKeysWith: { first, _ in first })
    }

    /// The emoji that goes by just this name.
    public func named(_ name: String) -> String? { byName[Self.plain(name)] }

    /// The emoji to offer for the start of a name, at most six: the one that's called just that, then those whose name
    /// starts that way, the shortest first, then those with a later word that does.
    public func suggestions(for query: String) -> [Found] {
        let wanted = Self.plain(query)
        var found: [(rank: Int, order: Int, found: Found)] = []
        for (order, one) in all.enumerated() {
            if let name = one.names.first(where: { $0 == wanted }) ?? one.names.first(where: { $0.hasPrefix(wanted) }) {
                found.append((name.count, order, Found(emoji: one.emoji, name: name)))
            } else if let name = one.names.first(where: { $0.contains("_\(wanted)") }) {
                found.append((100 + name.count, order, Found(emoji: one.emoji, name: name)))
            }
        }
        return found.sorted { ($0.rank, $0.order) < ($1.rank, $1.order) }.prefix(6).map(\.found)
    }

    /// The emoji whose whole name, with a colon at each end, is what the text before the caret ends with, and the name as
    /// it was typed, colons and all.
    public func closed(in before: String) -> (emoji: String, typed: String)? {
        guard before.hasSuffix(":"), let (name, _) = Self.name(endingIn: Array(before.dropLast()), atLeast: 1),
              let emoji = named(name) else { return nil }
        return (emoji, ":\(name):")
    }

    /// A name as it's typed, a key at a time, so the keyboard can't change it on the way: it makes :thumbsup into
    /// ":thumbs up" as the last colon is typed.
    public struct Typing: Sendable {
        /// The text up to and with the first colon, the name typed after it, and what the keyboard made of that.
        private var name: (after: String, typed: String, corrected: String?)?

        public init() {}

        /// After each change, with the text before the caret: the emoji whose whole name that ends with, and the name as
        /// it now stands, colons and all.
        public mutating func changed(_ before: String, in names: ChatEmojiNames) -> (emoji: String, typed: String)? {
            // A name that's there to see comes first: somebody may have put it in place of the one they typed.
            if let closed = names.closed(in: before) {
                name = nil
                return closed
            }
            if let name, before.hasPrefix(name.after) {
                let now = String(before.dropFirst(name.after.count))
                if now.hasSuffix(":"), let emoji = names.named(name.typed) {
                    let word = String(now.dropLast())
                    if word == name.corrected || (name.corrected == nil && Self.isCorrected(word, from: name.typed)) {
                        self.name = nil
                        return (emoji, ":\(now)")
                    }
                } else if name.corrected == nil, Self.isCorrected(now, from: name.typed) {
                    self.name?.corrected = now
                    return nil
                }
            }
            if let (typed, at) = ChatEmojiNames.name(endingIn: Array(before), atLeast: 1) {
                name = (String(before.prefix(at + 1)), typed, nil)
            } else {
                name = nil
            }
            return nil
        }

        /// It's neither what was typed with more after it nor with some of it taken away, and is still at its last word. A
        /// single letter is somebody typing over the name, not a correction of it.
        private static func isCorrected(_ word: String, from typed: String) -> Bool {
            guard word.count > 1, let last = word.last, !last.isWhitespace, !word.contains(":") else { return false }
            return !word.hasPrefix(typed) && !typed.hasPrefix(word)
        }
    }

    /// What's being asked for, when the text before the caret ends with : and at least two letters of a name, so :D and
    /// :p stay as they are: what's typed after the colon, and where the colon is.
    public static func asking(in text: String) -> (query: String, at: Int)? {
        name(endingIn: Array(text), atLeast: 2)
    }

    /// The name after the last colon, unless it follows a word, a number or another colon, or appears in code or a link.
    private static func name(endingIn text: [Character], atLeast shortest: Int) -> (String, Int)? {
        guard let at = text.lastIndex(of: ":") else { return nil }
        let name = text[(at + 1)...]
        guard (shortest...60).contains(name.count), name.allSatisfy({ $0.isLetter || $0.isNumber || "_+-".contains($0) }) else { return nil }
        if at > 0 {
            let previous = text[at - 1]
            if previous.isLetter || previous.isNumber || ":)]/\\\"'”’".contains(previous) { return nil }
        }
        return inCodeOrLink(String(text[..<at])) ? nil : (String(name), at)
    }

    private static let urlPrefix = try! NSRegularExpression(
        pattern: #"https?://(?:[^\s<>()]|\([^\s<>()]*\))*$"#, options: .caseInsensitive
    )

    /// Preserve literal colons in code and links. A fence line itself can contain code.
    private static func inCodeOrLink(_ before: String) -> Bool {
        let lines = before.components(separatedBy: "\n")
        let line = lines.last ?? ""
        if ChatMarkup.isCodeFence(line) || lines.dropLast().filter(ChatMarkup.isCodeFence).count % 2 == 1 { return true }
        if line.replacingOccurrences(of: "```", with: "").components(separatedBy: "`").count % 2 == 0 { return true }
        return urlPrefix.firstMatch(in: line, range: NSRange(line.startIndex..., in: line)) != nil
    }

    /// Slack's names have hyphens where others have underscores, and either will do.
    private static func plain(_ name: String) -> String {
        let small = name.lowercased()
        return String(small.prefix(1)) + small.dropFirst().replacingOccurrences(of: "-", with: "_")
    }
}
