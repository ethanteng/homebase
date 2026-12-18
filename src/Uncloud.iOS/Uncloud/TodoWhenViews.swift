import SwiftUI
import UncloudKit

/// When a to-do is for, in a form (docs/notes.md, The iPhone app): today, tomorrow, the end of the week, no day or a day
/// from a month; then a time on it, and how it comes back. Days gone by can't be picked.
struct WhenChoice: View {
    @Binding var when: TodoWhen
    /// Whether the host keeps a time and a repeat.
    let plans: Bool
    private let days = NoteDays()

    var body: some View {
        Section {
            HStack(spacing: 8) {
                ForEach(days.quick, id: \.name) { quick in chip(quick.name, quick.day) }
                chip(String(localized: "No Day"), nil)
            }
            .listRowInsets(EdgeInsets())
            .listRowBackground(Color.clear)
        }
        Section {
            MultiDatePicker("Day", selection: picked, in: days.today.start(in: .current)...)
                .tint(.accentColor)
        }
        if plans {
            Section {
                TimeRow(when: $when, today: days.today)
                RepeatRow(when: $when, today: days.today)
            }
        }
    }

    private func chip(_ name: String, _ its: CalendarDay?) -> some View {
        let on = its == when.day
        return Button { when = when.on(its) } label: {
            Text(name)
                .font(.subheadline.weight(on ? .semibold : .regular))
                .lineLimit(1)
                .minimumScaleFactor(0.8)
                .foregroundStyle(on ? Color.white : .primary)
                .frame(maxWidth: .infinity, minHeight: 44)
                .background(on ? AnyShapeStyle(.tint) : AnyShapeStyle(Color(.secondarySystemGroupedBackground)), in: .capsule)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
    }

    /// The month's own picker takes any number of days, none among them. Only the last picked counts.
    private var picked: Binding<Set<DateComponents>> {
        Binding {
            Set([when.day].compactMap(\.self).map { Calendar.current.dateComponents([.calendar, .era, .year, .month, .day], from: $0.start(in: .current)) })
        } set: { chosen in
            let all = chosen.compactMap { one in Calendar.current.date(from: one).map { CalendarDay($0, in: .current) } }
            if let new = all.first(where: { $0 != when.day }) ?? when.day { when = when.on(new) }
        }
    }
}

/// The time on its day, which is today until it's another. Nothing to choose from until one is wanted.
private struct TimeRow: View {
    @Binding var when: TodoWhen
    let today: CalendarDay

    var body: some View {
        HStack {
            Label("Time", systemImage: "clock").foregroundStyle(.primary)
            Spacer()
            if let minutes = when.time.flatMap(NoteDays.minutes) {
                DatePicker("Time", selection: Binding { Self.date(minutes) } set: { when.time = Self.text($0) }, displayedComponents: .hourAndMinute)
                    .labelsHidden()
                Button("No Time", systemImage: "xmark.circle.fill") { when.time = nil }
                    .labelStyle(.iconOnly)
                    .foregroundStyle(.secondary)
                    .buttonStyle(.plain)
            } else {
                Button("None") {
                    if when.day == nil { when.day = today }
                    when.time = suggested
                }
                .foregroundStyle(.secondary)
                .accessibilityLabel("Add a Time")
            }
        }
        // As high with a time as without, so nothing under it moves.
        .frame(minHeight: 36)
    }

    /// The next hour there is today, or 9 AM on another day.
    private var suggested: String {
        let hour = Calendar.current.component(.hour, from: .now)
        return when.day == today && hour < 23 ? Self.text(hour + 1, 0) : "09:00"
    }

    private static func date(_ minutes: Int) -> Date {
        Calendar.current.date(bySettingHour: minutes / 60, minute: minutes % 60, second: 0, of: .now) ?? .now
    }

    private static func text(_ date: Date) -> String {
        let at = Calendar.current.dateComponents([.hour, .minute], from: date)
        return text(at.hour ?? 0, at.minute ?? 0)
    }

    private static func text(_ hour: Int, _ minute: Int) -> String {
        (hour < 10 ? "0" : "") + "\(hour):" + (minute < 10 ? "0" : "") + "\(minute)"
    }
}

/// How it comes back: one of those with a name, or a schedule of somebody's own.
private struct RepeatRow: View {
    @Binding var when: TodoWhen
    let today: CalendarDay
    @State private var own = false

    private var day: CalendarDay { when.day ?? today }
    private var now: Repeat? { Repeat(when.repeats) }

    var body: some View {
        let now = now
        HStack {
            Label("Repeat", systemImage: "repeat").foregroundStyle(.primary)
            Spacer()
            Menu {
                pick("Never", on: now == nil) { when.repeats = nil }
                ForEach(Repeat.Kind.allCases, id: \.self) { kind in
                    let one = Repeat(kind, from: day)
                    pick(one.title, on: now == one) { when = TodoWhen(day: day, time: when.time, repeats: one.text) }
                }
                Divider()
                pick("Custom…", on: now != nil && now?.kind(on: day) == nil) {
                    if now?.kind(on: day) != nil || now == nil {
                        // Somewhere to start from that isn't one of those with a name: every other week.
                        var one = now ?? Repeat(.weeks, from: day)
                        one.every = 2
                        when = TodoWhen(day: day, time: when.time, repeats: one.text)
                    }
                    own = true
                }
            } label: {
                HStack(spacing: 6) {
                    Text(now?.title ?? "Never").multilineTextAlignment(.trailing)
                    Image(systemName: "chevron.up.chevron.down").font(.footnote)
                }
                .foregroundStyle(now == nil ? Color.secondary : .accentColor)
            }
        }
        .navigationDestination(isPresented: $own) {
            OwnSchedule(schedule: Binding { self.now ?? Repeat(.weeks, from: day) } set: { when.repeats = $0.text }, day: day)
        }
    }

