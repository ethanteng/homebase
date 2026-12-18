import SwiftUI
import UncloudKit

/// The Calendar tab (docs/calendar.md, The iPhone app): every shown calendar together, a day at a time hour by hour, as a
/// list or by the month, and by the week where there's room; an event opened over it; and the person's booking links
/// behind a button. Events are changed in each provider's own app, as everywhere in Uncloud, but for two things: one
/// they were asked to is answered here, and a booking cancelled.
struct CalendarScreen: View {
    @Bindable var calendar: CalendarModel
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.horizontalSizeClass) private var width
    /// How this device last looked at it.
    @AppStorage("calendar.look") private var saved = ""
    @State private var sheet: Sheet?

    enum Sheet: Identifiable {
        case calendars
        case connect(CalendarAccount?)

        var id: String {
            switch self {
            case .calendars: "calendars"
            case .connect(let account): "connect \(account?.id ?? "")"
            }
        }
    }

    private var wide: Bool { width == .regular }
    private var looks: [CalendarModel.Look] { wide ? [.day, .week, .list, .month] : [.day, .list, .month] }

    /// The day, hour by hour, to begin with; on iPad the week. A week has no room on an iPhone.
    private var look: CalendarModel.Look {
        let chosen = CalendarModel.Look(rawValue: saved) ?? (wide ? .week : .day)
        return looks.contains(chosen) ? chosen : .day
    }

    var body: some View {
        NavigationStack {
            content
                .navigationTitle(calendar.empty ? "Calendar" : title)
                // With room for it, the tabs are where a title would be, so the schedule says what it shows itself.
                .navigationBarTitleDisplayMode(wide && !calendar.empty ? .inline : .large)
                .toolbar { if !calendar.empty { tools } }
                .navigationDestination(isPresented: $calendar.showingLinks) { BookingLinksScreen() }
        }
        .environment(calendar)
        .task(id: scenePhase == .active) {
            guard scenePhase == .active else { return }
            await calendar.stayCurrent { look }
        }
        // What's looked at now, read if it hasn't been.
        .task(id: Looking(look: look, day: calendar.day, listed: calendar.listed,
                          firstWeekday: calendar.firstWeekday, connected: calendar.accounts != nil && !calendar.empty)) {
            guard calendar.accounts != nil, !calendar.empty else { return }
            while !Task.isCancelled, !(await calendar.look(look)) { try? await Task.sleep(for: .seconds(3)) }
        }
        .onReceive(NotificationCenter.default.publisher(for: .NSCalendarDayChanged).receive(on: RunLoop.main)) { _ in
            MainActor.assumeIsolated { calendar.wake() }
        }
        // The first time Calendar opens, iOS asks whether the app may say when somebody books a time, and remind of events,
        // unless it has already. Allowed, reminders are made at once.
        .task {
            await PhoneNotifications.calendar.askFirstTime()
            await PhoneReminders.shared.askFirstTime()
        }
        // One tapped: what's been booked, from wherever Calendar was, once any form already open is finished with. The
        // latest tap is the one opened.
        .onChange(of: PhoneNotifications.calendar.opened, initial: true) { _, show in
            if show { PhoneReminders.shared.opened = nil }
            openTapped()
        }
        // A reminder tapped: its event, over the schedule, likewise.
        .onChange(of: PhoneReminders.shared.opened, initial: true) { _, event in
            if event != nil { PhoneNotifications.calendar.opened = false }
            openTapped()
        }
        .safeAreaInset(edge: .bottom) {
            VStack(spacing: 8) {
                if calendar.unreachable, calendar.accounts != nil {
                    Label("Can’t reach Uncloud right now.", systemImage: "icloud.slash")
                        .font(.subheadline)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                        .background(.regularMaterial, in: .capsule)
                }
                // How the schedule is being read is for the schedule alone, not for the booking links opened over it.
                if calendar.accounts != nil, !calendar.empty, !calendar.showingLinks { scheduleStatus }
                if let notice = calendar.notice {
                    Notice(words: notice) { calendar.notice = nil }
                }
            }
            .padding(.bottom, 4)
        }
        .sheet(item: $calendar.opened, onDismiss: openTapped) { opened in
            CalendarEventSheet(opened: opened)
                .environment(calendar)
        }
        .sheet(item: $calendar.making, onDismiss: openTapped) { making in
            CalendarEventForm(editing: nil, draft: making.draft)
                .environment(calendar)
        }
        .sheet(item: $sheet, onDismiss: openTapped) { shown in
            switch shown {
            case .calendars: CalendarTicksSheet().environment(calendar)
            case .connect(let account): AddCalendarSheet(again: account).environment(calendar)
            }
        }
        .alert("Can’t Do That", isPresented: $calendar.showingFailure, presenting: calendar.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }

    /// Leave a tapped notification waiting while a sheet is open: a new event, an edit inside an event's details, or an
    /// account being connected may be unsaved.
    private func openTapped() {
        if let event = PhoneReminders.shared.opened, calendar.opened?.id == event {
            PhoneReminders.shared.opened = nil
        }
        guard calendar.making == nil, calendar.opened == nil, sheet == nil else { return }
        if PhoneNotifications.calendar.opened {
            PhoneNotifications.calendar.opened = false
            calendar.showingLinks = true
        } else if let event = PhoneReminders.shared.opened {
            PhoneReminders.shared.opened = nil
            calendar.showingLinks = false
            calendar.opened = .init(id: event)
        }
    }

    /// What's being looked at, to read it when it changes.
    private struct Looking: Hashable {
        let look: CalendarModel.Look
        let day: CalendarDay
        let listed: Int
        let firstWeekday: Int
        let connected: Bool
    }

    @ViewBuilder private var scheduleStatus: some View {
        let coverage = calendar.coverage(for: look)
        let failed = coverage.contains(.failed)
        let partial = coverage.contains(.partial)
        if failed || partial || (coverage.contains(.loading) && !calendar.unreachable) {
            VStack(spacing: 4) {
                if failed { Label("Couldn’t load all calendar events.", systemImage: "calendar.badge.exclamationmark") }
                if partial { Label("Some recurring events are missing.", systemImage: "exclamationmark.triangle") }
                if !failed, !partial { ProgressView("Loading events…") }
            }
            .font(.subheadline)
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .background(.regularMaterial, in: .capsule)
        }
    }

    private var title: String {
        guard look == .week else { return CalendarWords.month(calendar.day, today: calendar.today) }
        let first = calendar.day.week(startingOn: calendar.firstWeekday)
        return CalendarWords.days(first, first + 6, today: calendar.today)
    }

    /// What's shown, and the way to what's before and after it, where the tabs take the place of a title.
    private var heading: some View {
        HStack(spacing: 4) {
            Text(title)
                .font(.largeTitle.bold())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .accessibilityAddTraits(.isHeader)
            Spacer()
            Button("Earlier", systemImage: "chevron.backward") { step(-1) }.frame(width: 44, height: 44)
            Button("Later", systemImage: "chevron.forward") { step(1) }.frame(width: 44, height: 44)
        }
        .labelStyle(.iconOnly)
        .font(.title3)
        .padding(.horizontal)
        .padding(.top, 4)
    }

    private func step(_ by: Int) {
        withAnimation {
            switch look {
            case .day: calendar.show(calendar.day + by)
            case .week, .list: calendar.show(calendar.day + 7 * by)
            case .month:
                let month = calendar.day.month(adding: by)
                calendar.show(month == calendar.today.month() ? calendar.today : month)
            }
        }
    }

    @ViewBuilder private var content: some View {
        if calendar.empty {
            ContentUnavailableView {
                Label("No Calendars Yet", systemImage: "calendar")
            } description: {
                Text("Google, iCloud, Proton and others")
            } actions: {
                Button("Add Account") { sheet = .connect(nil) }
                    .buttonStyle(.borderedProminent)
            }
        } else if calendar.accounts == nil {
            if let failure = calendar.loadFailure {
                ContentUnavailableView {
                    Label("Can’t Open Calendar", systemImage: "calendar.badge.exclamationmark")
                } description: {
                    Text(failure)
                }
            } else {
                ProgressView()
            }
        } else {
            VStack(spacing: 0) {
                if let account = calendar.accounts?.first(where: \.needsSignIn) { again(account) }
                if wide { heading }
                switch look {
                case .day:
                    if !wide { WeekStrip() }
                    CalendarTimeGrid(span: 1)
                case .week:
                    CalendarTimeGrid(span: 7)
                case .list:
                    WeekStrip()
                    CalendarList()
                case .month:
                    CalendarMonth()
                }
            }
        }
    }

    /// An account its provider stopped taking what Uncloud had for: nothing in it is kept up to date until it's connected.
    private func again(_ account: CalendarAccount) -> some View {
        Button { sheet = .connect(account) } label: {
            Label("Connect \(account.title(calendar.calendars(of: account.id))) again", systemImage: "exclamationmark.triangle")
                .font(.subheadline.weight(.medium))
                .frame(maxWidth: .infinity, minHeight: 44)
                .padding(.horizontal)
                .background(.orange.opacity(0.15))
        }
        .buttonStyle(.plain)
    }

    @ToolbarContentBuilder private var tools: some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            Button("Today") { withAnimation { calendar.show(calendar.today) } }
        }
        ToolbarItemGroup(placement: .topBarTrailing) {
            Menu {
                Picker("View", selection: Binding(get: { look }, set: { saved = $0.rawValue })) {
                    ForEach(looks) { Label($0.title, systemImage: $0.icon).tag($0) }
                }
            } label: {
                Label("View: \(look.title)", systemImage: look.icon)
            }
            Button("Calendars", systemImage: "checklist") { sheet = .calendars }
            Button("Booking Links", systemImage: "link") { calendar.showingLinks = true }
            if calendar.own != nil {
                Button("New Event", systemImage: "plus") { calendar.makeEvent() }
            }
        }
    }
}

