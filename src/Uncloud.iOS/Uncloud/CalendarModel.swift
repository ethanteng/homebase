import Foundation
import Observation
import SwiftUI
import UncloudKit

/// The person's calendars, as the Calendar tab shows them (docs/calendar.md, The iPhone app): what's on, read a month at
/// a time as it's looked at, their calendars and accounts, and their booking links. It stays current by asking the host
/// what's changed, as the web app does, while the tab is on screen and the app is in front.
@MainActor
@Observable
final class CalendarModel {
    /// How the schedule is looked at.
    enum Look: String, CaseIterable, Identifiable {
        case day, week, list, month

        var id: String { rawValue }
        var title: String { rawValue.capitalized }
        var icon: String {
            switch self {
            case .day: "calendar.day.timeline.left"
            case .week: "rectangle.split.3x1"
            case .list: "list.bullet"
            case .month: "calendar"
            }
        }
    }

    /// Something just chosen for a calendar, shown before the host has kept it.
    private struct Choice: Equatable {
        var shown: Bool?
        var busy: Bool?
        var color: String?

        var isEmpty: Bool { shown == nil && busy == nil && color == nil }

        mutating func take(_ other: Choice) {
            shown = other.shown ?? shown
            busy = other.busy ?? busy
            color = other.color ?? color
        }
    }

    // MARK: What's shown

    /// The day looked at.
    var day: CalendarDay
    private(set) var today: CalendarDay
    private(set) var zone: TimeZone
    /// How many days the list goes on for.
    private(set) var listed = listDays
    /// An event opened over the schedule.
    var opened: Opened?
    /// Booking links, pushed over the schedule.
    var showingLinks = false

    /// What's opened: an event from the schedule, or only its id, from a booking.
    struct Opened: Identifiable, Equatable {
        let id: String
        var event: CalendarEvent?
    }

    /// An event of Uncloud's own being made, over the schedule.
    var making: Making?

    struct Making: Identifiable {
        let id = UUID()
        let draft: EventDraft
    }

    /// A new event on the day being looked at, with the reminders new ones usually have.
    func makeEvent() {
        making = Making(draft: EventDraft(on: day, in: zone, reminders: usualReminders))
    }

    static let listDays = 30
    /// The furthest ahead the list goes: as on the web.
    private static let listMost = 390

    // MARK: What the host has said

    private(set) var accounts: [CalendarAccount]?
    private var groupsRead: [CalendarGroup]?
    /// 0 for Sunday; nil until the host has said, for somebody who has chosen.
    private var weekStart: Int?
    /// How many minutes before a new event the person is reminded of it: none for not at all, nil from a host that doesn't remind.
    private(set) var usualReminders: [Int]?
    /// An account just connected, for what becomes of its events to be asked.
    var keeping: CalendarAccount?
    /// Everything read, where it falls here, in the host's order.
    private(set) var placed: [PlacedEvent] = []
    private(set) var types: [MeetingType]?
    private(set) var name: BookingName?
    private(set) var bookings: [CalendarBooking]?
    /// Goes up whenever something in the copy changes, for an open event to be read again.
    private(set) var revision = 0

    /// Why the last thing done didn't work.
    var failure: String?
    /// A line said for a moment over the tab.
    var notice: String?
    /// The host couldn't be reached the last time it was asked.
    private(set) var unreachable = false
    /// Why nothing could be read the first time.
    private(set) var loadFailure: String?

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored let client: UncloudClient
    @ObservationIgnored private let signedOut: (String) -> Void
    /// What's been read of the schedule: months from before something changed are shown while they're read again.
    private var months = CalendarMonths()
    @ObservationIgnored private var cursor: Int64?
    @ObservationIgnored private var listEpoch = 0
    /// How the schedule was last looked at, for what's done here to read again what's on screen.
    @ObservationIgnored private var lastLook = Look.day
    /// Whether a calendar has been shown or hidden since the schedule was read.
    @ObservationIgnored private var choseShown = false
    private var choices: [Int64: Choice] = [:]
    @ObservationIgnored private var saving: [Int64: Choice] = [:]

    init(client: UncloudClient, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.signedOut = signedOut
        let zone = TimeZone.current
        self.zone = zone
        today = .today(in: zone)
        day = .today(in: zone)
    }

    // MARK: Calendars

