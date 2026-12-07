import Foundation
import ImageIO
import UIKit
import UncloudKit

/// GIPHY, as the iPhone app reaches it (docs/chat.md, GIFs): straight from the phone, never through the host, as GIPHY
/// requires, with the iPhone's own key and nothing about the person: no id for them, and no word of what's shown,
/// chosen or sent. A GIF in a message is kept as GIPHY's id for it, never the address of its picture, so the picture is
/// asked for by id each time the app shows it, and one GIPHY has taken down stops being shown.
enum Giphy {
    /// One of GIPHY's renditions of a GIF, as its API gives it: sizes come as text.
    struct Rendition: Decodable, Sendable {
        let url: String?
        let webp: String?
        let width: String?
        let height: String?
    }

    struct Images: Decodable, Sendable {
        let fixedHeight: Rendition?
        let fixedWidthSmall: Rendition?

        enum CodingKeys: String, CodingKey {
            case fixedHeight = "fixed_height"
            case fixedWidthSmall = "fixed_width_small"
        }
    }

    struct Gif: Decodable, Sendable, Identifiable {
        let id: String
        let title: String?
        let username: String?
        let user: User?
        let images: Images

        struct User: Decodable, Sendable {
            let username: String?
        }

        /// The GIF as it's sent: GIPHY's id for it, its size and title, and who put it there; never its address.
        var chosen: ChatGif? {
            guard let shown = Giphy.picture(images.fixedHeight) else { return nil }
            let title = title?.trimmingCharacters(in: .whitespaces)
            let user = user?.username ?? username
            return ChatGif(id: id, width: shown.width, height: shown.height,
                           title: title?.isEmpty == false ? title : nil, user: user?.isEmpty == false ? user : nil)
        }
    }

    private struct Answer: Decodable {
        let data: [Gif]?
    }

    /// Why GIPHY couldn't be asked, in words.
    enum Failure: LocalizedError {
        case limited, refused, unreachable

        var errorDescription: String? {
            switch self {
            case .limited: "GIPHY has had all the searches it takes for now. Try again in a while."
            case .refused: "GIPHY turned down this copy of Uncloud’s key, so GIFs can’t be searched right now."
            case .unreachable: "Uncloud couldn’t reach GIPHY."
            }
        }
    }

