import SwiftUI
import UncloudKit

// What's shared with other people here (docs/notes.md, Sharing with people): whose something is, and who can do what.

/// Somebody's first letter, in the color they have wherever they're shown.
struct Face: View {
    let person: NoteOwner
    var size: CGFloat = 32

    var body: some View {
        let colors = ChatAvatar.colors(person.id)
        Text(String(person.name.prefix(1)).uppercased())
            .font(.system(size: size * 0.46, weight: .semibold))
            .foregroundStyle(colors.initial)
            .frame(width: size, height: size)
            .background(colors.background, in: .circle)
            .accessibilityHidden(true)
    }
}

/// Something that's been shared since it was last looked at.
struct NewMark: View {
    var body: some View {
        // Not the tint, which a row of a list has made the color of its words.
        Circle().fill(Color.accentColor).frame(width: 10, height: 10).accessibilityLabel("New")
    }
}

/// A note, a notebook or a list that's being shared, or a file or a folder in My files.
struct Shareable: Identifiable {
    enum Kind { case note, notebook, list, file }

    let path: String
    let title: String
    let kind: Kind
    var id: String { path }

    /// A link to a whole app's folder would have all of its notebooks in it, and not only the notes that are in none.
    var linkable: Bool { kind != .notebook || path.contains("/") }
    /// What people here can be given. A list has nowhere to comment on it.
    var levels: [SharedLink.Access] { kind == .list ? [.view, .edit] : SharedLink.Access.allCases }
}

extension SharedLink.Access {
    var name: LocalizedStringKey {
        switch self {
        case .view: "Viewer"
        case .comment: "Commenter"
        case .edit: "Editor"
        }
    }
}

/// Sharing something: everybody here, each with what they can do with it, and under them whoever has a link to it. Each
/// choice is made as it's chosen.
struct ShareSheet: View {
    let what: Shareable
    /// After what anybody can do with it changed, where that's shown: in Notes, unless it's said.
    var changed: (() async -> Void)?
    @Environment(NotesModel.self) private var notes
    @Environment(\.dismiss) private var dismiss
    /// Nil until they've been read. None from a host that's too old for people here to share with each other.
    @State private var people: [PersonShare]?
    @State private var links: SharedLinks?
    @State private var failure: String?
    @State private var busy = false

    private var link: SharedLink? { links?.links.first { $0.shares(only: what.path) } }

    var body: some View {
        NavigationStack {
            Form {
                if let people, let links {
                    if !people.isEmpty {
                        Section { ForEach(people) { row($0) } }
                    }
                    if what.linkable {
                        Section {
                            Level(choice: link.flatMap { SharedLink.Access(rawValue: $0.access) }, none: "Off", levels: SharedLink.Access.allCases) { giveLink($0) } label: {
                                Label("Anyone with the link", systemImage: "link").foregroundStyle(.primary)
                            }
                            if let url = link?.url.flatMap(URL.init(string:)) {
                                ShareLink(item: url) { Label("Share Link…", systemImage: "square.and.arrow.up") }
                                Button("Copy Link", systemImage: "doc.on.doc") {
                                    UIPasteboard.general.url = url
                                    if what.kind != .file { notes.notice = String(localized: "Link copied.") }
                                    dismiss()
                                }
                            }
                        } footer: {
                            if link != nil, !links.reachable { Text("Nobody else can open links yet, because Access from anywhere is off.") }
                        }
                    }
                }
                if let failure { Section { Text(failure).foregroundStyle(.red) } }
            }
            .disabled(busy)
            .overlay { if people == nil || links == nil, failure == nil { ProgressView() } }
            .navigationTitle("Share “\(what.title)”")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close", systemImage: "xmark") { dismiss() } } }
        }
        .presentationDetents([.medium, .large])
        .task { await read() }
    }

    private func row(_ person: PersonShare) -> some View {
        HStack(spacing: 12) {
            // Beside the picker and not in its label, which would have the letter read out before the name.
            Face(person: NoteOwner(id: person.id, name: person.name))
            Level(choice: person.access.flatMap(SharedLink.Access.init(rawValue:)), none: "Not Shared", levels: what.levels) { give(person, $0) } label: {
                VStack(alignment: .leading, spacing: 1) {
                    Text(person.name)
                    if let access = (person.notebook ?? person.folder).flatMap(SharedLink.Access.init(rawValue:)) {
                        HStack(spacing: 0) { Text(access.name); Text(what.kind == .file ? " of its folder" : " of its notebook") }
                            .font(.subheadline).foregroundStyle(.secondary)
                    }
                }
            }
        }
    }

    private func read() async {
        do {
            async let everybody = what.kind == .file ? notes.client.people(withFile: what.path)
                : notes.sharesWithPeople ? notes.client.people(with: what.path) : []
            async let shared = notes.client.sharedLinks()
            (people, links) = try await (everybody, shared)
        } catch { failure = error.localizedDescription }
    }

    private func change(_ work: @escaping () async throws -> Void) {
        Task {
            busy = true
            defer { busy = false }
            do {
                try await work()
                failure = nil
                if let changed { return await changed() }
                await notes.load()
                await notes.todos.load()
            } catch { failure = error.localizedDescription }
        }
    }

    private func give(_ person: PersonShare, _ access: SharedLink.Access?) {
        change {
            people = what.kind == .file ? try await notes.client.share(file: what.path, with: person.id, access: access)
                : try await notes.client.share(what.path, with: person.id, access: access)
        }
    }

    private func giveLink(_ access: SharedLink.Access?) {
        change {
            switch (link, access) {
            case (let link?, nil): try await notes.client.turnOffLink(link.id)
            case (let link?, let access?): try await notes.client.changeLink(link.id, access: access)
            case (nil, let access?): _ = try await notes.client.share(what.path, access: access)
            case (nil, nil): break
            }
            links = try await notes.client.sharedLinks()
        }
    }
}

/// What somebody can do, or that they can't, chosen from a menu.
private struct Level<Name: View>: View {
    let choice: SharedLink.Access?
    let none: LocalizedStringKey
    let levels: [SharedLink.Access]
    let choose: (SharedLink.Access?) -> Void
    @ViewBuilder let label: Name

    var body: some View {
        Picker(selection: Binding(get: { choice }, set: { if $0 != choice { choose($0) } })) {
            Text(none).tag(SharedLink.Access?.none)
            // One they have that isn't offered any more is still what they have.
            ForEach(SharedLink.Access.allCases.filter { levels.contains($0) || $0 == choice }) { Text($0.name).tag(SharedLink.Access?.some($0)) }
        } label: {
            label
        }
        .pickerStyle(.menu)
    }
}