    /// Every account's calendars, with what's just been chosen for them.
    var groups: [CalendarGroup]? {
        guard !choices.isEmpty else { return groupsRead }
        return groupsRead?.map { group in
            CalendarGroup(id: group.id, address: group.address, name: group.name, provider: group.provider,
                          providerName: group.providerName, calendars: group.calendars.map { calendar in
                guard let choice = choices[calendar.id] else { return calendar }
                return CalendarView(id: calendar.id, account: calendar.account, name: calendar.name,
                                    shown: choice.shown ?? calendar.shown, busy: choice.busy ?? calendar.busy,
                                    color: choice.color ?? calendar.color, problem: calendar.problem)
            })
        }
    }

    func calendar(_ id: Int64) -> CalendarView? {
        groups?.lazy.flatMap(\.calendars).first { $0.id == id }
    }

    func calendars(of account: String) -> [CalendarView] {
        groups?.first { $0.id == account }?.calendars ?? []
    }

    func color(of event: CalendarEvent) -> Color { CalendarColors.color(calendar(event.calendar)?.color) }

    /// Uncloud's own calendar, which everybody with Calendar has, from a host that has one.
    var own: CalendarView? { groups?.first { $0.id == Self.ownAccount }?.calendars.first }

    /// The pseudo-account Uncloud's own calendar is in.
    static let ownAccount = "uncloud"

    /// No account connected, and no calendar of Uncloud's own from an older host: what's shown is how to connect one.
    var empty: Bool { accounts?.isEmpty == true && groupsRead != nil && own == nil }

    /// The first day of weeks: what the person chose on the web, or else what this iPhone is set to.
    var firstWeekday: Int { weekStart ?? (Calendar.current.firstWeekday + 6) % 7 }

    /// What's on a day, less what's in calendars just hidden.
    func events(on day: CalendarDay) -> [PlacedEvent] { shown(placed.on(day)) }

    func slots(on day: CalendarDay) -> [CalendarSlot] { shown(placed.filter { $0.isOn(day) }).slots(on: day) }

    private func shown(_ placed: [PlacedEvent]) -> [PlacedEvent] {
        let hidden = Set((groups ?? []).flatMap(\.calendars).filter { !$0.shown }.map(\.id))
        return hidden.isEmpty ? placed : placed.filter { !hidden.contains($0.event.calendar) }
    }

    /// Up to three marks for what's on a day, under its number.
    func marks(on day: CalendarDay) -> [Color] {
        events(on: day).filter { !$0.event.declined }.prefix(3).map { color(of: $0.event) }
    }

    // MARK: Looking

    func coverage(on day: CalendarDay) -> CalendarMonths.Coverage { months.coverage(of: day.month()) }

    /// The months on screen, including the days that mark what's on in the week strip or the month grid.
    func coverage(for look: Look) -> Set<CalendarMonths.Coverage> {
        Set(months(for: look, prefetch: false).map { months.coverage(of: $0) })
    }

    private func months(for look: Look, prefetch: Bool) -> [CalendarDay] {
        let week = day.week(startingOn: firstWeekday)
        var (from, to) = prefetch ? (week - 7, week + 13) : (week, week + 6)
        switch look {
        case .list: to = max(to, day + (listed - 1))
        case .month:
            let page = day.monthPage(startingOn: firstWeekday)
            (from, to) = (min(from, page.first!), max(to, page.last!))
        case .day, .week: break
        }
        var months = [from.month()]
        while let last = months.last, last.month(adding: 1) <= to { months.append(last.month(adding: 1)) }
        return months
    }

    /// Reads what's looked at that hasn't been, or has changed since. False when some of it couldn't be read.
    @discardableResult
    func look(_ look: Look) async -> Bool {
        lastLook = look
        let wanted = months(for: look, prefetch: true).filter { !months.isCurrent($0) }
        guard !wanted.isEmpty else { return true }
        var complete = true
        // The month the day is in first: it's the one on screen.
        for month in wanted.sorted(by: { abs($0 - day.month()) < abs($1 - day.month()) }) {
            if !(await read(month)) { complete = false }
            if Task.isCancelled { return false }
        }
        return complete
    }

    private func read(_ month: CalendarDay) async -> Bool {
        let (asked, zone) = (months.epoch, zone)
        do {
            let schedule = try await ask { try await $0.calendarSchedule(from: month, to: month.month(adding: 1), in: zone) }
            months.take(schedule, for: month, asked: asked)
            placed = months.placed(in: self.zone)
            // Asked for before something changed, it's read again.
            guard asked == months.epoch else { return false }
            unreachable = false
            // Changes are followed from the first thing read, so none is missed.
            if cursor == nil { cursor = schedule.cursor }
            return true
        } catch is CancellationError {
            return false
        } catch {
            guard asked == months.epoch, !months.isCurrent(month) else { return false }
            months.fail(month, asked: asked)
            if case .unreachable = error as? UncloudError { unreachable = true }
            return false
        }
    }

