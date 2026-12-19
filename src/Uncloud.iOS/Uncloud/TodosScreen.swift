import SwiftUI
import UncloudKit

/// Everything to do (docs/notes.md, The iPhone app): what's for today, with what's overdue, then each day after it, then
/// what's been completed if that's asked for, then the lists. Each is in the order somebody has put it in.
struct TodosList: View {
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @AppStorage(Completed.key) private var completed = false
    @State private var done = Completed(list: nil)
    @State private var adding = false
    @State private var naming = false
    @State private var name = ""

    var body: some View {
        List {
            if todos.rows != nil {
                let days = todos.byDay
                Section {
                    if let today = days.first, today.day == todos.days.today {
                        rows(today)
                    } else {
                        Text("Nothing for today").foregroundStyle(.secondary)
                    }
                } header: {
                    ListTitle { Text("Today") }
                        .textCase(nil)
                        .listRowInsets(EdgeInsets(top: 0, leading: 0, bottom: 12, trailing: 0))
                }
                ForEach(days.filter { $0.day > todos.days.today }) { day in
                    Section(todos.days.heading(day.day)) { rows(day) }
                }
                if completed { CompletedSections(done: done, open: open) }
                Section("Lists") {
                    ForEach(todos.lists) { list in
                        NavigationLink(value: NotesRoute.list(list.path)) { ListRow(list: list) }
                            .swipeActions(edge: .trailing) { if todos.plans, list.noList != true { archive(list) } }
                            .moveDisabled(!todos.plans || list.noList == true)
                    }
                    .onMove(perform: todos.moveLists)
                }
                Section {
                    if !todos.archived.isEmpty {
                        NavigationLink(value: NotesRoute.archived) {
                            LabeledContent("Archived") { Text(todos.archived.count.formatted()).monospacedDigit() }
                        }
                    }
                    Button("New List", systemImage: "plus") {
                        name = ""
                        naming = true
                    }
                }
            }
        }
        .listStyle(.insetGrouped)
        .refreshable { await todos.load() }
        .task(id: Completed.Reading(shown: completed, reads: todos.reads)) { if completed { await done.read(todos) } }
        .onDisappear(perform: todos.tidy)
        .overlay { placeholder }
        .toolbar {
            // One on each side, so that what's between them stays in the middle, where it is beside the notes.
            ToolbarItem(placement: .topBarLeading) { Menu("More", systemImage: "ellipsis") { ShowCompleted() } }
            ToolbarItem(placement: .topBarTrailing) {
                Button("New To-Do", systemImage: "plus") { adding = true }
            }
        }
        .sheet(isPresented: $adding) { TodoSheet(row: nil) }
        .alert("New List", isPresented: $naming) {
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) {}
            Button("Create") { todos.named(name) { try await todos.makeList($0) } }
        }
    }

    private func rows(_ day: TodosModel.Day) -> some View {
        ForEach(day.rows) { TodoRowView(row: $0, open: open).moveDisabled(!todos.plans || $0.todo.done || todos.isFixed($0.todo)) }
            .onMove { todos.move(day.rows, $0, $1, on: day.day) }
    }

    private func archive(_ list: TodoList) -> some View {
        Button("Archive", systemImage: "archivebox") { todos.archive(list) }.tint(.gray)
    }

    @ViewBuilder
    private var placeholder: some View {
        if todos.rows == nil {
            if let failure = todos.loadFailure {
                ContentUnavailableView {
                    Label("Can’t Show Your To-Dos", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await todos.load() } }
                }
            } else {
                ProgressView()
            }
        }
    }
}

/// A list among the rest: its name, whose it is or whether it's shared, and how many are still to do.
private struct ListRow: View {
    let list: TodoList

