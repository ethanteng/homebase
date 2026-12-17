import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Notes and to-dos as the host has them (docs/notes.md, The API). Both are pages in My files, and a path is where one
// is there.

/// A note, as the list shows it.
public struct Note: Codable, Sendable, Hashable, Identifiable {
    public var path: String
    public var title: String
    /// How it goes on after its title.
    public var words: String
    /// Its notebook's folder, or nil for one in none.
    public var notebook: String?
    public var changed: Date
    /// `uncloud`, `evernote`, `notion` or `other`.
    public var kind: String
    public var editable: Bool
    /// Whether a link reaches it.
    public var shared: Bool

    public var id: String { path }

    public init(path: String, title: String, words: String, notebook: String?, changed: Date,
                kind: String = "uncloud", editable: Bool = true, shared: Bool = false) {
        self.path = path
        self.title = title
        self.words = words
        self.notebook = notebook
        self.changed = changed
        self.kind = kind
        self.editable = editable
        self.shared = shared
    }
}

public struct NotesPage: Codable, Sendable, Equatable {
    public var notes: [Note]
    /// Where the next page starts, or nil when this is the last.
    public let next: String?
    /// How many are still to be read, and are listed by their files' names until they are.
    public let reading: Int

    public init(notes: [Note], next: String?, reading: Int) {
        self.notes = notes
        self.next = next
        self.reading = reading
    }
}

public struct Notebook: Codable, Sendable, Hashable, Identifiable {
    public let path: String
    public let name: String
    /// `notes`, `evernote` or `notion`.
    public let from: String
    public let notes: Int

    public var id: String { path }

    public init(path: String, name: String, from: String, notes: Int) {
        self.path = path
        self.name = name
        self.from = from
        self.notes = notes
    }
}

public struct NotebookList: Codable, Sendable, Equatable {
    public let notebooks: [Notebook]
    public let notes: Int

    public init(notebooks: [Notebook], notes: Int) {
        self.notebooks = notebooks
        self.notes = notes
    }
}

/// Where a page is now, after it was named or moved.
public struct PlacedNote: Decodable, Sendable, Equatable {
    public let path: String
}

/// A line of a list, or a line with a day in a note.
public struct Todo: Codable, Sendable, Hashable, Identifiable {
    /// Made from its page and its words, so it's another once those change.
    public var id: String
    public var text: String
    public var done: Bool
    public var doneAt: Date?
    public var day: CalendarDay?
    /// The page it's in.
    public var path: String
    /// The list it's in, by name, or nil for one in a note.
    public var list: String?
    /// The note it's in, by title, or nil for one in a list.
    public var note: String?

    public init(id: String, text: String, done: Bool = false, doneAt: Date? = nil, day: CalendarDay? = nil,
                path: String, list: String? = nil, note: String? = nil) {
        self.id = id
        self.text = text
        self.done = done
        self.doneAt = doneAt
        self.day = day
        self.path = path
        self.list = list
        self.note = note
    }
}

public struct TodoList: Codable, Sendable, Hashable, Identifiable {
    public let path: String
    public let name: String
    /// Whether a link reaches it.
    public let shared: Bool
    /// How many in it are still to do.
    public let open: Int

    public var id: String { path }

    public init(path: String, name: String, shared: Bool, open: Int) {
        self.path = path
        self.name = name
        self.shared = shared
        self.open = open
    }
}

public struct TodosPage: Codable, Sendable, Equatable {
    public let todos: [Todo]
    public let lists: [TodoList]
    /// How many pages are still to be read.
    public let reading: Int

    public init(todos: [Todo], lists: [TodoList], reading: Int) {
        self.todos = todos
        self.lists = lists
        self.reading = reading
    }

    /// The ids a list's to-dos have now that it's been renamed, by those they had. An id is made from where the list is as
    /// well as from the words, so every one of them is another, and nothing else about them is. One that can't be told for
    /// sure, as the list was changed somewhere else in that moment, is left out.
    public func ids(in list: String, after renamed: TodosPage, to now: String) -> [String: String] {
        let were = todos.filter { $0.path == list && $0.list != nil }
        let are = renamed.todos.filter { $0.path == now && $0.list != nil }
        // Two can say the same, and then it's their order that tells them apart, which the host keeps.
        if were.elementsEqual(are, by: { $0.text == $1.text && $0.day == $1.day && $0.done == $1.done }) {
            return Dictionary(zip(were.map(\.id), are.map(\.id))) { first, _ in first }
        }
        let before = Dictionary(grouping: were, by: \.text)
        let after = Dictionary(grouping: are, by: \.text)
        return Dictionary(uniqueKeysWithValues: before.compactMap { text, same in
            guard same.count == 1, let found = after[text], found.count == 1 else { return nil }
            return (same[0].id, found[0].id)
        })
    }
}

