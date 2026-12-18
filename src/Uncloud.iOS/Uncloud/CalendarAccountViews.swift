import AuthenticationServices
import SwiftUI
import UncloudKit

/// Every calendar, by account, with a tick each to show it in the schedule. Their accounts are in Settings, as Mail's are.
struct CalendarTicksSheet: View {
    @Environment(CalendarModel.self) private var calendar
    @Environment(\.dismiss) private var dismiss
    @State private var adding = false

    var body: some View {
        let all = (calendar.groups ?? []).flatMap(\.calendars)
        let showing = all.contains(where: \.shown)
        NavigationStack {
            List {
                ForEach(calendar.groups ?? []) { group in
                    Section(group.name == nil && group.address.contains("@") ? group.address : group.providerName) {
                        ForEach(group.calendars) { each in
                            Button { calendar.choose(each.id, shown: !each.shown) } label: {
                                HStack(spacing: 12) {
                                    Image(systemName: each.shown ? "checkmark.circle.fill" : "circle")
                                        .font(.title2)
                                        .foregroundStyle(CalendarColors.color(each.color))
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(each.name)
                                        if let problem = each.problem { Text(problem).font(.footnote).foregroundStyle(.red) }
                                    }
                                    Spacer(minLength: 0)
                                }
                                .contentShape(.rect)
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(each.shown ? .isSelected : [])
                        }
                    }
                }
                // With Uncloud's own and nothing else, the way to the rest.
                if calendar.accounts?.isEmpty == true {
                    Section { Button { adding = true } label: { Label("Add Account", systemImage: "plus") } }
                }
            }
            .sheet(isPresented: $adding) { AddCalendarSheet(again: nil).environment(calendar) }
            .navigationTitle("Calendars")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Close", systemImage: "xmark") { dismiss() }
                }
                ToolbarItem(placement: .primaryAction) {
                    Button(showing ? "Hide All" : "Show All") {
                        for each in all where each.shown == showing { calendar.choose(each.id, shown: !showing) }
                    }
                    .disabled(all.isEmpty)
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}

/// The person's calendar accounts, in Settings: each by its address, opening to its calendars, and adding another.
struct CalendarAccountsSection: View {
    let calendar: CalendarModel
    let asked: Bool
    @State private var adding = false

    var body: some View {
        if let accounts = calendar.accounts {
            Section("Calendar Accounts") {
                // Uncloud's own, which is nobody's account and is always there, first.
                if calendar.own != nil {
                    NavigationLink { OwnCalendarView() } label: { Label("Uncloud", systemImage: "calendar") }
                }
                ForEach(accounts) { account in
                    NavigationLink {
                        CalendarAccountView(id: account.id)
                    } label: {
                        Label {
                            Text(account.title(calendar.calendars(of: account.id)))
                        } icon: {
                            Image(systemName: account.needsSignIn ? "exclamationmark.triangle" : "calendar")
                                .foregroundStyle(account.needsSignIn ? AnyShapeStyle(.red) : AnyShapeStyle(.tint))
                        }
                    }
                }
                Button { adding = true } label: { Label("Add Account", systemImage: "plus") }
            }
            .sheet(isPresented: $adding) { AddCalendarSheet(again: nil).environment(calendar) }
        } else if asked {
            Section("Calendar Accounts") {
                HStack {
                    Text("Can’t load accounts").foregroundStyle(.secondary)
                    Spacer()
                    Button("Try Again") { Task { await calendar.load() } }
                }
            }
        }
    }
}

/// One calendar account: how its copy is getting on, and for each of its calendars its color, whether it's in the schedule,
/// and whether it stops people booking those times.
struct CalendarAccountView: View {
    let id: String
    @Environment(\.calendars) private var calendar
    @Environment(\.dismiss) private var dismiss
    @State private var confirming = false
    @State private var disconnecting = false
    @State private var connecting = false
    @State private var failure: String?

    var body: some View {
        let account = calendar?.accounts?.first { $0.id == id }
        Form {
            if let calendar, let account {
                Section {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(account.providerName)
                        Text(Self.copyState(account.copy))
                            .font(.caption)
                            .foregroundStyle(["failed", "signin", "stopped"].contains(account.copy.state) ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
                    }
                    .accessibilityElement(children: .combine)
                    if account.needsSignIn { Button("Connect Again") { connecting = true } }
                }
                ForEach(calendar.calendars(of: id)) { CalendarChoices(view: $0, calendar: calendar) }
                if let keeping = account.keeping { KeepingSection(account: account, keeping: keeping, calendar: calendar) }
                Section {
                    Button(role: .destructive) { confirming = true } label: {
                        Text(disconnecting ? "Disconnecting…" : "Disconnect").frame(maxWidth: .infinity)
                    }
                    .disabled(disconnecting)
                    .confirmationDialog("Disconnect \(account.title(calendar.calendars(of: id)))?", isPresented: $confirming, titleVisibility: .visible) {
                        Button("Disconnect", role: .destructive) { disconnect(account, calendar) }
                    } message: {
                        Text(Self.disconnecting(account))
                    }
                } footer: {
                    if let failure { Text(failure).foregroundStyle(.red) }
                }
            }
        }
        .readableWidth()
        .navigationTitle(account?.title(calendar?.calendars(of: id) ?? []) ?? "")
        .navigationBarTitleDisplayMode(.inline)
        .sheet(isPresented: $connecting) {
            if let calendar { AddCalendarSheet(again: account).environment(calendar) }
        }
        // Disconnected here or on the web, or Calendar turned off: back to Settings.
        .onChange(of: account == nil) { _, gone in
            if gone { dismiss() }
        }
        // How its copy is getting on, while this is open.
        .task {
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(account?.filling == true ? 3 : 15))
                if !Task.isCancelled { await calendar?.load() }
            }
        }
    }

