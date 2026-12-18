import SwiftUI
import UncloudKit

/// Making or changing an event of Uncloud's own calendar (docs/calendar.md, The iPhone app), as the user chose from drawn
/// ones: its name and place, when, how it repeats, who's invited, its reminders, whether it counts as busy, and its notes.
struct CalendarEventForm: View {
    /// The one being changed, as it was opened; nil for a new one.
    let editing: CalendarEventWhole?
    @Environment(CalendarModel.self) private var calendar
    @Environment(\.dismiss) private var dismiss
    @State private var draft: EventDraft
    /// As it was, for what's changed to be told apart.
    @State private var was: EventDraft
    /// The new one's own id, the same each time it's sent, so one sent twice is made once.
    @State private var id = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
    @State private var saving = false
    @State private var failure: String?
    /// Where invitations can go from: none without Mail. Nil until it's known.
    @State private var senders: [GuestSender]?
    /// Whether its guests are told what's changed, once that's been asked.
    @State private var tell: Bool?
    @State private var askingTell = false
    @State private var askingWhich = false
    /// The version it was opened as: a change made elsewhere meanwhile is refused, not written over.
    @State private var version: String?
    /// A new one was sent as this and no answer came: it may have been made, and is asked for again by its id.
    @State private var submitted: EventDraft?

    init(editing: CalendarEventWhole?, draft: EventDraft) {
        self.editing = editing
        _draft = State(initialValue: draft)
        _was = State(initialValue: draft)
        _version = State(initialValue: editing?.version)
    }