/// The week across the top: each day with a mark for what's on it. Swiped, it goes to another week; a day tapped is shown.
struct WeekStrip: View {
    @Environment(CalendarModel.self) private var calendar
    @State private var week: CalendarDay?

    /// How many weeks either side of today can be swiped to: ten years.
    private static let reach = 520

    var body: some View {
        let first = calendar.firstWeekday
        let now = calendar.today.week(startingOn: first)
        ScrollView(.horizontal) {
            LazyHStack(spacing: 0) {
                ForEach(-Self.reach...Self.reach, id: \.self) { count in
                    let start = now + count * 7
                    HStack(spacing: 0) {
                        ForEach(0..<7, id: \.self) { DayButton(day: start + $0, letter: true) }
                    }
                    .padding(.horizontal, 10)
                    .containerRelativeFrame(.horizontal)
                    .id(start)
                }
            }
            .scrollTargetLayout()
        }
        .scrollTargetBehavior(.paging)
        .scrollIndicators(.hidden)
        .scrollPosition(id: $week)
        .fixedSize(horizontal: false, vertical: true)
        .overlay(alignment: .bottom) { Divider() }
        .onAppear { week = calendar.day.week(startingOn: first) }
        .onChange(of: calendar.day) { _, day in
            let shown = day.week(startingOn: first)
            guard shown != week else { return }
            withAnimation { week = shown }
        }
        .onChange(of: first) { _, first in week = calendar.day.week(startingOn: first) }
        // Swiped to another week, it's the same day of that one.
        .onChange(of: week) { _, week in
            guard let week, week != calendar.day.week(startingOn: first) else { return }
            calendar.show(week + (calendar.day.weekday - first + 7) % 7)
        }
    }
}

