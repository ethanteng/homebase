import ImageIO
import Observation
import SwiftUI
import UIKit
import UncloudKit
import UniformTypeIdentifiers
import WebKit

/// An open note, as the editor says it is, for the app to draw its bars by.
struct NoteState: Decodable, Equatable {
    enum Trouble: String, Decodable { case failing, changed, gone, ended }

    /// The screen it's on, and what the editor knows it by.
    let screen: String?
    let key: String?
    let path: String?
    /// Whether it's been read.
    let ready: Bool
    /// Why it couldn't be.
    let failure: String?
    let editable: Bool
    let editing: Bool
    let locked: Bool
    /// Something typed has been waiting a while to be saved.
    let late: Bool
    let trouble: Trouble?
    /// What made it, as `Note.kind` says it, and whether it's a favorite.
    let page: String?
    let favorite: Bool
    /// Whether pictures can be added to it.
    let pictures: Bool
    /// Which of the buttons are on where the cursor is, and which of those that come and go have something to do.
    let on: Set<String>
    let can: Set<String>
    /// Where the link the cursor is in leads.
    let link: String?
    let title: String
    let words: String
}

/// The note editor (docs/notes.md, The iPhone app): the web app's own, carried in the app and shown in a web view, so
/// that one piece of code decides how a note is read and saved. There's one for the account, kept for as long as it's
/// signed in: a note that's been left goes on being saved in it whatever else is on the screen.
///
/// Its page comes from the app (`uncloud-note://app/`), and everything it asks for goes through `NoteParts`, as the
/// app's session. It never has the session itself, and it can load nothing else. What's typed and isn't saved is handed
/// over as it's typed and kept on this phone, since iOS closes apps in the background.
@MainActor
@Observable
final class NoteEditor: NSObject {
    /// The note that's open; nil while there's none.
    private(set) var state: NoteState?
    /// How many notes have something in them that isn't saved.
    private(set) var unsaved = 0
    /// A checklist line whose day is being picked, and when it's for.
    var picking: Picking?
    /// What somebody asked to add a picture or a file from.
    var adding: Adding?

    struct Picking: Identifiable, Equatable {
        let id = UUID()
        let when: TodoWhen
    }

    enum Adding: Int, Identifiable {
        case camera, library, files
        var id: Int { rawValue }
    }

    /// Where a link in a note leads.
    enum Target: Equatable {
        case web(URL)
        case file(String)
        /// A web page that somebody shares among files, and not in Notes.
        case page(String)
        /// A file attached to somebody else's note, which isn't in My files: what it's called, where it's as good as, and
        /// what to ask the host for, or nil when it's not to be had by whoever's signed in.
        case theirs(path: String, from: String?)
        /// A file or a folder where the host says it is, in My files or in what somebody here shares.
        case shown(path: String, isFolder: Bool)
    }

    /// What happened to a note here that the list should know.
    enum Happened {
        case saved(path: String, title: String, words: String)
        /// Left, saved and named: where it is now.
        case closed(path: String)
        case moved(from: String, to: String)
    }

    @ObservationIgnored let view: NoteWebView
    @ObservationIgnored var happened: (Happened) -> Void = { _ in }
    @ObservationIgnored var follow: (Target) -> Void = { _ in }
    @ObservationIgnored private let account: String
    @ObservationIgnored private let drafts: NoteDrafts
    @ObservationIgnored private let parts: NoteParts
    @ObservationIgnored private var ready = false
    @ObservationIgnored private var draftsRestored = false
    @ObservationIgnored private var waiting: [CheckedContinuation<Void, Never>] = []
    /// The screen that has the editor. Another one can be under it, where a link in a note was followed to the next.
    private(set) var holder: UUID?
    @ObservationIgnored private var places: [UUID: Place] = [:]
    @ObservationIgnored private var background = UIBackgroundTaskIdentifier.invalid
    @ObservationIgnored private var afterFlush: (() -> Void)?
    @ObservationIgnored private var flushTimeout: Task<Void, Never>?

