import Foundation
import Observation
import UncloudKit

/// The person's mail, as the Mail tab shows it (docs/mail.md, The iPhone app): the mailboxes, the lists of
/// conversations looked at, the conversations opened, and what's done to them. Everything comes from the
/// person's own copy on the host, and stays current by asking the host what's changed.
@MainActor
@Observable
final class MailModel {
    /// A list of conversations: a mailbox's, or what matches a search, within one mailbox or everywhere.
    struct ListKey: Hashable {
        let mailbox: String?
        let query: String?

        static func mailbox(_ id: String) -> ListKey { ListKey(mailbox: id, query: nil) }
    }

    struct List {
        var conversations: [MailConversationSummary] = []
        /// What to ask for the page after the last one loaded, or nil at the end.
        var next: String?
        var loaded = false
        var loadingMore = false
        /// Why it couldn't be asked for, the last time it was.
        var failure: String?
    }

    /// An attachment on its way down, opened in Quick Look as soon as it arrives.
    struct Opening: Equatable {
        let message: Int64
        let attachment: MailAttachment
        var received: Int64 = 0
        var expected: Int64?
    }

    private(set) var mailboxes: MailMailboxes?
    private(set) var mailboxesFailure: String?
    private(set) var accounts: [MailAccount]?
    private(set) var lists: [ListKey: List] = [:]
    private(set) var conversations: [Int64: MailConversation] = [:]
    /// When the host was last heard from about what's changed, for "Updated just now".
    private(set) var updatedAt: Date?
    private(set) var opening: Opening?
    /// The downloaded attachment Quick Look is showing.
    var preview: URL?
    /// Why the last thing done to a conversation, or the last attachment opened, didn't work.
    var failure: String?
    /// Drafts kept on the host, newest first: shown at the top of Drafts.
    private(set) var drafts: [MailDraftSummary]?
    /// The message being written, in the sheet over the tab.
    var composing: Compose?
    /// A line said for a moment over the tab: what was sent, or kept.
    var notice: String?
    /// A conversation is on screen, with its own bar along the bottom in place of the tab bar.
    var conversationShown = false
    /// How many times the copy's index has been rebuilt while the tab was open, which numbers messages
    /// afresh: a reply being written can't trust the number of the message it answers after that.
    @ObservationIgnored private(set) var rebuilds = 0

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored let client: UncloudClient
    @ObservationIgnored private let attachments: URL
    @ObservationIgnored private let signedOut: (String) -> Void
    @ObservationIgnored private let transfers = Transfers()
    @ObservationIgnored private var cursor: Int64?
    @ObservationIgnored private var openTask: Task<Void, Never>?
    /// The read that opening a conversation asked for, while it's on its way.
    @ObservationIgnored private var markingRead: [Int64: MarkingRead] = [:]

    private struct MarkingRead {
        let token: UUID
        let task: Task<Void, Never>
    }

    /// - Parameters:
    ///   - attachments: where attachments opened are kept until the person signs out.
    ///   - signedOut: told when the host has ended the session, with what it said.
    init(client: UncloudClient, attachments: URL, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.attachments = attachments
        self.signedOut = signedOut
    }

    // MARK: Mailboxes

    /// Reads the mailboxes again: false only when the host couldn't be reached or couldn't cope, which asking
    /// again later can mend.
    @discardableResult
    func loadMailboxes() async -> Bool {
        do {
            let boxes = try await ask { try await $0.mailboxes() }
            mailboxes = boxes
            mailboxesFailure = nil
            if cursor == nil { cursor = boxes.cursor }
            updatedAt = .now
            await loadDrafts()
            return true
        } catch is CancellationError {
            // Leaving the screen, or the host ending the session, isn't the mailboxes failing.
            return false
        } catch {
            mailboxesFailure = Self.words(error)
            return !Self.passing(error)
        }
    }

    func loadAccounts() async {
        if let fresh = try? await ask({ try await $0.mailAccounts() }) { accounts = fresh }
    }

    func loadDrafts() async {
        if let fresh = try? await ask({ try await $0.mailDrafts() }) { drafts = fresh }
    }

    /// The person's own addresses, their aliases among them, which a reply never goes back to: from the
    /// accounts once they're read, from the mailboxes until then.
    var ours: Set<String> {
        if let accounts { return MailWriting.ownAddresses(accounts) }
        return Set((mailboxes?.accounts ?? []).compactMap { $0.address?.lowercased() })
    }

