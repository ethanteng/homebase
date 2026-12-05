import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Mail through the host's API, as the iPhone app reads and acts on it (docs/mail.md, The iPhone app).
struct MailTests {
    private static let mailboxes = #"""
    {"cursor":42,"together":[{"id":"inbox","name":"Inbox","role":"inbox","unread":3},{"id":"sent","name":"Sent","role":"sent","unread":null}],
     "accounts":[{"id":"a1","address":"ada@gmail.com","connected":true,"gmail":true,"mailboxes":[
       {"id":"a1:inbox","name":"Inbox","role":"inbox","unread":3},
       {"id":"a1:label:C++ club","name":"C++ club","role":null,"unread":null},
       {"id":"a1:folder:Work/2026","name":"Work/2026","role":null,"unread":null}]}]}
    """#

    private static let page = #"""
    {"cursor":42,"conversations":[{"id":7,"account":"a1","subject":"Lunch","from":["Bo"],"snippet":"Shall we?","messages":2,
      "unread":true,"flagged":false,"attachments":true,"latest":"2026-12-03T09:00:00.1234567+00:00","labels":["\\Inbox"]}],
     "next":"1764752400000:7"}
    """#

    private static let conversation = #"""
    {"id":7,"account":"a1","subject":"Lunch","messages":[{"id":11,"account":"a1","messageId":"11@example.test",
      "from":[{"name":"Bo","address":"bo@example.test"}],"to":[{"name":null,"address":"ada@gmail.com"}],"cc":[],
      "replyTo":[],"deliveredTo":["ada@gmail.com"],"subject":"Lunch","date":"2026-12-03T09:00:00+01:00","unread":true,
      "flagged":false,"answered":false,"labels":["\\Inbox"],"folders":[],"deletedAt":null,"downloaded":true,
      "text":"Shall we?","html":true,"attachments":[{"part":2,"name":"menu.pdf","type":"application/pdf","size":2048}],
      "pictures":1}]}
    """#

    @Test func readsTheMailboxesAndWhatEachIsFor() async throws {
        let host = StubHost { _ in .json(Self.mailboxes) }
        let boxes = try await host.client(token: "t").mailboxes()
        #expect(boxes.cursor == 42)
        #expect(boxes.together.map(\.role) == ["inbox", "sent"])
        let account = try #require(boxes.accounts.first)
        #expect(account.gmail && account.connected)
        #expect(account.mailboxes[1].label == "C++ club")
        #expect(account.mailboxes[1].folder == nil)
        #expect(account.mailboxes[2].folder == "Work/2026")
        #expect(host.requests.first?.url?.path == "/api/mail/mailboxes")
    }

    @Test func asksForAMailboxByTheIdItWasGivenSoTheHostReadsItBackExactly() async throws {
        let host = StubHost { _ in .json(Self.page) }
        let page = try await host.client(token: "t").conversations(in: "a1:label:C++ club", before: "1764752400000:7")
        #expect(page.next == "1764752400000:7")
        let summary = try #require(page.conversations.first)
        #expect(summary.unread && summary.attachments && summary.messages == 2)
        // .NET's seven digits after the seconds, read as they came.
        #expect(abs(summary.latest.timeIntervalSince1970 - 1_796_288_400.1234567) < 0.000_001)
        #expect(host.requests.first?.url?.absoluteString
            == "\(host.address)/api/mail/conversations?mailbox=a1%3Alabel%3AC%2B%2B%20club&before=1764752400000%3A7")
    }

    @Test func asksAboutManyConversationsAHundredAtATimeAndPutsTheAnswersTogether() async throws {
        let host = StubHost { _ in .json(Self.page) }
        let ids = (1...250).map(Int64.init)
        let page = try await host.client(token: "t").conversations(ids, in: "inbox")
        #expect(page.conversations.count == 3)
        #expect(page.next == nil)
        let asked = host.requests.compactMap { request in
            URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "ids" }?.value
        }
        #expect(asked.map { $0.split(separator: ",").count } == [100, 100, 50])
        #expect(asked.last?.hasPrefix("201,") == true)
    }

    @Test func searchesEverywhereOrWithinOneMailboxAndCatchesUpOnSomeConversations() async throws {
        let host = StubHost { _ in .json(Self.page) }
        let client = host.client(token: "t")
        _ = try await client.search("tea & cake")
        _ = try await client.search("tea", in: "a1:inbox")
        _ = try await client.conversations([7, 9], in: "inbox")
        _ = try await client.conversations([7], in: nil, matching: "tea")
        #expect(host.requests.map { $0.url!.absoluteString.replacingOccurrences(of: host.address.description, with: "") } == [
            "/api/mail/search?q=tea%20%26%20cake",
            "/api/mail/search?q=tea&mailbox=a1%3Ainbox",
            "/api/mail/conversations?mailbox=inbox&ids=7%2C9",
            "/api/mail/search?q=tea&ids=7",
        ])
    }

    @Test func readsAConversationWithItsMessagesOldestFirst() async throws {
        let host = StubHost { _ in .json(Self.conversation) }
        let conversation = try await host.client(token: "t").conversation(7)
        let message = try #require(conversation.messages.first)
        #expect(message.from == [MailPerson(name: "Bo", address: "bo@example.test")])
        #expect(message.to.first?.shown == "ada@gmail.com")
        #expect(message.inInbox)
        #expect(message.attachments == [MailAttachment(part: 2, name: "menu.pdf", type: "application/pdf", size: 2048)])
        #expect(message.pictures == 1)
        // 09:00 an hour east of UTC is 08:00 UTC.
        #expect(message.date.timeIntervalSince1970 == 1_796_284_800)
    }

    @Test func waitsForChangesLongerThanTheHostHoldsTheAnswer() async throws {
        let host = StubHost { _ in .json(#"{"cursor":43,"conversations":[7],"many":false,"reset":false}"#) }
        let changes = try await host.client(token: "t").mailChanges(since: 42)
        #expect(changes == MailChanges(cursor: 43, conversations: [7], many: false, reset: false))
        let request = try #require(host.requests.first)
        #expect(request.url?.absoluteString == "\(host.address)/api/mail/changes?since=42&wait=25")
        #expect(request.timeoutInterval > 25)
    }

    @Test func actsOnWholeConversationsWithWhatTheHostTakes() async throws {
        let host = StubHost { _ in .json(#"{"cursor":44,"messages":3}"#) }
        let acted = try await host.client(token: "t").act(.move, conversations: [7, 9], folder: "Work/2026")
        #expect(acted.messages == 3)
        let request = try #require(host.requests.first)
        #expect(request.httpMethod == "POST")
        #expect(request.url?.path == "/api/mail/messages/actions")
        #expect(request.value(forHTTPHeaderField: "X-Homebase-Request") == "1")
        let body = try #require(request.httpBody)
        let sent = try #require(JSONSerialization.jsonObject(with: body) as? [String: Any])
        #expect(sent["action"] as? String == "move")
        #expect(sent["conversations"] as? [Int] == [7, 9])
        #expect(sent["folder"] as? String == "Work/2026")
    }

    @Test func aRefusalIsSaidInTheHostsWordsAndSignedOutEndsTheSession() async throws {
        let refused = StubHost { _ in .json(#"{"detail":"That isn’t in Junk."}"#, status: 409) }
        await #expect(throws: UncloudError.refused(status: 409, message: "That isn’t in Junk.")) {
            try await refused.client(token: "t").act(.notspam, conversations: [7])
        }
        let ended = StubHost { _ in .json(#"{"detail":"Your session has ended. Sign in again."}"#, status: 401) }
        await #expect(throws: UncloudError.signedOut("Your session has ended. Sign in again.")) {
            try await ended.client(token: "t").mailboxes()
        }
    }

    @Test(arguments: [
        ("/api/mail/messages/11/body", true),
        ("/api/mail/messages/11/body?pictures=true", true),
        ("/api/mail/messages/11/attachments/2", true),
        ("/api/mail/messages/11/pictures/0", true),
        ("/api/mail/messages/11/attachments/x", false),
        ("/api/mail/messages/11/body/../../accounts", false),
        ("/api/mail/messages/eleven/body", false),
        ("/api/mail/accounts", false),
        ("/api/files/download?path=secret.txt", false),
        ("api/mail/messages/11/body", false),
    ])
    func asksOnlyForAMessagesOwnThings(path: String, allowed: Bool) {
        #expect(UncloudClient.isMessagePart(path) == allowed)
    }

    @Test func fetchesAMessagesPageWithTheSessionAndItsQuery() async throws {
        let host = StubHost { _ in
            StubHost.Reply(status: 200, headers: ["Content-Type": "text/html; charset=utf-8", "Content-Security-Policy": "default-src 'none'"],
                           body: Data("<html><head></head><body>Hi</body></html>".utf8))
        }
        let (data, response) = try await host.client(token: "t").mailPart("/api/mail/messages/11/body?pictures=true")
        #expect(String(decoding: data, as: UTF8.self).contains("Hi"))
        #expect(response.value(forHTTPHeaderField: "Content-Security-Policy") == "default-src 'none'")
        let request = try #require(host.requests.first)
        #expect(request.url?.absoluteString == "\(host.address)/api/mail/messages/11/body?pictures=true")
        #expect(request.value(forHTTPHeaderField: "Cookie") == "uncloud_session=t")
        await #expect(throws: UncloudError.self) { try await host.client(token: "t").mailPart("/api/mail/accounts") }
        #expect(host.requests.count == 1)
    }

    @Test func readsWhetherMailIsOnForThePersonAndAnOlderHostThatDoesntSay() async throws {
        let on = StubHost { _ in .json(#"{"setupNeeded":false,"hostConfigured":true,"user":null,"mail":true}"#) }
        #expect(try await on.client(token: "t").sessionState().mail == true)
        let older = StubHost { _ in .json(#"{"setupNeeded":false,"hostConfigured":true,"user":null}"#) }
        #expect(try await older.client(token: "t").sessionState().mail == nil)
    }
}
