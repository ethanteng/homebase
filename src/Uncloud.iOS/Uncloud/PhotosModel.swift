import Network
import Observation
import Photos
import UIKit
import UncloudKit

/// The person's camera roll on the host, by day, and backing this phone's photos up into it (docs/ios.md, Backing up photos).
///
/// Photos are sent while the app is open, the last taken first, and for the moment that iOS allows after it's left. What has been
/// sent is only what the host has said it has.
@MainActor
@Observable
final class PhotosModel {
    enum Backup: Equatable {
        case off
        /// iOS doesn't let the app see the photos.
        case noAccess
        case looking
        /// - Parameter done: How far it has got, from 0 to 1.
        case sending(left: Int, done: Double)
        case waitingForWiFi(left: Int)
        case stopped(String, left: Int)
        /// Everything there was to send had been by then.
        case upToDate(Date)
        /// All but these, which couldn't be got off the phone, or that the host won't have.
        case couldNot(Int)
    }

    /// Nil until it has been read, here or from the host.
    private(set) var days: [PhotoDay]?
    /// Why it couldn't be read just now.
    private(set) var failure: String?
    private var pictureLibrary: String?
    private(set) var backup = Backup.off
    private(set) var access = PhotoLibrary.access

    private(set) var ledger: PhotoLedger

    @ObservationIgnored private let client: UncloudClient
    @ObservationIgnored private let cache: MailCache
    @ObservationIgnored private let signedOut: (String) -> Void
    @ObservationIgnored private var tag: String?
    @ObservationIgnored private var loading: Task<Void, Never>?
    @ObservationIgnored private var loadedAt = Date.distantPast
    @ObservationIgnored private let pictures = NSCache<NSString, UIImage>()
    /// Those there's no picture of to be had, for as long as the app's open.
    @ObservationIgnored private var pictureless: Set<String> = []

    @ObservationIgnored private var running: Task<Void, Never>?
    /// Something has changed since the library was last looked through.
    @ObservationIgnored private var lookAgain = false
    /// What's being sent is being stopped, and nothing starts it again until it's been said what's to be.
    @ObservationIgnored private var stopping = false
    @ObservationIgnored private var active = false
    @ObservationIgnored private var closed = false
    @ObservationIgnored private var watch: PhotoLibraryWatch?
    @ObservationIgnored private let network = NWPathMonitor()
    /// Whether the phone is on cellular data, or somebody's hotspot. Nil until iOS has said, and nothing's sent until then.
    @ObservationIgnored private var overCellular: Bool?
    /// Those that couldn't be got off the phone since the app came to the front, which is when they're tried again.
    @ObservationIgnored private var failed: Set<String> = []
    @ObservationIgnored private var parts: [String: Double] = [:]
    @ObservationIgnored private var background = UIBackgroundTaskIdentifier.invalid

    init(client: UncloudClient, cache: MailCache, ledger: URL, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.cache = cache
        self.ledger = PhotoLedger(root: ledger)
        self.signedOut = signedOut
        PhotoSender.tidy()
        settle()
        network.pathUpdateHandler = { [weak self] path in
            let expensive = path.isExpensive
            Task { @MainActor in self?.network(isExpensive: expensive) }
        }
        network.start(queue: .main)
    }

    /// Nothing more is sent or kept, as when the person signs out.
    func close() {
        closed = true
        network.cancel()
        watch = nil
        loading?.cancel()
        running?.cancel()
        endBackground()
        Task { [cache] in await cache.removeAll() }
    }

    // MARK: The camera roll

    /// Reads it again, if it has changed.
    func load() async {
        if let loading { return await loading.value }
        let task = Task { await read() }
        loading = task
        await task.value
        loading = nil
    }

