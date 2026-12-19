import UncloudKit
import UserNotifications

/// Puts the number on the app's icon as each notification comes, the app open or not (docs/ios.md, The number on the icon).
/// iOS hands it the notification first. It asks the person's own Uncloud for the number, with the sign-in the app keeps in
/// the Keychain, so neither the relay at uncloud.life nor Apple ever has it.
final class NotificationService: UNNotificationServiceExtension, @unchecked Sendable {
    /// How long a notification waits for its number. An Uncloud that's out of reach mustn't hold it up for long.
    private static let patience = Duration.seconds(6)

    private let lock = NSLock()
    private var show: ((UNNotificationContent) -> Void)?
    private var content: UNNotificationContent?

    override func didReceive(_ request: UNNotificationRequest, withContentHandler contentHandler: @escaping (UNNotificationContent) -> Void) {
        lock.withLock {
            show = contentHandler
            content = request.content
        }
        Task {
            let count = await Self.count()
            finish(count)
        }
    }

    /// iOS won't wait any longer: it's shown as it came.
    override func serviceExtensionTimeWillExpire() { finish(nil) }

    /// Shows it once, with the number if there is one. Without, the icon keeps the one it has.
    private func finish(_ count: Int?) {
        let (show, content) = lock.withLock {
            defer { self.show = nil }
            return (self.show, self.content)
        }
        guard let show, let content else { return }
        guard let count, let numbered = content.mutableCopy() as? UNMutableNotificationContent else { return show(content) }
        numbered.badge = NSNumber(value: count)
        show(numbered)
    }

    private static func count() async -> Int? {
        guard let client = KeychainTokenStore().signedIn() else { return nil }
        return await withTaskGroup(of: Int?.self) { first in
            first.addTask { try? await client.badge().count }
            first.addTask {
                try? await Task.sleep(for: patience)
                return nil
            }
            defer { first.cancelAll() }
            return await first.next() ?? nil
        }
    }
}
