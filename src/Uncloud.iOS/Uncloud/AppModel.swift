import Foundation
import Observation
import UncloudKit

/// Where the app is: which host, who is signed in there, and the file on its way to being opened.
/// Every screen reads from here, and everything that talks to the host goes through here.
@MainActor
@Observable
final class AppModel {
    enum Phase: Equatable {
        case connect
        case signIn(HostAddress)
        case files(Account)
    }

    struct Account: Equatable {
        let address: HostAddress
        let user: User
    }

    /// A file on its way down, opened as soon as it arrives.
    struct Opening: Equatable {
        let entry: LibraryEntry
        var received: Int64 = 0
        var expected: Int64?
    }

    private(set) var phase: Phase
    /// Said on the sign-in screen when the host ended the session, rather than the person here.
    private(set) var signInNotice: String?
    private(set) var opening: Opening?
    /// The downloaded file Quick Look is showing.
    var preview: URL?
    /// The same, of a file that's shared with the person only to look at.
    var looking: LookOnly?
    /// A folder that a link in a note leads to, until Files has opened it.
    var folderAsked: String?
    /// Why the last file couldn't be opened.
    var openingFailure: String?
    /// The person's mail, when mail is turned on for them here (docs/mail.md, The iPhone app).
    private(set) var mail: MailModel?
    /// The household's chat, for whoever has it here (docs/chat.md, The iPhone app).
    private(set) var chat: ChatModel?
    /// Calls, when an administrator has turned them on (docs/calls.md, The iPhone app).
    private(set) var calls: CallsModel?
    /// The person's calendars, when they're turned on for them here (docs/calendar.md, The iPhone app).
    private(set) var calendar: CalendarModel?
    /// The person's notes and to-dos, which everybody has (docs/notes.md, The iPhone app).
    private(set) var notes: NotesModel?
    /// The person's camera roll there, which everybody has, on a host that takes photos (docs/ios.md, Backing up photos).
    private(set) var photos: PhotosModel?

    /// What's a favorite in My files, as the lists say and as has been said here since.
    private(set) var stars = FileStars()
    /// Why the last favorite couldn't be changed.
    var starFailure: String?

    var showingStarFailure: Bool {
        get { starFailure != nil }
        set { if !newValue { starFailure = nil } }
    }

    var showingOpeningFailure: Bool {
        get { openingFailure != nil }
        set { if !newValue { openingFailure = nil } }
    }

    @ObservationIgnored private var client: UncloudClient?
    @ObservationIgnored private var endingSession = false
    @ObservationIgnored private var listings: [String: DirectoryListing] = [:]
    /// The favorites as they were last time they were asked for, to show while they're asked for again.
    @ObservationIgnored private(set) var lastFavorites: DirectoryListing?
    @ObservationIgnored private(set) var lastShared: DirectoryListing?
    /// What's shared that has been looked at here.
    private var seen: Set<String> = []
    /// What the host is being told of each favorite, one thing after another, so the last said of it is what it keeps.
    @ObservationIgnored private var starring: [String: Task<Void, Never>] = [:]
    @ObservationIgnored private var openTask: Task<Void, Never>?
    private let transfers = Transfers()
    private let tokens: any TokenStore
    private let defaults: UserDefaults

    private enum Key {
        static let address = "host.address"
        static let username = "host.username"
        static let user = "host.user"
        static let mail = "host.mail"
        static let chat = "host.chat"
        static let calendar = "host.calendar"
        static let calls = "host.calls"
        static let callsAt = "host.callsAt"
        static let photos = "host.photos"
    }

    init(tokens: any TokenStore = KeychainTokenStore(), defaults: UserDefaults = .standard) {
        self.tokens = tokens
        self.defaults = defaults
        phase = .connect
        restore()
    }

