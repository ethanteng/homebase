import Foundation
import Synchronization
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

@Suite struct CameraRollTests {
    private var utc: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        return calendar
    }

    private func date(_ text: String) -> Date { ISO8601DateFormatter().date(from: text)! }
    private func photo(_ name: String, _ taken: String) -> RollPhoto {
        RollPhoto(path: "Camera roll/2026/\(name)", size: 1, taken: Int64(date(taken).timeIntervalSince1970 * 1000), kind: .photo)
    }

    // MARK: By day

    @Test func photosAreGroupedByTheDayTheyWereTakenHere() {
        let photos = [photo("d", "2026-12-20T07:30:00Z"), photo("c", "2026-12-20T00:30:00Z"), photo("b", "2026-12-19T23:59:59Z"), photo("a", "2026-12-16T12:00:00Z")]
        let days = PhotoDay.days(of: photos, in: utc)
        #expect(days.map { $0.photos.map(\.name) } == [["d", "c"], ["b"], ["a"]])
        // In California, half past midnight in London is still the day before.
        var west = utc
        west.timeZone = TimeZone(identifier: "America/Los_Angeles")!
        #expect(PhotoDay.days(of: photos, in: west).map { $0.photos.map(\.name) } == [["d", "c", "b"], ["a"]])
        #expect(PhotoDay.days(of: [], in: utc).isEmpty)
    }

    @Test func aDatePickedGoesToThatDayOrTheLastBeforeItWithAnything() {
        let days = PhotoDay.days(of: [photo("c", "2026-12-20T07:30:00Z"), photo("b", "2026-12-16T12:00:00Z"), photo("a", "2026-11-02T12:00:00Z")], in: utc)
        #expect(PhotoDay.nearest(to: date("2026-12-16T23:00:00Z"), in: days, calendar: utc)?.photos.first?.name == "b")
        #expect(PhotoDay.nearest(to: date("2026-12-18T01:00:00Z"), in: days, calendar: utc)?.photos.first?.name == "b")
        #expect(PhotoDay.nearest(to: date("2020-01-01T00:00:00Z"), in: days, calendar: utc)?.photos.first?.name == "a")
        #expect(PhotoDay.nearest(to: .now, in: [], calendar: utc) == nil)
    }

    @Test func aVideoSaysHowLongItIs() {
        func length(_ seconds: Int?, _ kind: RollPhoto.Kind = .video) -> String? { RollPhoto(path: "a", size: 1, taken: 0, kind: kind, seconds: seconds).length }
        #expect(length(42) == "0:42")
        #expect(length(75) == "1:15")
        #expect(length(3723) == "1:02:03")
        #expect(length(nil) == nil)
        #expect(length(3, .live) == nil)
    }

    // MARK: What's to be sent

    private func ledger() -> URL { FileManager.default.temporaryDirectory.appending(path: "ledger-\(UUID().uuidString)") }
    private func onPhone(_ id: String, _ taken: String?) -> PhotoLedger.OnPhone { .init(id: id, taken: taken.map(date)) }

    @Test func everythingIsSentTheLastTakenFirstUntilTheHostHasIt() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("old/L0/001", "2019-01-01T00:00:00Z"), onPhone("undated/L0/001", nil), onPhone("new/L0/001", "2026-12-20T00:00:00Z")]
        #expect(ledger.pending(of: photos).isEmpty)
        try ledger.turnOn(from: nil, of: photos)
        #expect(ledger.pending(of: photos).map(\.id) == ["new/L0/001", "old/L0/001", "undated/L0/001"])
        #expect(try ledger.acknowledged(["new/L0/001"], in: "one"))
        #expect(try ledger.acknowledged(["old/L0/001", "new/L0/001"], in: "one"))
        #expect(ledger.pending(of: photos).map(\.id) == ["undated/L0/001"])

        // The app was closed and opened again.
        let again = PhotoLedger(root: root)
        #expect(again.plan != nil && again.plan?.from == nil)
        #expect(again.pending(of: photos).map(\.id) == ["undated/L0/001"])
        #expect(again.sentCount == 2)
    }

    @Test func fromADateLeavesOutWhatWasThereBeforeItAndNothingThatArrivesLater() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        var photos = [onPhone("2024", "2024-05-01T12:00:00Z"), onPhone("morning", "2026-12-20T00:00:01Z"), onPhone("2025", "2025-05-01T12:00:00Z"), onPhone("undated", nil)]
        // Whatever time of day it's turned on, all of the day counts.
        try ledger.turnOn(from: date("2026-12-20T18:00:00Z"), of: photos, in: utc)
        #expect(ledger.pending(of: photos).map(\.id) == ["morning", "undated"])

        // Somebody sends a photo from 2019: it's new here.
        photos.append(onPhone("sent to me", "2019-05-01T12:00:00Z"))
        #expect(Set(PhotoLedger(root: root).pending(of: photos).map(\.id)) == ["morning", "undated", "sent to me"])
        #expect(try ledger.acknowledged(["morning", "undated", "sent to me"], in: "one"))
        #expect(ledger.pending(of: photos).isEmpty)

        // An earlier date brings in the ones since; a later one takes nothing back, and asks for nothing twice.
        try ledger.turnOn(from: date("2025-01-01T00:00:00Z"), of: photos, in: utc)
        #expect(ledger.pending(of: photos).map(\.id) == ["2025"])
        try ledger.turnOn(from: nil, of: photos, in: utc)
        #expect(ledger.pending(of: photos).map(\.id) == ["2025", "2024"])
        try ledger.turnOn(from: date("2026-12-25T00:00:00Z"), of: photos, in: utc)
        #expect(ledger.pending(of: photos).isEmpty)
    }

    @Test func oneFromBeforeThatOnlyComesIntoSightLaterIsNotNew() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let chosen = date("2026-12-20T18:00:00Z")
        func photo(_ id: String, _ added: String?) -> PhotoLedger.OnPhone { .init(id: id, taken: date("2019-05-01T12:00:00Z"), added: added.map(date)) }
        try ledger.turnOn(from: chosen, of: [], since: chosen, partial: true, in: utc)
        let later = [photo("was there", "2019-05-02T00:00:00Z"), photo("sent to me", "2026-12-21T00:00:00Z"), photo("iOS doesn’t say", nil)]
        #expect(Set(ledger.pending(of: later).map(\.id)) == ["sent to me", "iOS doesn’t say"])
        // All of them let be seen: what was left out is written down again, as of when the date was chosen.
        try ledger.turnOn(from: ledger.plan?.from, of: later, since: chosen, in: utc)
        #expect(PhotoLedger(root: root).pending(of: later).map(\.id) == ["sent to me"])
        #expect(ledger.plan?.partial == false)
    }

    @Test func aHostPutBackFromABackupIsAskedAboutEverythingAgain() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("old", "2020-01-01T00:00:00Z"), onPhone("new", "2026-12-21T00:00:00Z")]
        try ledger.turnOn(from: date("2026-12-20T00:00:00Z"), of: photos, in: utc)
        #expect(try ledger.acknowledged(["new"], in: "one"))
        #expect(try !ledger.found(library: "one"))
        try ledger.finished()
        #expect(try !ledger.found(library: "one"))
        #expect(try !ledger.found(library: nil))
        #expect(ledger.pending(of: photos).isEmpty)
        #expect(try ledger.found(library: "two"))
        let again = PhotoLedger(root: root)
        #expect(again.pending(of: photos).map(\.id) == ["new"])
        #expect(again.lastBackup == nil)
    }

    @Test func unknownGenerationAcknowledgementsAreRecheckedAndStaleRepliesAreRefused() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("old", "2020-01-01T00:00:00Z"), onPhone("new", "2026-12-21T00:00:00Z")]
        try ledger.turnOn(from: nil, of: photos)
        try ledger.sent(["old"])
        try ledger.finished()
        // An old app could persist acknowledgements before it ever received the library generation.
        ledger = PhotoLedger(root: root)
        #expect(ledger.sentCount == 0 && ledger.lastBackup == nil)
        #expect(Set(ledger.pending(of: photos).map(\.id)) == ["old", "new"])
        #expect(try ledger.found(library: "restored"))
        #expect(ledger.lastBackup == nil)
        #expect(try !ledger.acknowledged(["old"], in: "previous"))
        #expect(Set(ledger.pending(of: photos).map(\.id)) == ["old", "new"])
        #expect(try ledger.acknowledged(["new"], in: "restored"))
        #expect(PhotoLedger(root: root).pending(of: photos).map(\.id) == ["old"])
    }

    @Test func oldMetadataOnlyAcknowledgementsAreRecheckedEvenWithAKnownGeneration() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("a", "2020-01-01T00:00:00Z")]
        try ledger.turnOn(from: nil, of: photos)
        #expect(try ledger.acknowledged(["a"], in: "one"))
        let plan = root.appending(path: "plan.json")
        var kept = try #require(JSONSerialization.jsonObject(with: Data(contentsOf: plan)) as? [String: Any])
        kept.removeValue(forKey: "verifiedContents")
        try JSONSerialization.data(withJSONObject: kept).write(to: plan)
        ledger = PhotoLedger(root: root)
        #expect(ledger.pending(of: photos).map(\.id) == ["a"])
        #expect(try ledger.acknowledged(["a"], in: "one"))
        #expect(PhotoLedger(root: root).pending(of: photos).isEmpty)
    }

    @Test func changingToALaterStartDateDoesNotExcludePreviouslyBackedUpPhotosAfterRestore() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let taken = date("2020-01-01T00:00:00Z")
        let photos: [PhotoLedger.OnPhone] = [.init(id: "old", taken: taken, added: taken), .init(id: "excluded", taken: taken, added: taken)]
        try ledger.turnOn(from: nil, of: photos, in: utc)
        #expect(try ledger.acknowledged(["old"], in: "one"))
        let later = date("2026-12-20T00:00:00Z")
        try ledger.turnOn(from: later, of: photos, since: later, in: utc)
        #expect(ledger.pending(of: photos).isEmpty)
        #expect(try ledger.found(library: "two"))
        ledger = PhotoLedger(root: root)
        #expect(ledger.pending(of: photos).map(\.id) == ["old"])
        try ledger.turnOn(from: later, of: photos, since: later, in: utc)
        #expect(ledger.pending(of: photos).map(\.id) == ["old"])
    }

    @Test func thumbnailKeysDistinguishFilesOfTheSameSizeAndTime() {
        let first = photo("a.jpg", "2026-12-20T00:00:00Z")
        let second = photo("b.jpg", "2026-12-20T00:00:00Z")
        #expect(first.size == second.size && first.taken == second.taken)
        #expect(first.pictureKey != second.pictureKey)
    }

    @Test func turnedOffNothingIsSentAndWhatWasSentIsStillKnown() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("a", "2026-12-20T00:00:00Z"), onPhone("b", "2026-12-21T00:00:00Z")]
        try ledger.turnOn(from: nil, of: photos)
        try ledger.allowCellular(true)
        #expect(try ledger.acknowledged(["a"], in: "one"))
        try ledger.finished(at: date("2026-12-20T09:41:00Z"))
        try ledger.turnOff()
        #expect(ledger.pending(of: photos).isEmpty)
        var again = PhotoLedger(root: root)
        #expect(again.plan == nil)
        #expect(again.lastBackup == date("2026-12-20T09:41:00Z"))
        try again.turnOn(from: nil, of: photos)
        #expect(again.cellular)
        #expect(again.pending(of: photos).map(\.id) == ["b"])
    }

    @Test func aLineCutShortIsAPhotoSentAgainAndNothingWorse() throws {
        let root = ledger()
        defer { PhotoLedger.removeAll(at: root) }
        var ledger = PhotoLedger(root: root)
        let photos = [onPhone("aaaa", nil), onPhone("bbbb", nil), onPhone("cccc", nil)]
        try ledger.turnOn(from: nil, of: photos)
        #expect(try ledger.acknowledged(["aaaa", "bbbb"], in: "one"))
        let file = root.appending(path: "sent.txt")
        try Data("aaaa\nbb".utf8).write(to: file)
        #expect(PhotoLedger(root: root).pending(of: photos).map(\.id) == ["bbbb", "cccc"])
        try Data().write(to: file)
        #expect(PhotoLedger(root: root).pending(of: photos).count == 3)
    }

    // MARK: Telling the host

    @Test func aPhotosFilesAreCalledTheSameButForTheirEndings() {
        #expect(PhonePhoto.names(for: ["IMG_1.HEIC", "IMG_1.MOV"]) == ["IMG_1.HEIC", "IMG_1.MOV"])
        #expect(PhonePhoto.names(for: ["IMG_1.JPG", "Raw file.DNG", "copy.jpg"]) == ["IMG_1.JPG", "IMG_1.DNG", nil])
        #expect(PhonePhoto.names(for: []) == [])
        let one = PhonePhoto(identifier: "B84E8479/L0/001", taken: nil, files: [])
        #expect(one.id.count == 32)
        #expect(one.id.allSatisfy { "0123456789abcdef".contains($0) })
        #expect(one.id == PhonePhoto(identifier: "B84E8479/L0/001", taken: .now, files: []).id)
        #expect(one.id != PhonePhoto(identifier: "B84E8479/L0/002", taken: nil, files: []).id)
    }

    @Test func aFileIsSentFromWhereItStoppedAPieceAtATime() async throws {
        let host = StubHost { _ in .json(#"{"bytes":1}"#) }
        let size = UncloudClient.photoPiece * 2 + 5
        let file = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        try Data(count: size).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let photo = PhonePhoto(identifier: "a", taken: date("2026-12-20T00:00:00Z"), files: [.init(name: "a+b.MOV", bytes: Int64(size))])
        let said = Mutex<[Int64]>([])
        try await host.client(token: "t").sendPhoto(photo, file: 0, from: file, after: 10, cellular: false) { bytes in said.withLock { $0.append(bytes) } }

        let first = Int64(10 + UncloudClient.photoPiece), second = first + Int64(UncloudClient.photoPiece)
        #expect(said.withLock { $0 } == [first, Int64(size)] || said.withLock { $0 } == [first, second, Int64(size)])
        let requests = host.requests
        #expect(requests.allSatisfy { $0.httpMethod == "PUT" && $0.url?.path == "/api/photos/\(photo.id)" })
        #expect(requests[0].url?.query?.contains("name=a%2Bb.MOV") == true)
        #expect(requests[0].url?.query?.contains("offset=10&size=\(size)") == true)
        #expect(requests.reduce(0) { $0 + ($1.httpBody?.count ?? 0) } == size - 10)
    }

    @Test func aLongVideoIsWaitedForAsLongAsReadingItTakes() {
        func patience(_ bytes: Int64...) -> TimeInterval {
            UncloudClient.patience(for: bytes.map { PhonePhoto(identifier: "\($0)", taken: nil, files: [.init(name: "a.MOV", bytes: $0)]) })
        }
        #expect(patience(3_000_000, 4_000_000) == 120)
        #expect(patience(20_000_000_000) == 500)
    }

    @Test func onlyWhatTheHostSaysIsThereCountsAsThere() async throws {
        let photos = ["a", "b"].map { PhonePhoto(identifier: $0, taken: nil, files: [.init(name: "\($0).JPG", bytes: 1)], thumbnail: Data([1, 2, 3])) }
        let host = StubHost { request in
            request.url!.path.hasSuffix("finish")
                ? .json(#"{"library":"one","photos":[{"id":"\#(photos[0].id)","path":"Camera roll/2026/a.JPG"},{"id":"\#(photos[1].id)","path":null}]}"#)
                : .json(#"{"library":"one","photos":[{"id":"\#(photos[0].id)","here":true,"arrived":[1]},{"id":"\#(photos[1].id)","here":false,"arrived":[0]}]}"#)
        }
        let client = host.client(token: "t")
        let begun = try await client.beginPhotos(photos)
        let kept = try await client.finishPhotos(photos)
        #expect(begun.library == "one" && kept.library == "one")
        #expect(begun.photos == [.init(id: photos[0].id, here: true, arrived: [1]), .init(id: photos[1].id, here: false, arrived: [0])])
        #expect(kept.photos == [photos[0].id])
        #expect(!String(decoding: host.requests[0].httpBody!, as: UTF8.self).contains("thumbnail"))
        #expect(String(decoding: host.requests[1].httpBody!, as: UTF8.self).contains(#""thumbnail":"AQID""#))
    }

    @Test func theCameraRollIsReadOnceAndThenOnlyWhenItHasChanged() async throws {
        let host = StubHost { request in
            request.value(forHTTPHeaderField: "If-None-Match") == "W/\"1\"" ? .init(status: 304)
                : .json(#"{"photos":[{"path":"Camera roll/2026/IMG_1.MOV","size":5,"taken":1797000000000,"kind":"video","seconds":42}]}"#, headers: ["ETag": "W/\"1\""])
        }
        let client = host.client(token: "t")
        let roll = try #require(try await client.cameraRoll(unlessStill: nil))
        #expect(roll.photos == [RollPhoto(path: "Camera roll/2026/IMG_1.MOV", size: 5, taken: 1_797_000_000_000, kind: .video, seconds: 42)])
        #expect(roll.photos[0].entry.name == "IMG_1.MOV")
        #expect(try await client.cameraRoll(unlessStill: roll.tag) == nil)
    }
}
