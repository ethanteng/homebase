import SwiftUI
import UncloudKit

/// The Chat tab (docs/chat.md, The iPhone app): every conversation, the most recently used first, each with what it last
/// said, as Messages lists them; and a conversation opened from it, its messages drawn as the web app draws them. It
/// stays current while it's on screen and the app is in front.
struct ChatView: View {
    @Bindable var chat: ChatModel
    /// Calls, where there are any: the other side of the tab, chosen at the top.
    var calls: CallsModel?
    @AppStorage(ChatSide.key) private var side = ChatSide.chat
    @State private var sheet: Sheet?
    @Environment(\.scenePhase) private var scenePhase

    enum Sheet: String, Identifiable {
        case direct, channel, find
        var id: String { rawValue }
    }

    var body: some View {
        NavigationStack(path: $chat.path) {
            Group {
                if let calls, side == .calls { CallsList(calls: calls) } else { ChatListView(sheet: $sheet) }
            }
                .navigationBarTitleDisplayMode(calls == nil ? .automatic : .inline)
                .toolbar {
                    if calls != nil {
                        ToolbarItem(placement: .principal) {
                            Picker("Show", selection: $side) {
                                Text("Chat").tag(ChatSide.chat)
                                Text("Calls").tag(ChatSide.calls)
                            }
                            .pickerStyle(.segmented)
                            .frame(width: 204)
                        }
                    }
                }
                .navigationDestination(for: ChatRoute.self) { route in
                    switch route {
                    case .conversation(let id): ChatConversationScreen(id: id)
                    case .thread(let conversation, let parent): ChatThreadScreen(conversationId: conversation, parent: parent)
                    case .threads: ChatThreadsScreen()
                    case .requests: ChatRequestsScreen()
                    }
                }
        }
        .environment(chat)
        // A message held down: its reactions and what can be done with it, over the whole tab, the tab bar too. In and
        // out at once, not sliding up as a sheet would.
        .fullScreenCover(item: $chat.held) { held in
            ChatHoldOverlay(held: held)
                .environment(chat)
                .presentationBackground(.clear)
        }
        .task(id: scenePhase == .active) {
            guard scenePhase == .active else { return }
            await chat.stayCurrent()
        }
        // The first time Chat opens, iOS asks whether the app may say when a message comes, unless Mail asked already.
        .task { await PhoneNotifications.chat.askFirstTime() }
        .safeAreaInset(edge: .bottom) {
            VStack(spacing: 8) {
                if let notice = chat.notice {
                    Notice(words: notice) { chat.notice = nil }
                }
                if let opening = chat.opening {
                    ChatAttachmentBanner(opening: opening) { chat.cancelOpening() }
                }
            }
            // Above a conversation's own box for writing, which the tab's safe area doesn't know about.
            .padding(.bottom, chat.path.last?.conversation == nil ? 0 : 64)
        }
        .sheet(item: $sheet) { shown in
            Group {
                switch shown {
                case .direct:
                    NewDirectSheet { id in chat.path = [.conversation(id)] }
                case .channel:
                    NewChannelSheet { id in chat.path = [.conversation(id)] }
                case .find:
                    FindChannelsSheet { id in chat.path = [.conversation(id)] }
                }
            }
            // Put up from outside the stack, they don't get what's given to it above, and can't be drawn without it.
            .environment(chat)
        }
        .quickLookPreview($chat.preview)
        .alert("Can’t Do That", isPresented: $chat.showingFailure, presenting: chat.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

/// Which side of the tab is showing, where there are calls.
enum ChatSide: String {
    case chat, calls
    static let key = "chat.side"
}

/// Every conversation, the most recently used first.
struct ChatListView: View {
    @Binding var sheet: ChatView.Sheet?
    @Environment(ChatModel.self) private var chat

    var body: some View {
        Group {
            if let overview = chat.overview {
                let people = chat.people
                List {
                    let asked = overview.spacesAsked
                    if !asked.isEmpty {
                        NavigationLink(value: ChatRoute.requests) { ChatRequestsRow(spaces: asked) }
                    }
                    // Threads followed, first, as Slack puts them (the iPhone's design A).
                    NavigationLink(value: ChatRoute.threads) {
                        ChatThreadsRow(unread: overview.threads ?? 0)
                    }
                    ForEach(overview.recent) { conversation in
                    NavigationLink(value: ChatRoute.conversation(conversation.id)) {
                        ChatRow(conversation: conversation, me: overview.me.id, people: people,
                                space: overview.spaceName(of: conversation))
                    }
                    .swipeActions(edge: .trailing) {
                        if conversation.state == ChatDirectState.request {
                            Button("Delete", systemImage: "trash", role: .destructive) {
                                Task { await chat.answer(conversation.id, accept: false) }
                            }
                        } else if !conversation.isChannel {
                            Button("Close", systemImage: "xmark") {
                                Task {
                                    await chat.act(conversation.closedNotice) {
                                        try await $0.closeDirect(conversation.id)
                                    }
                                }
                            }
                        }
                    }
                    }
                }
                .listStyle(.plain)
                .overlay {
                    if overview.recent.isEmpty {
                        ContentUnavailableView("No Conversations", systemImage: "bubble.left.and.bubble.right",
                                               description: Text("Start one with the button above."))
                    }
                }
                .refreshable { await chat.load() }
            } else if let failure = chat.overviewFailure {
                ContentUnavailableView {
                    Label("Can’t Open Chat", systemImage: "bubble.left.and.exclamationmark.bubble.right")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await chat.load() } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle("Chat")
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Menu {
                    Button("New Message", systemImage: "square.and.pencil") { sheet = .direct }
                        .disabled(chat.overview?.writable.isEmpty ?? true)
                    Button("New Channel", systemImage: "number") { sheet = .channel }
                    Button("Find Channels", systemImage: "magnifyingglass") { sheet = .find }
                } label: {
                    Label("New", systemImage: "square.and.pencil")
                }
                .disabled(chat.overview == nil)
            }
        }
    }
}

/// Threads at the top of the list: in bold, with how many have something new, while any do.
struct ChatThreadsRow: View {
    let unread: Int

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: "bubble.left.and.text.bubble.right")
                .font(.title3)
                .foregroundStyle(.tint)
                .frame(width: 44, height: 32)
            Text("Threads").font(.body.weight(unread > 0 ? .semibold : .regular))
            Spacer()
            if unread > 0 {
                Text(unread, format: .number)
                    .font(.caption.weight(.bold))
                    .foregroundStyle(.white)
                    .frame(minWidth: 20, minHeight: 20)
                    .padding(.horizontal, 4)
                    .background(.tint, in: .capsule)
                    .accessibilityLabel("\(unread) with new replies")
            }
        }
    }
}