    private func read() async {
        if days == nil, let kept = await cache.kept(CameraRoll.self, named: "roll")?.value {
            let known = await Self.days(of: kept.photos)
            if days == nil { (days, tag, pictureLibrary) = (known, kept.tag, kept.library) }
        }
        do {
            if let roll = try await client.cameraRoll(unlessStill: ledger.library == nil ? nil : tag) {
                let now = await Self.days(of: roll.photos)
                guard !closed else { return }
                // Put back from a backup, it may not have all that was sent. Don't advance the tag if saving fails.
                if try ledger.found(library: roll.library) { settle(); start() }
                (days, tag, pictureLibrary) = (now, roll.tag, roll.library)
                await cache.keep(roll, as: "roll")
            }
            failure = nil
            loadedAt = .now
        } catch UncloudError.signedOut(let message) {
            if !closed { signedOut(message) }
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
    }

    private nonisolated static func days(of photos: [RollPhoto]) async -> [PhotoDay] { PhotoDay.days(of: photos) }

    /// What the small picture of one is kept under here: another once the files have been put back from a backup.
    func pictureKey(of photo: RollPhoto) -> String { "\(photo.pictureKey)/\(pictureLibrary ?? "unknown")" }

    /// The small picture of one that's in hand already, so that one scrolled back to is there at once.
    func pictureInHand(of photo: RollPhoto) -> UIImage? { pictures.object(forKey: pictureKey(of: photo) as NSString) }

    /// The small picture of one, from this phone if it has been here before, or nil when there's none.
    func picture(of photo: RollPhoto) async -> UIImage? {
        let key = pictureKey(of: photo)
        if let picture = pictureInHand(of: photo) { return picture }
        guard !pictureless.contains(key) else { return nil }
        var data = await cache.kept(Data.self, named: key)?.value
        if data == nil {
            guard !Task.isCancelled else { return nil }
            do { data = try await client.smallPicture(of: photo) } catch { return nil }
            guard let data else { pictureless.insert(key); return nil }
            await cache.keep(data, as: key)
        }
        guard let picture = await data.flatMap(UIImage.init(data:))?.byPreparingForDisplay(), key == pictureKey(of: photo) else { return nil }
        pictures.setObject(picture, forKey: key as NSString)
        return picture
    }

    // MARK: Turning backup on and off

    /// Turns it on, having asked to see the photos the first time, or changes which it's for.
    /// - Parameter from: The first day to back up from, or nil for everything.
    /// - Returns: Whether iOS lets the app see any.
    func turnOn(from: Date?) async throws -> Bool {
        access = await PhotoLibrary.ask()
        guard access == .authorized || access == .limited else { settle(); return false }
        let photos = await PhotoLibrary.all()
        await stop()
        defer { stopping = false }
        try ledger.turnOn(from: from, of: photos, partial: access == .limited)
        failed = []
        stopping = false
        settle()
        start()
        return true
    }

    func turnOff() async throws {
        await stop()
        defer { stopping = false }
        try ledger.turnOff()
        settle()
    }

    func allowCellular(_ allowed: Bool) throws {
        try ledger.allowCellular(allowed)
        restart()
    }

    /// Has another go at once, rather than in a while.
    func tryAgain() {
        failed = []
        restart()
    }

    // MARK: Sending

    var isSending: Bool { if case .sending = backup { true } else { false } }

    /// The app has come to the front.
    func becameActive() {
        active = true
        endBackground()
        access = PhotoLibrary.access
        failed = []
        // One stopped waiting to try again, or partway, starts afresh. One that's sending goes on.
        if running != nil, !isSending { restart() } else { settle(); start() }
        Task { await load() }
    }

    /// The app has been left. What's on its way has the moment that iOS gives it.
    func leftFront() {
        active = false
        guard isSending, running != nil, background == .invalid else { return }
        background = UIApplication.shared.beginBackgroundTask(withName: "Backing up photos") { [weak self] in
            self?.running?.cancel()
            self?.endBackground()
        }
    }

    private func endBackground() {
        guard background != .invalid else { return }
        UIApplication.shared.endBackgroundTask(background)
        background = .invalid
    }

    private func network(isExpensive: Bool) {
        guard overCellular != isExpensive else { return }
        overCellular = isExpensive
        // What's on its way in the moment after the app is left stops too, if it may not go this way.
        if active || isExpensive && !ledger.cellular { restart() }
    }

    /// How it stands while nothing's being sent.
    private func settle() {
        if ledger.plan == nil { backup = .off }
        else if access != .authorized && access != .limited { backup = .noAccess }
        else if let last = ledger.lastBackup, failed.isEmpty { backup = .upToDate(last) }
        else { backup = .looking }
    }

    private func start() {
        guard !closed, !stopping, active, overCellular != nil, ledger.plan != nil, access == .authorized || access == .limited else { return }
        // Only once there's leave to see them: watching asks for it.
        if watch == nil {
            watch = PhotoLibraryWatch { [weak self] in Task { @MainActor in self?.libraryChanged() } }
        }
        guard running == nil else { lookAgain = true; return }
        running = Task {
            await backUp()
            running = nil
            endBackground()
            if lookAgain, active, !closed { lookAgain = false; start() }
        }
    }

    /// Whoever asks says when it may start again.
    private func stop() async {
        stopping = true
        lookAgain = false
        running?.cancel()
        await running?.value
        lookAgain = false
    }

    private func restart() {
        guard let running else { settle(); start(); return }
        lookAgain = true
        running.cancel()
    }

    private func libraryChanged() {
        access = PhotoLibrary.access
        start()
    }

    /// Sends all there is to send. One that comes meanwhile is sent too.
    private func backUp() async {
        lookAgain = false
        if ledger.lastBackup == nil { backup = .looking }
        var tries = 0
        var alone: Set<String> = []
        /// Those that the host refused for now, such as a video there's no room for, and why the last was.
        var aside: Set<String> = []
        var refusal = ""
        while !Task.isCancelled {
            let photos = await PhotoLibrary.all()
            guard !Task.isCancelled else { break }
            // Let see them all since, the app may be shown many from before the date chosen, which aren't new.
            if let plan = ledger.plan, plan.partial, PhotoLibrary.access == .authorized {
                do { try ledger.turnOn(from: plan.from, of: photos, since: plan.since) } catch {
                    backup = .stopped(error.localizedDescription, left: 0)
                    return
                }
            }
            var pending = ledger.pending(of: photos).map(\.id).filter { !failed.contains($0) && !aside.contains($0) }
            let total = pending.count
            if total == 0, !aside.isEmpty {
                // All that could be sent has been. The rest have another go in a while.
                backup = .stopped(refusal, left: aside.count)
                do { try await Task.sleep(for: .seconds(60)) } catch { break }
                aside = []
                continue
            }
            guard total > 0 else {
                if failed.isEmpty {
                    try? ledger.finished()
                    backup = .upToDate(ledger.lastBackup ?? .now)
                } else {
                    backup = .couldNot(failed.count)
                }
                await load()
                return
            }
            parts = [:]
            while !pending.isEmpty, !Task.isCancelled {
                if overCellular == true, !ledger.cellular { backup = .waitingForWiFi(left: pending.count); return }
                show(left: pending.count, of: total)
                let batch = next(from: pending, alone: alone)
                let left = pending.count
                do {
                    let outcome = try await PhotoSender(client: client, cellular: ledger.cellular).send(batch) { id, part in
                        Task { @MainActor in self.moved(id, part, left: left, of: total) }
                    }
                    // Signed out meanwhile, what's written down here has gone, and is to stay gone.
                    guard !closed else { return }
                    if !outcome.sent.isEmpty {
                        guard let library = outcome.library else { throw UncloudError.notUncloud }
                        if ledger.library != nil && ledger.library != library { await load() }
                        guard !closed, !Task.isCancelled else { return }
                        guard try ledger.acknowledged(outcome.sent, in: library) else {
                            throw UncloudError.refused(status: 409, message: "Your files changed while photos were being backed up. Try again.")
                        }
                    }
                    failed.formUnion(outcome.failed)
                    tries = outcome.again.isEmpty ? 0 : tries + 1
                    // One that never all arrives, however often it's sent, isn't to hold up the rest.
                    if tries > 3 { failed.formUnion(outcome.again); tries = 0 }
                    let still = Set(tries > 0 ? outcome.again : [])
                    pending.removeAll { batch.contains($0) && !still.contains($0) }
                    for id in batch { parts[id] = nil }
                    if loadedAt.timeIntervalSinceNow < -20 { Task { await load() } }
                } catch is CancellationError {
                    break
                } catch UncloudError.signedOut(let message) {
                    if !closed { signedOut(message) }
                    return
                } catch UncloudError.refused(let status, _) where [400, 415, 404].contains(status) && batch.count > 1 {
                    // One of them it won't have. Each goes by itself, to find which.
                    alone.formUnion(batch)
                } catch UncloudError.refused(let status, _) where [400, 415].contains(status) {
                    failed.formUnion(batch)
                    pending.removeAll { batch.contains($0) }
                } catch {
                    guard !Task.isCancelled else { break }
                    tries += 1
                    // It may be only this one that the host has no room for, say. A few in a row, and it's everything.
                    if case UncloudError.refused = error, tries >= 3, aside.count < 3 {
                        tries = 0
                        if batch.count > 1 { alone.formUnion(batch); continue }
                        refusal = error.localizedDescription
                        aside.formUnion(batch)
                        pending.removeAll { batch.contains($0) }
                        continue
                    }
                    // A moment's trouble isn't worth saying. After that it's said, and tried again now and then for as long as the app's open.
                    let wait = tries < 4 ? 1 << tries : 60
                    if tries >= 4 { backup = .stopped(error.localizedDescription, left: pending.count) }
                    do { try await Task.sleep(for: .seconds(wait)) } catch { break }
                }
            }
        }
        // Stopped, to be started again or not.
        settle()
    }

    /// The next few to send: a handful of photos, or a video by itself, so that it holds nothing up.
    private func next(from pending: [String], alone: Set<String>) -> [String] {
        let few = Array(pending.prefix(10))
        let assets = PhotoLibrary.assets(few)
        var batch: [String] = []
        for id in few {
            let single = alone.contains(id) || assets[id]?.mediaType == .video
            if single, !batch.isEmpty { break }
            batch.append(id)
            if single { break }
        }
        return batch
    }

    private func moved(_ id: String, _ part: Double, left: Int, of total: Int) {
        guard isSending, running != nil else { return }
        parts[id] = part
        show(left: left, of: total)
    }

    private func show(left: Int, of total: Int) {
        backup = .sending(left: left, done: min(1, (Double(total - left) + parts.values.reduce(0, +)) / Double(max(1, total))))
    }
}