public struct DoneTodos: Decodable, Sendable, Equatable {
    public let todos: [Todo]
    public let next: String?
}

/// What to change about a to-do. What isn't said stays as it is, and a day can be said to be none.
public struct TodoChange: Encodable, Sendable, Equatable {
    public var done: Bool?
    public var day: CalendarDay??
    public var text: String?
    public var list: String?

    public init(done: Bool? = nil, day: CalendarDay?? = nil, text: String? = nil, list: String? = nil) {
        self.done = done
        self.day = day
        self.text = text
        self.list = list
    }

    private enum Key: CodingKey { case done, day, text, list }

    public func encode(to encoder: any Encoder) throws {
        var said = encoder.container(keyedBy: Key.self)
        try said.encodeIfPresent(done, forKey: .done)
        if let day {
            if let day { try said.encode(day, forKey: .day) } else { try said.encodeNil(forKey: .day) }
        }
        try said.encodeIfPresent(text, forKey: .text)
        try said.encodeIfPresent(list, forKey: .list)
    }
}

/// A link to files of the person's, that anyone who has it can open.
public struct SharedLink: Decodable, Sendable, Hashable, Identifiable {
    public struct Item: Decodable, Sendable, Hashable {
        public let path: String
    }

    /// What the people with it can do, each everything the one before it can and more.
    public enum Access: String, Codable, Sendable, CaseIterable, Identifiable {
        case view, comment, edit

        public var id: String { rawValue }
    }

    public let id: String
    /// Nil only when the host can't read the address back any more.
    public let url: String?
    public let access: String
    public let items: [Item]

    /// Whether it shares this and nothing else.
    public func shares(only path: String) -> Bool { items.map(\.path) == [path] }
}

public struct SharedLinks: Decodable, Sendable, Equatable {
    /// Whether anybody away from the host can open a link at all.
    public let reachable: Bool
    public let links: [SharedLink]
}

extension UncloudClient {
    // MARK: Notes

    /// Notes, newest first: all of them, or a notebook's, or those that say something.
    public func notes(in notebook: String? = nil, saying query: String? = nil, before: String? = nil, limit: Int? = nil) async throws -> NotesPage {
        try await get(request("GET", "/api/notes", items: [
            ("notebook", notebook), ("q", query), ("before", before), ("limit", limit.map(String.init)),
        ]))
    }

    /// Refreshes as many notes as were visible by following the host's cursor across pages.
    public func notes(in notebook: String?, saying query: String?, keeping count: Int) async throws -> NotesPage {
        let most = 500
        var page = try await notes(in: notebook, saying: query, limit: min(max(1, count), most))
        var read = page.notes.count
        var result = page.notes
        var seen = Set(result.map(\.path))
        var cursors = Set<String>()
        while read < count, !page.notes.isEmpty, let cursor = page.next, cursors.insert(cursor).inserted {
            try Task.checkCancellation()
            page = try await notes(in: notebook, saying: query, before: cursor, limit: min(count - read, most))
            read += page.notes.count
            result.append(contentsOf: page.notes.filter { seen.insert($0.path).inserted })
        }
        return NotesPage(notes: result, next: page.next, reading: page.reading)
    }

    public func notebooks() async throws -> NotebookList { try await get("/api/notes/notebooks") }

    public func makeNotebook(_ name: String) async throws -> Notebook {
        try await get(request("POST", "/api/notes/notebooks", body: try JSONEncoder().encode(["name": name])))
    }

    /// Moves a note to another notebook, or to none.
    public func moveNote(_ path: String, to notebook: String?) async throws -> PlacedNote {
        struct Move: Encodable {
            let notebook: String?
            enum Key: CodingKey { case notebook }
            func encode(to encoder: any Encoder) throws {
                var said = encoder.container(keyedBy: Key.self)
                try said.encode(notebook, forKey: .notebook)
            }
        }
        return try await get(request("POST", "/api/notes/move", items: [("path", path)], body: try JSONEncoder().encode(Move(notebook: notebook))))
    }

    /// To Trash, with its pictures.
    public func deleteNote(_ path: String) async throws {
        try await done(request("DELETE", "/api/notes", items: [("path", path)]))
    }

    /// Keeps a picture beside a note, from a file here. Sent again with the same id, it's the one that's there.
    public func addNotePicture(_ file: URL, named name: String, to path: String, id: String) async throws -> (Data, HTTPURLResponse) {
        var request = request("POST", "/api/notes/pictures", items: [("path", path), ("name", name), ("uploadId", id)])
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        // What counts is that it keeps going: Funnel is not quick.
        request.timeoutInterval = 120
        return try await send(request, from: file)
    }

    // MARK: To-dos

