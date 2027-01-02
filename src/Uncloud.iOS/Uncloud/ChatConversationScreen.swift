import AVFoundation
import PhotosUI
import SwiftUI
import UniformTypeIdentifiers
import UncloudKit

/// One conversation (docs/chat.md, The iPhone app): oldest at the top and newest at the bottom, each person's messages
/// together, the day between days, and a line where the person had read to, as the web app draws it.
struct ChatConversationScreen: View {
    let id: String
    @Environment(ChatModel.self) private var chat
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @State private var showingDetails = false
    @State private var editing: ChatMessage?
    /// Where the person had read to when they opened it, for the line above what's new.
    @State private var newFrom: Int64?
    /// Whether the newest message is on screen: what's read, and what's followed as more come.
    @State private var atNewest = false
    /// Placed where it opens, at the line above what's new or at the newest; nothing's read before that.
    @State private var positioned = false

    /// The line above what's new, to open at.
    private static let newLine = "new-line"

    /// Messages by the same person this close together are drawn as one, with their name once.
    private static let together: TimeInterval = 5 * 60

    var body: some View {
        let conversation = chat.conversation(id)
        let thread = chat.threads[id]
        let me = chat.me?.id ?? ""
        let people = chat.people
        Group {
            if let thread, thread.loaded {
                messages(thread, conversation: conversation, me: me, people: people)
            } else if let failure = thread?.failure {
                ContentUnavailableView {
                    Label("Can’t Show This Conversation", systemImage: "bubble.left.and.exclamationmark.bubble.right")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await chat.open(id) } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle(conversation.map { title($0, me: me, people: people) } ?? "")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if let conversation, let space = chat.overview?.spaceName(of: conversation) {
                ToolbarItem(placement: .principal) {
                    VStack(spacing: 0) {
                        Text(title(conversation, me: me, people: people)).font(.headline)
                        Text(space).font(.caption).foregroundStyle(.secondary)
                    }
                    .lineLimit(1)
                }
            }
            if let calls = model.calls, let conversation, conversation.canReach {
                ToolbarItem(placement: .topBarTrailing) {
                    let on = conversation.call ?? 0
                    let mine = calls.isOn(.chat(id))
                    let title = title(conversation, me: me, people: people)
                    if on > 0 || mine {
                        Button { calls.open(.chat(id), title: title) } label: {
                            // Not a label, of which a toolbar shows the picture only.
                            HStack(spacing: 5) {
                                Image(systemName: "video.fill")
                                Text(mine ? "Return" : "Join · \(on)")
                            }
                            .font(.subheadline.weight(.semibold))
                        }
                        .buttonStyle(.borderedProminent)
                        .buttonBorderShape(.capsule)
                        .accessibilityLabel(mine ? "Return to call" : "Join call, \(on) on it")
                    } else {
                        Button("Start a Call", systemImage: "video") { calls.open(.chat(id), title: title) }
                    }
                }
            }
            ToolbarItem(placement: .topBarTrailing) {
                Button("Details", systemImage: "info.circle") { showingDetails = true }
                    .disabled(conversation == nil)
            }
        }
        .safeAreaInset(edge: .bottom) {
            if let conversation {
                if conversation.archived {
                    Text("This channel is archived, so it’s read-only.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity)
                        .padding()
                        .background(.bar)
                } else if !conversation.joined {
                    Button {
                        Task { await chat.act("You joined #\(conversation.name ?? "")") { try await $0.joinChannel(conversation.id) } }
                    } label: {
                        Text("Join #\(conversation.name ?? "channel")").frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.borderedProminent)
                    .padding()
                    .background(.bar)
                } else if conversation.canWrite || editing != nil {
                    ChatComposer(conversation: conversation, editing: $editing)
                } else {
                    ChatDirectBar(conversation: conversation)
                }
            }
        }
        .sheet(isPresented: $showingDetails) {
            if let conversation { ChatDetailsSheet(conversation: conversation) }
        }
        .task {
            newFrom = conversation?.readTo
            await chat.open(id)
        }
    }

    private func title(_ conversation: ChatConversation, me: String, people: [String: ChatPerson]) -> String {
        let name = conversation.title(me: me, people: people)
        return conversation.isChannel ? "#\(name)" : name
    }

    @ViewBuilder
    private func messages(_ thread: ChatModel.Thread, conversation: ChatConversation?, me: String,
                          people: [String: ChatPerson]) -> some View {
        let shown = thread.messages
        let firstNew = shown.first { $0.id > (newFrom ?? .max) && $0.author != me }?.id
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 0) {
                    if thread.more {
                        Button(thread.loadingEarlier ? "Loading…" : "Show Earlier") {
                            let first = shown.first?.id
                            Task {
                                await chat.earlier(id)
                                if let first { proxy.scrollTo(first, anchor: .top) }
                            }
                        }
                        .font(.subheadline)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 12)
                        .disabled(thread.loadingEarlier)
                    } else if let conversation, shown.count < 50 {
                        Text(conversation.isChannel
                             ? "This is the start of #\(conversation.name ?? "")."
                             : "This is the start of your messages.")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 16)
                    }
                    ForEach(Array(shown.enumerated()), id: \.element.id) { index, message in
                        let before = index > 0 ? shown[index - 1] : nil
                        let newDay = before.map { !Calendar.current.isDate($0.createdAt, inSameDayAs: message.createdAt) } ?? true
                        if newDay {
                            Text(ChatTime.day(message.createdAt))
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(.secondary)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 8)
                        }
                        if message.id == firstNew {
                            HStack {
                                Rectangle().fill(.red).frame(height: 1)
                                Text("New").font(.caption.weight(.semibold)).foregroundStyle(.red)
                            }
                            .padding(.horizontal)
                            .padding(.vertical, 4)
                            .id(Self.newLine)
                        }
                        let together = !newDay && message.id != firstNew && before.map {
                            $0.author == message.author && !$0.deleted && $0.call != true
                                && message.createdAt.timeIntervalSince($0.createdAt) < Self.together
                        } ?? false
                        let writable = conversation?.canReach == true
                        let open = { chat.path.append(.thread(conversation: id, parent: message.threadId)) }
                        if message.isCallLine {
                            Label("\(people[message.author]?.name ?? "Somebody") started a call · \(message.createdAt.formatted(date: .omitted, time: .shortened))", systemImage: "video")
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                                .frame(maxWidth: .infinity)
                                .padding(.horizontal)
                                .padding(.vertical, 10)
                                .id(message.id)
                        } else {
                            ChatMessageRow(message: message, author: people[message.author], people: people, me: me,
                                           together: together, canReact: writable && !message.deleted, onThread: open) { frame in
                                chat.hold(ChatModel.Held(message: message, frame: frame, together: together, people: people, me: me,
                                                           canReact: writable && !message.deleted,
                                                           canChange: message.author == me && conversation?.canChangeOwn == true && !message.deleted,
                                                           onReply: writable || message.replies != nil ? open : nil,
                                                           onEdit: { editing = message }))
                            }
                            .id(message.id)
                        }
                    }
                }
                .padding(.bottom, 8)
            }
            .defaultScrollAnchor(.bottom)
            // A row that grows or shrinks once it's drawn, a picture or a GIF arriving, keeps what's below it where it
            // was, so the newest isn't pushed under the box for writing.
            .defaultScrollAnchor(.bottom, for: .sizeChanges)
            // Whether it's scrolled to the end, where the newest is: from where the scroll view is, not from which rows
            // are drawn, since a lazy stack keeps those just past the edge drawn too, and those under the composer and
            // tab bar, which the scroll view runs beneath, aren't seen.
            .onScrollGeometryChange(for: Bool.self) { scroll in
                scroll.visibleRect.maxY - scroll.contentInsets.bottom >= scroll.contentSize.height - 24
            } action: { _, atEnd in
                atNewest = atEnd
            }
            // Opened with something new, as the web does: at the line above it, so it's seen from the start, rather
            // than at the newest with everything before it counted as read.
            .task {
                guard !positioned else { return }
                if newFrom == nil { newFrom = conversation?.readTo }
                let from = newFrom ?? .max
                if shown.contains(where: { $0.id > from && $0.author != me }) {
                    // A moment for the line to be drawn, then there.
                    try? await Task.sleep(for: .milliseconds(50))
                    proxy.scrollTo(Self.newLine, anchor: .top)
                }
                try? await Task.sleep(for: .milliseconds(300))
                positioned = true
            }
            // More coming: followed only while the newest is in view, or when it's what the person sent. Scrolled up to
            // read back, they stay where they are.
            .onChange(of: shown.last?.id) { _, last in
                guard let last, atNewest || shown.last?.author == me else { return }
                withAnimation { proxy.scrollTo(last, anchor: .bottom) }
            }
            // Read as far as the newest once it's on screen, and only then.
            .onChange(of: positioned && atNewest && scenePhase == .active ? shown.last?.id : nil, initial: true) { _, last in
                if let last { chat.read(id, to: last) }
            }
        }
    }
}