/// A day's number, marked for what's on it, and filled while it's the one shown.
struct DayButton: View {
    let day: CalendarDay
    var letter = false
    @Environment(CalendarModel.self) private var calendar
    @ScaledMetric(relativeTo: .title3) private var size = 38.0

    var body: some View {
        let chosen = day == calendar.day
        let today = day == calendar.today
        let marks = calendar.marks(on: day)
        Button { calendar.show(day) } label: {
            VStack(spacing: 3) {
                if letter {
                    Text(CalendarWords.letter(day))
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.secondary)
                }
                Text(String(day.civil.day))
                    .font(.title3.weight(chosen || today ? .semibold : .regular))
                    .foregroundStyle(chosen ? AnyShapeStyle(.background) : today ? AnyShapeStyle(.tint) : AnyShapeStyle(.primary))
                    .minimumScaleFactor(0.6)
                    .frame(width: min(size, 44), height: min(size, 44))
                    .background { if chosen { Circle().fill(.tint) } }
                HStack(spacing: 3) {
                    ForEach(marks.indices, id: \.self) { Circle().fill(marks[$0]).frame(width: 6, height: 6) }
                }
                .frame(height: 6)
            }
            .padding(.vertical, 3)
            .frame(maxWidth: .infinity)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityLabel("\(CalendarWords.day(day, today: calendar.today)), \(count)")
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }

