import LiveKit
import SwiftUI
import UncloudKit

/// A call's door (docs/calls.md, The iPhone app): the camera to check, who's there, and the way in.
struct CallDoor: View {
    let calls: CallsModel
    let call: CallModel

    var body: some View {
        VStack(spacing: 20) {
            ZStack(alignment: .bottom) {
                Color(white: 0.13)
                if let preview = call.preview {
                    SwiftUIVideoView(preview)
                } else if !call.wantsCamera || call.asked {
                    Text(call.wantsCamera ? "No camera" : "Camera off")
                        .foregroundStyle(.white.opacity(0.7))
                        .frame(maxHeight: .infinity)
                }
                HStack(spacing: 16) {
                    MicButton(call: call)
                    CameraButton(call: call)
                    FlipButton(call: call)
                }
                .padding(.bottom, 20)
            }
            .clipShape(.rect(cornerRadius: 28))
            .frame(maxWidth: 520)
            VStack(spacing: 10) {
                Text(call.title.isEmpty ? " " : call.title)
                    .font(.title.weight(.bold))
                    .multilineTextAlignment(.center)
                    .accessibilityAddTraits(.isHeader)
                if !call.here.isEmpty {
                    HStack(spacing: 8) {
                        CallFaces(names: call.here, size: 26)
                        Text("\(CallWords.together(call.here)) \(call.here.count == 1 ? "is" : "are") here").foregroundStyle(.secondary)
                    }
                    .accessibilityElement(children: .combine)
                }
                if let failure = call.failure { Text(failure).foregroundStyle(.red).multilineTextAlignment(.center) }
            }
            Button { call.join() } label: {
                Group {
                    if call.phase == .joining { ProgressView().tint(.white) } else { Text("Join").fontWeight(.semibold) }
                }
                .frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .buttonBorderShape(.capsule)
            .controlSize(.large)
            .disabled(!call.known || call.phase == .joining)
            .frame(maxWidth: 520)
        }
        .padding(.horizontal, 20)
        .padding(.top, 72)
        .padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(.systemBackground))
        .overlay(alignment: .topLeading) { CloseButton { calls.close() } }
    }
}

/// On a call: whoever's talking fills the screen, with everybody else small, and round buttons over them.
struct CallScreen: View {
    @Bindable var call: CallModel
    let leave: () -> Void
    @State private var showingPeople = false

    /// Who fills it: a screen that's shared, whoever's talking, or the person while there's nobody else.
    private var main: CallModel.Seat? { call.sharing ?? call.others.first { $0.id == call.stage } ?? call.others.first ?? call.me }
    /// Everybody small, the person last.
    private var small: [CallModel.Seat] {
        guard let main else { return [] }
        return call.seats.filter { $0.id != main.id || call.sharing != nil && main.camera != nil }
    }

    var body: some View {
        ZStack {
            Color(white: 0.09).ignoresSafeArea()
            if let main {
                CallPicture(seat: main, screen: call.sharing != nil, avatar: 128).ignoresSafeArea()
                .accessibilityElement()
                .accessibilityLabel(main.me ? "You" : call.sharing != nil ? "\(main.name)’s screen" : main.name)
            }
            VStack(spacing: 12) {
                top
                ForEach(call.knocking) { KnockCard(knock: $0, call: call) }
                if small.count == 1, let only = small.first {
                    tile(only, width: 118, height: 172).frame(maxWidth: .infinity, alignment: .trailing)
                }
                Spacer(minLength: 0)
                if call.phase == .on, call.connected, call.others.isEmpty { alone }
                if call.others.count > 1 || call.sharing != nil, let main { name(of: main).frame(maxWidth: .infinity, alignment: .leading) }
                if small.count > 1 { tiles }
                buttons
            }
            .padding(.horizontal, 16)
            .padding(.bottom, 8)
        }
        .environment(\.colorScheme, .dark)
        .sheet(isPresented: $showingPeople) { CallPeople(call: call) }
        .alert("Can’t Do That", isPresented: Binding(get: { call.failure != nil }, set: { if !$0 { call.failure = nil } }), presenting: call.failure) { _ in
            Button("OK", role: .cancel) {}
        } message: { Text($0) }
    }

