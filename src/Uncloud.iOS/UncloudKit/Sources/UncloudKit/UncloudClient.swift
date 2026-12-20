import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// One Uncloud host, asked as one account, or as nobody before signing in.
///
/// The host's API was written for its own web pages, and a native app gets through its checks for
/// the right reasons (see docs/ios.md): it sends no `Origin`, puts `X-Homebase-Request: 1` on every
/// request, and hands back the session cookie's value itself. `URLSession` never stores or sends a
/// cookie of its own, so the token exists in exactly one place, wherever the app keeps it.
public struct UncloudClient: Sendable {
    public static let sessionCookie = "uncloud_session"

    public let address: HostAddress
    public let token: String?
    private let session: URLSession

    public init(address: HostAddress, token: String? = nil, session: URLSession = .uncloud) {
        self.address = address
        self.token = token
        self.session = session
    }

    /// The same host, asked as whoever this token signs in.
    public func signedIn(with token: String) -> UncloudClient {
        UncloudClient(address: address, token: token, session: session)
    }

    // MARK: Before signing in

    /// Whether the address is an Uncloud at all, and whether there is anybody on it to sign in as.
    public func checkHost() async throws -> SessionState {
        let (body, response) = try await send(request("GET", "/api/health"))
        // The host refuses a name it doesn't answer to before anything else, with no body at all.
        if response.statusCode == 403 && body.isEmpty {
            throw UncloudError.refused(status: 403, message:
                "Uncloud isn’t set up for \(address.displayHost). Use the address shown under Access from anywhere.")
        }
        struct Health: Decodable { let status: String }
        guard response.statusCode == 200,
              (try? JSONDecoder().decode(Health.self, from: body))?.status == "ok"
        else { throw UncloudError.notUncloud }
        return try await sessionState()
    }

    /// Signs in, returning who that is and the session's token, which only this call ever sees.
    public func signIn(username: String, password: String) async throws -> (user: User, token: String) {
        struct Credentials: Encodable { let username: String; let password: String }
        struct SignedIn: Decodable { let user: User }
        let body = try JSONEncoder().encode(Credentials(username: username, password: password))
        let request = request("POST", "/api/session", body: body)
        let (data, response) = try await send(request)
        let signedIn: SignedIn = try decode(data, response)
        let headers = response.allHeaderFields.reduce(into: [String: String]()) { headers, field in
            if let name = field.key as? String, let value = field.value as? String { headers[name] = value }
        }
        guard let url = request.url,
              let cookie = HTTPCookie.cookies(withResponseHeaderFields: headers, for: url)
                  .first(where: { $0.name == Self.sessionCookie }),
              !cookie.value.isEmpty
        else {
            throw UncloudError.refused(status: response.statusCode, message:
                "You signed in, but this version of Uncloud can’t keep the app signed in. Update Uncloud on its computer and try again.")
        }
        return (signedIn.user, cookie.value)
    }

    // MARK: Signed in

    /// Who this session is, or nobody, and whether the host is set up.
    public func sessionState() async throws -> SessionState {
        try await get("/api/session")
    }

    /// Ends this session on the host, so the token is no use to anybody afterwards.
    public func signOut() async throws {
        let (data, response) = try await send(request("DELETE", "/api/session"))
        guard (200..<300).contains(response.statusCode) else {
            throw UncloudError.from(status: response.statusCode, body: data)
        }
    }

    /// Changes the password of whoever this session is. The host signs out everywhere else, and keeps this session.
    public func changePassword(current: String, to new: String) async throws {
        struct Change: Encodable { let currentPassword: String; let newPassword: String }
        let body = try JSONEncoder().encode(Change(currentPassword: current, newPassword: new))
        let (data, response) = try await send(request("POST", "/api/account/password", body: body))
        guard !(200..<300).contains(response.statusCode) else { return }
        let refusal = UncloudError.from(status: response.statusCode, body: data)
        // A wrong current password is refused as a failed sign-in is, while the session is still good. Only a session
        // the host no longer knows has ended; one that can't be asked about just now is taken as still good.
        if case .signedOut(let message) = refusal {
            let state = try? await sessionState()
            if state == nil || state?.user != nil { throw UncloudError.refused(status: 401, message: message) }
        }
        throw refusal
    }

    /// One folder of My files; "" is the top.
    public func listing(of path: String) async throws -> DirectoryListing {
        try await get("/api/files", query: ["path": path])
    }

    /// What's in a folder of My files, or in any folder under it, with each word of `query` in its
    /// name: case and accents aside, and in any order.
    public func search(_ path: String, for query: String) async throws -> SearchResults {
        try await get("/api/files/search", query: ["path": path, "q": query])
    }

    /// The files and folders the person has made favorites, wherever in My files each is, or in what's shared with them.
    public func favoriteFiles() async throws -> [LibraryEntry] {
        let found: ListedFiles = try await get("/api/files/favorites", query: ["people": "true"])
        return found.entries
    }

    // MARK: Files people here share

    /// The files and folders other people here share with the person, each thing that was shared by itself.
    public func sharedFiles() async throws -> [LibraryEntry] {
        let found: ListedFiles = try await get("/api/files/shared")
        return found.entries
    }

    /// Something shared has been looked at, so it's not new any more.
    public func sawSharedFile(_ path: String) async throws { try await done(request("POST", "/api/files/shared/seen", items: [("path", path)])) }

    /// Off the person's list. Whoever's it is still has it.
    public func leaveSharedFile(_ path: String) async throws { try await done(request("DELETE", "/api/files/shared", items: [("path", path)])) }

    private struct Sharing: Decodable { let people: [PersonShare] }

