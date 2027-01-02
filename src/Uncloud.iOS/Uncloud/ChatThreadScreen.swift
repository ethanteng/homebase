import SwiftUI
import UncloudKit

/// A thread, as a screen of its own (docs/chat.md, Threads; the iPhone's design A): the message it's on, its replies
/// oldest first, the line above the first the person hadn't seen, and a place to reply, with sending it to the
/// conversation too. A bell follows it or stops.
struct ChatThreadScreen: View {
    let conversationId: String
    let parent: Int64
    @Environment(ChatModel.self) private var chat
    @Environment(\.scenePhase) private var scenePhase
    @State private var editing: ChatMessage?
    /// Where the person had read to when they opened it, for the line above what's new.
    @State private var newFrom: Int64?
    @State private var atNewest = false
    @State private var positioned = false

    private static let newLine = "new-line"
    private static let together: TimeInterval = 5 * 60

    var body: some View {
        let conversation = chat.conversation(conversationId)
        let thread = chat.replies[parent]
        let me = chat.me?.id ?? ""
        let people = chat.people
        Group {
            if let thread, thread.loaded, let message = thread.message {
                content(thread, message: message, conversation: conversation, me: me, people: people)
            } else if let failure = thread?.failure {
                ContentUnavailableView {
                    Label("Can’t Show This Thread", systemImage: "bubble.left.and.exclamationmark.bubble.right")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await chat.openThread(parent) } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .principal) {
                VStack(spacing: 0) {
                    Text("Thread").font(.headline)
                    if let conversation {
                        let name = conversation.title(me: me, people: people)
                        Text([conversation.isChannel ? "#\(name)" : name, chat.overview?.spaceName(of: conversation)]
                            .compactMap(\.self).joined(separator: " · "))
                            .font(.caption).foregroundStyle(.secondary).lineLimit(1)
                    }
                }
            }
            ToolbarItem(placement: .topBarTrailing) {
                if let thread, thread.loaded, conversation?.joined == true {
                    Button(thread.following ? "Stop Following" : "Follow",
                           systemImage: thread.following ? "bell.fill" : "bell.slash") {
                        Task { await chat.follow(parent, !thread.following) }
                    }
                }
            }
        }
        .safeAreaInset(edge: .bottom) {
            if let conversation, thread?.loaded == true {
                if conversation.archived {
                    Text("This channel is archived, so it’s read-only.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity)
                        .padding()
                        .background(.bar)
                } else if conversation.canWrite || (conversation.joined && editing != nil) {
                    ChatComposer(conversation: conversation, thread: parent, editing: $editing)
                } else if conversation.joined {
                    ChatDirectBar(conversation: conversation)
                }
            }
        }
        .task {
            chat.watching(parent, true)
            await chat.openThread(parent)
        }
        .onDisappear { chat.watching(parent, false) }
    }

    @ViewBuilder
    private func content(_ thread: ChatModel.Replies, message: ChatMessage, conversation: ChatConversation?, me: String,
                         people: [String: ChatPerson]) -> some View {
        let shown = thread.replies
        let from = newFrom ?? (thread.following ? thread.readTo : .max)
        let firstNew = shown.first { $0.id > from && $0.author != me }?.id
        let writable = conversation?.canReach == true, changeable = conversation?.canChangeOwn == true
        let count = max(message.replies?.count ?? 0, thread.more ? 0 : shown.filter { !$0.deleted }.count)
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 0) {
                    row(message, together: false, people: people, me: me, writable: writable, changeable: changeable)
                    HStack {
                        VStack { Divider() }
                        Text(count == 0 ? "No replies yet" : count == 1 ? "1 reply" : "\(count) replies")
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(.secondary)
                        VStack { Divider() }
                    }
                    .padding(.horizontal)
                    .padding(.vertical, 10)
                    ForEach(Array(shown.enumerated()), id: \.element.id) { index, reply in
                        let before = index > 0 ? shown[index - 1] : nil
                        if reply.id == firstNew {
                            HStack {
                                Rectangle().fill(.red).frame(height: 1)
                                Text("New").font(.caption.weight(.semibold)).foregroundStyle(.red)
                            }
                            .padding(.horizontal)
                            .padding(.vertical, 4)
                            .id(Self.newLine)
                        }
                        let together = reply.id != firstNew && before.map {
                            $0.author == reply.author && !$0.deleted
                                && reply.createdAt.timeIntervalSince($0.createdAt) < Self.together
                        } ?? false
                        row(reply, together: together, people: people, me: me, writable: writable, changeable: changeable)
                            .id(reply.id)
                    }
                    if thread.more {
                        Button("Show Later Replies") { Task { await chat.laterReplies(parent) } }
                            .font(.subheadline)
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 12)
                    }
                }
                .padding(.bottom, 8)
            }
            .defaultScrollAnchor(.bottom)
            // A row that grows or shrinks once it's drawn, a picture or a GIF arriving, keeps what's below it where it
            // was, so the newest isn't pushed under the box for writing.
            .defaultScrollAnchor(.bottom, for: .sizeChanges)
            .onScrollGeometryChange(for: Bool.self) { scroll in
                scroll.visibleRect.maxY - scroll.contentInsets.bottom >= scroll.contentSize.height - 24
            } action: { _, atEnd in
                atNewest = atEnd
            }
            // Opened at the line above the first reply the person hadn't seen, if there is one, as a conversation is.
            .task {
                guard !positioned else { return }
                if newFrom == nil { newFrom = thread.following ? thread.readTo : .max }
                if firstNew != nil {
                    try? await Task.sleep(for: .milliseconds(50))
                    proxy.scrollTo(Self.newLine, anchor: .top)
                }
                try? await Task.sleep(for: .milliseconds(300))
                positioned = true
            }
            .onChange(of: shown.last?.id) { _, last in
                guard let last, atNewest || shown.last?.author == me else { return }
                withAnimation { proxy.scrollTo(last, anchor: .bottom) }
            }
            // Read as far as the newest reply once it's on screen, and no later replies are still to be shown.
            .onChange(of: positioned && atNewest && !thread.more && scenePhase == .active ? shown.last?.id : nil,
                      initial: true) { _, last in
                if let last { chat.readThread(parent, to: last) }
            }
        }
    }

    private func row(_ message: ChatMessage, together: Bool, people: [String: ChatPerson], me: String, writable: Bool,
                     changeable: Bool) -> some View {
        ChatMessageRow(message: message, author: people[message.author], people: people, me: me, together: together,
                       canReact: writable && !message.deleted, onThread: nil) { frame in
            chat.hold(ChatModel.Held(message: message, frame: frame, together: together, people: people, me: me,
                                       canReact: writable && !message.deleted,
                                       canChange: message.author == me && changeable && !message.deleted, onReply: nil,
                                       onEdit: { editing = message }))
        }
    }
}

