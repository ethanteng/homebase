import Foundation
import Testing
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import UncloudKit

/// Removing mail from the provider once Uncloud has a safe copy (docs/mail.md, Removing mail from the provider), as the
/// iPhone app reads, asks and changes it.
struct MailRemovalTests {
    private static let account = #"""
    {"id":"a1","address":"ada@gmail.com","providerName":"Gmail","serviceName":"Gmail",
     "copy":{"state":"current","messages":5,"downloaded":5,"problem":null,"onlyInUncloud":41},
     "aliases":[],"removal":{"unit":"weeks","amount":3,"since":"2026-12-06T10:00:00+00:00"}}
    """#

    @Test func readsWhenAnAccountsMailLeavesAndHowMuchIsOnlyHere() async throws {
        let host = StubHost { _ in .json("[\(Self.account)]") }
        let account = try #require(try await host.client(token: "t").mailAccounts().first)
        #expect(account.removal == MailRemoval(unit: "weeks", amount: 3, since: Date(timeIntervalSince1970: 1_796_551_200)))
        #expect(account.copy.onlyInUncloud == 41)
        #expect(account.removal.choiceWords == "After 3 weeks")
        #expect(MailRemoval.onlyInUncloudWords(account.copy.onlyInUncloud) == "41 messages only in Uncloud")
    }

    @Test func anOlderHostNeverRemovesAnything() async throws {
        let host = StubHost { _ in
            .json(#"[{"id":"a1","address":"ada@gmail.com","providerName":"Gmail","copy":{"state":"current","messages":5,"downloaded":5,"problem":null}}]"#)
        }
        let account = try #require(try await host.client(token: "t").mailAccounts().first)
        #expect(account.removal == .never)
        #expect(account.serviceName == "Gmail")
        #expect(account.copy.onlyInUncloud == nil)
        #expect(account.removal.choiceWords == "Never")
        #expect(MailRemoval.onlyInUncloudWords(account.copy.onlyInUncloud) == nil)
    }

    @Test func asksHowManyWouldLeaveBeforeSaving() async throws {
        let host = StubHost { _ in .json(#"{"backups":true,"messages":41203,"notCopied":12}"#) }
        let count = try await host.client(token: "t").mailRemovalCount(account: "a1", unit: "days", amount: 30)
        let request = try #require(host.requests.first)
        #expect(request.url?.absoluteString == "\(host.address)/api/mail/accounts/a1/removal?unit=days&amount=30")
        #expect(count.question(service: "Gmail") == "This will remove 41,203 messages from Gmail after Uncloud’s next backup. "
            + "Another 12 messages will follow once they’re copied and backed up. They stay here, and in Uncloud’s backups.")
        let none = MailRemovalCount(backups: true, messages: 0, notCopied: 1)
        #expect(none.question(service: "the mail server") == "Nothing copied so far is old enough to remove from the mail server. "
            + "Another message will follow once it’s copied and backed up. It stays here, and in Uncloud’s backups.")
        #expect(MailRemovalCount(backups: true, messages: 0, notCopied: 0).question(service: "Gmail")
            == "Nothing copied so far is old enough to remove from Gmail.")
    }

    @Test func savesTheSetting() async throws {
        let host = StubHost { _ in .json(Self.account) }
        let account = try await host.client(token: "t").setMailRemoval(account: "a1", unit: "weeks", amount: 3)
        #expect(account.removal.unit == "weeks")
        let request = try #require(host.requests.first)
        #expect(request.httpMethod == "PATCH")
        #expect(request.url?.path == "/api/mail/accounts/a1")
        let body = try #require(request.httpBody)
        let sent = try #require(JSONSerialization.jsonObject(with: body) as? [String: [String: Any]])
        #expect(sent["removal"]?["unit"] as? String == "weeks")
        #expect(sent["removal"]?["amount"] as? Int == 3)
    }

    @Test func saysOneOfAUnitAsOne() {
        #expect(MailRemoval.age(1, "days") == "1 day")
        #expect(MailRemoval(unit: "hours", amount: 0).choiceWords == "Right away")
        #expect(MailRemoval.onlyInUncloudWords(1) == "1 message only in Uncloud")
    }
}