    var body: some View {
        HStack(spacing: 8) {
            if list.isNew == true { NewMark() }
            Text(list.title)
            if let owner = list.owner { Face(person: owner, size: 22).accessibilityHidden(false).accessibilityLabel("Shared by \(owner.name)") }
            if list.withPeople == true { Image(systemName: "person.2").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Shared with people here") }
            if list.shared { Image(systemName: "link").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Shared") }
            Spacer()
            Text(list.open.formatted()).foregroundStyle(.secondary).monospacedDigit()
        }
    }
}

extension TodoList {
    /// Its name as somebody sees it, which the one that's no list hasn't got.
    var title: String { noList == true ? String(localized: "No List") : name }
    /// The same where there's only text to tell one person's from another's of the same name.
    var choice: String { owner.map { "\(name) (\($0.name))" } ?? title }
}

extension TodosModel {
    /// Puts one that's been held and dragged where it was let go of, among those for a day or of a list.
    func move(_ group: [Row], _ from: IndexSet, _ to: Int, on day: CalendarDay? = nil, in list: String? = nil) {
        guard let row = from.first.map({ group[$0].id }) else { return }
        var now = group
        now.move(fromOffsets: from, toOffset: to)
        if now != group { place(row, among: now, on: day, in: list) }
    }

    /// Does something with a name that's been typed, if it is one, and says why if it can't be.
    func named(_ name: String, _ work: @escaping (String) async throws -> Void) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        Task { do { try await work(name) } catch is CancellationError {} catch { failure = error.localizedDescription } }
    }
}

/// One to do: its box, its words, where it's from, whether it comes back, and its time; and its day when that's gone by, or
/// wherever it isn't said above it.
struct TodoRowView: View {
    let row: TodosModel.Row
    /// Whether it's among others in its own list.
    var inList = false
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @State private var editing = false
    @State private var pickingDay = false

    private var todo: Todo { row.todo }
    /// Whether it's only to look at.
    private var fixed: Bool { todos.isFixed(todo) }

    var body: some View {
        HStack(spacing: 13) {
            TickBox(done: todo.done, title: todo.text) { todos.tick(row) }
                .disabled(todos.isChanging(row) || fixed)
            Button {
                if fixed { return }
                if todo.note != nil { open(.note(.note(todo.path))) } else { editing = true }
            } label: {
                HStack {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(todo.text)
                            .strikethrough(todo.done)
                            .foregroundStyle(todo.done ? .secondary : .primary)
                            .multilineTextAlignment(.leading)
                        if let note = todo.note {
                            HStack(spacing: 5) {
                                Image(systemName: "note.text")
                                Text(note).lineLimit(1)
                            }
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                        } else if !inList, let list = todo.list, !todos.isNoList(todo.path) {
                            Text(todos.list(at: todo.path)?.owner.map { "\(list) · \($0.name)" } ?? list).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                    Spacer(minLength: 8)
                    if todo.repeats != nil {
                        Image(systemName: "repeat").font(.subheadline).foregroundStyle(.secondary)
                            .accessibilityLabel(Repeat(todo.repeats)?.words() ?? "Repeats")
                    }
                    if let day = todo.day {
                        let past = todos.days.isPast(todo.when) && !todo.done
                        if inList || (todos.days.isOverdue(day) && !todo.done) {
                            WhenChip(symbol: "calendar", words: todos.days.name(day, at: todo.time), past: past)
                        } else if let time = todo.time {
                            WhenChip(symbol: "clock", words: todos.days.time(time), past: past)
                        }
                    }
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityElement(children: .combine)
        }
        .swipeActions(edge: .trailing) {
            if !fixed {
                // A line of a note is deleted in the note.
                if todo.list != nil { deleteButton }
                Button("Day", systemImage: "calendar") { pickingDay = true }.tint(.orange).disabled(todos.isChanging(row))
            }
        }
        // Holding one moves it, so what else there is to do is swiped to, or in the sheet it opens.
        .swipeActions(edge: .leading) {
            if let next = todo.next, !todo.done, !fixed {
                Button("Skip to \(todos.days.name(next))", systemImage: "forward.end") {
                    todos.setWhen(row, to: TodoWhen(day: next, time: todo.time, repeats: todo.repeats), from: todo.when)
                }
                .tint(.indigo)
                .disabled(todos.isChanging(row))
            }
        }
        .sheet(isPresented: $editing) { TodoSheet(row: row) }
        .sheet(isPresented: $pickingDay) { WhenSheet(when: todo.when, plans: todos.plans, turns: todos.turns) { todos.setWhen(row, to: $0, from: $1) } }
    }

    private var deleteButton: some View {
        Button("Delete", systemImage: "trash", role: .destructive) { todos.delete(row) }
            .disabled(todos.isChanging(row))
    }
}

struct TickBox: View {
    let done: Bool
    let title: String
    let tick: () -> Void

    var body: some View {
        Button(action: tick) {
            Image(systemName: done ? "checkmark.circle.fill" : "circle")
                .font(.system(size: 24, weight: .light))
                .foregroundStyle(done ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary))
                .frame(minWidth: 28, minHeight: 44)
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .sensoryFeedback(.selection, trigger: done)
        .accessibilityLabel(title)
        .accessibilityAddTraits(.isToggle)
        .accessibilityValue(done ? "Done" : "To do")
    }
}

/// When a to-do is for, beside it, in red once that's gone by.
struct WhenChip: View {
    let symbol: String
    let words: String
    let past: Bool

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: symbol).font(.caption)
            Text(words).font(.subheadline)
        }
        .foregroundStyle(past ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
        .padding(.horizontal, 10)
        .padding(.vertical, 4)
        .background(past ? AnyShapeStyle(.red.opacity(0.12)) : AnyShapeStyle(Color(.secondarySystemFill)), in: .capsule)
        .fixedSize()
    }
}

// MARK: - A list

struct TodoListScreen: View {
    /// Where it is, which changes with its name.
    @State private var path: String
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @Environment(\.dismiss) private var dismiss
    @State private var typed = ""
    @State private var name = ""
    @State private var renaming = false
    @State private var confirmingDelete = false
    @State private var sharing = false
    @AppStorage(Completed.key) private var completed = false
    @State private var done: Completed
    @FocusState private var typing: Bool

