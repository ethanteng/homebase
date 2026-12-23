import SwiftUI
import UncloudKit

/// The Notes tab (docs/notes.md, The iPhone app): the person's notes or what they've to do, chosen at the top.
struct NotesScreen: View {
    enum Side: String, CaseIterable {
        case notes, todos
    }

    let notes: NotesModel
    @Environment(AppModel.self) private var model
    @State private var path: [NotesRoute] = []
    @AppStorage("notes.side") private var side = Side.notes
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                switch side {
                case .notes: NotesList(open: open)
                case .todos: TodosList(open: open)
                }
            }
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    Picker("Show", selection: $side) {
                        Text("Notes").tag(Side.notes)
                        Text("To-Dos").tag(Side.todos)
                    }
                    .pickerStyle(.segmented)
                    .frame(width: 204)
                }
            }
            .navigationDestination(for: NotesRoute.self) { route in
                switch route {
                case .note(let note): NoteScreen(route: note) { path.append(.note($0)) }
                case .list(let list): TodoListScreen(path: list, open: open)
                case .archived: ArchivedScreen()
                }
            }
        }
        .environment(notes)
        .environment(notes.todos)
        // A to-do's reminder tapped: To-Dos, from wherever Notes was. What's being typed in a note is kept as it's left.
        .onChange(of: PhoneReminders.shared.openedTodo, initial: true) { _, show in
            guard show else { return }
            PhoneReminders.shared.openedTodo = false
            side = .todos
            path = []
        }
        // Both are looked at again as the tab comes to the front, and now and then while it's there.
        .task(id: scenePhase == .active) {
            guard scenePhase == .active else { return }
            // Ready before a note is opened.
            _ = notes.editor
            while !Task.isCancelled {
                await notes.load()
                await notes.todos.load()
                try? await Task.sleep(for: .seconds(30))
            }
        }
        .safeAreaInset(edge: .bottom) { said }
        .modifier(CantDoThat(model: notes))
        .modifier(CantDoThat(model: notes.todos))
    }

    private func open(_ route: NotesRoute) { path.append(route) }

    @ViewBuilder
    private var said: some View {
        VStack(spacing: 8) {
            if let opening = model.opening { DownloadBanner(opening: opening) { model.cancelOpening() } }
            if notes.unreachable || notes.todos.unreachable, path.isEmpty {
                Label("Can’t reach Uncloud right now. This is what was here last.", systemImage: "icloud.slash")
                    .font(.subheadline)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .background(.regularMaterial, in: .rect(cornerRadius: 16))
                    .padding(.horizontal)
            }
            if let notice = notes.notice {
                Notice(words: notice) { notes.notice = nil }
            } else if let notice = notes.todos.notice {
                Notice(words: notice) { notes.todos.notice = nil }
            }
        }
        .padding(.bottom, 8)
    }
}

enum NotesRoute: Hashable {
    case note(NoteRoute)
    case list(String)
    case archived
}

/// What couldn't be done, over whatever's showing.
@MainActor
protocol Failing: AnyObject, Observable {
    var failure: String? { get set }
    var showingFailure: Bool { get set }
}
extension NotesModel: Failing {}
extension TodosModel: Failing {}

private struct CantDoThat<Model: Failing>: ViewModifier {
    @Bindable var model: Model

    func body(content: Content) -> some View {
        content.alert("Can’t Do That", isPresented: $model.showingFailure, presenting: model.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

/// The name of what's listed, as large as a title, at the top of the list itself.
struct ListTitle<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        content
            .font(.largeTitle.weight(.bold))
            .foregroundStyle(.primary)
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityAddTraits(.isHeader)
    }
}

// MARK: - Notes

private struct NotesList: View {
    let open: (NotesRoute) -> Void
    @Environment(NotesModel.self) private var notes
    @Environment(AppModel.self) private var model
    @State private var naming = false
    @State private var name = ""
    @State private var renaming: Notebook?
    @State private var sharing: Shareable?
    @FocusState private var searching: Bool

