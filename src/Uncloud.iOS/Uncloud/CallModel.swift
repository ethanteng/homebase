@preconcurrency import AVFoundation
import Foundation
import LiveKit
import Observation
import UIKit
import UncloudKit

/// One call (docs/calls.md, The iPhone app): its door, with the camera to check, and then being on it. The host says who's on
/// it and who's asking; LiveKit's library has the pictures and sound, which are encrypted here with a key that came from this
/// Uncloud and that the video server is never given.
@MainActor
@Observable
final class CallModel {
    enum Phase: Equatable {
        case door
        case joining
        case on
        case gone(String, again: Bool)
    }

    /// Somebody on it, and what they're sending.
    struct Seat: Identifiable {
        let id: String
        let name: String
        let me: Bool
        let speaking: Bool
        let muted: Bool
        let camera: VideoTrack?
        let screen: VideoTrack?
    }

    /// Another call, asked for while on this one.
    struct Next: Equatable {
        let route: CallRoute
        let title: String?
    }

    let route: CallRoute
    private(set) var phase = Phase.door
    private(set) var title: String
    /// To send to somebody else; nil for a conversation's.
    private(set) var link: String?
    /// Whether the host has said what this is, without which it can't be joined.
    private(set) var known = false
    /// Who was on it already, as the door opened.
    let here: [String]
    /// Over everything else, or a small picture beside it.
    var full = true
    var next: Next?
    /// Where its small picture is on screen, and whatever's asked beside it, for touches to be told apart from the app's.
    @ObservationIgnored var places: [String: CGRect] = [:]

    /// What the person has chosen to send, whatever comes of it.
    private(set) var wantsMic = true
    private(set) var wantsCamera = true
    /// The camera while they're at the door.
    private(set) var preview: LocalVideoTrack?
    /// Whether the camera and microphone have been asked for, which can wait on the person.
    private(set) var asked = false
    private(set) var noMic = false
    private(set) var noCamera = false
    /// Which iOS won't let the app use, for the way to Settings.
    var refused: String?

    private(set) var seats: [Seat] = []
    /// Who fills the screen: whoever last spoke, other than the person.
    private(set) var stage: String?
    private(set) var people: [CallPerson] = []
    private(set) var knocking: [CallKnock] = []
    private(set) var endsAt: Date?
    private(set) var connected = false
    /// Said under the title.
    private(set) var note = ""
    /// Why joining, or something on the call, couldn't be done.
    var failure: String?

    var isGone: Bool { if case .gone = phase { true } else { false } }
    /// On it, or on the way in.
    var isOn: Bool { phase == .on || phase == .joining }
    var others: [Seat] { seats.filter { !$0.me } }
    var me: Seat? { seats.first { $0.me } }
    var sharing: Seat? { others.last { $0.screen != nil } }
    var showingRefused: Bool {
        get { refused != nil }
        set { if !newValue { refused = nil } }
    }

    /// What's said under the title: what's wrong, or when it ends.
    var said: String {
        if !note.isEmpty { return note }
        if let endsAt { return "This call ends at \(endsAt.formatted(date: .omitted, time: .shortened))" }
        return phase == .on && !connected ? "Reconnecting…" : ""
    }

    @ObservationIgnored private let client: UncloudClient
    @ObservationIgnored private let onSignedOut: @MainActor (String) -> Void
    @ObservationIgnored private var ticket: String?
    @ObservationIgnored private var room: Room?
    @ObservationIgnored private var listener: RoomListener?
    /// The phone's sound, kept ready for talking while on the call.
    @ObservationIgnored private var sound: SessionRequirementHandle?
    @ObservationIgnored private var front = true
    /// The connection being made, or made again.
    @ObservationIgnored private var entering: Task<Void, Never>?
    @ObservationIgnored private var beating: Task<Void, Never>?
    /// The camera and microphone being made what's wanted, one change after another.
    @ObservationIgnored private var settling: Task<Void, Never>?

    init(client: UncloudClient, route: CallRoute, title: String?, here: [String], onSignedOut: @escaping @MainActor (String) -> Void) {
        self.client = client
        self.route = route
        self.title = title ?? ""
        self.here = here
        self.onSignedOut = onSignedOut
    }

    // MARK: The door

    func open() {
        settle()
        Task {
            do {
                let about = try await client.aboutCall(route)
                title = about.title
                link = about.link
                known = true
            } catch {
                // Joined meanwhile, as they can be at once when they're back at the door, it's the call that says what's wrong.
                guard phase == .door else { return }
                if case UncloudError.signedOut(let message) = error { return onSignedOut(message) }
                gone(error.localizedDescription, again: false)
            }
        }
    }

