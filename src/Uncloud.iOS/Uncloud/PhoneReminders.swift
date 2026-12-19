import BackgroundTasks
import os
import SwiftUI
import UIKit
import UncloudKit
import UserNotifications

/// Reminders of events of the person's own calendar (docs/calendar.md, Reminders) and of their to-dos with a time
/// (docs/notes.md, Reminders), said by iOS on this iPhone: an event's name, when it is and where, or a to-do and its list,
/// on the lock screen. They're made here from what the host says is coming over the next week, so nothing about them goes
/// through the relay: the system says each at its time, the app closed or not. The app asks the host again whenever it
/// comes to the front, when something changes while it's open, when the host has it woken because something has, and when
/// iOS lets it look in the background. One opened or cleared here has been seen everywhere.
@MainActor
@Observable
final class PhoneReminders {
    static let shared = PhoneReminders()

    /// What iOS's own reminders are kept under, and the thread they're in.
    nonisolated static let thread = "reminder"
    nonisolated static let category = "reminder"
    /// What iOS is asked to do now and then, to keep them current while the app isn't opened.
    nonisolated static let refreshTask = "life.uncloud.ios.reminders"

    /// How far ahead they're made: as far as the host gives them, less a day so the furthest is never half a day's.
    private static let days = 7
    /// The most iOS keeps waiting for one app is 64; some room is left for anything else.
    private static let most = 56

    enum Kind {
        case event, todo
    }

    /// What one is of, which iOS keeps with it: what the host is told has been seen, and what a tap opens.
    enum Of: Sendable {
        case event(id: String, at: String)
        case todo(id: String, day: String, time: String)

        init?(_ kept: [AnyHashable: Any]) {
            if let event = kept["event"] as? String, let at = kept["at"] as? String {
                self = .event(id: event, at: at)
            } else if let todo = kept["todo"] as? String, let day = kept["day"] as? String, let time = kept["time"] as? String {
                self = .todo(id: todo, day: day, time: time)
            } else {
                return nil
            }
        }

        var kind: Kind {
            switch self {
            case .event: .event
            case .todo: .todo
            }
        }

        var kept: [String: String] {
            switch self {
            case .event(let id, let at): ["event": id, "at": at]
            case .todo(let id, let day, let time): ["todo": id, "day": day, "time": time]
            }
        }
    }

    /// One to be said, whatever it's of.
    private struct Reminder {
        let key: String
        let of: Of
        let date: Date
        let title: String
        let body: String
        /// When, for iOS to say it at: a moment, or for a to-do a time on the phone's clock, wherever it is by then.
        let at: DateComponents
    }

    /// Whether they're wanted on this iPhone: on until turned off in the Settings tab.
    var wanted: Bool { PhoneNotifications.reminders.wanted }
    /// One of an event was tapped: it opens in Calendar, and this goes back to nil.
    var opened: String?
    /// One of a to-do was tapped: To-Dos shows, and this goes back.
    var openedTodo = false

