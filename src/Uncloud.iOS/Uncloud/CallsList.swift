import SwiftUI
import UncloudKit

/// The Calls side of the Chat tab (docs/calls.md, The iPhone app): what's happening now, today's events with a call, and
/// rooms.
struct CallsList: View {
    @Bindable var calls: CallsModel
    @State private var sheet: Shown?
    /// The room whose link was just copied.
    @State private var copied: String?
    @Environment(\.scenePhase) private var scenePhase

    private enum Shown: Identifiable {
        case new
        case room(String)
        var id: String { if case .room(let id) = self { id } else { "" } }
    }

    var body: some View {
        Group {
            if let page = calls.page {
                list(page)
            } else if let failure = calls.pageFailure {
                ContentUnavailableView {
                    Label("Can’t Open Calls", systemImage: "video.slash")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await calls.load() } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle("Calls")
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button("New Room", systemImage: "plus") { sheet = .new }.disabled(calls.page == nil)
            }
        }
        .task(id: scenePhase == .active) {
            if scenePhase == .active { await calls.stayCurrent() }
        }
        // The first time it opens, iOS asks whether the app may say when somebody's at a room, unless something has already.
        .task { await PhoneNotifications.calls.askFirstTime() }
        .sheet(item: $sheet) { shown in
            switch shown {
            case .new: RoomSheet(calls: calls, room: nil)
            case .room(let id): RoomSheet(calls: calls, room: calls.page?.rooms.first { $0.id == id })
            }
        }
        .alert("Can’t Do That", isPresented: $calls.showingFailure, presenting: calls.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { Text($0) }
        .task(id: copied) {
            guard copied != nil else { return }
            try? await Task.sleep(for: .seconds(1.8))
            if !Task.isCancelled { copied = nil }
        }
    }

    private func list(_ page: CallsPage) -> some View {
        List {
            // Above what was there last, which one check that didn't get through is no reason to take away.
            if let failure = calls.pageFailure {
                Label(failure, systemImage: "exclamationmark.triangle")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .listRowInsets(EdgeInsets())
                    .listRowBackground(Color.clear)
            }
            Section {
                Button { Task { await calls.start() } } label: {
                    // Not a label, whose picture a list gives the button's own color.
                    HStack(spacing: 8) {
                        Image(systemName: "video.fill").accessibilityHidden(true)
                        Text("New Call")
                    }
                    .fontWeight(.semibold)
                    .foregroundStyle(.white)
                    .frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent)
                .buttonBorderShape(.capsule)
                .controlSize(.large)
                .disabled(calls.starting)
                .listRowInsets(EdgeInsets())
                .listRowBackground(Color.clear)
            } footer: {
                if !page.reachable { Text("Nobody outside your home can join until Access from anywhere is on.").padding(.top, 8) }
            }
            if !page.now.isEmpty {
                Section("Happening now") {
                    ForEach(page.now) { call in
                        row(call.title, about: "\(CallWords.together(call.people)) · \(CallWords.since(call.startedAt))", path: call.path) {
                            CallFaces(names: call.people, size: 32)
                        } actions: {
                            join(call.title, path: call.path, filled: true)
                        }
                    }
                }
            }
            if !page.today.isEmpty {
                Section("Today") {
                    ForEach(page.today) { event in
                        let title = event.title.flatMap { $0.isEmpty ? nil : $0 } ?? "No title"
                        row(title, about: Self.when(event), path: event.path) {
                            Mark(systemImage: "calendar")
                        } actions: {
                            join(title, path: event.path, filled: event.on > 0)
                        }
                    }
                }
            }
            Section("Rooms") {
                ForEach(page.rooms) { room in
                    let title = room.name ?? "Your room"
                    row(title, about: room.waiting.isEmpty ? room.path : "\(CallWords.together(room.waiting)) \(room.waiting.count == 1 ? "is" : "are") waiting",
                        path: room.path, calling: !room.waiting.isEmpty) {
                        Mark(systemImage: "door.left.hand.open")
                    } actions: {
                        HStack(spacing: 0) {
                            Button {
                                UIPasteboard.general.string = room.link
                                copied = room.id
                                AccessibilityNotification.Announcement("Copied").post()
                            } label: {
                                Small(name: "Copy Link", systemImage: copied == room.id ? "checkmark" : "link")
                            }
                            Button { sheet = .room(room.id) } label: { Small(name: "Settings for \(title)", systemImage: "ellipsis") }
                        }
                        .padding(.trailing, -10)
                        .labelStyle(.iconOnly)
                        .buttonStyle(.borderless)
                        .imageScale(.large)
                    }
                }
            }
        }
        .listStyle(.insetGrouped)
        .contentMargins(.top, 12, for: .scrollContent)
        .refreshable { await calls.load() }
    }

    private func row(_ title: String, about: String, path: String, calling: Bool = false,
                     @ViewBuilder mark: () -> some View, @ViewBuilder actions: () -> some View) -> some View {
        HStack(spacing: 12) {
            HStack(spacing: 12) {
                mark().frame(minWidth: 36, alignment: .leading)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.body.weight(.semibold)).lineLimit(1)
                    Text(about).font(.subheadline).foregroundStyle(calling ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary)).lineLimit(2)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .contentShape(.rect)
            .onTapGesture { open(path, title: title) }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { open(path, title: title) }
            actions()
        }
        .padding(.vertical, 4)
    }