    private var count: String {
        let count = calendar.events(on: day).count
        return count == 0 ? "nothing on" : count == 1 ? "1 event" : "\(count) events"
    }
}

/// A day's events down its hours, or a week's, with whole days above. It's swiped from one to the next, and keeps to the
/// same time of day.
struct CalendarTimeGrid: View {
    /// How many days are side by side: 1 or 7.
    let span: Int
    @Environment(CalendarModel.self) private var calendar
    @ScaledMetric(relativeTo: .footnote) private var hour = 56.0
    @ScaledMetric(relativeTo: .caption) private var gutter = 58.0
    /// How tall an event that's all day is, above the hours.
    @ScaledMetric(relativeTo: .footnote) private var line = 28.0
    @State private var page: CalendarDay?
    /// How far down the hours it is, kept from one day to the next.
    @State private var position = ScrollPosition()
    @State private var opened = false

    private static let reach = 3650

    private func start(of day: CalendarDay) -> CalendarDay { span == 7 ? day.week(startingOn: calendar.firstWeekday) : day }

    var body: some View {
        let now = start(of: calendar.today)
        let shown = start(of: calendar.day)
        VStack(spacing: 0) {
            heading(shown)
            ScrollView {
                HStack(alignment: .top, spacing: 8) {
                    hours
                    ScrollView(.horizontal) {
                        LazyHStack(alignment: .top, spacing: 0) {
                            ForEach((-Self.reach / span)...(Self.reach / span), id: \.self) { count in
                                let first = now + count * span
                                HStack(alignment: .top, spacing: 0) {
                                    ForEach(0..<span, id: \.self) { DayColumn(day: first + $0, hour: hour, ruled: span > 1) }
                                }
                                .containerRelativeFrame(.horizontal)
                                .id(first)
                            }
                        }
                        .scrollTargetLayout()
                    }
                    .scrollTargetBehavior(.paging)
                    .scrollIndicators(.hidden)
                    .scrollPosition(id: $page)
                    .frame(height: hour * 24)
                }
                .padding(.vertical, 10)
            }
            .scrollPosition($position)
            .onAppear {
                page = shown
                guard !opened else { return }
                opened = true
                position.scrollTo(y: hour * Double(firstHour))
            }
        }
        .onChange(of: shown) { _, shown in
            guard shown != page else { return }
            // Next door it slides there; further off, the days between aren't all drawn to go past.
            if let page, abs(shown - page) <= span { withAnimation { self.page = shown } } else { page = shown }
        }
        .onChange(of: page) { _, page in
            guard let page, page != start(of: calendar.day) else { return }
            calendar.show(page + (calendar.day - start(of: calendar.day)))
        }
    }

    /// Where the day opens: at 8, or earlier for something before then or somebody up before it, and late in the day nearer
    /// to now.
    private var firstHour: Int {
        let days = (0..<span).map { start(of: calendar.day) + $0 }
        let first = days.flatMap { calendar.slots(on: $0) }.map(\.from).min().map { $0 / 60 } ?? 8
        guard days.contains(calendar.today) else { return min(8, first) }
        let now = PlacedClock.minutes(in: calendar.zone) / 60
        return max(min(8, first, max(5, now)), now - 5)
    }

    private var hours: some View {
        ZStack(alignment: .topTrailing) {
            Color.clear
            ForEach(0..<24, id: \.self) { each in
                Text(each == 0 ? "" : CalendarWords.hour(each))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
                    .frame(height: 0)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .offset(y: hour * Double(each))
            }
        }
        .frame(width: gutter, height: hour * 24)
        .accessibilityHidden(true)
    }