    /// As it was left: signed in where it was, if it was. Looked at as the app starts, and again as it comes to the front
    /// without having been: iOS can start it in the background before the phone has been unlocked the first time, when
    /// neither the Keychain nor where it was can be read yet.
    func restore() {
        if case .files = phase { return }
        let address = defaults.string(forKey: Key.address).flatMap { try? HostAddress(parsing: $0) }
        let user = defaults.data(forKey: Key.user).flatMap { try? JSONDecoder().decode(User.self, from: $0) }
        // Straight to the files when there's a session to use. If it has run out since, the first
        // folder asked for says so, and that brings sign-in back.
        if let address, let user, let token = tokens.token(for: address) {
            let client = UncloudClient(address: address, token: token)
            let account = Account(address: address, user: user)
            self.client = client
            phase = .files(account)
            notes = makeNotes(for: account, client: client)
            // Shown at once as it was last time; the host says again when the app comes to the front.
            if defaults.bool(forKey: Key.mail) { mail = makeMail(for: account, client: client) }
            if defaults.bool(forKey: Key.chat) { chat = makeChat(for: account, client: client) }
            if defaults.bool(forKey: Key.calendar) { calendar = makeCalendar(client: client) }
            if defaults.bool(forKey: Key.calls) { calls = makeCalls(client: client, at: defaults.string(forKey: Key.callsAt)) }
            if defaults.bool(forKey: Key.photos) { photos = makePhotos(for: account, client: client) }
            // Reminders are kept current from launch, one iOS starts in the background included.
            PhoneReminders.shared.begin(client)
        } else if let address, phase == .connect {
            phase = .signIn(address)
        }
    }

    /// Who signed in here last, so they needn't type it again.
    var rememberedUsername: String { defaults.string(forKey: Key.username) ?? "" }

    // MARK: Connecting and signing in

    func connect(to text: String) async throws {
        let address = try HostAddress(parsing: text)
        let state = try await UncloudClient(address: address).checkHost()
        guard phase == .connect else { return }
        if state.setupNeeded {
            throw Refusal("Nobody has set up this Uncloud yet. Set it up on the computer it runs on, then come back.")
        }
        if defaults.string(forKey: Key.address) != address.description {
            defaults.removeObject(forKey: Key.username)
        }
        defaults.set(address.description, forKey: Key.address)
        signInNotice = nil
        phase = .signIn(address)
    }

    func signIn(username: String, password: String) async throws {
        guard case .signIn(let address) = phase else { return }
        let (user, token) = try await UncloudClient(address: address).signIn(username: username, password: password)
        guard phase == .signIn(address) else { return }
        try tokens.setToken(token, for: address)
        defaults.set(user.username, forKey: Key.username)
        defaults.set(try? JSONEncoder().encode(user), forKey: Key.user)
        let client = UncloudClient(address: address, token: token)
        let account = Account(address: address, user: user)
        self.client = client
        forgetListings()
        signInNotice = nil
        notes = makeNotes(for: account, client: client)
        phase = .files(account)
        await refreshSession()
    }

