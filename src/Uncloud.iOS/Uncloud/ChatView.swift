import SwiftUI
import UncloudKit

/// The Chat tab (docs/chat.md, The iPhone app): every conversation, the most recently used first, each with what it last
/// said, as Messages lists them; and a conversation opened from it, its messages drawn as the web app draws them. It
/// stays current while it's on screen and the app is in front.
struct ChatView: View {
    @Bindable var chat: ChatModel
    @State private var path: [String] = []
    @State private var sheet: Sheet?
    @Environment(\.scenePhase) private var scenePhase

    enum Sheet: String, Identifiable {
        case direct, channel, find
        var id: String { rawValue }
    }

    var body: some View {
        NavigationStack(path: $path) {
            ChatListView(sheet: $sheet)
                .navigationDestination(for: String.self) { id in
                    ChatConversationScreen(id: id)
                }
        }
        .environment(chat)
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
            .padding(.bottom, path.isEmpty ? 0 : 64)
        }
        .sheet(item: $sheet) { shown in
            switch shown {
            case .direct:
                NewDirectSheet { id in path = [id] }
            case .channel:
                NewChannelSheet { id in path = [id] }
            case .find:
                FindChannelsSheet { id in path = [id] }
            }
        }
        .quickLookPreview($chat.preview)
        .alert("Can’t Do That", isPresented: $chat.showingFailure, presenting: chat.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

/// Every conversation, the most recently used first.
struct ChatListView: View {
    @Binding var sheet: ChatView.Sheet?
    @Environment(ChatModel.self) private var chat

    var body: some View {
        Group {
            if let overview = chat.overview {
                let people = chat.people
                List(overview.recent) { conversation in
                    NavigationLink(value: conversation.id) {
                        ChatRow(conversation: conversation, me: overview.me.id, people: people)
                    }
                    .swipeActions(edge: .trailing) {
                        if !conversation.isChannel {
                            Button("Close", systemImage: "xmark") {
                                Task {
                                    await chat.act("Closed. It comes back when somebody writes in it.") {
                                        try await $0.closeDirect(conversation.id)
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
                        .disabled(chat.others.isEmpty)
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

/// One conversation in the list: who or what it is, when it was last used, what it last said, and whether anything in
/// it needs the person.
struct ChatRow: View {
    let conversation: ChatConversation
    let me: String
    let people: [String: ChatPerson]

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            ChatAvatar(conversation: conversation, me: me, people: people, size: 44)
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .firstTextBaseline) {
                    Text(conversation.title(me: me, people: people))
                        .font(.body.weight(conversation.unread > 0 ? .semibold : .regular))
                        .lineLimit(1)
                    if conversation.archived {
                        Image(systemName: "archivebox")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("Archived")
                    }
                    Spacer(minLength: 4)
                    if let at = conversation.lastMessageAt {
                        Text(ChatTime.list(at))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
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
                let hue = ChatAvatar.hue(person?.id ?? "")
                Text(String((person?.name ?? "?").prefix(1)).uppercased())
                    .font(.system(size: size * 0.42, weight: .semibold))
                    .foregroundStyle(hue)
                    .frame(width: size, height: size)
                    .background(hue.opacity(0.18), in: .circle)
            }
        }
        .accessibilityHidden(true)
    }

    /// The same color for the same person everywhere, from their id, as the web app picks it.
    static func hue(_ id: String) -> Color {
        let colors: [Color] = [.orange, .pink, .purple, .teal, .indigo, .green]
        let sum = id.unicodeScalars.reduce(0) { $0 + Int($1.value) }
        return colors[sum % colors.count]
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

/// Everybody with Chat, ticked to choose.
struct ChoosePeople: View {
    let people: [ChatPerson]
    @Binding var chosen: Set<String>

    var body: some View {
        ForEach(people) { person in
            Button {
                if chosen.contains(person.id) { chosen.remove(person.id) } else { chosen.insert(person.id) }
            } label: {
                HStack(spacing: 12) {
                    ChatAvatar(person: person)
                    Text(person.name).foregroundStyle(.primary)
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
        NavigationStack {
            List {
                Section {
                    ChoosePeople(people: chat.others, chosen: $chosen)
                } footer: {
                    Text("Up to \(ChatLimits.mostInDirect - 1) people. Only the people in it can see it.")
                }
            }
            .navigationTitle("New Message")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Start") {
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
                    .disabled(chosen.isEmpty || chosen.count > ChatLimits.mostInDirect - 1 || busy)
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
                         ? "Only the people in it can find it, and only they can add anybody."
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
                            Text(channel.name ?? "channel").foregroundStyle(.primary)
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
