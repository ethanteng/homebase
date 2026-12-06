import SwiftUI
import UncloudKit

/// One conversation: its messages oldest first, earlier ones folded to a line, the newest and anything
/// unread open. What can be done to it is along the bottom, by the same rules as the web's toolbar.
struct ConversationView: View {
    let route: ConversationRoute
    @Environment(MailModel.self) private var mail
    @Environment(\.dismiss) private var dismiss
    @State private var loaded = false
    @State private var failure: String?
    /// Messages shown open, and every message seen so far; and those whose pictures from the internet are shown.
    @State private var expanded: Set<Int64> = []
    @State private var seen: Set<Int64> = []
    @State private var pictures: Set<Int64> = []
    @State private var moving = false
    @State private var labelling = false
    @State private var forgetting = false

    var body: some View {
        Group {
            if let conversation = mail.conversation(route.id) {
                let readOnly = mail.choices(for: conversation, in: route.mailbox).readOnly
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 0) {
                        Text(conversation.subject.flatMap { $0.isEmpty ? nil : $0 } ?? "(No subject)")
                            .font(.title3.weight(.semibold))
                            .padding(.horizontal)
                            .padding(.vertical, 12)
                        ForEach(conversation.messages) { message in
                            Divider()
                            MessageView(conversation: conversation.id, message: message, client: mail.client, isOpen: expanded.contains(message.id),
                                        showsPictures: pictures.contains(message.id),
                                        subject: readOnly || !message.downloaded ? nil : .some(conversation.subject)) {
                                toggle(message)
                            } showPictures: {
                                pictures.insert(message.id)
                            }
                        }
                    }
                }
                .toolbar { actions(conversation) }
                // The tab bar gives way to what can be done to the conversation, as in Mail.
                .toolbar(.hidden, for: .tabBar)
                .toolbar(.visible, for: .bottomBar)
            } else if !loaded {
                ProgressView()
            } else {
                ContentUnavailableView {
                    Label(failure == nil ? "Not Here Any More" : "Can’t Show This Conversation", systemImage: "envelope")
                } description: {
                    Text(failure ?? "This conversation has been deleted, or moved somewhere Uncloud doesn’t keep.")
                } actions: {
                    if failure != nil {
                        Button("Try Again") { Task { await load() } }
                    }
                }
            }
        }
        .navigationBarTitleDisplayMode(.inline)
        .task(id: route.id) { await load() }
        .onChange(of: mail.conversation(route.id)?.messages.map(\.id)) {
            // Messages arriving once it's open. Until the first read is back, that read decides: by now the copy
            // here is already marked read.
            guard !seen.isEmpty, let conversation = mail.conversation(route.id) else { return }
            arrived(conversation)
        }
        .onAppear { mail.conversationShown = true }
        .onDisappear {
            mail.conversationShown = false
            mail.close(route.id)
        }
        .confirmationDialog("Delete this conversation forever?", isPresented: $forgetting, titleVisibility: .visible) {
            Button("Delete Forever", role: .destructive) { act(.forget) }
        } message: {
            Text("It’s deleted from Uncloud and from your mail service. This can’t be undone.")
        }
        .sheet(isPresented: $moving) {
            if let conversation = mail.conversation(route.id) {
                MoveSheet(folders: mail.choices(for: conversation, in: route.mailbox).folders) { folder in
                    act(.move, folder: folder)
                }
            }
        }
        .sheet(isPresented: $labelling) {
            if let conversation = mail.conversation(route.id) {
                LabelSheet(choices: mail.choices(for: conversation, in: route.mailbox)) { action, label in
                    Task { await mail.act(action, on: route.id, label: label) }
                }
            }
        }
    }

    private func load() async {
        // As this phone kept it, at once, while the host is asked.
        if seen.isEmpty, let kept = await mail.restore(route.id) { arrived(kept) }
        do {
            // As it was read, before opening it marked it read: what was unread starts open.
            arrived(try await mail.open(route.id))
            failure = nil
        } catch is CancellationError {
        } catch {
            failure = MailModel.words(error)
        }
        loaded = true
    }

    /// Messages not seen before start open if they're the newest or unread; the rest fold to a line until tapped.
    /// Decided once for each, so marking it read, here or elsewhere, doesn't fold it.
    private func arrived(_ conversation: MailConversation) {
        let newest = conversation.messages.last?.id
        for message in conversation.messages where !seen.contains(message.id) {
            seen.insert(message.id)
            if message.id == newest || message.unread { expanded.insert(message.id) }
        }
    }

    private func toggle(_ message: MailMessage) {
        if expanded.contains(message.id) { expanded.remove(message.id) } else { expanded.insert(message.id) }
    }

    @ToolbarContentBuilder
    private func actions(_ conversation: MailConversation) -> some ToolbarContent {
        let choices = mail.choices(for: conversation, in: route.mailbox)
        ToolbarItemGroup(placement: .bottomBar) {
            if choices.star || choices.unstar {
                Button {
                    act(choices.star ? .flag : .unflag, leaves: false)
                } label: {
                    Label(choices.star ? "Star" : "Unstar", systemImage: choices.star ? "star" : "star.fill")
                }
                Spacer()
            }
            if !choices.folders.isEmpty {
                Button {
                    moving = true
                } label: {
                    Label("Move", systemImage: "folder")
                }
                Spacer()
            }
            if !choices.labels.isEmpty || !choices.labelled.isEmpty {
                Button {
                    labelling = true
                } label: {
                    Label("Labels", systemImage: "tag")
                }
                Spacer()
            }
            if choices.putBack {
                Button {
                    act(.restore)
                } label: {
                    Label("Put Back", systemImage: "arrow.uturn.backward")
                }
                Spacer()
            }
            if choices.deleteForever {
                Button(role: .destructive) {
                    forgetting = true
                } label: {
                    Label("Delete Forever", systemImage: "trash.slash")
                }
            }
            if choices.delete {
                Button(role: .destructive) {
                    act(.delete)
                } label: {
                    Label("Delete", systemImage: "trash")
                }
                Spacer()
            }
            if choices.archive {
                Button {
                    act(.archive)
                } label: {
                    Label("Archive", systemImage: "archivebox")
                }
                Spacer()
            }
            if !choices.readOnly, let newest = Self.answerable(conversation) {
                AnswerMenu(message: newest, subject: conversation.subject)
                Spacer()
            }
            if choices.readOrUnread || choices.junk || choices.notJunk {
                Menu {
                    if choices.readOrUnread {
                        Button {
                            act(.unread, leaves: false)
                            dismiss()
                        } label: {
                            Label("Mark as Unread", systemImage: "envelope.badge")
                        }
                    }
                    if choices.junk {
                        Button {
                            act(.spam)
                        } label: {
                            Label("Move to Junk", systemImage: "xmark.bin")
                        }
                    }
                    if choices.notJunk {
                        Button {
                            act(.notspam)
                        } label: {
                            Label("Not Junk", systemImage: "tray.and.arrow.up")
                        }
                    }
                } label: {
                    Label("More", systemImage: "ellipsis.circle")
                }
            }
        }
    }

    /// The message the bottom bar answers: the newest that's copied, out of Trash if any is.
    static func answerable(_ conversation: MailConversation) -> MailMessage? {
        let copied = conversation.messages.filter(\.downloaded)
        return copied.last { $0.deletedAt == nil } ?? copied.last
    }

    /// Does something to the conversation; one that takes it out of where it's looked at goes back to the list.
    private func act(_ action: MailAction, folder: String? = nil, leaves: Bool = true) {
        Task { await mail.act(action, on: route.id, folder: folder) }
        if leaves { dismiss() }
    }
}

