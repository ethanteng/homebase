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
                                        ShareButton(url: url, label: "Share your page")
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

/// The system's way to share an address, big enough to tap beside a switch.
private struct ShareButton: View {
    let url: URL
    let label: String

    var body: some View {
        ShareLink(item: url) {
            Label(label, systemImage: "square.and.arrow.up")
                .labelStyle(.iconOnly)
                .font(.title3)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .buttonStyle(.borderless)
    }
}

/// One thing to be booked for: its length and place, sharing its link, and whether it can be booked.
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
            if type.on, let link = type.link.flatMap(URL.init(string:)) { ShareButton(url: link, label: "Share \(type.name)") }
            // It waits for the host, rather than say what may not be so.
            Toggle(type.name, isOn: Binding(get: { type.on }, set: { on in Task { await calendar.turn(type, on: on) } }))
                .labelsHidden()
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
