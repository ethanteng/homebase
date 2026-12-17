import Foundation
import Observation
import UncloudKit

/// What's to be done, as somebody sees and changes it (docs/notes.md, The iPhone app). A tick, a day or a deletion shows
/// at once and is sent in its turn, by the id the to-do has by then, and goes back to how it was if the host can't.
/// What's typed, for a new one or an old one's words, waits for the host in the form it was typed in, so it's never lost.
@MainActor
@Observable
final class TodosModel {
    /// A to-do on the screen, the same for as long as it's there, whatever becomes of its id.
    struct Row: Identifiable, Equatable {
        let id: Int
        var todo: Todo
    }

    /// Nil until they've been read.
    private(set) var rows: [Row]?
    private(set) var lists: [TodoList] = []
    private(set) var days = NoteDays()
    private(set) var loadFailure: String?
    private(set) var unreachable = false
    private var changing: Set<Int> = []
    @ObservationIgnored private var stale: Set<Int> = []
    /// Why the last thing done didn't work.
    var failure: String?
    var notice: String?

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored private let client: UncloudClient
    @ObservationIgnored private let cache: MailCache
    @ObservationIgnored private let signedOut: (String) -> Void
    @ObservationIgnored private var tail: Task<Void, Never>?
    /// How many changes are waiting or on their way.
    @ObservationIgnored private var waiting = 0
    /// Goes up with every change, so that a list asked for before one isn't shown after it.
    @ObservationIgnored private var changes = 0
    @ObservationIgnored private var loads = 0
    @ObservationIgnored private var made = 0
    /// Where lists that were renamed here have gone, by where they were, for whatever was asked of one meanwhile.
    @ObservationIgnored private var renamed: [String: String] = [:]

    init(client: UncloudClient, cache: MailCache, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.cache = cache
        self.signedOut = signedOut
    }

    // MARK: Reading them

    /// Reads them again, unless something is still being changed: they're read once it has been.
    func load() async {
        days = NoteDays()
        guard waiting == 0 else { return }
        if rows == nil, let kept = await cache.kept(TodosPage.self, named: "todos")?.value, rows == nil { take(kept) }
        loads += 1
        let (asked, before) = (loads, changes)
        do {
            let page = try await client.todos(doneSince: days.today.start(in: .current))
            guard asked == loads, before == changes else { return }
            unreachable = false
            loadFailure = nil
            take(page)
            await cache.keep(page, as: "todos")
            if page.reading > 0 {
                try await Task.sleep(for: .seconds(2))
                await load()
            }
        } catch {
            guard asked == loads else { return }
            switch error {
            case is CancellationError: break
            case UncloudError.signedOut(let message): signedOut(message)
            default:
                if case UncloudError.unreachable = error { unreachable = true }
                if rows == nil { loadFailure = error.localizedDescription }
            }
        }
    }

    private func take(_ page: TodosPage) {
        let known = Dictionary((rows ?? []).map { ($0.todo.id, $0.id) }) { first, _ in first }
        rows = page.todos.map { Row(id: known[$0.id] ?? next(), todo: $0) }
        lists = page.lists
        stale.removeAll()
    }

    private func next() -> Int {
        made += 1
        return made
    }

    // MARK: As they're shown

    struct Day: Identifiable {
        let day: CalendarDay
        let rows: [Row]
        var id: CalendarDay { day }
    }

    /// Those with a day, by day, with what's overdue under today.
    var byDay: [Day] {
        let dated = Dictionary(grouping: (rows ?? []).filter { $0.todo.day != nil }) { max($0.todo.day!, days.today) }
        return dated.keys.sorted().map { Day(day: $0, rows: dated[$0]!) }
    }

    func rows(in list: String) -> [Row] { (rows ?? []).filter { $0.todo.path == list && $0.todo.list != nil } }
    func list(at path: String) -> TodoList? { lists.first { $0.path == path } }

    // MARK: Changing them

    /// Does one thing after everything before it, and reads them all again once there's nothing left to do.
    private func queue<Value: Sendable>(_ work: @escaping @MainActor () async throws -> Value) async throws -> Value {
        waiting += 1
        changes += 1
        let before = tail
        let mine = Task { @MainActor in
            await before?.value
            return try await work()
        }
        tail = Task { _ = try? await mine.value }
        let result = await mine.result
        waiting -= 1
        if waiting == 0 { Task { await load() } }
        return try result.get()
    }

    private func set(_ row: Int, _ change: (inout Todo) -> Void) {
        changes += 1
        guard let at = rows?.firstIndex(where: { $0.id == row }) else { return }
        change(&rows![at].todo)
    }

    private func now(_ row: Int) -> Todo? { rows?.first { $0.id == row }?.todo }

    func isChanging(_ row: Row) -> Bool { changing.contains(row.id) }

    private func current(_ row: Int) throws -> Todo {
        if stale.contains(row) { throw Refusal(String(localized: "This to-do changed. Refresh the list and try again.")) }
        guard let todo = now(row) else { throw Refusal(String(localized: "That to-do isn’t there any more.")) }
        return todo
    }

    func tick(_ row: Row) {
        guard let previous = now(row.id) else { return }
        let done = !previous.done
        change(row, TodoChange(done: done)) { $0.done = done; $0.doneAt = done ? .now : nil } back: {
            $0.done = previous.done; $0.doneAt = previous.doneAt
        }
    }

    func setDay(_ row: Row, to day: CalendarDay?) {
        guard let previous = now(row.id), day != previous.day else { return }
        change(row, TodoChange(day: .some(day))) { $0.day = day } back: { $0.day = previous.day }
    }

