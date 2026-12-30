import SwiftUI
import UncloudKit

/// Settings, behind the gear on Files (docs/ios.md, Settings): who is signed in, as a card that opens their profile; their mail accounts,
/// each opening to its signatures and when its mail leaves the provider; backing up photos; their calendar accounts, each opening to its
/// calendars, and adding one; notifications; and the host in Safari.
struct SettingsView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var scenePhase
    /// Whether the host has been asked for the mail accounts since Settings opened, so an empty list can say why.
    @State private var accountsAsked = false

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    NavigationLink {
                        ProfileView(account: account)
                    } label: {
                        HStack(spacing: 14) {
                            Avatar(name: account.user.displayName, size: 60)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(account.user.displayName)
                                    .font(.title3.weight(.semibold))
                                Text("@\(account.user.username) · \(account.address.displayHost)")
                                    .font(.subheadline)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                            }
                        }
                        .padding(.vertical, 4)
                        .accessibilityElement(children: .combine)
                    }
                }
                if let photos = model.photos { PhotosSection(photos: photos) }
                if let mail = model.mail {
                    if let accounts = mail.accounts, !accounts.isEmpty {
                        Section("Mail Accounts") {
                            ForEach(accounts) { each in
                                NavigationLink {
                                    MailAccountView(id: each.id)
                                } label: {
                                    Label(each.address, systemImage: "envelope")
                                }
                            }
                        }
                    } else if mail.accounts == nil, accountsAsked {
                        // Nothing kept on the phone yet, and the host didn't answer.
                        Section("Mail Accounts") {
                            HStack {
                                Text("Can’t load accounts")
                                    .foregroundStyle(.secondary)
                                Spacer()
                                Button("Try Again") { Task { await mail.refreshAccounts() } }
                            }
                        }
                    }
                }
                if let calendar = model.calendar { CalendarAccountsSection(calendar: calendar, asked: accountsAsked) }
                Section {
                    // Only a feature that's on counts. Mail alone must not stay hidden because Chat, which
                    // isn't here, still remembers that iOS had notifications off.
                    if notificationsDenied {
                        Button("Turn On in Settings") {
                            if let settings = URL(string: UIApplication.openNotificationSettingsURLString) {
                                openURL(settings)
                            }
                        }
                    } else {
                        if model.mail != nil { NotificationSwitch(title: "Mail", notifications: .mail) }
                        if model.chat != nil { NotificationSwitch(title: "Chat", notifications: .chat) }
                        if model.calendar != nil { NotificationSwitch(title: "Bookings", notifications: .calendar) }
                        if model.calls != nil { NotificationSwitch(title: "Calls", notifications: .calls) }
                        // Of events, for whoever has Calendar, and of to-dos, which everybody has.
                        Toggle("Reminders", isOn: Binding(get: { PhoneReminders.shared.wanted }, set: { PhoneReminders.shared.want($0) }))
                    }
                } header: {
                    Text("Notifications")
                } footer: {
                    if !notificationsDenied, let notificationWords { Text(notificationWords) }
                }
                Section {
                    Link(destination: account.address.url) {
                        Label("Open Uncloud in Safari", systemImage: "safari")
                    }
                    NavigationLink { LicensesView() } label: { Label("Licenses", systemImage: "doc.text") }
                } footer: {
                    Text("Uncloud \(Self.version)")
                        .frame(maxWidth: .infinity)
                        .padding(.top, 8)
                }
            }
            .readableWidth(largeTitle: true)
            .navigationTitle("Settings")
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done", systemImage: "checkmark") { dismiss() } } }
            // Changed in iOS Settings meanwhile, or a mail account connected in the web app: asked again each time
            // the app is in front. What's kept of the accounts shows at once if the host can't be reached.
            .task(id: scenePhase == .active) {
                guard scenePhase == .active else { return }
                await PhoneNotifications.mail.readPermission()
                await PhoneNotifications.chat.readPermission()
                await PhoneNotifications.calendar.readPermission()
                await PhoneNotifications.calls.readPermission()
                await PhoneNotifications.reminders.readPermission()
                async let mail: Void? = model.mail?.refreshAccounts()
                async let calendars: Bool? = model.calendar?.load()
                _ = await (mail, calendars)
                accountsAsked = true
            }
        }
        // For an account's signatures and when its mail leaves the provider.
        .environment(model.mail)
        // And for a calendar account's calendars.
        .environment(\.calendars, model.calendar)
    }

    /// Notifications are off for Uncloud in iOS Settings, for a feature this person actually has.
    private var notificationsDenied: Bool {
        (model.mail != nil && PhoneNotifications.mail.permission == .denied)
            || (model.chat != nil && PhoneNotifications.chat.permission == .denied)
            || (model.calendar != nil && PhoneNotifications.calendar.permission == .denied)
            || (model.calls != nil && PhoneNotifications.calls.permission == .denied)
            || PhoneNotifications.reminders.permission == .denied
    }

    /// What a notification says, and so all it says: never who it's from or what it's about.
    private var notificationWords: String? {
        let words = [model.mail != nil ? "“New mail”" : nil, model.chat != nil ? "“New message”" : nil,
                     model.calendar != nil ? "“New booking”" : nil,
                     model.calls != nil ? "“Somebody is at your room”" : nil].compactMap(\.self)
        guard !words.isEmpty else { return nil }
        return "They only say \(words.formatted(.list(type: .or))). Reminders say what they’re of."
    }

    private static var version: String {
        let info = Bundle.main.infoDictionary
        let short = info?["CFBundleShortVersionString"] as? String ?? "?"
        let build = info?["CFBundleVersion"] as? String ?? "?"
        return "\(short) (\(build))"
    }
}

