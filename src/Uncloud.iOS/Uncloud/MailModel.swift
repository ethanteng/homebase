import Foundation
import Observation
import UIKit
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
    /// Drafts kept on the host, newest first, as the host last said.
    private var keptDrafts: [MailDraftSummary]?
    /// Messages on their way, whose drafts are out of Drafts while they go.
    private(set) var outbox = MailOutbox()
    /// The drafts read again while the host is still sending some of them.
    @ObservationIgnored private var draftsAgain: Task<Void, Never>?
    /// How many sends have been started. An earlier one finishing afterwards doesn't speak over a later one.
    @ObservationIgnored private var sendsStarted = 0
    /// A send that couldn't go, kept on screen until it's dismissed or another is started. A success must not cover it.
    private(set) var failedSend = false
    /// The message being written, in the sheet over the tab.
    var composing: Compose?
    /// A line said for a moment over the tab: what was sent, or kept.
    var notice: String?
    /// A conversation is on screen, with its own bar along the bottom in place of the tab bar.
    var conversationShown = false
    /// The host couldn't be reached the last time it was asked: what's shown is what this phone kept, and
    /// nothing can be changed until it answers again.
    private(set) var unreachable = false
    /// How many times the copy's index has been rebuilt while the tab was open, which numbers messages
    /// afresh: a reply being written can't trust the number of the message it answers after that.
    @ObservationIgnored private(set) var rebuilds = 0

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored let client: UncloudClient
    /// What this phone keeps of the person's mail, to show at once and to read when the host can't be reached.
    @ObservationIgnored let cache: MailCache
    @ObservationIgnored private let attachments: URL
    /// Whether the host has given the mailboxes since the tab opened, rather than the phone's own copy.
    @ObservationIgnored private var mailboxesRead = false
    /// Lists and conversations shown as the phone kept them, not yet read again from the host.
    @ObservationIgnored private var staleLists: Set<ListKey> = []
    @ObservationIgnored private var staleConversations: Set<Int64> = []
    /// Conversations opened while the host couldn't be reached, and not yet marked read.
    @ObservationIgnored private var openedAway: Set<Int64> = []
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
    ///   - cache: what's kept of the person's mail, there until they sign out.
    ///   - signedOut: told when the host has ended the session, with what it said.
    init(client: UncloudClient, attachments: URL, cache: MailCache, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.attachments = attachments
        self.cache = cache
        self.signedOut = signedOut
    }

    /// Whether the mailboxes shown are the host's, read since the tab opened, or only the phone's own copy.
    var needsMailboxes: Bool { !mailboxesRead }

    /// Drafts kept on the host, newest first: shown at the top of Drafts, but for those being sent.
    var drafts: [MailDraftSummary]? { keptDrafts.map(outbox.shown) }

    /// Something's being sent, which is said while nothing else is.
    var sending: Bool { outbox.isSending }

    // MARK: Mailboxes

    /// Reads the mailboxes again: false only when the host couldn't be reached or couldn't cope, which asking
    /// again later can mend.
    @discardableResult
    func loadMailboxes() async -> Bool {
        await restoreKept()
        do {
            let boxes = try await ask { try await $0.mailboxes() }
            mailboxes = boxes
            mailboxesFailure = nil
            mailboxesRead = true
            await begin(at: boxes.cursor)
            updatedAt = .now
            await cache.keep(boxes, as: Kept.mailboxes)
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
        guard let fresh = try? await ask({ try await $0.mailAccounts() }) else { return }
        accounts = fresh
        await cache.keep(fresh, as: Kept.accounts)
    }

    /// The accounts last read, shown at once, then what the host says now. Settings opens them even when the host
    /// can't be reached, as the mailboxes are shown from what the phone kept.
    func refreshAccounts() async {
        if accounts == nil, let kept = await cache.kept([MailAccount].self, named: Kept.accounts), accounts == nil {
            accounts = kept.value
        }
        await loadAccounts()
    }

    func loadDrafts() async {
        guard let fresh = try? await ask({ try await $0.mailDrafts() }) else { return }
        keptDrafts = fresh
        await cache.keep(fresh, as: Kept.drafts)
        // Drafts the host is sending for another device, or for this app before it was opened again: read again until
        // they've gone, or come back because they couldn't.
        draftsAgain?.cancel()
        if fresh.contains(where: \.sending) {
            draftsAgain = Task { [weak self] in
                try? await Task.sleep(for: .seconds(3))
                guard !Task.isCancelled else { return }
                await self?.loadDrafts()
            }
        }
    }

    /// What this phone kept, shown until the host answers: the mailboxes, as they were when last read, the
    /// accounts and the drafts. Never where changes were read up to: that comes from the host.
    private func restoreKept() async {
        if mailboxes == nil, let kept = await cache.kept(MailMailboxes.self, named: Kept.mailboxes), mailboxes == nil {
            mailboxes = kept.value
            if updatedAt == nil { updatedAt = kept.saved }
        }
        if accounts == nil, let kept = await cache.kept([MailAccount].self, named: Kept.accounts), accounts == nil {
            accounts = kept.value
        }
        if keptDrafts == nil, let kept = await cache.kept([MailDraftSummary].self, named: Kept.drafts), keptDrafts == nil {
            keptDrafts = kept.value
        }
    }

    /// The names things are kept under.
    private enum Kept {
        static let mailboxes = "mailboxes"
        static let accounts = "accounts"
        static let drafts = "drafts"
        static func list(_ mailbox: String) -> String { "lists/\(mailbox)" }
        static func conversation(_ id: Int64) -> String { "conversations/\(id)" }
    }

    /// A mailbox's list as it's kept: the rows shown, up to `keptMost`, and where it carries on after them.
    private struct KeptList: Codable, Sendable {
        let conversations: [MailConversationSummary]
        let next: String?
    }

    private static let keptMost = 200

    /// Keeps a mailbox's list as it's shown. A search isn't kept.
    private func keep(_ key: ListKey) async {
        guard key.query == nil, let mailbox = key.mailbox, let list = lists[key], list.loaded else { return }
        let rows = Array(list.conversations.prefix(Self.keptMost))
        let kept = KeptList(conversations: rows, next: rows.count == list.conversations.count ? list.next : nil)
        await cache.keep(kept, as: Kept.list(mailbox))
    }

    private func keepConversation(_ id: Int64) async {
        guard let conversation = conversations[id] else { return }
        await cache.keep(conversation, as: Kept.conversation(id))
    }

    /// Lets go of a conversation this phone kept, and of each of its messages' pages. Deleted for good, or
    /// gone from the copy, it shouldn't still be readable here.
    private func forgetKept(_ id: Int64) async {
        await cache.forgetParts(of: id)
        await cache.forget(Kept.conversation(id))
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
        // Shown at once as this phone kept it, until the host answers.
        if lists[key]?.loaded != true, key.query == nil, let mailbox = key.mailbox,
           let kept = await cache.kept(KeptList.self, named: Kept.list(mailbox)), lists[key]?.loaded != true {
            var list = lists[key] ?? List()
            list.conversations = kept.value.conversations
            list.next = kept.value.next
            list.loaded = true
            lists[key] = list
            staleLists.insert(key)
        }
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
            staleLists.remove(key)
            await begin(at: page.cursor)
            await keep(key)
            return true
        } catch is CancellationError {
            // The screen went away, or the host ended the session. Not a failure of this list: the next
            // time it's shown it asks again, which a failure recorded here would skip.
            return false
        } catch {
            lists[key, default: List()].failure = Self.words(error)
            lists[key, default: List()].loaded = true
            // A refusal won't be different next time. Not getting through might, so a kept list stays to be
            // read again once the host answers.
            if !Self.passing(error) { staleLists.remove(key) }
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
            await keep(key)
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
        let conversation: MailConversation
        do {
            conversation = try await ask { try await $0.conversation(id) }
        } catch UncloudError.refused(status: 404, let message) {
            // Gone: deleted forever, or the index was rebuilt. Not shown as the phone kept it, and not kept.
            await forgetKept(id)
            conversations[id] = nil
            staleConversations.remove(id)
            throw UncloudError.refused(status: 404, message: message)
        } catch {
            // The host can't be reached: as this phone kept it, if it did. Marked read once the host answers, if
            // it's still open then.
            if case UncloudError.unreachable = error, let kept = await restore(id) {
                openedAway.insert(id)
                return kept
            }
            throw error
        }
        conversations[id] = conversation
        staleConversations.remove(id)
        openedAway.remove(id)
        await keepConversation(id)
        markRead(id, conversation)
        return conversation
    }

    /// Marks a conversation read as it's opened, if anything in it is unread. Not waited for: it shows read at
    /// once, and goes back to unread if the host refuses, unless read or unread has been asked for since.
    /// That's what it is now.
    private func markRead(_ id: Int64, _ conversation: MailConversation) {
        guard conversation.messages.contains(where: \.unread) else { return }
        setRead(id, true)
        let token = UUID()
        let task = Task {
            do {
                _ = try await ask { try await $0.act(.read, conversations: [id]) }
                await keepConversation(id)
            } catch {
                if markingRead[id]?.token == token { setRead(id, false) }
            }
            if markingRead[id]?.token == token { markingRead[id] = nil }
        }
        markingRead[id] = MarkingRead(token: token, task: task)
    }

    /// The conversation as this phone kept it, to show at once while the host is asked.
    func restore(_ id: Int64) async -> MailConversation? {
        if let shown = conversations[id] { return shown }
        guard let kept = await cache.kept(MailConversation.self, named: Kept.conversation(id)) else { return nil }
        if conversations[id] == nil {
            conversations[id] = kept.value
            staleConversations.insert(id)
        }
        return conversations[id]
    }

    /// Whether a list needs asking for: never read, or shown only as the phone kept it.
    func needsLoading(_ key: ListKey) -> Bool {
        lists[key]?.loaded != true || staleLists.contains(key)
    }

    /// Takes the host's cursor the first time it answers. Changes from before it are never told, so anything shown
    /// from the phone's copy until now is read again from the host.
    private func begin(at cursor: Int64) async {
        guard self.cursor == nil else { return }
        self.cursor = cursor
        await catchUpKept()
    }

    /// Lists and conversations shown from what this phone kept, read from the host. Asked when the first cursor
    /// arrives, and again after that: a look that didn't get through isn't in the changes feed, which only says
    /// what changed since that cursor.
    private func catchUpKept() async {
        for key in Array(staleLists) { await load(key) }
        for id in Array(staleConversations) where conversations[id] != nil { _ = await refreshed(id) }
    }

    /// Lets go of a conversation once nothing shows it.
    func close(_ id: Int64) {
        conversations[id] = nil
        staleConversations.remove(id)
        // Left before the host answered: it stays as it is there, as nothing done without the host is kept to do.
        openedAway.remove(id)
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

        /// While the host can't be reached: it can be read, as this phone kept it, and nothing else.
        static var nothing: Choices {
            var choices = Choices()
            choices.readOnly = true
            return choices
        }
    }

    /// What can be done to a conversation from a list, before it's opened: what the list says of it.
    func choices(for summary: MailConversationSummary, in mailbox: String?) -> Choices {
        guard !unreachable else { return .nothing }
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
        guard !unreachable else { return .nothing }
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
        guard !unreachable else {
            failure = Self.unreachableWords
            return
        }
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
            // Kept as it is now, so what's read without the host shows it done.
            for key in lists.keys { await keep(key) }
            if action == .forget { await forgetKept(id) } else { await keepConversation(id) }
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
                // What the phone kept and hasn't yet read back. The feed above doesn't mention it.
                await catchUpKept()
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
            await keep(key)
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
            let conversation = try await ask { try await $0.conversation(id) }
            conversations[id] = conversation
            staleConversations.remove(id)
            await keepConversation(id)
            // Opened while the host couldn't be reached, and still open: read now, as opening it is.
            if openedAway.remove(id) != nil { markRead(id, conversation) }
        } catch UncloudError.refused(status: 404, _) {
            // Gone: deleted forever, or the index was rebuilt. The screen showing it says so.
            await forgetKept(id)
            conversations[id] = nil
            staleConversations.remove(id)
            openedAway.remove(id)
        }
    }

    // MARK: Writing

    /// Opens the sheet to write a message, with the accounts as they are now, aliases and all.
    func write(_ start: Compose.Start) async {
        // Already writing one: a second tap doesn't put another in its place.
        guard composing == nil else { return }
        guard !unreachable else {
            failure = Self.unreachableWords
            return
        }
        await loadAccounts()
        guard composing == nil else { return }
        guard let accounts else {
            failure = "Couldn’t load your mail accounts. Try again."
            return
        }
        guard !accounts.isEmpty else {
            failure = "Connect a mail account from Uncloud in your browser first, then you can write from here."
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
        keptDrafts?.removeAll { $0.id == id }
        do {
            try await ask { try await $0.deleteMailDraft(id) }
        } catch UncloudError.refused(status: 404, _) {
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
        await loadDrafts()
    }

    /// Sends a message kept as a draft, its sheet closed, so a big one doesn't hold the person up while the host
    /// passes it on (docs/mail.md, Writing and sending). *Sending…* is said meanwhile, then who it went to. One that
    /// can't go opens again as it was kept, saying why, unless something else is being written by then: that stays
    /// open, and this one waits in Drafts.
    func send(_ message: MailOutgoing) {
        composing = nil
        // Sending… is said at once, over whatever was said before.
        notice = nil
        failedSend = false
        sendsStarted += 1
        let order = sendsStarted
        outbox.begin(message.draft)
        Task {
            // Put away meanwhile, the app has what time iOS gives it to hear how it went.
            let awake = Awake("Sending mail")
            defer { awake.end() }
            let outcome = await MailOutbox.send(
                message,
                sending: { message in try await self.ask { try await $0.sendMail(message) } },
                reading: { id in try await self.ask { try await $0.mailDraft(id) } },
                writing: { self.composing != nil })
            outbox.end(message.draft)
            switch outcome {
            case .sent(let words):
                // An earlier send answering after a later one, or after one that couldn't go, doesn't speak over it.
                if order == sendsStarted && !failedSend { notice = words }
            case .notSent(let words):
                failedSend = true
                notice = words
            case .reopen(let draft, let why):
                if let accounts, !accounts.isEmpty, composing == nil {
                    let compose = Compose(start: .draft(draft), accounts: accounts, mail: self)
                    compose.failure = why
                    composing = compose
                } else {
                    failedSend = true
                    notice = MailOutbox.waiting(why)
                }
            case .stopped:
                break
            }
            await loadDrafts()
        }
    }

    /// The line over the tab was dismissed, so a send that finishes afterwards may say how it went.
    func dismissNotice() {
        notice = nil
        failedSend = false
    }

    // MARK: Asking the host

    /// Asks the host something, and ends the session here if the host has ended it. Notes whether the host could be
    /// reached, which decides whether anything can be changed.
    func ask<Value: Sendable>(_ question: @Sendable (UncloudClient) async throws -> Value) async throws -> Value {
        do {
            let answer = try await question(client)
            if unreachable { unreachable = false }
            return answer
        } catch UncloudError.signedOut(let message) {
            signedOut(message)
            throw CancellationError()
        } catch {
            if case UncloudError.unreachable = error, !unreachable { unreachable = true }
            throw error
        }
    }

    /// Why nothing can be changed just now.
    static let unreachableWords = "Can’t reach Uncloud right now, so nothing can be changed. Try again in a moment."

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

/// Time iOS gives an app put away to finish something it started, given back once it's done or the time is up.
@MainActor
private final class Awake {
    private var task = UIBackgroundTaskIdentifier.invalid

    init(_ name: String) {
        task = UIApplication.shared.beginBackgroundTask(withName: name) { [weak self] in self?.end() }
    }

    func end() {
        guard task != .invalid else { return }
        UIApplication.shared.endBackgroundTask(task)
        task = .invalid
    }
}