/// One message: who and when, unless it's with the one before; what it answers, for a reply in the conversation too;
/// what it says, the GIF it is, or what came with it; its reactions; and, in the conversation, its thread. Touching and
/// holding it shows its reactions and what can be done with it (docs/chat.md, The iPhone app).
struct ChatMessageRow: View {
    let message: ChatMessage
    let author: ChatPerson?
    let people: [String: ChatPerson]
    let me: String
    let together: Bool
    /// Whether the person can react here: in it, and not archived.
    var canReact = false
    /// Opens its thread; nil in a thread, where replies have none of their own.
    var onThread: (() -> Void)?
    /// Held down, with where it is on screen; nil where it's only shown.
    var onHold: ((CGRect) -> Void)?
    @State private var frame: CGRect = .zero

    /// The room above a message, and above one with the one before.
    static let space: CGFloat = 10
    static let togetherSpace: CGFloat = 2

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            if together {
                Color.clear.frame(width: 36, height: 1)
            } else if let author, onHold != nil {
                ChatPersonMenu(person: author, conversation: message.conversation) { ChatAvatar(person: author, size: 36) }
            } else {
                ChatAvatar(person: author, size: 36)
            }
            VStack(alignment: .leading, spacing: 4) {
                if !together {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        Text(author?.name ?? "Somebody").font(.subheadline.weight(.semibold))
                        if author?.guest == true { GuestTag() }
                        if let author, !author.active, !author.guest {
                            Text("no longer here").font(.caption).foregroundStyle(.secondary)
                        }
                        Text(message.createdAt.formatted(date: .omitted, time: .shortened))
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                if message.isShownReply, let answers = message.answers, let onThread {
                    Button(action: onThread) {
                        HStack(spacing: 4) {
                            Image(systemName: "arrowshape.turn.up.left")
                            Text("Replied to a thread:")
                            Text(answers.text.isEmpty
                                 ? (answers.attachments > 0 ? "a file" : "a deleted message")
                                 : ChatMarkup.plain(answers.text, people: people))
                                .lineLimit(1)
                        }
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                }
                if message.deleted {
                    Text("This message was deleted.").italic().foregroundStyle(.secondary)
                } else {
                    if !message.body.isEmpty {
                        ChatTextView(markup: message.body, people: people, me: me, selectable: onHold == nil)
                    }
                    if let gif = message.gif { ChatGifView(gif: gif) }
                    ForEach(message.attachments) { attachment in
                        ChatAttachmentView(attachment: attachment)
                    }
                    if message.editedAt != nil {
                        Text("(edited)").font(.caption2).foregroundStyle(.secondary)
                    }
                    ChatReactionsView(message: message, people: people, me: me, canReact: canReact)
                }
                if let replies = message.replies, let onThread {
                    ChatRepliesLine(replies: replies, people: people, onOpen: onThread)
                        .padding(.top, 2)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.horizontal)
        .padding(.top, together ? Self.togetherSpace : Self.space)
        .contentShape(.rect)
        .onGeometryChange(for: CGRect.self) { $0.frame(in: .global) } action: { frame = $0 }
        .onLongPressGesture(minimumDuration: 0.35) {
            // A deleted message has nothing that can be done with it: the host refuses a reaction on one.
            guard !message.deleted, let onHold else { return }
            onHold(frame)
        }
    }
}

struct GuestTag: View {
    var body: some View {
        Text("Guest")
            .font(.caption2.weight(.semibold))
            .foregroundStyle(.orange)
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(.orange.opacity(0.15), in: .rect(cornerRadius: 4))
    }
}

/// A message's text with the little formatting chat allows, drawn as the web app draws it.
struct ChatTextView: View {
    let markup: String
    let people: [String: ChatPerson]
    let me: String
    /// Whether its text can be picked out to copy: not where touching and holding the message does something else.
    var selectable = true

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            ForEach(Array(ChatMarkup.blocks(markup).enumerated()), id: \.offset) { _, block in
                switch block {
                case .paragraph(let lines):
                    Text(text(lines))
                case .quote(let lines):
                    HStack(alignment: .top, spacing: 8) {
                        RoundedRectangle(cornerRadius: 1.5).fill(.quaternary).frame(width: 3)
                        Text(text(lines)).foregroundStyle(.secondary)
                    }
                    .fixedSize(horizontal: false, vertical: true)
                case .code(let code):
                    ScrollView(.horizontal, showsIndicators: false) {
                        Text(code).font(.system(.callout, design: .monospaced)).padding(8)
                    }
                    .background(Color(.secondarySystemFill), in: .rect(cornerRadius: 6))
                }
            }
        }
        .modifier(Selectable(on: selectable))
    }