    private var zone: TimeZone { TimeZone(identifier: draft.zone) ?? .current }
    /// Kept from another calendar, its guests are as they were invited from there.
    private var ours: Bool { editing?.invitedHere ?? true }
    /// Guests who were invited and still are, who'd be told it's changed.
    private var staying: Int { ours ? was.guests.filter { guest in draft.guests.contains { $0.id == guest.id } }.count : 0 }
    private var inviting: Bool { !draft.newGuests(than: editing == nil ? nil : was).isEmpty }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("Title", text: $draft.title, axis: .vertical)
                        .font(.title3.weight(.semibold))
                        .submitLabel(.next)
                    TextField("Location or call link", text: $draft.location)
                        .textContentType(.fullStreetAddress)
                }
                Section {
                    Toggle("All day", isOn: Binding(get: { draft.allDay }) { allDay in
                        guard allDay != draft.allDay else { return }
                        draft.allDay = allDay
                        if !allDay, draft.endDay == draft.day, draft.endTime <= draft.time { draft.endTime = min(draft.time + 60, Reminding.day - 1) }
                        guard let reminders = draft.reminders else { return }
                        // Back as it was, they're as they were, unless they've been chosen since.
                        if allDay == was.allDay, let had = was.reminders, reminders == Reminding.toward(allDay: !allDay, had) {
                            draft.reminders = had
                        } else {
                            draft.reminders = Reminding.toward(allDay: allDay, reminders)
                        }
                    })
                    when("Starts", start: true)
                    when("Ends", start: false)
                    if !draft.allDay, zone.identifier != TimeZone.current.identifier {
                        Text(Self.place(zone)).font(.footnote).foregroundStyle(.secondary)
                    }
                } footer: {
                    if let problem = draft.problem { Text(problem).foregroundStyle(.red) }
                }
                Section {
                    NavigationLink {
                        RepeatChoice(rule: $draft.repeat, day: draft.day)
                    } label: {
                        LabeledContent("Repeat", value: Self.repeatWords(draft.repeat))
                    }
                    if ours {
                        NavigationLink {
                            GuestsChoice(guests: $draft.guests, senders: senders)
                        } label: {
                            LabeledContent("Guests", value: draft.guests.isEmpty ? "None" : draft.guests.count.formatted())
                        }
                        if let senders, senders.count > 1, draft.guests.contains(where: { $0.user == nil }) {
                            Picker("Send invitations from", selection: Binding(get: { senders.first { $0.address == draft.from }?.address ?? senders[0].address },
                                                                               set: { draft.from = $0 })) {
                                ForEach(senders, id: \.address) { Text($0.address).tag($0.address) }
                            }
                        }
                    }
                    NavigationLink {
                        ReminderChoice(reminders: Binding(get: { draft.reminders ?? calendar.usualReminders ?? Reminding.usual },
                                                          set: { draft.reminders = $0 }), allDay: draft.allDay)
                    } label: {
                        LabeledContent("Reminder", value: Self.reminderWords(draft.reminders ?? calendar.usualReminders ?? Reminding.usual, allDay: draft.allDay))
                    }
                } footer: {
                    if senders?.isEmpty == true, draft.guests.contains(where: { $0.user == nil }) {
                        Text("To invite people by email, connect an email account.")
                    }
                }
                Section {
                    Toggle("Counts as busy", isOn: $draft.busy)
                }
                Section {
                    TextField("Notes", text: $draft.notes, axis: .vertical).lineLimit(4...)
                } footer: {
                    if let failure { Text(failure).foregroundStyle(.red) }
                }
            }
            .navigationTitle(editing == nil ? "New Event" : "Edit Event")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel", systemImage: "xmark") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if saving {
                        ProgressView()
                    } else {
                        Button(inviting ? "Save and Invite" : "Save", systemImage: "checkmark") { save() }
                            .disabled(draft.problem != nil)
                    }
                }
            }
            .disabled(saving)
            .interactiveDismissDisabled(saving || draft != was)
            .alert(staying == 1 ? "Tell your guest it’s changed?" : "Tell \(staying) guests it’s changed?", isPresented: $askingTell) {
                Button("Save and Tell Them") { told(true) }
                Button("Save Without Telling Them") { told(false) }
                Button("Cancel", role: .cancel) {}
            } message: {
                if let changed = Self.changedWhen(draft, was) { Text(changed) }
            }
            .confirmationDialog("Change which ones?", isPresented: $askingWhich, titleVisibility: .visible) {
                // How it repeats is of all of them, or of these on.
                if !draft.repeatsOtherwise(than: was) { Button("This One") { send(.one) } }
                Button("This One and Later") { send(.later) }
                Button("All of Them") { send(.all) }
            }
        }
        .task { senders = (try? await calendar.senders()) ?? [] }
        // Changed again since it was asked whether its guests are told: it's asked again.
        .onChange(of: draft) { tell = nil }
    }

    /// When it starts or ends, on its own clock: the day, and for one at a time, the time.
    private func when(_ title: String, start: Bool) -> some View {
        let date = Binding<Date> {
            Self.moment(start ? draft.day : draft.endDay, start ? draft.time : draft.endTime, in: zone)
        } set: { chosen in
            let (day, minutes) = Self.clock(chosen, in: zone)
            if start {
                draft = draft.starting(on: day, at: draft.allDay ? draft.time : minutes)
            } else {
                draft.endDay = day
                if !draft.allDay { draft.endTime = minutes }
            }
        }
        return DatePicker(title, selection: date, displayedComponents: draft.allDay ? .date : [.date, .hourAndMinute])
            .environment(\.timeZone, zone)
    }

    // MARK: Saving

    private func save() {
        guard !saving, draft.problem == nil else { return }
        failure = nil
        guard let editing else {
            saving = true
            Task {
                defer { saving = false }
                do {
                    // Asked again as it was first sent, it's made once; what's been changed here since is changed in it
                    // then, and nothing anybody changed elsewhere meanwhile is undone.
                    let sent = submitted ?? draft
                    let made = try await calendar.add(sent, id: id)
                    if submitted != nil {
                        guard var rest = draft.retryChanges(submitted: sent, current: EventDraft(of: made, here: calendar.zone)) else {
                            submitted = nil
                            failure = "It was made, and changed somewhere else since. Close this and look at it again."
                            return
                        }
                        if !rest.isEmpty {
                            rest.which = EventWhich.all.rawValue
                            rest.version = made.version
                            _ = try await calendar.change(made.id, rest)
                        }
                    }
                    submitted = nil
                    if (draft.reminders ?? calendar.usualReminders ?? Reminding.usual).isEmpty == false {
                        await PhoneReminders.shared.askFirstTime()
                    }
                    dismiss()
                } catch is CancellationError {
                } catch {
                    // A refusal it gave reasons for wasn't made; otherwise it may have been, a server that failed may have made it
                    // first, and the same id finds it.
                    if case .refused(let status, _)? = error as? UncloudError, status < 500 {} else if submitted == nil { submitted = draft }
                    failure = CalendarModel.words(error)
                }
            }
            return
        }
        if draft.changes(from: was).isEmpty { return dismiss() }
        // Guests who'll still be invited would see it's changed: whether they're told is asked first.
        if staying > 0, draft.seenChanges(from: was), tell == nil { return askingTell = true }
        if editing.event.repeating { askingWhich = true } else { send(.all) }
    }

    private func told(_ answer: Bool) {
        tell = answer
        if editing?.event.repeating == true { askingWhich = true } else { send(.all) }
    }

    private func send(_ which: EventWhich) {
        guard let editing else { return }
        var body = draft.changes(from: was)
        body.which = which.rawValue
        body.version = version
        if !was.guests.isEmpty { body.tell = tell ?? true }
        saving = true
        Task {
            defer { saving = false }
            do {
                _ = try await calendar.change(editing.id, body)
                if body.reminders?.isEmpty == false { await PhoneReminders.shared.askFirstTime() }
                dismiss()
            } catch is CancellationError {
            } catch {
                failure = CalendarModel.words(error)
                tell = nil
            }
        }
    }

    // MARK: Words and times

    static func repeatWords(_ rule: String?) -> String {
        guard let rule else { return "Never" }
        return Repeat(rule)?.title ?? "As it is"
    }

    static func reminderWords(_ reminders: [Int], allDay: Bool) -> String {
        switch reminders.count {
        case 0: "None"
        case 1: Reminding.words(reminders[0], allDay: allDay)
        default: "\(reminders.count) reminders"
        }
    }

    /// "Los Angeles time".
    static func place(_ zone: TimeZone) -> String {
        "\(zone.identifier.split(separator: "/").last.map { $0.replacingOccurrences(of: "_", with: " ") } ?? zone.identifier) time"
    }

    /// When it was and when it is now, where that's what changed.
    private static func changedWhen(_ now: EventDraft, _ was: EventDraft) -> String? {
        func words(_ draft: EventDraft) -> String {
            let zone = TimeZone(identifier: draft.zone) ?? .current
            if draft.allDay {
                let days = Date.FormatStyle(date: .abbreviated, time: .omitted, timeZone: zone)
                let first = moment(draft.day, 0, in: zone).formatted(days)
                return draft.endDay == draft.day ? first : "\(first) – \(moment(draft.endDay, 0, in: zone).formatted(days))"
            }
            let style = Date.FormatStyle(date: .abbreviated, time: .shortened, timeZone: zone)
            return "\(moment(draft.day, draft.time, in: zone).formatted(style)) – \(moment(draft.endDay, draft.endTime, in: zone).formatted(Date.FormatStyle(date: .omitted, time: .shortened, timeZone: zone)))"
        }
        let (before, after) = (words(was), words(now))
        return before == after ? nil : "It was \(before). It’s \(after)."
    }

    static func moment(_ day: CalendarDay, _ minutes: Int, in zone: TimeZone) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let civil = day.civil
        return calendar.date(from: DateComponents(year: civil.year, month: civil.month, day: civil.day, hour: minutes / 60, minute: minutes % 60))
            ?? day.start(in: zone)
    }

    static func clock(_ date: Date, in zone: TimeZone) -> (CalendarDay, Int) {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = calendar.dateComponents([.hour, .minute], from: date)
        return (CalendarDay(date, in: zone), (parts.hour ?? 0) * 60 + (parts.minute ?? 0))
    }
}