    /// The day, or the week's, and what's on for all of one.
    @ViewBuilder private func heading(_ first: CalendarDay) -> some View {
        if span == 1 {
            let whole = calendar.events(on: first).filter(\.whole)
            VStack(alignment: .leading, spacing: 6) {
                Text(CalendarWords.day(first, today: calendar.today))
                    .font(.subheadline.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                ForEach(whole) { EventBlock(placed: $0).frame(height: line) }
            }
            .padding(.horizontal)
            .padding(.vertical, 9)
            .frame(maxWidth: .infinity, alignment: .leading)
            .overlay(alignment: .bottom) { Divider() }
        } else {
            HStack(alignment: .top, spacing: 0) {
                Color.clear.frame(width: gutter + 8, height: 1)
                ForEach(0..<span, id: \.self) { count in
                    let day = first + count
                    VStack(spacing: 4) {
                        WeekdayButton(day: day)
                        ForEach(calendar.events(on: day).filter(\.whole)) { EventBlock(placed: $0).frame(height: line) }
                    }
                    .padding(.horizontal, 2)
                    .frame(maxWidth: .infinity)
                }
            }
            .padding(.bottom, 6)
            .overlay(alignment: .bottom) { Divider() }
        }
    }
}

/// The minutes by the clock here, for where the day opens and the line across now.
enum PlacedClock {
    static func minutes(_ date: Date = Date(), in zone: TimeZone) -> Int {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = calendar.dateComponents([.hour, .minute], from: date)
        return (parts.hour ?? 0) * 60 + (parts.minute ?? 0)
    }
}

/// "Tue 15" over a week's column: tapped, it's the day the other views are at.
private struct WeekdayButton: View {
    let day: CalendarDay
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        let today = day == calendar.today
        Button { calendar.show(day) } label: {
            HStack(spacing: 6) {
                Text(CalendarWords.short(day)).foregroundStyle(.secondary)
                Text(String(day.civil.day))
                    .fontWeight(.semibold)
                    .foregroundStyle(today ? AnyShapeStyle(.background) : AnyShapeStyle(.primary))
                    .frame(minWidth: 32, minHeight: 32)
                    .background { if today { Circle().fill(.tint) } }
            }
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            .frame(maxWidth: .infinity, minHeight: 44)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(CalendarWords.day(day, today: calendar.today))
    }
}

/// One day's hours, with what's on in them.
private struct DayColumn: View {
    let day: CalendarDay
    let hour: Double
    /// Whether there's a line down its side, for days beside one another.
    let ruled: Bool
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        let slots = calendar.slots(on: day)
        ZStack(alignment: .topLeading) {
            ForEach(0..<24, id: \.self) { each in
                Rectangle().fill(.separator).frame(height: 0.5).offset(y: hour * Double(each))
            }
            GeometryReader { space in
                ForEach(slots) { slot in
                    let width = (space.size.width - (ruled ? 6 : 14)) / Double(slot.columns)
                    EventBlock(placed: slot.placed, times: true, narrow: ruled, height: hour * Double(slot.to - slot.from) / 60 - 2)
                        .frame(width: max(0, width - 2), height: max(0, hour * Double(slot.to - slot.from) / 60 - 2))
                        .offset(x: (ruled ? 3 : 0) + width * Double(slot.column), y: hour * Double(slot.from) / 60 + 1)
                }
            }
            if day == calendar.today {
                TimelineView(.everyMinute) { context in
                    HStack(spacing: 0) {
                        Circle().frame(width: 9, height: 9)
                        Rectangle().frame(height: 2)
                    }
                    .foregroundStyle(.red)
                    .offset(y: hour * Double(PlacedClock.minutes(context.date, in: calendar.zone)) / 60 - 4.5)
                }
                .allowsHitTesting(false)
                .accessibilityHidden(true)
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: hour * 24, alignment: .top)
        .overlay(alignment: .leading) { if ruled { Rectangle().fill(.separator).frame(width: 0.5) } }
    }
}

/// An event as a block of its calendar's color: in outline until it's answered, struck through once it's declined.
struct EventBlock: View {
    let placed: PlacedEvent
    var times = false
    /// In a column of a week, where there's only room for when it starts.
    var narrow = false
    var height = 28.0
    @Environment(CalendarModel.self) private var calendar
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let event = placed.event
        let color = calendar.color(of: event)
        let outline = event.unsettled || event.declined
        let edge = scheme == .dark ? color.mix(with: .white, by: 0.45) : color
        Button { calendar.opened = .init(id: event.id, event: event) } label: {
            Group {
                let title = Text(event.title ?? "No title").fontWeight(.semibold).strikethrough(event.declined)
                if times, height >= 44, case .moments(let start, let end) = event.when {
                    VStack(alignment: .leading, spacing: 0) {
                        title.lineLimit(height >= 80 ? 3 : narrow ? 2 : 1)
                        Text(narrow ? CalendarWords.time(start, in: calendar.zone) : CalendarWords.times(start, end, in: calendar.zone)).lineLimit(1)
                        if height >= 80, let location = event.location { Text(location).lineLimit(1) }
                    }
                } else {
                    title.lineLimit(1)
                }
            }
            .font(.footnote)
            .minimumScaleFactor(0.85)
            .foregroundStyle(event.declined ? AnyShapeStyle(.secondary) : outline ? AnyShapeStyle(.primary) : AnyShapeStyle(.white))
            .padding(.horizontal, narrow ? 6 : 9)
            .padding(.vertical, height >= 44 ? 5 : 2)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: height >= 44 ? .topLeading : .leading)
            .background(outline ? AnyShapeStyle(.background) : AnyShapeStyle(color), in: .rect(cornerRadius: 8))
            .overlay {
                if outline {
                    RoundedRectangle(cornerRadius: 8).strokeBorder(edge, style: StrokeStyle(lineWidth: 1.5, dash: event.unsettled ? [5, 3] : []))
                }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(spoken(event))
    }

