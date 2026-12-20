import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Notes and to-dos as the host has them (docs/notes.md, The API). Both are pages in My files, and a path is where one
// is there; or, of what somebody else here shares, an address that says nothing of where it is in theirs.

/// Whose something shared is.
public struct NoteOwner: Codable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String

    public init(id: String, name: String) {
        self.id = id
        self.name = name
    }
}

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
    /// Nil from a host that's too old to keep favorites.
    public var favorite: Bool?
    /// Whose it is, or nil for one's own.
    public var owner: NoteOwner?
    /// What can be done with it, being somebody else's, as `SharedLink.Access` says it.
    public var access: String?
    /// Whether it's been shared since they last looked.
    public var isNew: Bool?
    /// Whether it can be had off the list by itself, being somebody else's. One in a shared notebook goes with that.
    public var leaves: Bool?
    /// Whether it's shared with anybody here, being one's own.
    public var withPeople: Bool?

    public var id: String { path }
    /// Whether somebody's own link, or somebody here, has it too.
    public var isShared: Bool { shared || withPeople == true }

    public init(path: String, title: String, words: String, notebook: String?, changed: Date,
                kind: String = "uncloud", editable: Bool = true, shared: Bool = false, favorite: Bool? = nil,
                owner: NoteOwner? = nil, access: String? = nil, isNew: Bool? = nil, leaves: Bool? = nil, withPeople: Bool? = nil) {
        self.path = path
        self.title = title
        self.words = words
        self.notebook = notebook
        self.changed = changed
        self.kind = kind
        self.editable = editable
        self.shared = shared
        self.favorite = favorite
        self.owner = owner
        self.access = access
        self.isNew = isNew
        self.leaves = leaves
        self.withPeople = withPeople
    }
}

/// Which notes to list.
public struct NotesAsked: Hashable, Sendable {
    /// A notebook's folder, or a shared one's address, or nil for every note.
    public var notebook: String?
    public var favorites: Bool
    /// Only other people's.
    public var shared: Bool
    /// What they say, or nil for whatever it is.
    public var saying: String?

