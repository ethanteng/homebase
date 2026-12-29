import Foundation

/// A stretch of a message's text, as chat writes it (docs/chat.md, Messages): **bold**, _italics_, `code`, mentions kept
/// as `<@id>`, and addresses made into links. The same rules as the web app's (chatText.tsx), so a message reads the same
/// wherever it's read.
public indirect enum ChatSpan: Equatable, Sendable {
    case text(String)
    case bold([ChatSpan])
    case italic([ChatSpan])
    case code(String)
    case mention(String)
    case link(String)
}

/// A message's lines, grouped: paragraphs, `>` quotes, and blocks of code between three backticks.
public enum ChatBlock: Equatable, Sendable {
    /// Lines of text, each a list of spans.
    case paragraph([[ChatSpan]])
    case quote([[ChatSpan]])
    case code(String)
}

public enum ChatMarkup {
    // One of: `code`, a mention, **bold**, _italics_ (not inside a word), or an address. An address stops before what
    // usually ends a sentence, and keeps brackets that open and close inside it.
    private static let inline = try! NSRegularExpression(pattern: #"""
        (`[^`\n]+`)|<@([0-9a-f]{32})>|\*\*([^*\n]+)\*\*|(?<![\p{L}\p{N}_])_([^_\n]+)_(?![\p{L}\p{N}_])|(https?://(?:[^\s<>()]|\([^\s<>()]*\))*(?:[^\s<>().,;:!?\]'"]|\([^\s<>()]*\)))
        """#)

    static func isCodeFence(_ line: String) -> Bool {
        line.trimmingCharacters(in: .whitespaces).hasPrefix("```")
    }

    /// A message's text as blocks of lines.
    public static func blocks(_ body: String) -> [ChatBlock] {
        let lines = body.components(separatedBy: "\n")
        var blocks: [ChatBlock] = []
        var index = 0
        func quoted(_ line: String) -> Bool { line.hasPrefix(">") }
        while index < lines.count {
            let line = lines[index]
            if isCodeFence(line) {
                var code: [String] = []
                let first = String(line.trimmingCharacters(in: .whitespaces).dropFirst(3))
                if !first.isEmpty { code.append(first) }
                index += 1
                while index < lines.count && !isCodeFence(lines[index]) {
                    code.append(lines[index])
                    index += 1
                }
                index += 1
                blocks.append(.code(code.joined(separator: "\n")))
                continue
            }
            if quoted(line) {
                var said: [[ChatSpan]] = []
                while index < lines.count && quoted(lines[index]) {
                    var rest = lines[index].dropFirst()
                    if rest.first == " " { rest = rest.dropFirst() }
                    said.append(spans(String(rest)))
                    index += 1
                }
                blocks.append(.quote(said))
                continue
            }
            var plain: [[ChatSpan]] = []
            while index < lines.count && !isCodeFence(lines[index]) && !quoted(lines[index]) {
                plain.append(spans(lines[index]))
                index += 1
            }
            blocks.append(.paragraph(plain))
        }
        return blocks
    }

    /// One line as spans.
    public static func spans(_ line: String) -> [ChatSpan] {
        let text = line as NSString
        var spans: [ChatSpan] = []
        var last = 0
        for match in inline.matches(in: line, range: NSRange(location: 0, length: text.length)) {
            if match.range.location > last {
                spans.append(.text(text.substring(with: NSRange(location: last, length: match.range.location - last))))
            }
            func group(_ number: Int) -> String? {
                let range = match.range(at: number)
                return range.location == NSNotFound ? nil : text.substring(with: range)
            }
            if let code = group(1) {
                spans.append(.code(String(code.dropFirst().dropLast())))
            } else if let mention = group(2) {
                spans.append(.mention(mention))
            } else if let bold = group(3) {
                spans.append(.bold(Self.spans(bold)))
            } else if let italic = group(4) {
                spans.append(.italic(Self.spans(italic)))
            } else if let link = group(5) {
                spans.append(.link(link))
            }
            last = match.range.location + match.range.length
        }
        if last < text.length { spans.append(.text(text.substring(from: last))) }
        return spans
    }

    /// What a message says without its formatting: mentions as names, and the marks that make bold, italics and code
    /// left out, as a list's line of what a conversation last said, or a copy of it, should read.
    public static func plain(_ text: String, people: [String: ChatPerson]) -> String {
        func flat(_ spans: [ChatSpan]) -> String {
            spans.map { span in
                switch span {
                case .text(let text), .code(let text), .link(let text): text
                case .bold(let inner), .italic(let inner): flat(inner)
                case .mention(let id): "@\(people[id]?.name ?? "somebody")"
                }
            }.joined()
        }
        return text.components(separatedBy: "\n").map { flat(spans($0)) }.joined(separator: "\n")
    }

