import SwiftUI
import UIKit
import UncloudKit
import UserNotifications

/// Notifications on this iPhone, of new mail (docs/mail.md, Notifications), of new messages in Chat (docs/chat.md,
/// Notifications), of times booked with the person (docs/calendar.md, The iPhone app) and of somebody at a room of theirs
/// (docs/calls.md, The iPhone app), each with its own switch in the Settings tab. Reminders have one too, though the phone makes those itself (PhoneReminders): what the host has the relay
/// send for them shows nothing, and only has the app look again at what's coming. iOS asks the person the first time Mail, Chat or Calendar opens. The push address Apple then gives the app
/// is registered with the host for this sign-in, once for each that's wanted, and the host has the relay at uncloud.life
/// tell the phone. Every notification says "New mail", "New message", "New booking" or "Somebody is at your room", and
/// tapping one opens Mail's Inbox, Chat, what's been booked, or Calls.
@MainActor
@Observable
final class PhoneNotifications {
    enum Kind: String {
        case mail, chat, calendar, calls, reminders
    }

    static let mail = PhoneNotifications(.mail)
    static let chat = PhoneNotifications(.chat)
    static let calendar = PhoneNotifications(.calendar)
    static let calls = PhoneNotifications(.calls)
    static let reminders = PhoneNotifications(.reminders)

    let kind: Kind
    /// What iOS lets the app do, as last asked.
    private(set) var permission: UNAuthorizationStatus = .notDetermined
    /// Whether they're wanted on this iPhone: on until turned off in the Settings tab.
    private(set) var wanted: Bool
    /// One was tapped: its tab shows (Mail's Inbox, or Chat), and sets this back.
    var opened = false
    /// Whether its tab is on screen, where a notification would say only what's being shown.
    var shown = false

    /// Signed in, with mail on: where the push address is registered.
    @ObservationIgnored private var client: UncloudClient?
    /// The push address Apple gave the app, once it has.
    @ObservationIgnored private var token: String?
    /// What was last registered, and with which sign-in, so it's said once and not each time the app comes to the front.
    @ObservationIgnored private var registered: String?
    /// The sign-in the host was last told to stop telling this phone, because they're turned off for Uncloud in
    /// Settings, so it's told once and not each time the app comes to the front.
    @ObservationIgnored private var forgotten: String?
    /// Registrations and removals, one at a time, in the order they were asked for.
    @ObservationIgnored private var hostSync: Task<Void, Never>?
    @ObservationIgnored private let defaults: UserDefaults

    /// What each is kept under, and the thread the relay puts its notifications in, which says which was tapped.
    private var name: String { kind.rawValue }
    private var wantedKey: String { "\(name).notifications" }
    private var forgettingKey: String { "\(name).notifications.forgetting" }

    /// Turned off while the host couldn't be told, so it still tells this phone: it's told again each time the app
    /// comes to the front until it has heard.
    private var forgetting: Bool {
        get { defaults.bool(forKey: forgettingKey) }
        set { defaults.set(newValue, forKey: forgettingKey) }
    }

    init(_ kind: Kind, defaults: UserDefaults = .standard) {
        self.kind = kind
        self.defaults = defaults
        wanted = defaults.object(forKey: "\(kind.rawValue).notifications") as? Bool ?? true
    }

    /// Whether iOS shows them.
    var allowed: Bool { permission == .authorized || permission == .provisional || permission == .ephemeral }

    /// Whether Apple reaches this build through its sandbox: anything run from Xcode, in whatever configuration, and the
    /// simulator. TestFlight and the App Store are production. Read from the profile the app was signed with, which
    /// only a build installed from Xcode, or an ad hoc one, carries.
    static let sandbox: Bool = {
        #if targetEnvironment(simulator)
        return true
        #else
        guard let url = Bundle.main.url(forResource: "embedded", withExtension: "mobileprovision"),
              let profile = try? Data(contentsOf: url)
        else { return false }
        return UncloudClient.pushSandbox(profile: profile) ?? false
        #endif
    }()

    /// Signed in, with mail or Chat on for the person. Asked each time the app comes to the front: what iOS allows is read
    /// again, and Apple asked for the push address, which it can change, if they're wanted and allowed. A registration
    /// the host didn't hear, or a removal it didn't, is said again.
    func begin(_ client: UncloudClient) async {
        if self.client?.address != client.address || self.client?.token != client.token {
            registered = nil
            forgotten = nil
        }
        self.client = client
        permission = await Self.currentPermission()
        if wanted, allowed {
            await Self.askForBadge()
            UIApplication.shared.registerForRemoteNotifications()
        }
        // Wanted and asked about: registered if iOS shows them, forgotten if it doesn't. Turned off: forgotten.
        if (wanted && permission != .notDetermined) || (!wanted && forgetting) { enqueueHostSync() }
    }

