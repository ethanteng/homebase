import Foundation
import Observation
import SwiftUI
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
        /// Ticked or unticked just now, and still where it was whichever it is, for changing one's mind.
        var justDone = false
    }

    struct QuickAdd: Identifiable {
        let sending: Sending
        var failed = false
        var id: String { sending.id }
    }

    private var quickAdds: [QuickAdd] = []

    /// Nil until they've been read.
    private(set) var rows: [Row]?
    /// In order, with the one that's no list first.
    private(set) var lists: [TodoList] = []
    private(set) var archived: [TodoList] = []
    /// Whether the host keeps a time, a repeat and an order, and lists that have been put away. One that's older doesn't.
    private(set) var plans = false
    /// Whether the host can move one that repeats by itself.
    private(set) var turns = false
    /// How many times they've been read, for whatever reads something else along with them.
    private(set) var reads = 0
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

    /// Told once a list that's newly shared has been looked at, or isn't there any more.
    @ObservationIgnored var looked: () async -> Void = {}
    @ObservationIgnored private var seeing: Set<String> = []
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
        let known = Dictionary((rows ?? []).filter { !stale.contains($0.id) }.map { ($0.todo.id, $0) }) { first, _ in first }
        rows = page.todos.map { todo in
            let same = known[todo.id]
            return Row(id: same?.id ?? next(), todo: todo, justDone: todo.done && same?.justDone == true)
        }
        lists = page.lists
        archived = page.archived ?? []
        plans = page.archived != nil
        turns = page.turns == true
        stale.removeAll()
        reads += 1
        remind()
    }

    /// Those with a time, as they were last made into reminders.
    @ObservationIgnored private var reminded: Set<String>?

    /// Has iOS remind of those with a time as they are now, when any isn't as it was; and the first time there's one still to
    /// come, asks the person whether it may.
    private func remind() {
        let timed = (rows ?? []).map(\.todo).filter { !$0.done && $0.day != nil && $0.time != nil }
        let now = Set(timed.map { "\($0.id) \($0.day!) \($0.time!)" })
        guard now != reminded else { return }
        let first = reminded == nil
        reminded = now
        if timed.contains(where: { $0.day! >= days.today }) {
            Task { await PhoneReminders.shared.askFirstTime() }
        } else if !first {
            PhoneReminders.shared.refresh()
        }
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

    /// What's still to do, and what's been ticked just now. The rest of what's done is shown only when it's asked for. What's
    /// in a list that's just been archived is here until they're read again, for anything still to be sent of it.
    private var shown: [Row] {
        let away = Set(archived.map(\.path))
        return (rows ?? []).filter { (!$0.todo.done || $0.justDone) && !away.contains($0.todo.path) }
    }

    /// Those with a day, by day, with what's overdue under today.
    var byDay: [Day] {
        let dated = Dictionary(grouping: shown.filter { $0.todo.day != nil }) { under($0.todo.day!) }
        return dated.keys.sorted().map { Day(day: $0, rows: dated[$0]!) }
    }

    /// The day one is shown under: its own, or today once that's gone by.
    private func under(_ day: CalendarDay) -> CalendarDay { max(day, days.today) }

    /// Everything in a list, as its page has them, whatever day they're for.
    func rows(in list: String) -> [Row] {
        shown.filter { $0.todo.path == list && $0.todo.list != nil }.enumerated()
            .sorted { ($0.element.line, $0.offset) < ($1.element.line, $1.offset) }.map(\.element)
    }

    func list(at path: String) -> TodoList? { lists.first { $0.path == path } }
    /// Whether what's there is in no list, as far as anybody sees.
    func isNoList(_ path: String) -> Bool { list(at: path)?.noList == true }
    /// Those that can be put in order.
    var named: [TodoList] { lists.filter { $0.noList != true } }
    /// Those a to-do can be put in by name, which somebody else's that's only to look at can't.
    var choices: [TodoList] { named.filter(\.canChange) }
    /// Whether a to-do is in a list that's only to look at.
    func isFixed(_ todo: Todo) -> Bool { list(at: todo.path)?.canChange == false }

    /// A list that's newly shared has been looked at.
    func see(_ path: String) {
        guard seeing.insert(path).inserted else { return }
        if let at = lists.firstIndex(where: { $0.path == path }) { lists[at].isNew = false }
        Task {
            do { try await client.sawShared(path) } catch { seeing.remove(path) }
            await looked()
        }
    }

    /// Has a list that's somebody else's off the person's.
    func leave(_ list: TodoList) async throws {
        try await asking { try await self.client.leaveShared(list.path) }
        notice = String(localized: "\(list.name) removed.")
        await looked()
    }

    /// Lets go of what's been ticked just now, as when its screen is left: it's completed, like the rest of it.
    func tidy() {
        for at in (rows ?? []).indices where rows![at].justDone { rows![at].justDone = false }
    }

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
        guard let previous = now(row.id), !changing.contains(row.id) else { return }
        let done = !previous.done
        // Either way, so that one that can't be unticked after all is still there to see.
        if let at = rows?.firstIndex(where: { $0.id == row.id }) { rows![at].justDone = true }
        change(row, TodoChange(done: done)) { $0.done = done; $0.doneAt = done ? .now : nil } back: {
            $0.done = previous.done; $0.doneAt = previous.doneAt
        }
    }

    /// - Parameter shown: When it was for as somebody chose, which can be something else by now.
    func setWhen(_ row: Row, to chosen: TodoWhen, from shown: TodoWhen) {
        guard let previous = now(row.id)?.when, chosen != shown else { return }
        let when = previous.choosing(chosen, shown: shown)
        change(row, TodoChange(from: shown, to: chosen)) { $0.when = when } back: { $0.when = previous }
        if when.day != nil { slot(row.id) }
    }

    /// Puts one where the host puts one that nobody has put anywhere: ahead of the first for its day with a later time, and
    /// otherwise last.
    private func slot(_ row: Int) {
        guard let at = rows?.firstIndex(where: { $0.id == row }), let moved = rows?.remove(at: at) else { return }
        let later = rows!.firstIndex { one in
            guard let day = moved.todo.day, let time = moved.todo.time, let its = one.todo.day, let other = one.todo.time else { return false }
            return under(its) == under(day) && its >= days.today && other > time
        }
        rows!.insert(moved, at: later ?? rows!.count)
    }

    /// Puts one somewhere else among those it's shown with, for a day or of a list, at once.
    /// - Parameter group: All of them, itself among them, in the order they're now in.
    func place(_ row: Int, among group: [Row], on day: CalendarDay?, in list: String?) {
        guard let at = group.firstIndex(where: { $0.id == row }), let previous = now(row), changing.insert(row).inserted else { return }
        changes += 1
        let before = (rows ?? []).map(\.id)
        let (ahead, behind) = (Array(group[..<at].reversed()), Array(group[(at + 1)...]))
        if day != nil, let from = rows?.firstIndex(where: { $0.id == row }), let moved = rows?.remove(at: from) {
            let last = ahead.first.flatMap { one in rows!.firstIndex { $0.id == one.id } }
            let next = behind.first.flatMap { one in rows!.firstIndex { $0.id == one.id } }
            rows!.insert(moved, at: last.map { $0 + 1 } ?? next ?? rows!.count)
        } else {
            // Each has the line of the one that was where it is, until they're read again.
            for (one, line) in zip(group, group.map(\.line).sorted()) { set(one.id) { $0.line = line } }
        }
        Task {
            defer { changing.remove(row) }
            do {
                try await queue { [self] in
                    let id = try current(row).id
                    let after = beside(ahead)
                    let place = TodoPlace(day: day, list: list.map(whereNow), after: after, before: after == nil ? beside(behind) : nil, today: days.today)
                    took(try await client.placeTodo(id, place), for: row)
                    if list != nil { unsure(previous.path, previous.text, but: row) }
                }
            } catch {
                changes += 1
                let order = Dictionary(uniqueKeysWithValues: before.enumerated().map { ($1, $0) })
                rows?.sort { order[$0.id] ?? .max < order[$1.id] ?? .max }
                for one in group { set(one.id) { $0.line = one.todo.line } }
                say(error)
            }
        }
    }

    /// The first of these that the host can put another beside, by the id it has by now. One that's done isn't.
    private func beside(_ rows: [Row]) -> String? {
        rows.first { !stale.contains($0.id) && now($0.id)?.done == false }.flatMap { now($0.id)?.id }
    }

    /// Others in a list that say the same as one that has moved, or doesn't say it any more. They're told apart by their
    /// order, so any of them can have another's id now, and can't be asked for until they've been read again.
    private func unsure(_ path: String, _ text: String, but row: Int) {
        let path = whereNow(path)
        for other in rows ?? [] where other.id != row && other.todo.path == path && other.todo.text == text { stale.insert(other.id) }
    }

    private func change(_ row: Row, _ change: TodoChange, show: (inout Todo) -> Void, back: @escaping (inout Todo) -> Void) {
        guard changing.insert(row.id).inserted else { return }
        let previous = row.todo
        set(row.id, show)
        Task {
            defer { changing.remove(row.id) }
            do {
                try await queue { [self] in
                    let id = try current(row.id).id
                    took(try await client.changeTodo(id, dated(change)), for: row.id)
                    // The next of it is after it on its page.
                    if change.done == true, previous.repeats != nil { unsure(previous.path, previous.text, but: row.id) }
                }
            } catch {
                set(row.id, back)
                say(error)
            }
        }
    }

    /// With the day it is here, for one that repeats to come back after. An older host refuses what it doesn't know.
    private func dated(_ change: TodoChange) -> TodoChange {
        var change = change
        if plans { change.today = days.today }
        if !turns { change.turn = nil }
        return change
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

    func quickAdds(in list: String) -> [QuickAdd] {
        quickAdds.filter { $0.sending.list.map(whereNow) == whereNow(list) }
    }

    func quickAdd(_ words: String, to list: String) {
        let sending = Sending.of(words, when: TodoWhen(), list: list, after: nil)
        quickAdds.append(QuickAdd(sending: sending))
        sendQuickAdd(sending)
    }

    func retryQuickAdd(_ id: String) {
        guard let at = quickAdds.firstIndex(where: { $0.id == id && $0.failed }) else { return }
        quickAdds[at].failed = false
        sendQuickAdd(quickAdds[at].sending)
    }

    func discardQuickAdd(_ id: String) {
        quickAdds.removeAll { $0.id == id && $0.failed }
    }

    private func sendQuickAdd(_ sending: Sending) {
        Task {
            do {
                try await add(sending.text, when: sending.when, list: sending.list, id: sending.id)
                quickAdds.removeAll { $0.id == sending.id }
            } catch {
                if let at = quickAdds.firstIndex(where: { $0.id == sending.id }) { quickAdds[at].failed = true }
                if !(error is CancellationError) {
                    failure = String(localized: "“\(sending.text)” wasn’t added. \(error.localizedDescription)")
                }
            }
        }
    }

    /// Adds one, and waits for the host to have it.
    /// - Parameter id: Which one this is, the same each time the same thing is tried, so that it's added once.
    func add(_ text: String, when: TodoWhen, list: String?, id: String) async throws {
        try await asking {
            let todo = try await self.client.addTodo(text, when: when, list: list.map(self.whereNow), id: id)
            self.changes += 1
            guard self.rows?.contains(where: { $0.todo.id == todo.id }) != true else { return }
            let row = Row(id: self.next(), todo: todo)
            self.rows = (self.rows ?? []) + [row]
            self.slot(row.id)
        }
    }

    /// Changes one's words, when it's for and its list together, and waits for the host to have it.
    func save(_ row: Row, _ change: TodoChange) async throws {
        guard changing.insert(row.id).inserted else { throw Refusal(String(localized: "This to-do is still being changed. Try again in a moment.")) }
        defer { changing.remove(row.id) }
        try await asking {
            let was = try self.current(row.id)
            var change = self.dated(change)
            change.list = change.list.map(self.whereNow)
            let now = try await self.client.changeTodo(was.id, change)
            self.took(now, for: row.id)
            if change.day != nil || change.time != nil { self.slot(row.id) }
            guard change.list != nil || change.text != nil else { return }
            self.unsure(was.path, was.text, but: row.id)
            self.unsure(now.path, now.text, but: row.id)
        }
    }

    /// Puts back one that's been ticked off and may not be on the page.
    func untick(_ todo: Todo) async throws {
        try await asking { _ = try await self.client.changeTodo(todo.id, self.dated(TodoChange(done: false))) }
    }

    func done(in list: String?, before: String? = nil, limit: Int? = nil) async throws -> DoneTodos {
        do { return try await client.doneTodos(in: list.map(whereNow), before: before, limit: limit) } catch { throw ended(error) }
    }

    // MARK: Lists

    func makeList(_ name: String) async throws { try await asking { try await self.client.makeList(name) } }

    /// Says where it is now, which is how it's known. Its to-dos are known by other ids from then on, which they're given
    /// before anything that's waiting is done: a tick made meanwhile goes by the one its to-do has by then.
    func renameList(_ path: String, to name: String) async throws -> String {
        var placed = path
        try await asking {
            let path = self.whereNow(path)
            let since = self.days.today.start(in: .current)
            let before = try await self.client.todos(doneSince: since)
            placed = try await self.client.renameList(path, to: name).path
            let after = try? await self.client.todos(doneSince: since)
            let ids = after.map { before.ids(in: path, after: $0, to: placed) } ?? [:]
            self.changes += 1
            if placed != path { (self.renamed[path], self.renamed[placed]) = (placed, nil) }
            self.lists = self.lists.map { $0.path == path ? $0.renamed(name, at: placed) : $0 }
            for at in (self.rows ?? []).indices where self.rows![at].todo.path == path {
                // One whose new id isn't known can't be asked for until they've been read again.
                if let id = ids[self.rows![at].todo.id] { self.rows![at].todo.id = id } else { self.stale.insert(self.rows![at].id) }
                (self.rows![at].todo.path, self.rows![at].todo.list) = (placed, name)
            }
        }
        return placed
    }

    /// Where a list is by now, if it's been renamed here since that was where it was.
    private func whereNow(_ path: String) -> String {
        var path = path
        while !(lists + archived).contains(where: { $0.path == path }), let now = renamed[path] { path = now }
        return path
    }

    func deleteList(_ path: String) async throws {
        try await asking { try await self.client.deleteList(self.whereNow(path)) }
        notice = String(localized: "Moved to Trash.")
    }

    /// Puts a list away with everything in it, or has it back, at once.
    func archive(_ list: TodoList, _ away: Bool = true) {
        let before = (lists, archived)
        changes += 1
        lists.removeAll { $0.path == list.path }
        archived.removeAll { $0.path == list.path }
        if away { archived.append(list) } else { lists.append(list) }
        arrange { try await self.client.archiveList(self.whereNow(list.path), away) } then: {
            if away { self.notice = String(localized: "\(list.name) archived.") }
        } back: {
            (self.lists, self.archived) = before
        }
    }

    /// Moves a list among the others, as a list on the screen says it was. The one that's no list stays first.
    func moveLists(from: IndexSet, to: Int) {
        guard let moved = from.first else { return }
        let before = (lists, archived)
        let list = lists[moved]
        changes += 1
        lists.move(fromOffsets: from, toOffset: max(to, lists.count - named.count))
        guard let at = lists.firstIndex(of: list) else { return }
        let after = at > 0 && lists[at - 1].noList != true ? lists[at - 1].path : nil
        arrange { try await self.client.placeList(self.whereNow(list.path), after: after.map(self.whereNow)) } then: {} back: {
            (self.lists, self.archived) = before
        }
    }

    private func arrange(_ work: @escaping @MainActor () async throws -> Void, then done: @escaping () -> Void, back: @escaping () -> Void) {
        Task {
            do {
                try await queue(work)
                done()
            } catch {
                changes += 1
                back()
                say(error)
            }
        }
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

private extension TodosModel.Row {
    /// One the host hasn't said a line for is after those it has.
    var line: Int { todo.line ?? .max }
}