/// Who's asking to join a space, first of all while anybody is, for an administrator (docs/chat.md, Spaces).
struct ChatRequestsRow: View {
    let spaces: [ChatSpace]

    var body: some View {
        let waiting = spaces.reduce(0) { $0 + $1.requests }
        HStack(spacing: 12) {
            Image(systemName: "person.2")
                .font(.title3)
                .foregroundStyle(.tint)
                .frame(width: 44, height: 32)
            VStack(alignment: .leading, spacing: 2) {
                Text("Requests").font(.body.weight(.semibold))
                Text(spaces.map(\.name), format: .list(type: .and))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Spacer()
            Text(waiting, format: .number)
                .font(.caption.weight(.bold))
                .foregroundStyle(.white)
                .frame(minWidth: 20, minHeight: 20)
                .padding(.horizontal, 4)
                .background(.tint, in: .capsule)
                .accessibilityLabel("\(waiting) waiting")
        }
    }
}

/// One conversation in the list: who or what it is, when it was last used, what it last said, and whether anything in
/// it needs the person.
struct ChatRow: View {
    let conversation: ChatConversation
    let me: String
    let people: [String: ChatPerson]
    /// The space it's in, beside its name: two spaces can each have a #welcome.
    var space: String?

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            ChatAvatar(conversation: conversation, me: me, people: people, size: 44)
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .firstTextBaseline) {
                    Text(conversation.title(me: me, people: people))
                        .font(.body.weight(conversation.unread > 0 ? .semibold : .regular))
                        .lineLimit(1)
                        .layoutPriority(1)
                    if let space {
                        Text(space).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                    }
                    if conversation.other(than: me).flatMap({ people[$0] })?.guest == true { GuestTag() }
                    if conversation.archived {
                        Image(systemName: "archivebox")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("Archived")
                    }
                    Spacer(minLength: 4)
                    if (conversation.call ?? 0) > 0 {
                        Image(systemName: "video.fill")
                            .font(.footnote)
                            .foregroundStyle(.tint)
                            .accessibilityLabel("On a call")
                    }
                    if let at = conversation.lastMessageAt {
                        Text(ChatTime.list(at))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .layoutPriority(2)
                    }
                }
                HStack(alignment: .top, spacing: 6) {
                    Text(said)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    if conversation.isChannel && conversation.mentions > 0 {
                        Text("@")
                            .font(.caption.weight(.bold))
                            .foregroundStyle(.white)
                            .frame(minWidth: 20, minHeight: 20)
                            .background(.tint, in: .capsule)
                            .accessibilityLabel("\(conversation.mentions) mentioning you")
                    } else if !conversation.isChannel && conversation.unread > 0 {
                        // New direct messages, as the badge counts them. A channel's new messages show as its name in bold.
                        Circle()
                            .fill(.tint)
                            .frame(width: 10, height: 10)
                            .padding(.top, 4)
                            .accessibilityLabel("\(conversation.unread) new")
                    }
                }
            }
        }
        .padding(.vertical, 2)
    }

    private var said: String {
        if let last = conversation.last {
            return ChatMarkup.preview(last, in: conversation, me: me, people: people)
        }
        if conversation.isChannel, let topic = conversation.topic, !topic.isEmpty { return topic }
        return "Nothing yet"
    }
}

