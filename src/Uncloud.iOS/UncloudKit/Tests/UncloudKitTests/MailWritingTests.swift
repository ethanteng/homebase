import Foundation
import Synchronization
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Writing mail from the iPhone (docs/mail.md, Writing and sending): the web's rules, and the host's endpoints.
struct MailWritingTests {
    private static func message(from: [MailPerson], to: [MailPerson], cc: [MailPerson] = [], replyTo: [MailPerson] = [],
                                deliveredTo: [String] = [], text: String? = "Shall we?") -> MailMessage {
        MailMessage(id: 11, account: "a1", messageId: "11@example.test", from: from, to: to, cc: cc, replyTo: replyTo,
                    deliveredTo: deliveredTo, subject: "Lunch", date: Date(timeIntervalSince1970: 0), unread: false,
                    flagged: false, labels: [], folders: ["INBOX"], deletedAt: nil, downloaded: true, text: text,
                    html: false, attachments: [], pictures: 0)
    }

    private static let account = #"""
    [{"id":"a1","address":"ada@example.test","provider":"other","providerName":"Other","imap":null,"smtp":null,
      "addedAt":"2026-12-01T00:00:00Z","copy":{"state":"current","messages":3,"downloaded":3,"problem":null},
      "aliases":[{"address":"shop@family.example","name":null,"state":"works","detail":null,"checkedAt":null},
                 {"address":"old@family.example","name":null,"state":"refused","detail":"No.","checkedAt":null}]}]
    """#

    private static let bo = MailPerson(name: "Bo", address: "bo@example.test")
    private static let ada = MailPerson(name: "Ada", address: "ada@example.test")
    private static let cy = MailPerson(name: nil, address: "cy@example.test")

    // MARK: Addresses as they're typed

    @Test func readsAddressesWithoutSplittingAQuotedNameOrWhatsInsideBrackets() {
        let typed = #""Doe, Jane" <jane@example.test>; bo@example.test,  , <odd,one@example.test>"#
        #expect(MailWriting.addresses(typed) == [#""Doe, Jane" <jane@example.test>"#, "bo@example.test", "<odd,one@example.test>"])
        #expect(MailWriting.addresses("") == [])
        // One to a line, as a list pasted in, or return pressed in the field: each is their own address.
        #expect(MailWriting.addresses("ada@example.test\nbo@example.test") == ["ada@example.test", "bo@example.test"])
        #expect(MailWriting.addresses("ada@example.test\r\nbo@example.test") == ["ada@example.test", "bo@example.test"])
    }

    @Test func takesASuggestionInPlaceOfWhatsBeingTyped() {
        #expect(MailWriting.typing("bo@example.test, cy").text == "cy")
        #expect(MailWriting.taking(Self.cy, into: "Bo <bo@example.test>, c").text == "Bo <bo@example.test>, cy@example.test, ")
        #expect(MailWriting.taking(Self.bo, into: "b").text == "Bo <bo@example.test>, ")
        #expect(MailWriting.taking(Self.bo, into: "ada@example.test\nb").text == "ada@example.test, Bo <bo@example.test>, ")
    }

    @Test func offersAndTakesForTheAddressWhereTheCaretIs() throws {
        let typed = "b, cy@example.test"
        let caret = typed.index(after: typed.startIndex)
        #expect(MailWriting.typing(typed, at: caret).text == "b")
        let taken = MailWriting.taking(Self.bo, into: typed, at: caret)
        #expect(taken.text == "Bo <bo@example.test>, cy@example.test")
        // The caret goes after the comma that follows the person taken.
        #expect(taken.text[..<taken.caret] == "Bo <bo@example.test>, ")
        // Between two addresses, the one before the caret.
        let middle = "ada@example.test, d, cy@example.test"
        let inD = try #require(middle.range(of: ", d,")).lowerBound
        let afterD = middle.index(inD, offsetBy: 3)
        #expect(MailWriting.typing(middle, at: afterD).text == "d")
        #expect(MailWriting.taking(MailPerson(name: "Dee", address: "dee@example.test"), into: middle, at: afterD).text
            == "ada@example.test, Dee <dee@example.test>, cy@example.test")
    }

    @Test func quotesANameThatWouldOtherwiseReadAsTwoPeople() {
        #expect(MailWriting.written(MailPerson(name: "Doe, Jane", address: "jane@example.test")) == #""Doe, Jane" <jane@example.test>"#)
        #expect(MailWriting.written(MailPerson(name: #"Al "the pal""#, address: "al@example.test"))
            == #""Al \"the pal\"" <al@example.test>"#)
        #expect(MailWriting.written(Self.cy) == "cy@example.test")
    }

    @Test func putsReOrFwdInFrontOnce() {
        #expect(MailWriting.prefixed("Re:", "Lunch") == "Re: Lunch")
        #expect(MailWriting.prefixed("Re:", "RE: Lunch") == "RE: Lunch")
        #expect(MailWriting.prefixed("Fwd:", nil) == "Fwd:")
    }

    // MARK: Who a reply goes to, and from

    @Test func repliesToReplyToOrTheSenderAndNeverThePersonThemselves() throws {
        let accounts = try JSONDecoder.uncloud().decode([MailAccount].self, from: Data(Self.account.utf8))
        let ours = MailWriting.ownAddresses(accounts)
        #expect(ours == ["ada@example.test", "shop@family.example", "old@family.example"])

        let asked = Self.message(from: [Self.bo], to: [Self.ada, Self.cy], replyTo: [MailPerson(name: nil, address: "list@example.test")])
        #expect(MailWriting.answerRecipients(asked, ours: ours, everybody: false).to.map(\.address) == ["list@example.test"])
        let all = MailWriting.answerRecipients(asked, ours: ours, everybody: true)
        #expect(all.cc.map(\.address) == ["cy@example.test"])
        #expect(MailWriting.repliesToMore(asked, ours: ours))

        // What the person sent themselves: a reply goes on to whoever they sent it to.
        let mine = Self.message(from: [Self.ada], to: [Self.bo])
        #expect(MailWriting.answerRecipients(mine, ours: ours, everybody: false).to.map(\.address) == ["bo@example.test"])
        #expect(!MailWriting.repliesToMore(Self.message(from: [Self.bo], to: [Self.ada]), ours: ours))
    }

    @Test func repliesFromTheAliasAMessageCameToWhenItWorks() throws {
        let account = try #require(try JSONDecoder.uncloud().decode([MailAccount].self, from: Data(Self.account.utf8)).first)
        #expect(MailWriting.sendsFrom(account) == ["ada@example.test", "shop@family.example"])
        let toAlias = Self.message(from: [Self.bo], to: [MailPerson(name: nil, address: "SHOP@family.example")])
        #expect(MailWriting.replyFrom(toAlias, account: account) == "shop@family.example")
        let delivered = Self.message(from: [Self.bo], to: [MailPerson(name: nil, address: "list@example.test")],
                                     deliveredTo: ["shop@family.example"])
        #expect(MailWriting.replyFrom(delivered, account: account) == "shop@family.example")
        let refused = Self.message(from: [Self.bo], to: [MailPerson(name: nil, address: "old@family.example")])
        #expect(MailWriting.replyFrom(refused, account: account) == "ada@example.test")
    }

    @Test func readsAnAccountFromBeforeAliases() throws {
        let older = #"[{"id":"a1","address":"ada@example.test","providerName":"Other","copy":{"state":"current","messages":0,"downloaded":0,"problem":null}}]"#
        let account = try #require(try JSONDecoder.uncloud().decode([MailAccount].self, from: Data(older.utf8)).first)
        #expect(account.aliases.isEmpty)
    }

    // MARK: How a message starts

    @Test func quotesWhatAReplyAnswersBelowWhereItsWritten() {
        let message = Self.message(from: [Self.bo], to: [Self.ada], text: "Shall we?\n\nBo")
        let start = MailWriting.start(.reply, answering: message) { _ in "Thu 1 Jan" }
        #expect(start == "\n\nOn Thu 1 Jan, Bo wrote:\n\n> Shall we?\n>\n> Bo")
        #expect(MailWriting.start(.new, answering: message) { _ in "" } == "")
        #expect(MailWriting.start(.reply, answering: Self.message(from: [Self.bo], to: [Self.ada], text: nil)) { _ in "" } == "")
    }

    @Test func saysWhoWroteByTheirNameTrimmedOrElseTheirAddress() {
        let spaced = Self.message(from: [MailPerson(name: "  Bo  ", address: "bo@example.test")], to: [Self.ada])
        #expect(MailWriting.start(.reply, answering: spaced) { _ in "Thu" }.contains("On Thu, Bo wrote:"))
        let blank = Self.message(from: [MailPerson(name: "   ", address: "bo@example.test")], to: [Self.ada])
        #expect(MailWriting.start(.reply, answering: blank) { _ in "Thu" }.contains("On Thu, bo@example.test wrote:"))
    }

    @Test func passesAMessageOnWithWhoItWasFromAndTo() {
        let message = Self.message(from: [Self.bo], to: [Self.ada, Self.cy], text: "Menu attached.")
        let start = MailWriting.start(.forward, answering: message) { _ in "Thu 1 Jan" }
        #expect(start == """


