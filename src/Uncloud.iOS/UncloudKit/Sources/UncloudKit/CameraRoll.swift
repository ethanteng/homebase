import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

// Photos and videos backed up from this phone, and the screen of them by day (docs/ios.md, Backing up photos). What PhotoKit
// knows is the app's to ask; what's to be sent, what has been, and how the host is told are here, where they can be tested.

/// A photo or video in the camera roll on the host.
public struct RollPhoto: Codable, Sendable, Hashable, Identifiable {
    public enum Kind: String, Codable, Sendable {
        case photo, video
        /// A photo with its moment beside it.
        case live
    }

    /// Where it is in My files.
    public let path: String
    public let size: Int64
    /// When it was taken, in milliseconds since 1970.
    public let taken: Int64
    public let kind: Kind
    /// How long a video is, when the host knows.
    public let seconds: Int?

    public init(path: String, size: Int64, taken: Int64, kind: Kind, seconds: Int? = nil) {
        self.path = path
        self.size = size
        self.taken = taken
        self.kind = kind
        self.seconds = seconds
    }

    public var id: String { path }
    public var name: String { path.split(separator: "/").last.map(String.init) ?? path }
    public var date: Date { Date(timeIntervalSince1970: Double(taken) / 1000) }

    /// Distinct files can have identical capture times and sizes; the path distinguishes them.
    public var pictureKey: String { "small/\(size)-\(taken)-\(path)" }

    /// The same as My files lists it, for opening it.
    public var entry: LibraryEntry { LibraryEntry(name: name, path: path, isDirectory: false, size: size, modifiedAt: date) }

    /// How long a video is, as it's said on its picture: 0:42, 1:15, 1:02:03.
    public var length: String? {
        guard kind == .video, let seconds else { return nil }
        let (hours, minutes, rest) = (seconds / 3600, seconds / 60 % 60, seconds % 60)
        let two = { (number: Int) in number < 10 ? "0\(number)" : "\(number)" }
        return hours > 0 ? "\(hours):\(two(minutes)):\(two(rest))" : "\(minutes):\(two(rest))"
    }
}

/// The camera roll as the host last said it was, with what to ask it by so that it's only sent again once it has changed.
public struct CameraRoll: Codable, Sendable, Equatable {
    public let tag: String?
    /// Which copy of the person's files this is: another once they've been put back from a backup, which may be from before
    /// some of what was sent.
    public let library: String?
    /// The last taken first.
    public let photos: [RollPhoto]

    public init(tag: String?, library: String? = nil, photos: [RollPhoto]) {
        self.tag = tag
        self.library = library
        self.photos = photos
    }
}

/// What was taken on one day.
public struct PhotoDay: Sendable, Equatable, Identifiable {
    /// When the day began, where this phone is.
    public let start: Date
    public var photos: [RollPhoto]

    public var id: Date { start }

    /// The days of a camera roll, the last first, as it is itself.
    public static func days(of photos: [RollPhoto], in calendar: Calendar = .current) -> [PhotoDay] {
        var days: [PhotoDay] = []
        // Nearly every photo is of the same day as the one before it, and asking which day a moment is in is slow.
        var day = DateInterval(start: .distantFuture, duration: 0)
        for photo in photos {
            let date = photo.date
            if date < day.start || date >= day.end {
                day = calendar.dateInterval(of: .day, for: date) ?? DateInterval(start: date, duration: 0)
            }
            if days.last?.start == day.start { days[days.count - 1].photos.append(photo) } else { days.append(PhotoDay(start: day.start, photos: [photo])) }
        }
        return days
    }

    /// The day to show for a date somebody picks: that one, or the last before it with anything in it, or else the first there is.
    public static func nearest(to date: Date, in days: [PhotoDay], calendar: Calendar = .current) -> PhotoDay? {
        let wanted = calendar.startOfDay(for: date)
        return days.first { $0.start <= wanted } ?? days.last
    }
}

/// A photo or video on its way to the host, as the host is told of it.
public struct PhonePhoto: Encodable, Sendable, Equatable {
    public struct File: Encodable, Sendable, Equatable {
        public let name: String
        public let bytes: Int64
        public let sha256: String?

        public init(name: String, bytes: Int64, sha256: String? = nil) {
            self.name = name
            self.bytes = bytes
            self.sha256 = sha256
        }
    }

    public let id: String
    public let taken: Int64?
    /// The one that's shown first.
    public let files: [File]
    /// A small JPEG of it.
    public var thumbnail: Data?
    public let seconds: Int?

    /// - Parameter identifier: What PhotoKit knows it by, which is the phone's own business: the host is only told a hash of it.
    public init(identifier: String, taken: Date?, files: [File], thumbnail: Data? = nil, seconds: Int? = nil) {
        id = Self.id(for: identifier)
        self.taken = taken.map { Int64(($0.timeIntervalSince1970 * 1000).rounded(.down)) }
        self.files = files
        self.thumbnail = thumbnail
        self.seconds = seconds
    }