/// Somebody's initial in a circle of their own color, or a channel's mark: # for an open one, a lock for a private one.
struct ChatAvatar: View {
    var person: ChatPerson?
    var conversation: ChatConversation?
    var me = ""
    var people: [String: ChatPerson] = [:]
    var size: CGFloat = 32

    init(person: ChatPerson?, size: CGFloat = 32) {
        self.person = person
        self.size = size
    }

    init(conversation: ChatConversation, me: String, people: [String: ChatPerson], size: CGFloat) {
        self.conversation = conversation
        self.me = me
        self.people = people
        self.size = size
        if !conversation.isChannel {
            let others = conversation.people.filter { $0 != me }
            if others.count == 1 { person = people[others[0]] }
        }
    }

    var body: some View {
        Group {
            if let conversation, conversation.isChannel {
                Image(systemName: conversation.isPrivate ? "lock.fill" : "number")
                    .font(.system(size: size * 0.42, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .frame(width: size, height: size)
                    .background(Color(.secondarySystemFill), in: .circle)
            } else if let conversation, person == nil {
                Image(systemName: "person.2.fill")
                    .font(.system(size: size * 0.38))
                    .foregroundStyle(.secondary)
                    .frame(width: size, height: size)
                    .background(Color(.secondarySystemFill), in: .circle)
                    .accessibilityLabel("\(conversation.people.count) people")
            } else {
                let colors = ChatAvatar.colors(person?.id ?? "")
                Text(String((person?.name ?? "?").prefix(1)).uppercased())
                    .font(.system(size: size * 0.42, weight: .semibold))
                    .foregroundStyle(colors.initial)
                    .frame(width: size, height: size)
                    .background(colors.background, in: .circle)
            }
        }
        .accessibilityHidden(true)
    }

    /// The same colours for the same person here as on the web, from their id: the web app's personHue, and its six
    /// `.chat-avatar.h0`–`h5` in styles.css, light and dark.
    static func colors(_ id: String) -> (background: Color, initial: Color) {
        var hash: UInt32 = 0
        for unit in id.utf16 { hash = hash &* 31 &+ UInt32(unit) }
        return palette[Int(hash % UInt32(palette.count))]
    }

    private static let palette: [(background: Color, initial: Color)] = [
        (shade(0xe3ecfc, dark: 0x22324d), shade(0x123f8c, dark: 0xd3e3ff)),
        (shade(0xe1f5ee, dark: 0x12372d), shade(0x085041, dark: 0x9fe1cb)),
        (shade(0xfaece7, dark: 0x3f2318), shade(0x712b13, dark: 0xf5c4b3)),
        (shade(0xeeedfe, dark: 0x2a2650), shade(0x3c3489, dark: 0xcecbf6)),
        (shade(0xfdf0dc, dark: 0x3b2c14), shade(0x8a4b00, dark: 0xf5c46b)),
        (shade(0xfbeaf0, dark: 0x3d1b28), shade(0x72243e, dark: 0xf4c0d1)),
    ]

    private static func shade(_ light: UInt32, dark: UInt32) -> Color {
        func color(_ rgb: UInt32) -> UIColor {
            UIColor(red: CGFloat((rgb >> 16) & 0xff) / 255, green: CGFloat((rgb >> 8) & 0xff) / 255,
                    blue: CGFloat(rgb & 0xff) / 255, alpha: 1)
        }
        return Color(UIColor { $0.userInterfaceStyle == .dark ? color(dark) : color(light) })
    }
}

/// When things were said, as a list and a conversation say it.
enum ChatTime {
    static func list(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) { return date.formatted(date: .omitted, time: .shortened) }
        if calendar.isDateInYesterday(date) { return "Yesterday" }
        if let week = calendar.date(byAdding: .day, value: -6, to: .now), date > week {
            return date.formatted(.dateTime.weekday(.wide))
        }
        return date.formatted(date: .numeric, time: .omitted)
    }

    static func day(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) { return "Today" }
        if calendar.isDateInYesterday(date) { return "Yesterday" }
        return date.formatted(.dateTime.weekday(.wide).month(.wide).day())
    }
}

