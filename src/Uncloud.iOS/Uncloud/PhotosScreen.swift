import Photos
import SwiftUI
import UncloudKit

/// The camera roll by day, beside My files on the Files tab (docs/ios.md, Backing up photos); or, until there's anything in it, turning
/// backup on.
struct PhotosScreen: View {
    let photos: PhotosModel
    let settings: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.horizontalSizeClass) private var width
    @State private var pickingDate = false
    @State private var wanted: Date?
    @State private var turningOn = false

    private var days: [PhotoDay] { photos.days ?? [] }

    var body: some View {
        Group {
            if days.isEmpty, photos.backup == .off, photos.days != nil {
                ScrollView { TurnOnBackup(photos: photos).padding(.top, 24) }
            } else {
                roll
            }
        }
        .navigationTitle("Photos")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if !days.isEmpty {
                ToolbarItem(placement: .topBarLeading) { Button("Go to a Date", systemImage: "calendar") { pickingDate = true } }
            }
            ToolbarItem(placement: .topBarTrailing) { Button("Settings", systemImage: "gear", action: settings) }
        }
        .task { await photos.load() }
        // Left alone, the phone would lock, and iOS would stop what's being sent.
        .onChange(of: photos.isSending, initial: true) { _, sending in UIApplication.shared.isIdleTimerDisabled = sending }
        // Back from another tab, it's the same screen, and nothing about it has changed.
        .onAppear { UIApplication.shared.isIdleTimerDisabled = photos.isSending }
        .onDisappear { UIApplication.shared.isIdleTimerDisabled = false }
        .sheet(isPresented: $pickingDate) {
            DaySheet(days: days) { wanted = $0 }
        }
        .sheet(isPresented: $turningOn) {
            NavigationStack {
                ScrollView { TurnOnBackup(photos: photos) { turningOn = false }.padding(.top, 8) }
                    .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel", systemImage: "xmark") { turningOn = false } } }
            }
        }
    }

    private var roll: some View {
        ScrollViewReader { proxy in
            ScrollView {
                BackupStatus(photos: photos) { turningOn = true }
                if let failure = photos.failure, !days.isEmpty {
                    Label(failure, systemImage: "exclamationmark.triangle")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .padding(.horizontal)
                }
                LazyVGrid(columns: [GridItem(.adaptive(minimum: width == .regular ? 130 : 88), spacing: 2)], spacing: 2) {
                    ForEach(days) { day in
                        Section {
                            ForEach(day.photos) { photo in
                                Button { model.open(photo.entry) } label: { PhotoCell(photo: photo, photos: photos) }
                                    .buttonStyle(.plain)
                            }
                        } header: {
                            Text(Self.name(of: day.start))
                                .font(.headline)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.horizontal)
                                .padding(.top, 16)
                                .padding(.bottom, 6)
                                .accessibilityAddTraits(.isHeader)
                                .id(day.start)
                        }
                    }
                }
            }
            .refreshable { await photos.load() }
            .overlay { placeholder }
            .onChange(of: wanted) { _, date in
                guard let date else { return }
                wanted = nil
                if let day = PhotoDay.nearest(to: date, in: days) { proxy.scrollTo(day.start, anchor: .top) }
            }
        }
    }

    @ViewBuilder
    private var placeholder: some View {
        if days.isEmpty {
            if photos.days == nil, let failure = photos.failure {
                ContentUnavailableView {
                    Label("Can’t Show Your Photos", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(failure)
                } actions: {
                    Button("Try Again") { Task { await photos.load() } }
                }
            } else if photos.days == nil {
                ProgressView()
            } else {
                ContentUnavailableView("No Photos Yet", systemImage: "photo.on.rectangle")
                    // How sending them is getting on is over it.
                    .allowsHitTesting(false)
            }
        }
    }

    /// A day as it's said over its photos: with its year, when it's another.
    static func name(of day: Date, calendar: Calendar = .current) -> String {
        if calendar.isDateInToday(day) { return String(localized: "Today") }
        let style = Date.FormatStyle.dateTime.weekday(.wide).month(.wide).day()
        return day.formatted(calendar.isDate(day, equalTo: .now, toGranularity: .year) ? style : style.year())
    }
}

