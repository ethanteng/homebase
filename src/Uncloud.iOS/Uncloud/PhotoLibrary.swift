@preconcurrency import Photos
import UIKit
import UniformTypeIdentifiers
import UncloudKit

/// This phone's photo library, as backing it up needs it (docs/ios.md, Backing up photos): what's in it, each photo's files, and a small
/// picture of each. It's only ever read.
enum PhotoLibrary {
    static var access: PHAuthorizationStatus { PHPhotoLibrary.authorizationStatus(for: .readWrite) }

    /// Asks for it, the first time; after that iOS answers with what was said then.
    static func ask() async -> PHAuthorizationStatus { await PHPhotoLibrary.requestAuthorization(for: .readWrite) }

    private static func options() -> PHFetchOptions {
        let options = PHFetchOptions()
        // The person's own: not what's in a shared album, which is somebody else's as well and may be gone tomorrow.
        options.includeAssetSourceTypes = [.typeUserLibrary]
        // All of a burst, and not only the one that Photos shows for it: once it's deleted here, it's all gone.
        options.includeAllBurstAssets = true
        return options
    }

    /// Every photo and video there is.
    nonisolated static func all() async -> [PhotoLedger.OnPhone] {
        var photos: [PhotoLedger.OnPhone] = []
        PHAsset.fetchAssets(with: options()).enumerateObjects { asset, _, _ in
            if asset.mediaType == .image || asset.mediaType == .video {
                var added: Date?
                #if compiler(>=6.2)
                if #available(iOS 26, *) { added = asset.addedDate }
                #endif
                photos.append(PhotoLedger.OnPhone(id: asset.localIdentifier, taken: asset.creationDate, added: added))
            }
        }
        return photos
    }

    /// These, by what they're known by. One that has been deleted since isn't among them.
    nonisolated static func assets(_ ids: [String]) -> [String: PHAsset] {
        var assets: [String: PHAsset] = [:]
        PHAsset.fetchAssets(withLocalIdentifiers: ids, options: options()).enumerateObjects { asset, _, _ in assets[asset.localIdentifier] = asset }
        return assets
    }

    /// A photo's files as they were taken, the one that's shown first: with a Live Photo's moment, and a raw one beside its JPEG.
    /// What has been done to it since in Photos isn't in them.
    nonisolated static func originals(of asset: PHAsset) -> [PHAssetResource] {
        let all = PHAssetResource.assetResources(for: asset)
        func first(_ types: [PHAssetResourceType]) -> PHAssetResource? { types.lazy.compactMap { type in all.first { $0.type == type } }.first }
        guard let shown = first(asset.mediaType == .video ? [.video, .fullSizeVideo] : [.photo, .fullSizePhoto]) else { return [] }
        return [shown] + (asset.mediaType == .video ? [] : [.alternatePhoto, .pairedVideo].compactMap { first([$0]) })
    }

    /// What one's called, with the ending of what it is when an app saved it without any.
    nonisolated static func name(of resource: PHAssetResource) -> String {
        let name = resource.originalFilename
        let shown = name.drop { $0 == "." }
        guard !shown.contains("."), let ending = UTType(resource.uniformTypeIdentifier)?.preferredFilenameExtension else { return name }
        return "\(shown.isEmpty ? "Photo" : String(shown)).\(ending)"
    }

    /// How big one is, where iOS says without it being fetched.
    nonisolated static func size(of resource: PHAssetResource) -> Int64? {
        #if compiler(>=6.4)
        if #available(iOS 27, *) { return resource.dataSize.map(Int64.init) }
        #endif
        return nil
    }

