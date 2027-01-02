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

    /// A guest's request, a space with people waiting, and who the person has blocked (docs/chat.md).
    private static let guests = #"""
    {"cursor":3,"me":{"id":"\#(me)","name":"Sam","guest":false,"active":true},
     "conversations":[
      {"id":"w","kind":"channel","name":"welcome","topic":null,"private":false,"everyone":false,"archived":false,"joined":true,
       "people":["\#(me)","\#(jo)"],"readTo":0,"unread":0,"mentions":0,"lastMessage":1,"closed":false,"canArchive":false,"space":"s"},
      {"id":"d","kind":"direct","name":null,"topic":null,"private":true,"everyone":false,"archived":false,"joined":true,
       "people":["\#(me)","\#(jo)"],"readTo":0,"unread":1,"mentions":0,"lastMessage":2,"closed":false,"canArchive":false,
       "space":null,"state":"request"}],
     "channels":[],
     "people":[{"id":"\#(alex)","name":"Alex Ng","guest":false,"active":true},{"id":"\#(jo)","name":"Jo Ann","guest":true,"active":true},
       {"id":"k","name":"Kit","guest":true,"active":true},{"id":"\#(me)","name":"Sam","guest":false,"active":true}],
     "spaces":[{"id":"s","name":"Garden club","slug":"garden-club","about":null,"joining":"ask","question":"Which house?","start":"w",
       "requests":2,"threads":0,"messages":true},
      {"id":"q","name":"Book club","slug":"book-club","about":null,"joining":"open","question":null,"start":null,"requests":0,"threads":0,
       "messages":true}],
     "admin":true,"canMessage":["\#(jo)","\#(alex)"],"blocked":["k"],"directThreads":0}
    """#

    @Test func readsGuestRequestsAndSpaces() async throws {
        let host = StubHost { _ in .json(Self.guests) }
        let overview = try await host.client(token: "t").chat()
        let welcome = overview.conversations[0], request = overview.conversations[1]
        #expect(overview.spaceName(of: welcome) == "Garden club")
        #expect(overview.spaceName(of: request) == nil)
        #expect(request.state == ChatDirectState.request)
        #expect(overview.spacesAsked.map(\.id) == ["s"])
        // Written to: accounts, and the guests something is shared with. Added to a channel: accounts only.
        #expect(overview.writable.map(\.name) == ["Alex Ng", "Jo Ann"])
        #expect(overview.accounts.map(\.name) == ["Alex Ng"])
        let kit = overview.people[2]
        #expect(!overview.canWrite(to: kit) && overview.canBlock(kit) && overview.hasBlocked(kit))
        #expect(!overview.canBlock(overview.people[0]))
        // Kept when something else in the list changes.
        let read = overview.with(threads: 1)
        #expect(read.spaces == overview.spaces && read.admin == true && read.canMessage == overview.canMessage && read.blocked == ["k"])
    }

    @Test func offersNothingNewFromAHostFromBeforeIt() async throws {
        let host = StubHost { _ in .json(Self.overview) }
        let overview = try await host.client(token: "t").chat()
        let jo = try #require(overview.people.first { $0.guest })
        #expect(overview.writable.map(\.name) == ["Alex Ng"])
        #expect(!overview.canWrite(to: jo) && !overview.canBlock(jo) && overview.spacesAsked.isEmpty)
        #expect(overview.conversations.allSatisfy { $0.canWrite && $0.canReach && $0.canChangeOwn })
    }

    @Test func writesReactsAndChangesAsARequestAllows() {
        func can(_ state: String?) -> [Bool] {
            let direct = ChatConversation(id: "d", kind: "direct", state: state)
            return [direct.canWrite, direct.canReach, direct.canChangeOwn]
        }
        #expect(can(nil) == [true, true, true])
        #expect(can(ChatDirectState.open) == [true, true, true])
        #expect(can(ChatDirectState.new) == [true, false, false])
        #expect(can(ChatDirectState.waiting) == [false, false, true])
        for state in [ChatDirectState.request, ChatDirectState.blocked, ChatDirectState.ended, "something later"] {
            #expect(can(state) == [false, false, false])
        }
        #expect(!ChatConversation(id: "c", archived: true).canWrite)
        #expect(!ChatConversation(id: "c", joined: false).canChangeOwn)
    }

    @Test func answersRequestsAndBlocks() async throws {
        let host = StubHost { request in
            switch request.url?.path {
            case "/api/chat/conversations/d/answer":
                .json(#"{"id":"d","kind":"direct","private":true,"everyone":false,"archived":false,"joined":true,"people":[],"readTo":0,"unread":0,"mentions":0,"lastMessage":2,"closed":false,"canArchive":false,"state":"open"}"#)
            case "/api/chat/spaces/s/requests":
                .json(#"{"requests":[{"id":"r","name":"Rosa","answer":"Number 31","askedAt":"2027-01-01T10:00:00+00:00"}]}"#)
            default: .json("{}")
            }
        }
        let client = host.client(token: "t")
        #expect(try await client.answerDirect("d", accept: true).state == ChatDirectState.open)
        try await client.blockInChat("k", true)
        #expect(try await client.chatRequests(for: "s").map(\.answer) == ["Number 31"])
        try await client.answerChatRequest("r", for: "s", letIn: false)
        #expect(host.requests.map(\.httpMethod) == ["POST", "PUT", "GET", "POST"])
        #expect(host.requests[1].url?.path == "/api/chat/people/k/block")
        #expect(host.requests[3].url?.path == "/api/chat/spaces/s/requests/r")
        #expect(host.requests[1].httpBody == Data(#"{"on":true}"#.utf8))
        #expect(host.requests[3].httpBody == Data(#"{"letIn":false}"#.utf8))
    }

    @Test func deletesAChannelWhereTheHostSaysItMay() async throws {
        let host = StubHost { request in
            request.httpMethod == "DELETE" ? .json(#"{"deleted":true}"#)
                : .json(Self.overview.replacingOccurrences(of: #""closed":true,"#, with: #""closed":true,"canDelete":true,"#))
        }
        let client = host.client(token: "t")
        let overview = try await client.chat()
        // Nil from a host from before it said, which is offered no more than a no.
        #expect(overview.conversations.map(\.canDelete) == [nil, nil, true])
        try await client.deleteChannel("x")
        #expect(host.requests[1].httpMethod == "DELETE")
        #expect(host.requests[1].url?.path == "/api/chat/conversations/x")
    }

    @Test func saysWhichConversationsHaveGone() {
        let me = ChatPerson(id: Self.me, name: "Sam")
        func list(_ ids: [String], channels: [String] = []) -> ChatOverview {
            ChatOverview(cursor: 1, me: me, conversations: ids.map { ChatConversation(id: $0) },
                         channels: channels.map { ChatConversation(id: $0, joined: false) }, people: [me])
        }
        // One deleted and one left, which can still be looked in on; and one made since.
        #expect(list(["g", "new"], channels: ["left"]).gone(since: list(["g", "trip", "left"], channels: ["books"])) == ["trip", "books"])
        #expect(list(["g"]).gone(since: list(["g"])).isEmpty)
    }

    @Test func ignoresDelayedListsWithoutClosingNewConversations() {
        let me = ChatPerson(id: Self.me, name: "Sam")
        func list(_ cursor: Int64, _ ids: [String]) -> ChatOverview {
            ChatOverview(cursor: cursor, me: me, conversations: ids.map { ChatConversation(id: $0) }, people: [me])
        }
        let old = list(1, ["g"])
        let made = list(2, ["g", "new"])
        var refreshes = ChatOverview.Refreshes()
        let background = refreshes.begin()
        let action = refreshes.begin()
        // The action's answer comes first, with the newly made channel.
        #expect(refreshes.accept(action, now: made, before: old) == [])
        // A delayed old answer must not say the channel just opened has gone.
        #expect(refreshes.accept(background, now: old, before: made) == nil)

        // A newer request that fails does not invalidate a successful answer still on its way.
        let deletion = refreshes.begin()
        _ = refreshes.begin()
        #expect(refreshes.accept(deletion, now: list(3, ["g"]), before: made) == ["new"])
        // A later reading from a restored host can legitimately have an earlier cursor.
        let restored = refreshes.begin()
        #expect(refreshes.accept(restored, now: list(1, []), before: old) == ["g"])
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

    @Test func readsThreadsReactionsAndGifsAndSendsReplies() async throws {
        let reply = #"{"id":7,"conversation":"g","author":"\#(Self.alex)","body":"Me!","createdAt":"2026-12-06T10:01:00+00:00","editedAt":null,"deleted":false,"attachments":[],"thread":5,"shown":true,"replies":null,"reactions":[],"gif":null,"answers":{"author":"\#(Self.me)","text":"Picnic?","attachments":0}}"#
        let parent = #"{"id":5,"conversation":"g","author":"\#(Self.me)","body":"Picnic?","createdAt":"2026-12-06T10:00:00+00:00","editedAt":null,"deleted":false,"attachments":[],"thread":null,"shown":false,"replies":{"count":1,"lastAt":"2026-12-06T10:01:00+00:00","people":["\#(Self.alex)"],"following":true,"unread":1},"reactions":[{"emoji":"👍","people":["\#(Self.alex)","\#(Self.me)"]}],"gif":null,"answers":null}"#
        let gif = #"{"id":9,"conversation":"g","author":"\#(Self.alex)","body":"","createdAt":"2026-12-06T10:02:00+00:00","editedAt":null,"deleted":false,"attachments":[],"thread":null,"shown":false,"replies":null,"reactions":[],"gif":{"id":"abc123","width":356,"height":200,"title":"Dance","user":"giphy"},"answers":null}"#
        let host = StubHost { request in
            switch request.url?.path {
            case "/api/chat/messages/5/thread":
                return .json(#"{"message":\#(parent),"replies":[\#(reply)],"people":{},"more":false,"readTo":0,"following":true}"#)
            case "/api/chat/threads":
                return .json(#"{"threads":[{"message":\#(parent),"latest":\#(reply)}],"people":{},"more":false}"#)
            case "/api/chat/messages/5/reactions":
                return .json(parent)
            case "/api/chat/conversations/g/messages":
                return .json(request.httpBody.map { String(decoding: $0, as: UTF8.self) }?.contains("abc123") == true ? gif : reply)
            default:
                return .json(#"{"read":true,"following":false}"#)
            }
        }
        let client = host.client(token: "t")

        let thread = try await client.chatThread(5, after: 0, limit: 100)
        #expect(thread.message.replies?.unread == 1)
        #expect(thread.message.reactions?.first?.people.count == 2)
        #expect(thread.replies.first?.isShownReply == true)
        #expect(thread.replies.first?.threadId == 5)
        #expect(thread.replies.first?.answers?.text == "Picnic?")
        #expect(host.requests[0].url?.query == "after=0&limit=100")

        let followed = try await client.chatThreads()
        #expect(followed.threads.first?.latest.body == "Me!")

        let reacted = try await client.reactChat(5, emoji: "👍", on: true)
        #expect(reacted.reactions?.first?.emoji == "👍")
        let reaction = try JSONSerialization.jsonObject(with: host.requests[2].httpBody!) as? [String: Any]
        #expect(reaction?["emoji"] as? String == "👍" && reaction?["on"] as? Bool == true)
        #expect(host.requests[2].httpMethod == "PUT")

        // A reply names its thread, and whether it goes to the conversation too; a message that isn't one says neither.
        _ = try await client.sendChat("Me!", thread: 5, shown: true, in: "g")
        let replied = try JSONSerialization.jsonObject(with: host.requests[3].httpBody!) as? [String: Any]
        #expect(replied?["thread"] as? Int == 5 && replied?["shown"] as? Bool == true)
        _ = try await client.sendChat("Plain", in: "g")
        let plain = try JSONSerialization.jsonObject(with: host.requests[4].httpBody!) as? [String: Any]
        #expect(plain?["thread"] == nil && plain?["shown"] == nil)

        // A GIF goes as GIPHY's id for it, and its size and title: never an address.
        let sent = try await client.sendChat("", gif: ChatGif(id: "abc123", width: 356, height: 200, title: "Dance"), in: "g")
        #expect(sent.gif?.id == "abc123")
        let posted = try JSONSerialization.jsonObject(with: host.requests[5].httpBody!) as? [String: Any]
        let posting = posted?["gif"] as? [String: Any]
        #expect(posting?["id"] as? String == "abc123" && posting?["url"] == nil)

        try await client.readChatThread(5, to: 7)
        try await client.followChatThread(5, false)
        #expect(host.requests[6...7].map { "\($0.httpMethod!) \($0.url!.path)" }
            == ["POST /api/chat/messages/5/read", "PUT /api/chat/messages/5/follow"])
    }

    @Test func countsThreadsWithSomethingNewAndAsksForTheIphonesOwnKey() async throws {
        let withThreads = Self.overview.replacingOccurrences(of: #""channels":[],"#,
            with: #""channels":[],"threads":3,"gifs":{"key":"ios-key","rating":"pg"},"#)
        let host = StubHost { _ in .json(withThreads) }
        let overview = try await host.client(token: "t").chat()
        #expect(overview.attention == 5)
        #expect(overview.gifs?.key == "ios-key")
        #expect(host.requests.first?.url?.query == "app=iphone")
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

    @Test func turnsAnEmojisNameIntoTheEmoji() async throws {
        let names = try #require(await ChatEmojiNames.load())
        #expect(names.named("wave") == "👋")
        #expect(names.named("+1") == "👍")
        #expect(names.named("-1") == "👎")
        #expect(names.named("Stuck-Out-Tongue") == "😛")
        #expect(names.named("flag-us") == "🇺🇸")
        #expect(names.named("notanemoji") == nil)

        #expect(try #require(names.closed(in: "Hi :Wave:")) == ("👋", ":Wave:"))
        #expect(try #require(names.closed(in: "👋:+1:")) == ("👍", ":+1:"))
        for text in ["Hi :wave", "Hi :nothing:", "at 10:30:", "`:wave:", "a:wave:", ":", "::"] {
            #expect(names.closed(in: text) == nil, "\(text)")
        }
    }

    @Test func knowsAnEmojisNameTheKeyboardCorrects() async throws {
        let names = try #require(await ChatEmojiNames.load())
        /// What the last of these changes to the text turns into an emoji.
        func last(_ changes: String...) -> String? {
            var typing = ChatEmojiNames.Typing()
            return changes.map { typing.changed($0, in: names).map { "\($0.emoji) for \($0.typed)" } }.last!
        }
        #expect(last("Hi :wav", "Hi :wave", "Hi :wave:") == "👋 for :wave:")
        // Corrected with the colon, and just before it.
        #expect(last("Hi :thumbsup", "Hi :thumbs up:") == "👍 for :thumbs up:")
        #expect(last("Hi :thumbsup", "Hi :thumbs up", "Hi :thumbs up:") == "👍 for :thumbs up:")
        #expect(last("Hi :rofl", "Hi :roof", "Hi :roof:") == "🤣 for :roof:")
        // Another name put in its place is the one that counts, pasted or typed.
        #expect(last("Hi :smile", "Hi :heart:") == "❤️ for :heart:")
        #expect(last("Hi :smile", "Hi :heart", "Hi :heart:") == "❤️ for :heart:")
        #expect(last("Hi :smile", "Hi :h", "Hi :he", "Hi :hea", "Hi :hear", "Hi :heart", "Hi :heart:") == "❤️ for :heart:")
        #expect(last("Hi :smile", "Hi :q", "Hi :q:") == nil)
        // Not once the writing goes on, and not a name somebody changed their mind about.
        #expect(last("Hi :thumbsup", "Hi :thumbs up ", "Hi :thumbs up o", "Hi :thumbs up o:") == nil)
        #expect(last("Hi :thumbsup", "Hi :thumbsup ", "Hi :thumbsup:") == "👍 for :thumbsup:")
        #expect(last("Hi :wave", "Hi :wav", "Hi :wavx", "Hi :wavx:") == nil)
        #expect(last(":wave", ":", ":t", ":t:") == nil)
    }

    @Test func offersEmojiAsAColonIsTyped() async throws {
        let names = try #require(await ChatEmojiNames.load())
        #expect(names.suggestions(for: "wa").first == ChatEmojiNames.Found(emoji: "👋", name: "wave"))
        #expect(names.suggestions(for: "popper").map(\.emoji) == ["🎉"])
        #expect(names.suggestions(for: "s").count == 6)

        #expect(ChatEmojiNames.asking(in: "Hi Matthew :wa")! == ("wa", 11))
        #expect(ChatEmojiNames.asking(in: "👋:ta")! == ("ta", 1))
        #expect(ChatEmojiNames.asking(in: "`code` :wa") != nil)
        for text in ["10:30", "https://example.com", "note:this", ":D", ":p", "a : b", "std::vector", "`:wa", "```\n:wa", "::wa"] {
            #expect(ChatEmojiNames.asking(in: text) == nil, "\(text)")
        }
    }

    @Test func keepsEmojiNamesInFencedCodeAndLinks() async throws {
        let names = try #require(await ChatEmojiNames.load())
        for before in [
            "  ```js\nconst marker = \"```\";\n",
            "```\ncode\n  ``` ",
            "See https://github.com/search?q=",
            "See (https://example.com/wiki/Item_(name)?q=",
        ] {
            #expect(ChatEmojiNames.asking(in: before + ":wa") == nil, "\(before)")
            var typing = ChatEmojiNames.Typing()
            #expect(typing.changed(before + ":wave", in: names) == nil, "\(before)")
            #expect(typing.changed(before + ":wave:", in: names) == nil, "\(before)")
        }
        for before in [
            "A fence marker looks like ```\n",
            "```\ncode\n  ```\n",
            "See (https://example.com) ",
            "Search https://example.com?q=example and then ",
        ] {
            #expect(try #require(ChatEmojiNames.asking(in: before + ":wa")) == ("wa", before.count))
            #expect(try #require(names.closed(in: before + ":wave:")) == ("👋", ":wave:"))
        }
    }
}
