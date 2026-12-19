import Observation
import UncloudKit
import UserNotifications

/// The number on the app's icon (docs/ios.md, The number on the icon): what has come to Mail, Chat and Calendar since the
/// person last looked at each, of what this phone's told of, and what's newly shared in Notes. The host counts it. With the app open it's asked for here, and
/// with it closed by the app's extension, as each notification comes. Each one's share of it is on its tab.
@MainActor
@Observable
final class PhoneBadge {
    static let shared = PhoneBadge()

    /// What the host last said, which is what the icon has. Nil until it has, and with an Uncloud from before this.
    private(set) var counts: BadgeCount?

    @ObservationIgnored private var client: UncloudClient?
    /// What's being asked or said, one at a time, so an older answer never takes the place of a newer one.
    @ObservationIgnored private var working: Task<Void, Never>?

    func begin(_ client: UncloudClient) {
        self.client = client
        refresh()
    }

    /// Signed out: nothing is anybody's here.
    func end() {
        client = nil
        counts = nil
        let previous = working
        previous?.cancel()
        working = Task {
            await previous?.finish()
            try? await UNUserNotificationCenter.current().setBadgeCount(0)
        }
    }

    func refresh() {
        enqueue { try await $0.badge() }
    }

    /// Mail, Chat or Calendar is on screen, or was until just now. The app can be on its way to the background, so iOS is
    /// asked to let this finish.
    func looked(at kind: PhoneNotifications.Kind) {
        guard let section = BadgeCount.Section(rawValue: kind.rawValue) else { return }
        let awake = Awake("Looked at")
        enqueue { try await $0.looked(at: section) }
        let mine = working
        Task {
            await mine?.value
            awake.end()
        }
    }

    /// Out of reach, or an Uncloud from before this, the number stays as it is.
    private func enqueue(_ ask: @escaping @Sendable (UncloudClient) async throws -> BadgeCount) {
        guard let client else { return }
        let previous = working
        working = Task {
            await previous?.finish()
            guard !Task.isCancelled, let badge = try? await ask(client),
                  self.client?.address == client.address, self.client?.token == client.token
            else { return }
            counts = badge
            try? await UNUserNotificationCenter.current().setBadgeCount(badge.count)
        }
    }
}

extension Task where Success == Void, Failure == Never {
    /// Waits for this to be done, as what comes after it does. Whoever is waiting being told to stop stops this too, and
    /// whatever this was waiting for in its turn: waiting alone would go on until it was done.
    func finish() async {
        await withTaskCancellationHandler { await value } onCancel: { cancel() }
    }
}
