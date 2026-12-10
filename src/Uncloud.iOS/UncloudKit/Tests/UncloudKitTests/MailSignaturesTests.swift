import Foundation
import Testing
@testable import UncloudKit

/// Signatures from the iPhone (docs/mail.md, Signatures): which address has which, and how a message written here in
/// plain text carries one, by the web app's rules.
struct MailSignaturesTests {
    private static let accounts = #"""
    [{"id":"a1","address":"ada@example.test","provider":"other","providerName":"Other","imap":null,"smtp":null,
      "addedAt":"2026-12-01T00:00:00Z","copy":{"state":"current","messages":3,"downloaded":3,"problem":null},
      "signature":{"html":"<p><strong>Ada</strong><br>Engines</p>","text":"Ada\nEngines","replies":false,
                   "pictures":[{"id":"0123456789abcdef0123456789abcdef","width":200,"alt":"Logo"}]},
      "aliases":[{"address":"shop@family.example","name":null,"state":"works","detail":null,"checkedAt":null,
                  "signature":{"html":"<p>Shop</p>","text":"Shop","replies":true,"pictures":[]}},
                 {"address":"desk@family.example","name":null,"state":"works","detail":null,"checkedAt":null,"signature":null},
                 {"address":"quiet@family.example","name":null,"state":"works","detail":null,"checkedAt":null,
                  "signature":{"html":"","text":"","replies":true,"pictures":[]}}]},
     {"id":"a2","address":"ada@zoho.test","provider":"zoho","providerName":"Zoho Mail","imap":null,"smtp":null,
      "addedAt":"2026-12-01T00:00:00Z","copy":{"state":"current","messages":3,"downloaded":3,"problem":null},"aliases":[]}]
    """#

    @Test func anAliasHasItsOwnOrItsAccountsAndAnEmptyOneIsNone() throws {
        let accounts = try JSONDecoder.uncloud().decode([MailAccount].self, from: Data(Self.accounts.utf8))
        let ada = accounts[0]
        #expect(ada.signature?.pictures == [MailSignature.Picture(id: "0123456789abcdef0123456789abcdef", width: 200, alt: "Logo")])
        #expect(MailWriting.signature(for: ada, address: "ada@example.test")?.text == "Ada\nEngines")
        #expect(MailWriting.signature(for: ada, address: "SHOP@family.example")?.text == "Shop")
        #expect(MailWriting.signature(for: ada, address: "desk@family.example")?.text == "Ada\nEngines")
        #expect(MailWriting.signature(for: ada, address: "quiet@family.example") == nil)
        #expect(MailWriting.signature(for: accounts[1], address: "ada@zoho.test") == nil)
        #expect(MailWriting.signature(for: nil, address: "ada@example.test") == nil)
    }

    @Test func aSignatureGoesBetweenWhatsWrittenAndWhatsQuoted() {
        let signature = MailSignature(html: "<p><a href=\"https://engines.example\">Ada</a></p>", text: "Ada", replies: true, pictures: [])
        let quote = "On Tue, Grace wrote:\n\n> Saturday?\n> 8 o'clock"
        let signed = MailWriting.signed("See you <there> & then\nBye", signature: signature, quote: quote)
        #expect(signed.text == "See you <there> & then\nBye\n\n-- \nAda\n\n" + quote)
        #expect(signed.html == "<p>See you &lt;there&gt; &amp; then<br>Bye</p>"
            + "<div class=\"mail-signature\"><p><a href=\"https://engines.example\">Ada</a></p></div>"
            + "<p>On Tue, Grace wrote:</p><blockquote><p>Saturday?<br>8 o'clock</p></blockquote>")

        // With nothing written yet, the text starts with a blank line, as the web's does.
        #expect(MailWriting.signed("", signature: signature, quote: "").text == "\n\n-- \nAda")
        // No signature: the words as they are, and no HTML.
        let plain = MailWriting.signed("Hi", signature: nil, quote: quote)
        #expect(plain.text == "Hi\n\n" + quote)
        #expect(plain.html == "")
    }

    @Test func aSignatureOfOnlyAPictureHasNoDashesInTheText() {
        let picture = MailSignature(html: "<p><img src=\"/api/mail/pictures/0123456789abcdef0123456789abcdef\"></p>", text: "",
                                    replies: true, pictures: [MailSignature.Picture(id: "0123456789abcdef0123456789abcdef", width: 100, alt: "")])
        let signed = MailWriting.signed("Hi", signature: picture, quote: "")
        #expect(signed.text == "Hi")
        #expect(signed.html.contains("<div class=\"mail-signature\"><p><img"))
    }
}
