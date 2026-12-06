import SwiftUI

@main
struct UncloudApp: App {
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @State private var model = AppModel()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(model)
        }
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        switch model.phase {
        case .connect:
            ConnectView()
        case .signIn(let address):
            SignInView(address: address)
        case .files(let account):
            SignedInView(account: account)
        }
    }
}

/// Files, and Mail and Chat beside it for whoever has each turned on.
struct SignedInView: View {
    enum Shown: Hashable {
        case files
        case mail
        case chat
    }

    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @State private var shown = Shown.files

    var body: some View {
        Group {
            if model.mail != nil || model.chat != nil {
                TabView(selection: $shown) {
                    Tab("Files", systemImage: "folder", value: Shown.files) {
                        FilesView(account: account)
                    }
                    if let mail = model.mail {
                        Tab("Mail", systemImage: "envelope", value: Shown.mail) {
                            MailView(account: account, mail: mail)
                        }
                    }
                    if let chat = model.chat {
                        Tab("Chat", systemImage: "bubble.left.and.bubble.right", value: Shown.chat) {
                            ChatView(chat: chat)
                        }
                        // New direct messages, and mentions in channels.
                        .badge(chat.overview?.attention ?? 0)
                    }
                }
            } else {
                FilesView(account: account)
            }
        }
        .task(id: scenePhase == .active) {
            if scenePhase == .active { await model.refreshSession() }
        }
        // A new-mail notification tapped: Mail, which shows the Inbox.
        .onChange(of: PhoneNotifications.mail.opened, initial: true) { _, show in
            if show, model.mail != nil { shown = .mail }
        }
        // A new-message one: Chat. Kept until Chat is here, including a tap that launched the app
        // before the session had said Chat was on.
        .onChange(of: PhoneNotifications.chat.opened, initial: true) { _, _ in
            openChatFromNotification()
        }
        .onChange(of: model.chat != nil) { _, _ in
            openChatFromNotification()
        }
        .onChange(of: shown == .mail && model.mail != nil, initial: true) { _, mail in
            PhoneNotifications.mail.shown = mail
        }
        .onChange(of: shown == .chat && model.chat != nil, initial: true) { _, chat in
            PhoneNotifications.chat.shown = chat
        }
    }

    /// Opens Chat for a tapped "New message", once Chat is on for this sign-in. Until then the tap stays,
    /// so signing in after it doesn't throw it away.
    private func openChatFromNotification() {
        guard PhoneNotifications.chat.opened, model.chat != nil else { return }
        PhoneNotifications.chat.opened = false
        shown = .chat
    }
}