    /// 32 letters and digits, the same for the same photo every time.
    static func id(for identifier: String) -> String {
        [identifier, "\u{1}" + identifier].map { text in
            let hash = String(MailCache.fnv1a(text), radix: 16)
            return String(repeating: "0", count: 16 - hash.count) + hash
        }.joined()
    }

    /// What a photo's files are called on the host: each what the first is, with its own ending, and only the first of any two
    /// that would be called the same.
    /// - Parameter names: What the phone calls them, the one that's shown first.
    /// - Returns: Nil for one that's to be left out.
    public static func names(for names: [String]) -> [String?] {
        guard let first = names.first else { return [] }
        let stem = parts(of: first).stem
        var endings: Set<String> = []
        return names.map { name in
            let ending = parts(of: name).ending
            return endings.insert(ending.lowercased()).inserted ? stem + ending : nil
        }
    }

    /// A name before its last dot, and from it on. One that only starts with a dot has no ending.
    private static func parts(of name: String) -> (stem: String, ending: String) {
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex else { return (name, "") }
        return (String(name[..<dot]), String(name[dot...]))
    }
}

/// What's on the host already of a photo that's about to be sent.
public struct PhotoArrival: Decodable, Sendable, Equatable {
    public let id: String
    /// All of it, so there's nothing to send.
    public let here: Bool
    /// How much of each of its files.
    public let arrived: [Int64]
}

/// A reply to a backup request, bound to the copy of the files that the host acknowledged.
public struct PhotoBatch<Value: Sendable>: Sendable {
    public let library: String?
    public let photos: Value
}

extension UncloudClient {
    /// How much of a file is sent at once. A connection that drops costs what was on its way, and no more.
    static let photoPiece = 8 * 1024 * 1024

    /// How long to wait for word of some photos. The host reads what it has of each through before it says that it has it, which
    /// for an hour's video on an ordinary hard drive is minutes.
    static func patience(for photos: [PhonePhoto]) -> TimeInterval {
        max(120, Double(photos.reduce(0) { $0 + $1.files.reduce(0) { $0 + $1.bytes } }) / 40_000_000)
    }

    /// The camera roll, or nil when it's as it was when the host gave this tag.
    public func cameraRoll(unlessStill tag: String?) async throws -> CameraRoll? {
        struct Answer: Decodable { let library: String?; let photos: [RollPhoto] }
        var request = request("GET", "/api/photos")
        request.timeoutInterval = 120
        if let tag { request.setValue(tag, forHTTPHeaderField: "If-None-Match") }
        let (data, response) = try await send(request)
        if response.statusCode == 304 { return nil }
        let answer: Answer = try decode(data, response)
        return CameraRoll(tag: response.value(forHTTPHeaderField: "ETag"), library: answer.library, photos: answer.photos)
    }

    /// The small picture of a photo or video, or nil when there's none to be had.
    public func smallPicture(of photo: RollPhoto) async throws -> Data? {
        var request = request("GET", "/api/photos/thumbnail", query: ["path": photo.path])
        request.cachePolicy = .reloadIgnoringLocalCacheData
        let (data, response) = try await send(request)
        if response.statusCode == 404 { return nil }
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
        return data
    }

    /// Asks what's there already of some photos, and has the host make ready for the rest.
    public func beginPhotos(_ photos: [PhonePhoto]) async throws -> PhotoBatch<[PhotoArrival]> {
        struct Answer: Decodable { let library: String?; let photos: [PhotoArrival] }
        // Their pictures come with the last word on them, and not with the first.
        let bare = photos.map { photo in var photo = photo; photo.thumbnail = nil; return photo }
        var request = request("POST", "/api/photos/begin", body: try JSONEncoder().encode(["photos": bare]))
        request.timeoutInterval = Self.patience(for: photos)
        let answer: Answer = try await get(request)
        return PhotoBatch(library: answer.library, photos: answer.photos)
    }

    /// Sends one file of a photo, from how much of it is there already.
    /// - Parameters:
    ///   - cellular: Whether it may go over cellular data or a phone's hotspot.
    ///   - progress: How much of the file is there, after each piece.
    public func sendPhoto(_ photo: PhonePhoto, file index: Int, from url: URL, after arrived: Int64, cellular: Bool,
                          progress: @Sendable (Int64) -> Void = { _ in }) async throws {
        let file = photo.files[index]
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var offset = arrived
        try handle.seek(toOffset: UInt64(offset))
        repeat {
            try Task.checkCancellation()
            let piece = try handle.read(upToCount: Self.photoPiece) ?? Data()
            guard !piece.isEmpty || file.bytes == 0 else { throw CocoaError(.fileReadCorruptFile) }
            var request = request("PUT", "/api/photos/\(photo.id)", items: [
                ("name", file.name), ("taken", photo.taken.map(String.init)), ("offset", String(offset)), ("size", String(file.bytes)),
            ])
            request.httpBody = piece
            request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
            // What counts is that it keeps going: Funnel is not quick.
            request.timeoutInterval = 120
            #if !os(Linux)
            request.allowsExpensiveNetworkAccess = cellular
            #endif
            let (data, response) = try await send(request)
            guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
            offset += Int64(piece.count)
            progress(offset)
        } while offset < file.bytes
    }