    private func disconnect(_ account: CalendarAccount, _ calendar: CalendarModel) {
        disconnecting = true
        failure = nil
        Task {
            defer { disconnecting = false }
            do { try await calendar.disconnect(account) } catch is CancellationError {} catch { failure = CalendarModel.words(error) }
        }
    }

    /// What disconnecting does, in the web app's words: what stays in Uncloud, and that nothing more is deleted.
    static func disconnecting(_ account: CalendarAccount) -> String {
        let (adding, count, kept) = (account.keeping?.adding ?? false, account.keeping?.events ?? 0, account.keeping?.kept ?? 0)
        let stay = adding && count + kept > 0 ? "Its \(KeepingWords.events(count + kept)) \(count + kept == 1 ? "stays" : "stay") in Uncloud."
            : kept > 0 ? "\(KeepingWords.events(kept)) already only in Uncloud \(kept == 1 ? "stays" : "stay"). The rest go from Uncloud."
            : "Its calendars go from Uncloud."
        let deleting = account.keeping?.deleting.isNever == false
        let there = account.kind == "feed" ? "" : " Nothing \(deleting ? "more " : "")is deleted from \(KeepingWords.service(account))."
        return stay + there
    }

    /// What an account's copy is doing, in the web app's words.
    static func copyState(_ copy: CalendarAccount.Copy) -> String {
        switch copy.state {
        case "starting": "Starting…"
        case "copying": copy.events > 0 ? "Copying, \(copy.events.formatted()) \(copy.events == 1 ? "event" : "events") so far" : "Copying…"
        case "current": "Up to date"
        case "failed": copy.problem ?? "Couldn’t be read. Uncloud will try again."
        case "signin": copy.problem ?? "Has to be connected again"
        default: copy.problem ?? "Stopped"
        }
    }
}

struct CalendarChoices: View {
    let view: CalendarView
    let calendar: CalendarModel
    @State private var choosing = false

    var body: some View {
        Section {
            Text(view.name).fontWeight(.semibold)
            Button { choosing = true } label: {
                LabeledContent("Color") {
                    Circle().fill(CalendarColors.color(view.color)).frame(width: 24, height: 24)
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityValue(view.color)
            .popover(isPresented: $choosing) {
                ColorChoices(chosen: view.color) { color in
                    calendar.choose(view.id, color: color)
                    choosing = false
                }
                .presentationCompactAdaptation(.popover)
            }
            Toggle("Show in schedule", isOn: Binding(get: { view.shown }, set: { calendar.choose(view.id, shown: $0) }))
            Toggle("Counts as busy", isOn: Binding(get: { view.busy }, set: { calendar.choose(view.id, busy: $0) }))
        } footer: {
            if let problem = view.problem { Text(problem).foregroundStyle(.red) }
        }
    }
}

private struct ColorChoices: View {
    let chosen: String
    let choose: (String) -> Void

    var body: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.fixed(48)), count: 4), spacing: 4) {
            ForEach(CalendarColors.all, id: \.name) { name, color in
                Button { choose(name) } label: {
                    Circle()
                        .fill(color)
                        .frame(width: 34, height: 34)
                        .overlay { if name == chosen { Image(systemName: "checkmark").font(.footnote.bold()).foregroundStyle(.white) } }
                        .frame(width: 48, height: 44)
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(name.capitalized)
                .accessibilityAddTraits(name == chosen ? .isSelected : [])
            }
        }
        .padding(16)
    }
}

