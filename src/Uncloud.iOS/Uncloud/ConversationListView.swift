import SwiftUI
import UncloudKit

/// A mailbox's conversations, newest first, or what a search across all the person's mail found (from All
/// Mail, across what's in it). More load as the end comes near; pulling down asks again; swiping acts on one.
struct ConversationListView: View {
    let mailbox: MailboxRoute
    @Environment(MailModel.self) private var mail
    @State private var typed = ""
    @State private var searched: String?
    /// The conversation the More button is acting on, and whether it's being moved.
    @State private var acting: MailConversationSummary?
    @State private var moving: MailConversationSummary?
    @State private var forgetting: MailConversationSummary?
    @State private var throwingAway: MailDraftSummary?

    private var key: MailModel.ListKey {
        searched.map(searchKey) ?? .mailbox(mailbox.id)
    }

    /// Whether this is Uncloud's All Mail, every account's or one's: everything but Trash and Junk.
    private var allMail: Bool { mail.role(of: mailbox.id) == "all" }

    /// A search looks through all the person's mail, as the web's does; from All Mail, through what's in it.
    private func searchKey(_ query: String) -> MailModel.ListKey {
        MailModel.ListKey(mailbox: allMail ? mailbox.id : nil, query: query)
    }

    /// This mailbox's account, when it's one account's.
    private var account: String? {
        mailbox.id.contains(":") ? String(mailbox.id.prefix { $0 != ":" }) : nil
    }

    /// Drafts kept here that belong in what's shown: all of them in every account's Drafts together, an
    /// account's own in its Drafts.
    private var keptHere: [MailDraftSummary] {
        guard searched == nil, mail.role(of: mailbox.id) == "drafts" || mailbox.id == "drafts" else { return [] }
        return (mail.drafts ?? []).filter { mailbox.id == "drafts" || $0.account == account }
    }

    /// The drafts kept on the host, above the list: tapped to carry on with, swiped to throw away.
    private func drafts(_ kept: [MailDraftSummary]) -> some View {
        Section {
            ForEach(kept) { draft in draftRow(draft) }
        }
    }

    private func draftRow(_ draft: MailDraftSummary) -> some View {
        Button {
            Task { await mail.openDraft(draft.id) }
        } label: {
            DraftRow(draft: draft)
        }
        .tint(.primary)
        // Carried on with, or thrown away, at the host.
        .disabled(mail.unreachable)
        .swipeActions(edge: .trailing) {
            if !mail.unreachable {
                Button(role: .destructive) {
                    throwingAway = draft
                } label: {
                    Label("Delete", systemImage: "trash")
                }
            }
        }
    }

    private func failed(_ failure: String) -> some View {
        Label(failure, systemImage: "exclamationmark.triangle")
            .font(.footnote)
            .foregroundStyle(.secondary)
    }

    /// Where a conversation opens: in this mailbox, or in none when a search across everything found it.
    private func route(_ summary: MailConversationSummary) -> ConversationRoute {
        let opensIn: String? = searched == nil ? mailbox.id : nil
        return ConversationRoute(id: summary.id, mailbox: opensIn)
    }

    /// A conversation, and, for the last one shown, asking for the page after as it comes into view.
    private func row(_ summary: MailConversationSummary, last: Bool) -> some View {
        NavigationLink(value: route(summary)) {
            ConversationRow(summary: summary)
        }
        .swipeActions(edge: .leading) { leading(summary) }
        .swipeActions(edge: .trailing, allowsFullSwipe: true) { trailing(summary) }
        .onAppear {
            guard last else { return }
            Task { _ = await mail.loadMore(key) }
        }
    }

    private var loadingMore: some View {
        HStack {
            Spacer()
            ProgressView()
            Spacer()
        }
        .listRowSeparator(.hidden)
    }