/// One photo or video, as a square.
private struct PhotoCell: View {
    let photo: RollPhoto
    let photos: PhotosModel
    @State private var picture: UIImage?
    @State private var looked = false

    var body: some View {
        Color(.secondarySystemFill)
            .aspectRatio(1, contentMode: .fit)
            .overlay {
                if let picture = picture ?? photos.pictureInHand(of: photo) {
                    Image(uiImage: picture).resizable().scaledToFill()
                } else if looked {
                    Image(systemName: photo.kind == .video ? "video" : "photo").foregroundStyle(.secondary)
                }
            }
            .clipped()
            .overlay(alignment: .bottomTrailing) {
                if let length = photo.length {
                    Text(length)
                        .font(.caption2.weight(.semibold))
                        .monospacedDigit()
                        .foregroundStyle(.white)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(.black.opacity(0.6), in: .capsule)
                        .padding(5)
                }
            }
            .contentShape(.rect)
            .task(id: photos.pictureKey(of: photo)) {
                picture = nil
                looked = false
                let result = await photos.picture(of: photo)
                guard !Task.isCancelled else { return }
                picture = result
                looked = true
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(Text("\(photo.kind == .video ? String(localized: "Video") : String(localized: "Photo")), \(photo.date.formatted(date: .long, time: .shortened))"))
    }
}

/// How backing up is getting on, over the photos.
private struct BackupStatus: View {
    let photos: PhotosModel
    let turnOn: () -> Void
    @Environment(\.openURL) private var openURL

    var body: some View {
        VStack(spacing: 8) {
            switch photos.backup {
            case .off:
                row(Text("Backup is off")) { Button("Turn On", action: turnOn) }
            case .noAccess:
                row(Text("Uncloud can’t see your photos")) { settings }
            case .looking:
                quiet(Text("Looking for new photos…"))
            case .sending(let left, let done):
                card(left: left, Text("Keep Uncloud open")) { ProgressView(value: done) }
            case .waitingForWiFi(let left):
                card(left: left, Text("Waiting for Wi-Fi")) {}
            case .stopped(let why, let left):
                card(left: left, nil) {
                    Text(why).font(.subheadline).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
                    Button("Try Again") { photos.tryAgain() }.font(.subheadline).frame(maxWidth: .infinity, alignment: .leading)
                }
            case .upToDate(let date):
                TimelineView(.everyMinute) { _ in quiet(Text("Backed up \(Self.ago(date))")) }
            case .couldNot(let count):
                row(Text(count == 1 ? "1 couldn’t be backed up" : "\(count) couldn’t be backed up")) { Button("Try Again") { photos.tryAgain() } }
            }
            // Backed up is then only what iOS lets it see.
            if photos.backup != .off, photos.access == .limited {
                row(Text("Uncloud can see only some of your photos")) { settings }
            }
        }
        .padding(.horizontal)
        .padding(.top, 8)
    }

    private var settings: some View {
        Button("Settings") { if let url = URL(string: UIApplication.openSettingsURLString) { openURL(url) } }
    }

    /// When something was, as it's said: just now, 2 minutes ago, yesterday.
    /// - Parameter alone: Whether that's all that's said, and so starts with a capital.
    static func ago(_ date: Date, alone: Bool = false) -> String {
        if date.timeIntervalSinceNow > -60 { return alone ? String(localized: "Just now") : String(localized: "just now") }
        var style = Date.RelativeFormatStyle(presentation: .named)
        style.capitalizationContext = alone ? .standalone : .middleOfSentence
        return date.formatted(style)
    }

    private func quiet(_ text: Text) -> some View {
        text.font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity)
    }

