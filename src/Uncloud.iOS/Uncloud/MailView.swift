import QuickLook
import SwiftUI
import UncloudKit

/// A mailbox, as the navigation stack holds it.
struct MailboxRoute: Hashable {
    let id: String
    let name: String
}

/// A conversation opened from a mailbox, or from what a search found.
struct ConversationRoute: Hashable {
    let id: Int64
    let mailbox: String?
}

/// The Mail tab (docs/mail.md, The iPhone app): the mailboxes, a mailbox's conversations, a conversation.
/// It stays current, asking the host what's changed, while it's on screen and the app is in front.
struct MailView: View {
    let account: AppModel.Account
    @Bindable var mail: MailModel
    @State private var path = NavigationPath()
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        NavigationStack(path: $path) {
            MailboxesView(account: account)
                .navigationDestination(for: MailboxRoute.self) { mailbox in
                    ConversationListView(mailbox: mailbox)
                }
                .navigationDestination(for: ConversationRoute.self) { route in
                    ConversationView(route: route)
                }
        }
        .environment(mail)
        .task(id: scenePhase == .active) {
            guard scenePhase == .active else { return }
            await mail.stayCurrent()
        }
        // The first time Mail opens, iOS asks whether the app may say when new mail comes.
        .task { await PhoneNotifications.mail.askFirstTime() }
        // One tapped: the Inbox, every account's together, from wherever Mail was.
        .onChange(of: PhoneNotifications.mail.opened, initial: true) { _, show in
            guard show else { return }
            PhoneNotifications.mail.opened = false
            let name = mail.mailboxes?.together.first { $0.id == "inbox" }?.name ?? "Inbox"
            path = NavigationPath([MailboxRoute(id: "inbox", name: name)])
        }
        .safeAreaInset(edge: .bottom) {
            VStack(spacing: 8) {
                if mail.unreachable {
                    Label("Can’t reach Uncloud right now. You can still read mail saved on this iPhone.", systemImage: "icloud.slash")
                        .font(.subheadline)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                        .background(.regularMaterial, in: .rect(cornerRadius: 16))
                        .padding(.horizontal)
                }
                if let notice = mail.notice {
                    Notice(words: notice) { mail.notice = nil }
                }
                if let opening = mail.opening {
                    AttachmentBanner(opening: opening) { mail.cancelOpening() }
                }
            }
            // Above a conversation's own bar, which the tab's safe area doesn't know about.
            .padding(.bottom, mail.conversationShown ? 64 : 0)
        }
        .sheet(item: $mail.composing) { compose in
            ComposeView(compose: compose)
        }
        .quickLookPreview($mail.preview)
        .alert("Can’t Do That", isPresented: $mail.showingFailure, presenting: mail.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }
}

/// Every inbox together, with Starred, Sent and the rest; then each account's own mailboxes.
struct MailboxesView: View {
    let account: AppModel.Account
    @Environment(MailModel.self) private var mail
    @State private var showingAccounts = false

    var body: some View {
        List {
            if let boxes = mail.mailboxes {
                let together = Self.together(boxes, keepsDrafts: !(mail.drafts ?? []).isEmpty)
                if !together.isEmpty {
                    Section {
                        ForEach(together) { box in
                            MailboxRow(mailbox: box, kept: box.id == "drafts" ? mail.drafts?.count : nil)
                        }
                    } header: {
                        if boxes.accounts.count > 1 { Text("All Accounts") }
                    }
                }
                ForEach(boxes.accounts) { owner in
                    // With one account, its inbox, Sent and the rest are those above: only what's its own is under it.
                    let above = Set(boxes.together.compactMap(\.role))
                    let own = boxes.accounts.count > 1 ? owner.mailboxes : owner.mailboxes.filter { !above.contains($0.role ?? "") }
                    if !own.isEmpty {
                        Section {
                            ForEach(own) { box in
                                MailboxRow(mailbox: box)
                            }
                        } header: {
                            Text(owner.address ?? "Disconnected account")
                        } footer: {
                            if !owner.connected {
                                Text("This account is disconnected. You can still read its mail here, but not change it.")
                            }
                        }
                    }
                }
                if let updated = mail.updatedAt {
                    Section {
                    } footer: {
                        TimelineView(.periodic(from: .now, by: 30)) { _ in
                            Text(updated.timeIntervalSinceNow > -60 ? "Updated just now"
                                 : "Updated \(updated.formatted(.relative(presentation: .named)))")
                                .frame(maxWidth: .infinity)
                        }
                    }
                }
            }
        }
        .navigationTitle("Mailboxes")
        .refreshable { await mail.loadMailboxes() }
        .task {
            if mail.needsMailboxes { await mail.loadMailboxes() }
            // For who a reply goes to and from, ready before anything's written.
            if mail.accounts == nil { await mail.loadAccounts() }
        }
        .toolbar {
            ToolbarItem(placement: .topBarLeading) {
                Button {
                    showingAccounts = true
                } label: {
                    Label("Mail Accounts", systemImage: "person.crop.circle")
                }
            }
            if !(mail.mailboxes?.accounts ?? []).isEmpty {
                ToolbarItem(placement: .topBarTrailing) {
                    WriteButton(account: nil)
                }
            }
        }
        .overlay { placeholder }
        .sheet(isPresented: $showingAccounts) {
            MailAccountsSheet(account: account)
        }
    }