    init(path: String, open: @escaping (NotesRoute) -> Void) {
        _path = State(initialValue: path)
        _done = State(initialValue: Completed(list: path))
        self.open = open
    }

    var body: some View {
        let list = todos.list(at: path)
        let rows = todos.rows(in: path)
        List {
            ForEach(rows) { TodoRowView(row: $0, inList: true, open: open).moveDisabled(!todos.plans || $0.todo.done || list?.canChange == false) }
                .onMove { todos.move(rows, $0, $1, in: path) }
            ForEach(todos.quickAdds(in: path)) { draft in
                HStack(spacing: 13) {
                    // Where its box will be.
                    Color.clear.frame(width: 28, height: 44)
                    Text(draft.sending.text)
                    Spacer()
                    if draft.failed {
                        Button("Retry") { todos.retryQuickAdd(draft.id) }
                            .buttonStyle(.borderless)
                    } else {
                        ProgressView()
                    }
                }
                .swipeActions {
                    if draft.failed {
                        Button("Discard", systemImage: "trash", role: .destructive) { todos.discardQuickAdd(draft.id) }
                    }
                }
            }
            if list?.canChange != false {
                HStack(spacing: 13) {
                    Image(systemName: "plus").foregroundStyle(.secondary).frame(width: 28, height: 44)
                    TextField("Add", text: $typed)
                        .focused($typing)
                        .submitLabel(.next)
                        // The keyboard stays for the next one, whenever this one gets there.
                        .onSubmit {
                            add()
                            typing = true
                        }
                        // Left there, it would look like one that's in the list and isn't.
                        .onChange(of: typing) { if !typing { add() } }
                }
            }
            if completed { CompletedSections(done: done, open: open) }
        }
        .listStyle(.plain)
        .refreshable { await todos.load() }
        .task(id: Completed.Reading(shown: completed, reads: todos.reads, list: path)) {
            done.list = path
            if completed { await done.read(todos) }
        }
        .onDisappear {
            todos.tidy()
            add()
        }
        .navigationTitle(list?.title ?? "")
        .navigationBarTitleDisplayMode(.large)
        .onChange(of: list?.isNew == true, initial: true) { _, new in if new { todos.see(path) } }
        .toolbar {
            if let owner = list?.owner {
                ToolbarItem(placement: .topBarTrailing) { Face(person: owner, size: 28).accessibilityHidden(false).accessibilityLabel("Shared by \(owner.name)") }
            }
            ToolbarItem(placement: .topBarTrailing) {
                Menu("More", systemImage: "ellipsis") {
                    ShowCompleted()
                    if let list, list.owner != nil {
                        Section {
                            Button("Archive", systemImage: "archivebox") {
                                todos.archive(list)
                                dismiss()
                            }
                            Button("Remove from My To-Dos", systemImage: "minus.circle", role: .destructive) {
                                todos.named("remove") { _ in
                                    try await todos.leave(list)
                                    dismiss()
                                }
                            }
                        }
                    } else if let list, list.noList != true {
                        Section {
                            Button("Share…", systemImage: "square.and.arrow.up") { sharing = true }
                            Button("Rename…", systemImage: "pencil") {
                                name = list.name
                                renaming = true
                            }
                            if todos.plans {
                                Button("Archive", systemImage: "archivebox") {
                                    todos.archive(list)
                                    dismiss()
                                }
                            }
                            Button("Delete", systemImage: "trash", role: .destructive) { confirmingDelete = true }
                        }
                    }
                }
                .confirmationDialog("Delete “\(list?.name ?? "")”?", isPresented: $confirmingDelete, titleVisibility: .visible) {
                    Button("Delete", role: .destructive) {
                        todos.named("delete") { _ in
                            try await todos.deleteList(path)
                            dismiss()
                        }
                    }
                } message: {
                    Text("It moves to Trash with everything in it.")
                }
            }
        }
        .sheet(isPresented: $sharing) { ShareSheet(what: Shareable(path: path, title: list?.name ?? "", kind: .list)) }
        .alert("Rename List", isPresented: $renaming) {
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) {}
            Button("Rename") {
                todos.named(name) { path = try await todos.renameList(path, to: $0) }
            }
        }
    }