    /// iOS has just been asked by something else, whose answer is for this too.
    func beginAgain() async {
        if let client { await begin(client) }
    }

    /// Reads again what iOS lets the app do, which the person can change in Settings at any time.
    func readPermission() async {
        permission = await Self.currentPermission()
    }

    /// Signed out, or mail or Chat turned off for the person. The host forgets this phone with the sign-in.
    func end() {
        client = nil
        registered = nil
        opened = false
    }

    /// Mail or Chat has opened: iOS asks the person, the first time, whether the app may tell them of what's new.
    func askFirstTime() async {
        permission = await Self.currentPermission()
        guard wanted, permission == .notDetermined else { return }
        let granted = await Self.askPermission()
        permission = await Self.currentPermission()
        if granted { UIApplication.shared.registerForRemoteNotifications() }
    }

    /// Turned on or off in the Settings tab. The switch moves at once. Off, the host is told to stop, now or the next time
    /// the app comes to the front if it can't be reached.
    func want(_ on: Bool) {
        wanted = on
        defaults.set(on, forKey: wantedKey)
        if on {
            // Registering again takes the place of whatever the host still has.
            forgetting = false
        } else {
            registered = nil
            // Until the host has heard, including if the app is closed before it can be told.
            forgetting = true
        }
        Task { await finishWanting() }
    }

    /// Asks iOS the first time they're turned on, then tells the host what the switch says.
    private func finishWanting() async {
        if wanted {
            await askFirstTime()
            if wanted, allowed { UIApplication.shared.registerForRemoteNotifications() }
        }
        enqueueHostSync()
    }

    /// The push address Apple gave the app on this phone, given again each time it's asked for.
    func received(_ deviceToken: Data) {
        token = UncloudClient.pushAddress(deviceToken)
        enqueueHostSync()
    }

    /// Tells the host what the switch says, after any tell already on its way. One already on its way can't leave
    /// the host telling this phone after they're turned off, or silent after they're turned back on: the next tell
    /// runs only once that one has finished, and does what the switch says then.
    private func enqueueHostSync() {
        let awake = Awake("Sync notifications")
        let previous = hostSync
        hostSync = Task {
            defer { awake.end() }
            await previous?.value
            await applyHost()
        }
    }

    private func applyHost() async {
        if wanted && permission == .notDetermined {
            // Not asked yet, so nothing's registered.
            return
        }
        if wanted && allowed {
            guard let client, let token else { return }
            let key = "\(client.address) \(client.token ?? "") \(token)"
            guard registered != key else { return }
            do {
                switch kind {
                case .mail: try await client.registerMailDevice(token: token, sandbox: Self.sandbox)
                case .chat: try await client.registerChatDevice(token: token, sandbox: Self.sandbox)
                case .calendar: try await client.registerCalendarDevice(token: token, sandbox: Self.sandbox)
                case .calls: try await client.registerCallDevice(token: token, sandbox: Self.sandbox)
                case .reminders: try await client.registerReminderDevice(token: token, sandbox: Self.sandbox)
                }
                // Turned off, signed out, or given a new address while this was being said, so it isn't remembered
                // as told. The tell already queued for that change is what the switch says now.
                guard wanted, self.client?.address == client.address, self.client?.token == client.token,
                      self.token == token else { return }
                registered = key
                forgotten = nil
                forgetting = false
                // The number is of what this phone's told of, which is one thing more.
                PhoneBadge.shared.refresh()
            } catch {
                // Said again the next time the app comes to the front.
            }
        } else {
            // Turned off here, or for Uncloud in Settings, where iOS would only drop them: the host stops telling it.
            registered = nil
            guard let client else {
                if !wanted { forgetting = true }
                return
            }
            let session = "\(client.address) \(client.token ?? "")"
            guard forgetting || forgotten != session else { return }
            do {
                switch kind {
                case .mail: try await client.forgetMailDevice()
                case .chat: try await client.forgetChatDevice()
                case .calendar: try await client.forgetCalendarDevice()
                case .calls: try await client.forgetCallDevice()
                case .reminders: try await client.forgetReminderDevice()
                }
                PhoneBadge.shared.refresh()
                // Turned back on, or allowed again, while the host was being told to stop: the next one registers.
                guard !(wanted && allowed) else { return }
                forgotten = session
                if !wanted { forgetting = false }
            } catch {
                if !wanted { forgetting = true }
            }
        }
    }