    /// Asks the host who this session is again: whether it has ended, and whether mail is on for the person,
    /// which an administrator can change under People at any time.
    func refreshSession() async {
        guard case .files(let account) = phase, let client else { return }
        do {
            let state = try await client.sessionState()
            guard self.client?.token == client.token else { return }
            guard state.user != nil else {
                sessionEnded("Your session has ended. Sign in again.")
                return
            }
            let mailOn = state.mail ?? false
            defaults.set(mailOn, forKey: Key.mail)
            if mailOn, mail == nil {
                mail = makeMail(for: account, client: client)
            } else if !mailOn {
                mail = nil
            }
            // Chat is on unless an administrator turned it off; a host from before Chat has none.
            let chatOn = state.chat ?? false
            defaults.set(chatOn, forKey: Key.chat)
            if chatOn, chat == nil {
                chat = makeChat(for: account, client: client)
            } else if !chatOn {
                chat?.forget()
                chat = nil
            }
            let calendarOn = state.calendar ?? false
            defaults.set(calendarOn, forKey: Key.calendar)
            if calendarOn, calendar == nil {
                calendar = makeCalendar(client: client)
            } else if !calendarOn {
                calendar = nil
            }
            let callsOn = state.calls ?? false
            defaults.set(callsOn, forKey: Key.calls)
            defaults.set(state.callsAt, forKey: Key.callsAt)
            if callsOn, calls == nil {
                calls = makeCalls(client: client, at: state.callsAt)
            } else if callsOn {
                calls?.at = state.callsAt
            } else {
                calls?.end()
                calls = nil
            }
            // A host doesn't stop taking photos, unless an older one's put back.
            let photosOn = state.photos ?? false
            defaults.set(photosOn, forKey: Key.photos)
            if photosOn, photos == nil {
                photos = makePhotos(for: account, client: client)
            } else if !photosOn {
                photos?.close()
                photos = nil
            }
            // New-mail notifications, for whoever has mail: registered again with each look, as Apple can change
            // the address it gives.
            if mailOn {
                await PhoneNotifications.mail.begin(client)
            } else {
                PhoneNotifications.mail.end()
            }
            guard self.client?.token == client.token else { return }
            // And chat's, for whoever has Chat, each with its own switch.
            if chatOn {
                await PhoneNotifications.chat.begin(client)
            } else {
                PhoneNotifications.chat.end()
            }
            guard self.client?.token == client.token else { return }
            // And bookings', for whoever has a calendar.
            if calendarOn {
                await PhoneNotifications.calendar.begin(client)
            } else {
                PhoneNotifications.calendar.end()
            }
            guard self.client?.token == client.token else { return }
            // And of somebody at a room of theirs, for whoever has calls.
            if callsOn {
                await PhoneNotifications.calls.begin(client)
            } else {
                PhoneNotifications.calls.end()
            }
            guard self.client?.token == client.token else { return }
            // And reminders of their own events and to-dos, made here, from what the host says is coming; and the number on
            // the icon and the tabs, of whatever this phone is told of.
            await PhoneNotifications.reminders.begin(client)
            guard self.client?.address == client.address, self.client?.token == client.token else { return }
            PhoneReminders.shared.begin(client)
            PhoneReminders.scheduleBackground()
            PhoneBadge.shared.begin(client)
            // Chat's list, read again each time the app comes to the front, for what's unread: the tab may not be staying
            // current while another is showing. After the number, which its tab shows where the icon counts Chat.
            if let chat { await chat.load() }
        } catch {
            // Not reachable just now: what was shown stays, and the next time says.
        }
    }

    private func makeMail(for account: Account, client: UncloudClient) -> MailModel {
        let folder = mailAttachments(for: account)
        let cache = MailCache(root: folder.appendingPathComponent("Kept", isDirectory: true))
        return MailModel(client: client, attachments: folder, cache: cache) { [weak self] message in
            self?.sessionEnded(message)
        }
    }

    /// Where attachments opened are kept, beside the account's files in Caches (Mail/host/user for
    /// Files/host/user), one account apart from another, until signing out.
    private func mailAttachments(for account: Account) -> URL {
        beside(account, named: "Mail")
    }

    private func makeChat(for account: Account, client: UncloudClient) -> ChatModel {
        ChatModel(client: client, attachments: beside(account, named: "Chat")) { [weak self] message in
            guard let self, self.client?.token == client.token else { return }
            self.sessionEnded(message)
        }
    }

    /// Nothing of the person's calendars is kept on the phone: they're read from the host each time.
    private func makeCalendar(client: UncloudClient) -> CalendarModel {
        CalendarModel(client: client) { [weak self] message in
            guard let self, self.client?.token == client.token else { return }
            self.sessionEnded(message)
        }
    }

    private func makeCalls(client: UncloudClient, at: String?) -> CallsModel {
        CallsModel(client: client, at: at) { [weak self] message in
            guard let self, self.client?.token == client.token else { return }
            self.sessionEnded(message)
        }
    }

    private func makeNotes(for account: Account, client: UncloudClient) -> NotesModel {
        NotesModel(client: client, account: account.user.id, cache: MailCache(root: beside(account, named: "Notes")), drafts: drafts(for: account)) { [weak self] message in
            guard let self, self.client?.token == client.token else { return }
            self.sessionEnded(message)
        }
    }

    private func makePhotos(for account: Account, client: UncloudClient) -> PhotosModel {
        PhotosModel(client: client, cache: MailCache(root: beside(account, named: "Photos"), mostBytes: 500_000_000), ledger: kept(for: account, named: "Photos")) { [weak self] message in
            guard let self, self.client?.token == client.token else { return }
            self.sessionEnded(message)
        }
    }

    /// What the account has typed in notes that isn't saved.
    private func drafts(for account: Account) -> NoteDrafts { NoteDrafts(root: kept(for: account, named: "Notes")) }