    /// Sends the draft through the model so it can be retried after leaving this screen.
    private func add() {
        let words = typed.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty else { return }
        typed = ""
        todos.quickAdd(words, to: path)
    }
}

/// A to-do being added, as which one: the same each time the same thing is tried, and another once it's changed.
struct Sending: Equatable {
    let text: String
    let when: TodoWhen
    let list: String?
    let id: String

    static func of(_ text: String, when: TodoWhen, list: String?, after last: Sending?) -> Sending {
        if let last, (last.text, last.when, last.list) == (text, when, list) { return last }
        return Sending(text: text, when: when, list: list, id: UUID().uuidString)
    }
}

// MARK: - A new one, or one changed

/// A to-do's words, when it's for and its list.
struct TodoSheet: View {
    /// The one changed, or nil for a new one.
    let row: TodosModel.Row?
    @Environment(TodosModel.self) private var todos
    @Environment(\.dismiss) private var dismiss
    @State private var text = ""
    /// The list's page, or empty for none, and the one it was in.
    @State private var list = ""
    @State private var home = ""
    @State private var when: TodoWhen
    /// The one changed as it was when this was opened. It can have been changed somewhere else since, which stays.
    @State private var was: Todo?
    @State private var sent: Sending?
    @State private var busy = false
    @State private var failure: String?
    @FocusState private var typing: Bool

