import SwiftUI
import UncloudKit

/// When an account's mail leaves the provider's server, once Uncloud has a copy and a backup holds it (docs/mail.md,
/// Removing mail from the provider): never, right away, after 7 or 30 days, or after as many hours, days, weeks, months
/// or years as somebody says. How many messages a choice takes off is said before it's saved, and only a yes saves it.
/// Not offered while backups are off, and with it on already, only Never is offered then, as in the web app.
struct MailRemovalView: View {
    let account: MailAccount
    @Environment(MailModel.self) private var mail: MailModel?
    @Environment(\.dismiss) private var dismiss
    @State private var choice: Choice = .never
    @State private var amount = 3
    @State private var unit = "months"
    /// Whether the host's backups are on, once it's known.
    @State private var backups: Bool?
    /// What saving would do, asked before it's saved.
    @State private var question: String?
    @State private var busy = false
    @State private var failure: String?

    enum Choice: Hashable { case never, now, week, month, own }

    private var service: String { account.serviceName }
    private var current: MailRemoval { account.removal }

    /// The choice saved now.
    private var saved: Choice {
        switch (current.unit, current.amount) {
        case ("never", _): .never
        case (_, 0): .now
        case ("days", 7): .week
        case ("days", 30): .month
        default: .own
        }
    }

    /// Backups are off, so only Never can be saved: the choice saved now stays shown, and no other is offered.
    private var backupsOff: Bool { backups == false }

    private func offered(_ each: Choice) -> Bool { !backupsOff || each == .never || each == saved }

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
            if backups == false && !current.isOn {
                Section {
                    LabeledContent("Remove from \(service) after it’s copied", value: current.choiceWords)
                } footer: {
                    Text(Self.backupsFirst)
                }
            } else {
                Section {
                    Picker("Remove", selection: $choice) {
                        Text("Never").tag(Choice.never)
                        if offered(.now) { Text("Right away").tag(Choice.now) }
                        if offered(.week) { Text("After 7 days").tag(Choice.week) }
                        if offered(.month) { Text("After 30 days").tag(Choice.month) }
                        if offered(.own) { Text("After…").tag(Choice.own) }
                    }
                    .pickerStyle(.inline)
                    .labelsHidden()
                    if choice == .own {
                        // On one line, or with large text, "after it arrives" under the number and its unit.
                        ViewThatFits(in: .horizontal) {
                            HStack {
                                amountField
                                unitPicker
                                arrives
                                Spacer(minLength: 0)
                            }
                            VStack(alignment: .leading) {
                                HStack {
                                    amountField
                                    unitPicker
                                    Spacer(minLength: 0)
                                }
                                arrives
                            }
                        }
                        .disabled(backupsOff)
                    }
                } header: {
                    Text("Remove from \(service) after it’s copied")
                } footer: {
                    if backupsOff {
                        Text("Uncloud’s backups are off, so no more mail will be removed from \(service) until they’re back on. An admin can turn them on in Settings, under Backup.")
                    } else {
                        Text("Mail is only removed from \(service) once it’s copied here and backed up. Drafts are never removed, and you can still read, search and reply to everything here.")
                    }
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
        .readableWidth()
        .navigationTitle(account.address)
        .navigationBarTitleDisplayMode(.inline)
        .task { await start() }
        .onChange(of: mail == nil) { _, off in
            if off { dismiss() }
        }
        .alert("Remove from \(service)?", isPresented: Binding(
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

    /// The number in a time of one's own, which looks like a field to type in.
    private var amountField: some View {
        TextField("How Many", value: $amount, format: .number)
            .keyboardType(.numberPad)
            .textFieldStyle(.roundedBorder)
            .multilineTextAlignment(.trailing)
            .frame(minWidth: 56, maxWidth: 88)
            .accessibilityLabel("How many")
    }

    private var unitPicker: some View {
        Picker("Hours, days, weeks, months or years", selection: $unit) {
            ForEach(MailRemoval.units, id: \.self) { Text($0).tag($0) }
        }
        .labelsHidden()
        .fixedSize()
    }

    private var arrives: some View {
        Text("after it arrives")
            .foregroundStyle(.secondary)
    }

    /// What's chosen now, and whether backups are on, which decides what's offered. A time of one's own starts from
    /// the one chosen now, as the web app's does.
    private func start() async {
        let removal = current
        choice = saved
        if removal.isOn && removal.amount > 0 {
            amount = removal.amount
            unit = removal.unit
        }
        guard let mail else { return }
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
        guard let mail else { return }
        busy = true
        defer { busy = false }
        do {
            let id = account.id
            let count = try await mail.ask { try await $0.mailRemovalCount(account: id, unit: chosen.unit, amount: chosen.amount) }
            backups = count.backups
            guard count.backups else {
                failure = Self.backupsFirst
                return
            }
            question = count.question(service: service)
        } catch {
            failure = MailModel.words(error)
        }
    }

    private func save() async {
        guard let chosen, let mail else { return }
        busy = true
        defer { busy = false }
        do {
            let id = account.id
            _ = try await mail.ask { try await $0.setMailRemoval(account: id, unit: chosen.unit, amount: chosen.amount) }
            await mail.loadAccounts()
            // Back to the accounts, which say what it is now.
            dismiss()
        } catch {
            failure = MailModel.words(error)
        }
    }

    /// As the web app says it.
    private static let backupsFirst =
        "Uncloud’s backups need to be on first, so there’s always a second copy of mail removed from your provider. An admin can turn them on in Settings, under Backup."
}
