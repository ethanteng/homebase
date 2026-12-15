import Foundation
import Testing
@testable import UncloudKit

/// Days, and where events fall in them.
struct CalendarTimeTests {
    static let losAngeles = TimeZone(identifier: "America/Los_Angeles")!
    static let santiago = TimeZone(identifier: "America/Santiago")!

    static func event(_ start: String, _ end: String, allDay: Bool = false, id: String = UUID().uuidString) throws -> CalendarEvent {
        let json = #"{"id":"\#(id)","calendar":1,"title":"It","allDay":\#(allDay),"start":"\#(start)","end":"\#(end)"}"#
        return try JSONDecoder.uncloud().decode(CalendarEvent.self, from: Data(json.utf8))
    }

    private func day(_ text: String) -> CalendarDay { CalendarDay(text)! }

    @Test func daysAreReadWrittenAndCounted() {
        for text in ["2026-12-15", "2024-02-29", "1969-12-31", "2000-01-01", "1600-02-29", "2100-12-31"] {
            #expect(day(text).description == text)
        }
        for wrong in ["2026-02-30", "2025-02-29", "2026-13-01", "2026-1-01", "2026-04-31", "", "today", "2026-12-15T00:00"] {
            #expect(CalendarDay(wrong) == nil, "\(wrong)")
        }
        #expect(day("2026-12-15").weekday == 2)
        #expect(day("1969-12-28").weekday == 0)
        #expect(day("2027-01-01") - day("2026-12-31") == 1)
        #expect(day("2026-12-31") + 1 == day("2027-01-01"))
        #expect(day("2026-12-15").month() == day("2026-12-01"))
        #expect(day("2026-12-31").month(adding: 2) == day("2027-02-01"))
        #expect(day("2026-01-15").month(adding: -1) == day("2025-12-01"))
    }

    @Test func weeksStartOnTheDayChosenAndAMonthsPageIsWholeWeeks() {
        #expect(day("2026-12-15").week(startingOn: 0) == day("2026-12-13"))
        #expect(day("2026-12-15").week(startingOn: 1) == day("2026-12-14"))
        #expect(day("2026-12-13").week(startingOn: 1) == day("2026-12-07"))
        let sunday = day("2026-12-15").monthPage(startingOn: 0)
        #expect(sunday.first == day("2026-11-29") && sunday.last == day("2027-01-02") && sunday.count == 35)
        // February 2026 begins on a Sunday and is four weeks exactly.
        #expect(day("2026-02-10").monthPage(startingOn: 0).count == 28)
        #expect(day("2026-02-10").monthPage(startingOn: 1).count == 35)
        #expect(day("2026-08-10").monthPage(startingOn: 0).count == 42)
    }

    @Test func aDayBeginsWhenItDoesThere() {
        // 8 hours behind, and 7 once the clocks have gone forward.
        #expect(day("2026-12-15").start(in: Self.losAngeles) == Timestamp.parse("2026-12-15T08:00:00Z"))
        #expect(day("2027-03-15").start(in: Self.losAngeles) == Timestamp.parse("2027-03-15T07:00:00Z"))
        // In Chile they go forward at midnight, so the day has no midnight to begin at.
        #expect(day("2026-09-06").start(in: Self.santiago) == Timestamp.parse("2026-09-06T04:00:00Z"))
        #expect(CalendarDay(Timestamp.parse("2026-12-16T07:59:59Z")!, in: Self.losAngeles) == day("2026-12-15"))
        #expect(CalendarDay(Timestamp.parse("2026-12-16T08:00:00Z")!, in: Self.losAngeles) == day("2026-12-16"))
    }

