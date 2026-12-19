import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Being reminded of to-dos, this iPhone woken when what's coming changes, and the number on the app's icon.
struct RemindersTests {
    private static let here = TimeZone(identifier: "America/Los_Angeles")!

    private func sent(_ request: URLRequest) throws -> [String: Any] {
        let body = try #require(request.httpBody)
        return try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
    }

    private func query(_ request: URLRequest) -> [String: String] {
        let items = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems ?? []
        return Dictionary(uniqueKeysWithValues: items.map { ($0.name, $0.value ?? "") })
    }

    @Test func toDosAreRemindedOfAtTheirTimeOnThePhonesOwnClock() async throws {
        let host = StubHost { request in
            request.httpMethod == "POST" ? .json(#"{"seen":true}"#)
                : .json(#"{"now":"2026-12-15T15:00:00Z","reminders":[{"todo":{"id":"a1","text":"Call the plumber","done":false,"doneAt":null,"day":"2026-12-15","path":"To-dos/House.html","list":"House","note":null,"time":"15:05","repeat":null,"next":null,"line":0},"at":"2026-12-15T23:05:00Z","where":"House"},{"todo":{"id":"b2","text":"Post the letter","done":false,"doneAt":null,"day":"2026-12-16","path":"To-dos/To-dos.html","list":"To-dos","note":null,"time":"09:00","repeat":null,"next":null,"line":0},"at":"2026-12-16T17:00:00Z","where":null}]}"#)
        }
        let client = host.client(token: "t")
        let due = try await client.todoReminders(days: 7, in: Self.here)
        #expect(host.requests[0].url?.path == "/api/notes/reminders")
        #expect(query(host.requests[0]) == ["zone": "America/Los_Angeles", "days": "7"])
        let (plumber, letter) = (due.reminders[0], due.reminders[1])
        #expect(plumber.date == Date(timeIntervalSince1970: 1_797_375_900))
        #expect(plumber.place == "House" && letter.place == nil)
        #expect(plumber.key == "todo a1 2026-12-15T15:05")
        // No zone with it, so it's five past three wherever the phone has gone by then.
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = Self.here
        let clock = try #require(plumber.clock(calendar))
        #expect([clock.year, clock.month, clock.day, clock.hour, clock.minute] == [2026, 12, 15, 15, 5])
        #expect(clock.timeZone == nil)
        // On a phone that counts years another way, that's how iOS reads them, and otherwise would never say it.
        var buddhist = Calendar(identifier: .buddhist)
        buddhist.timeZone = Self.here
        let thai = try #require(plumber.clock(buddhist))
        #expect([thai.year, thai.month, thai.day, thai.hour, thai.minute] == [2569, 12, 15, 15, 5])

        try await client.sawTodoReminder(id: "a1", day: "2026-12-15", time: "15:05")
        #expect(host.requests[1].url?.path == "/api/notes/reminders/seen")
        #expect(try sent(host.requests[1]) as NSDictionary == ["id": "a1", "day": "2026-12-15", "time": "15:05"] as NSDictionary)
    }

    @Test func thisPhoneIsRegisteredToBeWokenAndForgotten() async throws {
        let host = StubHost { $0.httpMethod == "DELETE" ? .json(#"{"removed":true}"#) : .json(#"{"registered":true}"#) }
        let client = host.client(token: "t")
        try await client.registerReminderDevice(token: "ab", sandbox: true)
        try await client.forgetReminderDevice()
        #expect(host.requests.map { "\($0.httpMethod!) \($0.url!.path)" } == ["PUT /api/reminders/device", "DELETE /api/reminders/device"])
        #expect(try sent(host.requests[0]) as NSDictionary == ["token": "ab", "sandbox": true] as NSDictionary)
    }

    @Test func theNumberIsAskedForAndGoesDownWithWhatHasBeenLookedAt() async throws {
        let host = StubHost { $0.httpMethod == "POST" ? .json(#"{"count":3,"mail":0,"chat":1,"calendar":2}"#) : .json(#"{"count":10,"mail":3,"chat":1,"calendar":2,"notes":4,"files":1,"chatNotifications":true}"#) }
        let client = host.client(token: "t")
        let before = try await client.badge()
        #expect([before.count, before.mail, before.chat, before.calendar, before.notes] == [10, 3, 1, 2, 4] as [Int?])
        #expect(before.files == 1 && before.chatNotifications == true)
        let after = try await client.looked(at: .mail)
        // As a host from before what's shared was in it says it.
        #expect([after.count, after.mail, after.chat, after.calendar, after.notes] == [3, 0, 1, 2, nil] as [Int?])
        #expect(after.files == nil && after.chatNotifications == nil)
        // It says it shows files that are shared, so that they're in it.
        #expect(host.requests.map { $0.url!.absoluteString } == ["\(host.address)/api/badge?files=true", "\(host.address)/api/badge/looked?files=true"])
        #expect(try sent(host.requests[1]) as NSDictionary == ["section": "mail"] as NSDictionary)
    }
}
