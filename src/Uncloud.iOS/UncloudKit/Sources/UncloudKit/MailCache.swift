import Foundation

/// Mail this phone has seen, kept so the Mail tab opens at once and can be read when the host can't be reached
/// (docs/mail.md, The iPhone app): the mailboxes, the lists looked at, the conversations opened, and the pages
/// that show their messages. Nothing is copied ahead: only what was looked at, and only up to `mostBytes`, the
/// longest unused let go first. It lives in Caches, so iOS can take it back when it needs the room, and it's
/// one account's on one host, removed on signing out.
public actor MailCache {
    public let root: URL
    public let mostBytes: Int64
    /// What's kept, in bytes, once it's been counted.
    private var total: Int64?
    /// Emptied for good, as on signing out: nothing more is kept.
    private var closed = false

    public init(root: URL, mostBytes: Int64 = 200_000_000) {
        self.root = root
        self.mostBytes = mostBytes
    }

    /// A value as it was kept, and when.
    public struct Kept<Value: Sendable>: Sendable {
        public let value: Value
        public let saved: Date
    }

    private struct Envelope<Value: Codable>: Codable {
        let saved: Date
        let value: Value
    }

    /// Keeps a value under a name such as `mailboxes` or `conversations/12`, in place of what was kept before.
    public func keep<Value: Codable & Sendable>(_ value: Value, as name: String, at saved: Date = .now) {
        guard let data = try? JSONEncoder().encode(Envelope(saved: saved, value: value)) else { return }
        write(data, to: file(for: name))
    }

    /// What was kept under a name, if anything was and it can still be read. Reading it counts as using it.
    public func kept<Value: Codable & Sendable>(_ type: Value.Type, named name: String) -> Kept<Value>? {
        let file = file(for: name)
        guard let data = try? Data(contentsOf: file),
              let envelope = try? JSONDecoder().decode(Envelope<Value>.self, from: data)
        else { return nil }
        used(file)
        return Kept(value: envelope.value, saved: envelope.saved)
    }

    /// Lets go of what was kept under a name: a conversation deleted for good, say.
    public func forget(_ name: String) {
        let file = file(for: name)
        guard let size = Self.size(of: file) else { return }
        try? FileManager.default.removeItem(at: file)
        total = total.map { $0 - size }
    }

    /// The name a part of a message's page is kept under: what the page asked for, such as
    /// `/api/mail/messages/11/body?pictures=false`, under the conversation it was shown in. Found again by that
    /// alone, so they all go with the conversation even once its own file has been let go for room.
    public static func part(_ path: String, of conversation: Int64) -> String {
        "parts/\(conversation)/\(path)"
    }

    /// Lets go of every part kept of the pages of one conversation's messages.
    public func forgetParts(of conversation: Int64) {
        let prefix = Self.fileName("\(conversation)/")
        let folder = root.appendingPathComponent(Self.fileName("parts"), isDirectory: true)
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: folder.path) else { return }
        for name in names where name.hasPrefix(prefix) {
            let file = folder.appendingPathComponent(name)
            guard let size = Self.size(of: file) else { continue }
            guard (try? FileManager.default.removeItem(at: file)) != nil else { continue }
            total = total.map { $0 - size }
        }
    }

    /// Everything kept, as on signing out; and nothing kept after it.
    public func removeAll() {
        closed = true
        try? FileManager.default.removeItem(at: root)
        total = nil
    }

    /// Where a name is kept: its kind, before the first `/`, as a folder, and the rest, whatever it holds, as one
    /// file in it. A folder and one inside it (`Work` and `Work/2026`) are then two files side by side, never a
    /// file where the other needs a folder.
    func file(for name: String) -> URL {
        guard let slash = name.firstIndex(of: "/") else { return root.appendingPathComponent(Self.fileName(name)) }
        return root
            .appendingPathComponent(Self.fileName(String(name[..<slash])), isDirectory: true)
            .appendingPathComponent(Self.fileName(String(name[name.index(after: slash)...])))
    }

    /// Lowercase letters, digits, `-`, `_` and `.` as they are; anything else (`:`, `/`, spaces, `+`, and
    /// uppercase letters) as `%` and its hex, so different names never end up as the same file. Uppercase is
    /// encoded because this phone's disk doesn't tell `Work` from `work`. A name of dots alone is never `.`
    /// or `..`, and one too long for a file name is cut short and told apart by a hash of the whole, after a
    /// `~`, which is never in a name otherwise.
    static func fileName(_ part: String) -> String {
        var name = ""
        for byte in part.utf8 {
            let character = Character(UnicodeScalar(byte))
            let plain = character.isASCII && (character.isNumber || (character.isLetter && character.isLowercase)
                || "-_.".contains(character))
            if plain {
                name.append(character)
            } else {
                name += String(format: "%%%02X", byte)
            }
        }
        if name.isEmpty || name.allSatisfy({ $0 == "." }) { name = "%" + name }
        if name.utf8.count > mostNameBytes {
            name = String(name.prefix(mostNameBytes - 18)) + "~" + String(format: "%016llx", fnv1a(part))
        }
        return name
    }

    /// Well under the 255 bytes a file name can have.
    static let mostNameBytes = 200

    /// FNV-1a, 64 bits: the same for the same name on every run, which Swift's own hashing isn't.
    static func fnv1a(_ text: String) -> UInt64 {
        text.utf8.reduce(0xcbf2_9ce4_8422_2325) { ($0 ^ UInt64($1)) &* 0x0000_0100_0000_01b3 }
    }

    private func write(_ data: Data, to file: URL) {
        guard !closed else { return }
        let manager = FileManager.default
        // Counted before it's written, or the first write would count itself twice.
        let had = counted()
        let before = Self.size(of: file) ?? 0
        do {
            try manager.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: file, options: .atomic)
            #if os(iOS)
            // Unreadable while the phone is locked, as downloaded files are, but there to show when it's unlocked.
            try? manager.setAttributes([.protectionKey: FileProtectionType.completeUntilFirstUserAuthentication],
                                       ofItemAtPath: file.path)
            #endif
        } catch {
            return
        }
        let now = had - before + Int64(data.count)
        total = now
        if now > mostBytes { trim() }
    }

    /// Marks a file as just used, so it's among the last let go.
    private func used(_ file: URL) {
        try? FileManager.default.setAttributes([.modificationDate: Date()], ofItemAtPath: file.path)
    }

    private func counted() -> Int64 {
        if let total { return total }
        let counted = files().reduce(0) { $0 + $1.size }
        total = counted
        return counted
    }

    /// Lets the longest unused go until what's kept is well under the most.
    private func trim() {
        let goal = mostBytes * 8 / 10
        var now = counted()
        for file in files().sorted(by: { $0.used < $1.used }) where now > goal {
            guard (try? FileManager.default.removeItem(at: file.url)) != nil else { continue }
            now -= file.size
        }
        total = now
    }

    private func files() -> [(url: URL, size: Int64, used: Date)] {
        let keys: [URLResourceKey] = [.isRegularFileKey, .fileSizeKey, .contentModificationDateKey]
        guard let walk = FileManager.default.enumerator(at: root, includingPropertiesForKeys: keys) else { return [] }
        var found: [(URL, Int64, Date)] = []
        for case let url as URL in walk {
            guard let values = try? url.resourceValues(forKeys: Set(keys)), values.isRegularFile == true else { continue }
            found.append((url, Int64(values.fileSize ?? 0), values.contentModificationDate ?? .distantPast))
        }
        return found
    }

    private static func size(of file: URL) -> Int64? {
        (try? FileManager.default.attributesOfItem(atPath: file.path)[.size] as? NSNumber)?.int64Value
    }
}

/// A part of a message's page as the host sent it: its page, a picture in it, or one it asks for from the
/// internet. Kept with its headers, so it's shown as it was, with its policy.
public struct MailKeptPart: Codable, Sendable, Equatable {
    public let headers: [String: String]
    public let body: Data

    public init(headers: [String: String], body: Data) {
        self.headers = headers
        self.body = body
    }
}
