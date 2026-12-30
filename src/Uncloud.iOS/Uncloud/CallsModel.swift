import Foundation
import Observation
import UIKit
import UncloudKit

/// Calls on this iPhone (docs/calls.md, The iPhone app): what's happening and the person's rooms, and the call they're on,
/// which goes on whatever else they look at.
@MainActor
@Observable
final class CallsModel {
    private(set) var page: CallsPage?
    /// Why the list couldn't be read.
    private(set) var pageFailure: String?
    /// Why the last thing asked for couldn't be done.
    var failure: String?
    /// Being made, so the button isn't pressed twice.
    private(set) var starting = false
    /// The call the person's on, or at the door of.
    private(set) var current: CallModel?
    /// What links to calls here start with, as the host says.
    @ObservationIgnored var at: String?

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored private let client: UncloudClient
    @ObservationIgnored private let onSignedOut: @MainActor (String) -> Void
    @ObservationIgnored private let window = CallWindow()
    /// Moves on with whatever's done here, so a list asked for before it doesn't put back what was.
    @ObservationIgnored private var changes = 0
    @ObservationIgnored private var latestLoad = 0
    @ObservationIgnored private var ended = false

    init(client: UncloudClient, at: String?, onSignedOut: @escaping @MainActor (String) -> Void) {
        self.client = client
        self.at = at
        self.onSignedOut = onSignedOut
    }

    // MARK: The list

    func load() async {
        guard !ended, !Task.isCancelled else { return }
        latestLoad += 1
        let load = latestLoad
        let before = changes
        do {
            let found = try await client.calls(on: CalendarDay(Date(), in: .current), zone: .current)
            guard !ended, !Task.isCancelled, load == latestLoad, before == changes else { return }
            page = found
            pageFailure = nil
        } catch {
            guard !ended, !Task.isCancelled, load == latestLoad, before == changes else { return }
            guard let words = said(error) else { return }
            pageFailure = words
        }
    }

    func stayCurrent() async {
        while !ended && !Task.isCancelled {
            await load()
            try? await Task.sleep(for: .seconds(8))
        }
    }

    /// A call there and then.
    func start() async {
        guard !ended, !starting else { return }
        starting = true
        defer { starting = false }
        do {
            open(try await client.newCall())
        } catch {
            guard !ended else { return }
            failure = said(error)
        }
    }

    /// What was wrong, or nil once it's done.
    func makeRoom(_ name: String) async -> String? {
        await change { [client] in _ = try await client.makeCallRoom(name: name) }
    }

    func changeRoom(_ id: String, name: String? = nil, ask: Bool? = nil, newLink: Bool = false) async -> String? {
        await change { [client] in
            let room = try await client.changeCallRoom(id, name: name, ask: ask, newLink: newLink)
            self.page = self.page?.with(room)
        }
    }

    func deleteRoom(_ id: String) async -> String? {
        await change { [client] in try await client.deleteCallRoom(id) }
    }

    private func change(_ work: @MainActor () async throws -> Void) async -> String? {
        do {
            try await work()
            changes += 1
            await load()
            return nil
        } catch {
            return said(error)
        }
    }

    /// Nil for what isn't said: something given up on, or a session that has ended, which sign-in says.
    private func said(_ error: any Error) -> String? {
        if error is CancellationError { return nil }
        if case UncloudError.signedOut(let message) = error {
            onSignedOut(message)
            return nil
        }
        return error.localizedDescription
    }

    // MARK: The call

    /// Where a link leads, if it's to a call here.
    func route(for link: URL) -> CallRoute? { CallRoute(link: link, at: at, address: client.address) }

    /// Whether this is the call they're on, beside everything else as a small picture.
    func isOn(_ route: CallRoute) -> Bool { current.map { $0.isOn && $0.route == route } ?? false }

    /// Shows a call's door, or the call if they're on it. On another one, they're asked first.
    func open(_ route: CallRoute, title: String? = nil) {
        guard !ended else { return }
        if let current, !current.isGone {
            if current.route == route { return current.full = true }
            if current.isOn {
                current.next = CallModel.Next(route: route, title: title)
                current.full = true
                return
            }
        }
        current?.leave()
        let call = CallModel(client: client, route: route, title: title, here: people(on: route)) { [weak self] message in
            self?.onSignedOut(message)
        }
        current = call
        window.show(self)
        call.open()
    }

    /// Off the one, and to the door of the other.
    func go(to next: CallModel.Next) {
        close()
        open(next.route, title: next.title)
    }

    /// Leaves the call, if they're still on it, and puts its screen away.
    func close() {
        current?.leave()
        current = nil
        window.hide()
        Task { await load() }
    }

    /// Signed out, or calls turned off here.
    func end() {
        ended = true
        current?.leave()
        current = nil
        window.hide()
    }

    private func people(on route: CallRoute) -> [String] {
        page?.now.first { CallRoute(path: $0.path) == route }?.people ?? []
    }
}