    /// Has the host put photos that have been sent in the camera roll.
    /// - Returns: Those that are there now, by id. Any other hasn't all arrived, and is to be sent again.
    public func finishPhotos(_ photos: [PhonePhoto]) async throws -> PhotoBatch<Set<String>> {
        struct Kept: Decodable { let id: String; let path: String? }
        struct Answer: Decodable { let library: String?; let photos: [Kept] }
        var request = request("POST", "/api/photos/finish", body: try JSONEncoder().encode(["photos": photos]))
        request.timeoutInterval = Self.patience(for: photos)
        let answer: Answer = try await get(request)
        return PhotoBatch(library: answer.library, photos: Set(answer.photos.filter { $0.path != nil }.map(\.id)))
    }
}

/// What of this phone's photos is backed up to one account on one host, and what is to be.
///
/// Which are to be is decided from what's been left out, and not from what's been asked for: turning backup on writes down
/// the photos from before the chosen date, and everything else on the phone is to be sent. So one that arrives later is sent
/// whenever it was taken, such as an old one somebody else sends. One that was on the phone before, and only comes into sight
/// later, isn't new: iOS says when each was added to the library, from iOS 26 on.
///
/// It isn't in Caches, which iOS empties, nor in the phone's own backup: on another phone the photos are known by other names,
/// and it would say of all of them that they're new. Turned on again there, the host knows its own.
public struct PhotoLedger: Sendable {
    /// A photo on this phone: what PhotoKit knows it by, and when it was taken.
    public struct OnPhone: Sendable, Equatable {
        public let id: String
        public let taken: Date?
        /// When it was added to the person's photo library, where iOS says.
        public let added: Date?

        public init(id: String, taken: Date?, added: Date? = nil) {
            self.id = id
            self.taken = taken
            self.added = added
        }
    }

    public struct Plan: Codable, Sendable, Equatable {
        /// Photos taken from the start of this day on; all of them when it's nil.
        public let from: Date?
        /// When that was chosen.
        public let since: Date
        /// Whether iOS let the app see only some of the photos then, so that there may be more from before.
        public let partial: Bool

        public init(from: Date?, since: Date = .now, partial: Bool = false) {
            self.from = from
            self.since = since
            self.partial = partial
        }

        /// Whether it's from before the day chosen, and was in the library already.
        fileprivate func leavesOut(_ photo: OnPhone) -> Bool {
            guard let from, let taken = photo.taken, taken < from else { return false }
            return photo.added.map { $0 < since } ?? false
        }
    }

    private struct Kept: Codable {
        let plan: Plan?
        let lastBackup: Date?
        let cellular: Bool
        let library: String?
        /// Acknowledgements from older clients were based on metadata alone.
        let verifiedContents: Bool?
    }

    public let root: URL
    /// How it's to be backed up, or nil while backup is off.
    public private(set) var plan: Plan?
    /// When everything there was to send had been sent.
    public private(set) var lastBackup: Date?
    /// Whether photos may be sent over cellular data. It's as it was after backup has been off.
    public private(set) var cellular: Bool
    /// Which copy of the person's files what's been sent went to.
    public private(set) var library: String?
    private var sent: Set<String>
    private var leftOut: Set<String>
    private var recheck: Set<String>

    public init(root: URL) {
        self.root = root
        let kept = (try? Data(contentsOf: root.appendingPathComponent("plan.json"))).flatMap { try? JSONDecoder().decode(Kept.self, from: $0) }
        plan = kept?.plan
        lastBackup = kept?.lastBackup
        cellular = kept?.cellular ?? false
        library = kept?.verifiedContents == true ? kept?.library : nil
        if library == nil { lastBackup = nil }
        sent = Self.lines(of: root.appendingPathComponent("sent.txt"))
        leftOut = Self.lines(of: root.appendingPathComponent("left-out.txt"))
        recheck = Self.lines(of: root.appendingPathComponent("recheck.txt"))
    }

    /// How many are known to be on the host.
    public var sentCount: Int { library == nil ? 0 : sent.count }

