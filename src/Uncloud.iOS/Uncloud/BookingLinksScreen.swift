import SwiftUI
import UncloudKit

/// The person's booking links (docs/calendar.md, The iPhone app): each thing they can be booked for, to share and to turn
/// on and off, the page they're all on, and what's been booked. They're made and changed on the web.
struct BookingLinksScreen: View {
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        Group {
            if let types = calendar.types, let name = calendar.name {
                let bookings = calendar.bookings ?? []
                if types.isEmpty, bookings.isEmpty {
                    ContentUnavailableView {
                        Label("No Booking Links", systemImage: "link")
                    } description: {
                        Text("Make them in Uncloud in a browser.")
                    } actions: {
                        Link("Open Uncloud in Safari", destination: calendar.client.address.url)
                    }
                } else {
                    List {
                        if !types.isEmpty {
                            Section {
                                ForEach(types) { TypeRow(type: $0) }
                            } footer: {
                                if !name.reachable { Text("Nobody outside your home can open these until Access from anywhere is on.") }
                            }
                            if let page = name.page, let url = URL(string: page) {
                                Section {
                                    HStack {
                                        VStack(alignment: .leading, spacing: 2) {
                                            Text("Your page").font(.subheadline).foregroundStyle(.secondary)
                                            Text("/book/\(Text(name.name ?? "").bold())")
                                        }
                                        Spacer()
                                        LinkMenu(url: url, label: "Your page")
                                    }
                                }
                            }
                        }
                        if !bookings.isEmpty {
                            Section("Coming Up") {
                                ForEach(bookings) { BookingRow(booking: $0) }
                            }
                        }
                    }
                    .refreshable { await calendar.loadLinks() }
                }
            } else if let failure = calendar.linksFailure {
                ContentUnavailableView {
                    Label("Can’t Open Booking Links", systemImage: "link")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await calendar.loadLinks() } }
                }
            } else {
                ProgressView()
            }
        }
        .readableWidth()
        .navigationTitle("Booking Links")
        .navigationBarTitleDisplayMode(.large)
        .task { await calendar.loadLinks() }
    }
}

/// What can be done with a link, behind one button: sharing it, copying it and opening it, and for something to be
/// booked for, turning it on or off.
private struct LinkMenu: View {
    /// Nil while it can't be booked, when there's nothing to share.
    let url: URL?
    /// What it's a menu for, to somebody who can't see it.
    let label: String
    var on = true
    var turn: ((Bool) -> Void)?
    @Environment(\.openURL) private var openURL

    var body: some View {
        Menu {
            if let url {
                Section {
                    ShareLink(item: url) { Label("Share…", systemImage: "square.and.arrow.up") }
                    Button("Copy Link", systemImage: "doc.on.doc") { UIPasteboard.general.string = url.absoluteString }
                    Button("Open", systemImage: "safari") { openURL(url) }
                }
            }
            if let turn {
                Button(on ? "Turn Off" : "Turn On", systemImage: "power", role: on ? .destructive : nil) { turn(!on) }
            }
        } label: {
            Label("\(label), options", systemImage: "ellipsis")
                .labelStyle(.iconOnly)
                .fontWeight(.semibold)
                .frame(width: 32, height: 32)
                .background(Color(.tertiarySystemFill), in: .circle)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
                // The circle, not the room to tap around it, ends where the rest of the list does.
                .padding(.trailing, -6)
        }
        // Sharing first, whichever way the menu opens.
        .menuOrder(.fixed)
        // Only the button opens it, not the rest of its row.
        .buttonStyle(.borderless)
    }
}

/// One thing to be booked for: its length and place, whether it's off, and what can be done with its link.
private struct TypeRow: View {
    let type: MeetingType
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                Text(type.name)
                    .fontWeight(.semibold)
                    .foregroundStyle(type.on ? .primary : .secondary)
                Text([type.length, type.place].compactMap(\.self).joined(separator: " · "))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                if let problem = type.problem {
                    Text(problem).font(.footnote).foregroundStyle(.red)
                }
            }
            Spacer(minLength: 0)
            if !type.on { Text("Off").foregroundStyle(.secondary) }
            // It waits for the host, rather than say what may not be so.
            LinkMenu(url: type.on ? type.link.flatMap(URL.init(string:)) : nil, label: type.name, on: type.on) { on in
                Task { await calendar.turn(type, on: on) }
            }
            .disabled(calendar.turning.contains(type.id))
        }
    }
}

/// Somebody who has booked a time: tapped, its event opens, while it's there.
private struct BookingRow: View {
    let booking: CalendarBooking
    @Environment(CalendarModel.self) private var calendar

    var body: some View {
        if let event = booking.event, !booking.cancelled {
            Button { calendar.opened = .init(id: event) } label: { line.contentShape(.rect) }
                .buttonStyle(.plain)
        } else {
            line
        }
    }

    private var line: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 2) {
                Text(booking.name).fontWeight(.semibold).strikethrough(booking.cancelled)
                if booking.cancelled {
                    Text("Cancelled").font(.subheadline).foregroundStyle(.red)
                    if let reason = booking.reason, !reason.isEmpty { Text(reason).font(.subheadline).foregroundStyle(.secondary) }
                } else {
                    Text(booking.type).font(.subheadline).foregroundStyle(.secondary)
                }
            }
            Spacer()
            VStack(alignment: .trailing, spacing: 2) {
                Text(CalendarWords.near(CalendarDay(booking.start, in: calendar.zone), today: calendar.today, weekday: .abbreviated, month: .abbreviated))
                Text(CalendarWords.time(booking.start, in: calendar.zone))
            }
            .font(.subheadline)
            .foregroundStyle(.secondary)
            .strikethrough(booking.cancelled)
        }
        .accessibilityElement(children: .combine)
    }
}