    /// What a screen has open, so that going back to the screen shows that note, wherever it is by then.
    private struct Place {
        /// Nil for a new one that isn't made yet, which is in `notebook` if it's in any.
        var path: String?
        var notebook: String?
        /// Whether it's shared among files, and not in Notes, where the same address can be another's.
        var amongFiles = false
        /// What the page knows it by, for as long as it's open there.
        var key: String?
    }

    static let scheme = "uncloud-note"
    private static let address = URL(string: "\(scheme)://app/note-editor.html")!

    init(client: UncloudClient, account: String, cache: MailCache, drafts: NoteDrafts, signedOut: @escaping (String) -> Void) {
        self.account = account
        self.drafts = drafts
        parts = NoteParts(client: client, cache: cache, signedOut: signedOut)
        let configuration = WKWebViewConfiguration()
        configuration.setURLSchemeHandler(parts, forURLScheme: Self.scheme)
        configuration.websiteDataStore = .nonPersistent()
        configuration.dataDetectorTypes = []
        // A note that's been left is still being saved while its view isn't on the screen.
        configuration.preferences.inactiveSchedulingPolicy = .none
        view = NoteWebView(frame: .zero, configuration: configuration)
        super.init()
        configuration.userContentController.add(Listener(self), name: "note")
        view.navigationDelegate = self
        view.uiDelegate = self
        view.isOpaque = false
        view.backgroundColor = .systemBackground
        view.scrollView.backgroundColor = .systemBackground
        view.scrollView.keyboardDismissMode = .interactive
        view.allowsLinkPreview = false
        #if DEBUG
        view.isInspectable = true
        #endif
        view.bar = NoteBar.accessory(self)
        NotificationCenter.default.addObserver(self, selector: #selector(wentAway), name: UIApplication.didEnterBackgroundNotification, object: nil)
        load()
    }

    private func load() {
        ready = false
        draftsRestored = false
        assert(Bundle.main.url(forResource: "note-editor", withExtension: "js") != nil,
               "The app was built without its note editor. Run `npm --prefix src/homebase-web run build:phone`, then build it again.")
        view.load(URLRequest(url: Self.address))
    }

    /// Stops for good, as whoever was signed in no longer is. What's typed and isn't saved is as it was last handed
    /// over: the page isn't heard again, so nothing it does on its way out counts.
    func close() {
        afterFlush = nil
        flushTimeout?.cancel()
        view.configuration.userContentController.removeScriptMessageHandler(forName: "note")
        view.navigationDelegate = nil
        view.uiDelegate = nil
        view.bar = nil
        view.endEditing(true)
        view.removeFromSuperview()
        view.stopLoading()
        view.loadHTMLString("", baseURL: nil)
        (holder, state, unsaved, places) = (nil, nil, 0, [:])
        parts.letGo()
        endBackground()
        ready = true
        for one in waiting { one.resume() }
        waiting = []
    }

    // MARK: What the app asks of it

    /// Shows a screen's note, as it comes onto the screen for the first time or is gone back to. A new one isn't made
    /// until something is typed in it.
    func show(_ route: NoteRoute, on screen: UUID) {
        if places[screen] == nil {
            switch route {
            case .note(let path): places[screen] = Place(path: path)
            case .page(let path): places[screen] = Place(path: path, amongFiles: true)
            case .new(let notebook): places[screen] = Place(notebook: notebook)
            }
        }
        if holder != screen { state = nil }
        holder = screen
        if places[screen]?.path == nil { view.becomeFirstResponder() }
        Task { await put(on: screen) }
    }

    /// Opens the note on a screen again, after it was let go of to do something to it.
    func open(_ path: String, on screen: UUID) {
        places[screen] = Place(path: path)
        guard holder == screen else { return }
        Task { await put(on: screen) }
    }

    private func put(on screen: UUID) async {
        await isReady()
        if holder == screen, let key = places[screen]?.key, await call("show", [key, screen.uuidString]) as? Bool == true { return }
        // It's been saved and closed, and may have been named or moved as it was.
        guard holder == screen, let place = places[screen] else { return }
        if let path = place.path {
            _ = await call("open", [path, screen.uuidString, place.amongFiles])
        } else {
            _ = await call("create", [place.notebook ?? NSNull(), screen.uuidString])
        }
    }

    /// The screen has gone. The note goes on being saved, and is named for its title once it has been.
    func leave(_ screen: UUID) {
        guard holder == screen else { return }
        holder = nil
        state = nil
        view.endEditing(true)
        tell("leave")
    }

    func tryAgain() { tell("again") }
    func edit() { tell("edit") }
    func run(_ tool: String) { tell("run", tool) }
    func setWhen(_ when: TodoWhen) { tell("when", when.day?.description ?? NSNull(), when.time ?? NSNull(), when.repeats ?? NSNull(), when.turn?.description ?? NSNull()) }
    func mark(_ path: String, favorite: Bool) { tell("favorite", path, favorite) }

    /// Links what's picked, or takes its link off. Says whether the address is one a link can have.
    func link(to address: String?) async -> Bool {
        await ask("link", address ?? NSNull()) as? Bool ?? false
    }

    /// Saves the note, names it and lets go of it, for moving it or sharing it. Where it is then; nil when it can't all
    /// be saved, and it's still open.
    func end(key: String? = nil) async -> String? { await ask("end", key) as? String }

    /// Lets go of the deleted note, wherever the editor is now.
    func abandon(key: String) async {
        _ = await ask("abandon", key)
    }

    /// Saves everything that isn't, if it can in this long, and says whether it could.
    func settle(for most: Duration) async -> Bool {
        guard unsaved > 0 || !drafts.isEmpty else { return true }
        guard ready, draftsRestored else { return false }
        return await call("settle", [Int(most.components.seconds) * 1000]) as? Bool ?? false
    }

    /// Saves everything that isn't, names it and lets go of it, with no note open, and says whether it could.
    func finish() async -> Bool {
        if unsaved > 0 || !drafts.isEmpty { guard ready, draftsRestored else { return false } }
        guard ready else { return true }
        return await call("finish", []) as? Bool ?? false
    }

    /// Takes pictures and files that were picked on a screen, and adds them to the note that's on it and to no other. The note
    /// can be on its way back there: iOS takes a web view's memory for the camera or for Photos, and a photo just taken is
    /// nowhere else. Says whether they were all added.
    func add(_ files: [URL], on screen: UUID) async -> Bool {
        let held = files.compactMap { file -> NoteParts.Held? in
            if let held = parts.hold(file) { return held }
            try? FileManager.default.removeItem(at: file)
            return nil
        }
        guard !held.isEmpty else { return files.isEmpty }
        let payload = held.map { held -> [String: Any] in
            ["token": held.token, "name": held.name, "type": held.type, "size": held.size, "preview": held.preview ?? NSNull()]
        }
        let most = ContinuousClock.now + .seconds(30)
        while holder == screen, ContinuousClock.now < most {
            if ready, await call("add", [screen.uuidString, payload]) as? Bool == true {
                parts.gave(held.map(\.token))
                return held.count == files.count
            }
            try? await Task.sleep(for: .milliseconds(200))
        }
        for one in held { parts.release(one.token) }
        return false
    }

    /// Waits for the WebView to hand over pending draft messages before the expired session closes it.
    func flushDrafts(then finish: @escaping () -> Void) {
        guard ready else { finish(); return }
        view.endEditing(true)
        view.isUserInteractionEnabled = false
        afterFlush = finish
        tell("flushDrafts")
        flushTimeout = Task { [weak self] in
            do { try await Task.sleep(for: .seconds(2)) } catch { return }
            self?.finishFlush()
        }
    }

    private func finishFlush() {
        flushTimeout?.cancel()
        flushTimeout = nil
        let finish = afterFlush
        afterFlush = nil
        finish?()
    }

    private func tell(_ name: String, _ arguments: Any...) {
        Task {
            await isReady()
            _ = await call(name, arguments)
        }
    }

    /// Calls one of the page's own functions (`window.phone`), once it's there to be called.
    private func ask(_ name: String, _ argument: Any? = nil) async -> Any? {
        await isReady()
        return await call(name, argument.map { [$0] } ?? [])
    }

    private func isReady() async {
        if !ready { await withCheckedContinuation { waiting.append($0) } }
    }

    private func call(_ name: String, _ arguments: [Any]) async -> Any? {
        let answer = try? await view.callAsyncJavaScript("return await window.phone[name](...given)", arguments: ["name": name, "given": arguments], contentWorld: .page)
        return answer.flatMap { $0 is NSNull ? nil : $0 }
    }

    // MARK: What it says

    private struct Said: Decodable {
        let kind: String
        let key: String?
        let draft: String?
        let path: String?
        let title: String?
        let words: String?
        let from: String?
        let to: String?
        let count: Int?
        let day: CalendarDay?
        let time: String?
        let `repeat`: String?
        let turn: CalendarDay?
        let target: Place?
        let theirs: Bool?
        let token: String?

        struct Place: Decodable {
            let kind: String
            let href: String?
            let path: String?
        }
    }

    fileprivate func heard(_ text: String) {
        let data = Data(text.utf8)
        guard let said = try? JSONDecoder().decode(Said.self, from: data) else { return }
        switch said.kind {
        case "ready":
            Task { await begin() }
        case "state":
            guard let holder, let now = try? JSONDecoder().decode(NoteState.self, from: data), now.screen == holder.uuidString else { return }
            if now.ready, state?.ready != true { view.showTop() }
            state = now
            places[holder]?.key = now.key
            if let path = now.path { places[holder]?.path = path }
        case "draft":
            guard let key = said.key else { return }
            if let draft = said.draft { drafts.keep(draft, as: key) } else { drafts.forget(key) }
        case "flushed":
            finishFlush()
        case "unsaved":
            unsaved = said.count ?? 0
            if unsaved == 0 { endBackground() }
        case "saved":
            placed(said)
            if let path = said.path { happened(.saved(path: path, title: said.title ?? "", words: said.words ?? "")) }
        case "closed":
            guard let path = said.path else { return }
            placed(said)
            happened(.closed(path: path))
            // As it is now, for when the host can't be reached.
            parts.keep(page: path)
        case "moved":
            guard let from = said.from, let to = said.to else { return }
            for (screen, place) in places where place.path == from { places[screen]?.path = to }
            happened(.moved(from: from, to: to))
        case "releasePicked":
            if let token = said.token { parts.release(token) }
        case "pickDay":
            view.endEditing(true)
            picking = Picking(when: TodoWhen(day: said.day, time: said.time, repeats: said.repeat, turn: said.turn))
        case "follow":
            if said.target?.kind == "web", let href = said.target?.href, let url = URL(string: href) {
                follow(.web(url))
            } else if said.target?.kind == "path", let path = said.target?.path {
                follow(said.theirs == true ? .theirs(path: path, from: said.from) : .file(path))
            } else if said.target?.kind == "page", let path = said.target?.path {
                follow(.page(path))
            } else if let kind = said.target?.kind, kind == "file" || kind == "folder", let path = said.target?.path {
                follow(.shown(path: path, isFolder: kind == "folder"))
            }
        default:
            break
        }
    }

    /// A note was saved where it says, which is the first that's known of where a new one is if it's been left.
    private func placed(_ said: Said) {
        for (screen, place) in places where said.key != nil && place.key == said.key { places[screen]?.path = said.path }
    }

    /// The page is there: it's told who this is and what they'd typed, and shown what was open, if it had to start again.
    private func begin() async {
        let kept = drafts.all
        draftsRestored = await call("signedIn", [account, kept.map { ["key": $0.key, "draft": $0.draft] }]) as? Bool == true
        ready = true
        let again = state != nil
        for one in waiting { one.resume() }
        waiting = []
        if again, let holder { await put(on: holder) }
    }

    // MARK: In the background

    /// iOS lets an app go on for a little while once it's not on the screen, if it asks: long enough for a save.
    @objc private func wentAway() {
        guard unsaved > 0, background == .invalid else { return }
        background = UIApplication.shared.beginBackgroundTask(withName: "Saving notes") { [weak self] in
            MainActor.assumeIsolated { self?.endBackground() }
        }
    }

    private func endBackground() {
        guard background != .invalid else { return }
        UIApplication.shared.endBackgroundTask(background)
        background = .invalid
    }
}

extension NoteEditor: WKNavigationDelegate, WKUIDelegate {
    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        action.request.url == Self.address ? .allow : .cancel
    }

