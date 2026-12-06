import QuickLook
import SwiftUI
import UncloudKit

/// A folder in My files, as the navigation stack holds it.
struct Folder: Hashable {
    let path: String
    let name: String

    static let top = Folder(path: "", name: "My files")
}

/// My files: a folder per screen, a file opened in Quick Look, and the account behind the button.
struct FilesView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @State private var folders: [Folder] = []
    @State private var showingAccount = false

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: $folders) {
            FolderView(folder: .top)
                .toolbar {
                    ToolbarItem(placement: .topBarLeading) {
                        Button {
                            showingAccount = true
                        } label: {
                            Label("Account", systemImage: "person.crop.circle")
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
        .quickLookPreview($model.preview)
        .alert("Can’t Open This File", isPresented: $model.showingOpeningFailure, presenting: model.openingFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
        .sheet(isPresented: $showingAccount) {
            AccountView(account: account)
        }
    }
}

struct FolderView: View {
    let folder: Folder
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
                ForEach(shown) { entry in
                    if entry.isDirectory {
                        NavigationLink(value: Folder(path: entry.path, name: entry.name)) {
                            EntryRow(entry: entry, location: location(of: entry))
                        }
                    } else {
                        Button {
                            model.open(entry)
                        } label: {
                            EntryRow(entry: entry, location: location(of: entry))
                        }
                        .tint(.primary)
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
        }
        .listStyle(.plain)
        .navigationTitle(folder.name)
        .searchable(text: $query, prompt: "Search \(folder.name)")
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
        }
        .overlay { placeholder }
    }

    @ViewBuilder
    private var placeholder: some View {
        if listing == nil {
            if let failure {
                ContentUnavailableView {
                    Label("Can’t Show This Folder", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await load() } }
                }
            } else {
                ProgressView()
            }
        } else if shown.isEmpty {
            if term.isEmpty {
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
        if !term.isEmpty, let found, foundFor == term { return found.entries.sorted(by: sort.ordersBefore) }
        let words = term.split(whereSeparator: \.isWhitespace).map(String.init)
        return ((term.isEmpty ? nil : found?.entries) ?? listing?.entries ?? [])
            .filter { entry in words.allSatisfy { entry.name.localizedStandardContains($0) } }
            .sorted(by: sort.ordersBefore)
    }

    /// Where something search found is, from this folder; nil when it's right here.
    private func location(of entry: LibraryEntry) -> String? {
        guard !term.isEmpty else { return nil }
        let parent = entry.path.split(separator: "/").dropLast().joined(separator: "/")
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
        if listing == nil { listing = model.lastListing(of: folder.path) }
        do {
            listing = try await model.listing(of: folder.path)
            failure = nil
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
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

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: FileKind.symbol(for: entry))
                .font(.title2)
                .foregroundStyle(entry.isDirectory ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary))
                .frame(width: 32)
            VStack(alignment: .leading, spacing: 2) {
                Text(entry.name)
                    .lineLimit(2)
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