    /// Read out, one of a week's says its day, which the column it's in says to the eye.
    private func spoken(_ event: CalendarEvent) -> String {
        let words = CalendarWords.spoken(placed, in: calendar.zone, calendar: calendar.calendar(event.calendar)?.name)
        return narrow ? "\(CalendarWords.day(placed.first, today: calendar.today)), \(words)" : words
    }
}

/// What's coming from the day shown, day by day, with only the days that have something, and that one whatever it has.
struct CalendarList: View {
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        let days = (0..<calendar.listed).map { calendar.day + $0 }
            .map { ($0, calendar.events(on: $0)) }
            .filter { !$0.1.isEmpty || $0.0 == calendar.day }
        let end = calendar.coverage(on: calendar.day + (calendar.listed - 1))
        List {
            ForEach(days, id: \.0) { day, events in
                Section {
                    ForEach(events) { EventRow(placed: $0, day: day) }
                    if events.isEmpty, calendar.coverage(on: day) == .complete {
                        Text("Nothing on").foregroundStyle(.secondary)
                    }
                } header: {
                    Text(CalendarWords.near(day, today: calendar.today))
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(day == calendar.today ? AnyShapeStyle(.tint) : AnyShapeStyle(Color.primary))
                        .textCase(nil)
                }
            }
            if !calendar.listEnds, end == .complete || end == .partial {
                // Reached, it goes on for another month.
                ProgressView()
                    .frame(maxWidth: .infinity)
                    .listRowSeparator(.hidden)
                    .id(calendar.listed)
                    .onAppear { calendar.listMore() }
            }
        }
        .listStyle(.plain)
        // From the top again for another day.
        .id(calendar.day)
        .refreshable { await calendar.refresh(.list) }
    }
}

/// An event on a line of a list: when, its calendar's mark, what and where.
struct EventRow: View {
    let placed: PlacedEvent
    let day: CalendarDay
    @Environment(CalendarModel.self) private var calendar
    @ScaledMetric(relativeTo: .subheadline) private var when = 70.0