    private struct Selectable: ViewModifier {
        let on: Bool
        func body(content: Content) -> some View {
            if on { content.textSelection(.enabled) } else { content }
        }
    }

    private func text(_ lines: [[ChatSpan]]) -> AttributedString {
        var result = AttributedString()
        for (index, line) in lines.enumerated() {
            if index > 0 { result += AttributedString("\n") }
            result += attributed(line)
        }
        return result
    }

    private func attributed(_ spans: [ChatSpan]) -> AttributedString {
        var result = AttributedString()
        for span in spans {
            switch span {
            case .text(let text):
                result += AttributedString(text)
            case .bold(let inner):
                var part = attributed(inner)
                part.inlinePresentationIntent = .stronglyEmphasized
                result += part
            case .italic(let inner):
                var part = attributed(inner)
                part.inlinePresentationIntent = .emphasized
                result += part
            case .code(let code):
                var part = AttributedString(code)
                part.font = .system(.body, design: .monospaced)
                part.backgroundColor = Color(.secondarySystemFill)
                result += part
            case .mention(let id):
                var part = AttributedString("@\(people[id]?.name ?? "somebody")")
                part.foregroundColor = .accentColor
                part.inlinePresentationIntent = .stronglyEmphasized
                if id == me { part.backgroundColor = Color.accentColor.opacity(0.15) }
                result += part
            case .link(let address):
                var part = AttributedString(address)
                part.link = URL(string: address)
                result += part
            }
        }
        return result
    }
}

/// A file that came with a message: a picture shown in place, anything else as a card. Either opens in Quick Look.
struct ChatAttachmentView: View {
    let attachment: ChatAttachment
    @Environment(ChatModel.self) private var chat
    @State private var picture: UIImage?

