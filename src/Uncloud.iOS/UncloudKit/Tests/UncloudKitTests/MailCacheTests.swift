import Foundation
import Testing
@testable import UncloudKit

/// What the phone keeps of the person's mail, to show at once and to read when the host can't be reached.
struct MailCacheTests {
    private static func folder() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("mail-cache-\(UUID().uuidString)", isDirectory: true)
    }

    private static let conversation = #"""
    {"id":7,"account":"a1","subject":"Lunch","messages":[{"id":11,"account":"a1","messageId":"11@example.test",
      "from":[{"name":"Bo","address":"bo@example.test"}],"to":[{"name":null,"address":"ada@gmail.com"}],"cc":[],
      "replyTo":[],"deliveredTo":["ada@gmail.com"],"subject":"Lunch","date":"2026-12-03T09:00:00.1234567+01:00",
      "unread":true,"flagged":false,"labels":["\\Inbox"],"folders":[],"deletedAt":null,"downloaded":true,
      "text":"Shall we?","html":true,"attachments":[{"part":2,"name":"menu.pdf","type":"application/pdf","size":2048}],
      "pictures":1}]}
    """#

    @Test func keepsAConversationAsItWasReadAndWhen() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        let read = try JSONDecoder.uncloud().decode(MailConversation.self, from: Data(Self.conversation.utf8))
        let saved = Date(timeIntervalSince1970: 1_796_000_000)
        await cache.keep(read, as: "conversations/7", at: saved)

        let kept = try #require(await cache.kept(MailConversation.self, named: "conversations/7"))
        #expect(kept.value == read)
        #expect(kept.saved == saved)
        #expect(await cache.kept(MailConversation.self, named: "conversations/8") == nil)
        // Something else kept under the name is no conversation.
        #expect(await cache.kept(MailMailboxes.self, named: "conversations/7") == nil)
    }

    @Test func keepsAMailboxUnderANameThatsOnlyEverAFileName() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        for name in ["a1:folder:Work/2026", "a1:label:C++ club", "..", "inbox"] {
            await cache.keep([name], as: "lists/\(name)")
        }
        for name in ["a1:folder:Work/2026", "a1:label:C++ club", "..", "inbox"] {
            #expect(await cache.kept([String].self, named: "lists/\(name)")?.value == [name])
        }
        let lists = try FileManager.default.contentsOfDirectory(atPath: root.appendingPathComponent("lists").path)
        #expect(lists.count == 4)
        #expect(lists.allSatisfy { !$0.contains("/") && $0 != ".." && $0 != "." })
        #expect(MailCache.fileName("a1:folder:Work/2026") == "a1%3Afolder%3A%57ork%2F2026")
    }

    @Test func keepsTwoMailboxesThatDifferOnlyByCase() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        await cache.keep(["upper"], as: "lists/a1:folder:Work")
        await cache.keep(["lower"], as: "lists/a1:folder:work")
        #expect(await cache.kept([String].self, named: "lists/a1:folder:Work")?.value == ["upper"])
        #expect(await cache.kept([String].self, named: "lists/a1:folder:work")?.value == ["lower"])
        // The phone's disk doesn't tell these apart unless the names themselves differ ignoring case.
        let upper = MailCache.fileName("a1:folder:Work")
        let lower = MailCache.fileName("a1:folder:work")
        #expect(upper.lowercased() != lower.lowercased())
    }

    @Test func keepsAFolderAndOneInsideItSideBySide() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        await cache.keep(["parent"], as: "lists/a1:folder:Work")
        await cache.keep(["child"], as: "lists/a1:folder:Work/2026")
        #expect(await cache.kept([String].self, named: "lists/a1:folder:Work")?.value == ["parent"])
        #expect(await cache.kept([String].self, named: "lists/a1:folder:Work/2026")?.value == ["child"])
    }

    @Test func keepsANameTooLongForAFileNameUnderAShorterOne() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        let long = "a1:label:" + String(repeating: "Ünïcödé ", count: 30)
        await cache.keep(["one"], as: "lists/\(long)")
        await cache.keep(["two"], as: "lists/\(long)!")
        #expect(await cache.kept([String].self, named: "lists/\(long)")?.value == ["one"])
        #expect(await cache.kept([String].self, named: "lists/\(long)!")?.value == ["two"])
        #expect(MailCache.fileName(long).utf8.count <= MailCache.mostNameBytes)
        #expect(MailCache.fileName(long) != MailCache.fileName(long + "!"))
    }

    @Test func keepsAPartOfAPageWithItsHeaders() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        let part = MailKeptPart(headers: ["Content-Type": "text/html", "Content-Security-Policy": "default-src 'none'"],
                                body: Data("<p>Shall we?</p>".utf8))
        await cache.keep(part, as: "parts//api/mail/messages/11/body?pictures=false")
        #expect(await cache.kept(MailKeptPart.self, named: "parts//api/mail/messages/11/body?pictures=false")?.value == part)
        #expect(await cache.kept(MailKeptPart.self, named: "parts//api/mail/messages/11/body?pictures=true") == nil)
    }

    @Test func forgetsOneConversationsPagesButNotAnothers() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        let body = MailKeptPart(headers: ["Content-Type": "text/html"], body: Data("one".utf8))
        let reply = MailKeptPart(headers: ["Content-Type": "text/html"], body: Data("two".utf8))
        let other = MailKeptPart(headers: ["Content-Type": "text/html"], body: Data("three".utf8))
        let picture = MailKeptPart(headers: ["Content-Type": "image/png"], body: Data([0x89]))
        let parts = [
            (body, MailCache.part("/api/mail/messages/11/body?pictures=false", of: 7)),
            (picture, MailCache.part("/api/mail/messages/11/pictures/0", of: 7)),
            (reply, MailCache.part("/api/mail/messages/12/body?pictures=false", of: 7)),
            (other, MailCache.part("/api/mail/messages/111/body?pictures=false", of: 77)),
        ]
        for (part, name) in parts { await cache.keep(part, as: name) }
        // The conversation's own file let go for room already: its parts are found all the same.
        await cache.forgetParts(of: 7)
        for (_, name) in parts.prefix(3) {
            #expect(await cache.kept(MailKeptPart.self, named: name) == nil)
        }
        #expect(await cache.kept(MailKeptPart.self, named: parts[3].1)?.value == other)
    }

    @Test func forgetsOneAndEverything() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        let cache = MailCache(root: root)
        await cache.keep("one", as: "conversations/1")
        await cache.keep("two", as: "conversations/2")
        await cache.forget("conversations/1")
        #expect(await cache.kept(String.self, named: "conversations/1") == nil)
        #expect(await cache.kept(String.self, named: "conversations/2")?.value == "two")
        await cache.removeAll()
        #expect(!FileManager.default.fileExists(atPath: root.path))
    }

    @Test func letsTheLongestUnusedGoOnceThereIsTooMuch() async throws {
        let root = Self.folder()
        defer { try? FileManager.default.removeItem(at: root) }
        // Each kept value is a little over 1,000 bytes; at most about four fit.
        let cache = MailCache(root: root, mostBytes: 4_500)
        let big = String(repeating: "x", count: 1_000)
        for number in 1...4 {
            await cache.keep(big, as: "conversations/\(number)")
            try await Task.sleep(for: .milliseconds(20))
        }
        // Read last of all, so used last: it stays.
        _ = await cache.kept(String.self, named: "conversations/1")
        try await Task.sleep(for: .milliseconds(20))
        await cache.keep(big, as: "conversations/5")

        #expect(await cache.kept(String.self, named: "conversations/1") != nil)
        #expect(await cache.kept(String.self, named: "conversations/5") != nil)
        #expect(await cache.kept(String.self, named: "conversations/2") == nil)
        let left = try FileManager.default.contentsOfDirectory(atPath: root.appendingPathComponent("conversations").path)
        #expect(left.count <= 3)
    }
}
