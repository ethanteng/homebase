import Foundation
import Observation
import SwiftUI
import UncloudKit

/// The person's notes, as the Notes tab lists them (docs/notes.md, The iPhone app), and the editor they're opened in.
/// What was listed and opened is kept on this phone, to show when the host can't be reached.
@MainActor
@Observable
final class NotesModel {
    /// Notes, newest first; nil until any have been read.
    private(set) var notes: [Note]?
    private(set) var books: NotebookList?
    /// The notebook that's listed, or nil for every note.
    private(set) var notebook: String?
    /// Whether it's the favorites that are listed, whatever notebook they're in.
    private(set) var favorites = false
    /// Whether it's only what other people share that's listed.
    private(set) var onlyShared = false
    /// How much other people share that's yet to be looked at, in Notes, in To-Dos and in Files.
    private(set) var newlyShared = NewlyShared()
    /// Every note that's been listed, for saying whose one is that's open and isn't in what's listed now.
    @ObservationIgnored private var known: [String: Note] = [:]
    /// What's being said to have been looked at.
    @ObservationIgnored private var seeing: Set<String> = []
    /// What's searched for.
    var query = ""
    /// What `notes` is a list of. Something else asked for takes its place once it's been read.
    private var listed: Listing?
    private var next: String?
    private(set) var loadingMore = false
    /// Why nothing could be listed.
    private(set) var loadFailure: String?
    /// The host couldn't be reached the last time it was asked.
    private(set) var unreachable = false
    /// Why the last thing done didn't work.
    var failure: String?
    /// A line said for a moment over the tab.
    var notice: String?
    /// What day it is, for how days are said.
    private(set) var days = NoteDays()

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    struct Listing: Hashable {
        var notebook: String?
        var favorites = false
        var shared = false
        var query = ""

        var asked: NotesAsked { NotesAsked(notebook: notebook, favorites: favorites, shared: shared, saying: query.isEmpty ? nil : query) }
    }

    let todos: TodosModel
    @ObservationIgnored let client: UncloudClient
    @ObservationIgnored let cache: MailCache
    @ObservationIgnored let drafts: NoteDrafts
    @ObservationIgnored private let account: String
    @ObservationIgnored private let signedOut: (String) -> Void
    /// The editor, once there's been something to do with it.
    private var made: NoteEditor?

    /// As many as the host gives unless it's asked for more.
    private static let page = 200

    init(client: UncloudClient, account: String, cache: MailCache, drafts: NoteDrafts, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.account = account
        self.cache = cache
        self.drafts = drafts
        self.signedOut = signedOut
        todos = TodosModel(client: client, cache: cache, signedOut: signedOut)
        todos.looked = { [weak self] in await self?.readNew(afterChange: true) }
        // Something typed the last time the app was open never got there: it's gone on from at once.
        if !drafts.isEmpty { _ = editor }
    }

    var editor: NoteEditor {
        if let made { return made }
        let editor = NoteEditor(client: client, account: account, cache: cache, drafts: drafts, signedOut: signedOut)
        editor.happened = { [weak self] in self?.take($0) }
        made = editor
        return editor
    }

    /// Lets go of the editor, once whoever was signed in no longer is.
    func close() {
        made?.close()
        made = nil
    }

    /// Whether anything typed isn't saved, as far as anybody here knows.
    var unsaved: Bool { (made?.unsaved ?? 0) > 0 || !drafts.isEmpty }

    func flushDrafts(then finish: @escaping () -> Void) {
        if let made { made.flushDrafts(then: finish) } else { finish() }
    }

    /// Saves everything that isn't, if it can in this long.
    func settle(for most: Duration) async -> Bool {
        guard unsaved else { return true }
        return await editor.settle(for: most)
    }

    // MARK: The list

