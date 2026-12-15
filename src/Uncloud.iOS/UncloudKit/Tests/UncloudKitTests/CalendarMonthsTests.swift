import Foundation
import Testing
@testable import UncloudKit

/// Which of what's been read is shown, as months are read at different times.
struct CalendarMonthsTests {
    private let zone = CalendarTimeTests.losAngeles
    private let january = CalendarDay("2027-01-01")!
    private let february = CalendarDay("2027-02-01")!

    private func event(_ id: String, _ first: String, _ end: String) throws -> CalendarEvent {
        try CalendarTimeTests.event(first, end, allDay: true, id: id)
    }

    private func shown(_ months: CalendarMonths) -> [String] {
        months.placed(in: zone).map { "\($0.id) \($0.first)" }
    }

    private func schedule(_ events: [CalendarEvent] = [], truncated: Bool = false) -> CalendarSchedule {
        CalendarSchedule(cursor: 0, events: events, truncated: truncated)
    }

    /// January then February read, with a trip from one into the other, and then February again after something changed.
    private func afterAChange(february again: [CalendarEvent]) throws -> CalendarMonths {
        let trip = try event("trip", "2027-01-30", "2027-02-04")
        var months = CalendarMonths()
        months.take(schedule([try event("dentist", "2027-01-12", "2027-01-13"), trip]), for: january, asked: 0)
        months.take(schedule([trip, try event("lunch", "2027-02-10", "2027-02-11")]), for: february, asked: 0)
        #expect(shown(months) == ["dentist 2027-01-12", "trip 2027-01-30", "lunch 2027-02-10"])
        months.changed()
        #expect(!months.isCurrent(january) && !months.isCurrent(february))
        // As it was, until it has been read again.
        #expect(shown(months).count == 3)
        months.take(schedule(again), for: february, asked: 1)
        #expect(!months.isCurrent(january) && months.isCurrent(february))
        return months
    }

    @Test func anEventDeletedIsGoneThoughAMonthNotReadAgainStillHasIt() throws {
        let months = try afterAChange(february: [try event("lunch", "2027-02-10", "2027-02-11")])
        #expect(shown(months) == ["dentist 2027-01-12", "lunch 2027-02-10"])
    }

    @Test func anEventChangedIsAsTheMonthReadLastHasIt() throws {
        let longer = try afterAChange(february: [try event("trip", "2027-01-31", "2027-02-08")])
        #expect(shown(longer) == ["dentist 2027-01-12", "trip 2027-01-31"])
        // Moved out of January altogether, into the month that was read.
        let moved = try afterAChange(february: [try event("dentist", "2027-02-02", "2027-02-03")])
        #expect(shown(moved) == ["dentist 2027-02-02"])
    }

    @Test func anAnswerThatComesLateDoesntReplaceANewerOne() throws {
        var months = CalendarMonths()
        let asked = months.epoch
        months.changed()
        months.take(schedule([try event("lunch", "2027-02-17", "2027-02-18")]), for: february, asked: months.epoch)
        months.take(schedule([try event("lunch", "2027-02-10", "2027-02-11")]), for: february, asked: asked)
        #expect(shown(months) == ["lunch 2027-02-17"] && months.isCurrent(february))
    }

    @Test func anAnswerFromBeforeAChangeIsShownUntilTheresANewerOne() throws {
        var months = CalendarMonths()
        // As while a calendar is first copied, when something changes all the time.
        for day in 10...12 {
            let asked = months.epoch
            months.changed()
            months.take(schedule([try event("lunch", "2027-02-\(day)", "2027-02-\(day + 1)")]), for: february, asked: asked)
            #expect(shown(months) == ["lunch 2027-02-\(day)"] && !months.isCurrent(february))
        }
    }

    @Test func nothingAskedForBeforeItWasClearedIsShown() throws {
        var months = CalendarMonths()
        let asked = months.epoch
        months.take(schedule([try event("dentist", "2027-01-12", "2027-01-13")]), for: january, asked: asked)
        months.clear()
        months.take(schedule([try event("lunch", "2027-02-10", "2027-02-11")]), for: february, asked: asked)
        #expect(shown(months).isEmpty && !months.isCurrent(january) && !months.isCurrent(february))
        months.take(schedule(), for: february, asked: months.epoch)
        #expect(months.isCurrent(february))
    }

    @Test func aFailedOrTruncatedMonthDoesntLookEmpty() {
        var months = CalendarMonths()
        #expect(months.coverage(of: january) == .loading)
        months.fail(january, asked: months.epoch)
        #expect(months.coverage(of: january) == .failed && !months.isCurrent(january))
        months.take(schedule(truncated: true), for: january, asked: months.epoch)
        #expect(months.coverage(of: january) == .partial && months.isCurrent(january))
        #expect(months.coverage(of: february) == .loading)
        let old = months.epoch
        months.changed()
        months.fail(january, asked: old)
        #expect(months.coverage(of: january) == .partial)
        months.take(schedule(), for: january, asked: months.epoch)
        months.fail(january, asked: months.epoch)
        #expect(months.coverage(of: january) == .complete)
    }

    @Test func aNewerTruncatedMonthDoesntProveAnEventWasDeleted() throws {
        var months = CalendarMonths()
        let trip = try event("trip", "2027-01-30", "2027-02-04")
        months.take(schedule([trip]), for: january, asked: months.epoch)
        months.changed()
        months.take(schedule(truncated: true), for: february, asked: months.epoch)
        #expect(shown(months) == ["trip 2027-01-30"])
    }
}
