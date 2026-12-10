import Foundation

/// Signatures (docs/mail.md, Signatures), by the web app's rules: which one a message from an address has, and how a
/// message written here in plain text carries one, with its formatting and pictures, between what's written and
/// what's quoted.
extension MailWriting {
    /// The widths a signature's picture can be shown at.
    public static let pictureWidths: [(name: String, width: Int)] = [("Small", 100), ("Medium", 200), ("Large", 300)]

    /// The signature for a message from one of an account's addresses: an alias's own, or its account's while it
    /// has none of its own. Nil when there's nothing to add.
    public static func signature(for account: MailAccount?, address: String) -> MailSignature? {
        guard let account else { return nil }
        let alias = account.aliases.first { $0.address.lowercased() == address.lowercased() }
        guard let signature = alias?.signature ?? account.signature, !signature.isEmpty else { return nil }
        return signature
    }

    /// A message written here with a signature: what's written, then the signature, then what it quotes. As text, the
    /// signature starts with the "-- " mail apps know one by; as HTML, it's the signature as it was set, pictures and
    /// all, around the words as they were typed. No signature, no HTML: the words go as they are.
    public static func signed(_ written: String, signature: MailSignature?, quote: String) -> (text: String, html: String) {
        let words = written.replacingOccurrences(of: "\r\n", with: "\n").trimmingCharacters(in: .newlines)
        var parts = words.isEmpty ? [] : [words]
        if let signature, !signature.isEmpty, !signature.text.isEmpty { parts.append("-- \n" + signature.text) }
        if !quote.isEmpty { parts.append(quote) }
        let text = (words.isEmpty ? "\n\n" : "") + parts.joined(separator: "\n\n")
        guard let signature, !signature.isEmpty else { return (text, "") }
        let html = html(fromText: words) + "<div class=\"mail-signature\">\(signature.html)</div>" + html(fromText: quote)
        return (text, html)
    }

    /// Plain text as the web app's editor would have written it: a paragraph for each run of lines, a line break
    /// between its lines, and lines marked with `>` as a quote. Everything as typed, so nothing in it is markup.
    public static func html(fromText text: String) -> String {
        let lines = text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
            .split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        var html = ""
        var paragraph: [String] = []
        var quoted: [String] = []
        func endParagraph() {
            if !paragraph.isEmpty { html += "<p>" + paragraph.map(escaped).joined(separator: "<br>") + "</p>" }
            paragraph = []
        }
        func endQuote() {
            if !quoted.isEmpty { html += "<blockquote>" + Self.html(fromText: quoted.joined(separator: "\n")) + "</blockquote>" }
            quoted = []
        }
        for line in lines {
            if line.hasPrefix(">") {
                endParagraph()
                var rest = line.dropFirst()
                if rest.hasPrefix(" ") { rest = rest.dropFirst() }
                quoted.append(String(rest))
            } else if line.isEmpty {
                endParagraph()
                endQuote()
            } else {
                endQuote()
                paragraph.append(line)
            }
        }
        endParagraph()
        endQuote()
        return html
    }

    private static func escaped(_ text: String) -> String {
        text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;").replacingOccurrences(of: "\"", with: "&quot;")
    }
}

/// A picture kept for a signature, by the id it's named by.
public struct MailPictureUpload: Codable, Sendable, Hashable {
    public let id: String
    public let url: String
}

extension UncloudClient {
    /// Keeps the signature for one of the account's addresses: its words, a line each, with pictures below them, and
    /// whether replies and forwards get it. Words left as they were keep the bold and links they had from the web.
    public func setMailSignature(account: String, address: String, text: String, pictures: [MailSignature.Picture],
                                 replies: Bool) async throws -> MailAccount {
        struct Change: Encodable {
            let text: String
            let pictures: [MailSignature.Picture]
            let replies: Bool
        }
        let body = try JSONEncoder().encode(Change(text: text, pictures: pictures, replies: replies))
        let (data, response) = try await send(request("PUT", "/api/mail/accounts/\(account)/signatures/\(Self.encode(address))", body: body))
        return try decode(data, response)
    }

    /// Takes an address's signature away: the account's own address has none, and an alias uses the account's again.
    public func removeMailSignature(account: String, address: String) async throws -> MailAccount {
        let (data, response) = try await send(request("DELETE", "/api/mail/accounts/\(account)/signatures/\(Self.encode(address))"))
        return try decode(data, response)
    }

    /// Keeps a picture for a signature: a PNG, JPEG or GIF, small enough to go with every message.
    public func uploadMailPicture(_ data: Data, type: String) async throws -> MailPictureUpload {
        var request = request("POST", "/api/mail/pictures")
        request.httpBody = data
        request.setValue(type, forHTTPHeaderField: "Content-Type")
        request.timeoutInterval = 120
        return try await get(request)
    }

    /// A signature's picture, to show.
    public func mailPictureData(_ id: String) async throws -> Data {
        let (data, response) = try await send(request("GET", "/api/mail/pictures/\(Self.encode(id))"))
        guard (200..<300).contains(response.statusCode) else { throw UncloudError.from(status: response.statusCode, body: data) }
        return data
    }
}
