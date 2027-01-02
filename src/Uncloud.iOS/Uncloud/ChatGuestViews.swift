import SwiftUI
import UncloudKit

/// What's in place of writing in direct messages with a guest (docs/chat.md, Direct messages with guests): a request to
/// answer, or why nothing can be sent.
struct ChatDirectBar: View {
    let conversation: ChatConversation
    @Environment(ChatModel.self) private var chat
    @State private var busy = false

    var body: some View {
        let other = conversation.other(than: chat.me?.id ?? "").flatMap { chat.people[$0] }
        let name = other?.name ?? "Somebody"
        Group {
            switch conversation.state {
            case ChatDirectState.request:
                VStack(spacing: 12) {
                    Text("\(name) wants to message you").font(.headline).multilineTextAlignment(.center)
                    HStack(spacing: 8) {
                        if let other {
                            Button(role: .destructive) { act { await chat.block(other, true) } } label: { wide("Block") }
                                .foregroundStyle(.red)
                        }
                        Button { act { await chat.answer(conversation.id, accept: false) } } label: { wide("Delete") }
                        Button { act { await chat.answer(conversation.id, accept: true) } } label: { wide("Accept") }
                            .buttonStyle(.borderedProminent)
                    }
                    .disabled(busy)
                }
            case ChatDirectState.blocked:
                HStack {
                    Text("You blocked \(name).").foregroundStyle(.secondary)
                    Spacer()
                    if let other {
                        Button("Unblock") { act { await chat.block(other, false) } }.disabled(busy)
                    }
                }
            case ChatDirectState.waiting:
                line("You can write more once \(name) accepts.")
            default:
                line("You can’t message \(name) any more.")
            }
        }
        .buttonStyle(.bordered)
        .controlSize(.large)
        .frame(maxWidth: .infinity)
        .padding()
        .background(.bar)
    }

    private func wide(_ words: LocalizedStringKey) -> some View {
        Text(words).fontWeight(.semibold).lineLimit(1).minimumScaleFactor(0.8).frame(maxWidth: .infinity)
    }

    private func line(_ words: String) -> some View {
        Text(words).foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth: .infinity)
    }

    private func act(_ work: @escaping () async -> Void) {
        guard !busy else { return }
        busy = true
        Task {
            await work()
            busy = false
        }
    }
}

/// Somebody's picture on a message, which opens a menu to write to them or block them, where either can be done.
struct ChatPersonMenu<Picture: View>: View {
    let person: ChatPerson
    /// The conversation it's in, by id: there's no writing to somebody from the messages with them.
    let conversation: String
    @ViewBuilder let picture: Picture
    @Environment(ChatModel.self) private var chat

    var body: some View {
        let between = chat.me.flatMap { chat.conversation(conversation)?.other(than: $0.id) }
        let writes = between == nil && chat.overview?.canWrite(to: person) == true
        let blocks = chat.overview?.canBlock(person) == true
        if writes || blocks {
            let blocked = chat.overview?.hasBlocked(person) == true
            Menu {
                if writes {
                    Button("Message", systemImage: "square.and.pencil") { Task { await chat.message(person) } }
                }
                if blocks {
                    Button(blocked ? "Unblock" : "Block", systemImage: blocked ? "hand.raised.slash" : "hand.raised",
                           role: blocked ? nil : .destructive) {
                        Task { await chat.block(person, !blocked) }
                    }
                }
            } label: {
                picture
            }
            .accessibilityLabel(person.name)
        } else {
            picture
        }
    }
}

/// Who's waiting to be let into a space (docs/chat.md, Spaces), for an administrator: what they said, and letting them in
/// or turning them away.
struct ChatRequestsScreen: View {
    @Environment(ChatModel.self) private var chat
    @State private var busy = false

