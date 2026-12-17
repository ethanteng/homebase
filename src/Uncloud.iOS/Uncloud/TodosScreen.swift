import SwiftUI
import UncloudKit

/// Everything to do (docs/notes.md, The iPhone app): what's for today, with what's overdue, then each day after it, then
/// the lists.
struct TodosList: View {
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @State private var adding = false
    @State private var naming = false
    @State private var name = ""

    var body: some View {
        List {
            if todos.rows != nil {
                let days = todos.byDay
                Section {
                    if let today = days.first, today.day == todos.days.today {
                        ForEach(today.rows) { TodoRowView(row: $0, open: open) }
                    } else {
                        Text("Nothing for today").foregroundStyle(.secondary)
                    }
                } header: {
                    ListTitle { Text("Today") }
                        .textCase(nil)
                        .listRowInsets(EdgeInsets(top: 0, leading: 0, bottom: 12, trailing: 0))
                }
                ForEach(days.filter { $0.day > todos.days.today }) { day in
                    Section(todos.days.heading(day.day)) { ForEach(day.rows) { TodoRowView(row: $0, open: open) } }
                }
                Section("Lists") {
                    ForEach(todos.lists) { list in
                        NavigationLink(value: NotesRoute.list(list.path)) {
                            HStack(spacing: 8) {
                                Text(list.name)
                                if list.shared { Image(systemName: "link").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Shared") }
                                Spacer()
                                Text(list.open.formatted()).foregroundStyle(.secondary).monospacedDigit()
                            }
                        }
                    }
                    Button("New List", systemImage: "plus") {
                        name = ""
                        naming = true
                    }
                }
                Section { NavigationLink("Done", value: NotesRoute.done) }
            }
        }
        .listStyle(.insetGrouped)
        .refreshable { await todos.load() }
        .overlay { placeholder }
        .toolbar {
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

extension TodosModel {
    /// Does something with a name that's been typed, if it is one, and says why if it can't be.
    func named(_ name: String, _ work: @escaping (String) async throws -> Void) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        Task { do { try await work(name) } catch is CancellationError {} catch { failure = error.localizedDescription } }
    }
}

/// One to do: its box, its words, where it's from, and its day when that's gone by, or wherever it isn't said above it.
struct TodoRowView: View {
    let row: TodosModel.Row
    /// Whether it's among others in its own list.
    var inList = false
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @State private var editing = false
    @State private var pickingDay = false

    private var todo: Todo { row.todo }

    var body: some View {
        HStack(spacing: 13) {
            TickBox(done: todo.done, title: todo.text) { todos.tick(row) }
                .disabled(todos.isChanging(row))
            Button {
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
                        } else if !inList, let list = todo.list {
                            Text(list).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                    Spacer(minLength: 8)
                    if let day = todo.day, inList || (todos.days.isOverdue(day) && !todo.done) {
                        DayChip(day: day, overdue: todos.days.isOverdue(day) && !todo.done)
                    }
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityElement(children: .combine)
        }
        .swipeActions(edge: .trailing) {
            // A line of a note is deleted in the note.
            if todo.list != nil { deleteButton }
            Button("Day", systemImage: "calendar") { pickingDay = true }.tint(.orange).disabled(todos.isChanging(row))
        }
        .contextMenu {
            Button("Day…", systemImage: "calendar") { pickingDay = true }.disabled(todos.isChanging(row))
            if todo.list != nil {
                Button("Edit…", systemImage: "pencil") { editing = true }
                deleteButton
            }
        }
        .sheet(isPresented: $editing) { TodoSheet(row: row) }
        .sheet(isPresented: $pickingDay) { DaySheet(day: todo.day) { todos.setDay(row, to: $0) } }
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

struct DayChip: View {
    let day: CalendarDay
    let overdue: Bool
    @Environment(TodosModel.self) private var todos

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: "calendar").font(.caption)
            Text(todos.days.name(day)).font(.subheadline)
        }
        .foregroundStyle(overdue ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
        .padding(.horizontal, 10)
        .padding(.vertical, 4)
        .background(overdue ? AnyShapeStyle(.red.opacity(0.12)) : AnyShapeStyle(Color(.secondarySystemFill)), in: .capsule)
        .fixedSize()
    }
}

// MARK: - A list

struct TodoListScreen: View {
    /// Where it is, which changes with its name.
    @State var path: String
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @Environment(\.dismiss) private var dismiss
    @State private var typed = ""
    @State private var sent: Sending?
    @State private var busy = false
    @State private var failure: String?
    @State private var name = ""
    @State private var renaming = false
    @State private var confirmingDelete = false
    @State private var sharing = false
    @FocusState private var typing: Bool

    var body: some View {
        let list = todos.list(at: path)
        List {
            ForEach(todos.rows(in: path)) { TodoRowView(row: $0, inList: true, open: open) }
            HStack(spacing: 13) {
                Image(systemName: "plus").foregroundStyle(.secondary).frame(width: 28, height: 44)
                TextField("Add", text: $typed)
                    .focused($typing)
                    .submitLabel(.next)
                    .onSubmit { Task { await add() } }
                if busy { ProgressView() }
            }
            if let failure { Text(failure).font(.subheadline).foregroundStyle(.red) }
        }
        .listStyle(.plain)
        .refreshable { await todos.load() }
        .navigationTitle(list?.name ?? "")
        .navigationBarTitleDisplayMode(.large)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Menu("More", systemImage: "ellipsis") {
                    Button("Share…", systemImage: "square.and.arrow.up") { sharing = true }
                    Button("Rename…", systemImage: "pencil") {
                        name = list?.name ?? ""
                        renaming = true
                    }
                    Button("Delete", systemImage: "trash", role: .destructive) { confirmingDelete = true }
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
        .sheet(isPresented: $sharing) { ShareSheet(path: path, title: list?.name ?? "") }
        .alert("Rename List", isPresented: $renaming) {
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) {}
            Button("Rename") {
                todos.named(name) { path = try await todos.renameList(path, to: $0) }
            }
        }
    }

    private func add() async {
        let words = typed.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty, !busy else { return }
        let sending = Sending.of(words, day: nil, list: path, after: sent)
        sent = sending
        busy = true
        do {
            try await todos.add(words, day: nil, list: path, id: sending.id)
            // What's been typed since stays.
            if typed.trimmingCharacters(in: .whitespacesAndNewlines) == words { typed = "" }
            sent = nil
            failure = nil
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
        busy = false
        typing = true
    }
}

/// A to-do being added, as which one: the same each time the same thing is tried, and another once it's changed.
struct Sending: Equatable {
    let text: String
    let day: CalendarDay?
    let list: String?
    let id: String

    static func of(_ text: String, day: CalendarDay?, list: String?, after last: Sending?) -> Sending {
        if let last, (last.text, last.day, last.list) == (text, day, list) { return last }
        return Sending(text: text, day: day, list: list, id: UUID().uuidString)
    }
}

// MARK: - A new one, or one changed

/// A to-do's words, its list and its day.
struct TodoSheet: View {
    /// The one changed, or nil for a new one.
    let row: TodosModel.Row?
    @Environment(TodosModel.self) private var todos
    @Environment(\.dismiss) private var dismiss
    @AppStorage("todos.list") private var lastList = ""
    @State private var text = ""
    @State private var list = ""
    @State private var day: CalendarDay?
    @State private var sent: Sending?
    @State private var busy = false
    @State private var failure: String?
    @FocusState private var typing: Bool

    private var words: String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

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
                Section {
                    Picker("List", selection: $list) {
                        if todos.lists.isEmpty { Text("To-dos").tag("") }
                        ForEach(todos.lists) { Text($0.name).tag($0.path) }
                    }
                }
                DayChoice(day: $day)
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
        .interactiveDismissDisabled(busy || words != (row?.todo.text ?? ""))
        .onAppear {
            text = row?.todo.text ?? ""
            day = row.map(\.todo.day) ?? todos.days.today
            list = row?.todo.path ?? (todos.list(at: lastList) != nil ? lastList : todos.lists.first?.path ?? "")
            typing = row == nil
        }
    }

    private func save() async {
        guard !words.isEmpty, !busy else { return }
        busy = true
        typing = false
        defer { busy = false }
        do {
            if let row {
                let change = TodoChange(day: day == row.todo.day ? nil : .some(day), text: words == row.todo.text ? nil : words, list: list == row.todo.path ? nil : list)
                if change != TodoChange() { try await todos.save(row, change) }
            } else {
                let sending = Sending.of(words, day: day, list: list.isEmpty ? nil : list, after: sent)
                sent = sending
                try await todos.add(sending.text, day: sending.day, list: sending.list, id: sending.id)
                lastList = list
            }
            dismiss()
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }
}

/// A day, chosen on its own: for a line of a note, or a to-do where it is.
struct DaySheet: View {
    let day: CalendarDay?
    let pick: (CalendarDay?) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                DayChoice(day: Binding(get: { day }, set: { chosen in
                    pick(chosen)
                    dismiss()
                }))
            }
            .listSectionSpacing(12)
            .contentMargins(.top, 8, for: .scrollContent)
            .navigationTitle("Day")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close", systemImage: "xmark") { dismiss() } } }
        }
        .presentationDetents([.height(520), .large])
    }
}

/// Today, tomorrow, the end of the week or no day, and a month to pick from. Days gone by can't be picked.
private struct DayChoice: View {
    @Binding var day: CalendarDay?
    private let days = NoteDays()

    var body: some View {
        Section {
            HStack(spacing: 8) {
                ForEach(days.quick, id: \.name) { quick in chip(quick.name, quick.day) }
                chip(String(localized: "No Day"), nil)
            }
            .listRowInsets(EdgeInsets())
            .listRowBackground(Color.clear)
        }
        Section {
            MultiDatePicker("Day", selection: picked, in: days.today.start(in: .current)...)
                .tint(.accentColor)
        }
    }

    private func chip(_ name: String, _ its: CalendarDay?) -> some View {
        let on = its == day
        return Button { day = its } label: {
            Text(name)
                .font(.subheadline.weight(on ? .semibold : .regular))
                .lineLimit(1)
                .minimumScaleFactor(0.8)
                .foregroundStyle(on ? Color.white : .primary)
                .frame(maxWidth: .infinity, minHeight: 44)
                .background(on ? AnyShapeStyle(.tint) : AnyShapeStyle(Color(.secondarySystemGroupedBackground)), in: .capsule)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
    }

    /// The month's own picker takes any number of days, none among them. Only the last picked counts.
    private var picked: Binding<Set<DateComponents>> {
        Binding {
            Set([day].compactMap(\.self).map { Calendar.current.dateComponents([.calendar, .era, .year, .month, .day], from: $0.start(in: .current)) })
        } set: { chosen in
            let all = chosen.compactMap { one in Calendar.current.date(from: one).map { CalendarDay($0, in: .current) } }
            if let new = all.first(where: { $0 != day }) ?? day { day = new }
        }
    }
}

// MARK: - Done

/// What's been done, the last first, to put back.
struct DoneScreen: View {
    let open: (NotesRoute) -> Void
    @Environment(TodosModel.self) private var todos
    @State private var done: [Todo]?
    @State private var next: String?
    @State private var failure: String?

    var body: some View {
        List {
            ForEach(byDay, id: \.name) { day in
                Section(day.name) {
                    ForEach(day.todos) { todo in
                        HStack(spacing: 13) {
                            TickBox(done: true, title: todo.text) { Task { await untick(todo) } }
                            VStack(alignment: .leading, spacing: 1) {
                                Text(todo.text).foregroundStyle(.secondary)
                                Text(todo.note ?? todo.list ?? "").font(.subheadline).foregroundStyle(.secondary)
                            }
                        }
                        .task { if todo.id == done?.last?.id, next != nil { await read(on: true) } }
                    }
                }
            }
            if let failure, done != nil { Text(failure).font(.subheadline).foregroundStyle(.red) }
        }
        .listStyle(.plain)
        .navigationTitle("Done")
        .navigationBarTitleDisplayMode(.large)
        .refreshable { await read() }
        .task { await read() }
        .overlay {
            if let done {
                if done.isEmpty { ContentUnavailableView("Nothing Done Yet", systemImage: "checkmark.circle") }
            } else if let failure {
                ContentUnavailableView("Can’t Show What’s Done", systemImage: "exclamationmark.triangle", description: Text(failure))
            } else {
                ProgressView()
            }
        }
    }

    private var byDay: [(name: String, todos: [Todo])] {
        var days: [(name: String, todos: [Todo])] = []
        for todo in done ?? [] {
            let name = todo.doneAt.map { todos.days.name(CalendarDay($0, in: .current)) } ?? String(localized: "Earlier")
            if days.last?.name == name { days[days.count - 1].todos.append(todo) } else { days.append((name, [todo])) }
        }
        return days
    }

    private func read(on: Bool = false) async {
        do {
            let page = try await todos.done(before: on ? next : nil)
            let here = on ? done ?? [] : []
            done = here + page.todos.filter { new in !here.contains { $0.id == new.id } }
            next = page.next
            failure = nil
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }

    private func untick(_ todo: Todo) async {
        let before = done
        done?.removeAll { $0.id == todo.id }
        do {
            try await todos.untick(todo)
        } catch is CancellationError {
        } catch {
            done = before
            failure = error.localizedDescription
        }
    }
}