    /// A folder of the account's that isn't in Caches, which iOS empties when it needs the room.
    private func kept(for account: Account, named name: String) -> URL {
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return beside(account, named: name).pathComponents.suffix(3).reduce(support) { $0.appendingPathComponent($1, isDirectory: true) }
    }

    /// A folder in Caches beside the account's files (Name/host/user for Files/host/user).
    private func beside(_ account: Account, named name: String) -> URL {
        let files = cache(for: account).root
        let user = files.lastPathComponent
        let host = files.deletingLastPathComponent().lastPathComponent
        let caches = files.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        return caches.appending(components: name, host, user, directoryHint: .isDirectory)
    }

    func useAnotherHost() {
        defaults.removeObject(forKey: Key.address)
        defaults.removeObject(forKey: Key.username)
        signInNotice = nil
        phase = .connect
    }

    /// Whether something typed in a note would go with signing out. What can be saved first is.
    func losesNotes() async -> Bool {
        await notes?.settle(for: .seconds(5)) == false
    }

    func signOut() async {
        guard case .files(let account) = phase else { return }
        await notes?.todos.settle()
        // Ended on the host too where it can be, so the token is no use to anybody afterwards. Not
        // being able to reach the host to say so doesn't keep anybody signed in here.
        try? await client?.signOut()
        end(account, notice: nil)
        // Somebody signing out knows it goes. A session that ends by itself leaves it for when they're back.
        drafts(for: account).removeAll()
        // And backing photos up is off, for whoever signs in next. The host still knows what it has.
        PhotoLedger.removeAll(at: kept(for: account, named: "Photos"))
    }

    /// Changes the password. The host signs out everywhere else; this iPhone stays signed in.
    func changePassword(current: String, to new: String) async throws {
        guard let client else { throw CancellationError() }
        do {
            try await client.changePassword(current: current, to: new)
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
            throw CancellationError()
        }
    }

    /// The host ended this session: it ran out, was signed out elsewhere, or the password changed.
    private func sessionEnded(_ message: String) {
        guard !endingSession, case .files(let account) = phase, let token = client?.token else { return }
        guard let notes else { end(account, notice: message); return }
        endingSession = true
        notes.flushDrafts { [weak self] in
            // As they are by now, which can have been read again meanwhile.
            guard let self, self.client?.token == token, case .files(let account) = self.phase else { return }
            self.end(account, notice: message)
        }
    }

    private func end(_ account: Account, notice: String?) {
        guard phase == .files(account) else { return }
        endingSession = false
        cancelOpening()
        preview = nil
        openingFailure = nil
        try? tokens.setToken(nil, for: account.address)
        try? cache(for: account).removeAll()
        mail?.cancelOpening()
        // Closed as well as emptied, so nothing still on its way is kept after this.
        if let cache = mail?.cache { Task { await cache.removeAll() } }
        mail = nil
        // The host forgets this phone with the session; nothing more is registered here.
        PhoneNotifications.mail.end()
        PhoneNotifications.chat.end()
        PhoneNotifications.calendar.end()
        PhoneNotifications.calls.end()
        PhoneNotifications.reminders.end()
        PhoneReminders.shared.end()
        PhoneBadge.shared.end()
        calendar = nil
        calls?.end()
        calls = nil
        try? FileManager.default.removeItem(at: mailAttachments(for: account))
        chat?.forget()
        chat = nil
        try? FileManager.default.removeItem(at: beside(account, named: "Chat"))
        if let cache = notes?.cache { Task { await cache.removeAll() } }
        notes?.close()
        notes = nil
        photos?.close()
        photos = nil
        defaults.removeObject(forKey: Key.user)
        defaults.removeObject(forKey: Key.mail)
        defaults.removeObject(forKey: Key.chat)
        defaults.removeObject(forKey: Key.calendar)
        defaults.removeObject(forKey: Key.calls)
        defaults.removeObject(forKey: Key.callsAt)
        defaults.removeObject(forKey: Key.photos)
        client = nil
        forgetListings()
        signInNotice = notice
        phase = .signIn(account.address)
    }

    // MARK: Files

    /// The folder as it was last time it was asked for, to show while it's asked for again.
    func lastListing(of path: String) -> DirectoryListing? { listings[path] }