    private var top: some View {
        HStack(alignment: .top) {
            RoundButton("Make Small", systemImage: "arrow.down.right.and.arrow.up.left", size: 44) { call.full = false }
            Spacer(minLength: 8)
            VStack(spacing: 4) {
                Text(call.title).font(.headline).lineLimit(1)
                if !call.said.isEmpty { Text(call.said).font(.footnote).multilineTextAlignment(.center) }
            }
            .foregroundStyle(.white)
            .padding(.horizontal, 16)
            .padding(.vertical, 11)
            .background(.black.opacity(0.45), in: .rect(cornerRadius: 22))
            .accessibilityElement(children: .combine)
            Spacer(minLength: 8)
            SoundButton()
        }
        .padding(.top, 4)
    }

    private var alone: some View {
        VStack(spacing: 14) {
            Text("Nobody else is here yet").foregroundStyle(.white)
            if let link = call.link, let url = URL(string: link) {
                ShareLink(item: url) { Label("Share Link", systemImage: "square.and.arrow.up") }
                    .buttonStyle(.borderedProminent)
                    .buttonBorderShape(.capsule)
                    // The darker blue, which white can be read on.
                    .environment(\.colorScheme, .light)
            }
        }
        .padding(20)
        .background(.black.opacity(0.45), in: .rect(cornerRadius: 24))
        .padding(.bottom, 12)
    }

    private var tiles: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) { ForEach(small) { tile($0, width: 78, height: 104) } }
        }
        .defaultScrollAnchor(.leading)
        .scrollClipDisabled()
    }

    private func tile(_ seat: CallModel.Seat, width: CGFloat, height: CGFloat) -> some View {
        CallPicture(seat: seat, screen: false, avatar: width * 0.5)
            .frame(width: width, height: height)
            .background(Color(white: 0.2))
            .overlay(alignment: .bottomLeading) {
                if seat.muted {
                    Image(systemName: "mic.slash.fill").font(.caption).foregroundStyle(.white).padding(6).background(.black.opacity(0.45), in: .circle).padding(5)
                }
            }
            .clipShape(.rect(cornerRadius: 16))
            .overlay { RoundedRectangle(cornerRadius: 16).strokeBorder(seat.speaking ? Color.green : .white.opacity(0.18), lineWidth: seat.speaking ? 2.5 : 1) }
            .accessibilityElement()
            .accessibilityLabel((seat.me ? "You" : seat.name) + (seat.muted ? ", muted" : ""))
    }

    private func name(of seat: CallModel.Seat) -> some View {
        HStack(spacing: 6) {
            if seat.muted { Image(systemName: "mic.slash.fill").accessibilityLabel("Muted") }
            Text(call.sharing != nil ? "\(seat.name.isEmpty ? "Somebody" : seat.name)’s screen" : seat.name).lineLimit(1)
        }
        .font(.subheadline.weight(.semibold))
        .foregroundStyle(.white)
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(.black.opacity(0.45), in: .capsule)
    }

    private var buttons: some View {
        HStack(spacing: 0) {
            MicButton(call: call)
            Spacer(minLength: 8)
            CameraButton(call: call)
            Spacer(minLength: 8)
            FlipButton(call: call)
            Spacer(minLength: 8)
            RoundButton("People", systemImage: "person.2.fill") { showingPeople = true }
            Spacer(minLength: 8)
            RoundButton("Leave", systemImage: "phone.down.fill", fill: .red, action: leave)
        }
        .frame(maxWidth: 380)
    }
}

/// The call beside whatever else is on screen: whoever's talking, in a corner it can be dragged to. Touching it brings the
/// call back; and somebody asking to be let in is asked about here too.
struct CallSmall: View {
    let calls: CallsModel
    @Bindable var call: CallModel
    @AppStorage("call.corner") private var corner = Corner.bottomTrailing
    @State private var drag = CGSize.zero

    enum Corner: String {
        case topLeading, topTrailing, bottomLeading, bottomTrailing

        var alignment: Alignment {
            switch self {
            case .topLeading: .topLeading
            case .topTrailing: .topTrailing
            case .bottomLeading: .bottomLeading
            case .bottomTrailing: .bottomTrailing
            }
        }
    }

    private var seat: CallModel.Seat? { call.sharing ?? call.others.first { $0.id == call.stage } ?? call.others.first ?? call.me }