    private func row(_ text: Text, @ViewBuilder button: () -> some View) -> some View {
        HStack {
            text.frame(maxWidth: .infinity, alignment: .leading)
            button()
        }
        .font(.subheadline)
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(Color(.secondarySystemBackground), in: .rect(cornerRadius: 16))
    }

    private func card(left: Int, _ what: Text?, @ViewBuilder more: () -> some View) -> some View {
        VStack(spacing: 10) {
            HStack(alignment: .firstTextBaseline) {
                Text("\(left) left").font(.headline).monospacedDigit()
                Spacer()
                what?.font(.subheadline).foregroundStyle(.secondary)
            }
            more()
        }
        .padding(16)
        .background(Color(.secondarySystemBackground), in: .rect(cornerRadius: 16))
        .accessibilityElement(children: .contain)
    }
}

/// Which photos to back up: everything, or those from a day on.
struct StartChoice: View {
    @Binding var from: Date?
    /// The day that was chosen last, kept while everything is.
    @State private var day: Date

    init(from: Binding<Date?>) {
        _from = from
        _day = State(initialValue: from.wrappedValue ?? .now)
    }

    var body: some View {
        choice("Everything on this \(UIDevice.current.model)", chosen: from == nil) { from = nil }
        choice("Starting from a date", chosen: from != nil) { from = day }
        if from != nil {
            DatePicker("From", selection: Binding { day } set: { day = $0; from = $0 }, in: ...Date.now, displayedComponents: .date)
        }
    }

    private func choice(_ title: LocalizedStringKey, chosen: Bool, choose: @escaping () -> Void) -> some View {
        Button { withAnimation { choose() } } label: {
            HStack {
                Text(title).foregroundStyle(Color.primary)
                Spacer()
                if chosen { Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint) }
            }
            .contentShape(.rect)
        }
        .accessibilityAddTraits(chosen ? .isSelected : [])
    }
}

/// Turning backup on: which photos, and then iOS asks whether the app may see them.
struct TurnOnBackup: View {
    let photos: PhotosModel
    var done: () -> Void = {}
    @Environment(\.openURL) private var openURL
    @State private var from: Date? = .now
    @State private var busy = false
    @State private var refused = false
    @State private var failure: String?