    /// Writes one out, from iCloud if it isn't on the phone. Cancelled, it stops there and then: PhotoKit knows nothing of whether
    /// photos may go over cellular data, and what it's fetching could be coming that way by now.
    nonisolated static func write(_ resource: PHAssetResource, to file: URL) async throws {
        let options = PHAssetResourceRequestOptions()
        options.isNetworkAccessAllowed = true
        try Data().write(to: file)
        let handle = try FileHandle(forWritingTo: file)
        defer { try? handle.close() }
        do {
            try await stoppable { done in
                let manager = PHAssetResourceManager.default()
                let request = manager.requestData(for: resource, options: options) { data in
                    do { try handle.write(contentsOf: data) } catch { done(.failure(error)) }
                } completionHandler: { error in
                    done(error.map { .failure($0) } ?? .success(()))
                }
                return { PHAssetResourceManager.default().cancelDataRequest(request) }
            }
        } catch {
            // Some of one is never to be taken for all of it.
            try? FileManager.default.removeItem(at: file)
            throw error
        }
    }

    /// A small JPEG, enough to fill a square on the photos screen, or nil when there's none to be had.
    nonisolated static func smallPicture(of asset: PHAsset) async -> Data? {
        let options = PHImageRequestOptions()
        // Once, and as it was taken, which is what's sent.
        options.deliveryMode = .highQualityFormat
        options.version = .original
        options.resizeMode = .exact
        options.isNetworkAccessAllowed = true
        return try? await stoppable { done in
            let request = PHImageManager.default().requestImage(
                for: asset, targetSize: CGSize(width: 320, height: 320), contentMode: .aspectFill, options: options
            ) { image, _ in
                done(.success(image?.jpegData(compressionQuality: 0.7)))
            }
            return { PHImageManager.default().cancelImageRequest(request) }
        }
    }
}

/// Says when something in the photo library has changed.
final class PhotoLibraryWatch: NSObject, PHPhotoLibraryChangeObserver {
    private let changed: @Sendable () -> Void

    init(_ changed: @escaping @Sendable () -> Void) {
        self.changed = changed
        super.init()
        PHPhotoLibrary.shared().register(self)
    }

    deinit { PHPhotoLibrary.shared().unregisterChangeObserver(self) }

    func photoLibraryDidChange(_ change: PHChange) { changed() }
}

/// Sends some of this phone's photos to the host.
struct PhotoSender: Sendable {
    let client: UncloudClient
    let cellular: Bool

    struct Outcome: Sendable {
        /// Those the host has said it has.
        var sent: [String] = []
        /// Those that couldn't be got off the phone.
        var failed: [String] = []
        /// Those that didn't all arrive, to be sent again.
        var again: [String] = []
    }

    /// Where a photo's files are written on their way.
    private static let place = FileManager.default.temporaryDirectory.appendingPathComponent("Photos on their way", isDirectory: true)

    /// Lets go of what an app that was closed partway left there.
    static func tidy() { try? FileManager.default.removeItem(at: place) }

    /// A photo with its files, those that have been written out so far. What PhotoKit says of them never changes, whichever thread
    /// it's asked on, though it only says so of a photo.
    private struct Parcel: @unchecked Sendable {
        let id: String
        let asset: PHAsset
        let originals: [PHAssetResource]
        let names: [String]
        let folder: URL
        var sizes: [Int64?]

        init?(_ asset: PHAsset) {
            let all = PhotoLibrary.originals(of: asset)
            let called = zip(all, PhonePhoto.names(for: all.map(PhotoLibrary.name(of:)))).compactMap { one, name in name.map { (one, $0) } }
            guard !called.isEmpty else { return nil }
            id = asset.localIdentifier
            self.asset = asset
            originals = called.map(\.0)
            names = called.map(\.1)
            sizes = originals.map(PhotoLibrary.size(of:))
            folder = PhotoSender.place.appendingPathComponent(UUID().uuidString, isDirectory: true)
        }

        func file(_ index: Int) -> URL { folder.appendingPathComponent(String(index)) }

        /// Writes its files out, and says how big they are.
        mutating func write() async throws {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            for (index, original) in originals.enumerated() where !FileManager.default.fileExists(atPath: file(index).path) {
                try await PhotoLibrary.write(original, to: file(index))
                sizes[index] = try FileManager.default.attributesOfItem(atPath: file(index).path)[.size] as? Int64
            }
        }