    /// iOS takes a web view's memory back when it needs it. What was typed is on this phone, and is gone on from.
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        parts.forgetGiven()
        load()
    }

    /// A question the editor asks, such as before it lets go of what's typed for a newer version.
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo) async -> Bool {
        guard let screen = webView.window?.rootViewController?.topmost else { return false }
        return await withCheckedContinuation { answer in
            let alert = UIAlertController(title: nil, message: message, preferredStyle: .alert)
            alert.addAction(UIAlertAction(title: String(localized: "Cancel"), style: .cancel) { _ in answer.resume(returning: false) })
            alert.addAction(UIAlertAction(title: String(localized: "OK"), style: .default) { _ in answer.resume(returning: true) })
            screen.present(alert, animated: true)
        }
    }
}

extension UIViewController {
    /// What's on top of everything, to show something over.
    var topmost: UIViewController { presentedViewController?.topmost ?? self }
}

/// Hears the page without keeping the editor, which a web view's configuration otherwise would for good.
@MainActor
private final class Listener: NSObject, WKScriptMessageHandler {
    private weak var editor: NoteEditor?
    init(_ editor: NoteEditor) { self.editor = editor }

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.frameInfo.isMainFrame, let text = message.body as? String else { return }
        editor?.heard(text)
    }
}