    /// Back at the door of one that's over, or that they were cut off from.
    func again() {
        guard isGone else { return }
        phase = .door
        note = ""
        failure = nil
        asked = false
        open()
    }

    func join() {
        guard phase == .door, known else { return }
        phase = .joining
        failure = nil
        // By itself, so leaving doesn't cut it short: the host may have let them in already, and only its answer says how to leave.
        let asking = Task { [client, route] in try await client.joinCall(route) }
        entering = Task {
            do {
                let pass = try await asking.value
                guard !Task.isCancelled else {
                    // Left while the host was letting them in, so it's told now, by something that isn't cancelled itself.
                    let awake = Awake("Leave call")
                    Task { [client] in
                        try? await client.leaveCall(pass.ticket)
                        awake.end()
                    }
                    return
                }
                ticket = pass.ticket
                note = "Connecting…"
                phase = .on
                UIApplication.shared.isIdleTimerDisabled = true
                beat(pass.ticket)
                do { try await enter(pass) } catch { await reconnect(pass.ticket) }
            } catch {
                guard !Task.isCancelled else { return }
                if case UncloudError.signedOut(let message) = error { return onSignedOut(message) }
                phase = .door
                failure = error.localizedDescription
            }
        }
    }

    // MARK: On it

    /// Connects to the video server, and sends what's wanted.
    private func enter(_ pass: CallPass) async throws {
        if sound == nil {
            let held = await Self.holdSound()
            guard !Task.isCancelled, phase == .on else { return }
            sound = held
        }
        let listener = RoomListener { [weak self] in self?.changed() } dropped: { [weak self] in self?.dropped($0) }
        let room = Room(delegate: listener, roomOptions: RoomOptions(
            defaultCameraCaptureOptions: capture,
            // The size it's shown at decides the size of picture that's sent, and one nobody's looking at isn't sent at all.
            adaptiveStream: true,
            dynacast: true,
            encryptionOptions: .sharedKey(pass.key)))
        do {
            try await room.connect(url: pass.url, token: pass.pass)
        } catch {
            await room.disconnect()
            throw error
        }
        guard !Task.isCancelled, phase == .on else {
            await room.disconnect()
            return
        }
        self.listener = listener
        self.room = room
        note = ""
        changed()
        settle()
        // Lost between being connected and being kept here, nobody would have been told.
        if room.connectionState == .disconnected { dropped(room) }
    }

    /// Has the phone's sound ready for talking as well as listening, before anybody's heard. Set up for listening only, as
    /// LiveKit's library does by itself when somebody's already talking, it finds no microphone from then on. This doesn't
    /// listen to anything.
    private static func holdSound() async -> SessionRequirementHandle? {
        await Task.detached { try? AudioManager.shared.audioSession.acquire(requirement: .playbackAndRecording) }.value
    }

    /// Lost for good, as LiveKit's library has it, having tried by itself.
    private func dropped(_ lost: Room) {
        guard lost === room, phase == .on, let ticket else { return }
        room = nil
        listener = nil
        changed()
        entering = Task { await reconnect(ticket) }
    }

    private func reconnect(_ ticket: String) async {
        note = "Reconnecting…"
        for tries in 1...6 {
            try? await Task.sleep(for: .seconds(tries))
            guard !Task.isCancelled, phase == .on else { return }
            do {
                return try await enter(try await client.joinCallAgain(ticket))
            } catch UncloudError.refused(let status, let message) where status == 404 || status == 403 {
                // It's over, or they've been taken off it, which is heard for itself too.
                try? await Task.sleep(for: .seconds(2))
                guard !Task.isCancelled, phase == .on else { return }
                return gone(message, again: false)
            } catch {}
        }
        guard !Task.isCancelled, phase == .on else { return }
        gone("The connection was lost.", again: true)
    }

    /// Says this phone's still here, and hears who else is.
    private func beat(_ ticket: String) {
        beating = Task {
            var version: Int64 = 0
            while !Task.isCancelled {
                do {
                    let view = try await client.beatCall(ticket, version: version)
                    guard !Task.isCancelled else { return }
                    if view.state == "removed" { return gone("You were taken off the call.", again: false) }
                    guard view.state == "on" else { return gone("The call is over.", again: true) }
                    version = view.version
                    people = view.people
                    knocking = view.knocking
                    endsAt = view.endsAt
                    changed()
                } catch UncloudError.refused(status: 404, _) {
                    guard !Task.isCancelled else { return }
                    return gone("The call is over.", again: true)
                } catch {
                    guard !Task.isCancelled else { return }
                    try? await Task.sleep(for: .seconds(3))
                }
            }
        }
    }