/// The threads the person follows, the one with the newest reply first (docs/chat.md, Following a thread): where each is,
/// its message and its newest reply, in bold while it has replies they haven't seen.
struct ChatThreadsScreen: View {
    @Environment(ChatModel.self) private var chat

    var body: some View {
        let me = chat.me?.id ?? ""
        let people = chat.people
        Group {
            if let followed = chat.followed {
                List {
                    ForEach(followed.threads) { thread in
                        Button {
                            chat.path.append(.thread(conversation: thread.message.conversation, parent: thread.message.id))
                        } label: {
                            let conversation = chat.conversation(thread.message.conversation)
                            ChatFollowedRow(thread: thread, conversation: conversation, me: me, people: people,
                                            space: conversation.flatMap { chat.overview?.spaceName(of: $0) })
                        }
                        .buttonStyle(.plain)
                        .onAppear {
                            if thread.id == followed.threads.last?.id { Task { await chat.moreFollowed() } }
                        }
                    }
                }
                .listStyle(.plain)
                .overlay {
                    if followed.threads.isEmpty {
                        ContentUnavailableView("No Threads", systemImage: "bubble.left.and.text.bubble.right",
                                               description: Text("Threads you start, reply in or are mentioned in show here."))
                    }
                }
                .refreshable { await chat.loadFollowed() }
            } else if let failure = chat.followedFailure {
                ContentUnavailableView {
                    Label("Can’t Show Threads", systemImage: "bubble.left.and.exclamationmark.bubble.right")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await chat.loadFollowed() } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle("Threads")
        .navigationBarTitleDisplayMode(.inline)
        .task { await chat.loadFollowed() }
    }
}

/// One thread followed: its conversation, its message, its newest reply, and how many of its replies are new.
struct ChatFollowedRow: View {
    let thread: ChatFollowed
    let conversation: ChatConversation?
    let me: String
    let people: [String: ChatPerson]
    var space: String?

    var body: some View {
        let unread = thread.message.replies?.unread ?? 0
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                Text(conversation.map { $0.isChannel ? "#\($0.title(me: me, people: people))" : $0.title(me: me, people: people) }
                     ?? "A conversation")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.secondary)
                if let space { Text(space).font(.subheadline).foregroundStyle(.secondary).lineLimit(1) }
                Spacer()
                Text(ChatTime.list(thread.latest.createdAt)).font(.caption).foregroundStyle(.secondary)
                if unread > 0 {
                    Text(unread, format: .number)
                        .font(.caption.weight(.bold))
                        .foregroundStyle(.white)
                        .frame(minWidth: 20, minHeight: 20)
                        .background(.tint, in: .capsule)
                }
            }
            said(thread.message, bold: false)
            said(thread.latest, bold: unread > 0)
                .padding(.leading, 16)
            let count = thread.message.replies?.count ?? 0
            Text(count == 1 ? "1 reply" : "\(count) replies").font(.caption).foregroundStyle(.secondary).padding(.leading, 46)
        }
        .padding(.vertical, 4)
        .contentShape(.rect)
    }

    private func said(_ message: ChatMessage, bold: Bool) -> some View {
        HStack(alignment: .top, spacing: 8) {
            ChatAvatar(person: people[message.author], size: 22)
            (Text(people[message.author]?.name ?? "Somebody").bold() + Text(" ") + Text(excerpt(message)))
                .font(.subheadline.weight(bold ? .semibold : .regular))
                .lineLimit(2)
        }
    }

    private func excerpt(_ message: ChatMessage) -> String {
        if message.deleted { return "Message deleted" }
        if message.gif != nil { return "GIF" }
        if !message.body.isEmpty { return ChatMarkup.plain(message.body, people: people) }
        return message.attachments.count == 1 ? "1 file" : "\(message.attachments.count) files"
    }
}