    private func change(_ row: Row, _ change: TodoChange, show: (inout Todo) -> Void, back: @escaping (inout Todo) -> Void) {
        guard changing.insert(row.id).inserted else { return }
        set(row.id, show)
        Task {
            defer { changing.remove(row.id) }
            do {
                try await queue { [self] in
                    let id = try current(row.id).id
                    took(try await client.changeTodo(id, change), for: row.id)
                }
            } catch {
                set(row.id, back)
                say(error)
            }
        }
    }

    /// What the host says of one.
    private func took(_ now: Todo, for row: Int) {
        // Without a day, a line of a note isn't a to-do any more.
        if now.note != nil, now.day == nil {
            changes += 1
            rows?.removeAll { $0.id == row }
            return
        }
        set(row) { $0 = now }
    }

    func delete(_ row: Row) {
        guard changing.insert(row.id).inserted else { return }
        Task {
            defer { changing.remove(row.id) }
            do {
                try await queue { [self] in
                    let todo = try current(row.id)
                    guard let at = rows?.firstIndex(where: { $0.id == row.id }) else { return }
                    changes += 1
                    rows?.remove(at: at)
                    do {
                        let ids = try await client.deleteTodo(todo.id)
                        for sibling in rows ?? [] where sibling.todo.path == todo.path && sibling.todo.text == todo.text {
                            // Without a mapping, a duplicate's old ID can no longer be used safely.
                            if let ids {
                                if let id = ids[sibling.todo.id] { set(sibling.id) { $0.id = id } }
                            } else {
                                stale.insert(sibling.id)
                            }
                        }
                    } catch {
                        changes += 1
                        rows?.insert(Row(id: row.id, todo: todo), at: min(at, rows?.count ?? 0))
                        throw error
                    }
                }
            } catch {
                say(error)
            }
        }
    }

    /// Adds one, and waits for the host to have it.
    /// - Parameter id: Which one this is, the same each time the same thing is tried, so that it's added once.
    func add(_ text: String, day: CalendarDay?, list: String?, id: String) async throws {
        try await asking {
            let todo = try await self.client.addTodo(text, day: day, list: list.map(self.place), id: id)
            self.changes += 1
            if self.rows?.contains(where: { $0.todo.id == todo.id }) != true { self.rows = (self.rows ?? []) + [Row(id: self.next(), todo: todo)] }
        }
    }

    /// Changes one's words, its day and its list together, and waits for the host to have it.
    func save(_ row: Row, _ change: TodoChange) async throws {
        guard changing.insert(row.id).inserted else { throw Refusal(String(localized: "This to-do is still being changed. Try again in a moment.")) }
        defer { changing.remove(row.id) }
        try await asking {
            let id = try self.current(row.id).id
            var change = change
            change.list = change.list.map(self.place)
            self.took(try await self.client.changeTodo(id, change), for: row.id)
        }
    }

    /// Puts back one that's been ticked off and may not be on the page.
    func untick(_ todo: Todo) async throws {
        try await asking { _ = try await self.client.changeTodo(todo.id, TodoChange(done: false)) }
    }

    func done(before: String? = nil) async throws -> DoneTodos {
        do { return try await client.doneTodos(before: before) } catch { throw ended(error) }
    }

    // MARK: Lists

    func makeList(_ name: String) async throws { try await asking { try await self.client.makeList(name) } }

    /// Says where it is now, which is how it's known. Its to-dos are known by other ids from then on, which they're given
    /// before anything that's waiting is done: a tick made meanwhile goes by the one its to-do has by then.
    func renameList(_ path: String, to name: String) async throws -> String {
        var placed = path
        try await asking {
            let path = self.place(path)
            let since = self.days.today.start(in: .current)
            let before = try await self.client.todos(doneSince: since)
            placed = try await self.client.renameList(path, to: name).path
            let after = try? await self.client.todos(doneSince: since)
            let ids = after.map { before.ids(in: path, after: $0, to: placed) } ?? [:]
            self.changes += 1
            if placed != path { (self.renamed[path], self.renamed[placed]) = (placed, nil) }
            self.lists = self.lists.map { $0.path == path ? TodoList(path: placed, name: name, shared: $0.shared, open: $0.open) : $0 }
            for at in (self.rows ?? []).indices where self.rows![at].todo.path == path {
                // One whose new id isn't known can't be asked for until they've been read again.
                if let id = ids[self.rows![at].todo.id] { self.rows![at].todo.id = id } else { self.stale.insert(self.rows![at].id) }
                (self.rows![at].todo.path, self.rows![at].todo.list) = (placed, name)
            }
        }
        return placed
    }

    /// Where a list is by now, if it's been renamed here since that was where it was.
    private func place(_ path: String) -> String {
        var path = path
        while !lists.contains(where: { $0.path == path }), let now = renamed[path] { path = now }
        return path
    }

    func deleteList(_ path: String) async throws {
        try await asking { try await self.client.deleteList(self.place(path)) }
        notice = String(localized: "Moved to Trash.")
    }

    // MARK: Failing

    private func asking(_ work: @escaping @MainActor () async throws -> Void) async throws {
        do { try await queue(work) } catch { throw ended(error) }
    }

    private func ended(_ error: any Error) -> any Error {
        guard case UncloudError.signedOut(let message) = error else { return error }
        signedOut(message)
        return CancellationError()
    }

    private func say(_ error: any Error) {
        let error = ended(error)
        if !(error is CancellationError) { failure = error.localizedDescription }
    }

    /// Waits for what's on its way, and for what's only just been asked.
    func settle() async {
        while waiting > 0 || !changing.isEmpty {
            await tail?.value
            await Task.yield()
        }
    }
}