    var body: some View {
        VStack(spacing: 24) {
            ZStack {
                sample("SampleSnowman").rotationEffect(.degrees(-9)).offset(x: -76, y: 8)
                sample("SampleCake").rotationEffect(.degrees(8)).offset(x: 76, y: 10)
                sample("SampleDog").rotationEffect(.degrees(-1)).offset(y: -8)
            }
            .frame(height: 160)
            .accessibilityHidden(true)
            Text("Back up your photos and videos")
                .font(.title.bold())
                .multilineTextAlignment(.center)
            VStack(spacing: 0) {
                Group(subviews: StartChoice(from: $from)) { rows in
                    ForEach(rows) { row in
                        if row.id != rows.first?.id { Divider().padding(.leading, 16) }
                        row.buttonStyle(.plain).padding(.horizontal, 16).frame(minHeight: 54)
                    }
                }
            }
            .background(Color(.secondarySystemBackground), in: .rect(cornerRadius: 18))
            VStack(spacing: 14) {
                Button {
                    busy = true
                    Task {
                        do { if try await photos.turnOn(from: from) { done() } else { refused = true } } catch { failure = error.localizedDescription }
                        busy = false
                    }
                } label: {
                    Text("Turn On").font(.headline).frame(maxWidth: .infinity, minHeight: 36)
                }
                .buttonStyle(.borderedProminent)
                .buttonBorderShape(.capsule)
                .disabled(busy)
                Text("They’re sent while Uncloud is open.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
        }
        .padding(.horizontal, 24)
        .frame(maxWidth: 480)
        .frame(maxWidth: .infinity)
        .alert("Uncloud Can’t See Your Photos", isPresented: $refused) {
            Button("Settings") { if let url = URL(string: UIApplication.openSettingsURLString) { openURL(url) } }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Allow Full Access to Photos for Uncloud in Settings, then turn on backup.")
        }
        .alert("Can’t Turn On Backup", isPresented: Binding { failure != nil } set: { if !$0 { failure = nil } }, presenting: failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }

    private func sample(_ name: String) -> some View {
        Image(name)
            .resizable()
            .frame(width: 112, height: 112)
            .clipShape(.rect(cornerRadius: 14))
            .padding(4)
            .background(Color(.systemBackground), in: .rect(cornerRadius: 18))
            .shadow(color: .black.opacity(0.18), radius: 9, y: 6)
    }
}

/// Goes to a day. The photos behind it go there as it's picked, and it stays: turning to another month or year picks one on the way.
private struct DaySheet: View {
    let days: [PhotoDay]
    let go: (Date) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var date = Date.now

    var body: some View {
        NavigationStack {
            DatePicker("Date", selection: Binding { date } set: { date = $0; go($0) },
                       in: (days.last?.start ?? .distantPast)...max(.now, days.first?.start ?? .now), displayedComponents: .date)
                .datePickerStyle(.graphical)
                .padding(.horizontal)
                .frame(maxHeight: .infinity, alignment: .top)
                .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done", systemImage: "checkmark") { dismiss() } } }
        }
        .presentationDetents([.height(440)])
        .presentationBackgroundInteraction(.enabled)
    }
}

/// Backing up photos, in Settings.
struct PhotosSection: View {
    let photos: PhotosModel
    @State private var failure: String?

    var body: some View {
        Section("Photos") {
            if let plan = photos.ledger.plan {
                Toggle("Back Up Photos and Videos", isOn: Binding { true } set: { if !$0 { change { try await photos.turnOff() } } })
                NavigationLink {
                    StartDateView(photos: photos, from: plan.from)
                } label: {
                    LabeledContent("Start Date") { if let from = plan.from { Text(from, format: .dateTime.year().month().day()) } else { Text("Everything") } }
                }
                Toggle("Use Cellular Data", isOn: Binding { photos.ledger.cellular } set: { on in change { try photos.allowCellular(on) } })
                if let last = photos.ledger.lastBackup {
                    LabeledContent("Last Backup") { TimelineView(.everyMinute) { _ in Text(BackupStatus.ago(last, alone: true)) } }
                }
            } else {
                NavigationLink("Back Up Photos and Videos") { TurnOnPage(photos: photos) }
            }
        }
        .alert("Can’t Change Photo Backup", isPresented: Binding { failure != nil } set: { if !$0 { failure = nil } }, presenting: failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { failure in
            Text(failure)
        }
    }

    private func change(_ work: @escaping () async throws -> Void) {
        Task { do { try await work() } catch { failure = error.localizedDescription } }
    }
}

private struct TurnOnPage: View {
    let photos: PhotosModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        ScrollView { TurnOnBackup(photos: photos) { dismiss() }.padding(.top, 8) }
    }
}

/// Changes which photos are backed up. Nothing that's there already is taken away.
private struct StartDateView: View {
    let photos: PhotosModel
    @State var from: Date?
    @Environment(\.dismiss) private var dismiss
    @State private var failure: String?

    var body: some View {
        Form { StartChoice(from: $from) }
            .readableWidth()
            .navigationTitle("Start Date")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save", systemImage: "checkmark") {
                        Task {
                            do { _ = try await photos.turnOn(from: from); dismiss() } catch { failure = error.localizedDescription }
                        }
                    }
                }
            }
            .alert("Can’t Change the Start Date", isPresented: Binding { failure != nil } set: { if !$0 { failure = nil } }, presenting: failure) { _ in
                Button("OK", role: .cancel) {}
            } message: { failure in
                Text(failure)
            }
    }
}
