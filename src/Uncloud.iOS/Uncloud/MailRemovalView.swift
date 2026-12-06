import SwiftUI
import UncloudKit

/// When an account's mail leaves the provider's server, once Uncloud has a copy and a backup holds it (docs/mail.md,
/// Removing mail from the provider): never, right away, after 7 or 30 days, or after as many hours, days, weeks, months
/// or years as somebody says. How many messages a choice takes off is said before it's saved, and only a yes saves it.
/// Not offered while backups are off.
struct MailRemovalView: View {
    let account: MailAccount
    @Environment(MailModel.self) private var mail
    @State private var choice: Choice = .never
    @State private var amount = 3
    @State private var unit = "months"
    /// Whether the host's backups are on, once it's known.
    @State private var backups: Bool?
    /// What saving would do, asked before it's saved.
    @State private var question: String?
    @State private var busy = false
    @State private var failure: String?
    /// What was saved here, which the account the list gave doesn't know yet.
    @State private var saved: MailRemoval?

    enum Choice: Hashable { case never, now, week, month, own }

    private var service: String { account.serviceName }
    private var current: MailRemoval { saved ?? account.removal }

    private var chosen: MailRemoval? {
        switch choice {
        case .never: .never
        case .now: MailRemoval(unit: "hours", amount: 0)
        case .week: MailRemoval(unit: "days", amount: 7)
        case .month: MailRemoval(unit: "days", amount: 30)
        case .own: (1...MailRemoval.most).contains(amount) ? MailRemoval(unit: unit, amount: amount) : nil
        }
    }

    var body: some View {
        Form {
            Section {
                Text(current.words(service: service))
            }
            if backups == false && !current.isOn {
                Section {
                    Text("Uncloud can remove mail from \(service) once it’s copied, but its backups have to be on first, so there’s always another copy. An administrator turns them on in Uncloud’s Settings.")
                        .foregroundStyle(.secondary)
                }
            } else {
                Section {
                    Picker("Remove", selection: $choice) {
                        Text("Never").tag(Choice.never)
                        Text("Right Away").tag(Choice.now)
                        Text("After 7 Days").tag(Choice.week)
                        Text("After 30 Days").tag(Choice.month)
                        Text("After…").tag(Choice.own)
                    }
                    .pickerStyle(.inline)
                    .labelsHidden()
                    if choice == .own {
                        HStack {
                            TextField("How Many", value: $amount, format: .number)
                                .keyboardType(.numberPad)
                                .frame(maxWidth: 80)
                            Picker("Hours, days, weeks, months or years", selection: $unit) {
                                ForEach(MailRemoval.units, id: \.self) { Text($0).tag($0) }
                            }
                            .labelsHidden()
                            Text("after it arrives")
                                .foregroundStyle(.secondary)
                        }
                    }
                } header: {
                    Text("Remove from \(service) after it’s copied")
                } footer: {
                    Text("Mail leaves \(service) only once Uncloud has copied it and a nightly backup holds it, so the space is free there. Drafts stay. It’s still here to read, search and reply to, and in Uncloud’s backups.")
                }
                Section {
                    Button {
                        Task { await review() }
                    } label: {
                        if busy { ProgressView() } else { Text("Save") }
                    }
                    .disabled(busy || chosen == nil || chosen.map { $0.same(as: current) } == true)
                }
            }
            if let failure {
                Section {
                    Text(failure)
                        .foregroundStyle(.red)
                }
            }
        }
        .navigationTitle(account.address)
        .navigationBarTitleDisplayMode(.inline)
        .task { await start() }
        .alert("Remove Mail from \(service)?", isPresented: Binding(
            get: { question != nil },
            set: { if !$0 { question = nil } })) {
            Button("Remove", role: .destructive) {
                Task { await save() }
            }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(question ?? "")
        }
    }

    /// What's chosen now, and whether backups are on, which decides what's offered.
    private func start() async {
        let removal = current
        switch (removal.unit, removal.amount) {
        case ("never", _): choice = .never
        case (_, 0): choice = .now
        case ("days", 7): choice = .week
        case ("days", 30): choice = .month
        default:
            choice = .own
            amount = removal.amount
            unit = removal.unit
        }
        let id = account.id
        backups = (try? await mail.ask { try await $0.mailRemovalCount(account: id) })?.backups
    }

    /// Never is saved at once. Anything else asks first how many messages it takes off the server, and is saved only
    /// once that's agreed to.
    private func review() async {
        guard let chosen else { return }
        failure = nil
        guard chosen.isOn else {
            await save()
            return
        }
        busy = true
        defer { busy = false }
        do {
            let id = account.id
            let count = try await mail.ask { try await $0.mailRemovalCount(account: id, unit: chosen.unit, amount: chosen.amount) }
            backups = count.backups
            guard count.backups else {
                failure = "Uncloud’s backups have to be on first, so there’s always another copy of what leaves \(service). An administrator turns them on in Uncloud’s Settings."
                return
            }
            question = count.question(service: service)
        } catch {
            failure = MailModel.words(error)
        }
    }

    private func save() async {
        guard let chosen else { return }
        busy = true
        defer { busy = false }
        do {
            let id = account.id
            let changed = try await mail.ask { try await $0.setMailRemoval(account: id, unit: chosen.unit, amount: chosen.amount) }
            saved = changed.removal
            await mail.loadAccounts()
        } catch {
            failure = MailModel.words(error)
        }
    }
}
