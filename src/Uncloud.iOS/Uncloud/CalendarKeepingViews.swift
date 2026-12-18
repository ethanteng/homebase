import SwiftUI
import UncloudKit

/// What becomes of a connected account's events (docs/calendar.md, Keeping events), as the web app asks it: whether they're
/// added to Uncloud's own calendar, and whether past ones are deleted from the provider. Asked once, after connecting, and
/// changed on the account's page in Settings.
enum KeepingWords {
    static let usual = CalendarDeleting(unit: "days", amount: 30)
    /// The ones offered by name. Anything else is so many of somebody's own, chosen on the web.
    static let named: [(words: String, deleting: CalendarDeleting)] = [
        ("As soon as they’re over", CalendarDeleting(unit: "hours", amount: 0)),
        ("After 7 days", CalendarDeleting(unit: "days", amount: 7)),
        ("After 30 days", usual),
        ("After a year", CalendarDeleting(unit: "years", amount: 1)),
    ]
    static let backupsFirst = "Uncloud’s backups have to be on first. An admin can turn them on in Settings, under Backup."

    /// "30 days", "1 year".
    static func long(_ deleting: CalendarDeleting) -> String {
        "\(deleting.amount.formatted()) \(deleting.amount == 1 ? String(deleting.unit.dropLast()) : deleting.unit)"
    }

    static func words(_ deleting: CalendarDeleting) -> String {
        if deleting.isNever { return "Never" }
        return named.first { $0.deleting == deleting }?.words ?? "After \(long(deleting))"
    }

    /// "4,212 events", "1 past event".
    static func events(_ count: Int64, _ kind: String = "") -> String {
        "\(count.formatted()) \(kind)\(count == 1 ? "event" : "events")"
    }

    static func service(_ account: CalendarAccount) -> String { account.service ?? account.providerName }
}

/// Deleting past events, asked before it's done: what goes, and what stays; or, where they aren't being added to Uncloud,
/// that they're lost.
struct DeletingQuestion: Equatable, Identifiable {
    let service: String
    let count: Int64
    let deleting: CalendarDeleting
    let adding: Bool

    var id: String { "\(count) \(deleting.unit) \(deleting.amount) \(adding)" }

    var title: String {
        adding ? (count > 0 ? "Delete \(KeepingWords.events(count, "past ")) from \(service)?" : "Delete past events from \(service)?")
            : (count > 0 ? "Lose \(KeepingWords.events(count)) for good?" : "Lose past events for good?")
    }

    var message: String {
        let when = deleting.amount == 0 ? "as soon as they’re over" : "\(KeepingWords.long(deleting)) after they end"
        let stay = "Meetings you invited people to, and repeating events that haven’t ended, stay in \(service). If you share these calendars, what’s deleted goes for everyone."
        guard adding else {
            return "They’ll be deleted from \(service)\(count > 0 ? "" : " \(when)"), and you haven’t added them to Uncloud. This can’t be undone. \(stay)"
        }
        let first = count > 0
            ? "\(count == 1 ? "It’s deleted after Uncloud’s next backup, and stays" : "They’re deleted after Uncloud’s next backup, and stay") in Uncloud. Others follow, \(when)."
            : "They’re deleted \(when), once a backup has them, and stay in Uncloud."
        return "\(first) \(stay)"
    }
}

extension View {
    /// The question, with what it answers: deleting, or adding them first, or deleting for good.
    func deletingQuestion(_ question: Binding<DeletingQuestion?>, answer: @escaping (_ adding: Bool, _ deleting: CalendarDeleting, _ lose: Bool) -> Void,
                          cancelled: @escaping () -> Void = {}) -> some View {
        alert(question.wrappedValue?.title ?? "", isPresented: Binding(get: { question.wrappedValue != nil }, set: { if !$0 { question.wrappedValue = nil } }),
              presenting: question.wrappedValue) { asked in
            if asked.adding {
                Button("Delete from \(asked.service)", role: .destructive) { answer(true, asked.deleting, false) }
            } else {
                Button("Add to Uncloud, Then Delete") { answer(true, asked.deleting, false) }
                Button("Delete for Good", role: .destructive) { answer(false, asked.deleting, true) }
            }
            Button("Cancel", role: .cancel) { cancelled() }
        } message: { asked in
            Text(asked.message)
        }
    }
}