/// A web view with the app's own bar over the keyboard, in place of the system's arrows.
final class NoteWebView: WKWebView {
    var bar: UIView?
    override var inputAccessoryView: UIView? { bar }

    /// Shows the page from its top, just under the buttons above it, wherever the last note was left.
    func showTop() {
        scrollView.setContentOffset(CGPoint(x: 0, y: -scrollView.adjustedContentInset.top), animated: false)
    }
}

// MARK: - What the editor asks for

/// Answers everything the editor's page asks for: its own files from the app, and pages, pictures and notes from the
/// host, as this session and nothing else (`UncloudClient.noteMayAsk`). Pages and pictures are kept as they're read, to
/// show when the host can't be reached.
@MainActor
final class NoteParts: NSObject, WKURLSchemeHandler {
    private let client: UncloudClient
    private let cache: MailCache
    private let signedOut: (String) -> Void
    private var running: [ObjectIdentifier: Task<Void, Never>] = [:]
    /// Pictures and files on this phone on their way into a note, by what the page knows each as.
    private var held: [String: Held] = [:]
    /// Ones already handed to the web view, rather than still waiting for its note to open.
    private var given: Set<String> = []

    struct Held {
        let token: String
        let file: URL
        let name: String
        let type: String
        let size: Int
        /// Something to show while it's sent, as an address with the picture in it. Nil for anything else.
        var preview: String?
    }