    func listing(of path: String) async throws -> DirectoryListing {
        guard let client else { throw CancellationError() }
        do {
            let asking = stars.asking()
            let listing = try await client.listing(of: path)
            // Signed out, or in as somebody else, while it was on its way.
            guard self.client?.token == client.token else { throw CancellationError() }
            stars.learn(listing.entries, since: asking)
            listings[path] = listing
            return listing
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
            throw CancellationError()
        }
    }

    /// What's in a folder, or in any folder under it, called something like `query`.
    func search(_ path: String, for query: String) async throws -> SearchResults {
        guard let client else { throw CancellationError() }
        do {
            let asking = stars.asking()
            let results = try await client.search(path, for: query)
            guard self.client?.token == client.token else { throw CancellationError() }
            stars.learn(results.entries, since: asking)
            return results
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
            throw CancellationError()
        }
    }

    /// The person's favorites, from every folder, as if they were in one.
    func favorites() async throws -> DirectoryListing {
        guard let client else { throw CancellationError() }
        // One just made a favorite is on its way, and belongs among them.
        await starsHeard()
        do {
            let asking = stars.asking()
            let entries = try await client.favoriteFiles()
            guard self.client?.token == client.token else { throw CancellationError() }
            stars.learn(entries, since: asking)
            let listing = DirectoryListing(path: "", entries: entries, skippedCount: 0)
            lastFavorites = listing
            return listing
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
            throw CancellationError()
        }
    }

    /// What other people here share with the person, as if it were in one folder.
    func sharedFiles() async throws -> DirectoryListing {
        guard let client else { throw CancellationError() }
        do {
            let asking = stars.asking()
            let entries = try await client.sharedFiles()
            guard self.client?.token == client.token else { throw CancellationError() }
            stars.learn(entries, since: asking)
            let listing = DirectoryListing(path: "", entries: entries, skippedCount: 0)
            lastShared = listing
            // More than was known of: it's counted again, for the marks.
            if entries.count(where: { $0.isNew == true }) != newFiles { Task { await notes?.readNew() } }
            return listing
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
            throw CancellationError()
        }
    }

    /// How many files and folders are newly shared. An Uncloud that doesn't have them in the number on the icon says it by itself.
    var newFiles: Int { PhoneBadge.shared.counts?.files ?? notes?.newlyShared.files ?? 0 }

    /// Something newly shared has been looked at, or what's in it has: it isn't new here at once, or to the host from now on.
    /// Shared again after it stopped being, it's known by something else.
    func see(_ path: String) {
        let top = SharedAddress.top(of: path)
        guard let client, seen.insert(top).inserted else { return }
        Task {
            // If it can't be said, it's said the next time it's looked at.
            do { try await client.sawSharedFile(top) } catch { seen.remove(top) }
            await notes?.readNew(afterChange: true)
        }
    }

    /// Whether something's been shared since the person last looked.
    func isNew(_ entry: LibraryEntry) -> Bool { entry.isNew == true && !seen.contains(entry.path) }

    /// Has something that's somebody else's off the list.
    func leave(_ entry: LibraryEntry) async throws {
        guard let client else { return }
        do {
            try await client.leaveSharedFile(entry.path)
            await notes?.readNew(afterChange: true)
        } catch UncloudError.signedOut(let message) {
            if self.client?.token == client.token { sessionEnded(message) }
        }
    }

    /// Makes a file or folder a favorite, or no longer one: here at once, and on the host in its turn.
    func favorite(_ path: String, _ on: Bool) {
        guard let client else { return }
        let saying = stars.say(path, on)
        let before = starring[path]
        starring[path] = Task {
            await before?.value
            do {
                try await client.favoriteFile(path, on)
                if self.client?.token == client.token { stars.heard(saying) }
            } catch UncloudError.signedOut(let message) {
                if self.client?.token == client.token { sessionEnded(message) }
            } catch {
                guard self.client?.token == client.token, stars.takeBack(saying) else { return }
                starFailure = error.localizedDescription
            }
        }
    }

