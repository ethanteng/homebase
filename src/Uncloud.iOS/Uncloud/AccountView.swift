import SwiftUI

/// Who is signed in, where, the way to everything the app doesn't do yet, and signing out.
struct AccountView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL
    @State private var confirmingSignOut = false
    private var notifications: PhoneNotifications { .mail }
    private var chatNotifications: PhoneNotifications { .chat }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    LabeledContent("Name", value: account.user.displayName)
                    LabeledContent("Username", value: account.user.username)
                    LabeledContent("Uncloud", value: account.address.displayHost)
                }
                if model.mail != nil {
                    Section {
                        if notifications.permission == .denied {
                            Button("Turn On in Settings") {
                                if let settings = URL(string: UIApplication.openNotificationSettingsURLString) {
                                    openURL(settings)
                                }
                            }
                        } else {
                            Toggle("New Mail Notifications", isOn: Binding(
                                get: { notifications.wanted },
                                set: { notifications.want($0) }))
                        }
                    } footer: {
                        Text(notifications.permission == .denied
                            ? "Notifications are turned off for Uncloud in Settings."
                            : "Says “New mail” when mail comes, and nothing more: not who it’s from, not the subject.")
                    }
                }
                if model.chat != nil {
                    Section {
                        if chatNotifications.permission == .denied {
                            Button("Turn On in Settings") {
                                if let settings = URL(string: UIApplication.openNotificationSettingsURLString) {
                                    openURL(settings)
                                }
                            }
                        } else {
                            Toggle("New Message Notifications", isOn: Binding(
                                get: { chatNotifications.wanted },
                                set: { chatNotifications.want($0) }))
                        }
                    } footer: {
                        Text(chatNotifications.permission == .denied
                            ? "Notifications are turned off for Uncloud in Settings."
                            : "Says “New message” for direct messages and mentions, and nothing more: not who it’s from, not what it says. Each conversation’s details say what it tells you of.")
                    }
                }
                Section {
                    Link(destination: account.address.url) {
                        Label("Open Uncloud in Safari", systemImage: "safari")
                    }
                } footer: {
                    Text(account.user.isAdmin
                        ? "Adding files, the Bin, People and Settings are in Uncloud in your browser for now."
                        : "Adding files and the Bin are in Uncloud in your browser for now.")
                }
                Section {
                    Button("Sign Out", role: .destructive) { confirmingSignOut = true }
                        .confirmationDialog("Sign out of Uncloud on this device?", isPresented: $confirmingSignOut,
                                            titleVisibility: .visible) {
                            Button("Sign Out", role: .destructive) {
                                Task { await model.signOut() }
                            }
                        } message: {
                            Text(signingOutDeletes)
                        }
                } footer: {
                    Text("Uncloud for iPhone and iPad \(Self.version)")
                }
            }
            // Changed in Settings meanwhile, perhaps.
            .task {
                await notifications.readPermission()
                await chatNotifications.readPermission()
            }
            .navigationTitle("Account")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
    }

    /// What signing out takes off the device: everything it kept for this sign-in.
    private var signingOutDeletes: String {
        let kept = switch (model.mail != nil, model.chat != nil) {
        case (false, false): "Files this device downloaded are"
        case (true, false): "Files and mail this device kept are"
        case (false, true): "Files and chat attachments this device kept are"
        case (true, true): "Files, mail and chat attachments this device kept are"
        }
        return "\(kept) deleted from it. Nothing changes in Uncloud."
    }

    private static var version: String {
        let info = Bundle.main.infoDictionary
        let short = info?["CFBundleShortVersionString"] as? String ?? "?"
        let build = info?["CFBundleVersion"] as? String ?? "?"
        return "\(short) (\(build))"
    }
}