    /// The account a mailbox or conversation belongs to, as the mailboxes have it.
    func account(_ id: String) -> MailAccountMailboxes? {
        mailboxes?.accounts.first { $0.id == id }
    }

    /// What a mailbox is for, by its id: inbox, trash and the rest, or nil for a folder or label.
    func role(of mailbox: String?) -> String? {
        guard let mailbox, let boxes = mailboxes else { return nil }
        return (boxes.together + boxes.accounts.flatMap(\.mailboxes)).first { $0.id == mailbox }?.role
    }

    // MARK: Lists

    func list(_ key: ListKey) -> List { lists[key] ?? List() }

    /// The first page, asked for again: false only when the host couldn't be reached or couldn't cope.
    @discardableResult
    func load(_ key: ListKey) async -> Bool {
        do {
            let page = try await page(key, before: nil)
            var list = lists[key] ?? List()
            list.conversations = page.conversations
            list.next = page.next
            list.loaded = true
            list.failure = nil
            // A page that was on its way belongs to the list this replaced.
            list.loadingMore = false
            lists[key] = list
            if cursor == nil { cursor = page.cursor }
            return true
        } catch is CancellationError {
            // The screen went away, or the host ended the session. Not a failure of this list: the next
            // time it's shown it asks again, which a failure recorded here would skip.
            return false
        } catch {
            lists[key, default: List()].failure = Self.words(error)
            lists[key, default: List()].loaded = true
            return !Self.passing(error)
        }
    }

    /// The page after the last one loaded, as the end of the list comes near: false only when the host
    /// couldn't be reached or couldn't cope.
    @discardableResult
    func loadMore(_ key: ListKey) async -> Bool {
        guard let list = lists[key], let next = list.next, !list.loadingMore else { return true }
        lists[key]?.loadingMore = true
        do {
            let page = try await page(key, before: next)
            // Into the list as it is now, which may have changed while the page was on its way: a row archived
            // meanwhile stays gone, and one that arrived stays. A list read again from the top since has a page
            // after of its own, and this one would leave a gap: the end coming near again asks for that.
            guard var now = lists[key], now.next == next else {
                lists[key]?.loadingMore = false
                return true
            }
            let have = Set(now.conversations.map(\.id))
            now.conversations += page.conversations.filter { !have.contains($0.id) }
            now.next = page.next
            now.failure = nil
            now.loadingMore = false
            lists[key] = now
            return true
        } catch is CancellationError {
            lists[key]?.loadingMore = false
            return false
        } catch {
            lists[key]?.failure = Self.words(error)
            lists[key]?.loadingMore = false
            return !Self.passing(error)
        }
    }

    /// Forgets a search once it's put away, so the lists kept are those being looked at.
    func forget(_ key: ListKey) {
        if key.query != nil { lists[key] = nil }
    }

    private func page(_ key: ListKey, before: String?) async throws -> MailConversationPage {
        try await ask { client in
            if let query = key.query {
                return try await client.search(query, in: key.mailbox, before: before)
            }
            return try await client.conversations(in: key.mailbox ?? "inbox", before: before)
        }
    }

    // MARK: A conversation

    func conversation(_ id: Int64) -> MailConversation? { conversations[id] }

    /// Reads a conversation, and marks it read, as opening one does on the web. Gives back the conversation as it
    /// was read, before that, which says what was unread.
    @discardableResult
    func open(_ id: Int64) async throws -> MailConversation {
        let conversation = try await ask { try await $0.conversation(id) }
        conversations[id] = conversation
        if conversation.messages.contains(where: \.unread) {
            setRead(id, true)
            // Not waited for: the conversation shows at once, and goes back to unread if the host refuses,
            // unless read or unread has been asked for since. That's what it is now.
            let token = UUID()
            let task = Task {
                do {
                    _ = try await ask { try await $0.act(.read, conversations: [id]) }
                } catch {
                    if markingRead[id]?.token == token { setRead(id, false) }
                }
                if markingRead[id]?.token == token { markingRead[id] = nil }
            }
            markingRead[id] = MarkingRead(token: token, task: task)
        }
        return conversation
    }

    /// Lets go of a conversation once nothing shows it.
    func close(_ id: Int64) {
        conversations[id] = nil
    }

    // MARK: Acting

