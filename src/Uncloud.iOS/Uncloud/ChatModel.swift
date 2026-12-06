import Foundation
import Observation
import UIKit
import UncloudKit

/// The household's chat, as the Chat tab shows it (docs/chat.md, The iPhone app): the person's conversations, the
/// messages of the ones opened, and what they write. It stays current by asking the host what's changed, as the web app
/// does, while the tab is on screen and the app is in front.
@MainActor
@Observable
final class ChatModel {
    /// One conversation's messages, as far as they've been read: the newest, and as many earlier as were asked for.
    struct Thread {
        var messages: [ChatMessage] = []
        var people: [String: ChatPerson] = [:]
        /// Whether there are earlier ones to show.
        var more = false
        var loaded = false
        var loadingEarlier = false
        var failure: String?
    }

    /// An attachment on its way down, opened in Quick Look as soon as it arrives.
    struct Opening: Equatable {
        let attachment: ChatAttachment
        var received: Int64 = 0
        var expected: Int64?
    }

    /// What's being written in a conversation, kept while another is looked at.
    struct Draft {
        var text = ""
        var chosen: [ChatChosen] = []
    }

    private(set) var overview: ChatOverview?
    private(set) var overviewFailure: String?
    private(set) var threads: [String: Thread] = [:]
    private(set) var opening: Opening?
    /// The downloaded attachment Quick Look is showing.
    var preview: URL?
    /// Why the last thing done didn't work.
    var failure: String?
    /// A line said for a moment over the tab.
    var notice: String?
    /// The host couldn't be reached the last time it was asked.
    private(set) var unreachable = false
    @ObservationIgnored var drafts: [String: Draft] = [:]

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored let client: UncloudClient
    @ObservationIgnored private let attachments: URL
    @ObservationIgnored private let signedOut: (String) -> Void
    @ObservationIgnored private let transfers = Transfers()
    @ObservationIgnored private var openTask: Task<Void, Never>?
    @ObservationIgnored private let pictures = NSCache<NSString, UIImage>()
    /// How far each conversation has been told it was read, so the same isn't said twice.
    @ObservationIgnored private var toldRead: [String: Int64] = [:]
    /// Conversations whose first page is on its way.
    @ObservationIgnored private var firstPages: Set<String> = []
    /// A change named one of those before its page had landed, so it has to be read again once the page is here.
    /// Otherwise that change is the one nobody reads: the cursor moves on, and the page was asked for before it.
    @ObservationIgnored private var pending: Set<String> = []
    /// Pending reads that start again from the newest, because what changed was too much to follow on from.
    @ObservationIgnored private var pendingAfresh: Set<String> = []

    /// How many pages of a hundred a conversation is read again through to catch up, before it's read afresh.
    private static let mostPages = 10

    init(client: UncloudClient, attachments: URL, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.attachments = attachments
        self.signedOut = signedOut
        pictures.totalCostLimit = 64 * 1024 * 1024
    }

    // MARK: The list

    var me: ChatPerson? { overview?.me }

    /// Everybody the person can see, with whoever's named in the conversations they've opened.
    var people: [String: ChatPerson] {
        var everybody: [String: ChatPerson] = [:]
        for thread in threads.values { everybody.merge(thread.people) { _, new in new } }
        for person in overview?.people ?? [] { everybody[person.id] = person }
        if let me { everybody[me.id] = me }
        return everybody
    }

    /// Who can be written to or added: accounts with Chat, not the person themself.
    var others: [ChatPerson] {
        (overview?.people ?? []).filter { $0.active && !$0.guest && $0.id != me?.id }
    }

    func conversation(_ id: String) -> ChatConversation? {
        overview?.conversations.first { $0.id == id } ?? overview?.channels.first { $0.id == id }
    }

    @discardableResult
    func load() async -> Bool {
        do {
            overview = try await ask { try await $0.chat() }
            overviewFailure = nil
            return true
        } catch is CancellationError {
            return false
        } catch {
            if overview == nil { overviewFailure = Self.words(error) }
            return false
        }
    }