/// An attachment on its way down, with a way to stop it.
struct ChatAttachmentBanner: View {
    let opening: ChatModel.Opening
    let cancel: () -> Void

    var body: some View {
        HStack(spacing: 16) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Downloading “\(opening.attachment.name)”")
                    .font(.subheadline)
                    .lineLimit(1)
                    .truncationMode(.middle)
                ProgressView(value: fraction)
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
}

// MARK: Starting conversations

/// People, ticked to choose. Choosing a guest lets go of whoever else was: direct messages with one are between two.
struct ChoosePeople: View {
    let people: [ChatPerson]
    @Binding var chosen: Set<String>

    var body: some View {
        ForEach(people) { person in
            Button {
                if chosen.contains(person.id) {
                    chosen.remove(person.id)
                } else if person.guest {
                    chosen = [person.id]
                } else {
                    chosen.subtract(people.filter(\.guest).map(\.id))
                    chosen.insert(person.id)
                }
            } label: {
                HStack(spacing: 12) {
                    ChatAvatar(person: person)
                    Text(person.name).foregroundStyle(Color.primary)
                    if person.guest { GuestTag() }
                    Spacer()
                    if chosen.contains(person.id) {
                        Image(systemName: "checkmark").foregroundStyle(.tint)
                    }
                }
            }
            .accessibilityAddTraits(chosen.contains(person.id) ? .isSelected : [])
        }
    }
}

/// Direct messages with one person or a few: the same ones again if there already are some.
struct NewDirectSheet: View {
    let started: (String) -> Void
    @Environment(ChatModel.self) private var chat
    @Environment(\.dismiss) private var dismiss
    @State private var chosen: Set<String> = []
    @State private var busy = false