    var listing: Listing { Listing(notebook: notebook, favorites: favorites, shared: onlyShared, query: query.trimmingCharacters(in: .whitespacesAndNewlines)) }
    /// Whether what's listed is what's asked for.
    var isCurrent: Bool { listed == listing }
    var title: String {
        if favorites { return String(localized: "Favorites") }
        if onlyShared { return String(localized: "Shared with Me") }
        return ownNotebook?.name ?? theirNotebook?.name ?? String(localized: "All Notes")
    }

    /// The notebook that's listed, as one of the person's, or as one somebody else shares.
    var ownNotebook: Notebook? { notebook.flatMap { path in books?.notebooks.first { $0.path == path } } }
    var theirNotebook: SharedNotebook? { notebook.flatMap { path in books?.sharedNotebooks?.first { $0.path == path } } }
    /// Where a new note goes: not in a notebook that's only to look at.
    var notebookToWriteIn: String? {
        if let theirNotebook, theirNotebook.access != SharedLink.Access.edit.rawValue { return nil }
        return notebook
    }
    /// Whether the host lets people here share with each other. An older one doesn't.
    var sharesWithPeople: Bool { books?.sharedNotebooks != nil }

    /// Whether a notebook can have another name: not the folder that more from Evernote or Notion is added to, nor any on a
    /// host from before they could.
    func canRename(_ book: Notebook) -> Bool { sharesWithPeople && book.path.contains("/") }

    enum Only { case favorites, shared }

    func show(_ notebook: String?, only: Only? = nil) {
        self.notebook = notebook
        favorites = only == .favorites
        onlyShared = only == .shared
        query = ""
        if let book = theirNotebook, book.isNew { see(book.path) }
    }

    /// A note as it was last listed.
    func about(_ path: String) -> Note? { notes?.first { $0.path == path } ?? known[path] }

    // MARK: What's shared

    /// Reads how much is newly shared, for the marks on the tabs. That's in the number on the icon, which is asked for again
    /// if it says otherwise. After a change, ask even if the last count is missing or matches: another answer can be on its way.
    func readNew(afterChange: Bool = false) async {
        if afterChange { PhoneBadge.shared.refresh() }
        guard let now = try? await client.newlyShared() else { return }
        newlyShared = now
        if !afterChange, let counted = PhoneBadge.shared.counts, counted.notes.map({ $0 != now.notes + now.lists }) ?? false || counted.files != now.files {
            PhoneBadge.shared.refresh()
        }
    }

    /// Something shared has been looked at: it isn't new here at once, or to the host from now on. A note has been looked at as
    /// the notebook it's in too, and with that every note in it that isn't also shared by itself.
    func see(_ path: String) {
        guard seeing.insert(path).inserted else { return }
        let seen = Set([path, about(path)?.notebook].compactMap { $0 })
        notes = notes?.map { note in
            guard seen.contains(note.path) || (note.leaves != true && note.notebook.map(seen.contains) == true) else { return note }
            var note = note
            note.isNew = false
            return note
        }
        if let at = books?.sharedNotebooks?.firstIndex(where: { seen.contains($0.path) }) { books?.sharedNotebooks?[at].isNew = false }
        Task {
            // The same note can be new again when its notebook is shared later.
            do {
                try await client.sawShared(path)
                seeing.remove(path)
                await readNew(afterChange: true)
                // Only the host knows which other notes in the notebook are still new by themselves.
                await load()
            } catch {
                seeing.remove(path)
                await readNew(afterChange: true)
            }
        }
    }

    /// Has a notebook that's somebody else's off the list, with everything in it.
    func leave(_ book: SharedNotebook) async {
        do {
            try await client.leaveShared(book.path)
            notice = String(localized: "\(book.name) removed.")
            show(nil)
            await readNew(afterChange: true)
            await load()
        } catch { say(error) }
    }