    /// The list has been read to its end: it goes on.
    func listMore() {
        listed = min(listed + Self.listDays, Self.listMost)
    }

    var listEnds: Bool { listed >= Self.listMost }

    func show(_ day: CalendarDay) {
        guard day != self.day else { return }
        self.day = day
        listed = Self.listDays
    }

    /// The day has changed, or this iPhone has gone somewhere with another time.
    func wake() {
        let wasToday = day == today
        if TimeZone.current != zone {
            zone = .current
            months.clear()
            placed = []
        }
        today = .today(in: zone)
        if wasToday { day = today }
    }

    // MARK: Staying current

    /// Accounts, their calendars, and the day weeks start on.
    @discardableResult
    func load() async -> Bool {
        listEpoch += 1
        let mine = listEpoch
        let usualAtStart = usualSaving == nil ? usualEpoch : nil
        do {
            async let accounts = ask { try await $0.calendarAccounts() }
            async let groups = ask { try await $0.calendarGroups() }
            async let settings = ask { try await $0.calendarSettings() }
            let read = try await (accounts, groups, settings)
            guard mine == listEpoch else { return true }
            self.accounts = read.0
            groupsRead = read.1
            weekStart = switch read.2.weekStart {
            case "sunday": 0
            case "monday": 1
            default: nil
            }
            // A read begun during or before a choice mustn't put back the old reminders when it returns.
            if usualAtStart == usualEpoch {
                usualReminders = read.2.reminders
                usualKept = read.2.reminders
            }
            unreachable = false
            loadFailure = nil
            return true
        } catch is CancellationError {
            return false
        } catch {
            failed(error)
            return false
        }
    }

    /// Keeps what's shown as the host has it, for as long as the task runs. `look` is how the schedule is looked at now.
    func stayCurrent(_ look: @escaping @MainActor () -> Look) async {
        while !Task.isCancelled {
            wake()
            if await load(), await self.look(look()), cursor != nil { break }
            if empty, !unreachable { break }
            try? await Task.sleep(for: .seconds(3))
        }
        while !Task.isCancelled {
            // Nothing to follow until something has been read: no account yet, perhaps.
            guard let since = cursor else {
                try? await Task.sleep(for: .seconds(5))
                if Task.isCancelled { return }
                await load()
                if !empty { await self.look(look()) }
                continue
            }
            // How a copy is getting on changes without anything in it changing, and quickly while it's first made.
            let filling = accounts?.contains(where: \.filling) == true
            do {
                let changes = try await ask { try await $0.calendarChanges(since: since, wait: filling ? 3 : 25) }
                unreachable = false
                if changes.reset || !changes.calendars.isEmpty {
                    // On from here only once what changed has been read again; otherwise it's told of again.
                    if await refresh(look()) { cursor = changes.cursor }
                    // While a copy is filling, something changes all the time.
                    try? await Task.sleep(for: .seconds(2))
                } else {
                    cursor = changes.cursor
                    await load()
                    await self.look(look())
                }
            } catch is CancellationError {
                return
            } catch {
                failed(error)
                try? await Task.sleep(for: .seconds(5))
            }
        }
    }

    /// Reads again everything that's on screen.
    @discardableResult
    func refresh(_ look: Look) async -> Bool {
        months.changed()
        revision += 1
        // What's to be reminded of may have changed too.
        PhoneReminders.shared.refresh()
        let loaded = await load()
        let read = await self.look(look)
        if types != nil { await loadLinks() }
        return loaded && read
    }

    private func failed(_ error: any Error) {
        if case .unreachable = error as? UncloudError { unreachable = true }
        if accounts == nil { loadFailure = Self.words(error) }
    }

    // MARK: Choosing

    /// A calendar's color, or whether it's shown or counts as busy: shown at once, and sent one at a time for each calendar,
    /// so the host ends with the newest.
    func choose(_ id: Int64, shown: Bool? = nil, busy: Bool? = nil, color: String? = nil) {
        let choice = Choice(shown: shown, busy: busy, color: color)
        choices[id, default: Choice()].take(choice)
        if saving[id] != nil {
            saving[id]!.take(choice)
            return
        }
        saving[id] = choice
        Task { await save(id) }
    }