    /// Everything still to do, what's been ticked since a moment, and every list.
    public func todos(doneSince since: Date) async throws -> TodosPage {
        try await get(request("GET", "/api/notes/todos", items: [("since", since.formatted(.iso8601))]))
    }

    /// What's been done, the last first.
    public func doneTodos(before: String? = nil) async throws -> DoneTodos {
        try await get(request("GET", "/api/notes/todos/done", items: [("before", before)]))
    }

    /// Adds one at the end of a list, or of the first when none is said.
    /// - Parameter id: Which one this is, the same each time it's sent, so that it's added once.
    public func addTodo(_ text: String, day: CalendarDay?, list: String?, id: String) async throws -> Todo {
        struct New: Encodable { let text: String; let day: CalendarDay?; let list: String?; let adding: String }
        return try await get(request("POST", "/api/notes/todos", body: try JSONEncoder().encode(New(text: text, day: day, list: list, adding: id))))
    }

    /// Changes one, and says how it is now. Its id may be another.
    public func changeTodo(_ id: String, _ change: TodoChange) async throws -> Todo {
        try await get(request("PATCH", "/api/notes/todos/\(Self.encodeOne(id))", body: try JSONEncoder().encode(change)))
    }

    /// Returns changed IDs for surviving duplicates when the host supplies them.
    @discardableResult
    public func deleteTodo(_ id: String) async throws -> [String: String]? {
        struct Deleted: Decodable { let updatedIds: [String: String]? }
        let result: Deleted = try await get(request("DELETE", "/api/notes/todos/\(Self.encodeOne(id))"))
        return result.updatedIds
    }

    public func makeList(_ name: String) async throws {
        try await done(request("POST", "/api/notes/lists", body: try JSONEncoder().encode(["name": name])))
    }

    public func renameList(_ path: String, to name: String) async throws -> PlacedNote {
        try await get(request("PATCH", "/api/notes/lists", items: [("path", path)], body: try JSONEncoder().encode(["name": name])))
    }

    /// To Trash, with what's in it.
    public func deleteList(_ path: String) async throws {
        try await done(request("DELETE", "/api/notes/lists", items: [("path", path)]))
    }

    // MARK: Sharing

    public func sharedLinks() async throws -> SharedLinks { try await get("/api/shares") }

    public func share(_ path: String, access: SharedLink.Access) async throws -> SharedLink {
        struct Share: Encodable { let paths: [String]; let access: SharedLink.Access }
        return try await get(request("POST", "/api/shares", body: try JSONEncoder().encode(Share(paths: [path], access: access))))
    }

    // MARK: For the note editor

    /// What the editor in the app's web view may ask of the host, as it's asked there: pages, what's beside them, and
    /// notes. It's the app's own page, but it shows what somebody wrote, so it can reach nothing else.
    public static func noteMayAsk(_ method: String, _ path: String) -> Bool {
        switch path {
        case "/api/files/page": method == "GET" || method == "PUT"
        case "/api/files/file": method == "GET"
        case "/api/files/page/copy", "/api/notes", "/api/notes/name": method == "POST"
        default: false
        }
    }

    /// Asks for one of those, as it came from the editor. Whatever the host answers is the editor's to make sense of.
    public func notePart(_ method: String, _ path: String, query: String?, headers: [String: String], body: Data?) async throws -> (Data, HTTPURLResponse) {
        guard Self.noteMayAsk(method, path), query?.contains("#") != true else { throw URLError(.unsupportedURL) }
        var request = request(method, path)
        if let query {
            guard let url = URL(string: address.url.absoluteString + path + "?" + query) else { throw URLError(.badURL) }
            request.url = url
        }
        for name in ["Content-Type", "If-Match", "If-None-Match", "X-Homebase-User"] {
            if let value = headers.first(where: { $0.key.caseInsensitiveCompare(name) == .orderedSame })?.value {
                request.setValue(value, forHTTPHeaderField: name)
            }
        }
        request.httpBody = body
        request.timeoutInterval = 60
        return try await send(request)
    }

    /// Something as it goes in an address.
    public static func encoded(_ text: String) -> String { encode(text) }

    /// What an address the editor made says under a name. A web page writes a space there as `+`, and a `+` as `%2B`.
    public static func given(_ name: String, in query: String?) -> String? {
        for pair in (query ?? "").split(separator: "&") {
            let parts = pair.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false).map { $0.replacingOccurrences(of: "+", with: " ").removingPercentEncoding }
            if parts.first == name { return parts.count > 1 ? parts[1] : "" }
        }
        return nil
    }

    // MARK: Asking

    private func done(_ request: URLRequest) async throws {
        let (data, response) = try await send(request)
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
    }

    /// One part of an address, whatever is in it.
    private static func encodeOne(_ part: String) -> String { encode(part).replacingOccurrences(of: "/", with: "%2F") }
}