    /// Everybody else here, and what each can do with a file or a folder of the person's.
    public func people(withFile path: String) async throws -> [PersonShare] {
        let answer: Sharing = try await get(request("POST", "/api/files/people", body: try JSONEncoder().encode(["paths": [path]])))
        return answer.people
    }

    /// Lets somebody do this with it from now on, or nothing, and says what everybody can now.
    public func share(file path: String, with person: String, access: SharedLink.Access?) async throws -> [PersonShare] {
        try await share(files: [path], with: person, access: access)
    }

    /// The same of several. From Notes, a note that's shared is only in Notes for them.
    @discardableResult
    public func share(files paths: [String], with person: String, access: SharedLink.Access?, fromNotes: Bool = false) async throws -> [PersonShare] {
        struct Share: Encodable { let paths: [String]; let person: String; let access: SharedLink.Access?; let fromNotes: Bool? }
        let answer: Sharing = try await get(request("PUT", "/api/files/people", body: try JSONEncoder().encode(
            Share(paths: paths, person: person, access: access, fromNotes: fromNotes ? true : nil))))
        return answer.people
    }

    /// What a page of the person's links to among their own, for sharing it along with the page.
    public func linked(from path: String) async throws -> [LinkedThing] {
        try await linkedListing(from: path).linked
    }

    public func linkedListing(from path: String) async throws -> LinkedListing {
        try await get(request("GET", "/api/files/linked", items: [("path", path)]))
    }

    /// Makes a file or folder a favorite, or no longer one. It's no change to the file.
    public func favoriteFile(_ path: String, _ favorite: Bool) async throws {
        let _: [String: Bool] = try await get(
            request("POST", "/api/files/favorite", items: [("path", path)], body: try JSONEncoder().encode(["favorite": favorite])))
    }

    /// The request that downloads one file, for `Transfers` to carry out.
    public func downloadRequest(for path: String) -> URLRequest {
        var request = request("GET", "/api/files/download", query: ["path": path])
        // A download can be large, and Funnel is not quick: what counts is that bytes keep arriving.
        request.timeoutInterval = 120
        return request
    }

    /// The same of a file that's only to look at, as the host shows one.
    public func viewRequest(for path: String) -> URLRequest {
        var request = request("GET", "/api/files/file", query: ["path": path])
        request.timeoutInterval = 120
        return request
    }

    // MARK: Requests

    func request(_ method: String, _ path: String, query: KeyValuePairs<String, String> = [:], body: Data? = nil) -> URLRequest {
        request(method, path, items: query.map { ($0.key, $0.value) }, body: body)
    }

    /// The same, for a query made up as it goes: what's left out is nil.
    func request(_ method: String, _ path: String, items: [(String, String?)], body: Data? = nil) -> URLRequest {
        var url = address.url.absoluteString + path
        let given = items.compactMap { name, value in value.map { (name, $0) } }
        if !given.isEmpty {
            url += "?" + given.map { "\(Self.encode($0.0))=\(Self.encode($0.1))" }.joined(separator: "&")
        }
        var request = URLRequest(url: URL(string: url)!)
        request.httpMethod = method
        request.setValue("1", forHTTPHeaderField: "X-Homebase-Request")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        if let token { request.setValue("\(Self.sessionCookie)=\(token)", forHTTPHeaderField: "Cookie") }
        if let body {
            request.httpBody = body
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        }
        return request
    }

    /// Everything but letters, digits and `-._~/` percent-encoded. `URLComponents` would leave `+`
    /// alone, and ASP.NET reads a `+` in a query string as a space, so `C++ notes.txt` would be
    /// asked for as `C   notes.txt` and not found.
    static func encode(_ text: String) -> String {
        var allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
        allowed.insert(charactersIn: "-._~/")
        return text.addingPercentEncoding(withAllowedCharacters: allowed) ?? text
    }

    /// - Parameter file: What to send as the request's body, from where it is on this phone.
    func send(_ request: URLRequest, from file: URL? = nil) async throws -> (Data, HTTPURLResponse) {
        let data: Data
        let response: URLResponse
        do {
            (data, response) = if let file { try await session.upload(for: request, fromFile: file) } else { try await session.data(for: request) }
        } catch {
            throw UncloudError.transport(error, host: address.displayHost)
        }
        guard let http = response as? HTTPURLResponse else { throw UncloudError.notUncloud }
        return (data, http)
    }

    func get<Value: Decodable>(_ path: String, query: KeyValuePairs<String, String> = [:]) async throws -> Value {
        let (data, response) = try await send(request("GET", path, query: query))
        return try decode(data, response)
    }

    /// A request made up elsewhere, sent, and its answer read.
    func get<Value: Decodable>(_ request: URLRequest) async throws -> Value {
        let (data, response) = try await send(request)
        return try decode(data, response)
    }

    func decode<Value: Decodable>(_ data: Data, _ response: HTTPURLResponse) throws -> Value {
        guard (200..<300).contains(response.statusCode) else {
            throw UncloudError.from(status: response.statusCode, body: data)
        }
        do {
            return try JSONDecoder.uncloud().decode(Value.self, from: data)
        } catch {
            throw UncloudError.refused(status: response.statusCode, message:
                "Uncloud sent something this app doesn’t understand. Check the App Store for an update.")
        }
    }
}

extension URLSessionConfiguration {
    /// No cookies, no caching: the token is sent by hand, and everything the host sends is private.
    public static var uncloud: URLSessionConfiguration {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.httpCookieStorage = nil
        configuration.httpShouldSetCookies = false
        configuration.httpCookieAcceptPolicy = .never
        configuration.urlCache = nil
        configuration.requestCachePolicy = .reloadIgnoringLocalCacheData
        configuration.timeoutIntervalForRequest = 30
        return configuration
    }
}

extension URLSession {
    public static let uncloud = URLSession(configuration: .uncloud)
}