    var body: some View {
        Button { chat.open(attachment) } label: {
            if attachment.kind == "image", let picture {
                Image(uiImage: picture)
                    .resizable()
                    .scaledToFit()
                    .frame(maxWidth: 260, maxHeight: 260, alignment: .leading)
                    .clipShape(.rect(cornerRadius: 10))
            } else if attachment.kind == "image" {
                RoundedRectangle(cornerRadius: 10)
                    .fill(Color(.secondarySystemFill))
                    .frame(width: 200, height: 140)
                    .overlay { ProgressView() }
            } else {
                HStack(spacing: 10) {
                    Image(systemName: icon).font(.title2).foregroundStyle(.secondary)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(attachment.name).font(.subheadline.weight(.medium)).lineLimit(1).truncationMode(.middle)
                        Text(attachment.size.formatted(.byteCount(style: .file))).font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer(minLength: 0)
                }
                .padding(10)
                .frame(maxWidth: 280)
                .background(Color(.secondarySystemFill), in: .rect(cornerRadius: 10))
                .foregroundStyle(.primary)
            }
        }
        .buttonStyle(.plain)
        .accessibilityLabel("Open \(attachment.name)")
        .task(id: attachment.id) {
            if attachment.kind == "image", picture == nil { picture = await chat.picture(attachment) }
        }
    }

    private var icon: String {
        switch attachment.kind {
        case "video": "film"
        case "audio": "waveform"
        case "pdf": "doc.richtext"
        case "text": "doc.text"
        default: "doc"
        }
    }
}

// MARK: Writing

/// Where a message is written: text, @ to mention somebody in the conversation, and pictures or files, each sent to the
/// host as it's added so sending waits only for what's still on its way. Editing a message of the person's own happens
/// here too.
struct ChatComposer: View {
    let conversation: ChatConversation
    /// For a reply, the message whose thread it's in.
    var thread: Int64? = nil
    @Binding var editing: ChatMessage?
    @Environment(ChatModel.self) private var chat
    /// A reply sent to the conversation too.
    @State private var alsoShown = false
    @State private var choosingGif = false
    @State private var text = ""
    @State private var chosen: [ChatChosen] = []
    @State private var waiting: [Waiting] = []
    @State private var sending = false
    @State private var picked: [PhotosPickerItem] = []
    @State private var choosingFiles = false
    @State private var choosingPhotos = false
    /// Set while text is changed here, so what's chosen isn't moved for it twice.
    @State private var inserting = false
    /// Where the caret is, for an @ typed before it, as the web app asks: nil when nothing's said, taken as the end.
    @State private var selection: TextSelection?
    /// Emoji by name, once they're read.
    @State private var emoji: ChatEmojiNames?
    @State private var emojiTyping = ChatEmojiNames.Typing()
    @FocusState private var focused: Bool

    struct Waiting: Identifiable {
        let id = UUID()
        let name: String
        var upload: ChatUpload?
        var problem: String?
    }