/// How an event comes back: one of those with a name, or a schedule of somebody's own.
private struct RepeatChoice: View {
    @Binding var rule: String?
    let day: CalendarDay
    @State private var own = false

    var body: some View {
        let now = Repeat(rule)
        List {
            Section {
                pick("Never", on: rule == nil) { rule = nil }
                ForEach(Repeat.Kind.allCases, id: \.self) { kind in
                    let one = Repeat(kind, from: day)
                    pick(one.title, on: now == one) { rule = one.text }
                }
                if rule == EventDraft.unsaid { pick("As it is", on: true) {} }
                pick(now.flatMap { $0.kind(on: day) == nil ? $0.title : nil } ?? "Custom…", on: now != nil && now?.kind(on: day) == nil) {
                    if now == nil || now?.kind(on: day) != nil {
                        var one = now ?? Repeat(.weeks, from: day)
                        one.every = 2
                        rule = one.text
                    }
                    own = true
                }
            }
        }
        .navigationTitle("Repeat")
        .navigationBarTitleDisplayMode(.inline)
        .navigationDestination(isPresented: $own) {
            OwnSchedule(schedule: Binding { Repeat(rule) ?? Repeat(.weeks, from: day) } set: { rule = $0.text }, day: day)
        }
    }

    private func pick(_ name: String, on: Bool, _ choose: @escaping () -> Void) -> some View {
        Button(action: choose) {
            HStack {
                Text(name).foregroundStyle(.primary)
                Spacer()
                if on { Image(systemName: "checkmark").foregroundStyle(.tint) }
            }
            .contentShape(.rect)
        }
        .accessibilityAddTraits(on ? .isSelected : [])
    }
}

/// How long before an event to be reminded of it: none, or up to five of those with a name, and any it has already. The
/// usual ones for new events too.
struct ReminderChoice: View {
    @Binding var reminders: [Int]
    let allDay: Bool