    /// Turns backup on, or changes which photos it's for. What's been sent stays sent.
    /// - Parameter from: The first day to back up photos from, or nil for all there are.
    /// - Parameters:
    ///   - since: When that was chosen, if it was before now.
    ///   - partial: Whether iOS lets the app see only some of the photos.
    public mutating func turnOn(from: Date?, of photos: [OnPhone], since: Date = .now, partial: Bool = false, in calendar: Calendar = .current) throws {
        let start = from.map(calendar.startOfDay(for:))
        // One that nothing says the date of can't be said to be from before.
        let before = start.map { start in photos.filter { photo in photo.taken.map { $0 < start } ?? false && !sent.contains(photo.id) && !recheck.contains(photo.id) && photo.added.map { $0 < since } ?? true }.map(\.id) } ?? []
        // Written before backup is on: on without it, everything would be sent.
        try write(Data(before.map { $0 + "\n" }.joined().utf8), to: "left-out.txt")
        try keep(Plan(from: start, since: since, partial: partial))
        leftOut = Set(before)
    }

    public mutating func turnOff() throws { try keep(nil) }

    public mutating func allowCellular(_ allowed: Bool) throws {
        let before = cellular
        cellular = allowed
        do { try keep(plan) } catch { cellular = before; throw error }
    }

    /// Those of this phone's photos that are still to be sent, the last taken first; none while backup is off.
    public func pending(of photos: [OnPhone]) -> [OnPhone] {
        guard let plan else { return [] }
        return photos.filter { photo in
            if sent.contains(photo.id) { return library == nil }
            return recheck.contains(photo.id) || (!leftOut.contains(photo.id) && !plan.leavesOut(photo))
        }
            .sorted { ($0.taken ?? .distantPast) > ($1.taken ?? .distantPast) }
    }

    /// Writes down that these are on the host, once it has said so.
    mutating func sent(_ ids: [String]) throws {
        let new = ids.filter { !sent.contains($0) }
        guard !new.isEmpty else { return }
        let file = root.appendingPathComponent("sent.txt")
        let lines = Data(new.map { $0 + "\n" }.joined().utf8)
        if let handle = try? FileHandle(forWritingTo: file) {
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: lines)
        } else {
            try write(lines, to: "sent.txt")
        }
        sent.formUnion(new)
    }

    /// Records acknowledgements only for the copy of the files they belong to.
    /// A caller that sees another generation must refresh the host before retrying.
    public mutating func acknowledged(_ ids: [String], in generation: String) throws -> Bool {
        if library == nil { _ = try found(library: generation) }
        guard library == generation else { return false }
        try sent(ids)
        return true
    }

    /// The host has said which copy of the person's files it has. If it isn't the one that photos were sent to, it was put back
    /// from a backup, and may not have them all: each is asked about again.
    /// - Returns: Whether it's another.
    public mutating func found(library now: String?) throws -> Bool {
        guard let now, now != library else { return false }
        // An old ledger may contain acknowledgements even though no generation was ever learned.
        let another = library != nil || !sent.isEmpty
        if another {
            // Keep previously confirmed photos eligible, even if the user has since chosen a later start date.
            // Persist this first, so interruption between the two writes cannot lose eligibility.
            let eligible = recheck.union(sent)
            try write(Data(eligible.map { $0 + "\n" }.joined().utf8), to: "recheck.txt")
            recheck = eligible
            try write(Data(), to: "sent.txt")
            sent = []
            lastBackup = nil
        }
        let previous = library
        library = now
        do { try keep(plan) } catch { library = previous; throw error }
        return another
    }

    /// Everything there was to send has been.
    public mutating func finished(at date: Date = .now) throws { try keep(plan, lastBackup: date) }

    public static func removeAll(at root: URL) { try? FileManager.default.removeItem(at: root) }

    private mutating func keep(_ plan: Plan?, lastBackup date: Date? = nil) throws {
        let lastBackup = date ?? lastBackup
        try write(try JSONEncoder().encode(Kept(plan: plan, lastBackup: lastBackup, cellular: cellular, library: library, verifiedContents: true)), to: "plan.json")
        self.plan = plan
        self.lastBackup = lastBackup
    }

    private func write(_ data: Data, to name: String) throws {
        if !FileManager.default.fileExists(atPath: root.path) {
            try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
            #if !os(Linux)
            var folder = root
            var values = URLResourceValues()
            values.isExcludedFromBackup = true
            try folder.setResourceValues(values)
            #endif
        }
        #if os(iOS)
        try data.write(to: root.appendingPathComponent(name), options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        #else
        try data.write(to: root.appendingPathComponent(name), options: .atomic)
        #endif
    }

    private static func lines(of file: URL) -> Set<String> {
        // The last line has its end, unless the phone went off while it was written, and then it isn't all there.
        guard let data = try? Data(contentsOf: file), let end = data.lastIndex(of: UInt8(ascii: "\n")) else { return [] }
        return Set(String(decoding: data[..<end], as: UTF8.self).split(separator: "\n").map(String.init))
    }
}