    init(client: UncloudClient, cache: MailCache, signedOut: @escaping (String) -> Void) {
        self.client = client
        self.cache = cache
        self.signedOut = signedOut
        super.init()
        // Any there were on their way when the app was last closed are known to nothing now.
        letGo()
    }

    /// Lets go of everything here.
    func letGo() {
        held = [:]
        given = []
        try? FileManager.default.removeItem(at: Self.place)
    }

    func webView(_ webView: WKWebView, start task: any WKURLSchemeTask) {
        let id = ObjectIdentifier(task)
        running[id] = Task {
            defer { running[id] = nil }
            do {
                let (data, response) = try await answer(task.request)
                // Answering one that's been called off is a crash.
                guard !Task.isCancelled else { return }
                task.didReceive(response)
                task.didReceive(data)
                task.didFinish()
            } catch {
                guard !Task.isCancelled else { return }
                task.didFailWithError(error)
            }
        }
    }

    func webView(_ webView: WKWebView, stop task: any WKURLSchemeTask) {
        running.removeValue(forKey: ObjectIdentifier(task))?.cancel()
    }

    private func answer(_ request: URLRequest) async throws -> (Data, URLResponse) {
        guard let url = request.url, url.host() == "app" else { throw URLError(.badURL) }
        let path = url.path(percentEncoded: true)
        let method = request.httpMethod ?? "GET"
        let query = url.query(percentEncoded: true)
        func given(_ name: String) -> String? { UncloudClient.given(name, in: query) }

        switch (method, path) {
        case ("GET", "/note-editor.html"), ("GET", "/note-editor.js"), ("GET", "/note-editor.css"):
            let name = url.deletingPathExtension().lastPathComponent
            guard let file = Bundle.main.url(forResource: name, withExtension: url.pathExtension) else { throw URLError(.fileDoesNotExist) }
            let type = ["html": "text/html", "js": "text/javascript", "css": "text/css"][url.pathExtension]!
            return (try Data(contentsOf: file), Self.response(url, ["Content-Type": "\(type); charset=utf-8"]))

        case ("GET", "/kept"):
            guard let page = given("path"), let kept = await cache.kept(MailKeptPart.self, named: Self.page(page))?.value
            else { return (Data("{}".utf8), Self.response(url, status: 404, [:])) }
            return (kept.body, Self.response(url, kept.headers))

        case ("POST", "/picked"):
            // One pasted into the page, as base64.
            guard let body = Self.body(of: request), let pasted = Data(base64Encoded: body, options: .ignoreUnknownCharacters) else { throw URLError(.cannotDecodeContentData) }
            let file = try Self.place(for: given("name") ?? "")
            try pasted.write(to: file)
            guard let held = hold(file) else {
                try? FileManager.default.removeItem(at: file)
                throw URLError(.cannotDecodeContentData)
            }
            gave([held.token])
            return (try JSONEncoder().encode(["token": held.token]), Self.response(url, ["Content-Type": "application/json"]))

        case ("POST", "/api/notes/pictures"):
            guard let token = request.value(forHTTPHeaderField: "X-Picked"), let picture = held[token], let note = given("path"), let id = given("uploadId")
            else { throw URLError(.fileDoesNotExist) }
            let (data, response) = try await client.addNotePicture(picture.file, named: given("name") ?? picture.name, to: note, id: id)
            return passOn(url, data, response)

        case ("POST", "/api/notes/files"):
            guard let token = request.value(forHTTPHeaderField: "X-Picked"), let one = held[token], let note = given("path"), let id = given("uploadId")
            else { throw URLError(.fileDoesNotExist) }
            let (data, response) = try await client.addNoteFile(one.file, named: given("name") ?? one.name, to: note, id: id)
            return passOn(url, data, response)

        default:
            do {
                let (data, response) = try await client.notePart(method, path, query: query,
                                                                 headers: request.allHTTPHeaderFields ?? [:], body: Self.body(of: request))
                if method == "GET", response.statusCode == 200, let name = Self.kept(path, given) {
                    await cache.keep(MailKeptPart(headers: Self.headers(response), body: data), as: name)
                }
                return passOn(url, data, response)
            } catch UncloudError.unreachable(_, _) where method == "GET" && (path == "/api/files/file" || path.hasSuffix("/page-file")) {
                guard let name = Self.kept(path, given), let kept = await cache.kept(MailKeptPart.self, named: name)?.value else { throw URLError(.notConnectedToInternet) }
                return (kept.body, Self.response(url, kept.headers))
            }
        }
    }