    private func save(_ id: Int64) async {
        while let next = saving[id], !next.isEmpty {
            saving[id] = Choice()
            do {
                let kept = try await ask { try await $0.chooseCalendar(id, shown: next.shown, busy: next.busy, color: next.color) }
                if next.shown != nil { choseShown = true }
                // A list read before this was kept would put it back as it was.
                listEpoch += 1
                groupsRead = groupsRead?.map { group in
                    CalendarGroup(id: group.id, address: group.address, name: group.name, provider: group.provider,
                                  providerName: group.providerName, calendars: group.calendars.map { $0.id == id ? kept : $0 })
                }
            } catch is CancellationError {
            } catch {
                failure = Self.words(error)
            }
        }
        // As the host has it now.
        saving[id] = nil
        choices[id] = nil
        // One just shown has events this hasn't read: once for all of them, when several are chosen together.
        if choseShown, saving.isEmpty {
            choseShown = false
            await again()
        }
    }

    /// Reads again what's on screen, after something was done here that changes it.
    private func again() async {
        months.changed()
        await look(lastLook)
    }

    // MARK: Events

    func whole(_ id: String) async throws -> CalendarEventWhole {
        let zone = zone
        return try await ask { try await $0.calendarEvent(id, in: zone) }
    }

    func answer(_ event: CalendarEvent, _ answer: CalendarAnswer, all: Bool) async throws -> CalendarEventWhole {
        let zone = zone
        let answered = try await ask { try await $0.answerCalendarEvent(event, answer, all: all, in: zone) }
        changed()
        return answered
    }

    /// A new event in Uncloud's own calendar. The id is the form's own, the same each time it's sent, so one sent twice is made once.
    func add(_ draft: EventDraft, id: String) async throws -> CalendarEventWhole {
        let zone = zone
        let made = try await ask { try await $0.addCalendarEvent(draft.body(id: id), in: zone) }
        changed()
        return made
    }

    func change(_ id: String, _ body: EventBody) async throws -> CalendarEventWhole {
        let zone = zone
        let changed = try await ask { try await $0.changeCalendarEvent(id, body, in: zone) }
        self.changed()
        return changed
    }

    func delete(_ id: String, which: EventWhich?, version: String?) async throws {
        let zone = zone
        try await ask { try await $0.deleteCalendarEvent(id, which: which, version: version, in: zone) }
        changed()
    }

    func guestOffers(_ typed: String) async throws -> [GuestOffer] { try await ask { try await $0.guestOffers(typed) } }

    func senders() async throws -> [GuestSender] { try await ask { try await $0.guestSenders() } }

    /// How many minutes before a new event the person is reminded of it, shown at once and sent one at a time, so the host
    /// ends with the newest and what's shown is what it last kept.
    func setUsualReminders(_ reminders: [Int]) async {
        usualReminders = reminders
        usualEpoch += 1
        let mine = usualEpoch
        let previous = usualSaving
        let saving = Task {
            await previous?.value
            do {
                let kept = try await ask { try await $0.setUsualReminders(reminders) }.reminders ?? reminders
                usualKept = kept
                if mine == usualEpoch { usualReminders = kept }
            } catch is CancellationError {
            } catch {
                if mine == usualEpoch { usualReminders = usualKept }
                failure = Self.words(error)
            }
        }
        usualSaving = saving
        await saving.value
        if mine == usualEpoch { usualSaving = nil }
    }

    @ObservationIgnored private var usualSaving: Task<Void, Never>?
    @ObservationIgnored private var usualEpoch = 0
    /// What the host last said of them.
    @ObservationIgnored private var usualKept: [Int]?

    func cancel(_ booking: CalendarBooking) async throws {
        try await ask { try await $0.cancelBooking(booking.id) }
        notice = "Your meeting with \(booking.name) is cancelled."
        changed()
    }

    /// Something was done here: what's on screen is read again without waiting to be told.
    private func changed() {
        PhoneReminders.shared.refresh()
        Task {
            await again()
            if types != nil { await loadLinks() }
        }
    }

    // MARK: Booking links

    private(set) var linksFailure: String?
    /// Links being turned on or off, whose menus wait for the host.
    private(set) var turning: Set<String> = []
    @ObservationIgnored private var linksEpoch = 0

    func loadLinks() async {
        linksEpoch += 1
        let mine = linksEpoch
        do {
            async let name = ask { try await $0.bookingName() }
            async let types = ask { try await $0.meetingTypes() }
            async let bookings = ask { try await $0.bookings() }
            let read = try await (name, types, bookings)
            guard mine == linksEpoch else { return }
            (self.name, self.types, self.bookings) = read
            linksFailure = nil
        } catch is CancellationError {
        } catch {
            if types == nil { linksFailure = Self.words(error) }
        }
    }

