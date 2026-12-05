import SwiftUI
import UIKit
import UncloudKit
import UserNotifications

/// New-mail notifications on this iPhone (docs/mail.md, Notifications). iOS asks the person the first time Mail opens.
/// The push address Apple then gives the app is registered with the host for this sign-in, and the host has the relay
/// at uncloud.life tell the phone when mail comes. Every notification says "New mail", and tapping one opens the Inbox.
@MainActor
@Observable
final class MailNotifications {
    static let shared = MailNotifications()

    /// What iOS lets the app do, as last asked.
    private(set) var permission: UNAuthorizationStatus = .notDetermined
    /// Whether they're wanted on this iPhone: on until turned off under Account.
    private(set) var wanted: Bool
    /// A notification was tapped: the Mail tab shows the Inbox, and sets this back.
    var showInbox = false
    /// Whether the Mail tab is on screen, where a notification would say only what's being shown.
    var mailShown = false

    /// Signed in, with mail on: where the push address is registered.
    @ObservationIgnored private var client: UncloudClient?
    /// The push address Apple gave the app, once it has.
    @ObservationIgnored private var token: String?
    /// What was last registered, and with which sign-in, so it's said once and not each time the app comes to the front.
    @ObservationIgnored private var registered: String?
    @ObservationIgnored private let defaults: UserDefaults

    private static let wantedKey = "mail.notifications"
    private static let forgettingKey = "mail.notifications.forgetting"

    /// Turned off while the host couldn't be told, so it still tells this phone: it's told again each time the app
    /// comes to the front until it has heard.
    private var forgetting: Bool {
        get { defaults.bool(forKey: Self.forgettingKey) }
        set { defaults.set(newValue, forKey: Self.forgettingKey) }
    }

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        wanted = defaults.object(forKey: Self.wantedKey) as? Bool ?? true
    }

    /// Whether iOS shows them.
    var allowed: Bool { permission == .authorized || permission == .provisional || permission == .ephemeral }

    /// A build from Xcode is reached through Apple's sandbox; TestFlight's, as the App Store's, through production.
    static var sandbox: Bool {
        #if DEBUG
        true
        #else
        false
        #endif
    }

    /// Signed in, with mail on for the person. Asked each time the app comes to the front: what iOS allows is read
    /// again, and Apple asked for the push address, which it can change, if they're wanted and allowed.
    func begin(_ client: UncloudClient) async {
        if self.client?.address != client.address || self.client?.token != client.token { registered = nil }
        self.client = client
        permission = await Self.currentPermission()
        if wanted {
            if allowed { UIApplication.shared.registerForRemoteNotifications() }
        } else if forgetting {
            await forget()
        }
    }

    /// Reads again what iOS lets the app do, which the person can change in Settings at any time.
    func readPermission() async {
        permission = await Self.currentPermission()
    }

    /// Signed out, or mail turned off for the person. The host forgets this phone with the sign-in.
    func end() {
        client = nil
        registered = nil
        showInbox = false
    }

    /// Mail has opened: iOS asks the person, the first time, whether the app may tell them of new mail.
    func askFirstTime() async {
        permission = await Self.currentPermission()
        guard wanted, permission == .notDetermined else { return }
        let granted = await Self.askPermission()
        permission = await Self.currentPermission()
        if granted { UIApplication.shared.registerForRemoteNotifications() }
    }

    /// Turned on or off under Account. Off, the host is told to stop at once.
    func want(_ on: Bool) async {
        wanted = on
        defaults.set(on, forKey: Self.wantedKey)
        if on {
            // Registering again takes the place of whatever the host still has.
            forgetting = false
            await askFirstTime()
            if allowed { UIApplication.shared.registerForRemoteNotifications() }
        } else {
            registered = nil
            await forget()
        }
    }

    /// Tells the host to stop telling this phone of new mail. If it can't be told now, it's told next time.
    private func forget() async {
        guard let client else {
            forgetting = true
            return
        }
        do {
            try await client.forgetMailDevice()
            forgetting = false
        } catch {
            forgetting = true
        }
    }

    /// The push address Apple gave the app on this phone, given again each time it's asked for.
    func received(_ deviceToken: Data) {
        token = UncloudClient.pushAddress(deviceToken)
        Task { await register() }
    }

    private func register() async {
        guard wanted, allowed, let client, let token else { return }
        let key = "\(client.address) \(client.token ?? "") \(token)"
        guard registered != key else { return }
        do {
            try await client.registerMailDevice(token: token, sandbox: Self.sandbox)
            registered = key
        } catch {
            // Said again the next time the app comes to the front.
        }
    }

    /// A notification was tapped.
    func tapped() {
        showInbox = true
    }

    /// How a notification shows while the app is in front: not at all over the Mail tab, which shows the mail itself,
    /// nor once they're turned off and the host hasn't heard yet.
    static func presentation() -> UNNotificationPresentationOptions {
        shared.mailShown || !shared.wanted ? [] : [.banner, .list, .sound]
    }

    private nonisolated static func currentPermission() async -> UNAuthorizationStatus {
        await UNUserNotificationCenter.current().notificationSettings().authorizationStatus
    }

    private nonisolated static func askPermission() async -> Bool {
        (try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])) ?? false
    }
}

/// What iOS asks about a notification: whether to show it while the app is in front, and what a tap does.
final class NotificationDelegate: NSObject, UNUserNotificationCenterDelegate, Sendable {
    static let shared = NotificationDelegate()

    func userNotificationCenter(_ center: UNUserNotificationCenter,
                                willPresent notification: UNNotification) async -> UNNotificationPresentationOptions {
        await MailNotifications.presentation()
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        // Clearing one from the lock screen or Notification Center isn't asking to see it. Only a tap opens the Inbox,
        // including a tap that launched the app.
        guard response.actionIdentifier == UNNotificationDefaultActionIdentifier else { return }
        await MailNotifications.shared.tapped()
    }
}

/// The few things only an app delegate hears: the push address Apple gives the app, and the delegate for
/// notifications, which has to be set before launching finishes for a tap that launched the app to be heard.
final class AppDelegate: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication,
                     didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        UNUserNotificationCenter.current().delegate = NotificationDelegate.shared
        return true
    }

    func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data) {
        MailNotifications.shared.received(deviceToken)
    }

    func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: any Error) {
        // No push address: no notifications, and nothing else changes. Asked for again next time.
    }
}
