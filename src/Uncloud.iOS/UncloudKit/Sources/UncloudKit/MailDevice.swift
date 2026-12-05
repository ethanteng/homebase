import Foundation

/// This iPhone, to be told of new mail (docs/mail.md, Notifications). The host keeps one phone for each sign-in, and
/// forgets it with the sign-in.
extension UncloudClient {
    /// Says this iPhone is to be told of new mail: the push address Apple gave the app here, and whether it's a build
    /// from Xcode, which Apple's sandbox reaches.
    public func registerMailDevice(token: String, sandbox: Bool) async throws {
        struct Device: Encodable {
            let token: String
            let sandbox: Bool
        }
        struct Registered: Decodable { let registered: Bool }
        let body = try JSONEncoder().encode(Device(token: token, sandbox: sandbox))
        let (data, response) = try await send(request("PUT", "/api/mail/device", body: body))
        let _: Registered = try decode(data, response)
    }

    /// Says this iPhone is no longer to be told of new mail.
    public func forgetMailDevice() async throws {
        struct Removed: Decodable { let removed: Bool }
        let (data, response) = try await send(request("DELETE", "/api/mail/device"))
        let _: Removed = try decode(data, response)
    }

    /// A push address as the host takes it: Apple's bytes, in hex.
    public static func pushAddress(_ deviceToken: Data) -> String {
        deviceToken.map { String(format: "%02x", $0) }.joined()
    }
}