    var body: some View {
        VStack(spacing: 6) {
            if editing != nil {
                HStack {
                    Label("Editing your message", systemImage: "pencil").font(.footnote).foregroundStyle(.secondary)
                    Spacer()
                    Button("Cancel") { stopEditing() }.font(.footnote)
                }
                .padding(.horizontal)
            }
            if !suggestions.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(suggestions) { person in
                            Button { choose(person) } label: {
                                HStack(spacing: 6) {
                                    ChatAvatar(person: person, size: 22)
                                    Text(person.name).font(.subheadline)
                                }
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .background(Color(.secondarySystemFill), in: .capsule)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.horizontal)
                }
            }
            if !suggestedEmoji.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(suggestedEmoji) { found in
                            Button { choose(found) } label: {
                                HStack(spacing: 6) {
                                    Text(found.emoji).font(.title3)
                                    Text(":\(found.name):").font(.subheadline)
                                }
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .background(Color(.secondarySystemFill), in: .capsule)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.horizontal)
                }
            }
            if !waiting.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(waiting) { item in
                            HStack(spacing: 6) {
                                if item.upload == nil && item.problem == nil {
                                    ProgressView().controlSize(.mini)
                                } else if item.problem != nil {
                                    Image(systemName: "exclamationmark.triangle").foregroundStyle(.orange)
                                } else {
                                    Image(systemName: "doc").foregroundStyle(.secondary)
                                }
                                Text(item.problem ?? item.name).font(.caption).lineLimit(1).frame(maxWidth: 160)
                                Button("Remove \(item.name)", systemImage: "xmark.circle.fill") {
                                    waiting.removeAll { $0.id == item.id }
                                }
                                .labelStyle(.iconOnly)
                                .foregroundStyle(.secondary)
                            }
                            .padding(.horizontal, 10)
                            .padding(.vertical, 6)
                            .background(Color(.secondarySystemFill), in: .capsule)
                        }
                    }
                    .padding(.horizontal)
                }
            }
            HStack(alignment: .bottom, spacing: 8) {
                if editing == nil {
                    Menu {
                        // Opened from here rather than put in the menu itself, which closes before it can show.
                        Button("Photos", systemImage: "photo.on.rectangle") { choosingPhotos = true }
                        Button("Files", systemImage: "folder") { choosingFiles = true }
                        if chat.gifs != nil {
                            Button("GIF", systemImage: "play.rectangle.on.rectangle") { choosingGif = true }
                        }
                    } label: {
                        Image(systemName: "plus.circle.fill")
                            .font(.title2)
                            .foregroundStyle(.secondary)
                            .frame(width: 36, height: 36)
                    }
                    .accessibilityLabel("Attach")
                }
                TextField(placeholder, text: $text, selection: $selection, axis: .vertical)
                    .lineLimit(1...6)
                    .focused($focused)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                    .background(Color(.secondarySystemBackground), in: .rect(cornerRadius: 18))
                Button { Task { await send() } } label: {
                    Image(systemName: editing == nil ? "arrow.up.circle.fill" : "checkmark.circle.fill")
                        .font(.title)
                        .frame(width: 36, height: 36)
                }
                .disabled(!canSend)
                .accessibilityLabel(editing == nil ? "Send" : "Save")
            }
            .padding(.horizontal)
            if thread != nil, editing == nil {
                Button { alsoShown.toggle() } label: {
                    Label(conversation.isChannel ? "Also send to #\(conversation.name ?? "")" : "Also send to the conversation",
                          systemImage: alsoShown ? "checkmark.square.fill" : "square")
                        .font(.footnote)
                        .foregroundStyle(alsoShown ? Color.accentColor : .secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .buttonStyle(.plain)
                .padding(.horizontal)
            }
        }
        .padding(.vertical, 8)
        .background(.bar)
        .onAppear {
            let draft = chat.drafts[draftKey] ?? ChatModel.Draft()
            text = draft.text
            chosen = draft.chosen
            // Shown only to edit, where nothing new can be written: once it's on screen, as when it was there already.
            if let editing { Task { startEditing(editing, keepingDraft: false) } }
        }
        .onDisappear {
            if editing == nil { chat.drafts[draftKey] = ChatModel.Draft(text: text, chosen: chosen) }
        }
        .sheet(isPresented: $choosingGif) {
            if let settings = chat.gifs {
                ChatGifSheet(settings: settings) { gif in
                    Task {
                        if await chat.send("", attachments: [], gif: gif, thread: thread, shown: alsoShown, in: conversation.id) {
                            alsoShown = false
                        }
                    }
                }
            }
        }
        // Each message chosen to edit puts its own text here, one straight after another included. The draft that was
        // being written is kept from before the first, to come back to when editing's done.
        .onChange(of: editing?.id) { old, _ in
            guard let editing else { return }
            startEditing(editing, keepingDraft: old == nil)
        }
        .onChange(of: text) { old, new in
            if inserting { inserting = false } else { chosen = ChatMentions.keep(chosen, from: old, to: new) }
        }
        // An emoji's name typed out, :wave:, is that emoji. It's changed in the field itself, as the keyboard's own
        // corrections are, and before the next key: changing `text` instead loses what's typed until the field catches up.
        .onReceive(NotificationCenter.default.publisher(for: UITextView.textDidChangeNotification)) { typed in
            guard focused, let field = typed.object as? UITextView, field.isFirstResponder else { return }
            emoji?.replaceName(in: field, typing: &emojiTyping)
        }
        .task { emoji = await ChatEmojiNames.load() }
        .onChange(of: picked) { _, items in
            guard !items.isEmpty else { return }
            picked = []
            for item in items { add(item) }
        }
        .photosPicker(isPresented: $choosingPhotos, selection: $picked, maxSelectionCount: 10,
                      matching: .any(of: [.images, .videos]))
        .fileImporter(isPresented: $choosingFiles, allowedContentTypes: [.item], allowsMultipleSelection: true) { result in
            guard case .success(let urls) = result else { return }
            for url in urls { add(url) }
        }
    }

    private var placeholder: String {
        if thread != nil { return "Reply" }
        return conversation.isChannel ? "Message #\(conversation.name ?? "")" : "Message"
    }

    /// Where what's being written is kept while it's away: the conversation's, or each thread's own.
    private var draftKey: String { thread.map { "\(conversation.id)/\($0)" } ?? conversation.id }

    private var uploading: Bool { waiting.contains { $0.upload == nil && $0.problem == nil } }
    private var ready: [ChatUpload] { waiting.compactMap(\.upload) }

    private var canSend: Bool {
        !sending && !uploading && (!text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || (editing == nil && !ready.isEmpty))
    }

    /// How far into the text the caret is, in characters: where the selection starts, or the end. The selection can be
    /// a step ahead of the text or behind it while it changes, so its position is only compared with the text's own,
    /// never used to look into the text, which stops the app when it's past the end.
    private var caret: Int {
        guard case .selection(let range)? = selection?.indices else { return text.count }
        return text.indices.prefix { $0 < range.lowerBound }.count
    }

    /// The people in it who could be mentioned, for what's typed after an @ just before the caret, wherever that is.
    private var suggestions: [ChatPerson] {
        guard let asking = ChatMentions.asking(in: String(text.prefix(caret))) else { return [] }
        let people = chat.people
        let candidates = conversation.everyone
            ? chat.others
            : conversation.people.compactMap { people[$0] }.filter { $0.active && $0.id != chat.me?.id }
        return ChatMentions.suggestions(for: asking.query, among: candidates)
    }

    /// The emoji called what's typed after a : just before the caret.
    private var suggestedEmoji: [ChatEmojiNames.Found] {
        guard let emoji, let asking = ChatEmojiNames.asking(in: String(text.prefix(caret))) else { return [] }
        return emoji.suggestions(for: asking.query)
    }

    private func choose(_ person: ChatPerson) {
        let caret = caret
        guard let asking = ChatMentions.asking(in: String(text.prefix(caret))) else { return }
        insert("@\(person.name) ", from: asking.at, to: caret)
        chosen.append(ChatChosen(at: asking.at, name: person.name, id: person.id))
    }

    private func choose(_ found: ChatEmojiNames.Found) {
        let caret = caret
        guard let asking = ChatEmojiNames.asking(in: String(text.prefix(caret))) else { return }
        insert("\(found.emoji) ", from: asking.at, to: caret)
    }

    /// What was typed to ask, up to the caret, gives way to what's inserted, and the caret goes on after it; what was
    /// after the caret stays.
    private func insert(_ inserted: String, from start: Int, to caret: Int) {
        let beforeCaret = String(text.prefix(start)) + inserted
        let next = beforeCaret + String(text.dropFirst(caret))
        // Joining the strings can merge characters on either side of the insertion.
        let boundary = String.Index(utf16Offset: beforeCaret.utf16.count, in: next)
        let insertionPoint = next.indices.first { $0 >= boundary } ?? next.endIndex
        chosen = ChatMentions.keep(chosen, from: text, to: next)
        inserting = true
        text = next
        selection = TextSelection(insertionPoint: insertionPoint)
    }

    private func startEditing(_ message: ChatMessage, keepingDraft: Bool) {
        let (written, mentions) = ChatMentions.names(message.body, people: chat.people)
        if keepingDraft { chat.drafts[draftKey] = ChatModel.Draft(text: text, chosen: chosen) }
        inserting = true
        text = written
        chosen = mentions
        selection = TextSelection(insertionPoint: written.endIndex)
        focused = true
    }

    private func stopEditing() {
        editing = nil
        let draft = chat.drafts[draftKey] ?? ChatModel.Draft()
        inserting = true
        text = draft.text
        chosen = draft.chosen
        selection = nil
    }

    private func send() async {
        guard canSend else { return }
        sending = true
        defer { sending = false }
        let body = ChatMentions.body(text, chosen: chosen).trimmingCharacters(in: .whitespacesAndNewlines)
        if let editing {
            if await chat.edit(editing, body: body) { stopEditing() }
            return
        }
        let files = ready
        let sentText = text
        if await chat.send(body, attachments: files.map(\.id), thread: thread, shown: alsoShown, in: conversation.id) {
            alsoShown = false
            // Only what was sent goes: anything typed while it was on its way stays, to send next.
            let now = text
            let left = now == sentText ? "" : now.hasPrefix(sentText)
                ? String(now.dropFirst(sentText.count).drop(while: \.isWhitespace)) : now
            let gone = now.count - left.count
            chosen = chosen.compactMap { $0.at >= gone ? ChatChosen(at: $0.at - gone, name: $0.name, id: $0.id) : nil }
            if left != now {
                inserting = true
                text = left
                selection = nil
            }
            waiting.removeAll { item in files.contains { $0.id == item.upload?.id } }
            chat.drafts[draftKey] = left.isEmpty ? nil : ChatModel.Draft(text: left, chosen: chosen)
        }
    }

    // MARK: Attaching

    private func add(_ item: PhotosPickerItem) {
        let video = item.supportedContentTypes.contains { $0.conforms(to: .movie) }
        let type = item.supportedContentTypes.first
        let name = video ? "Video.\(type?.preferredFilenameExtension ?? "mov")" : "Photo.jpg"
        upload(named: name) {
            guard let data = try await item.loadTransferable(type: Data.self) else { throw Refusal("That couldn’t be read.") }
            if video { return try await Self.withoutLocation(data, type: type) }
            // Pictures go as JPEG, which every browser shows; a phone's own HEIC isn't. Drawn again, it keeps nothing of
            // where it was taken, either.
            if let image = UIImage(data: data), let jpeg = image.jpegData(compressionQuality: 0.85) { return jpeg }
            return data
        }
    }

    /// A video as it's sent: as it was, not encoded again, but without where it was filmed or anything else that says
    /// who took it, as a picture drawn again into JPEG has none.
    nonisolated private static func withoutLocation(_ data: Data, type: UTType?) async throws -> Data {
        let folder = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString, directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let original = folder.appending(path: "original.\(type?.preferredFilenameExtension ?? "mov")")
        let kept = folder.appending(path: "kept.\(type?.preferredFilenameExtension ?? "mov")")
        try data.write(to: original)
        guard let export = AVAssetExportSession(asset: AVURLAsset(url: original), presetName: AVAssetExportPresetPassthrough)
        else { throw Refusal("That video couldn’t be read.") }
        export.metadataItemFilter = .forSharing()
        let wanted = AVFileType((type ?? .quickTimeMovie).identifier)
        try await export.export(to: kept, as: export.supportedFileTypes.contains(wanted) ? wanted : .mov)
        return try Data(contentsOf: kept)
    }

    private func add(_ url: URL) {
        upload(named: url.lastPathComponent) {
            let allowed = url.startAccessingSecurityScopedResource()
            defer { if allowed { url.stopAccessingSecurityScopedResource() } }
            return try Data(contentsOf: url)
        }
    }

    private func upload(named name: String, _ read: @escaping @MainActor () async throws -> Data) {
        let item = Waiting(name: name)
        waiting.append(item)
        Task {
            do {
                let data = try await read()
                let upload = try await chat.upload(data, name: name)
                if let index = waiting.firstIndex(where: { $0.id == item.id }) { waiting[index].upload = upload }
            } catch {
                if let index = waiting.firstIndex(where: { $0.id == item.id }) { waiting[index].problem = ChatModel.words(error) }
            }
        }
    }
}

