import SwiftUI
import UncloudKit

/// A folder in My files, as the navigation stack holds it; or the favorites from all of them, listed as one.
struct Folder: Hashable {
    let path: String
    let name: String
    var isFavorites = false

    static let top = Folder(path: "", name: "My files")
    static let favorites = Folder(path: "", name: "Favorites", isFavorites: true)
}

/// My files: a folder per screen, and a file opened in Quick Look. Settings is behind a gear at the top.
struct FilesView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @State private var folders: [Folder] = []
    @State private var showingSettings = false

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: $folders) {
            FolderView(folder: .top) { showingSettings = true }
                .navigationDestination(for: Folder.self) { folder in
                    FolderView(folder: folder)
                }
        }
        .safeAreaInset(edge: .bottom) {
            if let opening = model.opening {
                DownloadBanner(opening: opening) { model.cancelOpening() }
            }
        }
        .sheet(isPresented: $showingSettings) { SettingsView(account: account) }
        .alert("Can’t Change Favorites", isPresented: $model.showingStarFailure, presenting: model.starFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

struct FolderView: View {
    let folder: Folder
    /// Opens Settings, from the folder at the top.
    var settings: (() -> Void)?
    @Environment(AppModel.self) private var model
    @State private var listing: DirectoryListing?
    @State private var failure: String?
    @State private var query = ""
    /// What searching this folder and every folder under it last found, which stays on screen while
    /// the next search, for more or less of the name, is on its way.
    @State private var found: SearchResults?
    /// What `found` was found for: until it's what's typed, it's narrowed here as typing goes on.
    @State private var foundFor = ""
    @State private var searching = false
    @State private var searchFailure: String?
    @AppStorage("sort") private var sort: Sort = .name

    private var term: String { query.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        List {
            // A folder already on screen stays there when asking again fails; this says why it may be out of date.
            if let failure, listing != nil {
                Label(failure, systemImage: "exclamationmark.triangle")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
            if let searchFailure, !term.isEmpty, !shown.isEmpty {
                Label(searchFailure, systemImage: "exclamationmark.triangle")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            }
            Section {
                if offersFavorites {
                    NavigationLink(value: Folder.favorites) { FavoritesRow() }
                }
                ForEach(shown) { entry in
                    Group {
                        if entry.isDirectory {
                            NavigationLink(value: Folder(path: entry.path, name: entry.name)) { row(entry) }
                        } else {
                            Button { model.open(entry) } label: { row(entry) }
                                .tint(.primary)
                        }
                    }
                    .swipeActions(edge: .leading) { favorite(entry).tint(.favorite) }
                    .contextMenu { favorite(entry) }
                }
            } footer: {
                if !term.isEmpty {
                    // Only for the words on screen. An earlier search that stopped at the limit is about
                    // those words, and a newer one that failed must not keep saying it.
                    if let found, foundFor == term, !found.complete, !searching {
                        Text("Showing the first \(found.entries.count). Type more of the name to narrow it down.")
                    }
                } else if let skipped = listing?.skippedCount, skipped > 0 {
                    Text(skipped == 1 ? "1 item here can’t be shown." : "\(skipped) items here can’t be shown.")
                }
            }
        }
        .listStyle(.plain)
        .navigationTitle(folder.name)
        .modifier(Searching(folder: folder, query: $query))
        .refreshable {
            await load()
            if !term.isEmpty { await search(waiting: false) }
        }
        .task { await load() }
        .task(id: term) { await search() }
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Menu {
                    Picker("Sort By", selection: $sort) {
                        ForEach(Sort.allCases, id: \.self) { order in
                            Label(order.title, systemImage: order.symbol).tag(order)
                        }
                    }
                } label: {
                    Label("Sort", systemImage: "arrow.up.arrow.down")
                }
            }
            if let settings {
                ToolbarItem(placement: .topBarTrailing) { Button("Settings", systemImage: "gear", action: settings) }
            }
        }
        .overlay { placeholder }
    }

    @ViewBuilder
    private var placeholder: some View {
        if listing == nil {
            if let failure {
                ContentUnavailableView {
                    Label(folder.isFavorites ? "Can’t Show Your Favorites" : "Can’t Show This Folder", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await load() } }
                }
            } else {
                ProgressView()
            }
        } else if shown.isEmpty {
            if folder.isFavorites {
                ContentUnavailableView("No Favorites Yet", systemImage: "star")
            } else if term.isEmpty {
                ContentUnavailableView("Nothing Here Yet", systemImage: "folder",
                                       description: Text("Files you add to this folder in Uncloud will show up here."))
            } else if searching {
                ProgressView("Searching \(folder.name)…")
            } else if let searchFailure {
                ContentUnavailableView {
                    Label("Can’t Search \(folder.name)", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(searchFailure)
                } actions: {
                    Button("Try Again") { Task { await search(waiting: false) } }
                }
            } else {
                ContentUnavailableView.search(text: term)
            }
        }
    }

    /// What the host found for exactly what's typed, whole: it sets aside more than this phone's
    /// comparison does, such as hiragana against katakana. Anything else — what an earlier search
    /// found, or until the first one answers, what's in this folder — keeps only what has every word
    /// typed in its name, so it narrows as soon as it's typed.
    private var shown: [LibraryEntry] {
        // One that's let go of leaves them at once.
        if folder.isFavorites {
            return (listing?.entries ?? []).filter { model.stars.isFavorite($0) != false }.sorted(by: sort.ordersBefore)
        }
        if !term.isEmpty, let found, foundFor == term { return found.entries.sorted(by: sort.ordersBefore) }
        let words = term.split(whereSeparator: \.isWhitespace).map(String.init)
        return ((term.isEmpty ? nil : found?.entries) ?? listing?.entries ?? [])
            .filter { entry in words.allSatisfy { entry.name.localizedStandardContains($0) } }
            .sorted(by: sort.ordersBefore)
    }

    /// The way to the favorites, over the files at the top, from a host that keeps them.
    private var offersFavorites: Bool { folder == .top && term.isEmpty && listing?.favorite != nil && !shown.isEmpty }

    private func row(_ entry: LibraryEntry) -> some View {
        // Every one of the favorites is one: a star on each would say nothing.
        EntryRow(entry: entry, location: location(of: entry), favorite: !folder.isFavorites && model.stars.isFavorite(entry) == true)
    }

    /// Nothing where the host is too old to keep favorites.
    @ViewBuilder
    private func favorite(_ entry: LibraryEntry) -> some View {
        if let on = model.stars.isFavorite(entry) {
            Button(on ? "Remove Favorite" : "Favorite", systemImage: on ? "star.slash" : "star") {
                withAnimation { model.favorite(entry.path, !on) }
            }
        }
    }

    /// Where something search found is, from this folder; nil when it's right here. A favorite's always said.
    private func location(of entry: LibraryEntry) -> String? {
        let parent = entry.path.split(separator: "/").dropLast().joined(separator: "/")
        if folder.isFavorites { return parent.isEmpty ? Folder.top.name : parent.split(separator: "/").joined(separator: " › ") }
        guard !term.isEmpty else { return nil }
        guard parent != folder.path else { return nil }
        let below = folder.path.isEmpty ? parent : String(parent.dropFirst(folder.path.count + 1))
        return below.split(separator: "/").joined(separator: " › ")
    }

    /// Searches this folder and every folder under it. Typing is given a moment to stop first: a key
    /// pressed meanwhile starts this over, which calls off the search before.
    private func search(waiting: Bool = true) async {
        searchFailure = nil
        guard !term.isEmpty else {
            found = nil
            foundFor = ""
            searching = false
            return
        }
        searching = true
        if waiting {
            do { try await Task.sleep(for: .milliseconds(300)) } catch { return }
        }
        do {
            let searched = term
            found = try await model.search(folder.path, for: searched)
            foundFor = searched
        } catch is CancellationError {
            return
        } catch {
            searchFailure = error.localizedDescription
        }
        searching = false
    }

    private func load() async {
        if listing == nil { listing = folder.isFavorites ? model.lastFavorites : model.lastListing(of: folder.path) }
        do {
            listing = folder.isFavorites ? try await model.favorites() : try await model.listing(of: folder.path)
            failure = nil
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }
}

/// A folder is searched, with every folder under it. The favorites aren't: there's no folder to search.
private struct Searching: ViewModifier {
    let folder: Folder
    @Binding var query: String

    func body(content: Content) -> some View {
        if folder.isFavorites { content } else { content.searchable(text: $query, prompt: "Search \(folder.name)") }
    }
}

/// The way to the favorites, lined up with the files under it.
private struct FavoritesRow: View {
    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: "star.fill")
                .font(.title2)
                .foregroundStyle(.favorite)
                .frame(width: 32)
            Text("Favorites")
                .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        }
        .padding(.vertical, 5)
        .accessibilityElement(children: .combine)
    }
}