    /// What's drawn, from what the library has now.
    private func changed() {
        guard phase == .on, let room else {
            connected = false
            seats = []
            return
        }
        connected = room.connectionState == .connected
        let others = room.remoteParticipants.values.sorted { ($0.joinedAt ?? .distantPast) < ($1.joinedAt ?? .distantPast) }
        seats = (others as [Participant] + [room.localParticipant]).map { person in
            let id = person.identity?.stringValue ?? ""
            return Seat(id: id, name: people.first { $0.id == id }?.name ?? "", me: person === room.localParticipant,
                        speaking: person.isSpeaking, muted: !person.isMicrophoneEnabled(),
                        camera: person.firstCameraVideoTrack, screen: person.firstScreenShareVideoTrack)
        }
        // Whoever's there stays for as long as they're speaking, so two talking at once don't swap back and forth.
        let there = self.others
        guard there.first(where: { $0.id == stage })?.speaking != true else { return }
        let loudest = room.activeSpeakers.compactMap { $0.identity?.stringValue }.first { id in there.contains { $0.id == id } }
        if let loudest { stage = loudest } else if !there.contains(where: { $0.id == stage }) { stage = there.first?.id }
    }

    func answer(_ knock: CallKnock, letIn: Bool) {
        guard let ticket else { return }
        // Off the screen at once. If it didn't get through, the next beat that says anything has them still there.
        knocking.removeAll { $0.id == knock.id }
        Task {
            do { try await client.answerKnock(ticket, id: knock.id, letIn: letIn) } catch UncloudError.refused(let status, let message) where status != 404 {
                failure = message
                if !knocking.contains(knock) { knocking.append(knock) }
            } catch {
                if !knocking.contains(knock) { knocking.append(knock) }
            }
        }
    }

    func remove(_ person: CallPerson) {
        guard let ticket else { return }
        Task {
            do { try await client.removeFromCall(ticket, id: person.id) } catch { failure = error.localizedDescription }
        }
    }

    // MARK: Camera and microphone

    func want(mic: Bool) {
        wantsMic = mic
        settle(asking: mic ? .audio : nil)
    }

    func want(camera: Bool) {
        wantsCamera = camera
        settle(asking: camera ? .video : nil)
    }

    func flip() {
        front.toggle()
        let before = settling
        settling = Task {
            await before?.value
            let track = preview ?? room?.localParticipant.firstCameraPublication?.track as? LocalVideoTrack
            guard wantsCamera, let camera = track?.capturer as? CameraCapturer else { return }
            _ = try? await camera.set(cameraPosition: front ? .front : .back)
        }
    }

    private var capture: CameraCaptureOptions { CameraCaptureOptions(position: front ? .front : .back) }

    /// Makes the camera and microphone what's wanted now, after whatever's being made of them already.
    /// - Parameter asking: Which one was just turned on, so if iOS won't have it, the way to Settings is shown.
    private func settle(asking: AVMediaType? = nil) {
        let before = settling
        settling = Task {
            await before?.value
            let mic = wantsMic && !isGone ? await Self.allowed(.audio) : false
            let camera = wantsCamera && !isGone ? await Self.allowed(.video) : false
            if asking == .audio, wantsMic, !mic, !isGone { refused = "microphone" }
            if asking == .video, wantsCamera, !camera, !isGone { refused = "camera" }
            noMic = wantsMic && !mic
            // Heard before seen: a camera can take a moment to start.
            await settleMic(mic)
            await settleCamera(camera)
            asked = true
        }
    }

    private func settleCamera(_ allowed: Bool) async {
        noCamera = wantsCamera && !allowed
        do {
            if let room, phase == .on {
                let mine = room.localParticipant
                if wantsCamera, allowed {
                    if mine.firstCameraPublication == nil, let preview {
                        // As it was at the door, so the camera doesn't go off and on again.
                        self.preview = nil
                        do { try await mine.publish(videoTrack: preview) } catch {
                            // Not sent, it's still on, and nothing else would turn it off.
                            try? await preview.stop()
                            throw error
                        }
                    } else {
                        try await mine.setCamera(enabled: true, captureOptions: capture)
                    }
                } else {
                    await stopPreview()
                    if mine.firstCameraPublication != nil { try await mine.setCamera(enabled: false) }
                }
                changed()
            } else if wantsCamera, allowed, !isGone {
                guard preview == nil else { return }
                let track = await LocalVideoTrack.createCameraTrack(options: capture)
                try await track.start()
                preview = track
                // Turned off, or gone, while it was starting.
                if isGone { await stopPreview() }
            } else {
                await stopPreview()
            }
        } catch {
            noCamera = true
            await stopPreview()
        }
    }