    private var words: String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    init(row: TodosModel.Row?) {
        self.row = row
        _when = State(initialValue: row?.todo.when ?? TodoWhen(day: .today()))
        _was = State(initialValue: row?.todo)
    }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("What’s to be done", text: $text, axis: .vertical)
                        .focused($typing)
                        .submitLabel(.done)
                        // One line of a list, whatever is typed or pasted.
                        .onChange(of: text) { _, now in
                            guard now.contains(where: \.isNewline) else { return }
                            let ended = now.hasSuffix("\n")
                            text = now.split(whereSeparator: \.isNewline).joined(separator: " ")
                            if ended { Task { await save() } }
                        }
                } footer: {
                    if let failure { Text(failure).foregroundStyle(.red) }
                }
                WhenChoice(when: $when, plans: todos.plans, alone: row != nil && todos.turns)
                Section {
                    Picker(selection: $list) {
                        if todos.plans { Text("None").tag("") } else if todos.lists.isEmpty { Text("To-dos").tag("") }
                        ForEach(todos.choices) { Text($0.choice).tag($0.path) }
                    } label: {
                        Label("List", systemImage: "checklist").foregroundStyle(.primary)
                    }
                }
                if let row {
                    Section {
                        Button("Delete", role: .destructive) {
                            todos.delete(row)
                            dismiss()
                        }
                        .frame(maxWidth: .infinity)
                        .disabled(todos.isChanging(row))
                    }
                }
            }
            .listSectionSpacing(12)
            .contentMargins(.top, 8, for: .scrollContent)
            // What's under the keyboard is what's chosen next.
            .scrollDismissesKeyboard(.immediately)
            .onChange(of: when) { typing = false }
            .disabled(busy)
            .navigationTitle(row == nil ? "New To-Do" : "To-Do")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Close", systemImage: "xmark") { dismiss() }.disabled(busy)
                }
                ToolbarItem(placement: .confirmationAction) {
                    if busy { ProgressView() } else { Button("Done", systemImage: "checkmark") { Task { await save() } }.disabled(words.isEmpty) }
                }
            }
        }
        // Swiped away by accident, what's typed would be gone.
        .interactiveDismissDisabled(busy || words != (was?.text ?? ""))
        .onAppear {
            text = was?.text ?? ""
            home = startsIn
            list = home
            typing = row == nil
        }
    }

    /// The list it's in, or a new one starts in.
    private var startsIn: String {
        guard let was else { return todos.plans ? "" : todos.lists.first?.path ?? "" }
        return todos.isNoList(was.path) ? "" : was.path
    }

    private func save() async {
        guard !words.isEmpty, !busy else { return }
        busy = true
        typing = false
        defer { busy = false }
        do {
            if let row, let was {
                var change = TodoChange(from: was.when, to: when)
                if words != was.text { change.text = words }
                if list != home { change.list = list }
                if change != TodoChange() { try await todos.save(row, change) }
            } else {
                let sending = Sending.of(words, when: when, list: list.isEmpty ? nil : list, after: sent)
                sent = sending
                try await todos.add(sending.text, when: sending.when, list: sending.list, id: sending.id)
            }
            dismiss()
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }
}

// MARK: - Lists that have been put away

/// The lists that have been archived, to put back or to let go of for good.
struct ArchivedScreen: View {
    @Environment(TodosModel.self) private var todos
    @State private var deleting: TodoList?

    var body: some View {
        List {
            ForEach(todos.archived) { list in
                HStack {
                    Text("\(list.choice) \(Text(list.open.formatted()).foregroundStyle(.secondary))")
                    Spacer()
                    Button("Put Back") { todos.archive(list, false) }
                        .fontWeight(.semibold)
                        .buttonStyle(.borderless)
                }
                .swipeActions(edge: .trailing) {
                    if list.owner != nil {
                        Button("Remove", systemImage: "minus.circle") { todos.named("remove") { _ in try await todos.leave(list) } }.tint(.red)
                    } else {
                        Button("Delete", systemImage: "trash") { deleting = list }.tint(.red)
                    }
                }
            }
        }
        .listStyle(.insetGrouped)
        .navigationTitle("Archived")
        .navigationBarTitleDisplayMode(.large)
        .refreshable { await todos.load() }
        .overlay { if todos.archived.isEmpty { ContentUnavailableView("No Archived Lists", systemImage: "archivebox") } }
        .confirmationDialog("Delete “\(deleting?.name ?? "")”?", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
                            titleVisibility: .visible, presenting: deleting) { list in
            Button("Delete", role: .destructive) { todos.named("delete") { _ in try await todos.deleteList(list.path) } }
        } message: { _ in
            Text("It moves to Trash with everything in it.")
        }
    }
}