/// Adding a calendar account: the service first, then what that one needs. Google opens its own page, and comes back here
/// by itself. One its provider stopped taking what Uncloud had for is connected again the same way.
struct AddCalendarSheet: View {
    let again: CalendarAccount?
    @Environment(CalendarModel.self) private var calendar
    @Environment(\.dismiss) private var dismiss
    @Environment(\.webAuthenticationSession) private var web
    @State private var providers: [CalendarProvider]?
    @State private var path: [CalendarProvider] = []
    @State private var signingIn = false
    @State private var failure: String?

    /// The services as a list of them names each, in the order they're offered. The last few are read only, or a link.
    private static let names = ["google": "Google", "icloud": "iCloud", "fastmail": "Fastmail", "zoho": "Zoho", "custom": "Another CalDAV Server",
                                "proton": "Proton Calendar", "feed": "Calendar Link"]
    private static let order = ["google", "icloud", "fastmail", "zoho", "custom"]
    private static let links = ["proton", "feed"]

    static func name(_ provider: CalendarProvider) -> String { names[provider.id] ?? provider.name }

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                // Connected: what becomes of its events is asked next.
                if let keeping = calendar.keeping {
                    KeepingStep(id: keeping.id) {
                        calendar.keeping = nil
                        dismiss()
                    }
                } else if let again, again.kind != "google", let provider = providers?.first(where: { $0.id == again.provider }) {
                    ConnectForm(provider: provider, again: again) { dismiss() }
                } else {
                    list
                }
            }
            .navigationTitle(again == nil ? "Add Account" : "Connect Again")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Close", systemImage: "xmark") { dismiss() }
                }
            }
            .navigationDestination(for: CalendarProvider.self) { provider in
                ConnectForm(provider: provider, again: nil) { if calendar.keeping == nil { dismiss() } else { path = [] } }
                    .navigationTitle(Self.name(provider))
                    .navigationBarTitleDisplayMode(.inline)
            }
        }
        .task { await load() }
        .interactiveDismissDisabled(signingIn || calendar.keeping != nil)
        // Closed some other way, it's as it started: what becomes of its events can be changed in Settings.
        .onDisappear { calendar.keeping = nil }
    }

    private var list: some View {
        List {
            if let providers {
                let offered = { (ids: [String]) in ids.compactMap { id in providers.first { $0.id == id && $0.connectsHere } } }
                if again?.kind == "google" {
                    Section {
                        Button { Task { await google() } } label: {
                            HStack {
                                Text("Sign In with Google")
                                if signingIn { Spacer(); ProgressView() }
                            }
                        }
                        .disabled(signingIn)
                    }
                } else {
                    Section { ForEach(offered(Self.order)) { service($0) } }
                    Section { ForEach(offered(Self.links)) { service($0) } } footer: {
                        Text("These are read only.")
                    }
                }
            } else if failure == nil {
                ProgressView().frame(maxWidth: .infinity).listRowBackground(Color.clear)
            }
            if let failure {
                Section {
                    Text(failure).foregroundStyle(.red)
                    if providers == nil { Button("Try Again") { Task { await load() } } }
                }
            }
        }
    }

    @ViewBuilder private func service(_ provider: CalendarProvider) -> some View {
        if provider.kind == "google" {
            Button { Task { await google() } } label: {
                HStack {
                    Text(Self.name(provider))
                    Spacer()
                    if signingIn { ProgressView() } else { Image(systemName: "chevron.forward").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary) }
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .disabled(signingIn)
        } else {
            NavigationLink(Self.name(provider), value: provider).disabled(signingIn)
        }
    }

    private func load() async {
        failure = nil
        do { providers = try await calendar.providers() } catch is CancellationError {} catch { failure = CalendarModel.words(error) }
    }

    /// Google's page, in the system's own window for signing in, which this app can't see into. It ends with an address only
    /// this app is given, which the host finishes the sign-in with: the code in it is worth nothing without what the host kept.
    private func google() async {
        guard !signingIn else { return }
        signingIn = true
        failure = nil
        defer { signingIn = false }
        do {
            let started = try await calendar.startGoogle()
            guard let page = CalendarEventSheet.web(started.url), let scheme = started.scheme else { throw UncloudError.notUncloud }
            let address = try await web.authenticate(using: page, callbackURLScheme: scheme, preferredBrowserSession: .shared)
            _ = try await calendar.finishGoogle(started, address: address, again: again != nil)
            if calendar.keeping == nil { dismiss() }
        } catch is CancellationError {
        } catch let error as ASWebAuthenticationSessionError where error.code == .canceledLogin {
            // Closed by the person: nothing was connected, and they know.
        } catch {
            failure = CalendarModel.words(error)
        }
    }
}