/// Asked right after connecting, with the real numbers on it, as the user chose: add its events to Uncloud, on to start
/// with, and delete past ones from the provider, off.
struct KeepingStep: View {
    let id: String
    let done: () -> Void
    @Environment(CalendarModel.self) private var calendar
    @State private var adding = true
    @State private var deleting: CalendarDeleting?
    @State private var count: Int64?
    @State private var question: DeletingQuestion?
    @State private var saving = false
    @State private var failure: String?
    @State private var started = false

    var body: some View {
        let account = calendar.accounts?.first { $0.id == id } ?? calendar.keeping
        Form {
            if let account, let keeping = account.keeping {
                let service = KeepingWords.service(account)
                let copied = !account.filling
                Section {
                    Toggle(isOn: $adding) {
                        Text("Add events to Uncloud")
                        Text(copied ? KeepingWords.events(keeping.events) : CalendarAccountView.copyState(account.copy))
                    }
                } header: {
                    Text(account.title(calendar.calendars(of: id)))
                }
                if keeping.canDelete {
                    Section {
                        Toggle(isOn: Binding(get: { deleting != nil }, set: { deleting = $0 ? KeepingWords.usual : nil })) {
                            Text("Delete past events from \(service)")
                            if !keeping.backups {
                                Text(KeepingWords.backupsFirst)
                            } else if deleting != nil {
                                Text(count.map { "\(KeepingWords.events($0)) so far" } ?? (copied ? "Counting…" : ""))
                            }
                        }
                        .disabled(!keeping.backups)
                        if let chosen = deleting {
                            Picker("When", selection: Binding(get: { chosen }, set: { deleting = $0 })) {
                                ForEach(KeepingWords.named, id: \.deleting) { Text($0.words).tag($0.deleting) }
                                if !KeepingWords.named.contains(where: { $0.deleting == chosen }) { Text(KeepingWords.words(chosen)).tag(chosen) }
                            }
                        }
                    } footer: {
                        if deleting != nil, !adding {
                            VStack(alignment: .leading, spacing: 8) {
                                Text("You’ll lose these events. They’re not being added to Uncloud, so deleting them from \(service) deletes them for good.")
                                    .foregroundStyle(.red)
                                Button("Add Them to Uncloud") { adding = true }.font(.footnote.weight(.semibold))
                            }
                        }
                    }
                }
                if let failure { Section { Text(failure).foregroundStyle(.red) } }
            } else {
                ProgressView().frame(maxWidth: .infinity)
            }
        }
        .navigationTitle(account.map(KeepingWords.service) ?? "")
        .navigationBarTitleDisplayMode(.inline)
        .navigationBarBackButtonHidden()
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                if saving { ProgressView() } else { Button("Done", systemImage: "checkmark") { finish(account) }.disabled(account == nil) }
            }
        }
        .interactiveDismissDisabled()
        .disabled(saving)
        .deletingQuestion($question) { adding, deleting, lose in
            self.adding = adding
            save(account, adding: adding, deleting: deleting, lose: lose)
        }
        .onAppear {
            guard !started, let keeping = account?.keeping else { return }
            started = true
            adding = keeping.adding
            deleting = keeping.deleting.isNever ? nil : keeping.deleting
        }
        // How many there'd be, once they're all copied.
        .task(id: "\(deleting?.unit ?? "never") \(deleting?.amount ?? 0) \(account?.filling == false)") {
            count = nil
            guard let account, let deleting, !account.filling else { return }
            count = try? await calendar.past(account, deleting: deleting)
        }
        // While it's being copied, how far that's got.
        .task {
            while !Task.isCancelled, (calendar.accounts?.first(where: { $0.id == id }) ?? calendar.keeping)?.filling ?? false {
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled { await calendar.load() }
            }
        }
    }

    private func finish(_ account: CalendarAccount?) {
        guard let account, let keeping = account.keeping else { return done() }
        if let deleting {
            question = DeletingQuestion(service: KeepingWords.service(account), count: count ?? 0, deleting: deleting, adding: adding)
        } else if adding == keeping.adding, keeping.deleting.isNever {
            done()
        } else {
            save(account, adding: adding, deleting: .never, lose: false)
        }
    }

    private func save(_ account: CalendarAccount?, adding: Bool, deleting: CalendarDeleting, lose: Bool) {
        guard let account else { return }
        saving = true
        failure = nil
        Task {
            defer { saving = false }
            do {
                try await calendar.keep(account, adding: adding, deleting: deleting, lose: lose)
                done()
            } catch is CancellationError {
            } catch {
                failure = CalendarModel.words(error)
            }
        }
    }
}

