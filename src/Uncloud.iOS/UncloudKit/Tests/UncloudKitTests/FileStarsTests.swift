import Foundation
import Testing
@testable import UncloudKit

struct FileStarsTests {
    private func entry(_ path: String, _ favorite: Bool?) -> LibraryEntry {
        LibraryEntry(name: path, path: path, isDirectory: false, size: 1, modifiedAt: .distantPast, favorite: favorite)
    }

    @Test func showWhatTheListSaysUntilSomethingIsSaid() {
        var stars = FileStars()
        #expect(stars.isFavorite(entry("a", true)) == true)
        #expect(stars.isFavorite(entry("a", false)) == false)
        _ = stars.say("a", true)
        #expect(stars.isFavorite(entry("a", false)) == true)
        #expect(stars.isFavorite(entry("b", false)) == false)
        // Nothing's shown of them where the host can't keep them.
        #expect(stars.isFavorite(entry("a", nil)) == nil)
    }

    @Test func aListAskedForBeforeTheHostHadHeardDoesNotUndoIt() {
        var stars = FileStars()
        let before = stars.asking()
        let saying = stars.say("a", true)
        stars.learn([entry("a", false)], since: before)
        #expect(stars.isFavorite(entry("a", false)) == true)
        // Asked for while it was still on its way, and answered after.
        let during = stars.asking()
        stars.heard("a", saying)
        stars.learn([entry("a", false)], since: during)
        #expect(stars.isFavorite(entry("a", false)) == true)
        // From then on the host's word is the last, as when it's been changed in a browser.
        stars.learn([entry("a", false)], since: stars.asking())
        #expect(stars.isFavorite(entry("a", true)) == false)
    }

    @Test func oneTheHostCouldNotBeToldOfIsAsItWasUnlessMoreHasBeenSaid() {
        var stars = FileStars()
        let first = stars.say("a", true)
        let tookBack = stars.takeBack("a", first)
        #expect(tookBack)
        #expect(stars.isFavorite(entry("a", false)) == false)

        let second = stars.say("a", true)
        let third = stars.say("a", false)
        let tookBackTheOlder = stars.takeBack("a", second)
        #expect(!tookBackTheOlder)
        stars.heard("a", third)
        #expect(stars.isFavorite(entry("a", true)) == false)
    }

    @Test func asksTheHostForThemAndTellsItOfOne() async throws {
        let host = StubHost { request in
            request.httpMethod == "POST" ? .json(#"{"favorite":true}"#)
                : .json(#"{"entries":[{"name":"2026","path":"Taxes/2026","isDirectory":true,"size":null,"modifiedAt":"2026-10-13T22:58:00+00:00","preview":null,"favorite":true}]}"#)
        }
        let client = host.client(token: "t")
        let found = try await client.favoriteFiles()
        #expect(found.map(\.path) == ["Taxes/2026"])
        #expect(found.first?.favorite == true)
        try await client.favoriteFile("C++ notes/a.txt", true)
        #expect(host.requests.map { $0.url!.absoluteString } == [
            "\(host.address)/api/files/favorites", "\(host.address)/api/files/favorite?path=C%2B%2B%20notes/a.txt",
        ])
    }

    @Test func saysWhetherAFolderAndWhatIsInItAreFavoritesWhereTheHostDoes() throws {
        let decode = { (json: String) in try JSONDecoder.uncloud().decode(DirectoryListing.self, from: Data(json.utf8)) }
        let now = try decode(#"{"path":"A","favorite":true,"entries":[{"name":"b","path":"A/b","isDirectory":false,"size":1,"modifiedAt":"2026-10-13T22:58:00+00:00","favorite":false}],"skippedCount":0}"#)
        #expect(now.favorite == true && now.entries[0].favorite == false)
        let older = try decode(#"{"path":"A","entries":[{"name":"b","path":"A/b","isDirectory":false,"size":1,"modifiedAt":"2026-10-13T22:58:00+00:00"}],"skippedCount":0}"#)
        #expect(older.favorite == nil && older.entries[0].favorite == nil)
    }
}
