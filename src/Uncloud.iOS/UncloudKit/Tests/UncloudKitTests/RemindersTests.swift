import Foundation
import Testing
@testable import UncloudKit

/// Being reminded of to-dos, this iPhone woken when what's coming changes, and the number on the app's icon.
struct RemindersTests {
    private static let here = TimeZone(identifier: "America/Los_Angeles")!

    private func sent(_ request: URLRequest) throws -> NSDictionary {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? NSDictionary)
    }

    @Test func toDosAreRemindedOfAtTheirTimeOnThePhonesOwnClock() async throws {
        let host = StubHost { request in
            request.httpMethod == "POST" ? .json(#"{"seen":true}"#)
                : .json(#"{"now":"2026-12-15T15:00:00Z","reminders":[{"todo":{"id":"a1","text":"Call the plumber","done":false,"doneAt":null,"day":"2026-12-15","path":"To-dos/House.html","list":"House","note":null,"time":"15:05","repeat":null,"next":null,"line":0},"at":"2026-12-15T23:05:00Z","where":"House"},{"todo":{"id":"b2","text":"Post the letter","done":false,"doneAt":null,"day":"2026-12-16","path":"To-dos/To-dos.html","list":"To-dos","note":null,"time":"09:00","repeat":null,"next":null,"line":0},"at":"2026-12-16T17:00:00Z","where":null}]}"#)
        }
        let client = host.client(token: "t")
        let due = try await client.todoReminders(days: 7, in: Self.here)
        #expect(host.requests[0].url?.path == "/api/notes/reminders")
        #expect(Set(URLComponents(url: host.requests[0].url!, resolvingAgainstBaseURL: false)!.queryItems!.map(\.description))
            == ["zone=America/Los_Angeles", "days=7"])
        let (plumber, letter) = (due.reminders[0], due.reminders[1])
        #expect(plumber.date == Date(timeIntervalSince1970: 1_797_375_900))
        #expect(plumber.place == "House" && letter.place == nil)
        #expect(plumber.key == "todo a1 2026-12-15T15:05")
        // No zone with it, so it's five past three wherever the phone has gone by then.
        #expect(plumber.clock == DateComponents(year: 2026, month: 12, day: 15, hour: 15, minute: 5))
        #expect(plumber.clock?.timeZone == nil)

        try await client.sawTodoReminder(id: "a1", day: "2026-12-15", time: "15:05")
        #expect(host.requests[1].url?.path == "/api/notes/reminders/seen")
        #expect(try sent(host.requests[1]) == ["id": "a1", "day": "2026-12-15", "time": "15:05"] as NSDictionary)
    }

    @Test func thisPhoneIsRegisteredToBeWokenAndForgotten() async throws {
        let host = StubHost { $0.httpMethod == "DELETE" ? .json(#"{"removed":true}"#) : .json(#"{"registered":true}"#) }
        let client = host.client(token: "t")
        try await client.registerReminderDevice(token: "ab", sandbox: true)
        try await client.forgetReminderDevice()
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == ["PUT /api/reminders/device", "DELETE /api/reminders/device"])
        #expect(try sent(host.requests[0]) == ["token": "ab", "sandbox": true] as NSDictionary)
    }

    @Test func theNumberIsAskedForAndGoesDownWithWhatHasBeenLookedAt() async throws {
        let host = StubHost { $0.httpMethod == "POST" ? .json(#"{"count":1,"mail":0,"chat":1,"calendar":0}"#) : .json(#"{"count":4,"mail":3,"chat":1,"calendar":0}"#) }
        let client = host.client(token: "t")
        #expect(try await client.badge().count == 4)
        #expect(try await client.looked(at: .mail).count == 1)
        #expect(host.requests.map { $0.url!.path } == ["/api/badge", "/api/badge/looked"])
        #expect(try sent(host.requests[1]) == ["section": "mail"] as NSDictionary)
    }
}