    var body: some View {
        GeometryReader { space in
            picture
                .frame(width: 112, height: 164)
                .clipShape(.rect(cornerRadius: 20))
                .overlay { RoundedRectangle(cornerRadius: 20).strokeBorder(.white.opacity(0.25)) }
                .shadow(color: .black.opacity(0.3), radius: 12, y: 4)
                .contentShape(.rect)
                .onTapGesture { back() }
                .accessibilityElement()
                .accessibilityLabel("Call: \(call.title)")
                .accessibilityAddTraits(.isButton)
                .accessibilityAction { back() }
                .place("picture", in: call)
                .offset(drag)
                .gesture(DragGesture(coordinateSpace: .global)
                    .onChanged { drag = $0.translation }
                    .onEnded { end in
                        let to = end.predictedEndLocation
                        withAnimation(.snappy) {
                            corner = to.y < space.size.height / 2 ? (to.x < space.size.width / 2 ? .topLeading : .topTrailing)
                                : (to.x < space.size.width / 2 ? .bottomLeading : .bottomTrailing)
                            drag = .zero
                        }
                    })
                .padding(.horizontal, 14)
                // Clear of a title at the top, and of the tab bar at the bottom.
                .padding(.top, 56)
                .padding(.bottom, 64)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: corner.alignment)
        }
        .overlay(alignment: .top) {
            VStack(spacing: 8) { ForEach(call.knocking) { KnockCard(knock: $0, call: call) } }
                .place("knocks", in: call)
                .padding(.horizontal, 16)
        }
        .onDisappear { call.places = [:] }
        // Over by itself while it's small: said for a moment, and put away.
        .task(id: call.isGone) {
            guard call.isGone else { return }
            try? await Task.sleep(for: .seconds(4))
            if !Task.isCancelled, !call.full { calls.close() }
        }
    }

    private func back() {
        UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
        call.full = true
    }

    @ViewBuilder
    private var picture: some View {
        ZStack {
            Color(white: 0.13)
            if case .gone(let why, _) = call.phase {
                Text(why).font(.footnote.weight(.semibold)).foregroundStyle(.white).multilineTextAlignment(.center).padding(8)
            } else if let seat {
                CallPicture(seat: seat, screen: call.sharing != nil, avatar: 56)
            } else {
                ProgressView().tint(.white)
            }
        }
    }
}

extension View {
    /// Says where this is on screen, so touches there are the call's and not the app's under it.
    fileprivate func place(_ name: String, in call: CallModel) -> some View {
        onGeometryChange(for: CGRect.self) { $0.frame(in: .global) } action: { call.places[name] = $0 }
    }
}

/// What somebody's sending, or their initials.
struct CallPicture: View {
    let seat: CallModel.Seat
    /// Their screen, all of it, rather than their camera.
    let screen: Bool
    let avatar: CGFloat

    var body: some View {
        if screen, let track = seat.screen {
            SwiftUIVideoView(track, layoutMode: .fit, mirrorMode: .off)
        } else if let track = seat.camera {
            SwiftUIVideoView(track)
        } else {
            CallFace(name: seat.name, size: avatar).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }
}

/// Somebody on a call, by their name: a guest is known here by nothing else.
struct CallFace: View {
    let name: String
    let size: CGFloat

    var body: some View {
        let colors = ChatAvatar.colors(name)
        Text(name.prefix(1).uppercased())
            .font(.system(size: size * 0.42, weight: .semibold))
            .foregroundStyle(colors.initial)
            .frame(width: size, height: size)
            .background(colors.background, in: .circle)
            .accessibilityHidden(true)
    }
}

/// Up to three of them, overlapping.
struct CallFaces: View {
    let names: [String]
    let size: CGFloat

    var body: some View {
        HStack(spacing: -size * 0.3) {
            ForEach(Array(names.prefix(3).enumerated()), id: \.offset) { index, name in
                CallFace(name: name, size: size)
                    .overlay { Circle().strokeBorder(Color(.secondarySystemGroupedBackground), lineWidth: 1.5) }
                    .zIndex(Double(-index))
            }
        }
    }
}

private struct KnockCard: View {
    let knock: CallKnock
    let call: CallModel