// MARK: - What's been completed

/// What's been completed, the last first, read while it's shown: what was in a list, or everywhere what had a day.
@MainActor
@Observable
final class Completed {
    static let key = "todos.completed"
    /// What it's read again for.
    struct Reading: Equatable { let shown: Bool, reads: Int; var list: String? }

    var list: String?
    private(set) var todos: [Todo] = []
    private(set) var next: String?
    private(set) var failure: String?
    private(set) var loading = false
    private var request = 0

    init(list: String?) { self.list = list }

    /// As many as are here already, so that what somebody has scrolled to stays.
    func read(_ model: TodosModel) async { await read(model, from: nil) }
    func more(_ model: TodosModel) async {
        guard !loading, let next else { return }
        await read(model, from: next)
    }

    private func read(_ model: TodosModel, from: String?) async {
        request += 1
        let (asked, list) = (request, self.list)
        loading = true
        defer { if request == asked { loading = false } }
        do {
            let page = try await model.done(in: list, before: from, limit: from == nil && !todos.isEmpty ? min(todos.count, 500) : nil)
            try Task.checkCancellation()
            guard request == asked, self.list == list else { return }
            let here = from == nil ? [] : todos
            // A host from before lists had their own says all of it.
            todos = here + page.todos.filter { new in (list == nil || new.path == list) && !here.contains { $0.id == new.id } }
            next = page.next
            failure = nil
        } catch is CancellationError {
        } catch {
            if request == asked, self.list == list { failure = error.localizedDescription }
        }
    }

    func untick(_ todo: Todo, _ model: TodosModel) async {
        let before = todos
        todos.removeAll { $0.id == todo.id }
        do {
            try await model.untick(todo)
        } catch is CancellationError {
        } catch {
            todos = before
            model.failure = error.localizedDescription
        }
    }
}

/// Whether it's shown, in the menu of a screen that can.
private struct ShowCompleted: View {
    @AppStorage(Completed.key) private var completed = false
    @Environment(TodosModel.self) private var todos

    var body: some View {
        Toggle("Show Completed", isOn: Binding { completed } set: {
            todos.tidy()
            completed = $0
        })
    }
}

/// What's been completed, by the day it was, to put back.
private struct CompletedSections: View {
    let done: Completed
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos

    var body: some View {
        // What's been ticked just now is still where it was.
        let still = Set((todos.rows ?? []).filter(\.justDone).map(\.todo.id))
        let shown = done.todos.filter { !still.contains($0.id) }
        ForEach(byDay(shown), id: \.name) { day in
            Section("Completed \(day.name)") {
                ForEach(day.todos) { todo in
                    HStack(spacing: 13) {
                        TickBox(done: true, title: todo.text) { Task { await done.untick(todo, todos) } }
                            .disabled(todos.isFixed(todo))
                        VStack(alignment: .leading, spacing: 1) {
                            Text(todo.text).strikethrough()
                            if let place = todo.note ?? (done.list == nil && !todos.isNoList(todo.path) ? todo.list : nil) { Text(place).font(.subheadline) }
                        }
                        .foregroundStyle(.secondary)
                    }
                    .task { if todo.id == shown.last?.id { await done.more(todos) } }
                }
            }
        }
        // An older host's page may have no rows for this list, but still have another page.
        if done.next != nil {
            Button("Load More Completed") { Task { await done.more(todos) } }
                .disabled(done.loading)
        }
        // That the host can't be reached is said already.
        if let failure = done.failure, !todos.unreachable { Text(failure).font(.subheadline).foregroundStyle(.red) }
    }

    private func byDay(_ done: [Todo]) -> [(name: String, todos: [Todo])] {
        var days: [(name: String, todos: [Todo])] = []
        for todo in done {
            let name = todo.doneAt.map { todos.days.name(CalendarDay($0, in: .current)) } ?? String(localized: "Earlier")
            if days.last?.name == name { days[days.count - 1].todos.append(todo) } else { days.append((name, [todo])) }
        }
        return days
    }
}
