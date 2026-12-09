import UIKit
import WebKit

/// How a message's page fits the width of its view. Laid out at that width it reads as it should, unless it was laid
/// out for a wider page, as most newsletters and receipts are (600 pixels): then it ran off the side, where nothing
/// could reach it, since the view is as tall as the page and doesn't scroll. Such a page is given the width it asks
/// for instead and shrunk to fit, as the web app does (`MailConversation.tsx`) and a phone's mail app does, down to
/// half its size, which fits one 600 pixels wide on any phone. Smaller than that is hard to read, so what's wider
/// still scrolls sideways.
///
/// The page's own scripts are off. The width is read, and the page's viewport set, from a script world of the app's
/// own, which the page can neither see nor change.
@MainActor
enum MessageFit {
    /// The most a wide page is shrunk to fit.
    static let smallest: CGFloat = 0.5

    /// The viewport a page starts with: as wide as the view, and not zoomed. A web view as tall as its page can't be
    /// zoomed usefully (zooming out stops at its height, and zooming in can't be moved about), so it's fixed.
    nonisolated static let viewport = "width=device-width, initial-scale=1, minimum-scale=1, maximum-scale=1"

    /// What fitting found: how wide the page is laid out, in its own pixels, and how tall it is, on the screen.
    struct Fitted: Equatable {
        var width: CGFloat
        var height: CGFloat
        /// Wider than it was shrunk to, so it scrolls sideways.
        var wider: Bool
    }

    /// Fits the page to its view, and says how tall it is now. Measuring again changes nothing unless the page got
    /// wider (pictures arriving) or the view did (the phone turning).
    static func fit(_ view: WKWebView) async -> Fitted? {
        let room = view.bounds.width
        guard room > 0 else { return nil }
        guard let found = try? await view.callAsyncJavaScript(script, arguments: ["room": Double(room), "smallest": Double(smallest), "start": viewport],
                                                              in: nil, contentWorld: .defaultClient) as? [NSNumber],
              found.count == 3 else { return nil }
        let width = CGFloat(found[0].doubleValue), height = CGFloat(found[1].doubleValue)
        guard width > 0, height > 0 else { return nil }
        let fitted = Fitted(width: width, height: (height * room / width).rounded(.up), wider: CGFloat(found[2].doubleValue) > width + 1)
        // Only a page wider than it's shrunk to scrolls, and only sideways: the view is as tall as the page.
        view.scrollView.isScrollEnabled = fitted.wider
        return fitted
    }

    /// Lays the page out at the room there is, or, if it's wider, at its own width, shrunk to the room. Which width
    /// it was given is kept on the viewport, with the room it was for: given a width, the page is as wide as that
    /// at least, so measuring it again can only find it wider. For a new room it starts again from the room.
    /// Answers the width it's laid out at, its height there and how wide it is.
    private static let script = """
        const body = document.body, page = document.documentElement;
        const meta = document.querySelector('meta[name="viewport"]');
        if (!body || !meta) return [0, 0, 0];
        let width = Number(meta.dataset.room) === room ? Number(meta.dataset.width) : 0;
        if (!(width > 0)) {
          meta.setAttribute("content", start);
          width = room;
        }
        const wide = Math.min(Math.max(width, page.scrollWidth), room / smallest);
        if (wide > width) {
          width = wide;
          const scale = room / width;
          meta.setAttribute("content", `width=${width}, initial-scale=${scale}, minimum-scale=${scale}, maximum-scale=${scale}`);
        }
        meta.dataset.room = String(room);
        meta.dataset.width = String(width);
        return [width, body.scrollHeight, page.scrollWidth];
        """
}