    private func settleMic(_ allowed: Bool) async {
        guard let room, phase == .on else { return }
        do {
            let mine = room.localParticipant
            if wantsMic, allowed {
                try await mine.setMicrophone(enabled: true)
            } else if mine.firstAudioPublication != nil {
                try await mine.setMicrophone(enabled: false)
            }
            changed()
        } catch {
            guard self.room === room else { return }
            noMic = true
            note = "Others can’t hear you. Turn your microphone off and on."
            return
        }
        if note.hasPrefix("Others can’t hear") { note = "" }
    }

    private func stopPreview() async {
        guard let track = preview else { return }
        preview = nil
        try? await track.stop()
    }

    private static func allowed(_ kind: AVMediaType) async -> Bool {
        switch AVCaptureDevice.authorizationStatus(for: kind) {
        case .authorized: true
        case .notDetermined: await AVCaptureDevice.requestAccess(for: kind)
        default: false
        }
    }

    // MARK: Leaving

    /// Off it, or away from the door. Nothing's sent from then on, and the host is told.
    func leave() { finish(.gone("You left the call.", again: true)) }

    private func gone(_ why: String, again: Bool) { finish(.gone(why, again: again)) }

    private func finish(_ phase: Phase) {
        guard !isGone else { return }
        self.phase = phase
        entering?.cancel()
        beating?.cancel()
        UIApplication.shared.isIdleTimerDisabled = false
        let room = self.room
        let ticket = self.ticket
        let sound = self.sound
        self.room = nil
        self.sound = nil
        self.ticket = nil
        listener = nil
        seats = []
        stage = nil
        people = []
        knocking = []
        endsAt = nil
        connected = false
        note = ""
        next = nil
        settle()
        // Heard even if the app is being closed.
        let awake = Awake("Leave call")
        let client = client
        Task {
            defer { awake.end() }
            async let quiet: Void? = room?.disconnect()
            if let ticket { try? await client.leaveCall(ticket) }
            _ = await quiet
            // Whatever was playing before the call can go on.
            await Task.detached { try? sound?.release() }.value
        }
    }
}

/// What LiveKit's library says, from whichever thread it says it on.
private final class RoomListener: NSObject, RoomDelegate {
    private let changed: @MainActor @Sendable () -> Void
    private let dropped: @MainActor @Sendable (Room) -> Void

    init(changed: @escaping @MainActor @Sendable () -> Void, dropped: @escaping @MainActor @Sendable (Room) -> Void) {
        self.changed = changed
        self.dropped = dropped
    }

    private func change() { Task { @MainActor in changed() } }

    func room(_ room: Room, didUpdateConnectionState connectionState: ConnectionState, from oldConnectionState: ConnectionState) { change() }
    func room(_ room: Room, didDisconnectWithError error: LiveKitError?) { Task { @MainActor in dropped(room) } }
    func room(_ room: Room, participantDidConnect participant: RemoteParticipant) { change() }
    func room(_ room: Room, participantDidDisconnect participant: RemoteParticipant) { change() }
    func room(_ room: Room, didUpdateSpeakingParticipants participants: [Participant]) { change() }
    func room(_ room: Room, participant: Participant, trackPublication: TrackPublication, didUpdateIsMuted isMuted: Bool) { change() }
    func room(_ room: Room, participant: LocalParticipant, didPublishTrack publication: LocalTrackPublication) { change() }
    func room(_ room: Room, participant: LocalParticipant, didUnpublishTrack publication: LocalTrackPublication) { change() }
    func room(_ room: Room, participant: RemoteParticipant, didUnpublishTrack publication: RemoteTrackPublication) { change() }
    func room(_ room: Room, participant: RemoteParticipant, didSubscribeTrack publication: RemoteTrackPublication) { change() }
    func room(_ room: Room, participant: RemoteParticipant, didUnsubscribeTrack publication: RemoteTrackPublication) { change() }
}