    var body: some View {
        let people = chat.overview?.writable ?? []
        let available = Set(people.map(\.id))
        NavigationStack {
            List {
                Section {
                    ChoosePeople(people: people, chosen: $chosen)
                } footer: {
                    Text("Up to \(ChatLimits.mostInDirect - 1) people. Only the people in it can see it.")
                }
            }
            .onChange(of: available) { _, available in
                chosen.formIntersection(available)
            }
            .navigationTitle("New Message")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Start") {
                        let current = Set((chat.overview?.writable ?? []).map(\.id))
                        guard !busy, !chosen.isEmpty, chosen.isSubset(of: current) else { return }
                        busy = true
                        let people = Array(chosen)
                        Task {
                            if let made = await chat.act(nil, { try await $0.startDirect(with: people) }) {
                                dismiss()
                                started(made.id)
                            }
                            busy = false
                        }
                    }
                    .disabled(chosen.isEmpty || !chosen.isSubset(of: available) || chosen.count > ChatLimits.mostInDirect - 1 || busy)
                }
            }
        }
    }
}

/// A channel: its name, what it's for, whether it's private, and who's in it from the start.
struct NewChannelSheet: View {
    let made: (String) -> Void
    @Environment(ChatModel.self) private var chat
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var topic = ""
    @State private var isPrivate = false
    @State private var chosen: Set<String> = []
    @State private var busy = false

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("Name", text: $name)
                        .textInputAutocapitalization(.never)
                    TextField("What it’s for", text: $topic)
                }
                Section {
                    Toggle("Private", isOn: $isPrivate)
                } footer: {
                    Text(isPrivate
                         ? "Only the people in it can find it or add others."
                         : "Anybody with Chat can find it and join.")
                }
                Section("People") {
                    ChoosePeople(people: chat.others, chosen: $chosen)
                }
            }
            .navigationTitle("New Channel")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Create") {
                        busy = true
                        let (called, about, closed, people) = (name, topic, isPrivate, Array(chosen))
                        Task {
                            if let channel = await chat.act(nil, {
                                try await $0.makeChannel(name: called, topic: about.isEmpty ? nil : about, isPrivate: closed,
                                                         people: people)
                            }) {
                                dismiss()
                                made(channel.id)
                            }
                            busy = false
                        }
                    }
                    .disabled(name.trimmingCharacters(in: .whitespaces).isEmpty || busy)
                }
            }
        }
    }
}

/// The open channels the person isn't in, to look in on or join.
struct FindChannelsSheet: View {
    let open: (String) -> Void
    @Environment(ChatModel.self) private var chat
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List(chat.overview?.channels ?? []) { channel in
                Button {
                    dismiss()
                    open(channel.id)
                } label: {
                    HStack(spacing: 12) {
                        ChatAvatar(conversation: channel, me: chat.me?.id ?? "", people: chat.people, size: 36)
                        VStack(alignment: .leading, spacing: 2) {
                            HStack(alignment: .firstTextBaseline, spacing: 6) {
                                Text(channel.name ?? "channel").foregroundStyle(Color.primary).layoutPriority(1)
                                if let space = chat.overview?.spaceName(of: channel) {
                                    Text(space).font(.subheadline).foregroundStyle(.secondary)
                                }
                            }
                            .lineLimit(1)
                            Text(channel.topic.flatMap { $0.isEmpty ? nil : $0 }
                                 ?? "\(channel.people.count) \(channel.people.count == 1 ? "person" : "people")")
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                                .lineLimit(2)
                        }
                    }
                }
            }
            .overlay {
                if chat.overview?.channels.isEmpty ?? true {
                    ContentUnavailableView("You’re in Every Channel", systemImage: "number",
                                           description: Text("Make a new one with New Channel."))
                }
            }
            .navigationTitle("Find Channels")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Done") { dismiss() } }
            }
        }
    }
}

/// What the host allows, as the app needs it before asking.
enum ChatLimits {
    /// The most people direct messages can be between, the one starting them included.
    static let mostInDirect = 9
}