    /// Reads the list. While the host is still reading notes itself, it's read again in a moment.
    func load() async {
        days = NoteDays()
        let asked = listing
        if listed != asked, asked.query.isEmpty, let kept = await cache.kept(NotesPage.self, named: Self.name(asked))?.value, listing == asked, listed != asked {
            take(kept, as: asked)
        }
        if books == nil { books = await cache.kept(NotebookList.self, named: "notebooks")?.value }
        do {
            let count = listed == asked ? max(notes?.count ?? 0, Self.page) : Self.page
            async let reading = client.notes(asked.asked, keeping: count)
            async let shelves = client.notebooks()
            let (page, shelf) = try await (reading, shelves)
            try Task.checkCancellation()
            unreachable = false
            loadFailure = nil
            books = shelf
            await cache.keep(shelf, as: "notebooks")
            guard listing == asked else { return }
            take(page, as: asked)
            if asked.query.isEmpty { await cache.keep(page, as: Self.name(asked)) }
            // Something new in the list is on the tab as well, without waiting for its next look.
            if Set(page.notes.filter { $0.isNew == true }.map { SharedAddress.share(of: $0.path) }).count > newlyShared.notes { await readNew() }
            // A notebook that's gone has nothing to list.
            if let notebook = asked.notebook, !shelf.notebooks.contains(where: { $0.path == notebook }),
               shelf.sharedNotebooks?.contains(where: { $0.path == notebook }) != true { show(nil) }
            if page.reading > 0 {
                try await Task.sleep(for: .seconds(2))
                await load()
            }
        } catch {
            failed(error)
        }
    }

    private func take(_ page: NotesPage, as asked: Listing) {
        notes = page.notes
        for note in page.notes { known[note.path] = note }
        next = page.next
        listed = asked
    }

    /// Reads on from the last note listed.
    func more() async {
        guard let next, !loadingMore, isCurrent else { return }
        let asked = listing
        loadingMore = true
        defer { loadingMore = false }
        do {
            let page = try await client.notes(asked.asked, before: next)
            guard listing == asked, self.next == next else { return }
            let here = Set((notes ?? []).map(\.path))
            notes = (notes ?? []) + page.notes.filter { !here.contains($0.path) }
            for note in page.notes { known[note.path] = note }
            self.next = page.next
        } catch {
            failed(error)
        }
    }

    private func failed(_ error: any Error) {
        switch error {
        case is CancellationError: break
        case UncloudError.signedOut(let message): signedOut(message)
        case UncloudError.unreachable:
            unreachable = true
            if !isCurrent || notes == nil { loadFailure = error.localizedDescription }
        default: loadFailure = error.localizedDescription
        }
    }

    private static func name(_ listing: Listing) -> String {
        listing.favorites ? "favorites" : listing.shared ? "shared" : "lists/\(listing.notebook ?? "")"
    }

    /// Something in the editor: the list says so at once, rather than when it's next read.
    private func take(_ happened: NoteEditor.Happened) {
        switch happened {
        case .saved(let path, let title, let words):
            let there = notes?.firstIndex { $0.path == path }
            var note = there.map { notes![$0] } ?? Note(path: path, title: title, words: words, notebook: Self.notebook(of: path), changed: .now)
            (note.title, note.words, note.changed, note.kind) = (title, words, .now, "uncloud")
            // A new one in somebody else's notebook is theirs.
            if there == nil, let book = books?.sharedNotebooks?.first(where: { $0.path == note.notebook }) { (note.owner, note.access) = (book.owner, book.access) }
            known[path] = note
            if let there { notes?.remove(at: there) } else if favorites || onlyShared || !(listing.query.isEmpty && (notebook == nil || notebook == note.notebook)) { return }
            notes?.insert(note, at: 0)
        case .moved(let from, let to):
            if let at = notes?.firstIndex(where: { $0.path == from }) { notes?[at].path = to }
        case .closed:
            Task {
                await load()
                await todos.load()
            }
        }
    }

    /// A note's notebook, from where it is.
    private static func notebook(of path: String) -> String? {
        let folders = path.split(separator: "/").dropLast()
        return folders.count >= 2 ? folders.prefix(2).joined(separator: "/") : nil
    }

    // MARK: What's done to a note

