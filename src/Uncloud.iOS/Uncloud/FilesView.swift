import SwiftUI
import UncloudKit

/// A folder in My files or that somebody here shares, as the navigation stack holds it; or the favorites from all of them, or
/// everything that's shared with the person, listed as one.
struct Folder: Hashable {
    enum Kind { case folder, favorites, shared }

    let path: String
    let name: String
    var kind = Kind.folder

    static let top = Folder(path: "", name: "My files")
    static let favorites = Folder(path: "", name: "Favorites", kind: .favorites)
    static let shared = Folder(path: "", name: "Shared with Me", kind: .shared)
}

/// My files: a folder per screen, and a file opened in Quick Look. Settings is behind a gear at the top.
struct FilesView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    /// Whether it's My files or the camera roll that's showing, at the top.
    enum Side { case files, photos }

    @State private var folders: [Folder] = []
    @State private var showingSettings = false
    @State private var side = Side.files

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: $folders) {
            Group {
                if let photos = model.photos, side == .photos {
                    PhotosScreen(photos: photos) { showingSettings = true }
                } else {
                    FolderView(folder: .top, switches: model.photos != nil) { showingSettings = true }
                }
            }
            .toolbar {
                if model.photos != nil {
                    ToolbarItem(placement: .principal) {
                        Picker("Show", selection: $side) {
                            Text("Files").tag(Side.files)
                            Text("Photos").tag(Side.photos)
                        }
                        .pickerStyle(.segmented)
                        .frame(width: 204)
                    }
                }
            }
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
        .onChange(of: model.folderAsked, initial: true) { _, path in
            guard let path else { return }
            model.folderAsked = nil
            side = .files
            let folder = Folder(path: path, name: String(path.split(separator: "/").last ?? ""))
            folders = SharedAddress.isOne(path) ? [.shared, folder] : [folder]
        }
        .alert("Can’t Change Favorites", isPresented: $model.showingStarFailure, presenting: model.starFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

struct FolderView: View {
    let folder: Folder
    /// Whether the switch to the camera roll is where its name would be.
    var switches = false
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
    @State private var sharing: Shareable?
    @State private var leaveFailure: String?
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
                    NavigationLink(value: Folder.favorites) { TopRow(title: "Favorites", symbol: "star.fill", tint: .favorite) }
                }
                if offersShared {
                    NavigationLink(value: Folder.shared) { TopRow(title: "Shared with Me", symbol: "person.2", tint: .accentColor, new: model.newFiles) }
                }
                ForEach(shown) { entry in
                    Group {
                        if entry.isAway {
                            row(entry)
                        } else if entry.isDirectory {
                            NavigationLink(value: Folder(path: entry.path, name: entry.name)) { row(entry) }
                        } else {
                            Button { model.open(entry) } label: { row(entry) }
                                .tint(.primary)
                        }
                    }
                    .swipeActions(edge: .leading) { if !entry.isAway { favorite(entry).tint(.favorite) } }
                    .swipeActions(edge: .trailing, allowsFullSwipe: false) { leave(entry, "Remove") }
                    .contextMenu {
                        if !entry.isAway { favorite(entry) }
                        if entry.owner == nil, !entry.isAway, listing?.isNew != nil || folder.kind == .favorites, model.notes != nil {
                            Button("Share…", systemImage: "square.and.arrow.up") {
                                sharing = Shareable(path: entry.path, title: entry.name, kind: .file)
                            }
                        }
                        leave(entry, "Remove from Shared with Me")
                    }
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
            // There's nothing over the first row for a line to tell it from.
            .listSectionSeparator(.hidden, edges: .top)
        }
        .listStyle(.plain)
        .navigationTitle(folder.name)
        .navigationBarTitleDisplayMode(switches ? .inline : .automatic)
        .modifier(Searching(folder: folder, query: $query))
        .refreshable {
            await load()
            if !term.isEmpty { await search(waiting: false) }
        }
        .task { await load() }
        .task(id: term) { await search() }
        .toolbar {
            if let owner = listing?.owner {
                ToolbarItem(placement: .principal) {
                    HStack(spacing: 8) {
                        Face(person: owner, size: 26)
                        VStack(alignment: .leading, spacing: 0) {
                            Text(owner.name).font(.headline)
                            if listing?.access == SharedLink.Access.view.rawValue { Text("View only").font(.caption).foregroundStyle(.secondary) }
                        }
                    }
                    .accessibilityElement(children: .combine)
                }
            }
            // To the left of the switch, so that it's in the same place on both sides.
            ToolbarItem(placement: switches ? .topBarLeading : .topBarTrailing) {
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
        .sheet(item: $sharing) { what in
            if let notes = model.notes { ShareSheet(what: what) { await load() }.environment(notes) }
        }
        .alert("Can’t Remove This", isPresented: Binding { leaveFailure != nil } set: { if !$0 { leaveFailure = nil } }, presenting: leaveFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }

    @ViewBuilder
    private var placeholder: some View {
        if listing == nil {
            if let failure {
                ContentUnavailableView {
                    Label(folder.kind == .favorites ? "Can’t Show Your Favorites" : folder.kind == .shared ? "Can’t Show What’s Shared" : "Can’t Show This Folder",
                          systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await load() } }
                }
            } else {
                ProgressView()
            }
        } else if shown.isEmpty {
            if folder.kind == .favorites {
                ContentUnavailableView("No Favorites Yet", systemImage: "star")
            } else if folder.kind == .shared {
                ContentUnavailableView("Nothing’s Shared with You Yet", systemImage: "person.2")
            } else if term.isEmpty {
                ContentUnavailableView("Nothing Here Yet", systemImage: "folder",
                                       description: Text("Files you add to this folder in Uncloud will show up here."))
                    // What's shared can be over it, with nothing of one's own.
                    .allowsHitTesting(false)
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
        if folder.kind == .shared { return (listing?.entries ?? []).sorted(by: sort.ordersBefore) }
        if folder.kind == .favorites {
            return (listing?.entries ?? []).filter { model.stars.isFavorite($0) != false }.sorted(by: sort.ordersBefore)
        }
        if !term.isEmpty, let found, foundFor == term { return found.entries.sorted(by: sort.ordersBefore) }
        let words = term.split(whereSeparator: \.isWhitespace).map(String.init)
        return ((term.isEmpty ? nil : found?.entries) ?? listing?.entries ?? [])
            .filter { entry in words.allSatisfy { entry.name.localizedStandardContains($0) } }
            .sorted(by: sort.ordersBefore)
    }

    /// The way to the favorites, over the files at the top, from a host that keeps them.
    private var offersFavorites: Bool { folder == .top && term.isEmpty && listing?.canBrowseFavorites == true }

    /// The way to what other people here share, even with nothing of one's own, from a host that lets them.
    private var offersShared: Bool { folder == .top && term.isEmpty && listing?.isNew != nil }

    private func row(_ entry: LibraryEntry) -> some View {
        // Every one of the favorites is one: a star on each would say nothing.
        EntryRow(entry: entry, location: location(of: entry), favorite: folder.kind != .favorites && model.stars.isFavorite(entry) == true,
                 // Over a folder that's open, whose it is has been said.
                 owner: folder.kind == .folder ? nil : entry.owner, isNew: model.isNew(entry))
    }

    /// Nothing for what isn't shared by itself.
    @ViewBuilder
    private func leave(_ entry: LibraryEntry, _ title: LocalizedStringKey) -> some View {
        if folder.kind == .shared, entry.leaves == true {
            Button(title, systemImage: "minus.circle", role: .destructive) {
                Task {
                    do { try await model.leave(entry) } catch { leaveFailure = error.localizedDescription }
                    await load()
                }
            }
        }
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
        if folder.kind == .shared { return nil }
        if folder.kind == .favorites {
            // Whose it is says where the very thing somebody shares is.
            return parent.isEmpty ? Folder.top.name : entry.leaves == true ? nil : SharedAddress.names(in: parent).joined(separator: " › ")
        }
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
        if listing == nil {
            listing = switch folder.kind {
            case .folder: model.lastListing(of: folder.path)
            case .favorites: model.lastFavorites
            case .shared: model.lastShared
            }
        }
        do {
            listing = switch folder.kind {
            case .folder: try await model.listing(of: folder.path)
            case .favorites: try await model.favorites()
            case .shared: try await model.sharedFiles()
            }
            failure = nil
            if listing?.isNew == true { model.see(folder.path) }
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }
}

/// A folder is searched, with every folder under it. The favorites and what's shared aren't: there's no folder to search.
private struct Searching: ViewModifier {
    let folder: Folder
    @Binding var query: String

    func body(content: Content) -> some View {
        if folder.kind != .folder { content } else { content.searchable(text: $query, prompt: "Search \(folder.name)") }
    }
}

/// The way to the favorites, or to what's shared with the person, lined up with the files under it.
private struct TopRow: View {
    let title: LocalizedStringKey
    let symbol: String
    let tint: Color
    /// How many things in it are yet to be looked at.
    var new = 0

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .resizable()
                .scaledToFit()
                .frame(width: 26, height: 22)
                .foregroundStyle(tint)
                .frame(width: 32)
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                if new > 0 { Text("\(new) new").font(.caption).foregroundStyle(.secondary) }
            }
            .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        }
        // As high as a file's row, whether or not there's anything to say under it.
        .padding(.vertical, new > 0 ? 0 : 5)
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
    /// Whose it is, where that isn't said over the list.
    var owner: NoteOwner?
    var isNew = false

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: FileKind.symbol(for: entry))
                .font(.title2)
                .foregroundStyle(entry.isDirectory && !entry.isAway ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary))
                .frame(width: 32)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    if isNew { NewMark() }
                    Text(entry.name)
                        .lineLimit(2)
                        .foregroundStyle(entry.isAway ? .secondary : .primary)
                    if favorite {
                        Image(systemName: "star.fill").font(.caption).foregroundStyle(.favorite).accessibilityLabel("Favorite")
                    }
                }
                if let owner {
                    HStack(spacing: 6) {
                        Face(person: owner, size: 18)
                        Text(owner.name).font(.footnote)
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
                    .foregroundStyle(entry.isAway ? AnyShapeStyle(.warning) : AnyShapeStyle(.secondary))
            }
            .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        }
        .accessibilityElement(children: .combine)
    }

    private var detail: String {
        if entry.isAway { return String(localized: "Drive not connected") }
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
