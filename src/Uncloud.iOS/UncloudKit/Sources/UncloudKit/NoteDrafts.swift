import Foundation

/// What's typed in notes and isn't known to be saved, kept on this phone until it is (docs/notes.md, The iPhone app).
/// iOS closes an app that's in the background whenever it likes, and the host can be out of reach for as long as it
/// likes, so what somebody typed can't only be in the open note. It's one account's on one host, and stays when a
/// session ends by itself, for when they're back; signing out takes it away.
///
/// Written as it's handed over, not a moment later, so it's kept in the order it was typed. It isn't in Caches, which
/// iOS empties when it needs the room.
public struct NoteDrafts: Sendable {
    public let root: URL

    public init(root: URL) {
        self.root = root
    }

    /// One page's, by the key the editor gave it. What's in it is the editor's own business.
    public struct Kept: Sendable, Equatable {
        public let key: String
        public let draft: String
    }

    /// Keeps what's typed, in place of what was kept before under the same key. Says whether it could.
    @discardableResult
    public func keep(_ draft: String, as key: String) -> Bool {
        guard let file = file(key) else { return false }
        do {
            try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
            #if os(iOS)
            // Written even as the phone locks on it, and unreadable until it's first unlocked.
            try Data(draft.utf8).write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
            #else
            try Data(draft.utf8).write(to: file, options: .atomic)
            #endif
            return true
        } catch {
            return false
        }
    }

    /// Lets go of what's been saved.
    public func forget(_ key: String) {
        guard let file = file(key) else { return }
        try? FileManager.default.removeItem(at: file)
    }

    /// Everything kept.
    public var all: [Kept] {
        let names = (try? FileManager.default.contentsOfDirectory(atPath: root.path)) ?? []
        return names.sorted().compactMap { name in
            guard name.hasSuffix(Self.ending), let data = try? Data(contentsOf: root.appendingPathComponent(name)) else { return nil }
            return Kept(key: String(name.dropLast(Self.ending.count)), draft: String(decoding: data, as: UTF8.self))
        }
    }

    public var isEmpty: Bool {
        !((try? FileManager.default.contentsOfDirectory(atPath: root.path)) ?? []).contains { $0.hasSuffix(Self.ending) }
    }

    public func removeAll() {
        try? FileManager.default.removeItem(at: root)
    }

    private static let ending = ".draft.json"

    /// A key is a word the editor made up, and nothing else decides where on this phone a file is written.
    private func file(_ key: String) -> URL? {
        guard !key.isEmpty, key.count <= 64, key.allSatisfy({ $0.isASCII && ($0.isLetter || $0.isNumber) }) else { return nil }
        return root.appendingPathComponent(key + Self.ending)
    }
}
