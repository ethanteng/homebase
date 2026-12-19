/// What's been said of favorites in My files since the lists on screen were made: shown at once, wherever the file is
/// listed, and right whichever of them answers first. A list that was asked for before something was said, or before
/// the host had heard it, doesn't undo it.
public struct FileStars: Sendable {
    private struct Said {
        var on: Bool
        let number: Int
        var heard = false
    }

    /// When a list was asked for, as far as favorites go.
    public struct Asking: Sendable {
        fileprivate let count: Int
        fileprivate let unheard: Set<String>
    }

    private var said: [String: Said] = [:]
    private var count = 0

    public init() {}

    /// Whether a file or folder is a favorite now; nil where the host is too old to keep them.
    public func isFavorite(_ entry: LibraryEntry) -> Bool? {
        entry.favorite.map { said[entry.path]?.on ?? $0 }
    }

    /// Says one is a favorite, or isn't. What's returned is for saying how telling the host went.
    public mutating func say(_ path: String, _ on: Bool) -> Int {
        count += 1
        said[path] = Said(on: on, number: count)
        return count
    }

    /// The host has heard it.
    public mutating func heard(_ path: String, _ number: Int) {
        if said[path]?.number == number { said[path]?.heard = true }
    }

    /// The host couldn't be told, so it's as it was. False when something else has been said of it since, which is what counts.
    public mutating func takeBack(_ path: String, _ number: Int) -> Bool {
        guard let was = said[path], was.number == number else { return false }
        said[path] = Said(on: !was.on, number: number, heard: true)
        return true
    }

    /// Before asking for a list.
    public func asking() -> Asking {
        Asking(count: count, unheard: Set(said.filter { !$0.value.heard }.keys))
    }

    /// What a list says, for what it knew about: a favorite can be changed in a browser too.
    public mutating func learn(_ entries: [LibraryEntry], since asking: Asking) {
        for entry in entries {
            guard let favorite = entry.favorite, let was = said[entry.path], was.on != favorite,
                  was.number <= asking.count, !asking.unheard.contains(entry.path) else { continue }
            said[entry.path]?.on = favorite
        }
    }
}
