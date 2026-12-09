import SwiftUI
import UIKit
import UncloudKit
import WebKit

/// One message, as the host's cleaned page shows it (docs/mail.md, Reading a message safely), in a web
/// view sized to it. The page comes through a scheme of the app's own, `uncloud-mail:`, which asks the
/// host for it with the session, and for nothing but that message's page, its parts and its pictures.
/// Nothing the page carries can run: its scripts are off, and a content rule list lets it load nothing but
/// this scheme and pictures written into the message (`data:image`), which the host's page keeps. The host's
/// policy comes with the page. A link tapped opens in Safari, or Mail for an address.
struct MessagePage: UIViewRepresentable {
    let client: UncloudClient
    /// Where the page and its parts are kept, to show again when the host can't be reached.
    let cache: MailCache
    /// The conversation it's shown in, which what's kept of its page goes with.
    let conversation: Int64
    let message: Int64
    let pictures: Bool
    @Binding var height: CGFloat

    static let scheme = "uncloud-mail"

    func makeCoordinator() -> Coordinator { Coordinator(height: $height) }

    func makeUIView(context: Context) -> WKWebView {
        let configuration = WKWebViewConfiguration()
        configuration.setURLSchemeHandler(context.coordinator.parts, forURLScheme: Self.scheme)
        configuration.defaultWebpagePreferences.allowsContentJavaScript = false
        configuration.websiteDataStore = .nonPersistent()
        configuration.dataDetectorTypes = []
        let view = WKWebView(frame: .zero, configuration: configuration)
        view.navigationDelegate = context.coordinator
        // As tall as its page, so it doesn't scroll, but for a page wider than it shrinks to (MessageFit).
        view.scrollView.isScrollEnabled = false
        view.scrollView.bounces = false
        view.scrollView.showsVerticalScrollIndicator = false
        // Somewhere in a conversation, not at the screen's edges: nothing of the page goes under a bar.
        view.scrollView.contentInsetAdjustmentBehavior = .never
        // What somebody sent is laid out for a white page, whatever the app's own appearance.
        view.isOpaque = false
        view.backgroundColor = .white
        view.scrollView.backgroundColor = .white
        context.coordinator.watch(view)
        return view
    }

    func updateUIView(_ view: WKWebView, context: Context) {
        context.coordinator.parts.client = client
        context.coordinator.parts.cache = cache
        context.coordinator.parts.conversation = conversation
        let address = "\(Self.scheme)://message/api/mail/messages/\(message)/body?pictures=\(pictures)"
        guard context.coordinator.loaded != address, let url = URL(string: address) else { return }
        context.coordinator.loaded = address
        context.coordinator.load(url, in: view)
    }

    static func dismantleUIView(_ view: WKWebView, coordinator: Coordinator) {
        coordinator.stopWatching()
        view.stopLoading()
    }

