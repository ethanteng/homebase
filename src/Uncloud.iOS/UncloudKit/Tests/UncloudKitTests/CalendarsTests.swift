import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// The person's calendars, asked of the host and acted on.
struct CalendarsTests {
    private static let zone = TimeZone(identifier: "America/Los_Angeles")!

    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    private func query(_ request: URLRequest) -> [String: String] {
        let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    private static func event(_ id: String, more: String = "") -> String {
        #"{"id":"\#(id)","calendar":3,"title":"Planning","allDay":false,"start":"2026-12-17T18:00:00Z","end":"2026-12-17T19:00:00Z","timeZone":"America/New_York","location":null,"busy":true,"tentative":false,"answer":"none","repeating":true,"booking":false,"video":"https://meet.google.com/abc"\#(more)}"#
    }

    @Test func readsTheScheduleAsTheHostHasIt() async throws {
        let host = StubHost { _ in
            .json(#"{"cursor":7,"truncated":false,"events":[\#(Self.event("a")),{"id":"b","calendar":4,"title":null,"allDay":true,"start":"2026-12-25","end":"2026-12-26","timeZone":null,"location":"Home","busy":false,"tentative":false,"answer":null,"repeating":false,"booking":false,"video":null,"newer":{"x":1}}]}"#)
        }
        let schedule = try await host.client(token: "t").calendarSchedule(from: CalendarDay("2026-12-13")!, to: CalendarDay("2026-12-27")!, in: Self.zone)
        #expect(host.requests.map { $0.url!.path } == ["/api/calendar/events"])
        #expect(query(host.requests[0]) == ["from": "2026-12-13", "to": "2026-12-27", "zone": "America/Los_Angeles"])
        #expect(schedule.cursor == 7)
        let (planning, christmas) = (schedule.events[0], schedule.events[1])
        #expect(planning.when == .moments(Timestamp.parse("2026-12-17T18:00:00Z")!, Timestamp.parse("2026-12-17T19:00:00Z")!))
        #expect(planning.unsettled && !planning.declined && !planning.allDay && planning.repeating)
        #expect(christmas.when == .days(CalendarDay("2026-12-25")!, CalendarDay("2026-12-26")!))
        #expect(christmas.allDay && !christmas.unsettled && christmas.title == nil && christmas.answer == nil)
    }

    @Test func asksAgainInHalvesForWhatTheHostCutShort() async throws {
        // More than it can give at once, until it's asked for two days or fewer.
        let host = StubHost { request in
            let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)!.queryItems!
            let from = CalendarDay(items.first { $0.name == "from" }!.value!)!, to = CalendarDay(items.first { $0.name == "to" }!.value!)!
            let events = (from.number..<min(to.number, from.number + 2)).map { Self.event("day\($0)") }.joined(separator: ",")
            return .json(#"{"cursor":\#(from.number == 20_800 ? 5 : 9),"truncated":\#(to - from > 2),"events":[\#(events)]}"#)
        }
        let schedule = try await host.client().calendarSchedule(from: CalendarDay(number: 20_800), to: CalendarDay(number: 20_808), in: Self.zone)
        #expect(Set(schedule.events.map(\.id)) == Set((20_800..<20_808).map { "day\($0)" }))
        #expect(schedule.events.count == 8 && !schedule.truncated && schedule.cursor == 5)
        // And not for ever, when nothing is short enough.
        let never = StubHost { _ in .json(#"{"cursor":1,"truncated":true,"events":[]}"#) }
        let cut = try await never.client().calendarSchedule(from: CalendarDay(number: 20_800), to: CalendarDay(number: 20_890), in: Self.zone)
        #expect(cut.truncated)
        #expect(never.requests.count <= 16)
    }

    @Test func anEventIsOpenedAndAnsweredAsItWasSeen() async throws {
        let whole = Self.event("7.x_y", more: #","notes":{"html":"<b>Bring</b>","text":"Bring"},"link":"https://calendar.google.com/x","canAnswer":true,"booked":null,"guests":[{"name":"Dana","email":"dana@example.com","answer":"accepted","organizer":true,"self":false,"optional":false},{"name":null,"email":"me@example.com","answer":"perhaps","organizer":false,"self":true,"optional":false}]"#)
        let host = StubHost { _ in .json(whole) }
        let client = host.client(token: "t")
        let opened = try await client.calendarEvent("7.x_y", in: Self.zone)
        #expect(opened.canAnswer && opened.notes?.text == "Bring" && opened.guests.count == 2 && opened.booked == nil)
        #expect(opened.guests[0].organizer && opened.guests[1].`self` && opened.guests[1].title == "me@example.com")
        // An answer from a newer host that this doesn't know is no answer.
        #expect(opened.guests[1].answer == CalendarAnswer.none)

        _ = try await client.answerCalendarEvent(opened.event, .tentative, all: true, in: Self.zone)
        let request = host.requests[1]
        #expect(request.httpMethod == "POST" && request.url!.path == "/api/calendar/events/7.x_y/answer")
        let body = try sent(request)
        #expect(body["answer"] as? String == "tentative" && body["all"] as? Bool == true)
        #expect(body["start"] as? String == "2026-12-17T18:00:00Z" && body["end"] as? String == "2026-12-17T19:00:00Z")
        // It's written to the provider before it's answered, which can take a while.
        #expect(request.timeoutInterval > 45)
    }

    @Test(arguments: [
        ("https://google.com/calendar/event", true),
        ("https://www.google.com/calendar/event", true),
        ("https://Calendar.Google.Com/event", true),
        ("https://notgoogle.com/calendar/event", false),
        ("https://calendar.google.com.example.org/event", false),
        ("https://google.com@calendar.example.org/event", false),
        ("https://calendar.icloud.com/event", false),
    ])
    func eventLinksRecognizeGoogleByHostname(_ sample: (String, Bool)) throws {
        let (link, expected) = sample
        let whole = Self.event("7.x_y", more: #","link":"\#(link)""#)
        let event = try JSONDecoder().decode(CalendarEventWhole.self, from: Data(whole.utf8))
        #expect(event.linksToGoogleCalendar == expected)
    }

    @Test func calendarsAreChosenAndAccountsConnected() async throws {
        let account = #"{"id":"acc","address":"sam@icloud.com","name":null,"provider":"icloud","providerName":"iCloud","kind":"caldav","server":"https://caldav.icloud.com/","username":"sam@icloud.com","addedAt":"2026-12-15T10:00:00Z","copy":{"state":"signin","events":3,"problem":"iCloud wants a new password.","checkedAt":null}}"#
        let host = StubHost { request in
            switch (request.httpMethod!, request.url!.path) {
            case ("PATCH", _): .json(#"{"id":4,"account":"acc","name":"Home","shown":false,"busy":true,"color":"teal","owned":true,"writable":true,"main":true,"checkedAt":null,"problem":null}"#)
            case ("GET", "/api/calendar/providers"): .json(#"[{"id":"google","name":"Google","kind":"google","server":null,"hint":"","ready":true,"apps":["desktop"]},{"id":"icloud","name":"iCloud","kind":"caldav","server":"caldav.icloud.com","hint":"An app-specific password","ready":true,"apps":null}]"#)
            case ("POST", "/api/calendar/accounts/google"): .json(#"{"url":"https://accounts.google.com/o/oauth2/v2/auth?x=1","state":"st","redirect":"com.googleusercontent.apps.1234-iphone:/oauth2redirect","expiresAt":"2026-12-15T10:15:00Z"}"#)
            case ("DELETE", _): .json(#"{"disconnected":true}"#)
            case ("GET", _): .json("[\(account)]")
            default: .json(account)
            }
        }
        let client = host.client(token: "t")
        let chosen = try await client.chooseCalendar(4, shown: false)
        #expect(!chosen.shown && chosen.color == "teal")
        #expect(try sent(host.requests[0]).keys.sorted() == ["shown"])

        let listed = try #require(try await client.calendarAccounts().first)
        #expect(listed.needsSignIn && !listed.filling && listed.title() == "sam@icloud.com")

        _ = try await client.connectCalendar(CalendarConnection(provider: "icloud", address: "sam@icloud.com", password: "correct horse"))
        #expect(try sent(host.requests[2]).keys.sorted() == ["address", "password", "provider"])

        // A host without the iPhone app's own way into Google can't have it connected from here.
        let providers = try await client.calendarProviders()
        #expect(providers.map(\.connectsHere) == [false, true])

        let started = try await client.startGoogleCalendar()
        #expect(try sent(host.requests[4])["app"] as? String == "ios")
        #expect(started.scheme == "com.googleusercontent.apps.1234-iphone")
        _ = try await client.finishGoogleCalendar(address: "\(started.redirect)?state=st&code=4/0A", state: started.state)
        #expect(try sent(host.requests[5])["address"] as? String == "com.googleusercontent.apps.1234-iphone:/oauth2redirect?state=st&code=4/0A")
        try await client.disconnectCalendar("acc")
        #expect(host.requests[6].httpMethod == "DELETE" && host.requests[6].url!.path == "/api/calendar/accounts/acc")
    }

    @Test func bookingLinksAreListedTurnedOffAndTheirBookingsCancelled() async throws {
        func type(_ place: String, _ address: String, _ minutes: Int, on: Bool = true) -> String {
            #"{"id":"m","name":"Call","about":"","minutes":\#(minutes),"where":"\#(place)","address":"\#(address)","zone":"UTC","hours":[],"on":\#(on),"path":"call","link":"https://x.ts.net/book/sam/call","problem":null}"#
        }
        let booking = #"{"id":"b1","type":"Call","start":"2026-12-15T22:00:00Z","end":"2026-12-15T22:30:00Z","name":"Lee Park","email":"lee@example.com","phone":null,"answers":[{"question":"What about?","answer":"Spring"}],"state":"booked","cancelledBy":null,"reason":null,"event":"9.abc"}"#
        let types = [type("meet", "", 30), type("address", "https://zoom.us/j/1", 60), type("address", "Blue Bottle", 90), type("phone", "", 15), type("address", "", 45)].joined(separator: ",")
        let off = type("meet", "", 30, on: false)
        let host = StubHost { request in
            switch (request.httpMethod!, request.url!.path) {
            case ("GET", "/api/calendar/meeting-types"): .json("[\(types)]")
            case ("PATCH", _): .json(off)
            case ("GET", "/api/calendar/name"): .json(#"{"name":"sam","suggestion":null,"at":"https://x.ts.net/book/","reachable":true}"#)
            case ("GET", _): .json("[\(booking)]")
            default: .json(booking)
            }
        }
        let client = host.client(token: "t")
        let listed = try await client.meetingTypes()
        #expect(listed.map(\.length) == ["30 min", "1 hr", "1 hr 30 min", "15 min", "45 min"])
        // A call's own address is for whoever books.
        #expect(listed.map(\.place) == ["Google Meet", "Video call", "Blue Bottle", "Phone", nil])
        #expect(try await client.turnMeetingType("m", on: false).on == false)
        #expect(try await client.bookingName().page == "https://x.ts.net/book/sam")
        let booked = try #require(try await client.bookings().first)
        #expect(booked.event == "9.abc" && !booked.cancelled && booked.answers.first?.answer == "Spring")
        try await client.cancelBooking("b1")
        #expect(host.requests.last?.url?.path == "/api/calendar/bookings/b1/cancel")
    }

    @Test func thisPhoneIsRegisteredForBookingsAndForgotten() async throws {
        let host = StubHost { $0.httpMethod == "DELETE" ? .json(#"{"removed":true}"#) : .json(#"{"registered":true}"#) }
        let client = host.client(token: "t")
        try await client.registerCalendarDevice(token: String(repeating: "a", count: 64), sandbox: false)
        try await client.forgetCalendarDevice()
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == ["PUT /api/calendar/device", "DELETE /api/calendar/device"])
    }

    @Test func aHostSaysWhetherThePersonHasACalendar() throws {
        func state(_ more: String) throws -> Bool? {
            try JSONDecoder.uncloud().decode(SessionState.self, from: Data(#"{"setupNeeded":false,"hostConfigured":true,"user":null\#(more)}"#.utf8)).calendar
        }
        #expect(try state(#","calendar":true"#) == true)
        #expect(try state("") == nil)
    }
}