/// The same two choices on an account's page, each kept as it's made.
struct KeepingSection: View {
    let account: CalendarAccount
    let keeping: CalendarAccount.Keeping
    let calendar: CalendarModel
    @State private var question: DeletingQuestion?
    @State private var busy = false
    @State private var failure: String?

    var body: some View {
        let service = KeepingWords.service(account)
        let on = !keeping.deleting.isNever
        Section {
            Toggle("Add events to Uncloud", isOn: Binding(get: { keeping.adding }) { adding in
                // Turned off while past ones are deleted, it's asked first: they'd be lost.
                if !adding, on { ask(keeping.deleting, adding: false) } else { keep(adding: adding) }
            })
            .disabled(busy)
            if keeping.canDelete {
                Picker("Delete past events from \(service)", selection: Binding(get: { keeping.deleting }) { next in
                    if next.isNever { keep(deleting: next) } else { ask(next, adding: keeping.adding) }
                }) {
                    Text("Never").tag(CalendarDeleting.never)
                    ForEach(KeepingWords.named, id: \.deleting) { Text($0.words).tag($0.deleting) }
                    if on, !KeepingWords.named.contains(where: { $0.deleting == keeping.deleting }) {
                        Text(KeepingWords.words(keeping.deleting)).tag(keeping.deleting)
                    }
                }
                .pickerStyle(.navigationLink)
                .disabled(busy || (!keeping.backups && !on))
            }
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                if keeping.kept > 0 { Text("\(KeepingWords.events(keeping.kept)) only in Uncloud") }
                if keeping.canDelete, !keeping.backups {
                    Text(on && keeping.adding ? "Nothing more is deleted while Uncloud’s backups are off." : on ? "" : KeepingWords.backupsFirst)
                }
                if on, !keeping.adding {
                    Text("Past events deleted from \(service) are lost. They’re not being added to Uncloud.").foregroundStyle(.red)
                    Button("Add Them to Uncloud") { keep(adding: true) }.font(.footnote.weight(.semibold))
                }
                if let failure { Text(failure).foregroundStyle(.red) }
            }
        }
        .deletingQuestion($question) { adding, deleting, lose in
            save(adding: adding, deleting: deleting, lose: lose)
        }
    }

    /// Asked once it's known how many there'd be.
    private func ask(_ deleting: CalendarDeleting, adding: Bool) {
        busy = true
        failure = nil
        Task {
            defer { busy = false }
            do {
                let count = try await calendar.past(account, deleting: deleting)
                question = DeletingQuestion(service: KeepingWords.service(account), count: count, deleting: deleting, adding: adding)
            } catch is CancellationError {
            } catch {
                failure = CalendarModel.words(error)
            }
        }
    }

    private func keep(adding: Bool? = nil, deleting: CalendarDeleting? = nil) { save(adding: adding, deleting: deleting, lose: false) }

    private func save(adding: Bool?, deleting: CalendarDeleting?, lose: Bool) {
        busy = true
        failure = nil
        Task {
            defer { busy = false }
            do { try await calendar.keep(account, adding: adding, deleting: deleting, lose: lose) } catch is CancellationError {} catch {
                failure = CalendarModel.words(error)
            }
        }
    }
}

/// Uncloud's own calendar, in Settings above the accounts: its color, whether it's shown and counts as busy, and the
/// reminders new events start with.
struct OwnCalendarView: View {
    @Environment(\.calendars) private var calendar

    var body: some View {
        Form {
            if let calendar, let own = calendar.own {
                CalendarChoices(view: own, calendar: calendar)
                if let usual = calendar.usualReminders {
                    Section {
                        NavigationLink {
                            ReminderChoice(reminders: Binding(get: { calendar.usualReminders ?? usual }) { chosen in
                                Task { await calendar.setUsualReminders(chosen) }
                            }, allDay: false)
                        } label: {
                            LabeledContent("Remind me about new events", value: CalendarEventForm.reminderWords(usual, allDay: false))
                        }
                    }
                }
            }
        }
        .readableWidth()
        .navigationTitle("Uncloud")
        .navigationBarTitleDisplayMode(.inline)
    }
}
