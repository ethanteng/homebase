import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Chat through the host's API, as the iPhone app reads and writes it (docs/chat.md, The iPhone app).
struct ChatTests {
    private static let me = String(repeating: "a", count: 32)
    private static let alex = String(repeating: "b", count: 32)
    private static let jo = String(repeating: "c", count: 32)

    private static let overview = #"""
    {"cursor":12,"me":{"id":"\#(me)","name":"Sam","guest":false,"active":true},
     "conversations":[
      {"id":"g","kind":"channel","name":"general","topic":null,"private":false,"everyone":true,"archived":false,"joined":true,
       "people":["\#(me)","\#(alex)"],"readTo":3,"unread":1,"mentions":0,"lastMessage":4,
       "lastMessageAt":"2026-12-06T10:00:00+00:00","closed":false,"canArchive":false,
       "last":{"author":"\#(alex)","text":"Bins tonight <@\#(me)>","attachments":0}},
      {"id":"d","kind":"direct","name":null,"topic":null,"private":true,"everyone":false,"archived":false,"joined":true,
       "people":["\#(me)","\#(alex)"],"readTo":0,"unread":2,"mentions":0,"lastMessage":9,"lastMessageAt":null,"closed":false,
       "canArchive":false,"last":{"author":"\#(alex)","text":"","attachments":2}},
      {"id":"x","kind":"direct","name":null,"topic":null,"private":true,"everyone":false,"archived":false,"joined":true,
       "people":["\#(me)","\#(jo)"],"readTo":0,"unread":5,"mentions":0,"lastMessage":11,"lastMessageAt":null,"closed":true,
       "canArchive":false}],
     "channels":[],
     "people":[{"id":"\#(me)","name":"Sam","guest":false,"active":true},{"id":"\#(alex)","name":"Alex Ng","guest":false,"active":true},
       {"id":"\#(jo)","name":"Jo Ann","guest":true,"active":true}]}
    """#

    @Test func readsTheListMostRecentFirstWithoutWhatWasClosed() async throws {
        let host = StubHost { _ in .json(Self.overview) }
        let overview = try await host.client(token: "t").chat()
        #expect(overview.recent.map(\.id) == ["d", "g"])
        // A direct message's new ones, and a channel's mentions; the closed one counts for nothing.
        #expect(overview.attention == 2)
        #expect(overview.conversations[1].isPrivate)
        #expect(overview.conversations[2].last == nil)
        let people = Dictionary(uniqueKeysWithValues: overview.people.map { ($0.id, $0) })
        let general = overview.conversations[0], direct = overview.conversations[1]
        #expect(ChatMarkup.preview(general.last!, in: general, me: Self.me, people: people) == "Alex: Bins tonight @Sam")
        #expect(ChatMarkup.preview(direct.last!, in: direct, me: Self.me, people: people) == "2 files")
        #expect(direct.title(me: Self.me, people: people) == "Alex Ng")
        let three = ChatConversation(id: "t", kind: "direct", people: [Self.me, Self.alex, Self.jo, "d"])
        #expect(three.title(me: Self.me, people: people) == "Alex Ng, Jo Ann and Somebody")
        let five = ChatConversation(id: "f", kind: "direct", people: [Self.me, Self.alex, Self.jo, "d", "e"])
        #expect(five.title(me: Self.me, people: people) == "Alex Ng, Jo Ann and 2 more")
        #expect(host.requests.first?.url?.path == "/api/chat")
    }

    @Test func sendsWhatsWrittenAndAsksForPagesByWhereTheyStart() async throws {
        let message = #"{"id":5,"conversation":"g","author":"\#(Self.me)","body":"Hi","createdAt":"2026-12-06T10:00:00.5+00:00","editedAt":null,"deleted":false,"attachments":[{"id":"f","name":"a.png","size":3,"kind":"image"}]}"#
        let host = StubHost { request in
            if request.url?.path.hasSuffix("/messages") == true, request.httpMethod == "GET" {
                return .json(#"{"messages":[\#(message)],"people":{},"more":true,"readTo":4}"#)
            }
            return .json(message)
        }
        let client = host.client(token: "t")
        let sent = try await client.sendChat("Hi", attachments: ["f"], in: "g")
        #expect(sent.attachments.first?.kind == "image")
        let body = try #require(host.requests[0].httpBody)
        let posted = try JSONSerialization.jsonObject(with: body) as? [String: Any]
        #expect(posted?["body"] as? String == "Hi")
        #expect(posted?["attachments"] as? [String] == ["f"])
        #expect(host.requests[0].url?.path == "/api/chat/conversations/g/messages")

        let page = try await client.chatMessages(in: "g", after: 4, limit: 100)
        #expect(page.more && page.readTo == 4)
        #expect(host.requests[1].url?.query == "after=4&limit=100")
    }

    @Test func uploadsAFileAsItIsByItsName() async throws {
        let host = StubHost { _ in .json(#"{"id":"u","name":"IMG 1.jpg","size":4,"kind":"image"}"#) }
        let upload = try await host.client(token: "t").uploadChat(Data([1, 2, 3, 4]), name: "IMG 1.jpg")
        #expect(upload.id == "u")
        let request = try #require(host.requests.first)
        #expect(request.url?.absoluteString == "\(host.address)/api/chat/uploads?name=IMG%201.jpg")
        #expect(request.value(forHTTPHeaderField: "Content-Type") == "application/octet-stream")
        #expect(request.httpBody == Data([1, 2, 3, 4]))
    }

    @Test func registersThisPhoneAndSaysWhatEachConversationTellsIt() async throws {
        let host = StubHost { request in
            if request.url?.path.hasSuffix("/notify") == true {
                return .json(#"{"id":"g","kind":"channel","name":"general","topic":null,"private":false,"everyone":true,"archived":false,"joined":true,"people":[],"readTo":0,"unread":0,"mentions":0,"lastMessage":0,"lastMessageAt":null,"closed":false,"canArchive":false,"notify":"all"}"#)
            }
            return .json(#"{"registered":true,"removed":true}"#)
        }
        let client = host.client(token: "t")
        try await client.registerChatDevice(token: String(repeating: "a", count: 64), sandbox: true)
        try await client.forgetChatDevice()
        let general = try await client.setChatNotify("g", to: "all")
        #expect(general.notify == "all")
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" }
            == ["PUT /api/chat/device", "DELETE /api/chat/device", "PUT /api/chat/conversations/g/notify"])
        let registered = try JSONSerialization.jsonObject(with: host.requests[0].httpBody!) as? [String: Any]
        #expect(registered?["sandbox"] as? Bool == true)
        let notify = try JSONSerialization.jsonObject(with: host.requests[2].httpBody!) as? [String: Any]
        #expect(notify?["notify"] as? String == "all")
    }

    @Test func asksForAnAttachmentToDownload() {
        let request = UncloudClient(address: try! HostAddress(parsing: "https://h.test"), token: "t")
            .chatAttachmentRequest("f", download: true)
        #expect(request.url?.query == "download=true")
    }

    @Test func readsFormattingAsTheWebDoes() {
        #expect(ChatMarkup.spans("**hi** _there_ `x < y` <@\(Self.alex)> see https://en.wikipedia.org/wiki/Mercury_(planet).") == [
            .bold([.text("hi")]), .text(" "), .italic([.text("there")]), .text(" "), .code("x < y"), .text(" "),
            .mention(Self.alex), .text(" see "), .link("https://en.wikipedia.org/wiki/Mercury_(planet)"), .text("."),
        ])
        // A list's line, and a copy, read without the marks.
        #expect(ChatMarkup.plain("Got _fresh_ **bread** `now` <@\(Self.alex)>", people: [Self.alex: ChatPerson(id: Self.alex, name: "Alex")])
            == "Got fresh bread now @Alex")
        // Underscores inside a word aren't italics.
        #expect(ChatMarkup.spans("snake_case_name") == [.text("snake_case_name")])
        #expect(ChatMarkup.blocks("> quoted\n> more\nplain\n```\ncode()\n```") == [
            .quote([[.text("quoted")], [.text("more")]]), .paragraph([[.text("plain")]]), .code("code()"),
        ])
    }

    @Test func sendsJustTheMentionsThatWereChosen() {
        let people = [Self.alex: ChatPerson(id: Self.alex, name: "Alex"), Self.jo: ChatPerson(id: Self.jo, name: "Alex")]
        // Two people called Alex, each chosen once, and the name typed a third time without choosing it.
        let chosen = [ChatChosen(at: 0, name: "Alex", id: Self.alex), ChatChosen(at: 10, name: "Alex", id: Self.jo)]
        let typed = "@Alex and @Alex, not @Alex"
        #expect(ChatMentions.body(typed, chosen: chosen) == "<@\(Self.alex)> and <@\(Self.jo)>, not @Alex")
        // Writing before them moves them along; writing into one makes it text again.
        let longer = "Hi \(typed)"
        #expect(ChatMentions.body(longer, chosen: ChatMentions.keep(chosen, from: typed, to: longer))
            == "Hi <@\(Self.alex)> and <@\(Self.jo)>, not @Alex")
        let into = "@Alex and @Al, not @Alex"
        #expect(ChatMentions.body(into, chosen: ChatMentions.keep(chosen, from: typed, to: into)) == "<@\(Self.alex)> and @Al, not @Alex")
        // Typed on after the name, it's another name.
        #expect(ChatMentions.body("@Alexandra", chosen: [ChatChosen(at: 0, name: "Alex", id: Self.alex)]) == "@Alexandra")

        let (text, back) = ChatMentions.names("Hi <@\(Self.alex)>!", people: people)
        #expect(text == "Hi @Alex!")
        #expect(ChatMentions.body(text, chosen: back) == "Hi <@\(Self.alex)>!")
    }

    @Test func offersPeopleAsAnAtIsTyped() {
        #expect(ChatMentions.asking(in: "Thanks @an")! == ("an", 7))
        #expect(ChatMentions.asking(in: "mail@example") == nil)
        #expect(ChatMentions.asking(in: "@")! == ("", 0))
        let people = [ChatPerson(id: "1", name: "Jo Ann"), ChatPerson(id: "2", name: "Annie"), ChatPerson(id: "3", name: "Sam")]
        #expect(ChatMentions.suggestions(for: "an", among: people).map(\.name) == ["Jo Ann", "Annie"])
    }
}
