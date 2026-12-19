import QuickLook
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
    /// Whether it has been looked at since the app came to the front the first time.
    @State private var restored = false
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        Group {
            switch model.phase {
            case .connect:
                ConnectView()
            case .signIn(let address):
                SignInView(address: address)
            case .files(let account):
                SignedInView(account: account)
            }
        }
        // Only the once: from then on, where the app is is where the person has taken it.
        .onChange(of: scenePhase == .active, initial: true) { _, active in
            guard active, !restored else { return }
            restored = true
            model.restore()
        }
    }
}

/// Files and Notes; and Mail, Calendar and Chat for whoever has each turned on. Settings is behind a gear on Files
/// (docs/ios.md, Settings). On iPad the tabs can become a sidebar.
struct SignedInView: View {
    enum Shown: Hashable {
        case files
        case notes
        case mail
        case calendar
        case chat
    }

    let account: AppModel.Account
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @State private var shown = Shown.files

    var body: some View {
        @Bindable var model = model
        TabView(selection: $shown) {
            Tab("Files", systemImage: "folder", value: Shown.files) {
                FilesView(account: account)
            }
            if let notes = model.notes {
                Tab("Notes", systemImage: "note.text", value: Shown.notes) {
                    NotesScreen(notes: notes)
                }
                // What other people here have shared that's yet to be looked at.
                .badge(notes.newlyShared.notes + notes.newlyShared.lists)
            }
            if let mail = model.mail {
                Tab("Mail", systemImage: "envelope", value: Shown.mail) {
                    MailView(account: account, mail: mail)
                }
            }
            if let calendar = model.calendar {
                Tab("Calendar", systemImage: "calendar", value: Shown.calendar) {
                    CalendarScreen(calendar: calendar)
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
        .tabViewStyle(.sidebarAdaptable)
        // A file opened from Files, or from a link in a note.
        .quickLookPreview($model.preview)
        .alert("Can’t Open This File", isPresented: $model.showingOpeningFailure, presenting: model.openingFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
        // Mail, Calendar or Chat turned off under People while its tab was showing: Files, rather than nothing.
        .onChange(of: model.mail == nil && shown == .mail || model.calendar == nil && shown == .calendar
            || model.chat == nil && shown == .chat) { _, gone in
            if gone { shown = .files }
        }
        .task(id: scenePhase == .active) {
            if scenePhase == .active { await model.refreshSession() }
        }
        .task(id: scenePhase == .active) {
            while scenePhase == .active, !Task.isCancelled {
                await model.notes?.readNew()
                try? await Task.sleep(for: .seconds(60))
            }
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
        // A new-booking one: Calendar, which shows what's been booked. Kept until Calendar is here, as Chat's is.
        .onChange(of: PhoneNotifications.calendar.opened && model.calendar != nil, initial: true) { _, show in
            if show { shown = .calendar }
        }
        // A reminder: Calendar, with its event open.
        .onChange(of: PhoneReminders.shared.opened != nil && model.calendar != nil, initial: true) { _, show in
            if show { shown = .calendar }
        }
        // A to-do's: To-Dos.
        .onChange(of: PhoneReminders.shared.openedTodo && model.notes != nil, initial: true) { _, show in
            if show { shown = .notes }
        }
        // What's on screen has been looked at, as it comes and again as it's left, for what came meanwhile.
        .onChange(of: scenePhase == .active ? looking : nil, initial: true) { before, now in
            if let before, before != now { PhoneBadge.shared.looked(at: before) }
            if let now { PhoneBadge.shared.looked(at: now) }
        }
        .onChange(of: shown == .calendar && model.calendar?.showingLinks == true, initial: true) { _, links in
            PhoneNotifications.calendar.shown = links
        }
        .onChange(of: shown == .mail && model.mail != nil, initial: true) { _, mail in
            PhoneNotifications.mail.shown = mail
        }
        .onChange(of: shown == .chat && model.chat != nil, initial: true) { _, chat in
            PhoneNotifications.chat.shown = chat
        }
    }

    /// Which of those that have a number on the icon is on screen.
    private var looking: PhoneNotifications.Kind? {
        switch shown {
        case .mail where model.mail != nil: .mail
        case .chat where model.chat != nil: .chat
        case .calendar where model.calendar != nil: .calendar
        default: nil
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