    var body: some View {
        let list = mail.list(key)
        let kept = keptHere
        let last = list.conversations.last?.id
        // Each part on its own, below: as one expression this was more than some versions of Swift would
        // type-check in time.
        List {
            if !kept.isEmpty { drafts(kept) }
            // Said along the bottom instead when it's that the host can't be reached.
            if let failure = list.failure, !list.conversations.isEmpty, !mail.unreachable { failed(failure) }
            ForEach(list.conversations) { summary in row(summary, last: summary.id == last) }
            if list.loadingMore { loadingMore }
        }
        .listStyle(.plain)
        .navigationTitle(mailbox.name)
        .searchable(text: $typed, prompt: allMail ? "Search All Mail" : "Search all mail")
        .onSubmit(of: .search) {
            let query = typed.trimmingCharacters(in: .whitespacesAndNewlines)
            if let searched, searched != query { mail.forget(searchKey(searched)) }
            searched = query.isEmpty ? nil : query
        }
        .onChange(of: typed) { _, now in
            if now.isEmpty, let searched {
                mail.forget(searchKey(searched))
                self.searched = nil
            }
        }
        .refreshable {
            await mail.load(key)
            if !kept.isEmpty || mail.role(of: mailbox.id) == "drafts" { await mail.loadDrafts() }
        }
        .task(id: key) {
            if mail.needsLoading(key) { await mail.load(key) }
        }
        .overlay { if kept.isEmpty { placeholder(list) } }
        .toolbar {
            if !(mail.mailboxes?.accounts ?? []).isEmpty {
                ToolbarItem(placement: .topBarTrailing) {
                    WriteButton(account: account)
                }
            }
        }
        .confirmationDialog("Delete this draft?", isPresented: present($throwingAway), titleVisibility: .visible,
                            presenting: throwingAway) { draft in
            Button("Delete Draft", role: .destructive) { Task { await mail.deleteDraft(draft.id) } }
        } message: { _ in
            Text("It’ll be deleted here and in Uncloud on the web.")
        }
        .confirmationDialog(acting?.subject ?? "Conversation", isPresented: present($acting), titleVisibility: .visible,
                            presenting: acting) { summary in
            more(summary)
        }
        .confirmationDialog("Delete this conversation forever?", isPresented: present($forgetting), titleVisibility: .visible,
                            presenting: forgetting) { summary in
            Button("Delete Forever", role: .destructive) { act(.forget, summary) }
        } message: { _ in
            Text("It’s deleted from Uncloud and from your mail service. This can’t be undone.")
        }
        .sheet(item: $moving) { summary in
            MoveSheet(folders: mail.choices(for: summary, in: mailbox.id).folders) { folder in
                act(.move, summary, folder: folder)
            }
        }
    }

    // MARK: Swiping

    @ViewBuilder
    private func leading(_ summary: MailConversationSummary) -> some View {
        let choices = mail.choices(for: summary, in: searched == nil ? mailbox.id : nil)
        if choices.readOrUnread {
            Button {
                act(summary.unread ? .read : .unread, summary)
            } label: {
                Label(summary.unread ? "Read" : "Unread", systemImage: summary.unread ? "envelope.open" : "envelope.badge")
            }
            .tint(.blue)
        }
    }

    @ViewBuilder
    private func trailing(_ summary: MailConversationSummary) -> some View {
        let choices = mail.choices(for: summary, in: searched == nil ? mailbox.id : nil)
        if choices.putBack {
            Button {
                act(.restore, summary)
            } label: {
                Label("Put Back", systemImage: "arrow.uturn.backward")
            }
            .tint(.blue)
        } else if choices.archive {
            Button {
                act(.archive, summary)
            } label: {
                Label("Archive", systemImage: "archivebox")
            }
            .tint(.purple)
        } else if choices.delete {
            Button(role: .destructive) {
                act(.delete, summary)
            } label: {
                Label("Delete", systemImage: "trash")
            }
        }
        if choices.deleteForever && !choices.putBack {
            Button(role: .destructive) {
                forgetting = summary
            } label: {
                Label("Delete Forever", systemImage: "trash.slash")
            }
        }
        if !choices.readOnly || choices.putBack {
            Button {
                acting = summary
            } label: {
                Label("More", systemImage: "ellipsis.circle")
            }
            .tint(.gray)
        }
    }

    /// What the More button offers: whatever swiping doesn't.
    @ViewBuilder
    private func more(_ summary: MailConversationSummary) -> some View {
        let choices = mail.choices(for: summary, in: searched == nil ? mailbox.id : nil)
        if choices.deleteForever {
            Button("Delete Forever", role: .destructive) { forgetting = summary }
        }
        if choices.star { Button("Star") { act(.flag, summary) } }
        if choices.unstar { Button("Unstar") { act(.unflag, summary) } }
        if !choices.folders.isEmpty { Button("Move…") { moving = summary } }
        if choices.junk { Button("Move to Junk") { act(.spam, summary) } }
        if choices.notJunk { Button("Not Junk") { act(.notspam, summary) } }
        if choices.archive && choices.delete { Button("Delete", role: .destructive) { act(.delete, summary) } }
    }

