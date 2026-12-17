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
        var query = ""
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

    var listing: Listing { Listing(notebook: notebook, favorites: favorites, query: query.trimmingCharacters(in: .whitespacesAndNewlines)) }
    /// Whether what's listed is what's asked for.
    var isCurrent: Bool { listed == listing }
    var title: String { favorites ? String(localized: "Favorites") : books?.notebooks.first { $0.path == notebook }?.name ?? String(localized: "All Notes") }

    func show(_ notebook: String?, favorites: Bool = false) {
        self.notebook = notebook
        self.favorites = favorites
        query = ""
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
            async let reading = client.notes(in: asked.notebook, favorites: asked.favorites, saying: asked.query.isEmpty ? nil : asked.query, keeping: count)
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
            // A notebook that's gone has nothing to list.
            if let notebook = asked.notebook, !shelf.notebooks.contains(where: { $0.path == notebook }) { show(nil) }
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
            let page = try await client.notes(in: asked.notebook, favorites: asked.favorites, saying: asked.query.isEmpty ? nil : asked.query, before: next)
            guard listing == asked, self.next == next else { return }
            let here = Set((notes ?? []).map(\.path))
            notes = (notes ?? []) + page.notes.filter { !here.contains($0.path) }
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

    private static func name(_ listing: Listing) -> String { listing.favorites ? "favorites" : "lists/\(listing.notebook ?? "")" }

    /// Something in the editor: the list says so at once, rather than when it's next read.
    private func take(_ happened: NoteEditor.Happened) {
        switch happened {
        case .saved(let path, let title, let words):
            let there = notes?.firstIndex { $0.path == path }
            var note = there.map { notes![$0] } ?? Note(path: path, title: title, words: words, notebook: Self.notebook(of: path), changed: .now)
            (note.title, note.words, note.changed, note.kind) = (title, words, .now, "uncloud")
            if let there { notes?.remove(at: there) } else if favorites || !(listing.query.isEmpty && (notebook == nil || notebook == note.notebook)) { return }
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
        let editor = self.editor
        let path = await editor.end(key: key) ?? path
        do {
            do { try await client.deleteNote(path) } catch UncloudError.refused(status: 404, _) {} // It's gone already.
            await editor.abandon(key: key)
            notes?.removeAll { $0.path == path }
            notice = String(localized: "Moved to Trash.")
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
            books = NotebookList(notebooks: (books?.notebooks ?? []) + [made], notes: books?.notes ?? 0)
            show(made.path)
        } catch UncloudError.signedOut(let message) {
            signedOut(message)
            throw CancellationError()
        }
    }

    func say(_ error: any Error) {
        switch error {
        case is CancellationError: break
        case UncloudError.signedOut(let message): signedOut(message)
        default: failure = error.localizedDescription
        }
    }
}
