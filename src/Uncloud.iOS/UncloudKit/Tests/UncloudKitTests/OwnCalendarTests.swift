import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Uncloud's own calendar on the iPhone: events made and changed as the web app makes and changes them, who's invited, and
/// being reminded.
struct OwnCalendarTests {
    private static let here = TimeZone(identifier: "America/Los_Angeles")!
    private static let english = Locale(identifier: "en_US")

    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    private func query(_ request: URLRequest) -> [String: String] {
        let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    private static func whole(_ more: String = "", allDay: Bool = false, repeating: Bool = false, zone: String = "America/Los_Angeles") -> String {
        let when = allDay ? #""allDay":true,"start":"2026-12-19","end":"2026-12-21""# : #""allDay":false,"start":"2026-12-20T02:00:00Z","end":"2026-12-20T04:00:00Z""#
        return #"{"id":"0123456789abcdef0123456789abcdef","calendar":1,"title":"Dinner with the Parks",\#(when),"timeZone":"\#(zone)","location":"22 Cedar Ln","busy":true,"tentative":false,"answer":null,"repeating":\#(repeating),"booking":false,"video":null,"notes":{"html":"x","text":"Dana’s bringing dessert."},"link":null,"canAnswer":false,"booked":null,"canEdit":true,"version":"v1","reminders":[60],"guests":[{"name":"Sam Rivera","email":"sam@riverastudio.com","answer":"accepted","organizer":true,"self":true,"optional":false,"user":"u"},{"name":"Dana Park","email":"dana@parkfamily.net","answer":"accepted","organizer":false,"self":false,"optional":false},{"name":"Jamie Rivera","email":null,"answer":"none","organizer":false,"self":false,"optional":false,"user":"j","unsent":null}]\#(more)}"#
    }

    private static func decode(_ json: String) throws -> CalendarEventWhole { try JSONDecoder().decode(CalendarEventWhole.self, from: Data(json.utf8)) }

    @Test func anEventOfItsOwnIsReadWithWhatChangingItTakes() throws {
        let whole = try Self.decode(Self.whole(#","repeat":"FREQ=WEEKLY;BYDAY=FR","from":{"calendar":"Work","provider":"Google"}"#))
        #expect(whole.canEdit && whole.version == "v1" && whole.repeat == "FREQ=WEEKLY;BYDAY=FR" && whole.reminders == [60])
        #expect(whole.from == CalendarKeptFrom(calendar: "Work", provider: "Google"))
        #expect(whole.guests[2].user == "j" && whole.guests[0].user == "u" && whole.invitedHere)
        // From an older host, none of it.
        let older = try Self.decode(#"{"id":"x","calendar":1,"title":null,"allDay":true,"start":"2026-12-19","end":"2026-12-20"}"#)
        #expect(!older.canEdit && older.version == nil && older.reminders.isEmpty && older.from == nil)
    }

    @Test func aDraftOfOneThatsThereIsByItsOwnClock() throws {
        let draft = EventDraft(of: try Self.decode(Self.whole()), here: Self.here)
        #expect(draft.day == CalendarDay("2026-12-19") && draft.time == 18 * 60 && draft.endDay == CalendarDay("2026-12-19") && draft.endTime == 20 * 60)
        #expect(draft.zone == "America/Los_Angeles" && draft.title == "Dinner with the Parks" && draft.notes == "Dana’s bringing dessert.")
        #expect(draft.guests.map(\.id) == ["email:dana@parkfamily.net", "user:j"] && draft.from == "sam@riverastudio.com" && draft.reminders == [60])
        // One that repeats, made where it's another time, keeps to its clock there.
        let away = EventDraft(of: try Self.decode(Self.whole(repeating: true, zone: "America/New_York")), here: Self.here)
        #expect(away.zone == "America/New_York" && away.time == 21 * 60 && away.repeat == EventDraft.unsaid)
        let days = EventDraft(of: try Self.decode(Self.whole(allDay: true)), here: Self.here)
        #expect(days.allDay && days.day == CalendarDay("2026-12-19") && days.endDay == CalendarDay("2026-12-20"))
    }

    @Test func aNewOneIsSentWhole() throws {
        var draft = EventDraft(on: CalendarDay("2026-12-16")!, at: 14 * 60, in: Self.here)
        #expect(draft.endTime == 15 * 60 && draft.reminders == nil)
        draft.title = "Pick up the tree"
        draft.repeat = Repeat(.weeks, from: draft.day).text
        let body = try JSONSerialization.jsonObject(with: JSONEncoder().encode(draft.body(id: "abc"))) as! [String: Any]
        #expect(body["id"] as? String == "abc" && body["title"] as? String == "Pick up the tree" && body["allDay"] as? Bool == false)
        #expect(body["start"] as? String == "2026-12-16T14:00" && body["end"] as? String == "2026-12-16T15:00" && body["zone"] as? String == "America/Los_Angeles")
        #expect(body["repeat"] as? String == "FREQ=WEEKLY;BYDAY=WE" && body["busy"] as? Bool == true)
        // Reminders as new events usually have, and nobody invited: neither is said.
        #expect(body["reminders"] == nil && body["guests"] == nil && body["from"] == nil)
        draft.allDay = true
        draft.guests = [GuestChoice(user: "j", name: "Jamie Rivera")]
        draft.reminders = [Reminding.day - Reminding.morning, -Reminding.morning]
        let days = draft.body(id: "abc")
        #expect(days.start == "2026-12-16" && days.end == "2026-12-17" && days.zone == nil && days.reminders == [-540, 900] && days.guests?.count == 1)
    }

    @Test func aChangeSendsOnlyWhatChanged() throws {
        let whole = try Self.decode(Self.whole())
        let was = EventDraft(of: whole, here: Self.here)
        var draft = was
        #expect(draft.changes(from: was).isEmpty && !draft.seenChanges(from: was))
        draft.reminders = [10]
        draft.busy = false
        #expect(draft.changes(from: was) == EventBody(busy: false, reminders: [10]) && !draft.seenChanges(from: was))
        draft = draft.starting(on: CalendarDay("2026-12-20")!, at: 19 * 60)
        let moved = draft.changes(from: was)
        #expect(moved.start == "2026-12-20T19:00" && moved.end == "2026-12-20T21:00" && moved.zone == "America/Los_Angeles" && moved.allDay == false)
        #expect(draft.seenChanges(from: was))
        // Somebody added is invited; it isn't something the rest would see changed.
        var invited = was
        invited.guests.append(GuestChoice(email: "jo@lindqvist.co"))
        #expect(invited.changes(from: was).guests?.count == 3 && !invited.seenChanges(from: was))
        #expect(invited.newGuests(than: was).map(\.id) == ["email:jo@lindqvist.co"])
    }

    @Test func aRetriedOneChangesOnlyWhatWasChangedHereSince() throws {
        // Sent, and no answer came; meanwhile it was renamed elsewhere, and given a place here.
        var submitted = EventDraft(on: CalendarDay("2026-12-16")!, at: 14 * 60, in: Self.here, reminders: [10])
        submitted.title = "Tree"
        var current = submitted
        current.title = "Pick up the tree"
        var draft = submitted
        #expect(draft.retryChanges(submitted: submitted, current: current)?.isEmpty == true)
        draft.location = "Cedar Lot"
        #expect(draft.retryChanges(submitted: submitted, current: current) == EventBody(location: "Cedar Lot"))
        // Renamed here as well, to something else: the two can't both be kept.
        draft.title = "Get the tree"
        #expect(draft.retryChanges(submitted: submitted, current: current) == nil)
        // To the same: nothing to do for it.
        draft.title = "Pick up the tree"
        #expect(draft.retryChanges(submitted: submitted, current: current) == EventBody(location: "Cedar Lot"))
        // Moved here, and not there: moved.
        let moved = draft.starting(on: CalendarDay("2026-12-17")!)
        #expect(moved.retryChanges(submitted: submitted, current: current)?.start == "2026-12-17T14:00")
        // Moved there too, elsewhere: it can't be.
        let away = current.starting(on: CalendarDay("2026-12-18")!)
        #expect(moved.retryChanges(submitted: submitted, current: away) == nil)
    }

    @Test func movedToAnotherDayItRepeatsOnThatOne() {
        var draft = EventDraft(on: CalendarDay("2026-12-16")!, at: 23 * 60, in: Self.here)
        draft.repeat = Repeat(.weeks, from: draft.day).text
        let moved = draft.starting(on: CalendarDay("2026-12-18")!)
        #expect(moved.repeat == "FREQ=WEEKLY;BYDAY=FR" && moved.endDay == CalendarDay("2026-12-19") && moved.endTime == 0)
        #expect(!moved.repeatsOtherwise(than: draft))
        #expect(EventDraft(on: CalendarDay("2026-12-16")!, at: 600, in: Self.here).starting(on: CalendarDay("2026-12-16")!, at: 600).problem == nil)
        var backwards = draft
        backwards.endTime = draft.time
        backwards.endDay = draft.day
        #expect(backwards.problem != nil)
    }

    @Test(arguments: [
        (0, false, "When it starts"), (10, false, "10 minutes before"), (60, false, "1 hour before"), (90, false, "90 minutes before"),
        (1440, false, "1 day before"), (10080, false, "1 week before"), (-540, true, "On the day, 9:00 AM"), (900, true, "1 day before, 9:00 AM"),
        (2340, true, "2 days before, 9:00 AM"), (9540, true, "1 week before, 9:00 AM"), (1380, true, "1 day before, 1:00 AM"),
    ])
    func remindersAreSaidAsTheWebSaysThem(minutes: Int, allDay: Bool, words: String) {
        #expect(Reminding.words(minutes, allDay: allDay, locale: Self.english).replacingOccurrences(of: "\u{202F}", with: " ") == words)
    }

    @Test func remindersFollowAnEventThatBecomesAllDay() {
        #expect(Reminding.toward(allDay: true, [10, 1440]) == [-540, 900])
        #expect(Reminding.toward(allDay: false, [-540, 900]) == [10, 1440])
    }

    @Test func anAddressIsTypedWithOrWithoutAName() {
        #expect(GuestChoice(typed: "Dana Park <dana@parkfamily.net>") == GuestChoice(email: "dana@parkfamily.net", name: "Dana Park"))
        #expect(GuestChoice(typed: " jo@lindqvist.co, ") == GuestChoice(email: "jo@lindqvist.co"))
        #expect(GuestChoice(typed: "jo") == nil && GuestChoice(typed: "jo@") == nil)
        #expect(GuestChoice(email: "Dana@ParkFamily.net").id == GuestChoice(email: "dana@parkfamily.net", name: "Dana").id)
    }

    @Test func eventsAreMadeChangedAndDeletedAsTheyWereRead() async throws {
        let host = StubHost { request in
            request.httpMethod == "DELETE" ? .json(#"{"deleted":true}"#) : .json(Self.whole())
        }
        let client = host.client(token: "t")
        var draft = EventDraft(on: CalendarDay("2026-12-16")!, at: 14 * 60, in: Self.here)
        draft.title = "Tree"
        _ = try await client.addCalendarEvent(draft.body(id: "abc"), in: Self.here)
        var change = EventBody(title: "Trees")
        change.which = EventWhich.later.rawValue
        change.version = "v1"
        change.tell = false
        _ = try await client.changeCalendarEvent("7-20261216", change, in: Self.here)
        try await client.deleteCalendarEvent("7-20261216", which: .one, version: "v2", in: Self.here)
        try await client.deleteCalendarEvent("8", which: nil, version: nil, in: Self.here)
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == ["POST /api/calendar/events", "PATCH /api/calendar/events/7-20261216",
                                                                             "DELETE /api/calendar/events/7-20261216", "DELETE /api/calendar/events/8"])
        #expect(query(host.requests[0]) == ["zone": "America/Los_Angeles"])
        #expect(try sent(host.requests[1]) as NSDictionary == ["title": "Trees", "which": "later", "version": "v1", "tell": false] as NSDictionary)
        #expect(query(host.requests[2]) == ["which": "one", "version": "v2", "zone": "America/Los_Angeles"])
        #expect(query(host.requests[3]) == ["zone": "America/Los_Angeles"])
    }

    @Test func remindersAreAskedForDaysAheadAndSaidAtTheirTime() async throws {
        let host = StubHost { request in
            request.httpMethod == "POST" ? .json(#"{"seen":true}"#)
                : .json(#"{"now":"2026-12-15T15:00:00Z","reminders":[{"event":{"id":"d","calendar":1,"title":"Dentist","allDay":false,"start":"2026-12-15T16:30:00Z","end":"2026-12-15T17:30:00Z","location":"300 Grove St"},"minutes":30,"at":"2026-12-15T16:00:00Z"},{"event":{"id":"t","calendar":1,"title":"Trip","allDay":true,"start":"2026-12-17","end":"2026-12-19","location":"https://meet.google.com/abc"},"minutes":2340,"at":"2026-12-15T17:00:00Z"}]}"#)
        }
        let client = host.client(token: "t")
        let due = try await client.calendarReminders(days: 7, in: Self.here)
        #expect(query(host.requests[0]) == ["zone": "America/Los_Angeles", "days": "7"])
        let (dentist, trip) = (due.reminders[0], due.reminders[1])
        #expect(dentist.coming(in: Self.here, locale: Self.english).replacingOccurrences(of: "\u{202F}", with: " ") == "8:30 AM, in 30 minutes")
        #expect(dentist.place == "300 Grove St" && trip.place == "meet.google.com")
        #expect(trip.coming(in: Self.here, locale: Self.english) == "Thursday, December 17")
        #expect(dentist.key == "d 2026-12-15T16:00:00Z")
        try await client.sawCalendarReminder(dentist, in: Self.here)
        #expect(try sent(host.requests[1]) as NSDictionary == ["event": "d", "at": "2026-12-15T16:00:00Z"] as NSDictionary)
    }

    @Test func whatBecomesOfAnAccountsEventsIsReadAndChosen() async throws {
        let account = #"{"id":"g1","address":"sam@riverastudio.com","name":null,"provider":"google","providerName":"Google Calendar","kind":"google","server":null,"username":null,"copy":{"state":"current","events":4212,"problem":null},"service":"Google","keeping":{"adding":false,"deleting":{"unit":"days","amount":30},"events":4212,"kept":0,"canDelete":true,"backups":true}}"#
        let host = StubHost { request in request.url!.path.hasSuffix("/past") ? .json(#"{"events":2716}"#) : .json(account) }
        let client = host.client(token: "t")
        let kept = try await client.keepCalendarAccount("g1", adding: false, deleting: CalendarDeleting(unit: "days", amount: 30), lose: true)
        #expect(kept.keeping?.deleting == CalendarDeleting(unit: "days", amount: 30) && kept.keeping?.canDelete == true && kept.service == "Google")
        #expect(try sent(host.requests[0]) as NSDictionary == ["adding": false, "deleting": ["unit": "days", "amount": 30], "lose": true] as NSDictionary)
        #expect(try await client.pastCalendarEvents("g1", deleting: CalendarDeleting(unit: "days", amount: 30)) == 2716)
        #expect(query(host.requests[1]) == ["unit": "days", "amount": "30"])
        // An older host says only whether they're added.
        let older = try JSONDecoder().decode(CalendarAccount.Keeping.self, from: Data(#"{"adding":true}"#.utf8))
        #expect(older.deleting.isNever && !older.canDelete)
    }
}