    /// What a list shows of what a conversation last said: who said it in a channel, or "You" when it was the person
    /// here, and the files that came with it when there's no text.
    public static func preview(_ last: ChatPreview, in conversation: ChatConversation, me: String,
                               people: [String: ChatPerson]) -> String {
        var said = plain(last.text, people: people)
        if said.isEmpty {
            said = last.attachments == 1 ? "1 file" : "\(last.attachments) files"
        }
        if last.author == me { return "You: \(said)" }
        guard conversation.isChannel || conversation.people.count > 2 else { return said }
        let name = people[last.author]?.name ?? "Somebody"
        return "\(name.split(separator: " ").first.map(String.init) ?? name): \(said)"
    }

}

/// Somebody chosen from the suggestions while writing: where the @ of their name is in what's typed, counted in
/// characters, and who.
public struct ChatChosen: Equatable, Sendable {
    public var at: Int
    public let name: String
    public let id: String

    public init(at: Int, name: String, id: String) {
        self.at = at
        self.name = name
        self.id = id
    }
}

/// Mentions while writing, as the web app has them (chatText.tsx): each one chosen is remembered by where it is, which
/// moves as the text around it changes, and only those are sent as mentions.
public enum ChatMentions {
    /// A message's text to edit: its mentions as @Name, and where each is.
    public static func names(_ body: String, people: [String: ChatPerson]) -> (text: String, chosen: [ChatChosen]) {
        var chosen: [ChatChosen] = []
        var text = ""
        let pattern = try! NSRegularExpression(pattern: "<@([0-9a-f]{32})>")
        let source = body as NSString
        var last = 0
        for match in pattern.matches(in: body, range: NSRange(location: 0, length: source.length)) {
            let id = source.substring(with: match.range(at: 1))
            guard let person = people[id] else { continue }
            text += source.substring(with: NSRange(location: last, length: match.range.location - last))
            chosen.append(ChatChosen(at: text.count, name: person.name, id: id))
            text += "@\(person.name)"
            last = match.range.location + match.range.length
        }
        return (text + source.substring(from: last), chosen)
    }

    /// Who was chosen, after what's typed changed: those before the change stay, those after move along with it, and one
    /// the change went into is no longer a mention.
    public static func keep(_ chosen: [ChatChosen], from before: String, to after: String) -> [ChatChosen] {
        let old = Array(before), new = Array(after)
        let shorter = min(old.count, new.count)
        var start = 0
        while start < shorter && old[start] == new[start] { start += 1 }
        var end = 0
        while end < shorter - start && old[old.count - 1 - end] == new[new.count - 1 - end] { end += 1 }
        let changedTo = old.count - end
        let moved = new.count - old.count
        return chosen.compactMap { one in
            if one.at + 1 + one.name.count <= start { return one }
            if one.at >= changedTo { return ChatChosen(at: one.at + moved, name: one.name, id: one.id) }
            return nil
        }
    }

    /// What's typed, as it's sent: each @Name chosen becomes <@id> just there, while it still reads @Name with the name
    /// ending there. The same name typed anywhere else stays as it was written.
    public static func body(_ text: String, chosen: [ChatChosen]) -> String {
        let characters = Array(text)
        var body = ""
        var last = 0
        for one in chosen.sorted(by: { $0.at < $1.at }) {
            let written = Array("@\(one.name)")
            let stop = one.at + written.count
            guard one.at >= last, stop <= characters.count, Array(characters[one.at..<stop]) == written else { continue }
            if stop < characters.count, characters[stop].isLetter || characters[stop].isNumber || characters[stop] == "_" { continue }
            body += String(characters[last..<one.at]) + "<@\(one.id)>"
            last = stop
        }
        return body + String(characters[last...])
    }

    /// What's being asked for, when the text before the caret ends with @ and the start of a name: what's typed after
    /// the @, and where the @ is.
    public static func asking(in text: String) -> (query: String, at: Int)? {
        let characters = Array(text)
        var index = characters.count - 1
        var typed = 0
        while index >= 0 {
            let character = characters[index]
            if character == "@" {
                guard index == 0 || characters[index - 1].isWhitespace else { return nil }
                return (String(characters[(index + 1)...]), index)
            }
            if character.isWhitespace || typed >= 30 { return nil }
            typed += 1
            index -= 1
        }
        return nil
    }

    /// The people whose names start with what's asked for, or have a word that does: at most six.
    public static func suggestions(for query: String, among people: [ChatPerson]) -> [ChatPerson] {
        let asked = query.lowercased()
        return Array(people.filter { person in
            let name = person.name.lowercased()
            return name.hasPrefix(asked) || name.split(separator: " ").contains { $0.hasPrefix(asked) }
        }.prefix(6))
    }
}