    var body: some View {
        VStack(spacing: 12) {
            HStack(spacing: 10) {
                CallFace(name: knock.name, size: 34)
                Text("\(Text(knock.name).bold()) wants to join").lineLimit(2).frame(maxWidth: .infinity, alignment: .leading)
            }
            HStack(spacing: 8) {
                Button { call.answer(knock, letIn: true) } label: { Text("Let In").frame(maxWidth: .infinity) }.buttonStyle(.borderedProminent)
                Button { call.answer(knock, letIn: false) } label: { Text("Turn Away").foregroundStyle(.black).frame(maxWidth: .infinity) }.buttonStyle(.bordered)
                    .tint(.gray)
            }
            .fontWeight(.semibold)
        }
        .font(.subheadline)
        .buttonBorderShape(.capsule)
        .padding(12)
        .background {
            RoundedRectangle(cornerRadius: 20).fill(Color(.systemBackground)).shadow(color: .black.opacity(0.2), radius: 10, y: 3)
        }
        .frame(maxWidth: 520)
        .environment(\.colorScheme, .light)
        .onAppear { AccessibilityNotification.Announcement("\(knock.name) wants to join").post() }
    }
}

/// Everybody on it, with the way to take a guest off it and to send its link.
private struct CallPeople: View {
    let call: CallModel
    @Environment(\.dismiss) private var dismiss
    @State private var removing: CallPerson?

    var body: some View {
        NavigationStack {
            List {
                ForEach(call.people) { person in
                    HStack(spacing: 12) {
                        CallFace(name: person.name, size: 36)
                        VStack(alignment: .leading) {
                            Text(person.id == call.me?.id ? "\(person.name) (you)" : person.name)
                            if person.guest { Text("Guest").font(.caption).foregroundStyle(.secondary) }
                        }
                        Spacer()
                        if person.guest { Button("Remove") { removing = person }.buttonStyle(.borderless) }
                    }
                }
                if let link = call.link, let url = URL(string: link) {
                    Section { ShareLink(item: url) { Label("Share Link", systemImage: "square.and.arrow.up") } }
                }
            }
            .navigationTitle("People")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done", systemImage: "checkmark") { dismiss() } } }
            .alert("Take \(removing?.name ?? "") off the call?", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }), presenting: removing) { person in
                Button("Remove", role: .destructive) { call.remove(person) }
                Button("Cancel", role: .cancel) {}
            }
        }
        .presentationDetents([.medium, .large])
        // Not the see-through one, over moving pictures.
        .presentationBackground(Color(.systemGroupedBackground))
    }
}

// MARK: - Buttons

private struct RoundButton: View {
    let title: String
    let systemImage: String
    var size: CGFloat = 60
    var fill = Color.black.opacity(0.5)
    var icon = Color.white
    let action: () -> Void

    init(_ title: String, systemImage: String, size: CGFloat = 60, fill: Color = .black.opacity(0.5), icon: Color = .white, action: @escaping () -> Void) {
        self.title = title
        self.systemImage = systemImage
        self.size = size
        self.fill = fill
        self.icon = icon
        self.action = action
    }

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: size * 0.36, weight: .semibold))
                .foregroundStyle(icon)
                .frame(width: size, height: size)
                .background(fill, in: .circle)
                .overlay { Circle().strokeBorder(.white.opacity(0.12)) }
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(title)
    }
}

private struct MicButton: View {
    let call: CallModel

    var body: some View {
        let on = call.wantsMic && !call.noMic
        RoundButton(on ? "Mute" : "Unmute", systemImage: on ? "mic.fill" : "mic.slash.fill", fill: on ? .black.opacity(0.5) : .white, icon: on ? .white : .black) {
            call.want(mic: !on)
        }
    }
}

private struct CameraButton: View {
    let call: CallModel

    var body: some View {
        let on = call.wantsCamera && !call.noCamera
        RoundButton(on ? "Stop Video" : "Start Video", systemImage: on ? "video.fill" : "video.slash.fill", fill: on ? .black.opacity(0.5) : .white, icon: on ? .white : .black) {
            call.want(camera: !on)
        }
    }
}

private struct FlipButton: View {
    let call: CallModel

    var body: some View {
        let on = call.wantsCamera && !call.noCamera
        RoundButton("Flip Camera", systemImage: "arrow.triangle.2.circlepath.camera.fill") { call.flip() }
            .opacity(on ? 1 : 0.4)
            .disabled(!on)
    }
}

/// Where the sound goes: the system's own list of speakers and headphones.
private struct SoundButton: View {
    var body: some View {
        SwiftUIAudioRoutePickerButton()
            .tint(.white)
            .frame(width: 44, height: 44)
            .background(.black.opacity(0.5), in: .circle)
            .overlay { Circle().strokeBorder(.white.opacity(0.12)).allowsHitTesting(false) }
            .accessibilityLabel("Sound")
    }
}
