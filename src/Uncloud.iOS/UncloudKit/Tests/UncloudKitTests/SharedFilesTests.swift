import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Files and folders people here share with each other (docs/technical.md, Sharing with people here).
struct SharedFilesTests {
    private let priya = #"{"id":"u2","name":"Priya"}"#

    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    @Test func readsWhatOthersShareAndWhatCanBeDoneWithIt() async throws {
        let host = StubHost { [priya] request in
            switch request.url!.path {
            case "/api/files/shared":
                .json(#"{"entries":[{"name":"Family photos","path":".shared/a/Family photos","isDirectory":true,"size":null,"modifiedAt":"2026-12-18T10:00:00+00:00","preview":null,"favorite":true,"owner":\#(priya),"access":"edit","isNew":true,"leaves":true},{"name":"Boiler.pdf","path":".shared/b/Boiler.pdf","isDirectory":false,"size":9,"modifiedAt":"2026-12-18T10:00:00+00:00","preview":"pdf","favorite":false,"owner":\#(priya),"access":"view","isNew":false,"leaves":true}]}"#)
            default:
                .json(#"{"path":".shared/a/Family photos","favorite":true,"owner":\#(priya),"access":"edit","isNew":true,"entries":[{"name":"Porch.jpg","path":".shared/a/Family photos/Porch.jpg","isDirectory":false,"size":5,"modifiedAt":"2026-12-18T10:00:00+00:00","preview":"image","favorite":false,"owner":\#(priya),"access":"edit","isNew":false,"leaves":false}],"skippedCount":0}"#)
            }
        }
        let client = host.client(token: "t")
        let shared = try await client.sharedFiles()
        #expect(shared.map(\.canDownload) == [true, false] && shared.map(\.isNew) == [true, false] && shared[0].owner?.name == "Priya")
        #expect(shared[1].preview == "pdf" && shared[1].leaves == true)
        let folder = try await client.listing(of: shared[0].path)
        #expect(folder.owner == NoteOwner(id: "u2", name: "Priya") && folder.access == "edit" && folder.isNew == true && folder.entries[0].leaves == false)
        #expect(host.requests.map { $0.url!.absoluteString } == ["\(host.address)/api/files/shared", "\(host.address)/api/files?path=.shared/a/Family%20photos"])
    }

    @Test func anOlderHostSaysNothingOfSharing() throws {
        let json = #"{"path":"","favorite":false,"entries":[{"name":"a","path":"a","isDirectory":false,"size":1,"modifiedAt":"2026-12-18T10:00:00+00:00"}],"skippedCount":0}"#
        let listing = try JSONDecoder.uncloud().decode(DirectoryListing.self, from: Data(json.utf8))
        #expect(listing.isNew == nil && listing.owner == nil && listing.entries[0].canDownload && listing.entries[0].leaves == nil)
        #expect(try JSONDecoder.uncloud().decode(NewlyShared.self, from: Data(#"{"notes":1,"lists":0}"#.utf8)).files == nil)
    }

    @Test func anEmptyFolderCanHaveSharedFavorites() {
        let shared = DirectoryListing(path: "", entries: [], skippedCount: 0, favorite: false, isNew: false)
        let older = DirectoryListing(path: "", entries: [], skippedCount: 0, favorite: false)
        let noFavorites = DirectoryListing(path: "", entries: [], skippedCount: 0, isNew: false)
        #expect(shared.canBrowseFavorites)
        #expect(!older.canBrowseFavorites)
        #expect(!noFavorites.canBrowseFavorites)
    }

    @Test func sharesOnesOwnAndSaysWhatsBeenLookedAt() async throws {
        let host = StubHost { request in
            request.url!.path == "/api/files/people"
                ? .json(#"{"people":[{"id":"u2","name":"Priya","mixed":false,"access":"edit","folder":null},{"id":"u3","name":"Theo","mixed":false,"access":null,"folder":"view"}]}"#)
                : .json(#"{"seen":true}"#)
        }
        let client = host.client(token: "t")
        let people = try await client.people(withFile: "Photos")
        #expect(people.map(\.access) == ["edit", nil] && people[1].folder == "view" && people[1].notebook == nil)
        _ = try await client.share(file: "Photos", with: "u3", access: .view)
        _ = try await client.share(file: "Photos", with: "u3", access: nil)
        try await client.sawSharedFile(".shared/a/C++ notes")
        try await client.leaveSharedFile(".shared/a/C++ notes")
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.absoluteString.dropFirst("\(host.address)".count))" } == [
            "POST /api/files/people", "PUT /api/files/people", "PUT /api/files/people",
            "POST /api/files/shared/seen?path=.shared/a/C%2B%2B%20notes", "DELETE /api/files/shared?path=.shared/a/C%2B%2B%20notes",
        ])
        #expect(try sent(host.requests[0]) as NSDictionary == ["paths": ["Photos"]] as NSDictionary)
        #expect(try sent(host.requests[1]) as NSDictionary == ["paths": ["Photos"], "person": "u3", "access": "view"] as NSDictionary)
        // To stop is to give nothing.
        #expect(try sent(host.requests[2])["access"] == nil)
    }

    @Test func anAddressIsReadWithoutWhatSaysWhoseShareItIs() {
        #expect(SharedAddress.names(in: ".shared/a/Family photos/Maine") == ["Family photos", "Maine"])
        #expect(SharedAddress.names(in: "House/Papers") == ["House", "Papers"])
        #expect(SharedAddress.top(of: ".shared/a/Family photos/Maine/Boat.jpg") == ".shared/a/Family photos")
        #expect(SharedAddress.isOne(".shared/a/x") && !SharedAddress.isOne("shared/a"))
        #expect(SharedAddress.share(of: ".shared/a/Boiler.html") == ".shared/a" && SharedAddress.share(of: ".shared/b.html") == ".shared/b.html")
    }

    @Test func whatIsOnlyToLookAtIsAskedForAsTheHostShowsIt() {
        let client = StubHost { _ in .json("{}") }.client(token: "t")
        #expect(client.viewRequest(for: ".shared/b/Boiler.pdf").url?.path == "/api/files/file")
        #expect(client.downloadRequest(for: ".shared/b/Boiler.pdf").url?.path == "/api/files/download")
    }
}