    public init(notebook: String? = nil, favorites: Bool = false, shared: Bool = false, saying: String? = nil) {
        self.notebook = notebook
        self.favorites = favorites
        self.shared = shared
        self.saying = saying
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

/// A notebook of somebody else's.
public struct SharedNotebook: Codable, Sendable, Hashable, Identifiable {
    public let path: String
    public let name: String
    public let owner: NoteOwner
    public let access: String
    public var isNew: Bool

    public var id: String { path }
}

public struct NotebookList: Codable, Sendable, Equatable {
    public var notebooks: [Notebook]
    public let notes: Int
    /// Nil from a host that's too old for people here to share with each other.
    public var sharedNotebooks: [SharedNotebook]?
    /// Whether anybody shares a note or a notebook with the person, and whether there's anybody else here to.
    public let anyShared: Bool?
    public let others: Bool?

    public init(notebooks: [Notebook], notes: Int, sharedNotebooks: [SharedNotebook]? = nil, anyShared: Bool? = nil, others: Bool? = nil) {
        self.notebooks = notebooks
        self.notes = notes
        self.sharedNotebooks = sharedNotebooks
        self.anyShared = anyShared
        self.others = others
    }
}

/// Somebody else here, and what they can do with something of the person's.
public struct PersonShare: Decodable, Sendable, Hashable, Identifiable {
    public let id: String
    public let name: String
    /// As `SharedLink.Access` says it, or nil when it isn't shared with them.
    public let access: String?
    /// What they can do with it because its notebook is shared with them, or, of a file, because a folder it's in is.
    public let notebook: String?
    public let folder: String?
}

/// How much other people share that's yet to be looked at.
public struct NewlyShared: Codable, Sendable, Equatable {
    public var notes: Int
    public var lists: Int
    /// Nil from a host from before files could be shared with people here.
    public var files: Int?

    public init(notes: Int = 0, lists: Int = 0, files: Int? = nil) {
        self.notes = notes
        self.lists = lists
        self.files = files
    }
}

/// Where a page is now, after it was named or moved.
public struct PlacedNote: Decodable, Sendable, Equatable {
    public let path: String
}

/// When a to-do is for, all of it nil for one that's for no day.
public struct TodoWhen: Hashable, Sendable {
    public var day: CalendarDay?
    /// The time on that day, as "15:00", or nil for any.
    public var time: String?
    /// How it comes back, as a page says it (`Repeat`), or nil when it doesn't.
    public var repeats: String?
    /// The day its repeat has it on, when only this one has been moved to another; nil when that's the day it's for.
    public var turn: CalendarDay?

    public init(day: CalendarDay? = nil, time: String? = nil, repeats: String? = nil, turn: CalendarDay? = nil) {
        self.day = day
        self.time = time
        self.repeats = repeats
        self.turn = turn
    }

    /// The day its repeat goes by.
    public var by: CalendarDay? { turn ?? day }
    /// The same for one that repeats, which can be moved away from it by itself; nil for any other.
    public var home: CalendarDay? { repeats == nil ? nil : by }

    /// What it is once somebody has chosen: only what they've chosen that's different from what they were shown, over what
    /// this is by now. The rest of it can have been changed somewhere else while they were choosing.
    public func choosing(_ chosen: TodoWhen, shown: TodoWhen) -> TodoWhen {
        let day = chosen.day == shown.day ? self.day : chosen.day
        guard day != nil else { return TodoWhen() }
        let repeats = chosen.repeats == shown.repeats ? self.repeats : chosen.repeats
        // Whose turn it is goes with the day and the repeat it was chosen with.
        let same = chosen.day == shown.day && chosen.repeats == shown.repeats && chosen.turn == shown.turn
        let turn = same ? self.turn : chosen.turn
        return TodoWhen(day: day, time: chosen.time == shown.time ? time : chosen.time, repeats: repeats,
                        turn: repeats == nil || turn == day ? nil : turn)
    }

    /// The same on another day, or on none, which has no time and nothing to come back after. All that come after it go by
    /// that day too.
    public func on(_ day: CalendarDay?) -> TodoWhen {
        guard let day else { return TodoWhen() }
        return TodoWhen(day: day, time: time, repeats: Repeat(repeats)?.following(by, to: day).text ?? repeats)
    }

    /// Only this one on another day, with the rest when they were.
    /// - Parameter home: The day its repeat had it on before any of it was changed.
    public func alone(on day: CalendarDay, from home: CalendarDay) -> TodoWhen {
        var when = on(home)
        (when.day, when.turn) = (day, day == home ? nil : home)
        return when
    }

    /// Whether its day could be for only this one or for all of them. Not for one on several days of the week, say: another
    /// day for one of them says nothing of the rest.
    /// - Parameter home: As for `alone`, or nil for one that has no others.
    public func asks(from home: CalendarDay?) -> Bool {
        guard let home, let by, day != home else { return false }
        return Repeat(repeats)?.goes(by: by) ?? false
    }

    /// On another day as somebody picks it: by itself, unless they've said that all of them go.
    public func picking(_ day: CalendarDay?, from home: CalendarDay?) -> TodoWhen {
        guard let day, let home, !(asks(from: home) && turn == nil) else { return on(day) }
        return alone(on: day, from: home)
    }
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
    /// The time on its day, and how it comes back after it.
    public var time: String?
    public var repeats: String?
    /// The day it would come back on, done now, or nil when it wouldn't.
    public var next: CalendarDay?
    /// The day its repeat has it on, when only this one has been moved to another.
    public var turn: CalendarDay?
    /// Which checklist line of its page it is, which is the order a list has them in. Nil from an older host.
    public var line: Int?

    public var when: TodoWhen {
        get { TodoWhen(day: day, time: time, repeats: repeats, turn: turn) }
        set { (day, time, repeats, turn) = (newValue.day, newValue.time, newValue.repeats, newValue.turn) }
    }

    private enum CodingKeys: String, CodingKey {
        case id, text, done, doneAt, day, path, list, note, time, repeats = "repeat", next, turn, line
    }

    public init(id: String, text: String, done: Bool = false, doneAt: Date? = nil, day: CalendarDay? = nil,
                path: String, list: String? = nil, note: String? = nil, time: String? = nil, repeats: String? = nil, next: CalendarDay? = nil,
                turn: CalendarDay? = nil, line: Int? = nil) {
        self.id = id
        self.text = text
        self.done = done
        self.doneAt = doneAt
        self.day = day
        self.path = path
        self.list = list
        self.note = note
        self.time = time
        self.repeats = repeats
        self.next = next
        self.turn = turn
        self.line = line
    }
}

public struct TodoList: Codable, Sendable, Hashable, Identifiable {
    public let path: String
    public let name: String
    /// Whether a link reaches it.
    public let shared: Bool
    /// How many in it are still to do.
    public let open: Int
    /// Whether it's where to-dos are kept that were put in no list. Nil from an older host, which has no such place.
    public let noList: Bool?
    /// Whose it is, what can be done with it and whether it's new, when it's somebody else's; and whether anybody here has
    /// it too when it's one's own.
    public var owner: NoteOwner?
    public var access: String?
    public var isNew: Bool?
    public var withPeople: Bool?

    public var id: String { path }
    /// Whether what's in it can be changed, as it can in one's own and in one that's been shared for that.
    public var canChange: Bool { owner == nil || access == SharedLink.Access.edit.rawValue }

    public init(path: String, name: String, shared: Bool = false, open: Int = 0, noList: Bool? = nil,
                owner: NoteOwner? = nil, access: String? = nil, isNew: Bool? = nil, withPeople: Bool? = nil) {
        self.path = path
        self.name = name
        self.shared = shared
        self.open = open
        self.noList = noList
        self.owner = owner
        self.access = access
        self.isNew = isNew
        self.withPeople = withPeople
    }

    /// The same list with another name, where that's put it.
    public func renamed(_ name: String, at path: String) -> TodoList {
        TodoList(path: path, name: name, shared: shared, open: open, noList: noList, owner: owner, access: access, isNew: isNew, withPeople: withPeople)
    }
}

public struct TodosPage: Codable, Sendable, Equatable {
    /// Each day's in order, with what's overdue under today, and those with no day as they are in their lists.
    public let todos: [Todo]
    /// In order, with the one that's no list first.
    public let lists: [TodoList]
    /// Those that have been put away. Nothing in them is among the to-dos. Nil from a host that's too old to put one away,
    /// and to keep a time, a repeat or an order.
    public let archived: [TodoList]?
    /// Whether the host keeps whose turn one is that's been moved by itself. Nil from one that's too old to.
    public let turns: Bool?
    /// How many pages are still to be read.
    public let reading: Int

    public init(todos: [Todo], lists: [TodoList], archived: [TodoList]? = nil, turns: Bool? = nil, reading: Int) {
        self.todos = todos
        self.lists = lists
        self.archived = archived
        self.turns = turns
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

/// What to change about a to-do. What isn't said stays as it is, and a day, a time and a repeat can be said to be none.
public struct TodoChange: Encodable, Sendable, Equatable {
    public var done: Bool?
    public var day: CalendarDay??
    public var time: String??
    public var repeats: String??
    /// The day its repeat has it on, or none when that's the day it's for. An older host doesn't know what to make of it.
    public var turn: CalendarDay??
    public var text: String?
    /// The list's page, or empty for no list.
    public var list: String?
    /// The day it is here, for one that repeats to come back after. An older host doesn't know what to make of it.
    public var today: CalendarDay?

    public init(done: Bool? = nil, day: CalendarDay?? = nil, time: String?? = nil, repeats: String?? = nil, turn: CalendarDay?? = nil, text: String? = nil,
                list: String? = nil, today: CalendarDay? = nil) {
        self.done = done
        self.day = day
        self.time = time
        self.repeats = repeats
        self.turn = turn
        self.text = text
        self.list = list
        self.today = today
    }

    /// What's different about when it's for. Whose turn it is is said whenever it could be another, since a day by itself
    /// moves only this one.
    public init(from: TodoWhen, to: TodoWhen) {
        let moved = (from.day, from.repeats, from.turn) != (to.day, to.repeats, to.turn) && to.repeats != nil
        self.init(day: from.day == to.day ? nil : .some(to.day), time: from.time == to.time ? nil : .some(to.time),
                  repeats: from.repeats == to.repeats ? nil : .some(to.repeats), turn: moved ? .some(to.turn) : nil)
    }

    private enum Key: String, CodingKey { case done, day, time, repeats = "repeat", turn, text, list, today }

    public func encode(to encoder: any Encoder) throws {
        var said = encoder.container(keyedBy: Key.self)
        try said.encodeIfPresent(done, forKey: .done)
        // None is said as null, which isn't the same as saying nothing.
        if let day { try said.encode(day, forKey: .day) }
        if let time { try said.encode(time, forKey: .time) }
        if let repeats { try said.encode(repeats, forKey: .repeats) }
        if let turn { try said.encode(turn, forKey: .turn) }
        try said.encodeIfPresent(text, forKey: .text)
        try said.encodeIfPresent(list, forKey: .list)
        try said.encodeIfPresent(today, forKey: .today)
    }
}

/// Where a to-do is put among others: on a day, or in a list whatever its day, beside one that's there.
public struct TodoPlace: Encodable, Sendable, Equatable {
    public var day: CalendarDay?
    /// The list's page, or empty for no list.
    public var list: String?
    /// The id of the one it goes after, or of the one it goes ahead of.
    public var after: String?
    public var before: String?
    public var today: CalendarDay

    public init(day: CalendarDay? = nil, list: String? = nil, after: String? = nil, before: String? = nil, today: CalendarDay) {
        self.day = day
        self.list = list
        self.after = after
        self.before = before
        self.today = today
    }
}

/// A link to files of the person's, that anyone who has it can open.
public struct SharedLink: Decodable, Sendable, Hashable, Identifiable {
    public struct Item: Decodable, Sendable, Hashable {
        public let path: String
        public let name: String?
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

    /// What else the page it shares links to that goes with it, come to only from there. Nil from a host that's too old for that.
    public let linked: [Item]?

    /// Whether it shares this and nothing else.
    public func shares(only path: String) -> Bool { items.map(\.path) == [path] }

    /// Whether it leads to this, by itself or in a folder.
    public func reaches(_ path: String) -> Bool { (items + (linked ?? [])).contains { path == $0.path || path.hasPrefix($0.path + "/") } }
}

/// Something of the person's own that a page of theirs links to, and who here has it already.
public struct LinkedThing: Decodable, Sendable, Hashable, Identifiable {
    public let path: String
    public let name: String
    public let isDirectory: Bool
    public let people: [String]
    /// Whether the page's link can open it without an additional grant (nil on older hosts).
    public let withLink: Bool?
    public var id: String { path }
}

public struct LinkedListing: Decodable, Sendable {
    public let linked: [LinkedThing]
    public let truncated: Bool?

    public init(linked: [LinkedThing], truncated: Bool? = nil) {
        self.linked = linked
        self.truncated = truncated
    }
}

public struct SharedLinks: Decodable, Sendable, Equatable {
    /// Whether anybody away from the host can open a link at all.
    public let reachable: Bool
    public let links: [SharedLink]
}

extension UncloudClient {
    // MARK: Notes

    /// Notes, newest first: all of them, or a notebook's, or the favorites, or other people's, or those that say something.
    /// What's shared is among them, since this knows it for what it is.
    public func notes(_ asked: NotesAsked = NotesAsked(), before: String? = nil, limit: Int? = nil) async throws -> NotesPage {
        try await get(request("GET", "/api/notes", items: [
            ("people", "true"), ("notebook", asked.notebook), ("favorites", asked.favorites ? "true" : nil), ("shared", asked.shared ? "true" : nil),
            ("q", asked.saying), ("before", before), ("limit", limit.map(String.init)),
        ]))
    }

    /// Refreshes as many notes as were visible by following the host's cursor across pages.
    public func notes(_ asked: NotesAsked, keeping count: Int) async throws -> NotesPage {
        let most = 500
        var page = try await notes(asked, limit: min(max(1, count), most))
        var read = page.notes.count
        var result = page.notes
        var seen = Set(result.map(\.path))
        var cursors = Set<String>()
        while read < count, !page.notes.isEmpty, let cursor = page.next, cursors.insert(cursor).inserted {
            try Task.checkCancellation()
            page = try await notes(asked, before: cursor, limit: min(count - read, most))
            read += page.notes.count
            result.append(contentsOf: page.notes.filter { seen.insert($0.path).inserted })
        }
        return NotesPage(notes: result, next: page.next, reading: page.reading)
    }

    public func notebooks() async throws -> NotebookList { try await get("/api/notes/notebooks") }

    public func makeNotebook(_ name: String) async throws -> Notebook {
        try await get(request("POST", "/api/notes/notebooks", body: try JSONEncoder().encode(["name": name])))
    }

    /// Gives a notebook another name, with everything in it going along. Says how it is now.
    public func renameNotebook(_ path: String, to name: String) async throws -> Notebook {
        try await get(request("PATCH", "/api/notes/notebooks", items: [("path", path)], body: try JSONEncoder().encode(["name": name])))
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

    /// Makes a note a favorite, or no longer one. It's no change to the note, which has the date it had.
    public func favoriteNote(_ path: String, _ favorite: Bool) async throws {
        try await done(request("POST", "/api/notes/favorite", items: [("path", path)], body: try JSONEncoder().encode(["favorite": favorite])))
    }

    /// To Trash, with its pictures.
    public func deleteNote(_ path: String) async throws {
        try await done(request("DELETE", "/api/notes", items: [("path", path)]))
    }

    /// Keeps a picture beside a note, from a file here. Sent again with the same id, it's the one that's there.
    public func addNotePicture(_ file: URL, named name: String, to path: String, id: String) async throws -> (Data, HTTPURLResponse) {
        try await add(file, as: "pictures", named: name, to: path, id: id)
    }

    /// Attaches a file of any other kind to a note, the same way. A host from before there were any says nothing of use
    /// about it, so what to do is said here.
    public func addNoteFile(_ file: URL, named name: String, to path: String, id: String) async throws -> (Data, HTTPURLResponse) {
        let (data, response) = try await add(file, as: "files", named: name, to: path, id: id)
        guard [404, 405].contains(response.statusCode), (try? JSONSerialization.jsonObject(with: data)) == nil, let url = response.url,
              let said = HTTPURLResponse(url: url, statusCode: 409, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])
        else { return (data, response) }
        return (Data(#"{"detail":"Update Uncloud on its computer to attach files to notes."}"#.utf8), said)
    }

    /// Asks for a file attached to somebody else's note, or to a page of theirs among files, by the address the editor has for
    /// it, to keep on this phone. Nil for an address of anything else.
    public func sharedNoteFileRequest(_ from: String) -> URLRequest? {
        guard let path = ["/api/notes/shared/page-file", "/api/files/page-file"].first(where: { from.hasPrefix($0 + "?") }), !from.contains("#"), let url = URL(string: address.url.absoluteString + from) else { return nil }
        var request = request("GET", path)
        request.url = url
        request.timeoutInterval = 120
        return request
    }

    private func add(_ file: URL, as what: String, named name: String, to path: String, id: String) async throws -> (Data, HTTPURLResponse) {
        var request = request("POST", "/api/notes/\(what)", items: [("path", path), ("name", name), ("uploadId", id)])
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        // What counts is that it keeps going: Funnel is not quick.
        request.timeoutInterval = 120
        return try await send(request, from: file)
    }

    // MARK: To-dos

    /// Everything still to do, what's been ticked since a moment, and every list.
    /// - Parameter today: The day it is here, which is when whatever repeats would come back from.
    public func todos(doneSince since: Date, today: CalendarDay = .today()) async throws -> TodosPage {
        try await get(request("GET", "/api/notes/todos", items: [("since", since.formatted(.iso8601)), ("today", today.description), ("people", "true")]))
    }

    /// What's been done, the last first: what was in one list, or everywhere what had a day.
    public func doneTodos(in list: String? = nil, before: String? = nil, limit: Int? = nil) async throws -> DoneTodos {
        try await get(request("GET", "/api/notes/todos/done", items: [
            ("people", "true"), ("list", list), ("dated", list == nil ? "true" : nil), ("before", before), ("limit", limit.map(String.init)),
        ]))
    }

    /// Adds one at the end of a list, or in none when none is said.
    /// - Parameter id: Which one this is, the same each time it's sent, so that it's added once.
    public func addTodo(_ text: String, when: TodoWhen, list: String?, id: String) async throws -> Todo {
        struct New: Encodable {
            let text: String, day: CalendarDay?, time: String?, repeats: String?, list: String?, adding: String
            enum CodingKeys: String, CodingKey { case text, day, time, repeats = "repeat", list, adding }
        }
        let new = New(text: text, day: when.day, time: when.time, repeats: when.repeats, list: list, adding: id)
        return try await get(request("POST", "/api/notes/todos", body: try JSONEncoder().encode(new)))
    }

    /// Puts one somewhere among others, and says how it is now.
    public func placeTodo(_ id: String, _ place: TodoPlace) async throws -> Todo {
        try await get(request("POST", "/api/notes/todos/\(Self.encodeOne(id))/place", body: try JSONEncoder().encode(place)))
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

    /// Puts a list out of sight with everything in it, or has it back.
    public func archiveList(_ path: String, _ archived: Bool) async throws {
        try await done(request("POST", "/api/notes/lists/archive", items: [("path", path)], body: try JSONEncoder().encode(["archived": archived])))
    }

    /// Puts a list after another, or first.
    public func placeList(_ path: String, after: String?) async throws {
        try await done(request("POST", "/api/notes/lists/place", items: [("path", path)], body: try JSONEncoder().encode(["after": after])))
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

    /// Lets whoever has a link do more or less with what it shares.
    public func changeLink(_ id: String, access: SharedLink.Access) async throws {
        try await done(request("PATCH", "/api/shares/\(Self.encodeOne(id))", body: try JSONEncoder().encode(["access": access])))
    }

    /// Has a link lead to these as well, which the page it shares links to, and to nothing else it did.
    public func changeLink(_ id: String, linked paths: [String]) async throws {
        try await done(request("PATCH", "/api/shares/\(Self.encodeOne(id))", body: try JSONEncoder().encode(["linked": paths])))
    }

    /// Turns a link off, for good.
    public func turnOffLink(_ id: String) async throws { try await done(request("DELETE", "/api/shares/\(Self.encodeOne(id))")) }

    // MARK: Sharing with people here

    private struct Everybody: Decodable { let people: [PersonShare] }

    /// Everybody else here, and what each can do with a note, a notebook or a list of the person's.
    public func people(with path: String) async throws -> [PersonShare] {
        let answer: Everybody = try await get(request("GET", "/api/notes/people", items: [("path", path)]))
        return answer.people
    }

    /// Lets somebody do this with it from now on, or nothing, and says what everybody can now.
    public func share(_ path: String, with person: String, access: SharedLink.Access?) async throws -> [PersonShare] {
        struct Share: Encodable { let person: String; let access: SharedLink.Access? }
        let answer: Everybody = try await get(request("PUT", "/api/notes/people", items: [("path", path)],
                                                      body: try JSONEncoder().encode(Share(person: person, access: access))))
        return answer.people
    }

    public func newlyShared() async throws -> NewlyShared { try await get("/api/notes/shared/new") }

    /// Something shared has been looked at, so it's not new any more.
    public func sawShared(_ path: String) async throws { try await done(request("POST", "/api/notes/shared/seen", items: [("path", path)])) }

    /// Off the person's list. Whoever's it is still has it.
    public func leaveShared(_ path: String) async throws { try await done(request("DELETE", "/api/notes/shared", items: [("path", path)])) }

    // MARK: For the note editor

    /// What the editor in the app's web view may ask of the host, as it's asked there: pages, what's beside them, and
    /// notes. It's the app's own page, but it shows what somebody wrote, so it can reach nothing else.
    public static func noteMayAsk(_ method: String, _ path: String) -> Bool {
        switch path {
        case "/api/files/page", "/api/notes/shared/page": method == "GET" || method == "PUT"
        case "/api/files/file", "/api/files/link", "/api/files/page-file", "/api/notes/shared/page-file": method == "GET"
        case "/api/files/page/copy", "/api/notes/shared/page/copy", "/api/notes", "/api/notes/name": method == "POST"
        default: false
        }
    }

    /// Where the note at a path is read from: somebody else's isn't in My files.
    public static func notePage(_ path: String) -> String { path.hasPrefix(".shared/") ? "/api/notes/shared/page" : "/api/files/page" }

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

    func done(_ request: URLRequest) async throws {
        let (data, response) = try await send(request)
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
    }

    /// One part of an address, whatever is in it.
    private static func encodeOne(_ part: String) -> String { encode(part).replacingOccurrences(of: "/", with: "%2F") }
}
