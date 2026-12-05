import Foundation
import Testing
@testable import UncloudKit

/// This iPhone registered with the host to be told of new mail, and forgotten.
struct MailDeviceTests {
    @Test func registersThisPhoneAndForgetsIt() async throws {
        let host = StubHost { request in
            request.httpMethod == "DELETE" ? .json(#"{"removed":true}"#) : .json(#"{"registered":true}"#)
        }
        let client = host.client(token: "t")
        let token = UncloudClient.pushAddress(Data([0x00, 0xab, 0xff] + Array(repeating: 0x11, count: 29)))
        try await client.registerMailDevice(token: token, sandbox: true)
        try await client.forgetMailDevice()

        let requests = host.requests
        #expect(requests.map(\.httpMethod) == ["PUT", "DELETE"])
        #expect(requests.map { $0.url?.path } == ["/api/mail/device", "/api/mail/device"])
        let body = try #require(requests[0].httpBody)
        let sent = try #require(try JSONSerialization.jsonObject(with: body) as? [String: Any])
        #expect(sent["token"] as? String == token)
        #expect(sent["sandbox"] as? Bool == true)
    }

    @Test func aSigningProfileSaysWhichOfApplesServicesReachesTheApp() {
        func profile(_ environment: String?) -> Data {
            let entitlements = environment.map { "<key>aps-environment</key><string>\($0)</string>" } ?? ""
            let list = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict><key>Name</key><string>Uncloud</string>
            <key>Entitlements</key><dict>\(entitlements)</dict></dict></plist>
            """
            // As it's found in the app: inside a signed message, with bytes either side.
            return Data([0x30, 0x80, 0x06, 0x09, 0x2a]) + Data(list.utf8) + Data([0x00, 0xa0, 0x82])
        }
        #expect(UncloudClient.pushSandbox(profile: profile("development")) == true)
        #expect(UncloudClient.pushSandbox(profile: profile("production")) == false)
        // A profile without push at all isn't production.
        #expect(UncloudClient.pushSandbox(profile: profile(nil)) == true)
        #expect(UncloudClient.pushSandbox(profile: Data("not a profile".utf8)) == nil)
    }

    @Test func aPushAddressIsApplesBytesInHex() {
        let token = UncloudClient.pushAddress(Data([0x00, 0xab, 0xff] + Array(repeating: 0x11, count: 29)))
        #expect(token.count == 64)
        #expect(token.hasPrefix("00abff1111"))
        #expect(token == token.lowercased())
    }
}