    private func act(_ action: MailAction, _ summary: MailConversationSummary, folder: String? = nil) {
        Task { await mail.act(action, on: summary.id, folder: folder) }
    }

    private func present<Item>(_ item: Binding<Item?>) -> Binding<Bool> {
        Binding(get: { item.wrappedValue != nil }, set: { if !$0 { item.wrappedValue = nil } })
    }

    @ViewBuilder
    private func placeholder(_ list: MailModel.List) -> some View {
        if !list.loaded {
            ProgressView()
        } else if list.conversations.isEmpty {
            if let failure = list.failure {
                ContentUnavailableView {
                    Label("Can’t Show This Mailbox", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await mail.load(key) } }
                }
            } else if let searched {
                ContentUnavailableView.search(text: searched)
            } else {
                ContentUnavailableView("No Mail", systemImage: "tray",
                                       description: Text("Conversations in \(mailbox.name) show up here."))
            }
        }
    }
}

/// One conversation in a list: who, when, the subject, and a little of what it says.
struct ConversationRow: View {
    let summary: MailConversationSummary

    var body: some View {
        HStack(alignment: .top, spacing: 8) {
            Circle()
                .fill(summary.unread ? AnyShapeStyle(.tint) : AnyShapeStyle(.clear))
                .frame(width: 9, height: 9)
                .padding(.top, 6)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(summary.from.isEmpty ? "Nobody" : summary.from.joined(separator: ", "))
                        .font(.body.weight(summary.unread ? .semibold : .regular))
                        .lineLimit(1)
                    Spacer(minLength: 4)
                    if summary.flagged {
                        Image(systemName: "star.fill")
                            .foregroundStyle(.yellow)
                            .accessibilityLabel("Starred")
                    }
                    if summary.attachments {
                        Image(systemName: "paperclip")
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("Has attachments")
                    }
                    Text(Self.when(summary.latest))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                HStack(spacing: 4) {
                    Text(summary.subject.flatMap { $0.isEmpty ? nil : $0 } ?? "(No subject)")
                        .lineLimit(1)
                    if summary.messages > 1 {
                        Text("· \(summary.messages)")
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("\(summary.messages) messages")
                    }
                }
                .font(.subheadline)
                if let snippet = summary.snippet, !snippet.isEmpty {
                    Text(snippet)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(2)
                }
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(summary.unread ? .isSelected : [])
    }

    /// Today by its time, this week by its day, and earlier by its date.
    static func when(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) { return date.formatted(date: .omitted, time: .shortened) }
        if calendar.isDateInYesterday(date) { return "Yesterday" }
        if let week = calendar.date(byAdding: .day, value: -6, to: .now), date > week {
            return date.formatted(.dateTime.weekday(.wide))
        }
        return date.formatted(date: .numeric, time: .omitted)
    }
}

/// Where to move a conversation: the account's folders, by their names at the provider.
struct MoveSheet: View {
    let folders: [String]
    let move: (String) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List(folders, id: \.self) { folder in
                Button {
                    move(folder)
                    dismiss()
                } label: {
                    Label(folder, systemImage: "folder")
                }
                .tint(.primary)
            }
            .navigationTitle("Move to…")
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

/// A draft kept on the host, as Drafts shows it: who it's to, when it was kept, and its subject.
struct DraftRow: View {
    let draft: MailDraftSummary

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(draft.to.isEmpty ? "Nobody yet" : "To \(draft.to.joined(separator: ", "))")
                    .lineLimit(1)
                Spacer(minLength: 4)
                if draft.attachments > 0 {
                    Image(systemName: "paperclip")
                        .foregroundStyle(.secondary)
                        .accessibilityLabel("Has attachments")
                }
                Text(ConversationRow.when(draft.saved))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            HStack(spacing: 6) {
                Text("Draft")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.red)
                Text(draft.subject.isEmpty ? "(No subject)" : draft.subject)
                    .lineLimit(1)
            }
            .font(.subheadline)
            if !draft.snippet.isEmpty {
                Text(draft.snippet)
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
        }
        .padding(.leading, 17)
        .accessibilityElement(children: .combine)
    }
}