    /// Every inbox together, with Starred, Sent and the rest; and Drafts, for drafts kept here, though no
    /// account has a Drafts folder.
    static func together(_ boxes: MailMailboxes, keepsDrafts: Bool) -> [MailMailbox] {
        guard keepsDrafts, !boxes.together.contains(where: { $0.role == "drafts" }) else { return boxes.together }
        var together = boxes.together
        let drafts = MailMailbox(id: "drafts", name: "Drafts", role: "drafts", unread: nil)
        let after = together.firstIndex { $0.role == "sent" }.map { $0 + 1 } ?? together.endIndex
        together.insert(drafts, at: after)
        return together
    }

    @ViewBuilder
    private var placeholder: some View {
        if let boxes = mail.mailboxes {
            if boxes.accounts.isEmpty {
                ContentUnavailableView {
                    Label("Bring Your Mail Home", systemImage: "envelope")
                } description: {
                    Text("Connect a mail account from Uncloud in your browser, and its mail will show up here.")
                } actions: {
                    Link("Open Uncloud in Safari", destination: account.address.url)
                }
            }
        } else if let failure = mail.mailboxesFailure {
            ContentUnavailableView {
                Label("Can’t Show Your Mail", systemImage: "exclamationmark.triangle")
            } description: {
                Text(failure)
            } actions: {
                Button("Try Again") { Task { await mail.loadMailboxes() } }
            }
        } else {
            ProgressView()
        }
    }
}

struct MailboxRow: View {
    let mailbox: MailMailbox
    /// For Drafts, how many are kept here, in place of what's unread.
    var kept: Int?

    var body: some View {
        NavigationLink(value: MailboxRoute(id: mailbox.id, name: mailbox.name)) {
            HStack {
                Label(mailbox.name, systemImage: Self.symbol(for: mailbox))
                Spacer()
                if let kept, kept > 0 {
                    Text(kept.formatted())
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .accessibilityLabel("\(kept) saved here")
                } else if let unread = mailbox.unread, unread > 0 {
                    Text(unread.formatted())
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .accessibilityLabel("\(unread) unread")
                }
            }
        }
    }

    static func symbol(for mailbox: MailMailbox) -> String {
        switch mailbox.role {
        case "inbox": "tray"
        case "starred": "star"
        case "sent": "paperplane"
        case "drafts": "doc"
        case "junk": "xmark.bin"
        case "trash": "trash"
        case "all": "tray.full"
        case "archive": "archivebox"
        default: mailbox.label != nil ? "tag" : "folder"
        }
    }
}

/// The person's mail accounts, how far each copy has got, and when each one's mail leaves the provider; each opens
/// to its signatures and that setting. Connecting one, and the rest of managing them, is in the web app for now.
struct MailAccountsSheet: View {
    let account: AppModel.Account
    @Environment(MailModel.self) private var mail
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                if let accounts = mail.accounts {
                    Section {
                        ForEach(accounts) { each in
                            NavigationLink {
                                MailAccountView(id: each.id)
                            } label: {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(each.address)
                                    Text(each.providerName)
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                    Text(Self.copyState(each.copy))
                                        .font(.caption)
                                        .foregroundStyle(each.copy.state == "failed" ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
                                    Text("Remove from \(each.serviceName) after it’s copied: \(each.removal.choiceWords)")
                                        .font(.caption)
                                        .foregroundStyle(.secondary)
                                    if let only = MailRemoval.onlyInUncloudWords(each.copy.onlyInUncloud) {
                                        Text(only)
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                .accessibilityElement(children: .combine)
                            }
                        }
                    }
                } else {
                    ProgressView()
                }
                Section {
                    Link(destination: account.address.url) {
                        Label("Open Uncloud in Safari", systemImage: "safari")
                    }
                } footer: {
                    Text("For now, use Uncloud in your browser to connect or disconnect accounts, or to send from another address.")
                }
            }
            .navigationTitle("Mail Accounts")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
            .task { await mail.loadAccounts() }
        }
        .presentationDetents([.medium, .large])
    }

    /// What an account's copy is doing, in the web app's words.
    static func copyState(_ copy: MailAccount.Copy) -> String {
        let count = { (value: Int64) in value.formatted() }
        switch copy.state {
        case "starting": return "Starting…"
        case "reading": return copy.messages > 0 ? "Reading folders: \(count(copy.messages)) messages so far" : "Reading folders…"
        case "downloading": return "Copying: \(count(copy.downloaded)) of \(count(copy.messages)) messages"
        case "current": return "Up to date: \(count(copy.messages)) messages"
        case "paused": return copy.problem ?? "Paused for now"
        case "failed": return copy.problem ?? "Something went wrong. Uncloud will try again."
        default: return "Stopped"
        }
    }
}

/// The attachment being downloaded to open, over the bottom of the screen, with a way to stop.
struct AttachmentBanner: View {
    let opening: MailModel.Opening
    let cancel: () -> Void

    var body: some View {
        HStack(spacing: 16) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Downloading “\(opening.attachment.name ?? "attachment")”")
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

/// The button that starts a new message, from the account a mailbox belongs to when it's one account's.
struct WriteButton: View {
    let account: String?
    @Environment(MailModel.self) private var mail

    var body: some View {
        Button {
            Task { await mail.write(.new(account: account)) }
        } label: {
            Label("New Message", systemImage: "square.and.pencil")
        }
        .disabled(mail.unreachable)
    }
}

/// A line said for a moment over the tab: what was sent, or kept.
struct Notice: View {
    let words: String
    let done: () -> Void

    var body: some View {
        Text(words)
            .font(.subheadline)
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .background(.regularMaterial, in: .capsule)
            .accessibilityAddTraits(.updatesFrequently)
            .task(id: words) {
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled { done() }
            }
            .onAppear { AccessibilityNotification.Announcement(words).post() }
    }
}