    /// What the host said, as it said it. A session that's ended is for the app to act on: what's typed is kept.
    private func passOn(_ url: URL, _ data: Data, _ response: HTTPURLResponse) -> (Data, URLResponse) {
        if response.statusCode == 401 {
            let words = (try? JSONDecoder().decode([String: String?].self, from: data))?["detail"] ?? nil
            signedOut(words ?? "Your session has ended. Sign in again.")
        }
        return (data, Self.response(url, status: response.statusCode, Self.headers(response)))
    }

    /// Reads a page to keep it as it is now, after it was changed here.
    func keep(page path: String) {
        Task {
            guard let (data, response) = try? await client.notePart("GET", UncloudClient.notePage(path), query: "path=\(UncloudClient.encoded(path))", headers: [:], body: nil),
                  response.statusCode == 200 else { return }
            await cache.keep(MailKeptPart(headers: Self.headers(response), body: data), as: Self.page(path))
        }
    }

    // MARK: Pictures and files

    /// The pictures a note shows (Homebase.Core/Notes/NotePictures). Anything else is attached as a file.
    private static let pictures: [UTType] = [.jpeg, .png, .gif, .webP, .heic, .heif, UTType("public.avif")].compactMap { $0 }

    /// Takes a picture or a file to send when the page asks, or nil when it can't be read.
    func hold(_ file: URL) -> Held? {
        guard let about = try? FileManager.default.attributesOfItem(atPath: file.path), about[.type] as? FileAttributeType == .typeRegular,
              let size = (about[.size] as? NSNumber)?.intValue else { return nil }
        guard let source = CGImageSourceCreateWithURL(file as CFURL, nil), CGImageSourceGetCount(source) > 0,
              let type = CGImageSourceGetType(source).flatMap({ UTType($0 as String) }), Self.pictures.contains(type)
        else {
            let one = Held(token: UUID().uuidString, file: file, name: file.lastPathComponent, type: "application/octet-stream", size: size)
            held[one.token] = one
            return one
        }
        let name = file.pathExtension.isEmpty ? "Picture.\(type.preferredFilenameExtension ?? "jpg")" : file.lastPathComponent
        let small = CGImageSourceCreateThumbnailAtIndex(source, 0, [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true, kCGImageSourceThumbnailMaxPixelSize: 1000,
        ] as CFDictionary)
        let preview = small.flatMap { UIImage(cgImage: $0).jpegData(compressionQuality: 0.7) }.map { "data:image/jpeg;base64,\($0.base64EncodedString())" }
        let one = Held(token: UUID().uuidString, file: file, name: name, type: type.preferredMIMEType ?? "image/jpeg", size: size, preview: preview)
        held[one.token] = one
        return one
    }

