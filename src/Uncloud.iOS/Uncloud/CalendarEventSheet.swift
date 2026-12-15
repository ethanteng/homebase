import SwiftUI
import UncloudKit

/// An event opened over the schedule: when, what the person has answered, its call, where, who's coming, its notes, and
/// the way to it at its provider. What the schedule knew is shown at once, and the rest as it comes.
struct CalendarEventSheet: View {
    let opened: CalendarModel.Opened
    @Environment(CalendarModel.self) private var calendar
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
            }
            .navigationBarTitleDisplayMode(.inline)
        }
        // Read again when something in the copy changes: it may be this.
        .task(id: calendar.revision) { await read() }
    }

    private func read() async {
        // Being cancelled, it's on its way out of the calendar.
        guard !cancelling else { return }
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
                    Button { openURL(video) } label: { Label(Self.joinWords(video), systemImage: "video") }.foregroundStyle(.tint)
                }
                if let location = event.location, !location.isEmpty { place(location, video: video) }
                if event.repeating { Label("Repeats", systemImage: "repeat").foregroundStyle(.secondary) }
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
                            Label(link.host()?.hasSuffix("google.com") == true ? "Open in Google Calendar" : "Open \(Self.site(link))",
                                  systemImage: "arrow.up.right.square")
                        }
                        .foregroundStyle(.tint)
                    }
                }
                // Made to repeat, it's more than was booked, and is changed where it is.
                if let booked = whole.booked, !booked.cancelled, !whole.event.repeating, booked.end > Date() { cancel(booked) }
            }
        }
        .listStyle(.plain)
        .overlay(alignment: .bottom) {
            if whole == nil, failure == nil { ProgressView().padding() }
        }
    }

    // MARK: Answering

    private func answers(_ event: CalendarEvent) -> some View {
        let shown = sending ?? asking ?? event.answer
        return HStack(spacing: 8) {
            ForEach([(CalendarAnswer.accepted, "Accept"), (.tentative, "Maybe"), (.declined, "Decline")], id: \.0) { answer, words in
                Button {
                    if event.repeating { asking = answer } else if event.answer != answer { Task { await send(event, answer, all: false) } }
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
                    Text(Self.answerWords(guest.answer))
                } label: {
                    Text(guest.`self` ? "\(guest.title) (you)" : guest.title)
                    if guest.organizer { Text("Organizer") }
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
            .confirmationDialog("Cancel this meeting with \(booked.name)?", isPresented: $confirmingCancel, titleVisibility: .visible) {
                Button("Cancel Meeting", role: .destructive) {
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
                Button("Keep It", role: .cancel) {}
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

    private static func site(_ url: URL) -> String {
        let host = url.host() ?? ""
        return host.hasPrefix("www.") ? String(host.dropFirst(4)) : host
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