    // MARK: Staying current

    /// Asks the host what's changed, again each time it answers, for as long as the task runs. What changed is read
    /// again where it's shown.
    func stayCurrent() async {
        if overview == nil { await load() }
        var since = overview?.cursor
        var waitBeforeAsking: Duration = .zero
        while !Task.isCancelled {
            if waitBeforeAsking > .zero {
                try? await Task.sleep(for: waitBeforeAsking)
                if Task.isCancelled { return }
            }
            guard let cursor = since else {
                if await load() { since = overview?.cursor }
                waitBeforeAsking = .seconds(5)
                continue
            }
            do {
                let changes = try await ask { try await $0.chatChanges(since: cursor) }
                waitBeforeAsking = .zero
                var complete = true
                if changes.list || changes.many || changes.reset || !changes.conversations.isEmpty {
                    complete = await load()
                }
                let afresh = changes.many || changes.reset
                // A page still on its way is read when it lands. One already loaded that couldn't be read is tried
                // again here, and the cursor stays put until that read works.
                for id in Array(pending) where threads[id]?.loaded == true {
                    if await refresh(id, afresh: pendingAfresh.contains(id)) {
                        pending.remove(id)
                        pendingAfresh.remove(id)
                    } else {
                        complete = false
                    }
                }
                var again: Set<String> = afresh ? Set(threads.keys) : Set(changes.conversations)
                if afresh { again.formUnion(firstPages) }
                for id in again {
                    if threads[id]?.loaded == true {
                        if !(await refresh(id, afresh: afresh)) { complete = false }
                    } else if firstPages.contains(id) {
                        pending.insert(id)
                        if afresh { pendingAfresh.insert(id) }
                    }
                }
                // On from here only once what changed has been read again. Otherwise the same changes are asked for
                // again in a little while, and what couldn't be read is tried again, as Mail does.
                if complete {
                    since = changes.cursor
                } else {
                    waitBeforeAsking = .seconds(10)
                }
            } catch is CancellationError {
                return
            } catch {
                // Not reachable just now: asked again a little later, without saying so.
                waitBeforeAsking = .seconds(10)
            }
        }
    }

    // MARK: A conversation

    /// The newest messages, the first time a conversation is opened.
    func open(_ id: String) async {
        if threads[id]?.loaded == true {
            if await refresh(id, afresh: pendingAfresh.contains(id)) {
                pending.remove(id)
                pendingAfresh.remove(id)
            }
            return
        }
        firstPages.insert(id)
        defer { firstPages.remove(id) }
        do {
            let page = try await ask { try await $0.chatMessages(in: id, limit: 50) }
            var thread = threads[id] ?? Thread()
            thread.messages = Self.merge(thread.messages, page.messages)
            thread.people.merge(page.people) { _, new in new }
            thread.more = page.more
            thread.loaded = true
            thread.failure = nil
            threads[id] = thread
            // What changed while this page was on its way: the page was asked for before it, so it isn't in there.
            if pending.contains(id) {
                if await refresh(id, afresh: pendingAfresh.contains(id)) {
                    pending.remove(id)
                    pendingAfresh.remove(id)
                }
            }
        } catch is CancellationError {
        } catch {
            threads[id, default: Thread()].failure = Self.words(error)
        }
    }