    @ViewBuilder
    private func join(_ title: String, path: String, filled: Bool) -> some View {
        let on = CallRoute(path: path).map(calls.isOn) ?? false
        let button = Button(on ? "Return" : "Join") { open(path, title: title) }
            .fontWeight(.semibold).buttonBorderShape(.capsule).accessibilityLabel("\(on ? "Return to" : "Join") \(title)")
        if filled, !on { button.buttonStyle(.borderedProminent) } else { button.buttonStyle(.bordered) }
    }

    private func open(_ path: String, title: String) {
        if let route = CallRoute(path: path) { calls.open(route, title: title) }
    }

    private static func when(_ event: CallToday) -> String {
        (event.allDay ? "All day" : event.start.formatted(date: .omitted, time: .shortened))
            + (event.with.isEmpty ? "" : " with \(CallWords.together(event.with))") + (event.on > 0 ? " · \(event.on) on now" : "")
    }

    /// A picture to tap, with room around it for a finger.
    private struct Small: View {
        let name: String
        let systemImage: String

        var body: some View {
            Label(name, systemImage: systemImage).frame(width: 44, height: 44).contentShape(.rect)
        }
    }

    private struct Mark: View {
        let systemImage: String

        var body: some View {
            Image(systemName: systemImage)
                .foregroundStyle(.tint)
                .frame(width: 36, height: 36)
                .background(.tint.opacity(0.13), in: .circle)
                .accessibilityHidden(true)
        }
    }
}

/// A new room, or what one's called, its link, and whether guests ask to be let in.
private struct RoomSheet: View {
    let calls: CallsModel
    let room: CallRoom?
    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var ask: Bool
    /// As it is now, which a new link changes while this is open.
    @State private var link: String
    @State private var busy = false
    @State private var problem: String?
    @State private var copied = false
    @State private var changingLink = false
    @State private var deleting = false
    @FocusState private var naming: Bool

    init(calls: CallsModel, room: CallRoom?) {
        self.calls = calls
        self.room = room
        _name = State(initialValue: room?.name ?? "")
        _ask = State(initialValue: room?.ask ?? true)
        _link = State(initialValue: room?.link ?? "")
    }

    private var title: String { room.map { $0.name ?? "Your room" } ?? "New Room" }
    private var called: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        NavigationStack {
            Form {
                Section("Name") {
                    TextField(room?.own == true ? "Your room" : "Book club", text: $name)
                        .focused($naming)
                        .onChange(of: name) { _, typed in if typed.count > 60 { name = String(typed.prefix(60)) } }
                }
                if let room {
                    Section {
                        Text(link).font(.subheadline).foregroundStyle(.secondary).textSelection(.enabled)
                        Button(copied ? "Copied" : "Copy Link", systemImage: copied ? "checkmark" : "link") {
                            UIPasteboard.general.string = link
                            copied = true
                        }
                        if let url = URL(string: link) { ShareLink(item: url) { Label("Share Link…", systemImage: "square.and.arrow.up") } }
                        Button("Change the Link", systemImage: "arrow.triangle.2.circlepath") { changingLink = true }
                    } header: {
                        Text("Link")
                    }
                    Section { Toggle("Guests ask to be let in", isOn: $ask) }
                    if !room.own {
                        Section { Button("Delete Room", role: .destructive) { deleting = true }.frame(maxWidth: .infinity) }
                    }
                }
                if let problem { Text(problem).foregroundStyle(.red) }
            }
            .disabled(busy)
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", systemImage: "xmark") { dismiss() }.disabled(busy) }
                ToolbarItem(placement: .confirmationAction) {
                    Button(room == nil ? "Create" : "Save") { save() }.disabled(busy || room?.own != true && called.isEmpty)
                }
            }
            .alert("Change the link? The one people have now stops working.", isPresented: $changingLink) {
                Button("Change", role: .destructive) {
                    guard let room else { return }
                    act {
                        let failure = await calls.changeRoom(room.id, newLink: true)
                        if let now = calls.page?.rooms.first(where: { $0.id == room.id }) { link = now.link }
                        copied = false
                        return failure
                    }
                }
                Button("Cancel", role: .cancel) {}
            }
            .alert("Delete \(title)? Its link stops working.", isPresented: $deleting) {
                Button("Delete", role: .destructive) { if let room { act(closing: true) { await calls.deleteRoom(room.id) } } }
                Button("Cancel", role: .cancel) {}
            }
        }
        .interactiveDismissDisabled(busy)
        .task { if room == nil { naming = true } }
    }

    private func save() {
        act(closing: true) {
            if let room { await calls.changeRoom(room.id, name: called, ask: ask) } else { await calls.makeRoom(called) }
        }
    }

    private func act(closing: Bool = false, _ work: @escaping () async -> String?) {
        busy = true
        problem = nil
        Task {
            problem = await work()
            busy = false
            if closing, problem == nil { dismiss() }
        }
    }
}