    var body: some View {
        let spaces = chat.overview?.spacesAsked ?? []
        let read = spaces.filter { chat.requests[$0.id] != nil }
        // One that couldn't be read says so among those that could, or its requests would only seem not to be there.
        let shown = spaces.filter { chat.requests[$0.id] != nil || chat.requestsFailures[$0.id] != nil }
        Group {
            if spaces.isEmpty {
                ContentUnavailableView("Nobody’s Waiting", systemImage: "person.2")
            } else if !read.isEmpty {
                List {
                    ForEach(shown) { space in
                        Section {
                            ForEach(chat.requests[space.id] ?? []) { request in
                                row(request, in: space)
                            }
                            if let failure = chat.requestsFailures[space.id] {
                                VStack(alignment: .leading, spacing: 8) {
                                    Text(failure).foregroundStyle(.secondary)
                                    Button("Try Again") { Task { await chat.loadRequests() } }
                                        .buttonStyle(.bordered)
                                }
                            }
                        } header: {
                            header(space, named: spaces.count > 1)
                        }
                    }
                }
                .listStyle(.plain)
                .refreshable {
                    await chat.load()
                    await chat.loadRequests()
                }
            } else if let failure = shown.first.flatMap({ chat.requestsFailures[$0.id] }) {
                ContentUnavailableView {
                    Label("Can’t Show Requests", systemImage: "person.2")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await chat.loadRequests() } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle("Requests")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if spaces.count == 1 {
                ToolbarItem(placement: .principal) {
                    VStack(spacing: 0) {
                        Text("Requests").font(.headline)
                        Text(spaces[0].name).font(.caption).foregroundStyle(.secondary)
                    }
                    .lineLimit(1)
                }
            }
        }
        // Again with each change the list brings, which one request in place of another is too.
        .task(id: chat.overview?.cursor) { await chat.loadRequests() }
    }

    @ViewBuilder
    private func header(_ space: ChatSpace, named: Bool) -> some View {
        let question = space.question.flatMap { $0.isEmpty ? nil : $0 }
        if named || question != nil {
            VStack(alignment: .leading, spacing: 2) {
                if named { Text(space.name).font(.headline).foregroundStyle(.primary) }
                if let question { Text(question).font(.subheadline) }
            }
            .textCase(nil)
        }
    }

    private func row(_ request: ChatRequest, in space: ChatSpace) -> some View {
        HStack(alignment: .top, spacing: 12) {
            ChatAvatar(person: ChatPerson(id: request.id, name: request.name, guest: true), size: 44)
            VStack(alignment: .leading, spacing: 10) {
                VStack(alignment: .leading, spacing: 2) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(request.name).fontWeight(.semibold)
                        Spacer()
                        Text(ChatTime.list(request.askedAt)).font(.subheadline).foregroundStyle(.secondary)
                    }
                    if let answer = request.answer, !answer.isEmpty { Text(answer) }
                }
                HStack(spacing: 8) {
                    Button { answer(request, in: space, letIn: false) } label: { wide("Turn Away").foregroundStyle(Color.primary) }
                        .buttonStyle(.bordered)
                        .accessibilityLabel("Turn \(request.name) away")
                    Button { answer(request, in: space, letIn: true) } label: { wide("Let In") }
                        .buttonStyle(.borderedProminent)
                        .accessibilityLabel("Let \(request.name) in")
                }
                .controlSize(.large)
                .disabled(busy)
            }
        }
        .padding(.vertical, 6)
    }

    private func wide(_ words: LocalizedStringKey) -> some View {
        Text(words).fontWeight(.semibold).lineLimit(1).minimumScaleFactor(0.8).frame(maxWidth: .infinity)
    }

    private func answer(_ request: ChatRequest, in space: ChatSpace, letIn: Bool) {
        guard !busy else { return }
        busy = true
        Task {
            await chat.answer(request, in: space.id, letIn: letIn)
            busy = false
        }
    }
}

extension ChatConversation {
    /// Who direct messages between two are with; nil for anything else.
    func other(than me: String) -> String? {
        guard !isChannel, people.count == 2 else { return nil }
        return people.first { $0 != me }
    }

    /// What's said once it's closed: with nobody able to write in it, it isn't coming back.
    var closedNotice: String {
        state == ChatDirectState.blocked || state == ChatDirectState.ended ? "Closed." : "Closed. It’ll come back when someone writes in it."
    }
}
