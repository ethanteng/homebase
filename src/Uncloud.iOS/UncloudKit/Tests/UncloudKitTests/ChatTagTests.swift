import Foundation
import Testing
@testable import UncloudKit

@Suite("Chat tags")
struct ChatTagTests {
    private static let plans = ChatConversation(id: "1", name: "lake-plans", isPrivate: true, tags: ["Lake house"])
    private static let meals = ChatConversation(id: "2", name: "meals", joined: false, tags: ["Lake house"])
    private static let trails = ChatConversation(id: "3", name: "trails", joined: false, tags: ["Camping"])
    private static let old = ChatConversation(id: "4", name: "old", archived: true, tags: ["Camping"])
    private static let all = [plans, meals, trails, old]

    @Test("says whose guests a new tag lets in, and what this channel's guests would see")
    func notes() {
        let packing = ChatConversation(id: "5", name: "packing", tags: [])
        var choice = ChatTagChoice([])
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: true).isEmpty)
        choice.add(" lake house ")
        #expect(choice.changed && choice.tags == ["lake house"])
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: false)
            == ["Guests in #lake-plans and #meals will be able to read and join #packing."])
        choice.add("Camping")
        // A private channel is opened to nobody, and an archived one to nobody new.
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: true) == [
            "Guests in #lake-plans, #meals, #old and #trails will be able to read and join #packing.",
            "Guests in #packing will be able to read and join #meals and #trails."
        ])
        let secret = ChatConversation(id: "5", name: "secret", isPrivate: true, tags: [])
        #expect(choice.notes(for: secret, among: Self.all, hasGuests: false).isEmpty)
    }

    @Test("reads a tag being typed as the host will keep it, so whose guests it lets in is said")
    func typing() {
        let packing = ChatConversation(id: "5", name: "packing", tags: [])
        // The same list as the host's tests and the web's.
        for typed in ["#Lake house", "## Lake house", "Lake  house", "Lake\u{A0}house", " \u{3000}Lake \u{A0} house ",
                      "\u{200E}Lake\u{202E} house", "La\tke house"] {
            let choice = ChatTagChoice([]).adding(typed)
            #expect(choice.tags == ["Lake house"])
            #expect(choice.notes(for: packing, among: Self.all, hasGuests: false)
                == ["Guests in #lake-plans and #meals will be able to read and join #packing."])
        }
        #expect(ChatTagChoice([]).adding(" # ").tags.isEmpty)
    }

    @Test("says there are channels it can't name only when there are, and only for a tag being added")
    func unseen() {
        let packing = ChatConversation(id: "5", name: "packing", tags: ["Boats"])
        let more = "Guests in archived or private channels you aren’t in may be able to read and join #packing."
        var choice = ChatTagChoice(["Boats"]).adding("Party")
        #expect(choice.added == ["Party"])
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: false).isEmpty)
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: false, unseen: true) == [more])
        choice.add("Lake house")
        #expect(choice.notes(for: packing, among: Self.all, hasGuests: false, unseen: true)
            == ["Guests in #lake-plans and #meals will be able to read and join #packing.", more])
        choice = ChatTagChoice(["Boats"])
        choice.remove("Boats")
        #expect(choice.added.isEmpty && choice.notes(for: packing, among: Self.all, hasGuests: false, unseen: true).isEmpty)
    }

    @Test("counts as changed only when the tags are, whatever their case, and offers the ones in use")
    func choosing() {
        var choice = ChatTagChoice(["Lake house"])
        choice.add("LAKE HOUSE")
        choice.add("  ")
        #expect(!choice.changed && choice.tags == ["Lake house"])
        #expect(choice.known(in: Self.all) == ["Camping"])
        #expect(choice.adding("Boats").tags == ["Lake house", "Boats"] && !choice.changed)
        choice.remove("Lake house")
        #expect(choice.changed && choice.notes(for: Self.trails, among: Self.all, hasGuests: true).isEmpty)
    }

    @Test("reads a channel's tags, and does without from a host from before them")
    func reading() throws {
        let channel = """
        {"id":"1","kind":"channel","name":"meals","private":false,"everyone":false,"archived":false,"joined":true,"people":[],
         "readTo":0,"unread":0,"mentions":0,"lastMessage":0,"closed":false,"canArchive":true}
        """
        let tagged = channel.replacingOccurrences(of: "\"canArchive\":true", with: "\"canArchive\":true,\"tags\":[\"Lake house\"]")
        #expect(try JSONDecoder().decode(ChatConversation.self, from: Data(channel.utf8)).tags == nil)
        #expect(try JSONDecoder().decode(ChatConversation.self, from: Data(tagged.utf8)).tags == ["Lake house"])
    }
}