    /// What the view may load: its own scheme, and pictures written into the message (`data:image`), which the
    /// host keeps. Everything else is blocked, whatever the page or its policy say. `data:image` is
    /// case-insensitive to the rule list, as the host's check is.
    static let rules = #"""
    [
      {"trigger": {"url-filter": ".*"}, "action": {"type": "block"}},
      {"trigger": {"url-filter": "^uncloud-mail://message/"}, "action": {"type": "ignore-previous-rules"}},
      {"trigger": {"url-filter": "^data:image/"}, "action": {"type": "ignore-previous-rules"}}
    ]
    """#

    @MainActor
    final class Coordinator: NSObject, WKNavigationDelegate {
        let parts = MessageParts()
        var loaded: String?
        private var height: Binding<CGFloat>
        private var watching: NSKeyValueObservation?
        private var loading: Task<Void, Never>?
        private var locked = false

        init(height: Binding<CGFloat>) {
            self.height = height
        }

        /// Loads the page once the view is locked to its own scheme. If the lock can't be had, the page
        /// isn't shown at all.
        func load(_ url: URL, in view: WKWebView) {
            loading?.cancel()
            loading = Task {
                if !locked {
                    guard let rules = await MessageRules.compiled(), !Task.isCancelled else { return }
                    view.configuration.userContentController.add(rules)
                    locked = true
                }
                guard !Task.isCancelled else { return }
                view.load(URLRequest(url: url))
            }
        }

        /// Measures the page again whenever its layout changes: pictures arriving, the phone turning, or the page
        /// being given a width of its own.
        func watch(_ view: WKWebView) {
            watching = view.scrollView.observe(\.contentSize, options: [.new]) { [weak self, weak view] _, _ in
                Task { @MainActor in
                    guard let self, let view else { return }
                    self.measure(view)
                }
            }
        }

        /// Fits the page to the view's width (MessageFit) and says how tall it is then. The web view's content
        /// size can't say when the page gets shorter (it's never less than the view), so the page is asked.
        func measure(_ view: WKWebView) {
            Task { [weak self, weak view] in
                guard let view, let fitted = await MessageFit.fit(view), let self else { return }
                guard abs(self.height.wrappedValue - fitted.height) > 1 else { return }
                self.height.wrappedValue = fitted.height
            }
        }

        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
            measure(webView)
        }

        func stopWatching() {
            watching?.invalidate()
            watching = nil
            loading?.cancel()
        }

        func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
            guard let url = action.request.url else { return .cancel }
            if url.scheme == MessagePage.scheme, action.navigationType != .linkActivated { return .allow }
            // A link: out to Safari, or Mail for an address, and never in this view.
            if action.navigationType == .linkActivated, let scheme = url.scheme?.lowercased(),
               ["http", "https", "mailto", "tel"].contains(scheme) {
                await UIApplication.shared.open(url)
            }
            return .cancel
        }
    }
}

/// The content rule list that keeps a message's view to its own scheme, compiled once for the app.
@MainActor
enum MessageRules {
    private static var list: WKContentRuleList?
    /// One compile at a time. A conversation opens the newest message and any unread one together, and compiling
    /// this identifier twice at once fails the second, which would leave that message blank.
    private static var compiling: Task<WKContentRuleList?, Never>?

    static func compiled() async -> WKContentRuleList? {
        if let list { return list }
        if let compiling { return await compiling.value }
        let task = Task<WKContentRuleList?, Never> { @MainActor in
            let compiled = try? await WKContentRuleListStore.default().compileContentRuleList(
                forIdentifier: "uncloud-mail-message", encodedContentRuleList: MessagePage.rules)
            if list == nil { list = compiled }
            compiling = nil
            return list
        }
        compiling = task
        return await task.value
    }
}

/// Answers `uncloud-mail:` for a message's page: asks the host with the session, and only for the
/// message's own things (`UncloudClient.mailPart` refuses anything else).
@MainActor
final class MessageParts: NSObject, WKURLSchemeHandler {
    var client: UncloudClient?
    var cache: MailCache?
    var conversation: Int64?
    private var running: [ObjectIdentifier: Task<Void, Never>] = [:]

    func webView(_ webView: WKWebView, start task: any WKURLSchemeTask) {
        guard let client, let url = task.request.url else {
            task.didFailWithError(URLError(.badURL))
            return
        }
        var path = url.path(percentEncoded: true)
        if let query = url.query(percentEncoded: true) { path += "?\(query)" }
        let id = ObjectIdentifier(task)
        // Kept only knowing the conversation it goes with, so it goes when that does.
        let cache = conversation == nil ? nil : self.cache
        let kept = MailCache.part(path, of: conversation ?? 0)
        running[id] = Task {
            defer { running[id] = nil }
            do {
                var (data, response) = try await client.mailPart(path)
                guard !Task.isCancelled else { return }
                var headers = response.allHeaderFields.reduce(into: [String: String]()) { headers, field in
                    if let name = field.key as? String, let value = field.value as? String { headers[name] = value }
                }
                if url.lastPathComponent == "body" {
                    data = Self.sizedForThePhone(data)
                    headers["Content-Length"] = String(data.count)
                }
                await cache?.keep(MailKeptPart(headers: headers, body: data), as: kept)
                guard !Task.isCancelled else { return }
                Self.answer(task, url: url, headers: headers, data: data)
            } catch {
                guard !Task.isCancelled else { return }
                // The host can't be reached: as this phone kept it, if it did.
                if case UncloudError.unreachable = error, let part = await cache?.kept(MailKeptPart.self, named: kept)?.value {
                    guard !Task.isCancelled else { return }
                    Self.answer(task, url: url, headers: part.headers, data: part.body)
                    return
                }
                task.didFailWithError(error)
            }
        }
    }

    private static func answer(_ task: any WKURLSchemeTask, url: URL, headers: [String: String], data: Data) {
        let type = headers.first { $0.key.lowercased() == "content-type" }?.value ?? "application/octet-stream"
        let answer = HTTPURLResponse(url: url, statusCode: 200, httpVersion: "HTTP/1.1", headerFields: headers)
            ?? URLResponse(url: url, mimeType: type, expectedContentLength: data.count, textEncodingName: nil)
        task.didReceive(answer)
        task.didReceive(data)
        task.didFinish()
    }

    func webView(_ webView: WKWebView, stop task: any WKURLSchemeTask) {
        running.removeValue(forKey: ObjectIdentifier(task))?.cancel()
    }

    /// The host's page is laid out for a frame in the web app, which has a width of its own. A phone's web
    /// view would otherwise lay it out at a desktop's width and shrink it: this says to use the phone's. A page
    /// laid out wider than that is given its own width once it's loaded (MessageFit).
    nonisolated static func sizedForThePhone(_ page: Data) -> Data {
        let viewport = #"<meta name="viewport" content="\#(MessageFit.viewport)">"#
        guard var html = String(data: page, encoding: .utf8) else { return page }
        if let head = html.range(of: "<head>", options: .caseInsensitive) {
            html.insert(contentsOf: viewport, at: head.upperBound)
        } else {
            html = viewport + html
        }
        return Data(html.utf8)
    }
}