/// An address and app password for a CalDAV service, or a calendar's link.
private struct ConnectForm: View {
    let provider: CalendarProvider
    let again: CalendarAccount?
    let done: () -> Void
    @Environment(CalendarModel.self) private var calendar
    @State private var address = ""
    @State private var password = ""
    @State private var server = ""
    @State private var username = ""
    @State private var link = ""
    @State private var name = ""
    @State private var connecting = false
    @State private var failure: String?
    @FocusState private var focus: Field?
    @ScaledMetric private var label = 92.0

    private enum Field { case address, password, server, username, link, name }

    private var feed: Bool { provider.kind == "feed" }
    private var custom: Bool { provider.id == "custom" }
    /// Zoho answers at another address in each part of the world.
    private var asksServer: Bool { custom || provider.id == "zoho" }
    private var ready: Bool { feed ? !trimmed(link).isEmpty : !trimmed(address).isEmpty && !password.isEmpty && (!custom || !trimmed(server).isEmpty) }

    var body: some View {
        Form {
            Section {
                if feed {
                    field("Link", $link, .link, type: .URL, prompt: "https://")
                    field("Name", $name, .name, prompt: "Optional", plain: true)
                } else {
                    field("Address", $address, .address, type: .emailAddress, prompt: "you@example.com")
                    line("Password") {
                        SecureField("Password", text: $password, prompt: Text(custom ? "Required" : "App password"))
                            .focused($focus, equals: .password)
                            .submitLabel(asksServer ? .next : .go)
                            .onSubmit { if asksServer { focus = .server } else { connect() } }
                    }
                    if asksServer { field("Server", $server, .server, type: .URL, prompt: "caldav.example.com") }
                    if custom { field("Username", $username, .username, prompt: "If it isn’t the address") }
                }
            } footer: {
                VStack(alignment: .leading, spacing: 8) {
                    if !custom, failure?.contains(provider.hint) != true { Text(Self.hint(provider.hint)) }
                    if let failure { Text(Self.hint(failure)).foregroundStyle(.red) }
                }
            }
        }
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                if connecting { ProgressView() } else { Button("Connect") { connect() }.disabled(!ready) }
            }
        }
        .disabled(connecting)
        .interactiveDismissDisabled(connecting)
        .onAppear {
            address = feed ? "" : again?.address ?? address
            name = again?.name ?? name
            server = again?.server ?? provider.server ?? server
            if let given = again?.username, given != again?.address { username = given }
            focus = feed ? .link : again == nil ? .address : .password
        }
    }

    private func field(_ title: String, _ text: Binding<String>, _ here: Field, type: UIKeyboardType = .default, prompt: String,
                       plain: Bool = false) -> some View {
        line(title) {
            TextField(title, text: text, prompt: Text(prompt))
                .focused($focus, equals: here)
                .keyboardType(type)
                .textInputAutocapitalization(plain ? .sentences : .never)
                .autocorrectionDisabled(!plain)
                .submitLabel(here == .address ? .next : .go)
                .onSubmit { if here == .address { focus = .password } else { connect() } }
        }
    }

    /// What a field is for, and the field, each in line with those above and below it.
    private func line(_ title: String, @ViewBuilder _ field: () -> some View) -> some View {
        HStack(spacing: 12) {
            Text(title).frame(width: label, alignment: .leading).accessibilityHidden(true)
            field()
        }
    }

    private func trimmed(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    private func connect() {
        guard ready, !connecting else { return }
        connecting = true
        failure = nil
        let (server, username, name) = (trimmed(server), trimmed(username), trimmed(name))
        let connection = feed
            ? CalendarConnection(provider: provider.id, link: trimmed(link), name: name.isEmpty ? nil : name)
            : CalendarConnection(provider: provider.id, address: trimmed(address), password: password,
                                 // One connected again is the same one only from the same place.
                                 server: asksServer ? (server.isEmpty || server == provider.server ? nil : server) : again?.server,
                                 username: username.isEmpty ? nil : username)
        Task {
            defer { connecting = false }
            do {
                _ = try await calendar.connect(connection, again: again != nil)
                done()
            } catch is CancellationError {
            } catch {
                failure = CalendarModel.words(error)
            }
        }
    }

    /// A hint as the host words it, with the page it names to make a password on opening from it.
    private static func hint(_ text: String) -> AttributedString {
        var hint = AttributedString(text)
        if let site = hint.range(of: "account.apple.com") { hint[site].link = URL(string: "https://account.apple.com/") }
        return hint
    }
}
