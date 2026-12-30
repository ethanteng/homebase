import SwiftUI
import UIKit

/// Where a call is shown: in a window of its own over the app's, so it's there whatever the app is showing, a sheet too. As
/// a small picture, only the picture itself is touched, and everything around it is the app's as before.
@MainActor
final class CallWindow {
    private var window: Over?
    private var watching: (any NSObjectProtocol)?

    func show(_ calls: CallsModel) {
        // What was being typed is put away, as its keyboard would be under this.
        UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
        guard window == nil, let scene = Self.scene() else { return }
        let window = Over(windowScene: scene)
        let shown = UIHostingController(rootView: CallOver(calls: calls) { [weak window] covers in
            window?.accessibilityViewIsModal = covers
            // At a level above the app's, VoiceOver finds nothing of the app's own, though the picture covers only a corner of it.
            window?.windowLevel = covers ? .normal + 1 : .normal
        })
        shown.view.backgroundColor = .clear
        window.rootViewController = shown
        window.touched = { [weak calls] point in
            guard let call = calls?.current else { return false }
            return call.full || call.places.values.contains { $0.contains(point) }
        }
        window.isHidden = false
        self.window = window
        // Its window closed, on an iPad that has several: the call goes on in another.
        watching = NotificationCenter.default.addObserver(forName: UIScene.didDisconnectNotification, object: scene, queue: .main) { [weak self, weak calls] _ in
            MainActor.assumeIsolated {
                self?.hide()
                if let calls, calls.current != nil { self?.show(calls) }
            }
        }
    }

    func hide() {
        window?.isHidden = true
        window?.rootViewController = nil
        window = nil
        if let watching { NotificationCenter.default.removeObserver(watching) }
        watching = nil
    }

    private static func scene() -> UIWindowScene? {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        return scenes.first { $0.activationState == .foregroundActive } ?? scenes.first { $0.activationState == .foregroundInactive } ?? scenes.first
    }

    private final class Over: UIWindow {
        var touched: (CGPoint) -> Bool = { _ in false }

        override func hitTest(_ point: CGPoint, with event: UIEvent?) -> UIView? {
            touched(point) || rootViewController?.presentedViewController != nil ? super.hitTest(point, with: event) : nil
        }
    }
}

/// The call as large as the screen, or small beside whatever else is on it.
struct CallOver: View {
    let calls: CallsModel
    /// Told whether it covers the app, which isn't read out under it then.
    let covers: (Bool) -> Void

    var body: some View {
        ZStack {
            if let call = calls.current {
                if call.full {
                    CallFull(calls: calls, call: call)
                        .transition(.opacity)
                } else {
                    CallSmall(calls: calls, call: call)
                        .transition(.opacity)
                }
            }
        }
        .animation(.easeOut(duration: 0.2), value: calls.current?.full)
        .onChange(of: calls.current?.full ?? false, initial: true) { _, full in covers(full) }
    }
}

private struct CallFull: View {
    let calls: CallsModel
    @Bindable var call: CallModel
    @Environment(\.openURL) private var openURL

    var body: some View {
        Group {
            switch call.phase {
            case .door, .joining: CallDoor(calls: calls, call: call)
            case .on: CallScreen(call: call) { calls.close() }
            case .gone(let why, let again): CallGone(why: why, again: again ? { call.again() } : nil) { calls.close() }
            }
        }
        .alert("Uncloud can’t use your \(call.refused ?? "camera")", isPresented: $call.showingRefused) {
            Button("Open Settings") {
                if let settings = URL(string: UIApplication.openSettingsURLString) { openURL(settings) }
            }
            Button("Not Now", role: .cancel) {}
        }
        .alert("Leave this call?", isPresented: Binding(get: { call.next != nil }, set: { if !$0 { call.next = nil } }), presenting: call.next) { next in
            Button("Leave", role: .destructive) { calls.go(to: next) }
            Button("Stay", role: .cancel) { call.next = nil }
        } message: { next in
            if let title = next.title, !title.isEmpty { Text("To join \(title)") }
        }
    }
}

/// Over, or never there.
private struct CallGone: View {
    let why: String
    let again: (() -> Void)?
    let close: () -> Void

    var body: some View {
        VStack(spacing: 20) {
            Text(why).font(.title2.weight(.semibold)).multilineTextAlignment(.center)
            if let again {
                Button("Join Again", action: again).buttonStyle(.borderedProminent).buttonBorderShape(.capsule).controlSize(.large)
            }
        }
        .padding(32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(.systemBackground))
        .overlay(alignment: .topLeading) { CloseButton(action: close) }
    }
}

struct CloseButton: View {
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Label("Close", systemImage: "xmark")
                .labelStyle(.iconOnly)
                .font(.body.weight(.semibold))
                .foregroundStyle(.primary)
                .frame(width: 44, height: 44)
                .background(Color(.secondarySystemFill), in: .circle)
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .padding(16)
    }
}