    func turn(_ type: MeetingType, on: Bool) async {
        guard turning.insert(type.id).inserted else { return }
        defer { turning.remove(type.id) }
        do {
            let kept = try await ask { try await $0.turnMeetingType(type.id, on: on) }
            linksEpoch += 1
            types = types?.map { $0.id == kept.id ? kept : $0 }
        } catch is CancellationError {
        } catch {
            failure = Self.words(error)
        }
    }

    // MARK: Accounts

    func providers() async throws -> [CalendarProvider] {
        try await ask { try await $0.calendarProviders() }
    }

    /// Connects an account, or connects one again (`again`), which has had what becomes of its events said already.
    func connect(_ connection: CalendarConnection, again: Bool = false) async throws -> CalendarAccount {
        let account = try await ask { try await $0.connectCalendar(connection) }
        await connected(account, again: again)
        return account
    }

    func startGoogle() async throws -> CalendarSignIn {
        try await ask { try await $0.startGoogleCalendar() }
    }

    func finishGoogle(_ started: CalendarSignIn, address: URL, again: Bool = false) async throws -> CalendarAccount {
        let account = try await ask { try await $0.finishGoogleCalendar(address: address.absoluteString, state: started.state) }
        await connected(account, again: again)
        return account
    }

    private func connected(_ account: CalendarAccount, again: Bool) async {
        months.changed()
        await load()
        // What becomes of its events is asked next, of a host that keeps them; otherwise it's said to be connected.
        if !again, account.keeping != nil {
            keeping = accounts?.first { $0.id == account.id } ?? account
        } else {
            notice = "\(account.title(calendars(of: account.id))) is connected."
        }
    }

    /// What becomes of an account's events: added to Uncloud's own calendar or not, and past ones deleted at the provider.
    @discardableResult
    func keep(_ account: CalendarAccount, adding: Bool? = nil, deleting: CalendarDeleting? = nil, lose: Bool = false) async throws -> CalendarAccount {
        let kept = try await ask { try await $0.keepCalendarAccount(account.id, adding: adding, deleting: deleting, lose: lose) }
        listEpoch += 1
        accounts = accounts?.map { $0.id == kept.id ? kept : $0 }
        return kept
    }

    /// How many past events deleting would delete now.
    func past(_ account: CalendarAccount, deleting: CalendarDeleting) async throws -> Int64 {
        try await ask { try await $0.pastCalendarEvents(account.id, deleting: deleting) }
    }

    func disconnect(_ account: CalendarAccount) async throws {
        try await ask { try await $0.disconnectCalendar(account.id) }
        accounts?.removeAll { $0.id == account.id }
        months.clear()
        placed = []
        await load()
    }

    // MARK: Asking

    /// Asks the host something as the person signed in. If their session has ended, that brings sign-in back.
    private func ask<Value: Sendable>(_ work: @Sendable (UncloudClient) async throws -> Value) async throws -> Value {
        do {
            return try await work(client)
        } catch UncloudError.signedOut(let message) {
            signedOut(message)
            throw CancellationError()
        }
    }

    static func words(_ error: any Error) -> String { error.localizedDescription }
}

/// The colors a calendar can have, as the web app draws them: blocks that white words read on, light or dark.
enum CalendarColors {
    /// In the order they're set out to choose from: round the colors, so ones alike are side by side to tell apart.
    static let all: [(name: String, color: Color)] = [
        ("red", hex(0xD01F26)), ("orange", hex(0xB63C0C)), ("amber", hex(0x8F5600)), ("brown", hex(0x6D4534)),
        ("olive", hex(0x66700A)), ("green", hex(0x237033)), ("teal", hex(0x0A6F80)), ("slate", hex(0x596371)),
        ("sky", hex(0x0277BD)), ("blue", hex(0x1D5FCC)), ("indigo", hex(0x4A3FC4)), ("lavender", hex(0x7A63C7)),
        ("purple", hex(0x9233A9)), ("magenta", hex(0xC2188F)), ("pink", hex(0xB02053)), ("plum", hex(0x6E2A56)),
    ]

    /// A color from a newer host that isn't among them is drawn as slate.
    static func color(_ name: String?) -> Color {
        all.first { $0.name == name }?.color ?? hex(0x596371)
    }

    private static func hex(_ value: UInt32) -> Color {
        Color(red: Double(value >> 16 & 0xFF) / 255, green: Double(value >> 8 & 0xFF) / 255, blue: Double(value & 0xFF) / 255)
    }
}

extension EnvironmentValues {
    /// The calendar, for Settings' account pages, which are there for people who have mail and no calendar too.
    @Entry var calendars: CalendarModel?
}