    /// Everything shown, read again from the oldest on, a hundred at a time until it's caught up: what's new however much
    /// there is, and what was edited or deleted anywhere among what's shown. Further behind than that, the newest are
    /// read afresh, as if it were opened again.
    @discardableResult
    func refresh(_ id: String, afresh: Bool = false) async -> Bool {
        guard let shown = threads[id], shown.loaded else { return true }
        let from = shown.messages.first?.id ?? 1
        var after = from - 1
        var read: [ChatMessage] = []
        var people: [String: ChatPerson] = [:]
        do {
            if !afresh {
                for _ in 0..<Self.mostPages {
                    let since = after
                    let page = try await ask { try await $0.chatMessages(in: id, after: since, limit: 100) }
                    read += page.messages
                    people.merge(page.people) { _, new in new }
                    if !page.more || page.messages.isEmpty {
                        let last = read.last?.id ?? after
                        var thread = threads[id] ?? shown
                        thread.messages = Self.merge(thread.messages.filter { $0.id < from || $0.id > last }, read)
                        thread.people.merge(people) { _, new in new }
                        threads[id] = thread
                        return true
                    }
                    after = page.messages.last!.id
                }
            }
            let latest = try await ask { try await $0.chatMessages(in: id, limit: 50) }
            var thread = Thread()
            thread.messages = latest.messages
            thread.people = latest.people
            thread.more = latest.more
            thread.loaded = true
            threads[id] = thread
            return true
        } catch {
            // Read again when the same change is asked for again, or the next time it's opened.
            return false
        }
    }