        func photo(with thumbnail: Data? = nil) -> PhonePhoto {
            PhonePhoto(identifier: id, taken: asset.creationDate, files: zip(names, sizes).map { .init(name: $0, bytes: $1 ?? 0) }, thumbnail: thumbnail,
                       seconds: asset.mediaType == .video ? Int(asset.duration) : nil)
        }

        func throwAway() { try? FileManager.default.removeItem(at: folder) }
    }

    /// - Parameter progress: How much of one of them has gone, from 0 to 1.
    /// - Throws: Why nothing more can be sent just now. What's wrong with a photo by itself is in the outcome.
    func send(_ ids: [String], progress: @escaping @Sendable (_ id: String, _ part: Double) -> Void) async throws -> Outcome {
        var outcome = Outcome()
        let assets = PhotoLibrary.assets(ids)
        var parcels: [Parcel] = []
        defer { for parcel in parcels { parcel.throwAway() } }
        for id in ids {
            guard let asset = assets[id] else { continue }
            guard var parcel = Parcel(asset) else { outcome.failed.append(id); continue }
            // The host is asked before anything's got ready, where iOS says how big it is: it may have come from iCloud for nothing.
            if parcel.sizes.contains(nil) {
                do { try await parcel.write() } catch {
                    try Task.checkCancellation()
                    parcel.throwAway()
                    outcome.failed.append(id)
                    continue
                }
            }
            parcels.append(parcel)
        }
        guard !parcels.isEmpty else { return outcome }
        let begun = Dictionary(try await client.beginPhotos(parcels.map { $0.photo() }).map { ($0.id, $0) }) { first, _ in first }
        var going: [(Parcel, PhotoArrival)] = []
        for parcel in parcels {
            guard let arrival = begun[parcel.photo().id] else { outcome.again.append(parcel.id); continue }
            if arrival.here { outcome.sent.append(parcel.id) } else { going.append((parcel, arrival)) }
        }
        guard !going.isEmpty else { return outcome }

        // A few at a time: over a long way, one waits mostly for the answer.
        var ready: [(id: String, photo: PhonePhoto)] = []
        try await withThrowingTaskGroup(of: (String, PhonePhoto?).self) { group in
            var waiting = going.makeIterator()
            func next() {
                guard let (parcel, arrival) = waiting.next() else { return }
                group.addTask { (parcel.id, try await hand(over: parcel, after: arrival) { progress(parcel.id, $0) }) }
            }
            for _ in 0..<3 { next() }
            for try await (id, photo) in group {
                if let photo { ready.append((id, photo)) } else { outcome.failed.append(id) }
                next()
            }
        }
        guard !ready.isEmpty else { return outcome }
        let kept = try await client.finishPhotos(ready.map(\.photo))
        for (id, photo) in ready {
            if kept.contains(photo.id) { outcome.sent.append(id) } else { outcome.again.append(id) }
        }
        return outcome
    }

    /// Sends one photo's files. Nil when it couldn't be got off the phone.
    private func hand(over asked: Parcel, after begun: PhotoArrival, progress: @escaping @Sendable (Double) -> Void) async throws -> PhonePhoto? {
        var (parcel, arrival) = (asked, begun)
        do { try await parcel.write() } catch {
            try Task.checkCancellation()
            return nil
        }
        // Not the size iOS said it was: the host is told what it is.
        if parcel.sizes != asked.sizes {
            guard let now = try await client.beginPhotos([parcel.photo()]).first else { return nil }
            arrival = now
        }
        let photo = parcel.photo()
        let whole = Double(max(1, photo.files.reduce(0) { $0 + $1.bytes }))
        var before: Int64 = 0
        for (index, file) in photo.files.enumerated() {
            let arrived = arrival.here ? file.bytes : index < arrival.arrived.count ? arrival.arrived[index] : 0
            if arrived < file.bytes {
                let gone = before
                try await client.sendPhoto(photo, file: index, from: parcel.file(index), after: arrived, cellular: cellular) { bytes in
                    progress(Double(gone + bytes) / whole)
                }
            }
            before += file.bytes
        }
        return parcel.photo(with: await PhotoLibrary.smallPicture(of: parcel.asset))
    }
}