    /// Which a notification is, by the thread the relay put it in: "chat", "calendar", "calls", or else mail, as every one was once.
    static func of(thread: String) -> PhoneNotifications {
        switch thread {
        case "chat": chat
        case "calendar": calendar
        case "calls": calls
        default: mail
        }
    }

    /// One was tapped.
    func tapped() {
        opened = true
    }

    /// How a notification shows while the app is in front: not at all over its own tab, which shows what's new itself,
    /// nor once they're turned off and the host hasn't heard yet.
    var presentation: UNNotificationPresentationOptions {
        shown || !wanted ? [] : [.banner, .list, .sound, .badge]
    }

    private nonisolated static func currentPermission() async -> UNAuthorizationStatus {
        await UNUserNotificationCenter.current().notificationSettings().authorizationStatus
    }

    private nonisolated static func askPermission() async -> Bool {
        (try? await UNUserNotificationCenter.current().requestAuthorization(options: everything)) ?? false
    }

    /// What iOS is asked for, whoever asks first.
    nonisolated static var everything: UNAuthorizationOptions { [.alert, .sound, .badge] }

    /// Somebody who said yes before there was a number on the icon was never asked for it. iOS adds it without asking them.
    private nonisolated static func askForBadge() async {
        guard await UNUserNotificationCenter.current().notificationSettings().badgeSetting == .notSupported else { return }
        _ = await askPermission()
    }
}

/// What iOS asks about a notification: whether to show it while the app is in front, and what a tap does.
final class NotificationDelegate: NSObject, UNUserNotificationCenterDelegate, Sendable {
    static let shared = NotificationDelegate()

    func userNotificationCenter(_ center: UNUserNotificationCenter,
                                willPresent notification: UNNotification) async -> UNNotificationPresentationOptions {
        // A reminder is said wherever the app is: nothing in it shows one.
        if notification.request.content.threadIdentifier == PhoneReminders.thread { return [.banner, .list, .sound] }
        let kind = await PhoneNotifications.of(thread: notification.request.content.threadIdentifier)
        // What's come to the tab they're looking at has been looked at. Anything else is one more on its own tab.
        if await kind.shown { await PhoneBadge.shared.looked(at: kind.kind) } else { await PhoneBadge.shared.refresh() }
        return await kind.presentation
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        let content = response.notification.request.content
        // A reminder opened or cleared has been seen, here and everywhere else.
        if content.threadIdentifier == PhoneReminders.thread {
            let opened = response.actionIdentifier == UNNotificationDefaultActionIdentifier
            guard opened || response.actionIdentifier == UNNotificationDismissActionIdentifier else { return }
            guard let of = PhoneReminders.Of(content.userInfo) else { return }
            await PhoneReminders.shared.answered(of, opened: opened)
            return
        }
        // Clearing one from the lock screen or Notification Center isn't asking to see it. Only a tap opens the Inbox, Chat
        // what's been booked, or Calls, including a tap that launched the app.
        guard response.actionIdentifier == UNNotificationDefaultActionIdentifier else { return }
        await PhoneNotifications.of(thread: content.threadIdentifier).tapped()
    }
}

/// The few things only an app delegate hears: the push address Apple gives the app, and the delegate for
/// notifications, which has to be set before launching finishes for a tap that launched the app to be heard.
final class AppDelegate: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication,
                     didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        UNUserNotificationCenter.current().delegate = NotificationDelegate.shared
        // A reminder cleared is heard, as well as one opened.
        UNUserNotificationCenter.current().setNotificationCategories([
            UNNotificationCategory(identifier: PhoneReminders.category, actions: [], intentIdentifiers: [], options: [.customDismissAction]),
        ])
        PhoneReminders.registerBackground()
        return true
    }

    func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data) {
        // The same address for all of them: each registers it as its own switch says.
        PhoneNotifications.mail.received(deviceToken)
        PhoneNotifications.chat.received(deviceToken)
        PhoneNotifications.calendar.received(deviceToken)
        PhoneNotifications.calls.received(deviceToken)
        PhoneNotifications.reminders.received(deviceToken)
    }

    /// Woken by the host, with nothing shown: what's coming has changed, so what iOS is to remind the person of is made
    /// again. iOS gives the app half a minute, whether or not it was running.
    func application(_ application: UIApplication, didReceiveRemoteNotification userInfo: [AnyHashable: Any]) async -> UIBackgroundFetchResult {
        let late = Task {
            try await Task.sleep(for: .seconds(25))
            PhoneReminders.shared.stop()
        }
        PhoneReminders.shared.refresh()
        await PhoneReminders.shared.settle()
        late.cancel()
        return .newData
    }

    func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: any Error) {
        // No push address: no notifications, and nothing else changes. Asked for again next time.
    }
}