    var body: some View {
        let event = placed.event
        let color = calendar.color(of: event)
        let (from, to) = CalendarWords.listed(placed, on: day, in: calendar.zone)
        Button { calendar.opened = .init(id: event.id, event: event) } label: {
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                VStack(alignment: .trailing, spacing: 0) {
                    Text(from)
                    if let to { Text(to).foregroundStyle(.secondary) }
                }
                .font(.subheadline)
                .lineLimit(1)
                .minimumScaleFactor(0.8)
                .frame(width: when, alignment: .trailing)
                Circle()
                    .strokeBorder(color, lineWidth: event.unsettled || event.declined ? 2 : 5)
                    .frame(width: 10, height: 10)
                VStack(alignment: .leading, spacing: 0) {
                    Text(event.title ?? "No title")
                        .fontWeight(.semibold)
                        .strikethrough(event.declined)
                        .foregroundStyle(event.declined ? .secondary : .primary)
                    Text(under)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 0)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .alignmentGuide(.listRowSeparatorLeading) { _ in 0 }
        .accessibilityLabel(CalendarWords.spoken(placed, in: calendar.zone, calendar: calendar.calendar(event.calendar)?.name))
    }

    /// Whether it's still to be answered, or where it is, or else which calendar it's in.
    private var under: String {
        let event = placed.event
        if event.answer == CalendarAnswer.none { return "Not answered" }
        if let location = event.location, !location.isEmpty, !location.lowercased().hasPrefix("http") { return location }
        return calendar.calendar(event.calendar)?.name ?? ""
    }
}

/// The month, each day marked for what's on it, and the day shown under it.
struct CalendarMonth: View {
    @Environment(CalendarModel.self) private var calendar
    @State private var month: CalendarDay?
    @ScaledMetric(relativeTo: .title3) private var row = 56.0

    private static let reach = 240

    var body: some View {
        let first = calendar.firstWeekday
        let now = calendar.today.month()
        let weeks = calendar.day.monthPage(startingOn: first).count / 7
        let events = calendar.events(on: calendar.day)
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(0..<7, id: \.self) { count in
                    Text(CalendarWords.letter(calendar.today.week(startingOn: first) + count))
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity)
                }
            }
            .padding(.horizontal, 10)
            .accessibilityHidden(true)
            ScrollView(.horizontal) {
                LazyHStack(alignment: .top, spacing: 0) {
                    ForEach(-Self.reach...Self.reach, id: \.self) { count in
                        let shown = now.month(adding: count)
                        page(shown, first: first)
                            .padding(.horizontal, 10)
                            .containerRelativeFrame(.horizontal)
                            .id(shown)
                    }
                }
                .scrollTargetLayout()
            }
            .scrollTargetBehavior(.paging)
            .scrollIndicators(.hidden)
            .scrollPosition(id: $month)
            .frame(height: row * Double(weeks))
            .clipped()
            List {
                Section {
                    ForEach(events) { EventRow(placed: $0, day: calendar.day) }
                    if events.isEmpty, calendar.coverage(on: calendar.day) == .complete {
                        Text("Nothing on").foregroundStyle(.secondary)
                    }
                } header: {
                    Text(CalendarWords.near(calendar.day, today: calendar.today))
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(calendar.day == calendar.today ? AnyShapeStyle(.tint) : AnyShapeStyle(Color.primary))
                        .textCase(nil)
                }
            }
            .listStyle(.plain)
            .overlay(alignment: .top) { Divider() }
        }
        .onAppear { month = calendar.day.month() }
        .onChange(of: calendar.day) { _, day in
            guard day.month() != month else { return }
            withAnimation { month = day.month() }
        }
        // Swiped to another month, it's that one's first day, or today.
        .onChange(of: month) { _, month in
            guard let month, month != calendar.day.month() else { return }
            calendar.show(month == now ? calendar.today : month)
        }
    }

    private func page(_ month: CalendarDay, first: Int) -> some View {
        let days = month.monthPage(startingOn: first)
        return VStack(spacing: 0) {
            ForEach(0..<(days.count / 7), id: \.self) { week in
                HStack(spacing: 0) {
                    ForEach(0..<7, id: \.self) { count in
                        let day = days[week * 7 + count]
                        if day.month() == month {
                            DayButton(day: day)
                        } else {
                            Color.clear.frame(maxWidth: .infinity)
                        }
                    }
                }
                .frame(height: row)
            }
        }
    }
}
