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
    /// Whether the host takes photos from a phone. Nil from one from before it did.
    public let photos: Bool?
    /// Whether an administrator has turned calls on (docs/calls.md). Nil from a host from before them.
    public let calls: Bool?
    /// What links to calls there start with, while they're on.
    public let callsAt: String?

    public init(setupNeeded: Bool, hostConfigured: Bool, user: User?, mail: Bool? = nil, chat: Bool? = nil, calendar: Bool? = nil, photos: Bool? = nil,
                calls: Bool? = nil, callsAt: String? = nil) {
        self.setupNeeded = setupNeeded
        self.hostConfigured = hostConfigured
        self.user = user
        self.mail = mail
        self.chat = chat
        self.calendar = calendar
        self.photos = photos
        self.calls = calls
        self.callsAt = callsAt
    }
}

/// One file or folder in My files, or in what somebody else here shares.
public struct LibraryEntry: Decodable, Sendable, Hashable, Identifiable {
    public let name: String
    /// Where it is inside the account's own folder, `/`-separated, which is how the host is asked for it. Somebody else's
    /// is known by an address, which says nothing of where it is in theirs: `SharedAddress`.
    public let path: String
    public let isDirectory: Bool
    /// The file's size; nil for a folder, which the host doesn't measure in a listing.
    public let size: Int64?
    public let modifiedAt: Date
    /// Whether the person has made it a favorite; nil from a host that's too old to keep them.
    public let favorite: Bool?
    /// How the host can show it without it being downloaded, as image or text, or nil when it can't.
    public let preview: String?
    /// Whose it is, when it's somebody else's, and what the person can do with it, as `SharedLink.Access` says it.
    public let owner: NoteOwner?
    public let access: String?
    /// Whether it's been shared since the person last looked, when it's somebody else's.
    public var isNew: Bool?
    /// Whether it's the very thing that's shared, rather than something in it.
    public let leaves: Bool?
    /// Whether the drive that was added to Uncloud is there, when this is the folder it is in My files; nil for anything else.
    public let driveConnected: Bool?

    public var id: String { path }

    /// Whether this is on a drive that isn't there, so there's nothing to open.
    public var isAway: Bool { driveConnected == false }

    /// Whether the person can have it, rather than only look at it.
    public var canDownload: Bool { owner == nil || access == SharedLink.Access.edit.rawValue }

    /// What comes after the last dot in the name, without it, or "" when there is none.
    public var fileExtension: String {
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex else { return "" }
        return String(name[name.index(after: dot)...])
    }

    public init(name: String, path: String, isDirectory: Bool, size: Int64?, modifiedAt: Date, favorite: Bool? = nil, preview: String? = nil,
                owner: NoteOwner? = nil, access: String? = nil, isNew: Bool? = nil, leaves: Bool? = nil, driveConnected: Bool? = nil) {
        self.name = name
        self.path = path
        self.isDirectory = isDirectory
        self.size = size
        self.modifiedAt = modifiedAt
        self.favorite = favorite
        self.preview = preview
        self.owner = owner
        self.access = access
        self.isNew = isNew
        self.leaves = leaves
        self.driveConnected = driveConnected
    }
}

/// What something of somebody else's is known by: `.shared/`, the share, what the thing that's shared is called, and where
/// in it. No path in anybody's own files starts that way.
public enum SharedAddress {
    public static func isOne(_ path: String) -> Bool { path.hasPrefix(".shared/") }

    /// The very thing that's shared, of something in it.
    public static func top(of path: String) -> String { path.split(separator: "/").prefix(3).joined(separator: "/") }

    /// What says which share something is of, the same for everything in a shared notebook.
    public static func share(of path: String) -> String { path.split(separator: "/").prefix(2).joined(separator: "/") }

    /// The folders that lead to a path, by name: none of what says whose share it is.
    public static func names(in path: String) -> [String] {
        Array(path.split(separator: "/").map(String.init).dropFirst(isOne(path) ? 2 : 0))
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
    /// Whose the folder is, when it's somebody else's, and what the person can do in it.
    public let owner: NoteOwner?
    public let access: String?
    /// Whether what it's in has been shared since they last looked; nil from a host from before files could be shared with
    /// people here.
    public let isNew: Bool?

    /// A host that supports sharing can have shared favorites even with no files of one's own.
    public var canBrowseFavorites: Bool { favorite != nil && (isNew != nil || !entries.isEmpty) }

    public init(path: String, entries: [LibraryEntry], skippedCount: Int, favorite: Bool? = nil, owner: NoteOwner? = nil,
                access: String? = nil, isNew: Bool? = nil) {
        self.path = path
        self.entries = entries
        self.skippedCount = skippedCount
        self.favorite = favorite
        self.owner = owner
        self.access = access
        self.isNew = isNew
    }
}

/// `GET /api/files/favorites`: the person's favorites, from whichever folder each is in. `GET /api/files/shared`: what
/// other people here share with them.
public struct ListedFiles: Decodable, Sendable, Equatable {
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