/// The licenses of what the app carries that others wrote: everything in the note editor, and what makes calls.
private struct LicensesView: View {
    var body: some View {
        List {
            NavigationLink("Notes") { LicenseText(title: "Notes", file: "note-editor-licences") }
            NavigationLink("Calls") { LicenseText(title: "Calls", file: "call-licenses") }
        }
        .navigationTitle("Licenses")
        .navigationBarTitleDisplayMode(.inline)
    }
}

/// One of them, in a view that lays out only what's on screen: Calls' are as long as a book.
private struct LicenseText: View {
    let title: String
    let file: String
    @State private var text = ""

    var body: some View {
        LongText(text: text)
            .ignoresSafeArea(edges: .bottom)
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .task {
                guard let url = Bundle.main.url(forResource: file, withExtension: "txt") else { return }
                text = await Task.detached { (try? String(contentsOf: url, encoding: .utf8)) ?? "" }.value
            }
    }

    private struct LongText: UIViewRepresentable {
        let text: String

        func makeUIView(context: Context) -> UITextView {
            let view = UITextView()
            view.isEditable = false
            view.alwaysBounceVertical = true
            view.font = .preferredFont(forTextStyle: .footnote)
            view.adjustsFontForContentSizeCategory = true
            view.textContainerInset = UIEdgeInsets(top: 16, left: 12, bottom: 16, right: 12)
            return view
        }

        func updateUIView(_ view: UITextView, context: Context) {
            if view.text != text { view.text = text }
        }
    }
}

/// Whether Mail's, Chat's, bookings' or calls' notifications are wanted on this iPhone.
private struct NotificationSwitch: View {
    let title: String
    let notifications: PhoneNotifications

    var body: some View {
        Toggle(title, isOn: Binding(
            get: { notifications.wanted },
            set: { notifications.want($0) }))
    }
}

/// Who is signed in: their name, username and Uncloud, changing their password, and signing out.
struct ProfileView: View {
    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @State private var confirmingSignOut = false
    /// Something typed in a note can't be saved, and would go with signing out.
    @State private var losingNotes = false
    @State private var signingOut = false
    @State private var notice: String?

    var body: some View {
        Form {
            Section {
                VStack(spacing: 4) {
                    Avatar(name: account.user.displayName, size: 96)
                        .padding(.bottom, 8)
                    Text(account.user.displayName)
                        .font(.title2.weight(.bold))
                    Text("@\(account.user.username)")
                        .foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity)
                .accessibilityElement(children: .combine)
                .listRowBackground(Color.clear)
            }
            Section {
                LabeledContent("Name", value: account.user.displayName)
                LabeledContent("Username", value: account.user.username)
                LabeledContent("Uncloud", value: account.address.displayHost)
                if account.user.isAdmin { LabeledContent("Role", value: "Admin") }
            }
            Section {
                NavigationLink("Change Password") {
                    ChangePasswordView { notice = "Password changed. You’re signed out everywhere else." }
                }
            }
            Section {
                Button("Sign Out", role: .destructive) { confirmingSignOut = true }
                    .frame(maxWidth: .infinity)
                    .disabled(signingOut)
                    .confirmationDialog("Sign out of Uncloud on this device?", isPresented: $confirmingSignOut,
                                        titleVisibility: .visible) {
                        Button("Sign Out", role: .destructive) {
                            signingOut = true
                            Task {
                                if await model.losesNotes() { losingNotes = true } else { await model.signOut() }
                                signingOut = false
                            }
                        }
                    } message: {
                        Text(signingOutDeletes)
                    }
                    .alert("Your latest changes to a note aren’t saved. Sign out and lose them?", isPresented: $losingNotes) {
                        Button("Cancel", role: .cancel) {}
                        Button("Sign Out", role: .destructive) { Task { await model.signOut() } }
                    }
            }
        }
        .readableWidth()
        .navigationBarTitleDisplayMode(.inline)
        .safeAreaInset(edge: .bottom) {
            if let notice {
                Notice(words: notice) { self.notice = nil }
                    .padding(.bottom, 8)
            }
        }
    }

