import SwiftUI

@main
struct UncloudApp: App {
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
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        Group {
            if let mail = model.mail {
                TabView {
                    Tab("Files", systemImage: "folder") {
                        FilesView(account: account)
                    }
                    Tab("Mail", systemImage: "envelope") {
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
    }
}