            ---------- Forwarded message ----------
            From: Bo <bo@example.test>
            Date: Thu 1 Jan
            Subject: Lunch
            To: Ada <ada@example.test>, cy@example.test

            > Menu attached.
            """)
    }

    @Test func saysWhereAVeryLongQuoteStops() {
        let long = String(repeating: "a", count: MailWriting.quotedMost + 10)
        let start = MailWriting.start(.reply, answering: Self.message(from: [Self.bo], to: [Self.ada], text: long)) { _ in "" }
        #expect(start.hasSuffix("> [The rest of this message isn’t quoted.]"))
        #expect(!start.contains(String(repeating: "a", count: MailWriting.quotedMost + 1)))
    }

    // MARK: The host's endpoints

    @Test func keepsADraftNewThenInPlaceAndThrowsItAway() async throws {
        let kept = #"""
        {"id":"d1","kind":"reply","account":"a1","to":["bo@example.test"],"cc":[],"bcc":[],"subject":"Re: Lunch","html":"",
         "text":"Friday?","inReplyTo":11,"forward":null,"answers":"11@example.test","attachments":[],
         "saved":"2026-12-05T10:00:00+00:00","lost":false,"source":null,"from":null,"passing":null}
        """#
        let host = StubHost { request in
            request.httpMethod == "DELETE" ? .json(#"{"deleted":true}"#) : .json(kept)
        }
        let client = host.client(token: "t")
        let write = MailDraftWrite(kind: .reply, account: "a1", to: ["bo@example.test"], cc: [], bcc: [], subject: "Re: Lunch",
                                   html: "", text: "Friday?", inReplyTo: 11, answers: "11@example.test")
        let draft = try await client.saveMailDraft(write, as: nil)
        #expect(draft.id == "d1" && draft.kind == .reply && draft.inReplyTo == 11 && !draft.lost)
        _ = try await client.saveMailDraft(write, as: "d1")
        try await client.deleteMailDraft("d1")

        let requests = host.requests
        #expect(requests.map(\.httpMethod) == ["POST", "PUT", "DELETE"])
        #expect(requests.map { $0.url?.path } == ["/api/mail/drafts", "/api/mail/drafts/d1", "/api/mail/drafts/d1"])
        let body = try #require(requests[0].httpBody)
        let sent = try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
        #expect(sent["kind"] as? String == "reply")
        #expect(sent["answers"] as? String == "11@example.test")
        // Left out, not sent as null, when there's nothing.
        #expect(sent["forward"] == nil && sent["from"] == nil)
    }

    @Test func readsTheDraftsKeptAndOneWhole() async throws {
        let host = StubHost { request in
            if request.url?.path == "/api/mail/drafts" {
                return .json(#"[{"id":"d1","kind":"new","account":null,"to":[],"subject":"","snippet":"","attachments":0,"saved":"2026-12-05T10:00:00Z"}]"#)
            }
            return .json(#"{"id":"d1","kind":"forward","account":"a1","to":[],"cc":[],"bcc":[],"subject":"Fwd: Lunch","html":"<p>x</p>","text":"x","inReplyTo":null,"forward":null,"answers":"11@example.test","attachments":[{"id":"u1","name":"menu.pdf","type":"application/pdf","size":2048}],"saved":"2026-12-05T10:00:00Z","lost":true,"passing":["menu.pdf",null]}"#)
        }
        let client = host.client(token: "t")
        let drafts = try await client.mailDrafts()
        #expect(drafts.map(\.id) == ["d1"] && drafts[0].account == nil)
        let draft = try await client.mailDraft("d1")
        #expect(draft.lost && draft.kind == .forward && draft.passing == ["menu.pdf", nil])
        #expect(draft.attachments.map(\.name) == ["menu.pdf"])
    }

    @Test func sendsNamingTheDraftItEnds() async throws {
        let host = StubHost { _ in .json(#"{"account":"a1","messageId":"m@example.test","recipients":["bo@example.test"]}"#) }
        let sent = try await host.client(token: "t").sendMail(MailOutgoing(
            account: "a1", to: ["bo@example.test"], cc: [], bcc: [], subject: "Re: Lunch", text: "Friday?", html: "",
            inReplyTo: 11, from: "shop@family.example", draft: "d1"))
        #expect(sent.recipients == ["bo@example.test"])
        let request = try #require(host.requests.first)
        #expect(request.httpMethod == "POST" && request.url?.path == "/api/mail/send")
        // Longer than the session's minute: the host waits 10 minutes for the server, and the upload comes first.
        #expect(request.timeoutInterval == 20 * 60)
        let data = try #require(request.httpBody)
        let body = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        #expect(body["draft"] as? String == "d1")
        #expect(body["from"] as? String == "shop@family.example")
        #expect(body["inReplyTo"] as? Int == 11)
    }

    @Test func asksForPeopleByWhatsTyped() async throws {
        let host = StubHost { _ in .json(#"[{"name":"Bo Lindqvist","address":"bo@example.test"}]"#) }
        let people = try await host.client(token: "t").mailPeople(matching: "bo l")
        #expect(people.map(\.address) == ["bo@example.test"])
        #expect(host.requests.first?.url?.absoluteString == "\(host.address)/api/mail/people?q=bo%20l&limit=6")
    }

    @Test func refusesASendInTheHostsWords() async throws {
        let host = StubHost { _ in .json(#"{"title":"Bad Request","status":400,"detail":"“bo@” isn’t an address."}"#, status: 400) }
        await #expect(throws: UncloudError.self) {
            _ = try await host.client(token: "t").sendMail(MailOutgoing(account: "a1", to: ["bo@"], cc: [], bcc: [], subject: "",
                                                                       text: "", html: "", draft: "d1"))
        }
    }

    // MARK: Sending in the background

    private static let outgoing = MailOutgoing(account: "a1", to: ["bo@example.test"], cc: [], bcc: [], subject: "Lunch",
                                               text: "Friday?", html: "", draft: "d1")

    private static let keptDraft = #"""
    {"id":"d1","kind":"new","account":"a1","to":["bo@example.test"],"cc":[],"bcc":[],"subject":"Lunch","html":"",
     "text":"Friday?","inReplyTo":null,"forward":null,"answers":null,"attachments":[],"saved":"2026-12-05T10:00:00Z",
     "lost":false,"from":null,"passing":null}
    """#

    private static let refusing = StubHost.Reply.json(#"{"detail":"The server refused bo@example.test."}"#, status: 400)

    private static let gone = StubHost.Reply.json(#"{"detail":"That draft isn’t here any more."}"#, status: 404)

    /// The draft as the host gives it back, with more said of it: whether it's being sent, and why it couldn't go.
    private static func kept(_ more: String) -> StubHost.Reply {
        .json(keptDraft.replacingOccurrences(of: #""passing":null}"#, with: #""passing":null,"# + more + "}"))
    }

    /// A pretend host that answers a send with `send`, and each read of the draft with the next of `drafts`, the last
    /// again once they run out.
    private static func host(send: StubHost.Reply, drafts: [StubHost.Reply] = [.json(keptDraft)]) -> StubHost {
        let replies = Replies(drafts)
        return StubHost { request in request.url?.path == "/api/mail/send" ? send : replies.next() }
    }

    private static func host(send: StubHost.Reply, draft: StubHost.Reply) -> StubHost {
        host(send: send, drafts: [draft])
    }

    /// Sends through the pretend host as the app does, with something else being written or not, and no wait between
    /// reads of a draft the host is still sending.
    private static func send(through host: StubHost, writing: () -> Bool = { false }, pause: () -> Void = {}) async
        -> MailOutbox.Outcome {
        let client = host.client(token: "t")
        return await MailOutbox.send(outgoing, sending: { try await client.sendMail($0) },
                                     reading: { try await client.mailDraft($0) }, writing: writing, pause: pause)
    }

    @Test func keepsDraftsBeingSentOutOfDrafts() throws {
        let drafts = try JSONDecoder.uncloud().decode([MailDraftSummary].self, from: Data(#"""
            [{"id":"d1","kind":"new","account":"a1","to":[],"subject":"","snippet":"","attachments":0,"saved":"2026-12-05T10:00:00Z"},
             {"id":"d2","kind":"new","account":"a1","to":[],"subject":"","snippet":"","attachments":0,"saved":"2026-12-05T10:00:00Z"}]
            """#.utf8))
        var outbox = MailOutbox()
        #expect(!outbox.isSending && outbox.shown(drafts).map(\.id) == ["d1", "d2"])
        outbox.begin("d1")
        outbox.begin("d2")
        #expect(outbox.isSending && outbox.shown(drafts).isEmpty)
        outbox.end("d2")
        #expect(outbox.isSending && outbox.shown(drafts).map(\.id) == ["d2"])
        // Sent again once it came back, while the first send is still going: in Drafts again once both have answers.
        outbox.begin("d1")
        outbox.end("d1")
        #expect(outbox.shown(drafts).map(\.id) == ["d2"])
        outbox.end("d1")
        #expect(!outbox.isSending && outbox.shown(drafts).map(\.id) == ["d1", "d2"])
        // Being sent as the host says, for another device or this app before it was opened again: out of Drafts too.
        let listed = try JSONDecoder.uncloud().decode([MailDraftSummary].self, from: Data(#"""
            [{"id":"d1","kind":"new","account":"a1","to":[],"subject":"","snippet":"","attachments":0,"saved":"2026-12-05T10:00:00Z","sending":true},
             {"id":"d2","kind":"new","account":"a1","to":[],"subject":"","snippet":"","attachments":0,"saved":"2026-12-05T10:00:00Z"}]
            """#.utf8))
        #expect(listed.map(\.sending) == [true, false])
        #expect(outbox.shown(listed).map(\.id) == ["d2"])
    }

    @Test func saysWhoItWentTo() async {
        let one = Self.host(send: .json(#"{"account":"a1","messageId":"m@example.test","recipients":["bo@example.test"]}"#))
        #expect(await Self.send(through: one) == .sent("Sent to bo@example.test."))
        #expect(one.requests.map { $0.url?.path } == ["/api/mail/send"])
        let two = Self.host(send: .json(
            #"{"account":"a1","messageId":"m@example.test","recipients":["bo@example.test","cy@example.test"]}"#))
        #expect(await Self.send(through: two) == .sent("Sent to 2 people."))
    }

    @Test func opensADraftThatCouldntGoAgainSayingWhy() async {
        let host = Self.host(send: Self.refusing)
        let outcome = await Self.send(through: host)
        guard case .reopen(let draft, let failure) = outcome else {
            Issue.record("Not opened again: \(outcome)")
            return
        }
        #expect(draft.id == "d1" && draft.text == "Friday?")
        #expect(failure == "The server refused bo@example.test.")
        #expect(host.requests.map { $0.url?.path } == ["/api/mail/send", "/api/mail/drafts/d1"])
    }

    @Test func waitsInDraftsWhenSomethingElseIsBeingWritten() async {
        let waiting = MailOutbox.Outcome.notSent("Not sent: The server refused bo@example.test. It’s in Drafts.")
        let already = Self.host(send: Self.refusing)
        #expect(await Self.send(through: already) { true } == waiting)
        // Started while it was read back: asked once it's back, so that one stays open.
        let meanwhile = Self.host(send: Self.refusing)
        let client = meanwhile.client(token: "t")
        var started = false
        #expect(await MailOutbox.send(Self.outgoing, sending: { try await client.sendMail($0) },
                                      reading: { started = true; return try await client.mailDraft($0) },
                                      writing: { started }) == waiting)
        #expect(meanwhile.requests.map { $0.url?.path } == ["/api/mail/send", "/api/mail/drafts/d1"])
        // Not read back, so there's nothing to open: it waits all the same.
        let unread = Self.host(send: Self.refusing, draft: .json(#"{"detail":"Uncloud is busy."}"#, status: 503))
        #expect(await Self.send(through: unread) == waiting)
    }

    @Test func saysItWentWhenTheHostEndedTheDraftAfterThePhoneStoppedHearing() async {
        // No answer from the host, but it carried on: a draft ends only once its message has gone.
        let unanswered = Self.host(send: .json("", status: 504), draft: Self.gone)
        #expect(await Self.send(through: unanswered) == .sent("Sent."))
        // Said no, it didn't go: the draft was thrown away meanwhile, so it isn't in Drafts either.
        let refused = Self.host(send: Self.refusing, draft: Self.gone)
        #expect(await Self.send(through: refused) == .notSent("Not sent: The server refused bo@example.test."))
    }

    @Test func waitsWhileTheHostIsStillSendingIt() async {
        // The answer lost, to a phone put away or a connection dropped, while the host goes on: opened again now, it
        // would be sent twice.
        let going = Self.kept(#""sending":true"#)
        let host = Self.host(send: .json("", status: 504), drafts: [going, going, Self.gone])
        var pauses = 0
        #expect(await Self.send(through: host, pause: { pauses += 1 }) == .sent("Sent."))
        #expect(pauses == 2)
        #expect(host.requests.map { $0.url?.path } == ["/api/mail/send"] + Array(repeating: "/api/mail/drafts/d1", count: 3))
    }

    @Test func waitsForASendOfItFromElsewhere() async {
        // Refused, then seen going, sent from another tab meanwhile, before it's gone: that send took it.
        let after = Self.host(send: Self.refusing, drafts: [Self.kept(#""sending":true"#), Self.gone])
        #expect(await Self.send(through: after) == .sent("Sent."))
    }

    @Test func saysWhyTheHostCouldntSendItOnceItStopped() async {
        let refusal = "The server refused bo@example.test."
        let lost = Self.host(send: .json("", status: 504),
                             drafts: [Self.kept(#""sending":true"#), Self.kept(#""notSent":""# + refusal + "\"")])
        let outcome = await Self.send(through: lost)
        guard case .reopen(let draft, let failure) = outcome else {
            Issue.record("Not opened again: \(outcome)")
            return
        }
        #expect(draft.id == "d1" && !draft.sending && draft.notSent == refusal)
        #expect(failure == refusal)
        // Answered, it's this send's own reason that's said.
        let answered = Self.host(send: .json(#"{"detail":"Too big."}"#, status: 400), draft: Self.kept(#""notSent":"Earlier.""#))
        #expect(await Self.send(through: answered) { true } == .notSent("Not sent: Too big. It’s in Drafts."))
    }

    @Test func saysNothingMoreOnceSignedOut() async {
        let signedOut = StubHost.Reply.json(#"{"detail":"Sign in again."}"#, status: 401)
        let sending = Self.host(send: signedOut)
        #expect(await Self.send(through: sending) == .stopped)
        #expect(sending.requests.count == 1)
        let reading = Self.host(send: Self.refusing, draft: signedOut)
        #expect(await Self.send(through: reading) == .stopped)
    }
}

/// Replies given one after another, the last again once the others have been given.
private final class Replies: Sendable {
    private let left: Mutex<[StubHost.Reply]>

    init(_ replies: [StubHost.Reply]) {
        left = Mutex(replies)
    }

    func next() -> StubHost.Reply {
        left.withLock { $0.count > 1 ? $0.removeFirst() : $0[0] }
    }
}