private extension ChatEmojiNames {
    /// Puts the emoji whose whole name has just been typed in place of its name, with the caret after it.
    @MainActor func replaceName(in field: UITextView, typing: inout Typing) {
        guard field.markedTextRange == nil, field.selectedRange.length == 0, field.undoManager?.isUndoing != true else { return }
        let before = (field.text as NSString).substring(to: field.selectedRange.location)
        guard let (emoji, name) = typing.changed(before, in: self),
              let caret = field.selectedTextRange?.start,
              let start = field.position(from: caret, offset: -name.utf16.count),
              let range = field.textRange(from: start, to: caret) else { return }
        field.replace(range, withText: emoji)
    }
}

// MARK: Details

/// A conversation's details: its name, what it's for and its tags, who's in it, adding people, and leaving, closing, archiving or
/// deleting.
struct ChatDetailsSheet: View {
    let conversation: ChatConversation
    @Environment(ChatModel.self) private var chat
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var topic = ""
    @State private var tags = ChatTagChoice([])
    @State private var savingDetails = false
    /// The added tags the host has said this of: whether they let in guests of channels this person isn't shown.
    @State private var asked: [String] = []
    @State private var unseen = false
    /// A tag being typed, which Save keeps as if Return had been pressed.
    @State private var typing = ""
    @State private var adding: Set<String> = []
    @State private var choosing = false
    @State private var confirmingLeave = false
    @State private var confirmingDelete = false
    /// Asked a second time, since it can't be undone and takes what everybody wrote.
    @State private var certainToDelete = false

