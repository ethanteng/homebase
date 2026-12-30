import Foundation
import Testing
@testable import UncloudKit

/// Calls (docs/calls.md) as the app asks the host about them.
@Suite struct CallTests {
    private static let conversation = "0123456789abcdef0123456789abcdef"
    private static let token = "Ab-_5678901234567890zz"

    @Test func readsWhatsHappeningTodayAndRooms() async throws {
        let host = StubHost { _ in
            .json(#"""
                {"at":"https://home.example","reachable":false,
                 "now":[{"title":"#family","path":"/call/chat/0123456789abcdef0123456789abcdef","startedAt":"2027-01-03T23:58:00.1234567+00:00","people":["Nana","Sam"]}],
                 "today":[{"id":"e","title":null,"allDay":false,"start":"2027-01-04T00:00:00+00:00","end":"2027-01-04T01:00:00+00:00","path":"/call/Ab-_5678901234567890zz","with":["Priya","Leo"],"on":0}],
                 "rooms":[{"id":"r","name":null,"own":true,"ask":true,"path":"/call/maya","link":"https://home.example/call/maya","on":0,"waiting":["Leo"]}]}
                """#)
        }
        let page = try await host.client(token: "t").calls(on: CalendarDay("2027-01-03")!, zone: TimeZone(identifier: "America/Los_Angeles")!)
        #expect(host.requests.first?.url?.absoluteString == "\(host.address)/api/calls?day=2027-01-03&zone=America/Los_Angeles")
        #expect(page.reachable == false)
        #expect(page.now.first?.people == ["Nana", "Sam"])
        #expect(page.today.first?.title == nil)
        #expect(page.rooms.first?.waiting == ["Leo"])
        let named = CallRoom(id: "r", name: "Book club", path: "/call/maya", link: "https://home.example/call/maya")
        #expect(page.with(named).rooms == [named])
    }

    @Test func knowsWhereACallIs() throws {
        #expect(CallRoute(path: "/call/maya") == .link("maya"))
        #expect(CallRoute(path: "/call/chat/\(Self.conversation)") == .chat(Self.conversation))
        #expect(CallRoute(path: "/call/chat/nope") == nil)
        #expect(CallRoute(path: "/call/") == nil)
        #expect(CallRoute(path: "/call/a%2Fb") == nil)
        #expect(CallRoute(path: "/files/maya") == nil)
    }

    @Test func opensOnlyLinksToThisUncloud() throws {
        let address = try HostAddress(parsing: "https://home.example")
        func route(_ link: String, at: String? = "https://calls.example") -> CallRoute? { CallRoute(link: URL(string: link)!, at: at, address: address) }
        #expect(route("https://calls.example/call/\(Self.token)") == .link(Self.token))
        #expect(route("https://home.example/call/\(Self.token)/") == .link(Self.token))
        #expect(route("https://home.example/call/\(Self.token)", at: nil) == .link(Self.token))
        // Another Uncloud's, one that only starts the same, and what isn't an event's call.
        #expect(route("https://other.example/call/\(Self.token)") == nil)
        #expect(route("https://home.example.evil.test/call/\(Self.token)") == nil)
        #expect(route("https://home.example/call/maya") == nil)
        #expect(route("https://home.example/call/\(Self.token)?x=1") == nil)
        #expect(route("https://home.example/book/\(Self.token)") == nil)
    }

    @Test func joinsAndStaysOnACall() async throws {
        let host = StubHost { request in
            switch request.url!.path {
            case "/api/call/at/maya": .json(#"{"title":"Maya’s room","name":"Maya","guest":false,"ask":false,"link":"https://home.example/call/maya"}"#)
            case "/api/call/at/maya/join", "/api/call/again":
                .json(#"{"state":"in","ticket":"T","id":"p1","url":"wss://video.test","pass":"P","key":"K"}"#)
            case "/api/call/beat":
                .json(#"{"state":"on","version":8589934592,"people":[{"id":"p1","name":"Maya","guest":false}],"knocking":[{"id":"w","name":"Leo"}],"endsAt":null}"#)
            default: .json(#"{"done":true}"#)
            }
        }
        let client = host.client(token: "t")
        #expect(try await client.aboutCall(.link("maya")) == CallAbout(title: "Maya’s room", link: "https://home.example/call/maya"))
        let pass = try await client.joinCall(.link("maya"))
        #expect(pass == CallPass(ticket: "T", id: "p1", url: "wss://video.test", pass: "P", key: "K"))
        let view = try await client.beatCall(pass.ticket, version: 3)
        #expect(view.version == 8_589_934_592)
        #expect(view.knocking == [CallKnock(id: "w", name: "Leo")])
        try await client.answerKnock("T", id: "w", letIn: true)
        try await client.removeFromCall("T", id: "w")
        #expect(try await client.joinCallAgain("T") == pass)
        try await client.leaveCall("T")
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == [
            "GET /api/call/at/maya", "POST /api/call/at/maya/join", "POST /api/call/beat", "POST /api/call/answer",
            "POST /api/call/remove", "POST /api/call/again", "POST /api/call/leave",
        ])
        func sent(_ index: Int) throws -> [String: Any]? { try JSONSerialization.jsonObject(with: host.requests[index].httpBody!) as? [String: Any] }
        #expect(try sent(2)?["version"] as? Int == 3)
        #expect(try sent(3)?["letIn"] as? Bool == true)
        #expect(try sent(4)?["letIn"] as? Bool == false)
        #expect(try sent(6)?["ticket"] as? String == "T")
    }

    @Test func aConversationsCallIsAskedOfChat() async throws {
        let host = StubHost { _ in .json(##"{"title":"#family","name":"Maya","guest":false,"ask":false,"link":null}"##) }
        #expect(try await host.client(token: "t").aboutCall(.chat(Self.conversation)).link == nil)
        #expect(host.requests.first?.url?.path == "/api/chat/conversations/\(Self.conversation)/call")
    }

    /// A call's link opens for anybody, so the host takes a session that has ended for a guest, who'd wait at the door.
    @Test func aSessionThatHasEndedIsntAGuest() async throws {
        let host = StubHost { request in
            request.httpMethod == "GET" ? .json(#"{"title":"Maya’s room","name":null,"guest":true,"ask":true,"link":"https://home.example/call/maya"}"#)
                : .json(#"{"state":"early","ticket":"W"}"#)
        }
        let client = host.client(token: "old")
        await #expect(throws: UncloudError.signedOut("Your session has ended. Sign in again.")) { try await client.aboutCall(.link("maya")) }
        await #expect(throws: UncloudError.signedOut("Your session has ended. Sign in again.")) { try await client.joinCall(.link("maya")) }
    }

    @Test func makesCallsAndRooms() async throws {
        let room = #"{"id":"r","name":"Book club","own":false,"ask":true,"path":"/call/book-club","link":"https://home.example/call/book-club","on":0,"waiting":[]}"#
        let host = StubHost { request in
            switch (request.httpMethod!, request.url!.path) {
            case ("POST", "/api/calls"): .json(#"{"path":"/call/Ab-_5678901234567890zz","link":"https://home.example/call/Ab-_5678901234567890zz"}"#)
            case ("DELETE", _): .json(#"{"deleted":true}"#)
            case (_, "/api/calls/device"): .json(#"{"registered":true}"#)
            default: .json(room)
            }
        }
        let client = host.client(token: "t")
        #expect(try await client.newCall() == .link(Self.token))
        #expect(try await client.makeCallRoom(name: "Book club").name == "Book club")
        _ = try await client.changeCallRoom("r", newLink: true)
        try await client.deleteCallRoom("r")
        try await client.registerCallDevice(token: String(repeating: "a", count: 64), sandbox: true)
        try await client.forgetCallDevice()
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == [
            "POST /api/calls", "POST /api/calls/rooms", "PATCH /api/calls/rooms/r", "DELETE /api/calls/rooms/r", "PUT /api/calls/device", "DELETE /api/calls/device",
        ])
        // Only what's changed is said, so the name and who's asked stay as they are.
        let change = try JSONSerialization.jsonObject(with: host.requests[2].httpBody!) as? [String: Any]
        #expect(change?.keys.sorted() == ["newLink"])
    }

    @Test func putsCallsIntoWords() {
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        #expect(CallWords.since(now.addingTimeInterval(-30), now: now) == "just started")
        #expect(CallWords.since(now.addingTimeInterval(30), now: now) == "just started")
        #expect(CallWords.since(now.addingTimeInterval(-6 * 60), now: now) == "6 min")
        #expect(CallWords.since(now.addingTimeInterval(-60 * 60), now: now) == "1 hr")
        #expect(CallWords.since(now.addingTimeInterval(-65 * 60), now: now) == "1 hr 5 min")
        #expect(CallWords.together([]) == "")
        #expect(CallWords.together(["Nana"]) == "Nana")
        #expect(CallWords.together(["Nana", "Sam"]) == "Nana and Sam")
        #expect(CallWords.together(["Nana", "Sam", "Leo"]) == "Nana, Sam and Leo")
        #expect(CallWords.together(["Nana", "Sam", "Leo", "Ada"]) == "Nana, Sam and 2 more")
    }

    @Test func aStartedCallIsALineOfItsOwn() {
        func message(call: Bool? = true, deleted: Bool = false, reactions: [ChatReaction]? = nil, replies: ChatReplies? = nil) -> ChatMessage {
            ChatMessage(id: 1, conversation: "c", author: "a", body: "Started a call", createdAt: .now, deleted: deleted, replies: replies, reactions: reactions, call: call)
        }
        #expect(message().isCallLine)
        #expect(!message(call: nil).isCallLine)
        #expect(!message(deleted: true).isCallLine)
        #expect(!message(reactions: [ChatReaction(emoji: "👋", people: ["b"])]).isCallLine)
        #expect(!message(replies: ChatReplies(count: 1)).isCallLine)
    }

    @Test func theSessionSaysWhetherThereAreCalls() async throws {
        let host = StubHost { _ in .json(#"{"setupNeeded":false,"hostConfigured":true,"user":null,"calls":true,"callsAt":"https://home.example"}"#) }
        let state = try await host.client(token: "t").sessionState()
        #expect(state.calls == true && state.callsAt == "https://home.example")
    }
}