    /// What signing out takes off the device: everything it kept for this sign-in.
    private var signingOutDeletes: String {
        let kept = switch (model.mail != nil, model.chat != nil) {
        case (false, false): "Files and notes saved on this device"
        case (true, false): "Files, notes and mail saved on this device"
        case (false, true): "Files, notes and chat attachments saved on this device"
        case (true, true): "Files, notes, mail and chat attachments saved on this device"
        }
        return "\(kept) will be deleted from it. Nothing changes in Uncloud."
    }
}

/// A new password, given the one it replaces. The host signs out everywhere else.
struct ChangePasswordView: View {
    let changed: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var current = ""
    @State private var new = ""
    @State private var busy = false
    @State private var failure: String?
    @FocusState private var focused: Field?

    private enum Field { case current, new }

    var body: some View {
        Form {
            Section {
                SecureField("Current Password", text: $current)
                    .textContentType(.password)
                    .focused($focused, equals: .current)
                    .submitLabel(.next)
                    .onSubmit { focused = .new }
                SecureField("New Password", text: $new)
                    .textContentType(.newPassword)
                    .focused($focused, equals: .new)
                    .submitLabel(.done)
                    .onSubmit { Task { await save() } }
            } footer: {
                Text("At least 10 characters. You’ll be signed out everywhere else.")
            }
            if let failure {
                Section {
                    Text(failure)
                        .foregroundStyle(.red)
                }
            }
        }
        .readableWidth()
        .navigationTitle("Change Password")
        .navigationBarTitleDisplayMode(.inline)
        .disabled(busy)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                if busy {
                    ProgressView()
                } else {
                    Button("Save") { Task { await save() } }
                        .disabled(current.isEmpty || new.isEmpty)
                }
            }
        }
        .onAppear { focused = .current }
    }

    private func save() async {
        guard !busy, !current.isEmpty, !new.isEmpty else { return }
        busy = true
        failure = nil
        do {
            try await model.changePassword(current: current, to: new)
            changed()
            dismiss()
        } catch is CancellationError {
        } catch {
            failure = error.localizedDescription
        }
        busy = false
    }
}

/// Someone's initials in a circle of the app's color, as their picture until there are pictures.
struct Avatar: View {
    let name: String
    let size: CGFloat

    var body: some View {
        Text(Self.initials(name))
            .font(.system(size: size * 0.4, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(.tint, in: .circle)
            .accessibilityHidden(true)
    }

    /// The first letter of each of the first two words: "Sam Rivera" is SR.
    static func initials(_ name: String) -> String {
        let letters = name.split(whereSeparator: \.isWhitespace).prefix(2).compactMap(\.first)
        return letters.isEmpty ? "?" : String(letters).uppercased()
    }
}

extension View {
    /// A form's rows kept to a width that reads well, in the middle of a screen as wide as an iPad's. Narrower, as on an
    /// iPhone, nothing changes. A screen with a large title has it inline there instead, which leaves the tab bar's name
    /// for the screen above the rows, rather than a large title out at the left edge.
    func readableWidth(largeTitle: Bool = false) -> some View {
        modifier(ReadableWidth(largeTitle: largeTitle))
    }
}

private struct ReadableWidth: ViewModifier {
    /// The widest the rows get, about as wide as a readable line of text.
    static let widest: CGFloat = 680
    let largeTitle: Bool
    @State private var width: CGFloat = 0

    private var margin: CGFloat { max(0, (width - Self.widest) / 2) }

    func body(content: Content) -> some View {
        // Added to the safe area, so the rows keep their own margins inside it and the background still fills the screen.
        let padded = content
            .safeAreaPadding(.horizontal, margin)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        if largeTitle {
            padded.navigationBarTitleDisplayMode(margin > 0 ? .inline : .large)
        } else {
            padded
        }
    }
}