    @ObservationIgnored private var client: UncloudClient?
    @ObservationIgnored private var working: Task<Void, Never>?
    /// While the app is open, a look now and then, for what's been made or changed elsewhere without Calendar on screen.
    @ObservationIgnored private var ticking: Task<Void, Never>?
    private static let every = Duration.seconds(10 * 60)
    @ObservationIgnored private let defaults: UserDefaults
    /// Each one this phone has had iOS say, by its key, with when it was for: one that's gone from iOS since was opened or
    /// cleared here, and isn't said again.
    private static let madeKey = "reminders.made"

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
    }

    /// Signed in: they're made, and made again each time the app comes to the front.
    func begin(_ client: UncloudClient) {
        self.client = client
        refresh()
        ticking?.cancel()
        ticking = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: Self.every)
                if Task.isCancelled { return }
                self?.refresh()
            }
        }
    }

    /// Signed out: nothing more is said of the person's here, once whatever's being made has stopped.
    func end() {
        client = nil
        opened = nil
        openedTodo = false
        ticking?.cancel()
        ticking = nil
        let previous = working
        previous?.cancel()
        working = Task {
            await previous?.finish()
            await Self.clear(keeping: [])
            self.defaults.removeObject(forKey: Self.madeKey)
        }
    }

    /// Turned on or off in the Settings tab.
    func want(_ on: Bool) {
        // Which asks iOS the first time, and tells the host whether to wake this phone for them.
        PhoneNotifications.reminders.want(on)
        refresh()
    }

    /// The first time something with a reminder is saved here, iOS asks whether the app may say it, unless it has already.
    func askFirstTime() async {
        guard wanted else { return }
        let center = UNUserNotificationCenter.current()
        if await center.notificationSettings().authorizationStatus == .notDetermined {
            _ = try? await center.requestAuthorization(options: PhoneNotifications.everything)
            // Allowed now, the host can be told of this phone, for these and for whatever else is wanted on it.
            if let client {
                await PhoneNotifications.reminders.begin(client)
                for other in [PhoneNotifications.mail, .chat, .calendar] { await other.beginAgain() }
            }
        }
        refresh()
    }

    /// Asks the host what's coming and has iOS say it, one look at a time: a later one waits for the one before.
    func refresh() {
        let previous = working
        working = Task {
            await previous?.finish()
            await make()
        }
    }

    /// Waits for what's being made now, as iOS's background look does.
    func settle() async {
        await working?.value
    }

    /// Stops what's being made, as when iOS's time for a look in the background runs out.
    func stop() {
        working?.cancel()
    }

    private func make() async {
        let center = UNUserNotificationCenter.current()
        // Turned off: none, and nothing's been said here. Not signed in yet, as the app has just started: what iOS has stays as it is.
        guard wanted else {
            await Self.clear(keeping: [])
            return defaults.removeObject(forKey: Self.madeKey)
        }
        guard let client, !Task.isCancelled else { return }
        let status = await center.notificationSettings().authorizationStatus
        // Not allowed: whatever iOS had waiting went unsaid, so none of it has been seen here.
        guard status == .authorized || status == .provisional || status == .ephemeral else { return defaults.removeObject(forKey: Self.madeKey) }
        let zone = TimeZone.current
        let now = Date()
        // Each on its own: one that can't be read just now takes nothing from the other, and what iOS has of it stays as it
        // is, which is the point of their being on the phone.
        var due: [Reminder] = []
        var unread: Set<Kind> = []
        do {
            for (kind, read) in [(Kind.event, events), (Kind.todo, todos)] {
                do {
                    due += try await read(client, zone, now)
                } catch UncloudError.signedOut(let message) {
                    throw UncloudError.signedOut(message)
                } catch {
                    unread.insert(kind)
                }
            }
        } catch {
            // The host has refused access to these: their names and places must no longer be shown here.
            guard isStill(client) else { return }
            opened = nil
            await Self.clear(keeping: [])
            defaults.removeObject(forKey: Self.madeKey)
            return
        }
        guard isStill(client), unread.count < 2 else { return }
        let coming = due.filter { $0.date > now }.sorted { $0.date < $1.date }
        let shown = due.filter { $0.date <= now }
        let delivered = Set(await center.deliveredNotifications().map(\.request.identifier))
        let waiting = await center.pendingNotificationRequests()
        let pending = Set(waiting.map(\.identifier))
        // Those of a kind that couldn't be read stay where they are, and take up some of the room there is.
        let staying = waiting.filter { request in
            request.content.threadIdentifier == Self.thread && Of(request.content.userInfo).map { unread.contains($0.kind) } ?? false
        }.count
        var made = defaults.dictionary(forKey: Self.madeKey) as? [String: Double] ?? [:]
        var wanted: [Reminder] = []
        for reminder in Array(coming.prefix(max(0, Self.most - staying))) + shown {
            // Said here, and gone from iOS since, neither shown nor waiting: opened or cleared, here. The host is told again in
            // case it didn't hear.
            let id = Self.id(reminder)
            if reminder.date <= now, made[reminder.key] != nil, !delivered.contains(id), !pending.contains(id) {
                try? await Self.saw(reminder.of, client)
                continue
            }
            wanted.append(reminder)
        }
        guard isStill(client) else { return }
        // What iOS no longer waits to say hasn't been said here.
        for key in await Self.clear(keeping: Set(wanted.map(\.key)), and: unread) { made[key] = nil }
        for reminder in wanted {
            guard isStill(client) else { return }
            let id = Self.id(reminder)
            // Said already: it stays as it was said. One waiting is put again, as it's called now and where it is now, but for
            // one about to be said, which is left to be.
            if delivered.contains(id) { continue }
            if pending.contains(id), reminder.date.timeIntervalSinceNow < 60 { continue }
            let content = UNMutableNotificationContent()
            content.title = reminder.title
            content.body = reminder.body
            content.sound = .default
            content.threadIdentifier = Self.thread
            content.categoryIdentifier = Self.category
            // What the host is told was seen, and what to open.
            content.userInfo = reminder.of.kept
            let trigger = reminder.date > Date() ? UNCalendarNotificationTrigger(dateMatching: reminder.at, repeats: false) : nil
            do {
                try await center.add(UNNotificationRequest(identifier: id, content: content, trigger: trigger))
                made[reminder.key] = reminder.date.timeIntervalSince1970
            } catch {
                // A reminder iOS didn't accept hasn't been seen. Try making it again on the next refresh.
            }
        }
        // Kept for two days after each was for, by when the host has stopped telling of it.
        made = made.filter { $0.value > now.addingTimeInterval(-2 * 86_400).timeIntervalSince1970 }
        defaults.set(made, forKey: Self.madeKey)
    }

    /// Those of the person's events: what's still to come, and the last of each event's that has.
    private func events(_ client: UncloudClient, _ zone: TimeZone, _ now: Date) async throws -> [Reminder] {
        let due: CalendarRemindersDue
        do {
            due = try await client.calendarReminders(days: Self.days, in: zone)
        } catch UncloudError.refused(status: 403, message: _) {
            // They haven't Calendar, or haven't any more: no events are anything to say here. Asked all the same, since it
            // can have been turned on since the app was last open.
            opened = nil
            return []
        } catch UncloudError.refused(status: 404, message: _) {
            // An Uncloud from before events had any.
            return []
        }
        // Counted as the phone's own calendar counts, which is how iOS reads it: in a Buddhist one, 2026 went by long ago.
        var utc = Calendar.current
        utc.timeZone = TimeZone(secondsFromGMT: 0)!
        var last: [String: Date] = [:]
        for reminder in due.reminders {
            if let at = reminder.date, at <= now { last[reminder.event.id] = max(at, last[reminder.event.id] ?? at) }
        }
        return due.reminders.compactMap { reminder in
            guard let at = reminder.date, at > now || at == last[reminder.event.id] else { return nil }
            var parts = utc.dateComponents([.era, .year, .month, .day, .hour, .minute, .second], from: at)
            parts.timeZone = utc.timeZone
            return Reminder(key: reminder.key, of: .event(id: reminder.event.id, at: reminder.at), date: at,
                            title: reminder.event.title ?? "No title",
                            body: [reminder.coming(in: zone), reminder.place].compactMap(\.self).joined(separator: "\n"), at: parts)
        }
    }

    /// Those of their to-dos with a time.
    private func todos(_ client: UncloudClient, _ zone: TimeZone, _ now: Date) async throws -> [Reminder] {
        let due: TodoRemindersDue
        do {
            due = try await client.todoReminders(days: Self.days, in: zone)
        } catch UncloudError.refused(status: 404, message: _) {
            // An Uncloud from before to-dos had any.
            return []
        }
        return due.reminders.compactMap { reminder in
            guard let at = reminder.date, let clock = reminder.clock(), let day = reminder.todo.day, let time = reminder.todo.time else { return nil }
            // Said late, as when it was made somewhere else just before, it says when it was for.
            let late = now.timeIntervalSince(at) >= 60 ? at.formatted(date: .omitted, time: .shortened) : nil
            return Reminder(key: reminder.key, of: .todo(id: reminder.todo.id, day: day.description, time: time), date: at,
                            title: reminder.todo.text, body: [late, reminder.place].compactMap(\.self).joined(separator: "\n"), at: clock)
        }
    }

    private static func saw(_ of: Of, _ client: UncloudClient) async throws {
        switch of {
        case .event(let id, let at): try await client.sawCalendarReminder(event: id, at: at, in: .current)
        case .todo(let id, let day, let time): try await client.sawTodoReminder(id: id, day: day, time: time)
        }
    }

    /// Whether it's still that sign-in it's being made for.
    private func isStill(_ client: UncloudClient) -> Bool {
        !Task.isCancelled && self.client?.address == client.address && self.client?.token == client.token
    }

    /// Takes away what iOS is waiting to say, or has said, that isn't to be any more: moved, deleted, seen elsewhere, or over.
    /// Says which of those that were waiting it took away.
    /// - Parameter kinds: Those that couldn't be read just now, all of which stay.
    @discardableResult
    private static func clear(keeping: Set<String>, and kinds: Set<Kind> = []) async -> [String] {
        let center = UNUserNotificationCenter.current()
        let mine = { (request: UNNotificationRequest) in
            request.content.threadIdentifier == thread && !keeping.contains(key(request.identifier))
                && !(Of(request.content.userInfo).map { kinds.contains($0.kind) } ?? false)
        }
        let waiting = await center.pendingNotificationRequests().filter(mine).map(\.identifier)
        center.removePendingNotificationRequests(withIdentifiers: waiting)
        center.removeDeliveredNotifications(withIdentifiers: await center.deliveredNotifications().map(\.request).filter(mine).map(\.identifier))
        return waiting.map(key)
    }

    private static func id(_ reminder: Reminder) -> String { "reminder " + reminder.key }
    private static func key(_ id: String) -> String { String(id.dropFirst("reminder ".count)) }

    /// One was opened, or cleared: it's been seen, here and everywhere else; opened, its event opens in Calendar, or To-Dos
    /// shows. Not heard by the host now, as when the app has only just started, it's told the next time they're made.
    func answered(_ of: Of, opened: Bool) async {
        if opened {
            switch of {
            case .event(let id, _): self.opened = id
            case .todo: openedTodo = true
            }
        }
        guard let client else { return }
        try? await Self.saw(of, client)
    }

    // MARK: In the background

    /// Has iOS look again now and then while the app isn't opened, for what's been made or changed elsewhere. iOS starts it
    /// on the main queue, as it's asked to, and it says once that it's done, or that its time ran out.
    nonisolated static func registerBackground() {
        BGTaskScheduler.shared.register(forTaskWithIdentifier: refreshTask, using: .main) { task in
            let finished = OSAllocatedUnfairLock(initialState: false)
            nonisolated(unsafe) let task = task
            let finish = { @Sendable (success: Bool) in
                if finished.withLock({ done in defer { done = true }; return !done }) { task.setTaskCompleted(success: success) }
            }
            let work = Task { @MainActor in
                scheduleBackground()
                shared.refresh()
                await shared.settle()
                finish(true)
            }
            task.expirationHandler = { @Sendable in
                work.cancel()
                Task { @MainActor in shared.stop() }
                finish(false)
            }
        }
    }

    nonisolated static func scheduleBackground() {
        let request = BGAppRefreshTaskRequest(identifier: refreshTask)
        request.earliestBeginDate = Date(timeIntervalSinceNow: 60 * 60)
        try? BGTaskScheduler.shared.submit(request)
    }
}