/// How a folder is sorted. Folders come first whichever it is, as on the host.
enum Sort: String, CaseIterable {
    case name, newest, largest

    var title: String {
        switch self {
        case .name: "Name"
        case .newest: "Newest First"
        case .largest: "Largest First"
        }
    }

    var symbol: String {
        switch self {
        case .name: "textformat"
        case .newest: "clock"
        case .largest: "externaldrive"
        }
    }

    func ordersBefore(_ a: LibraryEntry, _ b: LibraryEntry) -> Bool {
        if a.isDirectory != b.isDirectory { return a.isDirectory }
        switch self {
        case .name:
            break
        case .newest:
            if a.modifiedAt != b.modifiedAt { return a.modifiedAt > b.modifiedAt }
        case .largest:
            if (a.size ?? 0) != (b.size ?? 0) { return (a.size ?? 0) > (b.size ?? 0) }
        }
        return a.name.localizedStandardCompare(b.name) == .orderedAscending
    }
}

struct EntryRow: View {
    let entry: LibraryEntry
    /// The folders it's in below the one on screen, when search found it there.
    var location: String?
    var favorite = false

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: FileKind.symbol(for: entry))
                .font(.title2)
                .foregroundStyle(entry.isDirectory ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary))
                .frame(width: 32)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(entry.name)
                        .lineLimit(2)
                    if favorite {
                        Image(systemName: "star.fill").font(.caption).foregroundStyle(.favorite).accessibilityLabel("Favorite")
                    }
                }
                // Not a Label: a list lines a row's divider up with a label's title, and spaces its
                // icon as if it led the row.
                if let location {
                    HStack(spacing: 4) {
                        Image(systemName: "folder")
                        Text(location)
                            .lineLimit(1)
                            .truncationMode(.head)
                    }
                    .font(.caption)
                    .foregroundStyle(.secondary)
                }
                Text(detail)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        }
        .accessibilityElement(children: .combine)
    }

    private var detail: String {
        let date = entry.modifiedAt.formatted(date: .abbreviated, time: .shortened)
        guard let size = entry.size else { return date }
        return "\(size.formatted(.byteCount(style: .file))) · \(date)"
    }
}

/// The file being downloaded to open, over the bottom of the list, with a way to stop.
struct DownloadBanner: View {
    let opening: AppModel.Opening
    let cancel: () -> Void

    var body: some View {
        HStack(spacing: 16) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Downloading “\(opening.entry.name)”")
                    .font(.subheadline)
                    .lineLimit(1)
                    .truncationMode(.middle)
                ProgressView(value: fraction)
                Text(amount)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Button("Cancel", action: cancel)
        }
        .padding()
        .background(.regularMaterial, in: .rect(cornerRadius: 16))
        .padding(.horizontal)
        .padding(.bottom, 8)
    }

    private var fraction: Double? {
        guard let expected = opening.expected, expected > 0 else { return nil }
        return min(1, Double(opening.received) / Double(expected))
    }

    private var amount: String {
        let received = opening.received.formatted(.byteCount(style: .file))
        guard let expected = opening.expected else { return received }
        return "\(received) of \(expected.formatted(.byteCount(style: .file)))"
    }
}
