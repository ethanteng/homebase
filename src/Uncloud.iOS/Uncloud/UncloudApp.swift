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
    @AppStorage(ChatSide.key) private var side = ChatSide.chat

    var body: some View {
        @Bindable var model = model
        TabView(selection: $shown) {
            Tab("Files", systemImage: "folder", value: Shown.files) {
                FilesView(account: account)
            }
            // What other people here have shared that's yet to be looked at, as Notes' is.
            .badge(model.newFiles)
            if let notes = model.notes {
                Tab("Notes", systemImage: "note.text", value: Shown.notes) {
                    NotesScreen(notes: notes)
                }
                // What other people here have shared that's yet to be looked at: its share of the number on the icon, as
                // Mail's, Calendar's and Chat's are. An Uncloud from before it was in that number says it by itself.
                .badge(PhoneBadge.shared.counts?.notes ?? notes.newlyShared.notes + notes.newlyShared.lists)
            }
            if let mail = model.mail {
                Tab("Mail", systemImage: "envelope", value: Shown.mail) {
                    MailView(account: account, mail: mail)
                }
                .badge(PhoneBadge.shared.counts?.mail ?? 0)
            }
            if let calendar = model.calendar {
                Tab("Calendar", systemImage: "calendar", value: Shown.calendar) {
                    CalendarScreen(calendar: calendar)
                }
                .badge(PhoneBadge.shared.counts?.calendar ?? 0)
            }
            if let chat = model.chat {
                Tab("Chat", systemImage: "bubble.left.and.bubble.right", value: Shown.chat) {
                    ChatView(chat: chat, calls: model.calls)
                }
                .badge(new(in: chat))
            } else if let calls = model.calls {
                // Without Chat, calls have the tab to themselves.
                Tab("Calls", systemImage: "video", value: Shown.chat) {
                    NavigationStack { CallsList(calls: calls) }
                }
            }
        }
        .tabViewStyle(.sidebarAdaptable)
        // A file opened from Files, or from a link in a note.
        .quickLookPreview($model.preview)
        .fullScreenCover(item: $model.looking) { LookOnlyView(what: $0) }
        .alert("Can’t Open This File", isPresented: $model.showingOpeningFailure, presenting: model.openingFailure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
        // Mail, Calendar or Chat turned off under People while its tab was showing: Files, rather than nothing.
        .onChange(of: model.mail == nil && shown == .mail || model.calendar == nil && shown == .calendar
            || model.chat == nil && model.calls == nil && shown == .chat) { _, gone in
            if gone { shown = .files }
        }
        .task(id: scenePhase == .active) {
            if scenePhase == .active { await model.refreshSession() }
        }
        // Photos are backed up while the app's open, whatever's on screen.
        .onChange(of: scenePhase, initial: true) { _, phase in
            if phase == .active { model.photos?.becameActive() } else if phase == .background { model.photos?.leftFront() }
        }
        .onChange(of: model.photos != nil) { _, here in
            if here, scenePhase == .active { model.photos?.becameActive() }
        }
        .task(id: scenePhase == .active) {
            while scenePhase == .active, !Task.isCancelled {
                await model.notes?.readNew()
                try? await Task.sleep(for: .seconds(60))
                guard !Task.isCancelled else { return }
                // What's been read or looked at somewhere else meanwhile comes off the tabs, and what's come to the one on
                // screen has been looked at.
                if let looking { PhoneBadge.shared.looked(at: looking) } else { PhoneBadge.shared.refresh() }
            }
        }
        // A folder that a link in a note leads to, which Files opens.
        .onChange(of: model.folderAsked) { _, folder in
            if folder != nil { shown = .files }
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
        // Somebody at a room: Calls, kept until calls are here, as Chat's is.
        .onChange(of: PhoneNotifications.calls.opened && model.calls != nil, initial: true) { _, show in
            guard show else { return }
            PhoneNotifications.calls.opened = false
            model.chat?.path = []
            side = .calls
            shown = .chat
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
        .onChange(of: looking == .chat, initial: true) { _, chat in
            PhoneNotifications.chat.shown = chat
        }
    }

    /// Which of those that have a number on the icon is on screen.
    private var looking: PhoneNotifications.Kind? {
        switch shown {
        case .mail where model.mail != nil: .mail
        case .chat where chatting: .chat
        case .calendar where model.calendar != nil: .calendar
        default: nil
        }
    }

    /// Whether the Chat tab is showing Chat, and not Calls.
    private var chatting: Bool {
        guard let chat = model.chat else { return false }
        return model.calls == nil || side == .chat || !chat.path.isEmpty
    }

    /// The number on the Chat tab: its share of the icon's. On a phone that isn't told of messages the icon has none of
    /// them, and an Uncloud from before that number has none to share, so there it's what's unread.
    private func new(in chat: ChatModel) -> Int {
        guard PhoneNotifications.chat.wanted, PhoneNotifications.chat.allowed,
              let counts = PhoneBadge.shared.counts, counts.chatNotifications == true else {
            return chat.overview?.attention ?? 0
        }
        return counts.chat
    }

    /// Opens Chat for a tapped "New message", once Chat is on for this sign-in. Until then the tap stays,
    /// so signing in after it doesn't throw it away.
    private func openChatFromNotification() {
        guard PhoneNotifications.chat.opened, model.chat != nil else { return }
        PhoneNotifications.chat.opened = false
        side = .chat
        shown = .chat
    }
}