    func gave(_ tokens: [String]) {
        given.formUnion(tokens.filter { held[$0] != nil })
    }

    /// The web view was reclaimed, so none of the files it knew about can be retried in it.
    func forgetGiven() {
        let tokens = given
        for token in tokens { release(token) }
    }

    func release(_ token: String) {
        given.remove(token)
        if let one = held.removeValue(forKey: token) { try? FileManager.default.removeItem(at: one.file) }
    }

    /// Somewhere of its own for something on its way, under the name it has.
    nonisolated static func place(for name: String) throws -> URL {
        let folder = try room().appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let plain = (name as NSString).lastPathComponent
        return folder.appendingPathComponent(plain.isEmpty || plain == "/" || plain == ".." ? "File" : plain)
    }

    private nonisolated static let place = FileManager.default.temporaryDirectory.appendingPathComponent("Note pictures", isDirectory: true)

    /// Somewhere for pictures and files on their way.
    nonisolated static func room() throws -> URL {
        try FileManager.default.createDirectory(at: place, withIntermediateDirectories: true)
        return place
    }

    // MARK: Answers

    private static func page(_ path: String) -> String { "pages/\(path)" }
    private static func picture(_ path: String) -> String { "pictures/\(path)" }

    /// What something the editor reads is kept as. A picture in somebody else's note is named by the note, and not by where it is.
    private static func kept(_ asked: String, _ given: (String) -> String?) -> String? {
        switch asked {
        case "/api/files/page", "/api/notes/shared/page": given("path").map(page)
        case "/api/notes/shared/page-file", "/api/files/page-file": given("page").flatMap { page in given("src").map { picture("\(page)/\($0)") } }
        default: given("path").map(picture)
        }
    }

    private static func headers(_ response: HTTPURLResponse) -> [String: String] {
        var kept: [String: String] = [:]
        for name in ["Content-Type", "ETag"] { if let value = response.value(forHTTPHeaderField: name) { kept[name] = value } }
        return kept
    }

    private static func response(_ url: URL, status: Int = 200, _ headers: [String: String]) -> URLResponse {
        HTTPURLResponse(url: url, statusCode: status, httpVersion: "HTTP/1.1", headerFields: headers)!
    }

    private static func body(of request: URLRequest) -> Data? {
        if let body = request.httpBody { return body }
        guard let stream = request.httpBodyStream else { return nil }
        stream.open()
        defer { stream.close() }
        var body = Data()
        var part = [UInt8](repeating: 0, count: 64 * 1024)
        while true {
            let read = stream.read(&part, maxLength: part.count)
            guard read > 0 else { return read == 0 ? body : nil }
            body.append(contentsOf: part[0..<read])
        }
    }
}