    /// Does something to the open note once it's all saved and let go of, and says where it is then: nil when that
    /// couldn't be, and it's still open as it was.
    private func act(_ work: (String) async throws -> String) async -> String? {
        guard let path = await editor.end() else {
            failure = String(localized: "Your latest changes to this note aren’t saved yet. Try again in a moment.")
            return nil
        }
        do {
            return try await work(path)
        } catch {
            say(error)
            return path
        }
    }

    /// Moves the open note, and says where it is.
    func move(to notebook: String?) async -> String? {
        await act { path in
            let placed = try await client.moveNote(path, to: notebook).path
            notice = String(localized: "Moved to \(books?.notebooks.first { $0.path == notebook }?.name ?? String(localized: "no notebook")).")
            await load()
            return placed
        }
    }

    /// Makes a note a favorite, or no longer one, at once. One let go of among the favorites stays there until they're read
    /// again, for changing one's mind.
    func favorite(_ path: String, _ favorite: Bool) async {
        func mark(_ favorite: Bool) {
            if let at = notes?.firstIndex(where: { $0.path == path }) { notes?[at].favorite = favorite }
            made?.mark(path, favorite: favorite)
        }
        mark(favorite)
        do {
            try await client.favoriteNote(path, favorite)
        } catch {
            mark(!favorite)
            say(error)
        }
    }

    /// The open note, saved and named, so a link to it goes where it stays.
    func ready() async -> String? { await act { $0 } }

    /// Puts the open note in Trash, with what's just been typed in it if that can be saved. Says whether it did.
    func delete(_ path: String, key: String) async -> Bool {
        await letGo(of: path, key: key, saying: String(localized: "Moved to Trash."), client.deleteNote)
    }

    /// Has the open note, which is somebody else's, off the list.
    func leave(_ path: String, key: String) async -> Bool {
        let left = await letGo(of: path, key: key, saying: String(localized: "Removed."), client.leaveShared)
        if left { await readNew(afterChange: true) }
        return left
    }

    private func letGo(of path: String, key: String, saying said: String, _ work: (String) async throws -> Void) async -> Bool {
        let editor = self.editor
        let path = await editor.end(key: key) ?? path
        do {
            do { try await work(path) } catch UncloudError.refused(status: 404, _) {} // It's gone already.
            await editor.abandon(key: key)
            notes?.removeAll { $0.path == path }
            notice = said
            await load()
            return true
        } catch {
            say(error)
            return false
        }
    }

    func makeNotebook(_ name: String) async throws {
        do {
            let made = try await client.makeNotebook(name)
            books?.notebooks.append(made)
            show(made.path)
        } catch UncloudError.signedOut(let message) {
            signedOut(message)
            throw CancellationError()
        }
    }

    /// Gives one of the person's notebooks another name. What's been typed in its notes is saved first and they're let go of,
    /// since their files are about to be somewhere else.
    func rename(_ book: Notebook, to name: String) async {
        guard await made?.finish() ?? drafts.isEmpty else {
            failure = String(localized: "Your latest changes to a note aren’t saved yet. Try again in a moment.")
            return
        }
        do {
            let now = try await client.renameNotebook(book.path, to: name)
            if let at = books?.notebooks.firstIndex(where: { $0.path == book.path }) { books?.notebooks[at] = now }
            notes = notes?.map { note in
                guard note.path.hasPrefix(book.path + "/") else { return note }
                var note = note
                note.path = now.path + note.path.dropFirst(book.path.count)
                note.notebook = now.path
                return note
            }
            if notebook == book.path {
                notebook = now.path
                if listed?.notebook == book.path { listed?.notebook = now.path }
            }
            await load()
            // A to-do says which note it's in by where that is.
            await todos.load()
        } catch { say(error) }
    }

    func say(_ error: any Error) {
        switch error {
        case is CancellationError: break
        case UncloudError.signedOut(let message): signedOut(message)
        default: failure = error.localizedDescription
        }
    }
}
