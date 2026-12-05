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

/// Files, and Mail beside it for whoever has mail turned on.
struct SignedInView: View {
    enum Shown: Hashable {
        case files
        case mail
    }

    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @State private var shown = Shown.files
    private var notifications: MailNotifications { .shared }

    var body: some View {
        Group {
            if let mail = model.mail {
                TabView(selection: $shown) {
                    Tab("Files", systemImage: "folder", value: Shown.files) {
                        FilesView(account: account)
                    }
                    Tab("Mail", systemImage: "envelope", value: Shown.mail) {
                        MailView(account: account, mail: mail)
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
        .onChange(of: notifications.showInbox, initial: true) { _, show in
            if show, model.mail != nil { shown = .mail }
        }
        .onChange(of: shown == .mail && model.mail != nil, initial: true) { _, mail in
            notifications.mailShown = mail
        }
    }
}