    var body: some View {
        let people = chat.people
        let me = chat.me?.id ?? ""
        let current = chat.conversation(conversation.id) ?? conversation
        let inIt = current.everyone
            ? chat.others + (chat.me.map { [$0] } ?? [])
            : current.people.map { people[$0] ?? ChatPerson(id: $0, name: "Somebody who’s gone", active: false) }
        let changeable = current.isChannel && current.joined && !current.archived
        // A host from before tags says nothing of them, and #general, which has no guests, can't have any.
        // Nor can a channel in a space, which takes their place.
        let taggable = changeable && !current.everyone && current.tags != nil && current.space == nil
        let channels = ((chat.overview?.conversations ?? []) + (chat.overview?.channels ?? [])).filter { $0.isChannel && $0.id != current.id }
        let wanted = taggable ? tags.adding(typing) : ChatTagChoice(current.tags ?? [])
        let added = current.isPrivate ? [] : wanted.added
        // Save waits for the answer when editing tags.
        let checking = taggable && asked != added
        let addable = chat.others.filter { !current.people.contains($0.id) }
        NavigationStack {
            Form {
                if changeable {
                    Section {
                        TextField("Name", text: $name).textInputAutocapitalization(.never)
                        TextField("What it’s for", text: $topic)
                        if taggable {
                            ForEach(tags.tags, id: \.self) { tag in
                                HStack {
                                    Label(tag, systemImage: "tag")
                                    Spacer()
                                    Button("Remove \(tag)", systemImage: "xmark.circle.fill") { tags.remove(tag) }
                                        .labelStyle(.iconOnly)
                                        .buttonStyle(.borderless)
                                        .foregroundStyle(.secondary)
                                }
                            }
                            HStack {
                                TextField("Add a tag", text: $typing).onSubmit {
                                    tags.add(typing)
                                    typing = ""
                                }
                                let known = tags.known(in: channels)
                                if !known.isEmpty {
                                    Menu("Tags in Use", systemImage: "tag") {
                                        ForEach(known, id: \.self) { tag in Button(tag) { tags.add(tag) } }
                                    }
                                    .labelStyle(.iconOnly)
                                }
                            }
                        }
                        Button("Save") {
                            guard !savingDetails else { return }
                            savingDetails = true
                            let (called, about) = (name, topic)
                            Task {
                                defer { savingDetails = false }
                                let saved = await chat.act("Saved.") {
                                    try await $0.changeChannel(current.id, name: called == (current.name ?? "") ? nil : called,
                                                               topic: about == (current.topic ?? "") ? nil : about,
                                                               tags: wanted.changed ? wanted.tags : nil,
                                                               expectedTags: wanted.changed ? wanted.saved : nil)
                                }
                                if let saved {
                                    tags = ChatTagChoice(saved.tags ?? [])
                                    typing = ""
                                }
                            }
                        }
                        .disabled(checking || name == (current.name ?? "") && topic == (current.topic ?? "") && !wanted.changed)
                    } footer: {
                        let notes = wanted.notes(for: current, among: channels, hasGuests: inIt.contains(where: \.guest),
                                                 unseen: unseen && !checking)
                        if !notes.isEmpty { Text(notes.joined(separator: "\n")) }
                    }
                    .disabled(savingDetails)
                }
                Section(current.everyone ? "Everybody with Chat" : "\(inIt.count) \(inIt.count == 1 ? "Person" : "People")") {
                    ForEach(inIt) { person in
                        HStack(spacing: 12) {
                            ChatAvatar(person: person)
                            Text(person.id == me ? "\(person.name) (you)" : person.name)
                            if person.guest { GuestTag() }
                            if !person.active && !person.guest {
                                Text("no longer here").font(.caption).foregroundStyle(.secondary)
                            }
                        }
                    }
                    if changeable && !current.everyone && !addable.isEmpty {
                        Button("Add People", systemImage: "person.badge.plus") { choosing = true }
                    }
                }
                if current.joined, let notify = current.notify {
                    Section {
                        Picker("Notify Me", selection: Binding(
                            get: { notify },
                            set: { value in
                                Task { await chat.act { try await $0.setChatNotify(current.id, to: value) } }
                            })) {
                            Text("Every Message").tag(ChatNotify.all)
                            Text("Mentions Only").tag(ChatNotify.mentions)
                            Text("Nothing").tag(ChatNotify.none)
                        }
                    } footer: {
                        Text("What you’re notified about here, if Chat notifications are on in Settings. They only ever say “New message”.")
                    }
                }
                Section {
                    if current.canArchive {
                        Button(current.archived ? "Bring Back" : "Archive", systemImage: current.archived ? "tray.and.arrow.up" : "archivebox") {
                            let archive = !current.archived
                            Task {
                                await chat.act(archive ? "Archived." : "It’s back.") { try await $0.changeChannel(current.id, archived: archive) }
                            }
                        }
                    }
                    if current.isChannel && current.joined && !current.everyone {
                        Button("Leave Channel", systemImage: "rectangle.portrait.and.arrow.right", role: .destructive) {
                            confirmingLeave = true
                        }
                    }
                    if let other = current.other(than: me).flatMap({ people[$0] }), chat.overview?.canBlock(other) == true {
                        let blocked = chat.overview?.hasBlocked(other) == true
                        Button(blocked ? "Unblock" : "Block", systemImage: blocked ? "hand.raised.slash" : "hand.raised",
                               role: blocked ? nil : .destructive) {
                            dismiss()
                            Task { await chat.block(other, !blocked) }
                        }
                    }
                    if !current.isChannel && current.state != ChatDirectState.request {
                        Button("Close", systemImage: "xmark") {
                            Task {
                                if await chat.act(current.closedNotice, { try await $0.closeDirect(current.id) }) != nil {
                                    dismiss()
                                }
                            }
                        }
                    }
                    if current.canDelete == true {
                        Button("Delete Channel", systemImage: "trash", role: .destructive) { confirmingDelete = true }
                    }
                } footer: {
                    if !current.isChannel && current.canWrite { Text("Closing hides it from your list until someone writes in it again.") }
                }
            }
            .navigationTitle(current.isChannel ? "#\(current.title(me: me, people: people))" : current.title(me: me, people: people))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
            .confirmationDialog("Leave #\(current.name ?? "")?", isPresented: $confirmingLeave, titleVisibility: .visible) {
                Button("Leave", role: .destructive) {
                    Task {
                        if await chat.act("You left #\(current.name ?? "").", { try await $0.leaveChannel(current.id) }) != nil {
                            dismiss()
                        }
                    }
                }
            } message: {
                Text(current.isPrivate ? "It’s private, so someone in it would have to add you back." : "You can join it again from Find Channels.")
            }
            .confirmationDialog("Delete #\(current.name ?? "") for everyone?", isPresented: $confirmingDelete, titleVisibility: .visible) {
                Button("Delete", role: .destructive) { certainToDelete = true }
            } message: {
                Text("All its messages and files go with it. This can’t be undone.")
            }
            .alert("Are you sure?", isPresented: $certainToDelete) {
                Button("Delete", role: .destructive) {
                    Task {
                        if await chat.act("#\(current.name ?? "") is deleted.", { try await $0.deleteChannel(current.id) }) != nil {
                            dismiss()
                        }
                    }
                }
                Button("Cancel", role: .cancel) {}
            } message: {
                Text("Nobody will be able to get back what was in #\(current.name ?? "").")
            }
            .sheet(isPresented: $choosing) {
                NavigationStack {
                    List { ChoosePeople(people: addable, chosen: $adding) }
                        .navigationTitle("Add People")
                        .navigationBarTitleDisplayMode(.inline)
                        .toolbar {
                            ToolbarItem(placement: .cancellationAction) { Button("Cancel") { choosing = false } }
                            ToolbarItem(placement: .confirmationAction) {
                                Button("Add") {
                                    let people = Array(adding)
                                    Task {
                                        if await chat.act("Added.", { try await $0.addToChannel(current.id, people: people) }) != nil {
                                            adding = []
                                            choosing = false
                                        }
                                    }
                                }
                                .disabled(adding.isEmpty)
                            }
                        }
                }
            }
        }
        .onAppear {
            name = conversation.name ?? ""
            topic = conversation.topic ?? ""
            tags = ChatTagChoice((chat.conversation(conversation.id) ?? conversation).tags ?? [])
        }
        .task(id: added) {
            guard !added.isEmpty else { return (asked, unseen) = ([], false) }
            try? await Task.sleep(for: .milliseconds(250))
            guard !Task.isCancelled else { return }
            // Without an answer, it's said that there may be some.
            let there = (try? await chat.tagsUnseen(added, for: conversation.id)) ?? true
            if !Task.isCancelled { (asked, unseen) = (added, there) }
        }
        .onChange(of: chat.conversation(conversation.id)?.tags) { _, latest in
            if let latest, !tags.adding(typing).changed, !savingDetails {
                tags = ChatTagChoice(latest)
            }
        }
    }
}

/// What a phone is told of in a conversation (docs/chat.md, Notifications), as the host names it.
enum ChatNotify {
    static let all = "all"
    static let mentions = "mentions"
    static let none = "none"
}