    var body: some View {
        let offered = Reminding.inOrder(Reminding.named(allDay: allDay) + reminders)
        List {
            Section {
                row("None", on: reminders.isEmpty) { reminders = [] }
            }
            Section {
                ForEach(offered, id: \.self) { minutes in
                    let on = reminders.contains(minutes)
                    row(Reminding.words(minutes, allDay: allDay), on: on) {
                        if on { reminders.removeAll { $0 == minutes } } else if reminders.count < Reminding.most { reminders = Reminding.inOrder(reminders + [minutes]) }
                    }
                    .disabled(!on && reminders.count >= Reminding.most)
                }
            } footer: {
                if reminders.count >= Reminding.most { Text("Up to \(Reminding.most).") }
            }
        }
        .navigationTitle("Reminder")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func row(_ name: String, on: Bool, _ choose: @escaping () -> Void) -> some View {
        Button(action: choose) {
            HStack {
                Text(name).foregroundStyle(.primary)
                Spacer()
                if on { Image(systemName: "checkmark").foregroundStyle(.tint) }
            }
            .contentShape(.rect)
        }
        .accessibilityAddTraits(on ? .isSelected : [])
    }
}

/// Who's invited: people at home who have Calendar, offered as a name is typed, and anybody by their address, from the
/// person's mail or typed whole.
private struct GuestsChoice: View {
    @Binding var guests: [GuestChoice]
    let senders: [GuestSender]?
    @Environment(CalendarModel.self) private var calendar
    @State private var typed = ""
    /// What was offered, and for what.
    @State private var offers: (query: String, people: [GuestOffer])?
    @FocusState private var typing: Bool

    private var query: String { typed.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        let offered = offers?.query == query ? offers?.people ?? [] : []
        let address = GuestChoice(typed: query)
        List {
            Section {
                TextField("Name or email address", text: $typed)
                    .focused($typing)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .keyboardType(.emailAddress)
                    .submitLabel(.done)
                    .onSubmit { if let address { add(address) } }
            } footer: {
                if senders?.isEmpty == true, address != nil || guests.contains(where: { $0.user == nil }) {
                    Text("To invite people by email, connect an email account.")
                }
            }
            if query.isEmpty {
                if !guests.isEmpty {
                    Section("Invited") { ForEach(guests) { person($0.title, $0.user == nil ? $0.email : nil, $0, home: $0.user != nil) } }
                }
            } else {
                if let address, !offered.contains(where: { $0.id == address.id }) {
                    Section { person(address.title, address.name == nil ? nil : address.email, address, home: false) }
                }
                let home = offered.filter { $0.user != nil }
                if !home.isEmpty {
                    Section("At home") { ForEach(home) { person($0.name ?? "Somebody", nil, $0.choice, home: true) } }
                }
                let mail = offered.filter { $0.user == nil }
                if !mail.isEmpty {
                    Section("From your mail") { ForEach(mail) { person($0.name ?? $0.email ?? "", $0.name == nil ? nil : $0.email, $0.choice, home: false) } }
                }
            }
        }
        .navigationTitle("Guests")
        .navigationBarTitleDisplayMode(.inline)
        // A moment after typing pauses, as Mail's addresses are.
        .task(id: query) {
            guard !query.isEmpty, GuestChoice(typed: query) == nil else { return }
            try? await Task.sleep(for: .milliseconds(200))
            if Task.isCancelled { return }
            if let people = try? await calendar.guestOffers(query), !Task.isCancelled { offers = (query, people) }
        }
        .onAppear { if guests.isEmpty { typing = true } }
    }

    private func person(_ name: String, _ detail: String?, _ choice: GuestChoice, home: Bool) -> some View {
        let on = guests.contains { $0.id == choice.id }
        return Button {
            if on { guests.removeAll { $0.id == choice.id } } else { add(choice) }
        } label: {
            HStack(spacing: 12) {
                Image(systemName: on ? "checkmark.circle.fill" : "circle")
                    .font(.title2)
                    .foregroundStyle(on ? AnyShapeStyle(.tint) : AnyShapeStyle(.tertiary))
                Text(String(name.prefix(1)).uppercased())
                    .font(.subheadline.weight(.bold))
                    .frame(width: 32, height: 32)
                    .background(home ? AnyShapeStyle(.tint.opacity(0.2)) : AnyShapeStyle(.fill.tertiary), in: .circle)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(name).foregroundStyle(.primary)
                    if let detail { Text(detail).font(.subheadline).foregroundStyle(.secondary) }
                }
                Spacer(minLength: 0)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
    }

    private func add(_ choice: GuestChoice) {
        guard !guests.contains(where: { $0.id == choice.id }) else { return }
        guests.append(choice)
        typed = ""
    }
}
