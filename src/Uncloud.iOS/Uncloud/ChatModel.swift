import Foundation
import Observation
import SwiftUI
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

    /// A thread's replies, as far as they've been read (docs/chat.md, Threads): the message it's on, and its replies
    /// from the first.
    struct Replies {
        var message: ChatMessage?
        var replies: [ChatMessage] = []
        var people: [String: ChatPerson] = [:]
        /// Whether there are later replies than those read, past what's read when it opens.
        var more = false
        var loaded = false
        var failure: String?
        var following = false
        /// How far the person had read in it, as the host last said.
        var readTo: Int64 = 0
    }

    /// A message held down, for the reactions above it and what can be done with it below (docs/chat.md, The iPhone app).
    struct Held: Identifiable {
        let id = UUID()
        let message: ChatMessage
        /// Where it was on screen, to show it there again over everything else.
        let frame: CGRect
        /// Whether it was shown with the one before, without who wrote it, so it's shown the same way again.
        let together: Bool
        let people: [String: ChatPerson]
        let me: String
        let canReact: Bool
        let canChange: Bool
        /// Opens its thread; nil in a thread, where replies have none of their own.
        let onReply: (() -> Void)?
        let onEdit: () -> Void
    }

    /// What a GIF in a message is now, asked of GIPHY by its id.
    enum GifLook {
        case picture(UIImage)
        /// GIPHY no longer has it.
        case gone
        /// GIPHY couldn't be asked just now.
        case failed
    }

    private(set) var overview: ChatOverview?
    private(set) var overviewFailure: String?
    private(set) var threads: [String: Thread] = [:]
    /// Threads opened, by the message each is on.
    private(set) var replies: [Int64: Replies] = [:]
    /// The threads the person follows, for Threads at the top of the list, once it's been opened.
    private(set) var followed: ChatThreads?
    private(set) var followedFailure: String?
    /// Who's waiting to be let into each space, for an administrator, once Requests has been opened.
    private(set) var requests: [String: [ChatRequest]] = [:]
    /// Why a space's couldn't be read the last time, until they are.
    private(set) var requestsFailures: [String: String] = [:]
    @ObservationIgnored private var requestsLoad: UUID?
    /// The newest-reply id a further page of followed threads was asked from, while that page is on its way.
    @ObservationIgnored private var loadingFollowedBefore: Int64?
    /// Where the Chat tab is: a conversation, a thread in one, or the threads followed.
    var path: [ChatRoute] = []
    /// The message held down, while its reactions and actions are showing.
    var held: Held?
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
    @ObservationIgnored private var overviewRefreshes = ChatOverview.Refreshes()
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
    /// Threads on screen, read again as they change.
    @ObservationIgnored private var watched: [Int64: Int] = [:]
    /// How far each thread has been told it was read, so the same isn't said twice.
    @ObservationIgnored private var toldThreadRead: [Int64: Int64] = [:]
    /// GIFs' pictures, kept while the app runs; GIFs GIPHY no longer has; and those being asked for.
    @ObservationIgnored private let gifPictures = NSCache<NSString, UIImage>()
    @ObservationIgnored private var goneGifs: Set<String> = []
    @ObservationIgnored private var gifTasks: [String: Task<GifLook, Never>] = [:]
    /// GIFs waiting to be asked of GIPHY together, and the ask they'll be in.
    @ObservationIgnored private var gifQueue: Set<String> = []
    @ObservationIgnored private var gifBatch: Task<[String: Giphy.Gif], any Error>?

    /// How many pages of a hundred a conversation is read again through to catch up, before it's read afresh.
    private static let mostPages = 10

    init(client: UncloudClient, attachments: URL, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.attachments = attachments
        self.signedOut = signedOut
        pictures.totalCostLimit = 64 * 1024 * 1024
        gifPictures.totalCostLimit = 48 * 1024 * 1024
    }

    // MARK: The list

    var me: ChatPerson? { overview?.me }

    /// Everybody the person can see, with whoever's named in the conversations they've opened.
    var people: [String: ChatPerson] {
        var everybody: [String: ChatPerson] = [:]
        for thread in threads.values { everybody.merge(thread.people) { _, new in new } }
        for thread in replies.values { everybody.merge(thread.people) { _, new in new } }
        if let followed { everybody.merge(followed.people) { _, new in new } }
        for person in overview?.people ?? [] { everybody[person.id] = person }
        if let me { everybody[me.id] = me }
        return everybody
    }

    /// Who can be added: accounts with Chat, not the person themself.
    var others: [ChatPerson] { overview?.accounts ?? [] }

    func conversation(_ id: String) -> ChatConversation? {
        overview?.conversations.first { $0.id == id } ?? overview?.channels.first { $0.id == id }
    }

    /// What to search GIPHY with, while GIFs are on here and this host has the iPhone's key.
    var gifs: ChatGifSettings? { overview?.gifs }

    @discardableResult
    func load() async -> Bool {
        let request = overviewRefreshes.begin()
        do {
            let now = try await ask { try await $0.chat() }
            // An action can have read the list again while a background request was on its way. What's shown was then
            // asked for after this was, so it has everything this would have said, and there's nothing to ask again.
            guard let gone = overviewRefreshes.accept(request, now: now, before: overview) else { return true }
            overview = now
            overviewFailure = nil
            leave(gone)
            return true
        } catch is CancellationError {
            return false
        } catch {
            if overview == nil { overviewFailure = Self.words(error) }
            return false
        }
    }

    /// Conversations that have gone, deleted or ones the person was taken out of: what's open of them is closed, and
    /// what was kept of them let go.
    private func leave(_ gone: Set<String>) {
        guard !gone.isEmpty else { return }
        if let first = path.firstIndex(where: { $0.conversation.map(gone.contains) ?? false }) {
            path.removeSubrange(first...)
        }
        if let held, gone.contains(held.message.conversation) { hold(nil) }
        for id in gone {
            threads[id] = nil
            drafts[id] = nil
            pending.remove(id)
            pendingAfresh.remove(id)
        }
        replies = replies.filter { !gone.contains($0.value.message?.conversation ?? "") }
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
                let threadsChanged = changes.threads == true
                if changes.list || changes.many || changes.reset || threadsChanged || !changes.conversations.isEmpty {
                    complete = await load()
                }
                let afresh = changes.many || changes.reset
                // Threads on screen in a conversation that changed, or any if a thread followed did, are read again,
                // and the list of them.
                for (parent, thread) in replies where watched[parent, default: 0] > 0 {
                    if afresh || threadsChanged || changes.conversations.contains(thread.message?.conversation ?? "") {
                        if !(await refreshThread(parent)) { complete = false }
                    }
                }
                if followed != nil, afresh || threadsChanged {
                    if !(await loadFollowed()) { complete = false }
                }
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
            // Read into a copy first: an optional-chained write to the same dictionary would overlap its own read.
            let shown = threads[id]?.messages ?? []
            threads[id]?.messages = Self.merge(page.messages, shown)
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
        self.overview = overview.with(conversations: conversations)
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

    /// Sends a message, and shows it at once: words and files, or a GIF on its own; with `thread`, a reply in the thread
    /// of that message, in the conversation too when `shown`. False when it wasn't sent, with why in `failure`.
    func send(_ body: String, attachments: [String], gif: ChatGif? = nil, thread: Int64? = nil, shown: Bool = false,
              in id: String) async -> Bool {
        do {
            let sent = try await ask {
                try await $0.sendChat(body, attachments: attachments, gif: gif, thread: thread, shown: shown, in: id)
            }
            if thread == nil || shown {
                let shown = threads[id]?.messages ?? []
                threads[id, default: Thread()].messages = Self.merge(shown, [sent])
                toldRead[id] = max(toldRead[id] ?? 0, sent.id)
            }
            // The first message to a guest is a request, after which there's no writing more until they accept.
            if conversation(id)?.state == ChatDirectState.new { Task { await load() } }
            if let parent = thread {
                var shown = replies[parent] ?? Replies()
                shown.replies = Self.merge(shown.replies, [sent])
                // Replying follows the thread, and what's written is read.
                shown.following = true
                replies[parent] = shown
                toldThreadRead[parent] = max(toldThreadRead[parent] ?? 0, sent.id)
            }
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
            replace(edited)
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
            if replies[message.threadId] != nil { await refreshThread(message.threadId) }
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// Reacts to a message with an emoji, or takes the reaction back, and shows it at once wherever the message is.
    func react(_ message: ChatMessage, emoji: String, on: Bool) async {
        do {
            replace(try await ask { try await $0.reactChat(message.id, emoji: emoji, on: on) })
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// A message as it is now, put wherever it's shown: in its conversation, and in its thread.
    private func replace(_ message: ChatMessage) {
        if var shown = threads[message.conversation], shown.messages.contains(where: { $0.id == message.id }) {
            shown.messages = Self.merge(shown.messages, [message])
            threads[message.conversation] = shown
        }
        guard var thread = replies[message.threadId] else { return }
        if thread.message?.id == message.id {
            thread.message = message
        } else if thread.replies.contains(where: { $0.id == message.id }) {
            thread.replies = Self.merge(thread.replies, [message])
        }
        replies[message.threadId] = thread
    }

    /// Holds a message down, or lets it go: at once, not sliding up as a sheet would.
    func hold(_ held: Held?) {
        var quietly = Transaction()
        quietly.disablesAnimations = true
        withTransaction(quietly) { self.held = held }
    }

    // MARK: Threads

    /// A thread on screen, or no longer, so it's read again as it changes.
    func watching(_ parent: Int64, _ on: Bool) {
        watched[parent, default: 0] += on ? 1 : -1
    }

    /// A thread, read from its first reply.
    func openThread(_ parent: Int64) async {
        if !(await refreshThread(parent)), replies[parent]?.loaded != true {
            replies[parent, default: Replies()].failure = failure ?? "Uncloud couldn’t read this thread. Try again."
            failure = nil
        }
    }

    /// A thread read again from its first reply, a hundred at a time, as far as ten pages or as far as is shown already,
    /// whichever is further. Replies shown past what was read, one just sent, stay.
    @discardableResult
    func refreshThread(_ parent: Int64) async -> Bool {
        let shownTo = replies[parent]?.replies.last?.id ?? 0
        var after: Int64 = 0
        var first: ChatThread?
        var read: [ChatMessage] = []
        var people: [String: ChatPerson] = [:]
        var further = false
        do {
            for page in 0... {
                let since = after
                let answer = try await ask { try await $0.chatThread(parent, after: since, limit: 100) }
                first = first ?? answer
                read += answer.replies
                people.merge(answer.people) { _, new in new }
                further = answer.more && !answer.replies.isEmpty
                guard further else { break }
                after = answer.replies.last!.id
                if page + 1 >= Self.mostPages && after >= shownTo { break }
            }
        } catch is CancellationError {
            return false
        } catch {
            if replies[parent]?.loaded != true { failure = Self.words(error) }
            return false
        }
        guard let first else { return false }
        var thread = replies[parent] ?? Replies()
        let from = read.first?.id ?? .max, to = read.last?.id ?? 0
        thread.message = first.message
        thread.replies = Self.merge(thread.replies.filter { $0.id < from || $0.id > to }, read)
        thread.people.merge(people) { _, new in new }
        thread.more = further
        thread.loaded = true
        thread.failure = nil
        thread.following = first.following
        thread.readTo = first.readTo
        replies[parent] = thread
        return true
    }

    /// Later replies, past what was read when the thread opened.
    func laterReplies(_ parent: Int64) async {
        guard let thread = replies[parent], thread.more, let last = thread.replies.last?.id else { return }
        do {
            let page = try await ask { try await $0.chatThread(parent, after: last, limit: 100) }
            let shown = replies[parent]?.replies ?? []
            replies[parent]?.replies = Self.merge(shown, page.replies)
            replies[parent]?.people.merge(page.people) { _, new in new }
            replies[parent]?.more = page.more
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// Says how far the person has read in a thread they follow, once its newest reply is on screen.
    func readThread(_ parent: Int64, to reply: Int64) {
        guard let thread = replies[parent], thread.following, reply > max(thread.readTo, toldThreadRead[parent] ?? 0) else { return }
        let before = toldThreadRead[parent]
        toldThreadRead[parent] = reply
        Task {
            do {
                try await ask { try await $0.readChatThread(parent, to: reply) }
            } catch {
                // Not heard: said again the next time it's on screen.
                if toldThreadRead[parent] == reply { toldThreadRead[parent] = before }
            }
        }
    }

    /// Follows a thread, or stops following it.
    func follow(_ parent: Int64, _ on: Bool) async {
        do {
            try await ask { try await $0.followChatThread(parent, on) }
            replies[parent]?.following = on
            notice = on ? "You’ll hear about new replies here." : "You won’t hear about this thread unless someone mentions you."
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    /// The threads the person follows, the newest reply first.
    /// The threads followed, read again; whether that worked, so staying current can try again until it does.
    @discardableResult
    func loadFollowed() async -> Bool {
        do {
            followed = try await ask { try await $0.chatThreads() }
            followedFailure = nil
            return true
        } catch is CancellationError {
            return false
        } catch {
            if followed == nil { followedFailure = Self.words(error) }
            return false
        }
    }

    /// More of the threads followed, past those shown. One page at a time, and only appended if the list still ends
    /// where this page was asked from: a refresh that replaced the list while it was on its way is left as it is.
    func moreFollowed() async {
        guard let shown = followed, shown.more, let before = shown.threads.last?.latest.id,
              loadingFollowedBefore != before else { return }
        loadingFollowedBefore = before
        defer { if loadingFollowedBefore == before { loadingFollowedBefore = nil } }
        do {
            let page = try await ask { try await $0.chatThreads(before: before) }
            guard let current = followed, current.more, current.threads.last?.latest.id == before else { return }
            let seen = Set(current.threads.map(\.id))
            followed = ChatThreads(threads: current.threads + page.threads.filter { !seen.contains($0.id) },
                                   people: current.people.merging(page.people) { _, new in new }, more: page.more)
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    // MARK: GIFs

    /// A GIF in a message, as GIPHY has it now, asked for by its id: never kept by its address, as GIPHY's rules require
    /// (docs/chat.md, GIFs). The GIFs a screen shows are asked for together.
    func gifLook(_ gif: ChatGif) async -> GifLook {
        if let picture = gifPictures.object(forKey: gif.id as NSString) { return .picture(picture) }
        if goneGifs.contains(gif.id) { return .gone }
        if let asking = gifTasks[gif.id] { return await asking.value }
        let asking = Task { await self.lookUp(gif) }
        gifTasks[gif.id] = asking
        let looked = await asking.value
        gifTasks[gif.id] = nil
        return looked
    }

    private func lookUp(_ gif: ChatGif) async -> GifLook {
        guard let key = gifs?.key else { return .failed }
        gifQueue.insert(gif.id)
        if gifBatch == nil {
            gifBatch = Task {
                // A moment for the rest of what's on screen to ask too, then all of them at once.
                try? await Task.sleep(for: .milliseconds(30))
                let ids = Array(gifQueue)
                gifQueue = []
                gifBatch = nil
                return try await Giphy.lookUp(ids, key: key)
            }
        }
        guard let batch = gifBatch else { return .failed }
        do {
            guard let found = try await batch.value[gif.id] else {
                goneGifs.insert(gif.id)
                return .gone
            }
            guard let address = Giphy.picture(found.images.fixedHeight), let picture = await Giphy.image(address.url, largest: 400)
            else { return .failed }
            gifPictures.setObject(picture, forKey: gif.id as NSString, cost: picture.cost)
            return .picture(picture)
        } catch {
            return .failed
        }
    }

    func upload(_ data: Data, name: String) async throws -> ChatUpload {
        try await ask { try await $0.uploadChat(data, name: name) }
    }

    // MARK: Conversations

    func tagsUnseen(_ tags: [String], for id: String) async throws -> Bool {
        try await ask { try await $0.chatTagsUnseen(tags, for: id) }
    }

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

    // MARK: Direct messages with guests

    /// Opens the direct messages with somebody, unless the person has gone somewhere else meanwhile.
    func message(_ person: ChatPerson) async {
        let from = path
        guard let direct = await act(nil, { try await $0.startDirect(with: [person.id]) }), path == from else { return }
        path.append(.conversation(direct.id))
    }

    /// Accepts a request, or turns it down, which closes it.
    func answer(_ id: String, accept: Bool) async {
        guard await act(nil, { try await $0.answerDirect(id, accept: accept) }) != nil, !accept else { return }
        if let first = path.firstIndex(where: { $0.conversation == id }) { path.removeSubrange(first...) }
    }

    /// Blocks somebody, or stops. What's at the foot of their messages says so there; anywhere else, a notice does.
    func block(_ person: ChatPerson, _ on: Bool) async {
        guard await act(nil, { try await $0.blockInChat(person.id, on) }) != nil else { return }
        if let id = path.last?.conversation, let open = conversation(id), !open.isChannel, open.people.contains(person.id) { return }
        notice = on ? "You blocked \(person.name)." : "You unblocked \(person.name)."
    }

    // MARK: Asking to join a space

    /// Who's waiting, in every space somebody is.
    func loadRequests() async {
        guard !Task.isCancelled else { return }
        let load = UUID()
        requestsLoad = load
        for space in overview?.spacesAsked ?? [] {
            do {
                let waiting = try await ask { try await $0.chatRequests(for: space.id) }
                guard requestsLoad == load, !Task.isCancelled else { return }
                requests[space.id] = waiting
                requestsFailures[space.id] = nil
            } catch is CancellationError {
                return
            } catch {
                guard requestsLoad == load, !Task.isCancelled else { return }
                requestsFailures[space.id] = Self.words(error)
            }
        }
    }

    /// Lets somebody into a space or turns them away. Answered here or by somebody else first, the list says who's left.
    func answer(_ request: ChatRequest, in space: String, letIn: Bool) async {
        if await act(nil, { try await $0.answerChatRequest(request.id, for: space, letIn: letIn) }) != nil {
            requests[space]?.removeAll { $0.id == request.id }
        } else {
            await load()
        }
        // Supersede any fetch that may have read the request before it was answered.
        await loadRequests()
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
        gifPictures.removeAllObjects()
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

/// Where the Chat tab can go: a conversation, a thread in one, the threads followed, or who's asking to join a space.
enum ChatRoute: Hashable {
    case conversation(String)
    case thread(conversation: String, parent: Int64)
    case threads
    case requests

    /// The conversation it's in, if it's in one.
    var conversation: String? {
        switch self {
        case .conversation(let id), .thread(let id, _): id
        case .threads, .requests: nil
        }
    }
}

extension ChatConversation {
    /// The same conversation, read as far as this.
    func read(to message: Int64) -> ChatConversation {
        ChatConversation(id: id, kind: kind, name: name, topic: topic, isPrivate: isPrivate, everyone: everyone, archived: archived,
                         joined: joined, people: people, readTo: message, unread: 0, mentions: 0,
                         lastMessage: max(lastMessage, message), lastMessageAt: lastMessageAt, closed: closed,
                         canArchive: canArchive, canDelete: canDelete, last: last, notify: notify, tags: tags, call: call,
                         space: space, state: state)
    }
}
