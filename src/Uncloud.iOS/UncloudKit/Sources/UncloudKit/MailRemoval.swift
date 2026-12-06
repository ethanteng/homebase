import Foundation

/// Whether an account's mail is taken off the provider's server once Uncloud has a copy and a backup holds it
/// (docs/mail.md, Removing mail from the provider): never, or this long after each message arrived, 0 being right away.
public struct MailRemoval: Codable, Sendable, Hashable {
    /// never, hours, days, weeks, months or years.
    public let unit: String
    public let amount: Int
    /// When it was last changed to this: nothing leaves until a backup that started later.
    public let since: Date?

    public static let never = MailRemoval(unit: "never", amount: 0, since: nil)
    /// What a time of somebody's own is counted in.
    public static let units = ["hours", "days", "weeks", "months", "years"]
    /// The most of any unit the host takes.
    public static let most = 1000

    public init(unit: String, amount: Int, since: Date? = nil) {
        self.unit = unit
        self.amount = amount
        self.since = since
    }

    public var isOn: Bool { unit != "never" }

    /// Whether two take the same mail off, whenever each was chosen.
    public func same(as other: MailRemoval) -> Bool { unit == other.unit && amount == other.amount }

    /// "3 weeks", "1 day".
    public static func age(_ amount: Int, _ unit: String) -> String {
        "\(amount.formatted()) \(amount == 1 ? String(unit.dropLast()) : unit)"
    }

    /// The choice it is, as it's offered, as the web app says it: "Never", "Right away", "After 3 weeks".
    public var choiceWords: String {
        if !isOn { return "Never" }
        if amount == 0 { return "Right away" }
        return "After \(Self.age(amount, unit))"
    }

    /// "6 messages only in Uncloud", or nil when there are none.
    public static func onlyInUncloudWords(_ count: Int64?) -> String? {
        guard let count, count > 0 else { return nil }
        return "\(count.formatted()) \(count == 1 ? "message" : "messages") only in Uncloud"
    }
}

/// `GET /api/mail/accounts/{id}/removal`: what a removal setting would take off the server, asked before it's saved.
public struct MailRemovalCount: Codable, Sendable, Hashable {
    /// Whether the host's backups are on, which removing anything needs.
    public let backups: Bool
    /// Copied already, so they go after the next backup.
    public let messages: Int64
    /// Old enough but not copied yet: they follow once they're copied and backed up.
    public let notCopied: Int64

    /// Asked before the setting is saved, as the web app asks it.
    public func question(service: String) -> String {
        func messages(_ count: Int64) -> String { "\(count.formatted()) \(count == 1 ? "message" : "messages")" }
        let now = self.messages > 0
            ? "This will remove \(messages(self.messages)) from \(service) after Uncloud’s next backup."
            : "Nothing copied so far is old enough to remove from \(service)."
        let later = switch notCopied {
        case 0: ""
        case 1: " Another message will follow once it’s copied and backed up."
        default: " Another \(messages(notCopied)) will follow once they’re copied and backed up."
        }
        let kept = switch self.messages + notCopied {
        case 0: ""
        case 1: " It stays here, and in Uncloud’s backups."
        default: " They stay here, and in Uncloud’s backups."
        }
        return "\(now)\(later)\(kept)"
    }
}

extension UncloudClient {
    /// What a removal setting would take off the account's server, with whether backups are on. Without a unit, the
    /// account's setting as it is.
    public func mailRemovalCount(account: String, unit: String? = nil, amount: Int = 0) async throws -> MailRemovalCount {
        let items: [(String, String?)] = unit.map { [("unit", $0), ("amount", String(amount))] } ?? []
        let (data, response) = try await send(request("GET", "/api/mail/accounts/\(account)/removal", items: items))
        return try decode(data, response)
    }

    /// Changes when the account's mail leaves its provider's server. Refused while backups are off, unless it's never.
    public func setMailRemoval(account: String, unit: String, amount: Int) async throws -> MailAccount {
        struct Change: Encodable {
            struct Removal: Encodable {
                let unit: String
                let amount: Int
            }
            let removal: Removal
        }
        let body = try JSONEncoder().encode(Change(removal: .init(unit: unit, amount: amount)))
        let (data, response) = try await send(request("PATCH", "/api/mail/accounts/\(account)", body: body))
        return try decode(data, response)
    }
}