    @Test func anEventIsPlacedByTheClockOnTheWall() throws {
        let ten = PlacedEvent(try Self.event("2026-12-15T18:00:00Z", "2026-12-15T19:30:00Z"), in: Self.losAngeles)
        #expect([ten.first, ten.last] == [day("2026-12-15"), day("2026-12-15")])
        #expect(ten.starts == 600 && ten.ends == 690 && !ten.whole)
        // Over at midnight, it's over that day.
        let late = PlacedEvent(try Self.event("2026-12-16T06:00:00Z", "2026-12-16T08:00:00Z"), in: Self.losAngeles)
        #expect(late.last == day("2026-12-15") && late.ends == 1440)
        // Over a night, it's on both days, and not a whole one.
        let night = PlacedEvent(try Self.event("2026-12-16T06:00:00Z", "2026-12-16T10:00:00Z"), in: Self.losAngeles)
        #expect([night.first, night.last] == [day("2026-12-15"), day("2026-12-16")])
        #expect(night.ends == 120 && !night.whole)
        // As long as a day, it's drawn as one.
        #expect(PlacedEvent(try Self.event("2026-12-15T18:00:00Z", "2026-12-16T18:00:00Z"), in: Self.losAngeles).whole)
        // Whole days are the same days everywhere, the end being the day after.
        let away = PlacedEvent(try Self.event("2026-12-18", "2026-12-21", allDay: true), in: Self.losAngeles)
        #expect([away.first, away.last] == [day("2026-12-18"), day("2026-12-20")] && away.whole)
        let odd = PlacedEvent(try Self.event("2026-12-18", "2026-12-18", allDay: true), in: Self.losAngeles)
        #expect(odd.last == day("2026-12-18"))
    }

    @Test func aDayListsWholeDaysThenWhatBeganBeforeThenTheRest() throws {
        let placed = try [
            Self.event("2026-12-15T22:00:00Z", "2026-12-15T22:30:00Z", id: "two"),
            Self.event("2026-12-15T17:00:00Z", "2026-12-15T17:30:00Z", id: "nine"),
            Self.event("2026-12-15T06:00:00Z", "2026-12-15T10:00:00Z", id: "overnight"),
            Self.event("2026-12-15", "2026-12-16", allDay: true, id: "all day"),
            Self.event("2026-12-17T18:00:00Z", "2026-12-17T19:00:00Z", id: "another day"),
        ].map { PlacedEvent($0, in: Self.losAngeles) }
        #expect(placed.on(day("2026-12-15")).map(\.id) == ["all day", "overnight", "nine", "two"])
        #expect(placed.on(day("2026-12-16")).isEmpty)
    }

    @Test func eventsThatOverlapAreSideBySide() throws {
        func at(_ from: String, _ to: String, _ id: String) throws -> PlacedEvent {
            PlacedEvent(try Self.event("2026-12-15T\(from):00Z", "2026-12-15T\(to):00Z", id: id), in: TimeZone(identifier: "UTC")!)
        }
        let placed = try [at("09:00", "10:00", "a"), at("09:30", "11:00", "b"), at("10:00", "10:30", "c"), at("11:00", "11:05", "short"),
                          at("11:10", "12:00", "over the short one")]
        let slots = Dictionary(uniqueKeysWithValues: placed.slots(on: day("2026-12-15")).map { ($0.id, $0) })
        func column(_ id: String) -> [Int] { [slots[id]!.column, slots[id]!.columns] }
        #expect(column("a") == [0, 2])
        #expect(column("b") == [1, 2])
        // As soon as a column is free it's used again.
        #expect(column("c") == [0, 2])
        // Drawn long enough for its name, which the next has to be beside.
        #expect(slots["short"]!.from == 660 && slots["short"]!.to == 690)
        #expect(column("short") == [0, 2])
        #expect(column("over the short one") == [1, 2])
        // At the very end of a day there's still room for it.
        let last = try [at("23:50", "23:59", "last")].slots(on: day("2026-12-15"))
        #expect(last[0].from == 1410 && last[0].to == 1440)
    }

    @Test func anEventWhenTheClocksGoBackIsStillDrawn() throws {
        // 1:30 to 1:15 by the wall, three quarters of an hour apart.
        let placed = PlacedEvent(try Self.event("2026-11-01T08:30:00Z", "2026-11-01T09:15:00Z"), in: Self.losAngeles)
        let slot = try #require([placed].slots(on: day("2026-11-01")).first)
        #expect(slot.from == 90 && slot.to == 120)
    }
}
