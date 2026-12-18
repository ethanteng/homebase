import BackgroundTasks
import os
import SwiftUI
import UIKit
import UncloudKit
import UserNotifications

/// Reminders of events of the person's own calendar, said by iOS on this iPhone (docs/calendar.md, Reminders), as the user
/// chose: the event's name, when it is and where, on the lock screen. They're made here from what the host says is coming
/// over the next week, so nothing about them goes through the relay: the system says each at its time, the app closed or
/// not. The app asks the host again whenever it comes to the front, when something in the calendar changes while it's
/// open, and when iOS lets it look in the background. One opened or cleared here has been seen everywhere.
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

    /// Whether they're wanted on this iPhone: on until turned off in the Settings tab.
    private(set) var wanted: Bool
    /// One was tapped: its event opens in Calendar, and this goes back to nil.
    var opened: String?

    @ObservationIgnored private var client: UncloudClient?
    @ObservationIgnored private var working: Task<Void, Never>?
    /// While the app is open, a look now and then, for what's been made or changed elsewhere without Calendar on screen.
    @ObservationIgnored private var ticking: Task<Void, Never>?
    private static let every = Duration.seconds(10 * 60)
    @ObservationIgnored private let defaults: UserDefaults
    private static let wantedKey = "reminders.notifications"
    /// Each one this phone has had iOS say, by its key, with when it was for: one that's gone from iOS since was opened or
    /// cleared here, and isn't said again.
    private static let madeKey = "reminders.made"

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        wanted = defaults.object(forKey: Self.wantedKey) as? Bool ?? true
    }

    /// Signed in with Calendar on: they're made, and made again each time the app comes to the front.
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

    /// Signed out, or Calendar turned off: nothing more is said of the person's events here, once whatever's being made has
    /// stopped.
    func end() {
        client = nil
        opened = nil
        ticking?.cancel()
        ticking = nil
        let previous = working
        previous?.cancel()
        working = Task {
            await previous?.value
            await Self.clear(keeping: [])
            self.defaults.removeObject(forKey: Self.madeKey)
        }
    }

    /// Turned on or off in the Settings tab.
    func want(_ on: Bool) {
        wanted = on
        defaults.set(on, forKey: Self.wantedKey)
        if on { Task { await askFirstTime() } }
        refresh()
    }

    /// The first time something with a reminder is saved here, iOS asks whether the app may say it, unless it has already.
    func askFirstTime() async {
        guard wanted else { return }
        let center = UNUserNotificationCenter.current()
        if await center.notificationSettings().authorizationStatus == .notDetermined {
            _ = try? await center.requestAuthorization(options: [.alert, .sound])
        }
        refresh()
    }

    /// Asks the host what's coming and has iOS say it, one look at a time: a later one waits for the one before.
    func refresh() {
        let previous = working
        working = Task {
            await previous?.value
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
        let due: CalendarRemindersDue
        do {
            due = try await client.calendarReminders(days: Self.days, in: zone)
        } catch UncloudError.signedOut, UncloudError.refused(status: 403, message: _) {
            // The host has refused access to these events: their names and places must no longer be shown here.
            guard isStill(client) else { return }
            opened = nil
            await Self.clear(keeping: [])
            defaults.removeObject(forKey: Self.madeKey)
            return
        } catch {
            // The host out of reach: what iOS has stays as it is, which is the point of their being on the phone.
            return
        }
        guard isStill(client) else { return }
        let now = Date()
        // The last of an event's that's come, and what's still to come, soonest first.
        var shown: [String: CalendarReminder] = [:]
        var coming: [CalendarReminder] = []
        for reminder in due.reminders {
            guard let at = reminder.date else { continue }
            if at > now {
                coming.append(reminder)
            } else if (shown[reminder.event.id]?.date ?? .distantPast) < at {
                shown[reminder.event.id] = reminder
            }
        }
        let delivered = Set(await center.deliveredNotifications().map(\.request.identifier))
        let pending = Set(await center.pendingNotificationRequests().map(\.identifier))
        var made = defaults.dictionary(forKey: Self.madeKey) as? [String: Double] ?? [:]
        var wanted: [CalendarReminder] = []
        for reminder in Array(coming.prefix(Self.most)) + shown.values {
            // Said here, and gone from iOS since, neither shown nor waiting: opened or cleared, here. The host is told again in
            // case it didn't hear.
            let id = Self.id(reminder)
            if reminder.date.map({ $0 <= now }) == true, made[reminder.key] != nil, !delivered.contains(id), !pending.contains(id) {
                try? await client.sawCalendarReminder(reminder, in: zone)
                continue
            }
            wanted.append(reminder)
        }
        guard isStill(client) else { return }
        // What iOS no longer waits to say hasn't been said here.
        for key in await Self.clear(keeping: Set(wanted.map(\.key))) { made[key] = nil }
        for reminder in wanted {
            guard isStill(client) else { return }
            let id = Self.id(reminder)
            // Said already: it stays as it was said. One waiting is put again, as it's called now and where it is now, but for
            // one about to be said, which is left to be.
            if delivered.contains(id) { continue }
            if pending.contains(id), let at = reminder.date, at.timeIntervalSinceNow < 60 { continue }
            let content = UNMutableNotificationContent()
            content.title = reminder.event.title ?? "No title"
            content.body = [reminder.coming(in: zone), reminder.place].compactMap(\.self).joined(separator: "\n")
            content.sound = .default
            content.threadIdentifier = Self.thread
            content.categoryIdentifier = Self.category
            // What the host is told was seen, and the event to open.
            content.userInfo = ["event": reminder.event.id, "at": reminder.at]
            let trigger: UNNotificationTrigger? = reminder.date.flatMap { at in
                guard at > Date() else { return nil }
                var calendar = Calendar(identifier: .gregorian)
                calendar.timeZone = TimeZone(secondsFromGMT: 0)!
                var parts = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: at)
                parts.timeZone = calendar.timeZone
                return UNCalendarNotificationTrigger(dateMatching: parts, repeats: false)
            }
            do {
                try await center.add(UNNotificationRequest(identifier: id, content: content, trigger: trigger))
                made[reminder.key] = reminder.date?.timeIntervalSince1970 ?? now.timeIntervalSince1970
            } catch {
                // A reminder iOS didn't accept hasn't been seen. Try making it again on the next refresh.
            }
        }
        // Kept for two days after each was for, by when the host has stopped telling of it.
        made = made.filter { $0.value > now.addingTimeInterval(-2 * 86_400).timeIntervalSince1970 }
        defaults.set(made, forKey: Self.madeKey)
    }

    /// Whether it's still that sign-in it's being made for.
    private func isStill(_ client: UncloudClient) -> Bool {
        !Task.isCancelled && self.client?.address == client.address && self.client?.token == client.token
    }

    /// Takes away what iOS is waiting to say, or has said, that isn't to be any more: moved, deleted, seen elsewhere, or over.
    /// Says which of those that were waiting it took away.
    @discardableResult
    private static func clear(keeping: Set<String>) async -> [String] {
        let center = UNUserNotificationCenter.current()
        let mine = { (request: UNNotificationRequest) in request.content.threadIdentifier == thread && !keeping.contains(key(request.identifier)) }
        let waiting = await center.pendingNotificationRequests().filter(mine).map(\.identifier)
        center.removePendingNotificationRequests(withIdentifiers: waiting)
        center.removeDeliveredNotifications(withIdentifiers: await center.deliveredNotifications().map(\.request).filter(mine).map(\.identifier))
        return waiting.map(key)
    }

    private static func id(_ reminder: CalendarReminder) -> String { "reminder " + reminder.key }
    private static func key(_ id: String) -> String { String(id.dropFirst("reminder ".count)) }

    /// One was opened, or cleared: it's been seen, here and everywhere else; opened, its event opens in Calendar. Not heard by
    /// the host now, as when the app has only just started, it's told the next time they're made.
    func answered(event: String, at: String, opened: Bool) async {
        if opened { self.opened = event }
        guard let client else { return }
        try? await client.sawCalendarReminder(event: event, at: at, in: .current)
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