    private func pick(_ name: String, on: Bool, _ choose: @escaping () -> Void) -> some View {
        Toggle(name, isOn: Binding(get: { on }, set: { _ in choose() }))
    }
}

/// Every so many days, weeks on some of their days, months or years, with a last day if there's to be one: a to-do's, or an
/// event's.
struct OwnSchedule: View {
    @Binding var schedule: Repeat
    let day: CalendarDay

    /// How far off a last day is to start choosing from.
    private static let endsIn = 90
    private var first: Int { Calendar.current.firstWeekday - 1 }

    var body: some View {
        Form {
            Section {
                Picker("Days, weeks, months or years", selection: Binding { schedule.unit } set: {
                    schedule = Repeat($0, from: day, every: schedule.every, until: schedule.until)
                }) {
                    Text("Days").tag(Repeat.Unit.days)
                    Text("Weeks").tag(Repeat.Unit.weeks)
                    Text("Months").tag(Repeat.Unit.months)
                    Text("Years").tag(Repeat.Unit.years)
                }
                .pickerStyle(.segmented)
                .listRowBackground(Color.clear)
                .listRowInsets(EdgeInsets())
            }
            Section {
                Stepper(value: $schedule.every, in: 1...99) { Text(every) }
                if schedule.unit == .weeks {
                    HStack(spacing: 4) { ForEach(0..<7, id: \.self) { weekday(($0 + first) % 7) } }
                        .listRowInsets(EdgeInsets(top: 8, leading: 12, bottom: 10, trailing: 12))
                        .listRowSeparator(.hidden)
                }
            }
            Section {
                Picker("Ends", selection: Binding { schedule.until != nil } set: { schedule.until = $0 ? day + Self.endsIn : nil }) {
                    Text("Never").tag(false)
                    Text("On").tag(true)
                }
                if let until = schedule.until {
                    DatePicker("Last Day", selection: Binding { until.start(in: .current) } set: { schedule.until = CalendarDay($0, in: .current) },
                               in: day.start(in: .current)..., displayedComponents: .date)
                }
            }
        }
        .listSectionSpacing(12)
        .contentMargins(.top, 8, for: .scrollContent)
        .navigationTitle("Repeat")
        .navigationBarTitleDisplayMode(.inline)
    }

    private var every: String {
        let one = switch schedule.unit { case .days: "day"; case .weeks: "week"; case .months: "month"; case .years: "year" }
        return schedule.every == 1 ? "Every \(one)" : "Every \(schedule.every) \(one)s"
    }

    private func weekday(_ number: Int) -> some View {
        let on = schedule.weekdays.contains(number)
        return Button {
            // The last of them stays: a week with no days in it isn't a schedule.
            if !on { schedule.weekdays.insert(number) } else if schedule.weekdays.count > 1 { schedule.weekdays.remove(number) }
        } label: {
            Text(Calendar.current.veryShortStandaloneWeekdaySymbols[number])
                .font(.body.weight(.semibold))
                .foregroundStyle(on ? Color.white : .primary)
                .frame(maxWidth: .infinity, minHeight: 44)
                .background(on ? AnyShapeStyle(.tint) : AnyShapeStyle(Color(.secondarySystemFill)), in: .circle)
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Calendar.current.weekdaySymbols[number])
        .accessibilityAddTraits(on ? .isSelected : [])
    }
}

extension Repeat {
    /// Its words as something to choose says them: "Every Month on the 18th".
    var title: String {
        words().split(separator: " ").map { ["on", "the", "until"].contains($0) ? String($0) : $0.prefix(1).uppercased() + $0.dropFirst() }.joined(separator: " ")
    }
}

/// When something is for, chosen on its own: for a line of a note, or a to-do where it is.
struct WhenSheet: View {
    let plans: Bool
    /// Told what's been chosen, and what it was chosen from.
    let pick: (TodoWhen, TodoWhen) -> Void
    /// As it was when this was opened, whatever has become of it since.
    @State private var was: TodoWhen
    @State private var when: TodoWhen
    @Environment(\.dismiss) private var dismiss

    init(when: TodoWhen, plans: Bool, pick: @escaping (TodoWhen, TodoWhen) -> Void) {
        self.plans = plans
        self.pick = pick
        _was = State(initialValue: when)
        _when = State(initialValue: when)
    }

    var body: some View {
        NavigationStack {
            Form { WhenChoice(when: $when, plans: plans) }
                .listSectionSpacing(12)
                .contentMargins(.top, 8, for: .scrollContent)
                .navigationTitle("Day")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) { Button("Close", systemImage: "xmark") { dismiss() } }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("Done", systemImage: "checkmark") {
                            if when != was { pick(when, was) }
                            dismiss()
                        }
                    }
                }
        }
        .presentationDetents([.height(plans ? 640 : 520), .large])
    }
}
