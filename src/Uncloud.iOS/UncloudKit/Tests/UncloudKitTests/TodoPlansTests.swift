import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Favorites, and to-dos with a time, a repeat and an order, in lists that can be put away (docs/notes.md), as the iPhone
/// app says them and asks for them.
struct TodoPlansTests {
    private let english = Locale(identifier: "en_US")
    private let wednesday = CalendarDay("2026-12-16")!
    private let friday = CalendarDay("2026-12-18")!

    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    private func query(_ request: URLRequest) -> [String: String] {
        let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    // MARK: Repeats, the same as repeats.test.ts

    @Test func saysARepeatInWords() {
        let said = [
            "FREQ=DAILY": "Every day",
            "FREQ=DAILY;INTERVAL=3": "Every 3 days",
            "FREQ=WEEKLY;BYDAY=WE": "Every Wednesday",
            "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR": "Every weekday",
            "FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR": "Every 2 weeks on Wed, Fri",
            "FREQ=WEEKLY;INTERVAL=2;BYDAY=WE": "Every 2 weeks on Wednesday",
            "FREQ=WEEKLY;BYDAY=SA,SU": "Every Sat, Sun",
            "FREQ=MONTHLY;BYMONTHDAY=18": "Every month on the 18th",
            "FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=1": "Every 3 months on the 1st",
            "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29": "Every February 29",
            "FREQ=DAILY;UNTIL=20270316": "Every day until Mar 16, 2027",
        ]
        for (text, words) in said { #expect(Repeat(text)?.words(english) == words) }
        let dates = [1, 2, 3, 11, 12, 13, 21, 22, 23, 31].compactMap { Repeat("FREQ=MONTHLY;BYMONTHDAY=\($0)")?.words(english).dropFirst(19) }
        #expect(dates == ["1st", "2nd", "3rd", "11th", "12th", "13th", "21st", "22nd", "23rd", "31st"])
    }

    @Test func namesARepeatForTheDayItIsOn() {
        for kind in Repeat.Kind.allCases { #expect(Repeat(kind, from: wednesday).kind(on: wednesday) == kind) }
        #expect(Repeat(.week, from: wednesday).text == "FREQ=WEEKLY;BYDAY=WE")
        #expect(Repeat(.year, from: wednesday).text == "FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=16")
        #expect(Repeat("FREQ=WEEKLY;BYDAY=TH")!.kind(on: wednesday) == nil)
        #expect(Repeat("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE")!.kind(on: wednesday) == nil)
    }

    @Test func writesARepeatOneWay() throws {
        var week = try #require(Repeat("FREQ=WEEKLY;BYDAY=WE"))
        week.weekdays = [0, 5, 1]
        #expect(week.text == "FREQ=WEEKLY;BYDAY=MO,FR,SU")
        for text in ["FREQ=DAILY;INTERVAL=3;UNTIL=20270316", "FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=31", "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29"] {
            #expect(Repeat(text)?.text == text)
        }
        for wrong in ["", "FREQ=HOURLY", "FREQ=WEEKLY", "FREQ=WEEKLY;BYDAY=XX", "FREQ=DAILY;BYDAY=MO", "FREQ=MONTHLY", "FREQ=DAILY;UNTIL=20270231"] {
            #expect(Repeat(wrong) == nil, "\(wrong)")
        }
    }

    @Test func goesByTheNewDayWhereItWentByTheOldOne() {
        func moved(_ text: String, to day: CalendarDay) -> String? { TodoWhen(day: wednesday, time: "19:00", repeats: text).on(day).repeats }
        #expect(moved("FREQ=WEEKLY;BYDAY=WE", to: friday) == "FREQ=WEEKLY;BYDAY=FR")
        #expect(moved("FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=16;UNTIL=20271231", to: friday) == "FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=18;UNTIL=20271231")
        #expect(moved("FREQ=WEEKLY;BYDAY=WE,FR", to: friday) == "FREQ=WEEKLY;BYDAY=WE,FR")
        #expect(moved("FREQ=DAILY", to: friday) == "FREQ=DAILY")
        #expect(TodoWhen(day: wednesday, time: "19:00").on(friday) == TodoWhen(day: friday, time: "19:00"))
        // With no day there's nothing for a time to be on.
        #expect(TodoWhen(day: wednesday, time: "19:00", repeats: "FREQ=DAILY").on(nil) == TodoWhen())
    }

    @Test func leavesWhatWasChangedElsewhereWhileChoosing() {
        let shown = TodoWhen(day: wednesday, time: "09:00"), now = TodoWhen(day: wednesday, time: "10:00", repeats: "FREQ=DAILY")
        #expect(now.choosing(shown, shown: shown) == now)
        #expect(now.choosing(TodoWhen(day: friday, time: "09:00"), shown: shown) == TodoWhen(day: friday, time: "10:00", repeats: "FREQ=DAILY"))
        #expect(now.choosing(TodoWhen(day: wednesday, time: "11:00"), shown: shown).time == "11:00")
        #expect(now.choosing(TodoWhen(), shown: shown) == TodoWhen())
        // Its day was taken away meanwhile, and nobody has chosen another.
        #expect(TodoWhen().choosing(shown, shown: shown) == TodoWhen())
    }

    @Test func movesOneByItselfOrAllOfThem() {
        let home = CalendarDay("2026-12-23")!, monday = CalendarDay("2026-12-21")!, tuesday = CalendarDay("2026-12-22")!
        let rent = TodoWhen(day: home, repeats: "FREQ=MONTHLY;BYMONTHDAY=23")
        #expect(!rent.asks(from: home) && rent.home == home && TodoWhen(day: home).home == nil)
        let moved = rent.picking(monday, from: home)
        #expect(moved == TodoWhen(day: monday, repeats: "FREQ=MONTHLY;BYMONTHDAY=23", turn: home) && moved.asks(from: home) && moved.home == home)
        // All of them, then another day for all of them, then only this one after all.
        let all = moved.on(monday)
        #expect(all == TodoWhen(day: monday, repeats: "FREQ=MONTHLY;BYMONTHDAY=21") && all.asks(from: home))
        #expect(all.picking(tuesday, from: home) == TodoWhen(day: tuesday, repeats: "FREQ=MONTHLY;BYMONTHDAY=22"))
        #expect(all.alone(on: monday, from: home) == moved)
        // Back where it was, it's as it was.
        #expect(moved.picking(home, from: home) == rent && all.picking(home, from: home) == rent)
        #expect(moved.picking(nil, from: home) == TodoWhen())
        // One on several days can only be moved by itself, and a new one has no others to leave.
        let post = TodoWhen(day: home, repeats: "FREQ=WEEKLY;BYDAY=MO,WE").picking(tuesday, from: home)
        #expect(post.turn == home && !post.asks(from: home))
        #expect(rent.picking(monday, from: nil) == all)
    }

    @Test func saysWhoseTurnItIs() async throws {
        let moved = Self.bins.replacingOccurrences(of: #""line":2"#, with: #""turn":"2026-12-23","line":2"#)
        let host = StubHost { request in
            request.httpMethod == "GET" ? .json(#"{"todos":[\#(moved)],"lists":[],"archived":[],"turns":true,"reading":0}"#) : .json(moved)
        }
        let client = host.client(), home = CalendarDay("2026-12-23")!, daily = "FREQ=DAILY;INTERVAL=3"
        let page = try await client.todos(doneSince: .now)
        #expect(page.turns == true && page.todos[0].when.turn == home)
        let was = TodoWhen(day: home, repeats: daily)
        _ = try await client.changeTodo("1", TodoChange(from: was, to: TodoWhen(day: wednesday, repeats: daily, turn: home)))
        #expect(try sent(host.requests[1]) as? [String: String] == ["day": "2026-12-16", "turn": "2026-12-23"])
        _ = try await client.changeTodo("1", TodoChange(from: was, to: TodoWhen(day: wednesday, repeats: daily)))
        #expect(try sent(host.requests[2])["turn"] is NSNull)

        // Moved somewhere else while only its time was being chosen, it's where it was moved to.
        let now = TodoWhen(day: wednesday, repeats: daily, turn: home)
        #expect(now.choosing(TodoWhen(day: home, time: "09:00", repeats: daily), shown: was) == TodoWhen(day: wednesday, time: "09:00", repeats: daily, turn: home))
        #expect(TodoWhen(day: home).choosing(now, shown: was) == TodoWhen(day: wednesday))
    }

    // MARK: Times

    @Test func saysATimeAsShortAsItCan() {
        let days = NoteDays(today: wednesday, first: 0, locale: english)
        let said = ["00:00", "09:00", "09:30", "12:00", "19:05"].map { days.time($0).replacingOccurrences(of: "\u{202F}", with: " ") }
        #expect(said == ["12 AM", "9 AM", "9:30 AM", "12 PM", "7:05 PM"])
        #expect(days.name(friday, at: "15:00").replacingOccurrences(of: "\u{202F}", with: " ") == "Friday, 3 PM")
        #expect(days.name(friday, at: nil) == "Friday")
        #expect(NoteDays(today: wednesday, first: 1, locale: Locale(identifier: "de_DE")).time("15:00") == "15:00")
    }

    @Test func knowsWhenATimeHasGoneBy() {
        let zone = TimeZone(identifier: "America/Los_Angeles")!
        let noon = wednesday.start(in: zone).addingTimeInterval(12 * 3600)
        let days = NoteDays(today: wednesday, locale: english)
        func past(_ day: CalendarDay?, _ time: String?) -> Bool { days.isPast(TodoWhen(day: day, time: time), at: noon, in: zone) }
        #expect(past(wednesday - 1, "23:00") && past(wednesday, "11:30"))
        #expect(!past(wednesday, "12:00") && !past(wednesday, "12:30") && !past(wednesday, nil) && !past(friday, "08:00") && !past(nil, nil))
    }

    // MARK: Asking for them

    private static let bins = #"{"id":"1","text":"Bins","done":false,"doneAt":null,"day":"2026-12-16","path":"To-dos/House.html","list":"House","note":null,"time":"19:00","repeat":"FREQ=WEEKLY;BYDAY=WE","next":"2026-12-23","line":2}"#

    @Test func readsWhenAToDoIsForAndWhatsBeenPutAway() async throws {
        let host = StubHost { _ in
            .json(#"{"todos":[\#(Self.bins)],"lists":[{"path":"To-dos/To-dos.html","name":"To-dos","shared":false,"open":1,"noList":true}],"archived":[{"path":"To-dos/Trip.html","name":"Trip","shared":false,"open":4,"noList":false}],"reading":0}"#)
        }
        let page = try await host.client().todos(doneSince: .now)
        #expect(page.todos[0].when == TodoWhen(day: wednesday, time: "19:00", repeats: "FREQ=WEEKLY;BYDAY=WE") && page.todos[0].line == 2)
        #expect(page.lists[0].noList == true && page.archived?.map(\.name) == ["Trip"])
        // What's kept of it on the phone reads back the same.
        #expect(try JSONDecoder().decode(TodosPage.self, from: JSONEncoder().encode(page)) == page)
    }

    @Test func saysOnlyWhatIsDifferentAboutWhen() async throws {
        let host = StubHost { _ in .json(Self.bins) }
        let client = host.client()
        let was = TodoWhen(day: wednesday, time: "19:00", repeats: "FREQ=DAILY")
        _ = try await client.changeTodo("1", TodoChange(from: was, to: TodoWhen(day: wednesday, time: "20:00", repeats: "FREQ=DAILY")))
        #expect(try sent(host.requests[0]) as? [String: String] == ["time": "20:00"])
        _ = try await client.changeTodo("1", TodoChange(from: was, to: TodoWhen()))
        let none = try sent(host.requests[1])
        #expect(Set(none.keys) == ["day", "time", "repeat"] && none.values.allSatisfy { $0 is NSNull })
        _ = try await client.changeTodo("1", TodoChange(done: true, today: wednesday))
        #expect(try sent(host.requests[2])["today"] as? String == "2026-12-16")
        _ = try await client.addTodo("Bins", when: was, list: nil, id: "one")
        #expect(try sent(host.requests[3]) as? [String: String] == ["text": "Bins", "day": "2026-12-16", "time": "19:00", "repeat": "FREQ=DAILY", "adding": "one"])
    }

    @Test func putsToDosAndListsSomewhere() async throws {
        let host = StubHost { $0.url!.path.hasSuffix("/place") && $0.url!.path.contains("todos") ? .json(Self.bins) : .json("{}") }
        let client = host.client()
        _ = try await client.placeTodo("a/1", TodoPlace(list: "To-dos/House.html", after: "b", today: wednesday))
        #expect(host.requests[0].url!.absoluteString.hasSuffix("/api/notes/todos/a%2F1/place"))
        #expect(try sent(host.requests[0]) as? [String: String] == ["list": "To-dos/House.html", "after": "b", "today": "2026-12-16"])
        try await client.placeList("To-dos/House.html", after: nil)
        #expect(query(host.requests[1]) == ["path": "To-dos/House.html"] && host.requests[1].url!.path == "/api/notes/lists/place")
        #expect(try sent(host.requests[1])["after"] is NSNull)
        try await client.archiveList("To-dos/House.html", true)
        #expect(host.requests[2].url!.path == "/api/notes/lists/archive")
        #expect(try sent(host.requests[2])["archived"] as? Bool == true)
    }

    @Test func asksForFavoritesAndWhatIsDone() async throws {
        let host = StubHost { request in
            request.url!.path.hasSuffix("done") ? .json(#"{"todos":[],"next":null}"#)
                : .json(#"{"notes":[{"path":"Notes/Tea.html","title":"Tea","words":"","notebook":null,"changed":"2026-12-16T18:00:00Z","kind":"uncloud","editable":true,"shared":false,"favorite":true}],"next":null,"reading":0}"#)
        }
        let client = host.client()
        #expect(try await client.notes(NotesAsked(favorites: true)).notes[0].favorite == true)
        #expect(query(host.requests[0]) == ["people": "true", "favorites": "true"])
        try await client.favoriteNote("Notes/Tea.html", false)
        #expect(host.requests[1].url!.path == "/api/notes/favorite")
        #expect(try sent(host.requests[1])["favorite"] as? Bool == false)
        _ = try await client.doneTodos()
        _ = try await client.doneTodos(in: "To-dos/House.html", before: "x")
        #expect(query(host.requests[2]) == ["people": "true", "dated": "true"])
        #expect(query(host.requests[3]) == ["people": "true", "list": "To-dos/House.html", "before": "x"])
    }
}