    var body: some View {
        @Bindable var notes = notes
        List {
            VStack(spacing: 12) {
                ListTitle { title }
                SearchField(text: $notes.query)
                    .focused($searching)
            }
            .listRowSeparator(.hidden)
            .listRowInsets(EdgeInsets(top: 4, leading: 16, bottom: 4, trailing: 16))
            ForEach(shown) { note in
                Button { open(.note(.note(note.path))) } label: { NoteRow(note: note, days: notes.days) }
                    .tint(.primary)
                    .swipeActions(edge: .leading) { if note.canBeFavorite { favorite(note).tint(.favorite) } }
                    .contextMenu { if note.canBeFavorite { favorite(note) } }
                    .task { if note.id == shown.last?.id { await notes.more() } }
            }
            if notes.loadingMore { ProgressView().frame(maxWidth: .infinity).listRowSeparator(.hidden) }
        }
        .listStyle(.plain)
        .scrollDismissesKeyboard(.immediately)
        .refreshable { await notes.load() }
        .task(id: notes.listing) {
            // A key pressed meanwhile starts this over, which calls off the search before.
            if !notes.listing.query.isEmpty { try? await Task.sleep(for: .milliseconds(300)) }
            if !Task.isCancelled { await notes.load() }
        }
        .overlay { placeholder }
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button("New Note", systemImage: "square.and.pencil") { open(.note(.new(notes.notebookToWriteIn))) }
            }
            // What can be done with the notebook that's listed, on the other side so that what's between them doesn't move.
            if let book = notes.ownNotebook {
                ToolbarItem(placement: .topBarLeading) {
                    Menu("More", systemImage: "ellipsis") {
                        Button("Share…", systemImage: "square.and.arrow.up") { sharing = Shareable(path: book.path, title: book.name, kind: .notebook) }
                        if notes.canRename(book) {
                            Button("Rename…", systemImage: "pencil") {
                                name = book.name
                                renaming = book
                            }
                        }
                    }
                }
            } else if let book = notes.theirNotebook {
                ToolbarItem(placement: .topBarLeading) {
                    Menu("More", systemImage: "ellipsis") {
                        Button("Remove from Shared with Me", systemImage: "minus.circle", role: .destructive) { Task { await notes.leave(book) } }
                    }
                }
            }
        }
        .sheet(item: $sharing) { ShareSheet(what: $0) }
        .alert("Rename Notebook", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } }), presenting: renaming) { book in
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) {}
            Button("Rename") {
                let wanted = name.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !wanted.isEmpty, wanted != book.name else { return }
                Task { await notes.rename(book, to: wanted) }
            }
        }
        .alert("New Notebook", isPresented: $naming) {
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) {}
            Button("Create") {
                let wanted = name.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !wanted.isEmpty else { return }
                Task { do { try await notes.makeNotebook(wanted) } catch { notes.say(error) } }
            }
        }
    }

    private var shown: [Note] { notes.isCurrent ? notes.notes ?? [] : [] }

    private func favorite(_ note: Note) -> some View {
        let on = note.favorite == true
        return Button(on ? "Remove Favorite" : "Favorite", systemImage: on ? "star.slash" : "star") {
            Task { await notes.favorite(note.path, !on) }
        }
    }

    /// The list's name, which opens the notebooks to choose another from.
    private var title: some View {
        Menu {
            book(nil, "All Notes", "doc.on.doc")
            if notes.todos.plans {
                Toggle("Favorites", systemImage: "star", isOn: Binding(get: { notes.favorites }, set: { _ in notes.show(nil, only: .favorites) }))
            }
            if notes.books?.others == true || notes.books?.anyShared == true {
                Toggle(isOn: Binding(get: { notes.onlyShared }, set: { _ in notes.show(nil, only: .shared) })) {
                    Label("Shared with Me", systemImage: "person.2")
                    if notes.newlyShared.notes > 0 { Text("\(notes.newlyShared.notes) new") }
                }
            }
            let own = books("notes")
            if !own.isEmpty { Section { ForEach(own) { book($0.path, $0.name, "text.book.closed") } } }
            ForEach([("evernote", "Evernote"), ("notion", "Notion")], id: \.0) { from, name in
                let theirs = books(from)
                if !theirs.isEmpty { Section(name) { ForEach(theirs) { book($0.path, $0.name, "text.book.closed") } } }
            }
            if let theirs = notes.books?.sharedNotebooks, !theirs.isEmpty {
                Section("Shared Notebooks") {
                    ForEach(theirs) { one in
                        Toggle(isOn: Binding(get: { notes.notebook == one.path }, set: { _ in notes.show(one.path) })) {
                            Label(one.name, systemImage: "text.book.closed")
                            Text(one.isNew ? "\(one.owner.name), new" : one.owner.name)
                        }
                    }
                }
            }
            Section {
                Button("New Notebook", systemImage: "plus") {
                    name = ""
                    naming = true
                }
            }
        } label: {
            HStack(spacing: 8) {
                Text(notes.title).lineLimit(1)
                Image(systemName: "chevron.down").font(.title3.weight(.semibold))
            }
        }
        .accessibilityHint("Chooses a notebook")
    }

    private func books(_ from: String) -> [Notebook] { notes.books?.notebooks.filter { $0.from == from } ?? [] }

    private func book(_ path: String?, _ name: String, _ symbol: String) -> some View {
        Toggle(name, systemImage: symbol, isOn: Binding(get: { !notes.favorites && !notes.onlyShared && notes.notebook == path }, set: { _ in notes.show(path) }))
    }

    @ViewBuilder
    private var placeholder: some View {
        if !notes.isCurrent {
            if let failure = notes.loadFailure {
                ContentUnavailableView {
                    Label("Can’t Show Your Notes", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await notes.load() } }
                }
            } else {
                ProgressView()
            }
        } else if shown.isEmpty {
            if notes.listing.query.isEmpty {
                if notes.favorites {
                    ContentUnavailableView("No Favorites Yet", systemImage: "star")
                } else if notes.onlyShared {
                    ContentUnavailableView("Nothing Shared with You Yet", systemImage: "person.2")
                } else {
                    ContentUnavailableView("No Notes Yet", systemImage: "note.text")
                }
            } else {
                ContentUnavailableView.search(text: notes.listing.query)
            }
        }
    }
}

