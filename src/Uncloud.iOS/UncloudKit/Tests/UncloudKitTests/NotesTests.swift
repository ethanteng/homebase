import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Notes and to-dos, asked of the host and changed there; their days in words; and what's typed, kept until it's saved.
struct NotesTests {
    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    private func query(_ request: URLRequest) -> [String: String] {
        let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    @Test func readsNotesAndNotebooks() async throws {
        let host = StubHost { request in
            request.url!.path.hasSuffix("notebooks")
                ? .json(#"{"notebooks":[{"path":"Notes/Travel","name":"Travel","from":"notes","notes":3},{"path":"Evernote/Garden","name":"Garden","from":"evernote","notes":9}],"notes":40,"reading":2}"#)
                : .json(#"{"notes":[{"path":"Notes/Travel/C++ & tea.html","title":"C++ & tea","words":"Bring both","notebook":"Notes/Travel","changed":"2026-12-16T09:12:00.1234567-08:00","kind":"uncloud","editable":true,"shared":true,"conflict":false}],"next":"a b","reading":0}"#)
        }
        let client = host.client(token: "t")
        let page = try await client.notes(NotesAsked(notebook: "Notes/Travel", saying: "tea + milk"), before: "x")
        #expect(page.next == "a b" && page.notes.count == 1)
        #expect(page.notes[0].notebook == "Notes/Travel" && page.notes[0].shared && page.notes[0].editable)
        // A plus sign in what's searched for is one, and not a space.
        #expect(host.requests[0].url!.query(percentEncoded: true) == "people=true&notebook=Notes/Travel&q=tea%20%2B%20milk&before=x")
        let books = try await client.notebooks()
        #expect(books.notebooks.map(\.from) == ["notes", "evernote"] && books.notes == 40)
        // What's kept of them on the phone reads back the same.
        #expect(try JSONDecoder().decode(NotesPage.self, from: JSONEncoder().encode(page)) == page)
    }

    @Test func refreshingAPagedListKeepsNotesTiedAtThePageBoundary() async throws {
        func note(_ number: Int) -> String {
            #"{"path":"Notes/\#(number).html","title":"Note","words":"","changed":"2026-12-16T18:00:00Z","kind":"uncloud","editable":true,"shared":false}"#
        }
        let first = (1...500).map(note).joined(separator: ",")
        let second = note(501)
        let host = StubHost { request in
            let cursor = request.url!.query?.contains("before=after-500") == true
            return cursor
                ? .json(#"{"notes":[\#(second)],"next":"after-501","reading":0}"#)
                : .json(#"{"notes":[\#(first)],"next":"after-500","reading":0}"#)
        }
        let page = try await host.client().notes(NotesAsked(notebook: "Notes/Trip", saying: "note"), keeping: 501)
        try #require(page.notes.count == 501)
        #expect(page.notes.suffix(2).map(\.path) == ["Notes/500.html", "Notes/501.html"])
        #expect(page.notes[499].changed == page.notes[500].changed)
        #expect(page.next == "after-501")
        #expect(host.requests.map(query) == [
            ["people": "true", "notebook": "Notes/Trip", "q": "note", "limit": "500"],
            ["people": "true", "notebook": "Notes/Trip", "q": "note", "before": "after-500", "limit": "1"],
        ])
    }

    @Test func movesAndDeletesANote() async throws {
        let host = StubHost { _ in .json(#"{"path":"Notes/Tea.html","etag":"\"1\"","deleted":true}"#) }
        let client = host.client(token: "t")
        #expect(try await client.moveNote("Notes/Travel/Tea.html", to: nil).path == "Notes/Tea.html")
        // To no notebook is said, not left out.
        #expect(try sent(host.requests[0])["notebook"] is NSNull)
        try await client.deleteNote("Notes/Tea.html")
        #expect(host.requests[1].httpMethod == "DELETE" && query(host.requests[1]) == ["path": "Notes/Tea.html"])
        let gone = StubHost { _ in .json(#"{"detail":"This note is no longer here."}"#, status: 404) }
        await #expect(throws: UncloudError.refused(status: 404, message: "This note is no longer here.")) {
            try await gone.client().deleteNote("Notes/Tea.html")
        }
    }

    @Test func renamesANotebook() async throws {
        let host = StubHost { _ in .json(#"{"path":"Notes/Trips","name":"Trips","from":"notes","notes":3,"shared":false,"withPeople":true}"#) }
        let now = try await host.client(token: "t").renameNotebook("Notes/Travel", to: "Trips")
        #expect(now == Notebook(path: "Notes/Trips", name: "Trips", from: "notes", notes: 3))
        #expect(host.requests[0].httpMethod == "PATCH" && host.requests[0].url?.path == "/api/notes/notebooks")
        #expect(query(host.requests[0]) == ["path": "Notes/Travel"])
        #expect(try sent(host.requests[0])["name"] as? String == "Trips")
    }

    @Test func getsNewIdsOfSurvivingDuplicatesAfterDeletingATodo() async throws {
        let updated = StubHost { _ in .json(#"{"deleted":true,"updatedIds":{"before":"after"}}"#) }
        #expect(try await updated.client().deleteTodo("a/1") == ["before": "after"])
        #expect(updated.requests[0].httpMethod == "DELETE")
        #expect(updated.requests[0].url!.absoluteString.hasSuffix("/api/notes/todos/a%2F1"))

        let older = StubHost { _ in .json(#"{"deleted":true}"#) }
        #expect(try await older.client().deleteTodo("a") == nil)
    }

    @Test func changesOnlyWhatIsSaidOfATodo() async throws {
        let host = StubHost { _ in
            .json(#"{"id":"b/2","text":"Book flights","done":true,"doneAt":"2026-12-16T17:42:05+00:00","day":"2026-12-18","path":"Notes/Trip.html","list":null,"note":"Trip"}"#)
        }
        let client = host.client(token: "t")
        let now = try await client.changeTodo("a/1", TodoChange(done: true))
        #expect(now.id == "b/2" && now.done && now.day == CalendarDay("2026-12-18") && now.note == "Trip" && now.list == nil)
        // An id is one part of the address, whatever is in it.
        #expect(host.requests[0].url!.absoluteString.hasSuffix("/api/notes/todos/a%2F1"))
        #expect(host.requests[0].httpMethod == "PATCH")
        #expect(try Set(sent(host.requests[0]).keys) == ["done"])
        // No day is said; one that stays isn't.
        _ = try await client.changeTodo("a", TodoChange(day: .some(nil)))
        #expect(try sent(host.requests[1])["day"] is NSNull)
        _ = try await client.changeTodo("a", TodoChange(day: CalendarDay("2026-12-20"), text: "Fly", list: "To-dos/House.html"))
        let body = try sent(host.requests[2])
        #expect(body["day"] as? String == "2026-12-20" && body["text"] as? String == "Fly" && body["list"] as? String == "To-dos/House.html")
    }

    @Test func addsATodoAsWhichOneItIs() async throws {
        let host = StubHost { _ in .json(#"{"id":"1","text":"Rice","done":false,"doneAt":null,"day":null,"path":"To-dos/To-dos.html","list":"To-dos","note":null}"#) }
        _ = try await host.client().addTodo("Rice", when: TodoWhen(), list: nil, id: "one")
        #expect(try sent(host.requests[0])["adding"] as? String == "one")
        let page = StubHost { _ in .json(#"{"todos":[],"lists":[{"path":"To-dos/House.html","name":"House","shared":true,"open":3}],"reading":0}"#) }
        let read = try await page.client().todos(doneSince: Date(timeIntervalSince1970: 1_797_408_000), today: CalendarDay("2026-12-16")!)
        #expect(read.lists[0].open == 3 && read.lists[0].shared)
        #expect(query(page.requests[0]) == ["since": "2026-12-16T08:00:00Z", "today": "2026-12-16", "people": "true"])
        // From a host that doesn't know of any of that.
        #expect(read.archived == nil && read.lists[0].noList == nil)
    }

    @Test func sharesANoteAndFindsItsLink() async throws {
        let link = #"{"id":"1","url":"https://u.test/s/abc","access":"comment","createdAt":"2026-12-16T00:00:00Z","items":[{"path":"Notes/Tea.html","name":"Tea.html","isDirectory":false,"here":true}]}"#
        let host = StubHost { $0.httpMethod == "POST" ? .json(link) : .json(#"{"reachable":false,"links":[\#(link)]}"#) }
        let made = try await host.client().share("Notes/Tea.html", access: .comment)
        #expect(made.url == "https://u.test/s/abc" && made.shares(only: "Notes/Tea.html") && !made.shares(only: "Notes"))
        #expect(try sent(host.requests[0])["access"] as? String == "comment")
        #expect(try await host.client().sharedLinks().links == [made])
    }

    @Test func linkedListingReportsPartialResultsAndCompanions() async throws {
        let host = StubHost { _ in .json(#"{"linked":[{"path":"Notes/Tea/quote.pdf","name":"quote.pdf","isDirectory":false,"people":[],"withLink":true}],"truncated":true}"#) }
        let listing = try await host.client().linkedListing(from: "Notes/Tea.html")
        #expect(listing.truncated == true && listing.linked.first?.withLink == true)
    }

    @Test func saysWhatANoteLinksToAndSharesThatToo() async throws {
        let link = #"{"id":"1","url":"https://u.test/s/abc","access":"view","createdAt":"2026-12-19T00:00:00Z","items":[{"path":"Notes/Plan.html","name":"Plan.html","isDirectory":false,"here":true}],"linked":[{"path":"House","name":"House","isDirectory":true,"here":true}]}"#
        let host = StubHost { request in
            switch request.url!.path {
            case "/api/files/linked": .json(#"{"linked":[{"path":"Notion/Uncloud/Tracker.html","name":"Tracker","isDirectory":false,"people":["u2"]}]}"#)
            case "/api/shares": .json(#"{"reachable":true,"links":[\#(link)]}"#)
            case "/api/files/people": .json(#"{"people":[]}"#)
            default: .json(link)
            }
        }
        let client = host.client()
        let linked = try await client.linked(from: "Notes/Plan.html")
        #expect(linked.map(\.name) == ["Tracker"] && linked[0].people == ["u2"])
        #expect(query(host.requests[0]) == ["path": "Notes/Plan.html"])
        // From Notes, so that it's only in Notes for them.
        try await client.share(files: linked.map(\.path), with: "u3", access: .comment, fromNotes: true)
        #expect(try sent(host.requests[1]) as NSDictionary
            == ["paths": ["Notion/Uncloud/Tracker.html"], "person": "u3", "access": "comment", "fromNotes": true] as NSDictionary)

        let shared = try #require(try await client.sharedLinks().links.first)
        #expect(shared.shares(only: "Notes/Plan.html") && shared.linked?.map(\.name) == ["House"])
        #expect(shared.reaches("House/Quote.pdf") && shared.reaches("Notes/Plan.html") && !shared.reaches("Household.pdf"))
        try await client.changeLink("1", linked: ["House", "Notion/Uncloud/Tracker.html"])
        #expect(host.requests.last?.httpMethod == "PATCH" && host.requests.last?.url?.path == "/api/shares/1")
        #expect(try sent(#require(host.requests.last)) as NSDictionary == ["linked": ["House", "Notion/Uncloud/Tracker.html"]] as NSDictionary)
    }

    @Test func readsWhatOthersShareAndSharesWithThem() async throws {
        let priya = #"{"id":"u2","name":"Priya"}"#
        let host = StubHost { request in
            switch (request.httpMethod!, request.url!.path) {
            case (_, "/api/notes"):
                .json(#"{"notes":[{"path":".shared/a.html","title":"Maine","words":"","notebook":null,"changed":"2026-12-16T18:00:00Z","kind":"uncloud","editable":false,"shared":false,"withPeople":false,"favorite":true,"owner":\#(priya),"access":"view","isNew":true,"leaves":true}],"next":null,"reading":0}"#)
            case (_, "/api/notes/notebooks"):
                .json(#"{"notebooks":[],"notes":0,"reading":0,"sharedNotebooks":[{"path":".shared/b","name":"Home","owner":\#(priya),"access":"edit","isNew":false}],"anyShared":true,"others":true}"#)
            case (_, "/api/notes/todos"):
                .json(#"{"todos":[],"lists":[{"path":".shared/c.html","name":"Food","shared":false,"withPeople":false,"open":2,"noList":false,"owner":\#(priya),"access":"view","isNew":true},{"path":"To-dos/House.html","name":"House","shared":false,"withPeople":true,"open":0,"noList":false,"owner":null,"access":null,"isNew":false}],"archived":[],"reading":0}"#)
            case (_, "/api/notes/shared/new"): .json(#"{"notes":1,"lists":2}"#)
            default: .json(#"{"people":[{"id":"u2","name":"Priya","access":"edit","notebook":null},{"id":"u3","name":"Theo","access":null,"notebook":"view"}]}"#)
            }
        }
        let client = host.client(token: "t")
        let page = try await client.notes(NotesAsked(shared: true))
        #expect(query(host.requests[0]) == ["people": "true", "shared": "true"])
        let note = page.notes[0]
        #expect(note.owner == NoteOwner(id: "u2", name: "Priya") && note.access == "view" && note.isNew == true && note.leaves == true && !note.isShared)
        #expect(try JSONDecoder().decode(NotesPage.self, from: JSONEncoder().encode(page)) == page)
        let books = try await client.notebooks()
        #expect(books.sharedNotebooks?.map(\.name) == ["Home"] && books.others == true)
        let lists = try await client.todos(doneSince: .now).lists
        #expect(lists.map(\.canChange) == [false, true] && lists[1].withPeople == true)
        #expect(lists[0].renamed("Meals", at: "x").owner?.name == "Priya")
        #expect(try await client.newlyShared() == NewlyShared(notes: 1, lists: 2))

        let people = try await client.share("Notes/Tea.html", with: "u2", access: .edit)
        #expect(people.map(\.access) == ["edit", nil] && people[1].notebook == "view")
        let shared = try #require(host.requests.last)
        #expect(shared.httpMethod == "PUT" && query(shared) == ["path": "Notes/Tea.html"])
        #expect(try sent(shared) as? [String: String] == ["person": "u2", "access": "edit"])
        // To stop is to give nothing.
        _ = try await client.share("Notes/Tea.html", with: "u2", access: nil)
        #expect(try sent(#require(host.requests.last))["access"] == nil)
        #expect(UncloudClient.notePage(".shared/a.html") == "/api/notes/shared/page" && UncloudClient.notePage("Notes/a.html") == "/api/files/page")
    }

    // MARK: The editor's requests

    @Test(arguments: [
        ("GET", "/api/files/page", true), ("PUT", "/api/files/page", true), ("DELETE", "/api/files/page", false),
        ("GET", "/api/notes/shared/page", true), ("PUT", "/api/notes/shared/page", true), ("DELETE", "/api/notes/shared/page", false),
        ("POST", "/api/notes/shared/page/copy", true), ("GET", "/api/notes/shared/page-file", true), ("GET", "/api/notes/shared/download", false),
        ("PUT", "/api/notes/people", false), ("DELETE", "/api/notes/shared", false),
        ("POST", "/api/files/page/copy", true), ("GET", "/api/files/file", true), ("GET", "/api/files/link", true), ("GET", "/api/files/linked", false), ("GET", "/api/files/page-file", true), ("PUT", "/api/files/page-file", false), ("POST", "/api/notes", true),
        ("DELETE", "/api/notes", false), ("GET", "/api/session", false), ("DELETE", "/api/session", false),
        ("POST", "/api/account/password", false), ("GET", "/api/files/page/../../session", false), ("GET", "/api/files/page/", false),
        ("GET", "/api/files/download", false), ("GET", "/api/mail/accounts", false), ("GET", "", false),
    ])
    func theEditorReachesOnlyPagesAndNotes(method: String, path: String, allowed: Bool) async {
        #expect(UncloudClient.noteMayAsk(method, path) == allowed)
        let host = StubHost { _ in .json("{}") }
        _ = try? await host.client(token: "t").notePart(method, path, query: nil, headers: [:], body: nil)
        #expect(host.requests.count == (allowed ? 1 : 0))
    }

    @Test func theEditorsRequestGoesAsItWasMadeAndAsThisSession() async throws {
        let host = StubHost { _ in .json(#"{"detail":"It changed."}"#, status: 412, headers: ["ETag": #""2""#]) }
        let (body, response) = try await host.client(token: "t").notePart(
            "PUT", "/api/files/page", query: "path=Notes%2FC%2B%2B.html",
            headers: ["if-match": #""1""#, "X-Homebase-User": "ada", "Cookie": "uncloud_session=other", "Origin": "uncloud-note://app"],
            body: Data("{}".utf8))
        // A refusal is the editor's to make sense of.
        #expect(response.statusCode == 412 && String(decoding: body, as: UTF8.self).contains("It changed."))
        let request = host.requests[0]
        #expect(request.url!.query(percentEncoded: true) == "path=Notes%2FC%2B%2B.html")
        #expect(request.value(forHTTPHeaderField: "If-Match") == #""1""# && request.value(forHTTPHeaderField: "X-Homebase-User") == "ada")
        #expect(request.value(forHTTPHeaderField: "Cookie") == "uncloud_session=t")
        #expect(request.value(forHTTPHeaderField: "X-Homebase-Request") == "1" && request.value(forHTTPHeaderField: "Origin") == nil)
    }

    @Test func attachesAFileAndSaysWhenTheHostIsTooOldTo() async throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try Data("%PDF".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let host = StubHost { _ in .json(#"{"src":"C%2B%2B%20files/a%20b.pdf","size":4}"#) }
        let (body, response) = try await host.client(token: "t").addNoteFile(file, named: "a b.pdf", to: "Notes/C++.html", id: "1")
        #expect(response.statusCode == 200 && String(decoding: body, as: UTF8.self).contains("size"))
        #expect(host.requests[0].url!.path == "/api/notes/files" && query(host.requests[0]) == ["path": "Notes/C++.html", "name": "a b.pdf", "uploadId": "1"])

        // One that has them says what's wrong itself; one that doesn't answers with nothing to show.
        let gone = StubHost { _ in .json(#"{"detail":"This note is no longer here."}"#, status: 404) }
        #expect(try await gone.client().addNoteFile(file, named: "a", to: "Notes/a.html", id: "1").1.statusCode == 404)
        let old = StubHost { _ in .json("", status: 405) }
        let (said, refused) = try await old.client().addNoteFile(file, named: "a", to: "Notes/a.html", id: "1")
        #expect(refused.statusCode == 409 && String(decoding: said, as: UTF8.self).contains("Update Uncloud"))
    }

    @Test func asksForSomebodyElsesFileOnlyWhereTheirNotesSayItIs() throws {
        let client = StubHost { _ in .json("{}") }.client(token: "t")
        let request = try #require(client.sharedNoteFileRequest("/api/notes/shared/page-file?page=.shared%2Fa%2FTrip.html&src=Trip%2520files%2Fa.pdf&download=true"))
        #expect(query(request) == ["page": ".shared/a/Trip.html", "src": "Trip%20files/a.pdf", "download": "true"])
        #expect(request.value(forHTTPHeaderField: "Cookie") == "uncloud_session=t" && request.httpMethod == "GET")
        // Or of a page they share among files.
        #expect(client.sharedNoteFileRequest("/api/files/page-file?page=.shared%2Fa%2FHouse%2FTrip.html&src=a.pdf")?.url?.path == "/api/files/page-file")
        for other in ["/api/files/download?path=a", "/api/files/page-files?path=a", "https://example.com/api/notes/shared/page-file?x", "/api/notes/shared/page-file?a#b", ""] {
            #expect(client.sharedNoteFileRequest(other) == nil)
        }
    }

    @Test func tellsWhichToDoIsWhichOnceTheirListIsRenamed() {
        func todo(_ id: String, _ text: String, _ path: String = "To-dos/House.html", day: String? = nil, done: Bool = false) -> Todo {
            Todo(id: id, text: text, done: done, day: day.flatMap { CalendarDay($0) }, path: path, list: "House")
        }
        func page(_ todos: [Todo]) -> TodosPage { TodosPage(todos: todos, lists: [], reading: 0) }
        let home = "To-dos/Home.html"
        let before = page([todo("1", "Milk", day: "2026-12-18"), todo("x", "Milk", "To-dos/Shop.html"), todo("2", "Milk"), todo("3", "Eggs", done: true)])
        // Two that say the same are told apart by their order, and another list's are no part of it.
        let after = page([todo("a", "Milk", home, day: "2026-12-18"), todo("x", "Milk", "To-dos/Shop.html"), todo("b", "Milk", home), todo("c", "Eggs", home, done: true)])
        #expect(before.ids(in: "To-dos/House.html", after: after, to: home) == ["1": "a", "2": "b", "3": "c"])
        // Somebody took one of the two out meanwhile. Which it was can't be told, so neither is taken for the other.
        let changed = page([todo("b", "Milk", home), todo("c", "Eggs", home), todo("d", "Bread", home)])
        #expect(before.ids(in: "To-dos/House.html", after: changed, to: home) == ["3": "c"])
        #expect(before.ids(in: "To-dos/House.html", after: page([]), to: home).isEmpty)
    }

    @Test func readsAnAddressAsAWebPageWritesIt() {
        let query = "path=Notes%2FC%2B%2B+%26+tea.html&name=a%3Db&empty=&uploadId=1"
        #expect(UncloudClient.given("path", in: query) == "Notes/C++ & tea.html")
        #expect(UncloudClient.given("name", in: query) == "a=b" && UncloudClient.given("empty", in: query) == "")
        #expect(UncloudClient.given("other", in: query) == nil && UncloudClient.given("path", in: nil) == nil)
    }

    // MARK: Days

    private func days(_ today: String, first: Int = 0) -> NoteDays {
        NoteDays(today: CalendarDay(today)!, first: first, locale: Locale(identifier: "en_US"))
    }

    /// Wednesday, 16 December 2026, where weeks start on Sunday: as days.ts on the web has them.
    @Test(arguments: [
        ("2026-12-16", "Today", "Today"), ("2026-12-17", "Tomorrow", "Tomorrow"), ("2026-12-15", "Yesterday", "Tuesday, December 15"),
        ("2026-12-14", "Monday", "Monday, December 14"), ("2026-12-10", "Thursday", "Thursday, December 10"), ("2026-12-09", "Dec 9", "Wednesday, December 9"),
        ("2026-12-18", "Friday", "Friday"), ("2026-12-19", "Saturday", "Saturday"), ("2026-12-20", "Dec 20", "Sunday, December 20"),
        ("2027-01-02", "Jan 2, 2027", "Saturday, January 2, 2027"),
    ])
    func saysADayAsShortAsItCanBe(day: String, name: String, heading: String) {
        let days = days("2026-12-16")
        #expect(days.name(CalendarDay(day)!) == name)
        #expect(days.heading(CalendarDay(day)!) == heading)
        #expect(days.isOverdue(CalendarDay(day)!) == (day < "2026-12-16"))
    }

    @Test func offersTheEndOfTheWeekUntilItsHere() {
        #expect(days("2026-12-16").quick.map(\.name) == ["Today", "Tomorrow", "Friday"])
        #expect(days("2026-12-16").quick.last!.day == CalendarDay("2026-12-18")!)
        // From Thursday, Friday is tomorrow: Monday.
        for today in ["2026-12-17", "2026-12-18", "2026-12-19"] { #expect(days(today).quick.last!.day == CalendarDay("2026-12-21")!) }
        #expect(days("2026-12-20").quick.last!.day == CalendarDay("2026-12-25")!)
    }

    // MARK: What's typed and not saved

    @Test func keepsWhatsTypedUntilItsSaved() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let drafts = NoteDrafts(root: root)
        #expect(drafts.isEmpty && drafts.all.isEmpty)
        #expect(drafts.keep(#"{"content":"<p>One</p>"}"#, as: "a1"))
        #expect(drafts.keep(#"{"content":"<p>“Two” — ✓</p>"}"#, as: "a1"))
        #expect(drafts.keep("{}", as: "b2"))
        // Another time the app is open.
        #expect(NoteDrafts(root: root).all == [.init(key: "a1", draft: #"{"content":"<p>“Two” — ✓</p>"}"#), .init(key: "b2", draft: "{}")])
        drafts.forget("a1")
        #expect(drafts.all.map(\.key) == ["b2"] && !drafts.isEmpty)
        // Only ever files of its own.
        for key in ["", "../b2", "a/b", "é", String(repeating: "a", count: 65)] { #expect(!drafts.keep("x", as: key)) }
        drafts.removeAll()
        #expect(drafts.isEmpty)
    }
}