    /// Once the host has been told all that's been said of favorites so far, or three seconds: it can still be asked for a
    /// list while it's slow to answer something else.
    private func starsHeard() async {
        let telling = Array(starring.values)
        guard !telling.isEmpty else { return }
        let (waiting, done) = AsyncStream.makeStream(of: Void.self)
        let told = Task {
            for task in telling { await task.value }
            done.finish()
        }
        let limit = Task {
            try? await Task.sleep(for: .seconds(3))
            done.finish()
        }
        for await _ in waiting {}
        told.cancel()
        limit.cancel()
    }

    private func forgetListings() {
        listings = [:]
        lastFavorites = nil
        lastShared = nil
        seen = []
        stars = FileStars()
        starFailure = nil
        starring = [:]
    }

    /// Opens a file in Quick Look, downloading it first unless it's here already and unchanged.
    func open(_ entry: LibraryEntry) {
        guard let client else { return }
        if entry.isNew == true { see(entry.path) }
        if entry.canDownload { return open(entry, by: client.downloadRequest(for: entry.path)) }
        // Only to look at, it's as the host shows it, which it can with the kinds that run nothing.
        guard let preview = entry.preview, preview != "page" else {
            openingFailure = String(localized: "\(entry.owner?.name ?? "") shared this only to look at, and it can’t be shown here.")
            return
        }
        open(entry, by: client.viewRequest(for: entry.path))
    }

    /// The same, of a file attached to somebody else's note, which isn't in My files: by what the note's editor says to ask
    /// for. It's fetched each time, as nothing here says whether it's changed.
    func open(theirs path: String, from: String) {
        guard let client, let request = client.sharedNoteFileRequest(from) else { return }
        open(LibraryEntry(name: (path as NSString).lastPathComponent, path: path, isDirectory: false, size: nil, modifiedAt: .now), by: request)
    }

    private func open(_ entry: LibraryEntry, by request: URLRequest) {
        guard case .files(let account) = phase else { return }
        cancelOpening()
        openingFailure = nil
        let cache = self.cache(for: account)
        if let file = cache.file(for: entry) {
            show(file, of: entry)
            return
        }
        opening = Opening(entry: entry, expected: entry.size)
        let transfers = self.transfers
        openTask = Task {
            do {
                let downloaded = try await transfers.downloadWithName(request, expectedBytes: entry.size) { received, expected in
                    Task { @MainActor in self.progress(of: entry, received: received, expected: expected) }
                }
                let file = try cache.keep(downloaded.file, for: entry, name: entry.canDownload ? nil : downloaded.name)
                guard !Task.isCancelled, opening?.entry == entry else { return }
                opening = nil
                show(file, of: entry)
            } catch is CancellationError {
            } catch UncloudError.signedOut(let message) {
                sessionEnded(message)
            } catch {
                guard opening?.entry == entry else { return }
                opening = nil
                openingFailure = error.localizedDescription
            }
        }
    }

    private func show(_ file: URL, of entry: LibraryEntry) {
        if entry.canDownload { preview = file } else { looking = LookOnly(file: file, name: entry.name) }
    }

    /// Opens a file by where it is, as a link in a note names one. The very thing somebody shares is in no folder here but
    /// Shared with Me.
    func open(fileAt path: String) async {
        let folder = path.split(separator: "/").dropLast().joined(separator: "/")
        let alone = SharedAddress.isOne(path) && SharedAddress.top(of: path) == path
        do {
            guard let entry = try await (alone ? sharedFiles() : listing(of: folder)).entries.first(where: { $0.path == path }) else {
                throw Refusal("This file is no longer here.")
            }
            open(entry)
        } catch is CancellationError {
        } catch {
            openingFailure = error.localizedDescription
        }
    }

    func cancelOpening() {
        openTask?.cancel()
        openTask = nil
        opening = nil
    }

    private func progress(of entry: LibraryEntry, received: Int64, expected: Int64?) {
        guard opening?.entry == entry else { return }
        opening?.received = received
        if let expected { opening?.expected = expected }
    }

    private func cache(for account: Account) -> FileCache {
        let caches = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        return FileCache(caches: caches, address: account.address, userID: account.user.id)
    }
}

/// Something the app itself won't do, in its own words.
struct Refusal: LocalizedError {
    let errorDescription: String?

    init(_ message: String) {
        errorDescription = message
    }
}