    /// What can be done to a conversation from where it's looked at, by the same rules as the web's toolbar.
    struct Choices {
        var archive = false
        var junk = false
        var notJunk = false
        var putBack = false
        var deleteForever = false
        var delete = false
        var star = false
        var unstar = false
        var readOrUnread = false
        /// Folders to move it to, by their names at the provider.
        var folders: [String] = []
        /// Gmail labels it hasn't, to add.
        var labels: [String] = []
        /// Gmail labels it has, to take off.
        var labelled: [String] = []
        /// Its account was disconnected and its copy kept: it can be read, and its Trash emptied.
        var readOnly = false
    }

    /// What can be done to a conversation from a list, before it's opened: what the list says of it.
    func choices(for summary: MailConversationSummary, in mailbox: String?) -> Choices {
        let role = role(of: mailbox)
        let account = account(summary.account)
        var choices = Choices()
        guard account?.connected ?? true else {
            choices.readOnly = true
            choices.deleteForever = role == "trash"
            return choices
        }
        if role == "trash" {
            choices.putBack = true
            choices.deleteForever = true
            return choices
        }
        choices.archive = role == "inbox" || summary.labels.contains(#"\Inbox"#)
        choices.delete = true
        choices.junk = role != "junk"
        choices.notJunk = role == "junk"
        choices.star = !summary.flagged
        choices.unstar = summary.flagged
        choices.readOrUnread = true
        choices.folders = folders(for: account, besides: mailbox)
        return choices
    }

    /// What can be done to an open conversation: from its messages, which say exactly where each is.
    func choices(for conversation: MailConversation, in mailbox: String?) -> Choices {
        let role = role(of: mailbox)
        let account = account(conversation.account)
        let messages = conversation.messages
        // Open from Trash, what's done is to what's in it; elsewhere, Trash is all there is only when all of it is.
        let inTrash = role == "trash"
            ? messages.contains { $0.deletedAt != nil }
            : !messages.isEmpty && messages.allSatisfy { $0.deletedAt != nil }
        var choices = Choices()
        guard account?.connected ?? true else {
            choices.readOnly = true
            choices.deleteForever = inTrash
            return choices
        }
        if inTrash {
            choices.putBack = true
            choices.deleteForever = true
            return choices
        }
        let outside = messages.filter { $0.deletedAt == nil }
        let starred = outside.contains(where: \.flagged)
        let labels = Set(outside.flatMap(\.labels)).filter { !$0.hasPrefix(#"\"#) }.sorted()
        choices.archive = outside.contains(where: \.inInbox)
        choices.delete = true
        choices.junk = role != "junk"
        choices.notJunk = role == "junk"
        choices.star = !starred
        choices.unstar = starred
        choices.readOrUnread = true
        if account?.gmail == true {
            choices.labels = (account?.mailboxes.compactMap(\.label) ?? []).filter { !labels.contains($0) }
            choices.labelled = labels
        } else {
            choices.folders = folders(for: account, besides: mailbox)
        }
        return choices
    }

    private func folders(for account: MailAccountMailboxes?, besides mailbox: String?) -> [String] {
        guard let account, !account.gmail else { return [] }
        return account.mailboxes.filter { $0.id != mailbox }.compactMap(\.folder)
    }

    /// Does something to a conversation: shown at once, here and in every list, then asked of the host,
    /// which does it in the copy at once and at the provider at its next look. Refused, the conversation is
    /// put back as it was and the host's words are shown.
    func act(_ action: MailAction, on id: Int64, folder: String? = nil, label: String? = nil) async {
        let rowsBefore = lists.compactMapValues { $0.conversations.first { $0.id == id } }
        let conversationBefore = conversations[id]
        apply(action, to: id, label: label)
        let rowsShown = lists.compactMapValues { $0.conversations.first { $0.id == id } }
        let conversationShown = conversations[id]
        if action == .read || action == .unread, let earlier = markingRead.removeValue(forKey: id) {
            // After the read that opening it asked for, so the host has them in the order they were asked,
            // and that one failing doesn't undo this.
            await earlier.task.value
        }
        do {
            _ = try await ask { try await $0.act(action, conversations: [id], folder: folder, label: label) }
        } catch is CancellationError {
        } catch {
            putBack(id, rows: rowsBefore, shown: rowsShown, conversation: conversationBefore, shown: conversationShown)
            failure = Self.words(error)
        }
    }

    /// Undoes what an action showed of one conversation, in the lists as they are now: everything else in
    /// them, and whatever was read again from the host while it was asked, stays.
    private func putBack(_ id: Int64, rows before: [ListKey: MailConversationSummary],
                         shown: [ListKey: MailConversationSummary],
                         conversation: MailConversation?, shown conversationShown: MailConversation?) {
        for (key, row) in before {
            guard var list = lists[key] else { continue }
            if let index = list.conversations.firstIndex(where: { $0.id == id }) {
                // Still as the action showed it. Otherwise it's been read again, and that's how it is.
                guard list.conversations[index] == shown[key] else { continue }
                list.conversations[index] = row
            } else if shown[key] == nil {
                // Taken out by the action: back where its date puts it.
                let index = list.conversations.firstIndex { $0.latest < row.latest } ?? list.conversations.endIndex
                list.conversations.insert(row, at: index)
            } else {
                // Taken out since, by the host's answer.
                continue
            }
            lists[key] = list
        }
        if let conversationShown, conversations[id] == conversationShown {
            conversations[id] = conversation
        }
    }

    /// What an action does, as far as the lists can tell before the host says.
    private func apply(_ action: MailAction, to id: Int64, label: String?) {
        switch action {
        case .read, .unread:
            setRead(id, action == .read)
        case .flag, .unflag:
            change(id) { summary in summary.with(flagged: action == .flag) }
            if let conversation = conversations[id] {
                conversations[id] = conversation.with { $0.with(flagged: action == .flag) }
            }
        case .label, .unlabel:
            break
        case .archive, .delete, .restore, .forget, .spam, .notspam, .move:
            // Gone from where it's looked at; where it turns up, the changes from the host say.
            for (key, list) in lists where list.conversations.contains(where: { $0.id == id }) {
                guard leaves(action, key) else { continue }
                lists[key]?.conversations.removeAll { $0.id == id }
            }
        }
    }

    /// Whether an action takes a conversation out of a list: archiving out of the inbox, deleting out of
    /// anything but Trash, and so on. What a search found stays, until the host says otherwise.
    private func leaves(_ action: MailAction, _ key: ListKey) -> Bool {
        guard key.query == nil else { return action == .forget }
        let role = role(of: key.mailbox)
        switch action {
        case .archive: return role == "inbox"
        case .delete: return role != "trash"
        case .spam: return role != "junk"
        case .restore, .forget: return role == "trash"
        case .notspam: return role == "junk"
        // Out of the folder it was in; Starred and All Mail still hold it.
        case .move: return role != "starred" && role != "all"
        default: return false
        }
    }

    private func setRead(_ id: Int64, _ read: Bool) {
        change(id) { $0.with(unread: !read) }
        if let conversation = conversations[id] {
            conversations[id] = conversation.with { $0.with(unread: !read) }
        }
    }

    private func change(_ id: Int64, _ update: (MailConversationSummary) -> MailConversationSummary) {
        for (key, list) in lists {
            guard let index = list.conversations.firstIndex(where: { $0.id == id }) else { continue }
            lists[key]?.conversations[index] = update(list.conversations[index])
        }
    }

    // MARK: Attachments

    /// Opens an attachment in Quick Look, downloading it first unless it's here already.
    func open(_ attachment: MailAttachment, of message: Int64) {
        openTask?.cancel()
        failure = nil
        let folder = attachments.appending(path: "\(message)-\(attachment.part)", directoryHint: .isDirectory)
        let file = folder.appending(path: Self.fileName(attachment))
        if FileManager.default.fileExists(atPath: file.path) {
            // The one that was downloading is cancelled above; its banner shouldn't stay up over a file
            // that's already here.
            opening = nil
            preview = file
            return
        }
        opening = Opening(message: message, attachment: attachment, expected: attachment.size)
        let client = self.client
        let transfers = self.transfers
        openTask = Task {
            do {
                let downloaded = try await transfers.download(
                    client.attachmentRequest(message: message, part: attachment.part), expectedBytes: attachment.size
                ) { received, expected in
                    Task { @MainActor in self.progress(message, attachment, received: received, expected: expected) }
                }
                try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                try? FileManager.default.removeItem(at: file)
                try FileManager.default.moveItem(at: downloaded, to: file)
                // As files opened from My files are: unreadable while the phone is locked.
                try? FileManager.default.setAttributes(
                    [.protectionKey: FileProtectionType.completeUnlessOpen], ofItemAtPath: file.path)
                guard !Task.isCancelled, opening?.attachment == attachment, opening?.message == message else { return }
                opening = nil
                preview = file
            } catch is CancellationError {
            } catch UncloudError.signedOut(let message) {
                signedOut(message)
            } catch {
                guard opening?.attachment == attachment else { return }
                opening = nil
                failure = Self.words(error)
            }
        }
    }

    func cancelOpening() {
        openTask?.cancel()
        openTask = nil
        opening = nil
    }

    private func progress(_ message: Int64, _ attachment: MailAttachment, received: Int64, expected: Int64?) {
        guard opening?.message == message, opening?.attachment == attachment else { return }
        opening?.received = received
        if let expected { opening?.expected = expected }
    }

    /// A name to keep it under that's only ever a name: never a path, never hidden.
    private static func fileName(_ attachment: MailAttachment) -> String {
        let name = (attachment.name ?? "").replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
            .trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        return name.isEmpty ? "Attachment" : name
    }

    // MARK: Staying current

    /// Asks the host what's changed, again each time it answers, for as long as the task runs: while the
    /// Mail tab is on screen and the app is in front. What changed is read again where it's shown.
    func stayCurrent() async {
        if mailboxes == nil { await loadMailboxes() }
        var waitBeforeAsking: Duration = .zero
        while !Task.isCancelled {
            if waitBeforeAsking > .zero {
                try? await Task.sleep(for: waitBeforeAsking)
                if Task.isCancelled { return }
            }
            guard let since = cursor else {
                await loadMailboxes()
                waitBeforeAsking = .seconds(5)
                continue
            }
            do {
                let changes = try await ask { try await $0.mailChanges(since: since) }
                waitBeforeAsking = .zero
                updatedAt = .now
                if changes.reset { rebuilds += 1 }
                let complete = if changes.reset || changes.many {
                    await readEverythingAgain()
                } else if !changes.conversations.isEmpty {
                    await readAgain(changes.conversations)
                } else {
                    true
                }
                // On from here only once what changed has been read again. Otherwise the same changes are asked for
                // again in a little while, and what couldn't be read is tried again.
                if complete {
                    cursor = changes.cursor
                } else {
                    waitBeforeAsking = .seconds(10)
                }
            } catch is CancellationError {
                return
            } catch {
                // The host couldn't be reached just now: try again a little later, without saying so.
                waitBeforeAsking = .seconds(10)
            }
        }
    }

    /// Everything shown, read again: false if any of it couldn't be, for now.
    private func readEverythingAgain() async -> Bool {
        var complete = await loadMailboxes()
        for key in lists.keys {
            let shown = lists[key]?.conversations.count ?? 0
            guard await load(key) else {
                complete = false
                continue
            }
            // As far down as was shown, as the web does, so the rows below the first page don't go.
            while let list = lists[key], list.conversations.count < shown, let next = list.next {
                guard await loadMore(key) else {
                    complete = false
                    break
                }
                // No further: the host refused, or a page the person asked for is on its way.
                if lists[key]?.next == next { break }
            }
        }
        for id in conversations.keys where !(await refreshed(id)) { complete = false }
        return complete
    }

    /// Conversations that changed: the mailboxes' counts, each list's first page again (which is where new
    /// mail arrives), those further down asked about by themselves, and any open conversation.
    /// Conversations that changed: false if any of what shows them couldn't be read again, for now.
    private func readAgain(_ ids: [Int64]) async -> Bool {
        var complete = await loadMailboxes()
        let changed = Set(ids)
        for (key, list) in lists {
            let shownBefore = list.conversations
            // Not read: the list stays as it was, rows further down too, until it's tried again.
            guard await load(key) else {
                complete = false
                continue
            }
            guard let firstPage = lists[key].map({ Set($0.conversations.map(\.id)) }) else { continue }
            // Further down than the first page: kept, but asked about if they changed.
            let further = shownBefore.filter { !firstPage.contains($0.id) }
            guard !further.isEmpty else { continue }
            let askAbout = further.filter { changed.contains($0.id) }.map(\.id)
            // What the host said of them; nil if it couldn't be asked, when they stay as they were.
            var answered: [Int64: MailConversationSummary]? = [:]
            if !askAbout.isEmpty {
                do {
                    let page = try await ask { try await $0.conversations(askAbout, in: key.mailbox, matching: key.query) }
                    answered = Dictionary(page.conversations.map { ($0.id, $0) }, uniquingKeysWith: { $1 })
                } catch {
                    answered = nil
                    if Self.passing(error) { complete = false }
                }
            }
            // Into the list as it is after that ask, the way a next page goes in: a row archived meanwhile
            // stays gone, a page loaded meanwhile stays, and what's already there isn't shown twice.
            guard var now = lists[key] else { continue }
            var have = Set(now.conversations.map(\.id))
            for summary in further where !have.contains(summary.id) {
                if changed.contains(summary.id), let answered {
                    // Not in the answer: no longer in this mailbox, or no longer matching.
                    if let fresh = answered[summary.id] { now.conversations.append(fresh) }
                } else {
                    now.conversations.append(summary)
                }
                have.insert(summary.id)
            }
            now.next = list.next
            lists[key] = now
        }
        for id in conversations.keys where changed.contains(id) {
            if !(await refreshed(id)) { complete = false }
        }
        return complete
    }

    /// An open conversation read again: false only when it couldn't be, for now.
    private func refreshed(_ id: Int64) async -> Bool {
        do {
            try await refresh(id)
            return true
        } catch {
            return !Self.passing(error)
        }
    }

    private func refresh(_ id: Int64) async throws {
        do {
            conversations[id] = try await ask { try await $0.conversation(id) }
        } catch UncloudError.refused(status: 404, _) {
            // Gone: deleted forever, or the index was rebuilt. The screen showing it says so.
            conversations[id] = nil
        }
    }

    // MARK: Writing

    /// Opens the sheet to write a message, with the accounts as they are now, aliases and all.
    func write(_ start: Compose.Start) async {
        // Already writing one: a second tap doesn't put another in its place.
        guard composing == nil else { return }
        await loadAccounts()
        guard composing == nil else { return }
        guard let accounts else {
            failure = "Uncloud couldn’t read your mail accounts just now. Try again."
            return
        }
        guard !accounts.isEmpty else {
            failure = "Connect a mail account in Uncloud in your browser first, then write from here."
            return
        }
        composing = Compose(start: start, accounts: accounts, mail: self)
    }

    /// A kept draft, opened again where it was written. The host finds what it answers again if need be.
    func openDraft(_ id: String) async {
        do {
            let draft = try await ask { try await $0.mailDraft(id) }
            await write(.draft(draft))
        } catch UncloudError.refused(status: 404, _) {
            await loadDrafts()
            failure = "That draft isn’t here any more."
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// Throws a kept draft away, from the list.
    func deleteDraft(_ id: String) async {
        drafts?.removeAll { $0.id == id }
        do {
            try await ask { try await $0.deleteMailDraft(id) }
        } catch UncloudError.refused(status: 404, _) {
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
        await loadDrafts()
    }

    // MARK: Asking the host

    /// Asks the host something, and ends the session here if the host has ended it.
    func ask<Value: Sendable>(_ question: @Sendable (UncloudClient) async throws -> Value) async throws -> Value {
        do {
            return try await question(client)
        } catch UncloudError.signedOut(let message) {
            signedOut(message)
            throw CancellationError()
        }
    }

    /// Whether a failure was the host not being reached, or not coping, which asking again later can mend: not an
    /// answer, as a refusal is.
    static func passing(_ error: any Error) -> Bool {
        switch error {
        case UncloudError.unreachable: true
        case UncloudError.refused(let status, _): status >= 500
        case is CancellationError: true
        default: false
        }
    }

    static func words(_ error: any Error) -> String {
        (error as? LocalizedError)?.errorDescription ?? "Uncloud couldn’t do that. Try again."
    }
}

extension MailConversationSummary {
    func with(unread: Bool? = nil, flagged: Bool? = nil) -> MailConversationSummary {
        MailConversationSummary(id: id, account: account, subject: subject, from: from, snippet: snippet, messages: messages,
                                unread: unread ?? self.unread, flagged: flagged ?? self.flagged, attachments: attachments,
                                latest: latest, labels: labels)
    }
}

extension MailConversation {
    /// The same conversation with each message outside Trash changed, as an action changes them.
    func with(_ change: (MailMessage) -> MailMessage) -> MailConversation {
        MailConversation(id: id, account: account, subject: subject,
                         messages: messages.map { $0.deletedAt == nil ? change($0) : $0 })
    }
}