    func earlier(_ id: String) async {
        guard var thread = threads[id], thread.more, !thread.loadingEarlier, let first = thread.messages.first?.id else { return }
        thread.loadingEarlier = true
        threads[id] = thread
        defer { threads[id]?.loadingEarlier = false }
        do {
            let page = try await ask { try await $0.chatMessages(in: id, before: first, limit: 50) }
            threads[id]?.messages = Self.merge(page.messages, threads[id]?.messages ?? [])
            threads[id]?.people.merge(page.people) { _, new in new }
            threads[id]?.more = page.more
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// Says how far the person has read, once the newest is on screen: at once in the list, and then to the host.
    func read(_ id: String, to message: Int64) {
        guard let overview, let index = overview.conversations.firstIndex(where: { $0.id == id }) else { return }
        let conversation = overview.conversations[index]
        guard conversation.joined, message > max(conversation.readTo, toldRead[id] ?? 0) else { return }
        let before = toldRead[id]
        toldRead[id] = message
        var conversations = overview.conversations
        conversations[index] = conversation.read(to: message)
        self.overview = ChatOverview(cursor: overview.cursor, me: overview.me, conversations: conversations,
                                     channels: overview.channels, people: overview.people)
        Task {
            do {
                try await ask { try await $0.readChat(id, to: message) }
            } catch {
                // Not heard: forgotten as told, so the next time it's on screen says it again. The list, read again,
                // shows what the host still has as new.
                if toldRead[id] == message { toldRead[id] = before }
            }
        }
    }

    // MARK: Writing

    /// Sends a message, and shows it at once. False when it wasn't sent, with why in `failure`.
    func send(_ body: String, attachments: [String], in id: String) async -> Bool {
        do {
            let sent = try await ask { try await $0.sendChat(body, attachments: attachments, in: id) }
            threads[id, default: Thread()].messages = Self.merge(threads[id]?.messages ?? [], [sent])
            toldRead[id] = max(toldRead[id] ?? 0, sent.id)
            return true
        } catch is CancellationError {
            return false
        } catch {
            failure = Self.words(error)
            return false
        }
    }

    func edit(_ message: ChatMessage, body: String) async -> Bool {
        do {
            let edited = try await ask { try await $0.editChat(message.id, body: body) }
            threads[message.conversation]?.messages = Self.merge(threads[message.conversation]?.messages ?? [], [edited])
            return true
        } catch is CancellationError {
            return false
        } catch {
            failure = Self.words(error)
            return false
        }
    }

    func delete(_ message: ChatMessage) async {
        do {
            try await ask { try await $0.deleteChat(message.id) }
            await refresh(message.conversation)
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    func upload(_ data: Data, name: String) async throws -> ChatUpload {
        try await ask { try await $0.uploadChat(data, name: name) }
    }

    // MARK: Conversations

    /// Does something to a conversation, reads the list again, and says what happened; nil when it didn't work.
    @discardableResult
    func act<Value: Sendable>(_ said: String? = nil, _ work: @Sendable (UncloudClient) async throws -> Value) async -> Value? {
        do {
            let value = try await ask(work)
            await load()
            if let said { notice = said }
            return value
        } catch is CancellationError {
            return nil
        } catch {
            failure = Self.words(error)
            return nil
        }
    }

    // MARK: Attachments

    /// A picture sent in a conversation, kept while the app runs.
    func picture(_ attachment: ChatAttachment) async -> UIImage? {
        if let kept = pictures.object(forKey: attachment.id as NSString) { return kept }
        guard let data = try? await ask({ try await $0.chatAttachmentData(attachment.id) }),
              let image = UIImage(data: data)?.preparingForDisplay() ?? UIImage(data: data)
        else { return nil }
        pictures.setObject(image, forKey: attachment.id as NSString, cost: data.count)
        return image
    }

    /// Opens an attachment in Quick Look, downloading it first unless it's here already.
    func open(_ attachment: ChatAttachment) {
        openTask?.cancel()
        failure = nil
        let folder = attachments.appending(path: attachment.id, directoryHint: .isDirectory)
        let file = folder.appending(path: Self.fileName(attachment.name))
        if FileManager.default.fileExists(atPath: file.path) {
            opening = nil
            preview = file
            return
        }
        opening = Opening(attachment: attachment, expected: attachment.size)
        let client = self.client
        let transfers = self.transfers
        openTask = Task {
            do {
                let downloaded = try await transfers.download(
                    client.chatAttachmentRequest(attachment.id, download: true), expectedBytes: attachment.size
                ) { received, expected in
                    Task { @MainActor in self.progress(attachment, received: received, expected: expected) }
                }
                try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                try? FileManager.default.removeItem(at: file)
                try FileManager.default.moveItem(at: downloaded, to: file)
                // As files opened from My files are: unreadable while the phone is locked.
                try? FileManager.default.setAttributes(
                    [.protectionKey: FileProtectionType.completeUnlessOpen], ofItemAtPath: file.path)
                guard !Task.isCancelled, opening?.attachment == attachment else { return }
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

    /// Everything kept on this phone, gone with the session.
    func forget() {
        cancelOpening()
        pictures.removeAllObjects()
        try? FileManager.default.removeItem(at: attachments)
    }

    private func progress(_ attachment: ChatAttachment, received: Int64, expected: Int64?) {
        guard opening?.attachment == attachment else { return }
        opening?.received = received
        if let expected { opening?.expected = expected }
    }

    /// A name to keep it under that's only ever a name: never a path, never hidden.
    private static func fileName(_ name: String) -> String {
        let plain = name.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
            .trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".")))
        return plain.isEmpty ? "Attachment" : plain
    }

    // MARK: Asking the host

    /// Asks the host something, and ends the session here if the host has ended it.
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

    static func words(_ error: any Error) -> String {
        (error as? LocalizedError)?.errorDescription ?? "Uncloud couldn’t do that. Try again."
    }

    /// Messages put together by id, oldest first, a later copy of one in place of an earlier.
    static func merge(_ base: [ChatMessage], _ more: [ChatMessage]) -> [ChatMessage] {
        var byId = Dictionary(base.map { ($0.id, $0) }, uniquingKeysWith: { _, new in new })
        for message in more { byId[message.id] = message }
        return byId.values.sorted { $0.id < $1.id }
    }
}

extension ChatConversation {
    /// The same conversation, read as far as this.
    func read(to message: Int64) -> ChatConversation {
        ChatConversation(id: id, kind: kind, name: name, topic: topic, isPrivate: isPrivate, everyone: everyone, archived: archived,
                         joined: joined, people: people, readTo: message, unread: 0, mentions: 0,
                         lastMessage: max(lastMessage, message), lastMessageAt: lastMessageAt, closed: closed,
                         canArchive: canArchive, last: last, notify: notify)
    }
}