extension Note {
    /// A page from somewhere else has nowhere to say so, unless it's somebody else's, and an older host doesn't keep it.
    var canBeFavorite: Bool { favorite != nil && (kind != "other" || owner != nil) }
}

extension ShapeStyle where Self == Color {
    /// The colour of a star.
    static var favorite: Color { Color(red: 0.91, green: 0.66, blue: 0) }
    /// Something that's wrong, said in words small enough that orange itself would be hard to read on white.
    static var warning: Color { Color(uiColor: UIColor { $0.userInterfaceStyle == .dark ? .systemOrange : UIColor(red: 0.54, green: 0.29, blue: 0, alpha: 1) }) }
}

private struct NoteRow: View {
    let note: Note
    let days: NoteDays

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .firstTextBaseline) {
                if note.isNew == true { NewMark() }
                Text(note.title)
                    .font(.headline)
                    .lineLimit(1)
                if note.favorite == true { Image(systemName: "star.fill").font(.caption).foregroundStyle(.favorite).accessibilityLabel("Favorite") }
                if note.withPeople == true { Image(systemName: "person.2").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Shared with people here") }
                if note.shared { Image(systemName: "link").font(.caption).foregroundStyle(.secondary).accessibilityLabel("Shared") }
                Spacer()
                Text(days.changed(note.changed))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            if let owner = note.owner {
                HStack(spacing: 7) {
                    Face(person: owner, size: 20)
                    Text(owner.name).font(.subheadline)
                }
            }
            if !note.words.isEmpty {
                Text(note.words)
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
            }
        }
        .padding(.vertical, 2)
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
        // The line under it starts where it does, and not at the first of its words, which a mark can come before.
        .alignmentGuide(.listRowSeparatorLeading) { _ in 0 }
    }
}

private struct SearchField: View {
    @Binding var text: String

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
            TextField("Search notes", text: $text)
                .submitLabel(.search)
                .autocorrectionDisabled()
            if !text.isEmpty {
                Button("Clear", systemImage: "xmark.circle.fill") { text = "" }
                    .labelStyle(.iconOnly)
                    .foregroundStyle(.secondary)
                    .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 14)
        .frame(minHeight: 44)
        .background(Color(.secondarySystemFill), in: .capsule)
    }
}

/// Where to move a note: one of the person's notebooks, or none.
struct MoveNoteSheet: View {
    let books: [Notebook]
    let move: (String?) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                row("No Notebook", nil)
                ForEach(books) { row($0.name, $0.path) }
            }
            .navigationTitle("Move Note")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close", systemImage: "xmark") { dismiss() } } }
        }
        .presentationDetents([.medium, .large])
    }

    private func row(_ name: String, _ path: String?) -> some View {
        Button {
            dismiss()
            move(path)
        } label: {
            Label(name, systemImage: path == nil ? "note.text" : "text.book.closed")
        }
        .tint(.primary)
    }
}
