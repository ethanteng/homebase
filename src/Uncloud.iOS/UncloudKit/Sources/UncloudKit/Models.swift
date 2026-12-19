import Foundation

// What the host answers with, as far as the app uses it. Anything else a host sends is ignored, so a
// newer host that says more still decodes; anything a later host adds is optional here.

/// Somebody with an account on the host.
public struct User: Codable, Sendable, Hashable {
    public let id: String
    public let username: String
    public let displayName: String
    public let isAdmin: Bool

    public init(id: String, username: String, displayName: String, isAdmin: Bool) {
        self.id = id
        self.username = username
        self.displayName = displayName
        self.isAdmin = isAdmin
    }
}

/// `GET /api/session`: whether the host has been set up at all, and who this session is, if anybody.
public struct SessionState: Decodable, Sendable, Equatable {
    public let setupNeeded: Bool
    public let hostConfigured: Bool
    public let user: User?
    /// Whether mail is turned on for this person under People. Nil from a host from before mail.
    public let mail: Bool?
    /// Whether this person has Chat, which is on unless an administrator turned it off. Nil from a host from before Chat.
    public let chat: Bool?
    /// Whether a calendar is turned on for this person under People. Nil from a host from before calendars.
    public let calendar: Bool?

    public init(setupNeeded: Bool, hostConfigured: Bool, user: User?, mail: Bool? = nil, chat: Bool? = nil, calendar: Bool? = nil) {
        self.setupNeeded = setupNeeded
        self.hostConfigured = hostConfigured
        self.user = user
        self.mail = mail
        self.chat = chat
        self.calendar = calendar
    }
}

/// One file or folder in My files.
public struct LibraryEntry: Decodable, Sendable, Hashable, Identifiable {
    public let name: String
    /// Where it is inside the account's own folder, `/`-separated, which is how the host is asked for it.
    public let path: String
    public let isDirectory: Bool
    /// The file's size; nil for a folder, which the host doesn't measure in a listing.
    public let size: Int64?
    public let modifiedAt: Date
    /// Whether the person has made it a favorite; nil from a host that's too old to keep them.
    public let favorite: Bool?

    public var id: String { path }

    /// What comes after the last dot in the name, without it, or "" when there is none.
    public var fileExtension: String {
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex else { return "" }
        return String(name[name.index(after: dot)...])
    }

    public init(name: String, path: String, isDirectory: Bool, size: Int64?, modifiedAt: Date, favorite: Bool? = nil) {
        self.name = name
        self.path = path
        self.isDirectory = isDirectory
        self.size = size
        self.modifiedAt = modifiedAt
        self.favorite = favorite
    }
}

/// `GET /api/files`: one folder, folders first and then by name, as the host sorts it.
public struct DirectoryListing: Decodable, Sendable, Equatable {
    public let path: String
    public let entries: [LibraryEntry]
    /// Things in the folder the host left out: links, and anything it couldn't read.
    public let skippedCount: Int
    /// Whether the folder itself is a favorite; nil from a host that's too old to keep them.
    public let favorite: Bool?

    public init(path: String, entries: [LibraryEntry], skippedCount: Int, favorite: Bool? = nil) {
        self.path = path
        self.entries = entries
        self.skippedCount = skippedCount
        self.favorite = favorite
    }
}

/// `GET /api/files/favorites`: the person's favorites, from whichever folder each is in.
public struct FavoriteFiles: Decodable, Sendable, Equatable {
    public let entries: [LibraryEntry]
}

/// `GET /api/files/search`: what a folder, and every folder under it, holds with each word typed in
/// its name, nearest first.
public struct SearchResults: Decodable, Sendable, Equatable {
    /// The folder searched.
    public let path: String
    public let entries: [LibraryEntry]
    /// False when there was more than the host sends at once, and the rest were left out.
    public let complete: Bool

    public init(path: String, entries: [LibraryEntry], complete: Bool) {
        self.path = path
        self.entries = entries
        self.complete = complete
    }
}