/// One message: folded to who, when and its first words, or open with its page and attachments.
struct MessageView: View {
    let conversation: Int64
    let message: MailMessage
    let client: UncloudClient
    let isOpen: Bool
    let showsPictures: Bool
    /// The conversation's subject, when this message can be answered from here: nil when it can't.
    let subject: String??
    let toggle: () -> Void
    let showPictures: () -> Void
    @Environment(MailModel.self) private var mail
    @State private var height: CGFloat = 60

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .top, spacing: 0) {
                Button(action: toggle) {
                    header
                }
                .buttonStyle(.plain)
                .accessibilityHint(isOpen ? "Folds this message" : "Opens this message")
                if isOpen, let subject {
                    AnswerMenu(message: message, subject: subject)
                        .labelStyle(.iconOnly)
                        .padding(.trailing)
                        .padding(.top, 4)
                }
            }
            if isOpen {
                content
            }
        }
        .padding(.vertical, 10)
    }

    private var header: some View {
        HStack(alignment: .top, spacing: 10) {
            Initials(person: message.from.first)
            VStack(alignment: .leading, spacing: 2) {
                HStack {
                    Text(message.from.map(\.shown).joined(separator: ", "))
                        .font(.subheadline.weight(message.unread ? .semibold : .medium))
                        .lineLimit(1)
                    Spacer()
                    Text(ConversationRow.when(message.date))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                if isOpen {
                    Text("To: \((message.to + message.cc).map(\.shown).joined(separator: ", "))")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                    if message.onlyInUncloud {
                        Label("Only in Uncloud", systemImage: "externaldrive")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .accessibilityHint("Uncloud removed it from the provider once it had a copy and a backup held it.")
                    }
                } else if let text = message.text {
                    Text(text.split(whereSeparator: \.isNewline).first.map(String.init) ?? "")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
        }
        .padding(.horizontal)
        .contentShape(.rect)
    }

    @ViewBuilder
    private var content: some View {
        if !message.downloaded {
            Text(message.waiting ?? "Uncloud is still copying this message. It shows up here once it has.")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .padding(.horizontal)
        } else {
            if message.pictures > 0 && !showsPictures {
                HStack {
                    Label(message.pictures == 1 ? "1 picture left out" : "\(message.pictures) pictures left out",
                          systemImage: "photo.badge.exclamationmark")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                    Spacer()
                    Button("Show") {
                        // A different page from the one kept. Offline it was never fetched, and loading it
                        // would replace the page that can still be read.
                        guard !mail.unreachable else { return }
                        showPictures()
                    }
                    .disabled(mail.unreachable)
                    .font(.footnote)
                }
                .padding(10)
                .background(.quaternary.opacity(0.5), in: .rect(cornerRadius: 8))
                .padding(.horizontal)
                .accessibilityElement(children: .combine)
                .accessibilityHint("Shows the pictures this message asks for from the internet, fetched by Uncloud.")
            }
            MessagePage(client: client, cache: mail.cache, conversation: conversation, message: message.id, pictures: showsPictures, height: $height)
                .frame(height: max(height, 40))
                .clipShape(.rect(cornerRadius: 8))
                .padding(.horizontal, 8)
            ForEach(message.attachments) { attachment in
                Button {
                    mail.open(attachment, of: message.id)
                } label: {
                    HStack(spacing: 10) {
                        Image(systemName: "doc")
                            .font(.title3)
                            .foregroundStyle(.secondary)
                        VStack(alignment: .leading) {
                            Text(attachment.name ?? "Attachment")
                                .lineLimit(1)
                                .truncationMode(.middle)
                            if let size = attachment.size {
                                Text(size.formatted(.byteCount(style: .file)))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        Spacer()
                    }
                    .padding(10)
                    .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(.quaternary))
                }
                .tint(.primary)
                .padding(.horizontal)
            }
        }
    }
}

/// Somebody's initials in a circle, for who a message is from.
struct Initials: View {
    let person: MailPerson?

    var body: some View {
        Text(letters)
            .font(.caption.weight(.semibold))
            .foregroundStyle(.tint)
            .frame(width: 32, height: 32)
            .background(.tint.opacity(0.15), in: .circle)
            .accessibilityHidden(true)
    }

    private var letters: String {
        let words = (person?.shown ?? "?").split(whereSeparator: { $0 == " " || $0 == "@" || $0 == "." })
        return words.prefix(2).compactMap(\.first).map { String($0).uppercased() }.joined()
    }
}

/// Gmail's labels for a conversation: the ones it has, to take off, and the rest, to add.
struct LabelSheet: View {
    let choices: MailModel.Choices
    let change: (MailAction, String) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                if !choices.labelled.isEmpty {
                    Section("On This Conversation") {
                        ForEach(choices.labelled, id: \.self) { label in
                            Button {
                                change(.unlabel, label)
                                dismiss()
                            } label: {
                                Label(label, systemImage: "tag.slash")
                            }
                            .tint(.primary)
                        }
                    }
                }
                if !choices.labels.isEmpty {
                    Section("Add a Label") {
                        ForEach(choices.labels, id: \.self) { label in
                            Button {
                                change(.label, label)
                                dismiss()
                            } label: {
                                Label(label, systemImage: "tag")
                            }
                            .tint(.primary)
                        }
                    }
                }
            }
            .navigationTitle("Labels")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}

/// Reply, Reply All (when it reaches somebody a reply doesn't) and Forward, for one message.
struct AnswerMenu: View {
    let message: MailMessage
    let subject: String?
    @Environment(MailModel.self) private var mail

    var body: some View {
        Menu {
            Button {
                answer(.reply)
            } label: {
                Label("Reply", systemImage: "arrowshape.turn.up.left")
            }
            if MailWriting.repliesToMore(message, ours: mail.ours) {
                Button {
                    answer(.replyAll)
                } label: {
                    Label("Reply All", systemImage: "arrowshape.turn.up.left.2")
                }
            }
            Button {
                answer(.forward)
            } label: {
                Label("Forward", systemImage: "arrowshape.turn.up.right")
            }
        } label: {
            Label("Reply", systemImage: "arrowshape.turn.up.left")
        }
    }

    private func answer(_ kind: MailDraftKind) {
        Task { await mail.write(.answer(kind, message, subject: subject)) }
    }
}