    /// Nothing kept on the phone between asks: no cache, no cookies.
    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.urlCache = nil
        configuration.httpCookieStorage = nil
        configuration.httpShouldSetCookies = false
        return URLSession(configuration: configuration)
    }()

    /// How many ids GIPHY takes in one request.
    private static let mostIds = 100

    /// Where a GIF's picture is loaded from (docs/chat.md, GIFs). The web app's security policy names the same hosts.
    /// The phone has no such policy, so a picture addressed anywhere else is not loaded.
    private static let pictureHosts: Set<String> = [
        "i.giphy.com", "media.giphy.com", "media0.giphy.com", "media1.giphy.com", "media2.giphy.com",
        "media3.giphy.com", "media4.giphy.com",
    ]

    /// What's trending, or what's found for the words typed, exactly as typed, at the rating chosen.
    static func search(_ words: String, settings: ChatGifSettings) async throws -> [Gif] {
        var parts = URLComponents(string: "https://api.giphy.com/v1/gifs/\(words.isEmpty ? "trending" : "search")")!
        parts.queryItems = [URLQueryItem(name: "api_key", value: settings.key), URLQueryItem(name: "limit", value: "24"),
                            URLQueryItem(name: "rating", value: settings.rating)]
        if !words.isEmpty { parts.queryItems?.append(URLQueryItem(name: "q", value: words)) }
        return try await ask(parts.url!)
    }

    /// The GIFs GIPHY still has of these ids, by id.
    static func lookUp(_ ids: [String], key: String) async throws -> [String: Gif] {
        var found: [String: Gif] = [:]
        for start in stride(from: 0, to: ids.count, by: mostIds) {
            var parts = URLComponents(string: "https://api.giphy.com/v1/gifs")!
            parts.queryItems = [URLQueryItem(name: "api_key", value: key),
                                URLQueryItem(name: "ids", value: ids[start..<min(start + mostIds, ids.count)].joined(separator: ","))]
            for gif in try await ask(parts.url!) { found[gif.id] = gif }
        }
        return found
    }

    private static func ask(_ url: URL) async throws -> [Gif] {
        let data: Data, response: URLResponse
        do {
            (data, response) = try await session.data(from: url)
        } catch is CancellationError {
            throw CancellationError()
        } catch let error as URLError where error.code == .cancelled {
            // The session says a stop this way, rather than as CancellationError. It isn't GIPHY being out of reach.
            throw CancellationError()
        } catch {
            throw Failure.unreachable
        }
        switch (response as? HTTPURLResponse)?.statusCode ?? 0 {
        case 200..<300: break
        case 429: throw Failure.limited
        case 401, 403: throw Failure.refused
        default: throw Failure.unreachable
        }
        // An answer that isn't GIPHY's isn't an empty page: a lookup would otherwise keep every id as gone.
        guard let decoded = try? JSONDecoder().decode(Answer.self, from: data) else { throw Failure.unreachable }
        return decoded.data ?? []
    }

    /// The picture to show, as GIPHY gave it, unchanged: WebP where there is one, as it's smaller. Only from a host
    /// GIPHY's pictures are served from.
    static func picture(_ rendition: Rendition?) -> (url: URL, width: Int, height: Int)? {
        guard let address = rendition?.webp ?? rendition?.url, let url = URL(string: address), allowed(url),
              let width = Int(rendition?.width ?? ""), let height = Int(rendition?.height ?? ""), width > 0, height > 0
        else { return nil }
        return (url, width, height)
    }

    /// Whether this address is a GIF picture on one of GIPHY's own hosts, over HTTPS.
    static func allowed(_ url: URL) -> Bool {
        url.scheme == "https" && pictureHosts.contains(url.host?.lowercased() ?? "")
    }

    /// Turns down a redirect off GIPHY's own picture hosts, as the web app's security policy does, so a picture is never
    /// loaded from anywhere else on the way.
    private final class StayOnGiphy: NSObject, URLSessionTaskDelegate, Sendable {
        func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest) async -> URLRequest? {
            guard let url = request.url, Giphy.allowed(url) else { return nil }
            return request
        }
    }

    /// A GIF's picture, moving, drawn no larger than it's shown: GIF or WebP, as ImageIO reads both. A redirect turned
    /// down leaves the answer a redirect, so nothing is drawn.
    static func image(_ url: URL, largest: Int) async -> UIImage? {
        guard allowed(url), let (data, response) = try? await session.data(from: url, delegate: StayOnGiphy()),
              ((response as? HTTPURLResponse)?.statusCode ?? 0) / 100 == 2
        else { return nil }
        return await Task.detached(priority: .userInitiated) { animated(data, largest: largest) }.value
    }

    /// The most frames kept of one GIF: a long one has every second or third left out, rather than run the phone short.
    private static let mostFrames = 60

    private static func animated(_ data: Data, largest: Int) -> UIImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        let count = CGImageSourceGetCount(source)
        guard count > 1 else { return UIImage(data: data) }
        let options = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: largest,
                       kCGImageSourceCreateThumbnailWithTransform: true] as CFDictionary
        let step = max(1, Int((Double(count) / Double(mostFrames)).rounded(.up)))
        var frames: [UIImage] = []
        var duration: Double = 0
        for index in stride(from: 0, to: count, by: step) {
            guard let frame = CGImageSourceCreateThumbnailAtIndex(source, index, options) else { continue }
            frames.append(UIImage(cgImage: frame))
            for skipped in index..<min(index + step, count) { duration += delay(source, skipped) }
        }
        guard !frames.isEmpty else { return nil }
        return UIImage.animatedImage(with: frames, duration: duration > 0 ? duration : Double(count) * 0.1)
    }

    /// How long a frame shows: GIF's or WebP's own say, and a tenth of a second where it says nothing or next to nothing,
    /// as browsers do.
    private static func delay(_ source: CGImageSource, _ index: Int) -> Double {
        guard let properties = CGImageSourceCopyPropertiesAtIndex(source, index, nil) as? [CFString: Any] else { return 0.1 }
        let said: Double?
        if let gif = properties[kCGImagePropertyGIFDictionary] as? [CFString: Any] {
            said = gif[kCGImagePropertyGIFUnclampedDelayTime] as? Double ?? gif[kCGImagePropertyGIFDelayTime] as? Double
        } else if let webp = properties[kCGImagePropertyWebPDictionary] as? [CFString: Any] {
            said = webp[kCGImagePropertyWebPUnclampedDelayTime] as? Double ?? webp[kCGImagePropertyWebPDelayTime] as? Double
        } else {
            said = nil
        }
        guard let said, said > 0.011 else { return 0.1 }
        return said
    }
}

extension UIImage {
    /// About how much memory it takes drawn, every frame of it.
    var cost: Int {
        let frames = images ?? [self]
        return frames.reduce(0) { total, frame in
            total + Int(frame.size.width * frame.scale * frame.size.height * frame.scale * 4)
        }
    }
}
