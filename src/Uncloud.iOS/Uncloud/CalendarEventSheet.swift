import SwiftUI
import UncloudKit

/// An event opened over the schedule: when, what the person has answered, its call, where, who's coming, its notes, and
/// the way to it at its provider. What the schedule knew is shown at once, and the rest as it comes.
struct CalendarEventSheet: View {
    let opened: CalendarModel.Opened
    @Environment(CalendarModel.self) private var calendar
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL
    @State private var whole: CalendarEventWhole?
    @State private var failure: String?
    @State private var sending: CalendarAnswer?
    /// What's to be answered to one that repeats, while it's asked which times of it.
    @State private var asking: CalendarAnswer?
    @State private var everybody = false
    @State private var confirmingCancel = false
    @State private var cancelling = false
    @State private var editing = false
    @State private var confirmingDelete = false
    @State private var deleting = false

    private var event: CalendarEvent? { whole?.event ?? opened.event }

    /// How many guests are listed before the rest are asked for.
    private static let guests = 12

    var body: some View {
        NavigationStack {
            Group {
                if let event {
                    details(event)
                } else if let failure {
                    ContentUnavailableView("Can’t Open It", systemImage: "calendar.badge.exclamationmark", description: Text(failure))
                } else {
                    ProgressView()
                }
            }
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Close", systemImage: "xmark") { dismiss() }
                }
                if let whole, whole.canEdit {
                    ToolbarItem(placement: .primaryAction) {
                        Button("Edit") { editing = true }.disabled(deleting)
                    }
                }
            }
            .navigationBarTitleDisplayMode(.inline)
        }
        // Read again when something in the copy changes: it may be this.
        .task(id: calendar.revision) { await read() }
        .sheet(isPresented: $editing) {
            if let whole {
                CalendarEventForm(editing: whole, draft: EventDraft(of: whole, here: calendar.zone))
                    .environment(calendar)
            }
        }
    }

    /// Whether it's in Uncloud's own calendar.
    private var own: Bool { whole.map { calendar.calendar($0.event.calendar)?.account == CalendarModel.ownAccount } ?? false }

    private func read() async {
        // Being cancelled or deleted, it's on its way out of the calendar.
        guard !cancelling, !deleting else { return }
        do {
            let read = try await calendar.whole(opened.id)
            // An answer on its way has the newer one.
            guard sending == nil, !cancelling else { return }
            whole = read
            failure = nil
        } catch is CancellationError {
        } catch {
            if !cancelling { failure = CalendarModel.words(error) }
        }
    }

    private func details(_ event: CalendarEvent) -> some View {
        let placed = PlacedEvent(event, in: calendar.zone)
        let view = calendar.calendar(event.calendar)
        let video = Self.web(event.video)
        return List {
            Section {
                VStack(alignment: .leading, spacing: 14) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(event.title ?? "No title")
                            .font(.title.weight(.bold))
                            .strikethrough(event.declined)
                            .accessibilityAddTraits(.isHeader)
                        if let view {
                            HStack(spacing: 8) {
                                Circle().fill(CalendarColors.color(view.color)).frame(width: 10, height: 10)
                                Text(view.name).foregroundStyle(.secondary)
                            }
                            .accessibilityElement(children: .combine)
                        }
                    }
                    VStack(alignment: .leading, spacing: 2) {
                        ForEach(CalendarWords.when(placed, in: calendar.zone, today: calendar.today), id: \.self) { Text($0).fontWeight(.semibold) }
                        if let elsewhere = CalendarWords.elsewhere(event, here: calendar.zone) {
                            Text(elsewhere).font(.subheadline).foregroundStyle(.secondary)
                        }
                    }
                    if whole?.canAnswer == true { answers(event) }
                    if let failure, whole != nil || sending == nil {
                        Text(failure).font(.subheadline).foregroundStyle(.red)
                    }
                }
                .listRowSeparator(.hidden)
            }
            Section {
                if let video {
                    Button { join(video, title: event.title) } label: { Label(Self.joinWords(video), systemImage: "video") }.foregroundStyle(.tint)
                }
                if let location = event.location, !location.isEmpty { place(location, video: video) }
                if event.repeating { Label("Repeats", systemImage: "repeat").foregroundStyle(.secondary) }
                if own, let whole, !whole.reminders.isEmpty {
                    Label(whole.reminders.map { Reminding.words($0, allDay: event.allDay) }.formatted(.list(type: .and)), systemImage: "bell")
                        .foregroundStyle(.secondary)
                }
            }
            if let whole {
                if let booked = whole.booked { bookedBy(booked) }
                if !whole.guests.isEmpty, whole.booked == nil { guests(whole.guests) }
                if let notes = whole.notes, !notes.text.isEmpty, whole.booked == nil {
                    Section { Text(Self.linked(notes.text)).textSelection(.enabled) }
                }
                if let link = Self.web(whole.link) {
                    Section {
                        Button { openURL(link) } label: {
                            Label(whole.linksToGoogleCalendar ? "Open in Google Calendar" : "Open \(link.host() ?? "")",
                                  systemImage: "arrow.up.right.square")
                        }
                        .foregroundStyle(.tint)
                    }
                }
                // Made to repeat, it's more than was booked, and is changed where it is.
                if let booked = whole.booked, !booked.cancelled, !whole.event.repeating, booked.end > Date() { cancel(booked) }
                if whole.canEdit { delete(whole) }
            }
        }
        .listStyle(.plain)
        .overlay(alignment: .bottom) {
            if whole == nil, failure == nil { ProgressView().padding() }
        }
        // Asked of the whole sheet, which stays as it is while it's asked: a row of a list is redrawn from under one.
        .confirmationDialog(whole?.booked.map { "Cancel this meeting with \($0.name)?" } ?? "", isPresented: $confirmingCancel,
                            titleVisibility: .visible, presenting: whole?.booked) { booked in
            Button("Cancel Meeting", role: .destructive) { cancelMeeting(booked) }
            Button("Keep It", role: .cancel) {}
        } message: { booked in
            if booked.invited == false { Text("Uncloud doesn’t email them, so let them know at \(booked.email).") }
        }
        .confirmationDialog(whole.map { $0.event.repeating ? "Delete which ones?" : "Delete \($0.event.title ?? "this event")?" } ?? "",
                            isPresented: $confirmingDelete, titleVisibility: .visible, presenting: whole) { whole in
            deleteQuestion(whole)
        } message: { whole in
            if let told = told(whole) { Text(told) }
        }
    }

    // MARK: Answering

    private func answers(_ event: CalendarEvent) -> some View {
        let shown = sending ?? asking ?? event.answer
        return HStack(spacing: 8) {
            ForEach([(CalendarAnswer.accepted, "Accept"), (.tentative, "Maybe"), (.declined, "Decline")], id: \.0) { answer, words in
                Button {
                    // An invitation from somebody at home is to all of it, as a calendar's own answer to a repeating one is.
                    if own { if event.answer != answer { Task { await send(event, answer, all: true) } } }
                    else if event.repeating { asking = answer } else if event.answer != answer { Task { await send(event, answer, all: false) } }
                } label: {
                    ZStack {
                        Text(words).fontWeight(.semibold).lineLimit(1).minimumScaleFactor(0.7).opacity(sending == answer ? 0 : 1)
                        if sending == answer { ProgressView() }
                    }
                    .frame(maxWidth: .infinity, minHeight: 48)
                    // Dark, the app's blue is a light one, which white can't be read on.
                    .foregroundStyle(shown == answer ? AnyShapeStyle(.background) : AnyShapeStyle(.primary))
                    .background(shown == answer ? AnyShapeStyle(.tint) : AnyShapeStyle(.fill.tertiary), in: .capsule)
                    .contentShape(.capsule)
                }
                .buttonStyle(.plain)
                .disabled(sending != nil)
                .accessibilityAddTraits(shown == answer ? .isSelected : [])
            }
        }
        .confirmationDialog("Which ones?", isPresented: Binding(get: { asking != nil }, set: { if !$0 { asking = nil } }), titleVisibility: .visible,
                            presenting: asking) { answer in
            Button("This One") { Task { await send(event, answer, all: false) } }
            Button("All of Them") { Task { await send(event, answer, all: true) } }
        }
    }

    private func send(_ event: CalendarEvent, _ answer: CalendarAnswer, all: Bool) async {
        sending = answer
        failure = nil
        defer { sending = nil }
        do {
            whole = try await calendar.answer(event, answer, all: all)
        } catch is CancellationError {
        } catch {
            let words = CalendarModel.words(error)
            // It isn't as it was when it was opened: it's shown again as it is.
            if case .refused(412, _) = error as? UncloudError, let read = try? await calendar.whole(opened.id) { whole = read }
            failure = words
        }
    }

    // MARK: The rest of it

    /// Where it is: an address on the web opens, and a place opens on a map.
    @ViewBuilder private func place(_ location: String, video: URL?) -> some View {
        let address = Self.address(in: location)
        // The call's own address is the button already.
        if let address, address == video, address.absoluteString == location.trimmingCharacters(in: .whitespacesAndNewlines) {
            EmptyView()
        } else if let url = address ?? Self.map(location) {
            Button { openURL(url) } label: { Label(location, systemImage: "mappin.and.ellipse") }.foregroundStyle(.tint)
        } else {
            Label(location, systemImage: "mappin.and.ellipse")
        }
    }

    private func guests(_ guests: [CalendarGuest]) -> some View {
        Section("Guests") {
            ForEach(Array((everybody ? guests : Array(guests.prefix(Self.guests))).enumerated()), id: \.offset) { _, guest in
                LabeledContent {
                    if guest.unsent != nil {
                        Text("Not sent").foregroundStyle(.red)
                    } else {
                        Text(Self.answerWords(guest.answer))
                    }
                } label: {
                    Text(guest.`self` ? "\(guest.title) (you)" : guest.title)
                    if guest.organizer { Text("Organizer") }
                    // Why, which a computer shows by pointing at it.
                    if let unsent = guest.unsent { Text(unsent).foregroundStyle(.red) }
                }
            }
            if !everybody, guests.count > Self.guests {
                Button("Show All \(guests.count)") { everybody = true }
            }
        }
        .headerProminence(.increased)
    }

    private func bookedBy(_ booked: CalendarBooking) -> some View {
        Section("Booked By") {
            VStack(alignment: .leading, spacing: 2) {
                Text(booked.name)
                if let mail = URL(string: "mailto:\(booked.email)") { Link(booked.email, destination: mail) } else { Text(booked.email) }
                if let phone = booked.phone, let call = URL(string: "tel:\(phone.filter { $0.isNumber || $0 == "+" })") { Link(phone, destination: call) }
            }
            // Each opens for itself, rather than the row for one of them.
            .buttonStyle(.borderless)
            ForEach(booked.answers, id: \.self) { answer in
                VStack(alignment: .leading, spacing: 2) {
                    Text(answer.question).font(.subheadline).foregroundStyle(.secondary)
                    Text(answer.answer)
                }
            }
        }
        .headerProminence(.increased)
    }

    private func cancel(_ booked: CalendarBooking) -> some View {
        Section {
            Button(role: .destructive) { confirmingCancel = true } label: {
                Text(cancelling ? "Cancelling…" : "Cancel Meeting")
                    .fontWeight(.semibold)
                    .frame(maxWidth: .infinity, minHeight: 50)
                    .background(.red.opacity(0.12), in: .capsule)
            }
            .buttonStyle(.plain)
            .foregroundStyle(.red)
            .disabled(cancelling)
            .listRowSeparator(.hidden)
        }
    }

    private func cancelMeeting(_ booked: CalendarBooking) {
        cancelling = true
        failure = nil
        Task {
            defer { cancelling = false }
            do {
                try await calendar.cancel(booked)
                dismiss()
            } catch is CancellationError {
            } catch {
                failure = CalendarModel.words(error)
            }
        }
    }

    /// Deleting one of the person's own: of one that repeats, which times; of one with guests still to come, that they're told.
    private func delete(_ whole: CalendarEventWhole) -> some View {
        Section {
            Button(role: .destructive) { confirmingDelete = true } label: {
                Text(deleting ? "Deleting…" : "Delete Event")
                    .fontWeight(.semibold)
                    .frame(maxWidth: .infinity, minHeight: 50)
                    .background(.red.opacity(0.12), in: .capsule)
            }
            .buttonStyle(.plain)
            .foregroundStyle(.red)
            .disabled(deleting)
            .listRowSeparator(.hidden)
        }
    }

    /// What deleting it asks: of one that repeats, which times; and what its guests are told.
    @ViewBuilder private func deleteQuestion(_ whole: CalendarEventWhole) -> some View {
        if whole.event.repeating {
            Button("This One", role: .destructive) { remove(whole, .one) }
            Button("This One and Later", role: .destructive) { remove(whole, .later) }
            Button("All of Them", role: .destructive) { remove(whole, .all) }
        } else {
            Button("Delete Event", role: .destructive) { remove(whole, nil) }
        }
    }

    private func told(_ whole: CalendarEventWhole) -> String? {
        let guests = whole.invitedHere ? whole.guests.filter { !$0.organizer }.count : 0
        let upcoming: Bool = switch whole.event.when {
        case .moments(_, let end): end > Date()
        case .days(_, let after): after > calendar.today
        }
        return guests == 0 ? nil
            : whole.event.repeating ? (guests == 1 ? "Its guest is told of any still to come." : "Its \(guests) guests are told of any still to come.")
            : upcoming ? (guests == 1 ? "Its guest is told it’s cancelled." : "Its \(guests) guests are told it’s cancelled.") : nil
    }

    private func remove(_ whole: CalendarEventWhole, _ which: EventWhich?) {
        deleting = true
        failure = nil
        Task {
            do {
                try await calendar.delete(whole.id, which: which, version: whole.version)
                dismiss()
            } catch is CancellationError {
                deleting = false
            } catch {
                deleting = false
                failure = CalendarModel.words(error)
            }
        }
    }

    // MARK: Words and addresses

    private static func answerWords(_ answer: CalendarAnswer) -> String {
        switch answer {
        case .accepted: "Going"
        case .tentative: "Maybe"
        case .declined: "Not going"
        case .none: "No answer"
        }
    }

    /// An address to open, if it's one for the web: events are written by anybody.
    static func web(_ text: String?) -> URL? {
        guard let text, let url = URL(string: text), let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http", url.host() != nil
        else { return nil }
        return url
    }

    /// A call on this Uncloud opens here, over whatever's showing, and any other where its link leads.
    private func join(_ video: URL, title: String?) {
        if let calls = model.calls, let route = calls.route(for: video) { calls.open(route, title: title) } else { openURL(video) }
    }

    /// "Join Google Meet", by where the call is.
    private static func joinWords(_ video: URL) -> String {
        let host = video.host()?.lowercased() ?? ""
        let at = { (site: String) in host == site || host.hasSuffix("." + site) }
        if at("meet.google.com") { return "Join Google Meet" }
        if at("zoom.us") || at("zoom.com") { return "Join Zoom" }
        if at("teams.microsoft.com") || at("teams.live.com") { return "Join Teams" }
        if at("webex.com") { return "Join Webex" }
        return "Join Call"
    }

    private static func address(in location: String) -> URL? {
        guard let found = location.range(of: #"https?://[^\s<>"]+"#, options: [.regularExpression, .caseInsensitive]) else { return nil }
        return web(location[found].trimmingCharacters(in: CharacterSet(charactersIn: ".,;)")))
    }

    /// Somewhere with a number or a comma in it is an address to find; "Kitchen" isn't.
    private static func map(_ location: String) -> URL? {
        guard location.contains(where: { $0.isNumber || $0 == "," }) else { return nil }
        return URL(string: "https://maps.apple.com/")?.appending(queryItems: [URLQueryItem(name: "q", value: location)])
    }

    /// Notes with the addresses in them to open: only those for the web, and mail.
    private static func linked(_ text: String) -> AttributedString {
        var linked = AttributedString(text)
        guard let finder = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue) else { return linked }
        for match in finder.matches(in: text, range: NSRange(text.startIndex..., in: text)) {
            guard let url = match.url, web(url.absoluteString) != nil || url.scheme == "mailto",
                  let range = Range(match.range, in: text), let within = Range(range, in: linked) else { continue }
            linked[within].link = url
        }
        return linked
    }
}
