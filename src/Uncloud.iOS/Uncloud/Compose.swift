import Foundation
import Observation
import UncloudKit

/// A message being written (docs/mail.md, Writing and sending), in plain text: from which of the person's
/// addresses, to whom, and what it says. Kept on the host as a draft a moment after each change, so closing
/// keeps it and the web app can carry on with it. Sending keeps it once more and hands it to the mail model, which
/// closes the sheet and sends it in the background: the draft goes once it has, and stays if it can't.
/// The rules are the web's (MailCompose.tsx), so the same message starts the same on either.
@MainActor
@Observable
final class Compose: Identifiable {
    /// What's being written: a new message, an answer to one, one passed on, or a draft kept from before.
    enum Start {
        case new(account: String?)
        case answer(MailDraftKind, MailMessage, subject: String?)
        case draft(MailKeptDraft)
    }

    enum Field: Hashable {
        case to, cc, bcc, subject, body, quote
    }

    /// Whether what's written is kept on the host yet.
    enum Kept {
        case nothing, saving, saved, failed
    }

    /// What has to be asked before it's sent.
    enum Question: Hashable {
        /// The copy's index was rebuilt while this was open: the reply can't be joined to its conversation.
        case lostReply
        case noSubject
    }

    enum Sending {
        /// Kept, and handed to the mail model to send: the sheet is closed.
        case handedOver
        case asking(Question)
        case stayed
    }

    let id = UUID()
    let kind: MailDraftKind
    let accounts: [MailAccount]
    /// The account it goes through, and the address it goes from: the account's own, or an alias that works.
    private(set) var account: String
    private(set) var from: String
    var to: String
    var cc: String
    var bcc: String
    var subject: String
    /// What the person writes. A message started here keeps what it answers or passes on apart, in `quote`, so its
    /// signature can go between them; a draft opened again has it all here, as it was kept.
    var body: String
    /// What it answers or passes on, below the signature: still the person's to trim.
    var quote: String
    /// Whether it started with something quoted, which has a place of its own below the signature.
    let quotes: Bool
    /// The signature it goes with (docs/mail.md, Signatures): shown as it's set, and taken out, but not changed here.
    private(set) var signature: MailSignature?
    var showsCopies: Bool
    /// What a forward passes on, by name: the host attaches them as it sends.
    let passing: [String]
    /// Files a draft from the web app was kept with, which go with it as they are.
    let attachments: [MailUpload]
    private(set) var kept: Kept
    private(set) var busy = false
    var failure: String?
    /// People to offer for the address being typed, and which field they're for.
    private(set) var suggestions: [MailPerson] = []
    private(set) var suggestingFor: Field?

    var showingFailure: Bool {
        get { failure != nil }
        set { if !newValue { failure = nil } }
    }

    @ObservationIgnored private let mail: MailModel
    /// The message it answers or passes on, by its number in the copy, and by its Message-ID.
    @ObservationIgnored private var number: Int64?
    @ObservationIgnored private let answers: String?
    @ObservationIgnored private var rebuildsAtStart: Int
    @ObservationIgnored private var keptLost: Bool
    /// A draft from the web app, as it was written there: its HTML goes back with it while its words are unchanged.
    @ObservationIgnored private let keptText: String?
    @ObservationIgnored private let keptHTML: String?
    @ObservationIgnored private var draftID: String?
    @ObservationIgnored private var lastKept: MailDraftWrite?
    @ObservationIgnored private var saving: Task<Bool, Never>?
    @ObservationIgnored private var timer: Task<Void, Never>?
    @ObservationIgnored private var asking: Task<Void, Never>?
    /// Sent or thrown away: nothing more is kept after that.
    @ObservationIgnored private var finished = false
    /// A draft opened again: its signature, if it has one, is in its words already.
    @ObservationIgnored private let fromDraft: Bool
    /// Taken out by hand: choosing another From doesn't put one back.
    @ObservationIgnored private var signatureRemoved = false
    @ObservationIgnored private var started: (fields: [String], sender: String, body: String, quote: String, signature: MailSignature?)
    /// Why the last attempt to keep it failed, in the host's words.
    @ObservationIgnored private var notKept: String?

    init(start: Start, accounts: [MailAccount], mail: MailModel) {
        let kind: MailDraftKind
        let preferred: String?
        var answered: MailMessage?
        var subjectGiven: String?
        var draft: MailKeptDraft?
        switch start {
        case .new(let account):
            kind = .new
            preferred = account
        case .answer(let answering, let message, let given):
            kind = answering
            preferred = message.account
            answered = message
            subjectGiven = given
        case .draft(let kept):
            kind = kept.kind
            preferred = kept.account
            draft = kept
        }

        let chosen = accounts.first { $0.id == preferred } ?? accounts[0]
        let replying = kind == .reply || kind == .replyAll
        let asked = draft?.from ?? (replying ? answered.map { MailWriting.replyFrom($0, account: chosen) } : nil)
        let from = MailWriting.sendsFrom(chosen).first { $0.lowercased() == asked?.lowercased() } ?? chosen.address

        let to: String, cc: String, bcc: String, subject: String, body: String, quote: String
        if let draft {
            to = draft.to.joined(separator: ", ")
            cc = draft.cc.joined(separator: ", ")
            bcc = draft.bcc.joined(separator: ", ")
            subject = draft.subject
            body = draft.text
            quote = ""
            keptText = draft.text
            keptHTML = draft.html.isEmpty ? nil : draft.html
            number = draft.kind == .forward ? draft.forward : draft.inReplyTo
            answers = draft.answers
            keptLost = draft.lost
            draftID = draft.id
            passing = (draft.passing ?? []).map { $0 ?? "Attachment" }
            attachments = draft.attachments
            kept = .saved
        } else {
            let ours = MailWriting.ownAddresses(accounts)
            let recipients = replying ? answered.map { MailWriting.answerRecipients($0, ours: ours, everybody: kind == .replyAll) } : nil
            to = recipients?.to.map(MailWriting.written).joined(separator: ", ") ?? ""
            cc = recipients?.cc.map(MailWriting.written).joined(separator: ", ") ?? ""
            bcc = ""
            let prefix = kind == .forward ? "Fwd:" : "Re:"
            subject = answered.map { MailWriting.prefixed(prefix, $0.subject ?? subjectGiven) } ?? ""
            body = ""
            quote = String(MailWriting.start(kind, answering: answered, when: Self.longDate).drop { $0 == "\n" })
            keptText = nil
            keptHTML = nil
            number = answered?.id
            answers = answered?.messageId
            keptLost = false
            passing = kind == .forward ? (answered?.attachments ?? []).map { $0.name ?? "Attachment" } : []
            attachments = []
            kept = .nothing
        }

        self.kind = kind
        self.accounts = accounts
        self.mail = mail
        rebuildsAtStart = mail.rebuilds
        account = chosen.id
        self.from = from
        self.to = to
        self.cc = cc
        self.bcc = bcc
        self.subject = subject
        self.body = body
        self.quote = quote
        quotes = !quote.isEmpty
        fromDraft = draft != nil
        let signature = draft == nil ? Self.signature(kind, account: chosen, from: from) : nil
        self.signature = signature
        showsCopies = !cc.isEmpty || !bcc.isEmpty
        started = ([to, cc, bcc, subject], "\(chosen.id) \(from)", body, quote, signature)
        if draft != nil { lastKept = snapshot() }
    }

    var title: String {
        switch kind {
        case .new: "New Message"
        case .reply: "Reply"
        case .replyAll: "Reply All"
        case .forward: "Forward"
        }
    }

    /// Where the person starts writing: a reply above what it quotes, anything else at who it's to.
    var firstField: Field {
        if !to.isEmpty && kind != .forward { return .body }
        return .to
    }

    /// The addresses it can go from, each account's together.
    var senders: [(account: MailAccount, addresses: [String])] {
        accounts.map { ($0, MailWriting.sendsFrom($0)) }
    }

    func choose(account: String, from address: String) {
        self.account = account
        from = address
        if !fromDraft && !signatureRemoved {
            signature = Self.signature(kind, account: accounts.first { $0.id == account }, from: address)
        }
        changed()
    }

    /// Goes without its signature.
    func removeSignature() {
        signature = nil
        signatureRemoved = true
        changed()
    }

    /// The signature a message from an address starts with: always on a new one, and on a reply or forward unless
    /// it's been turned off for those.
    private static func signature(_ kind: MailDraftKind, account: MailAccount?, from address: String) -> MailSignature? {
        guard let signature = MailWriting.signature(for: account, address: address), kind == .new || signature.replies else { return nil }
        return signature
    }

    /// Named only when it isn't the account's own.
    private var fromAlias: String? {
        accounts.first { $0.id == account }.flatMap { $0.address.lowercased() == from.lowercased() ? nil : from }
    }

    /// The copy's index was rebuilt while this was open, or before a draft of it was opened, and the host hasn't
    /// found what it answers again: the number from before can't be trusted.
    private var lost: Bool {
        kind != .new && (keptLost || mail.rebuilds != rebuildsAtStart)
    }

    /// Whether anything of the person's own has been written: a reply starts with its recipients, subject and
    /// quote, which aren't.
    func anythingWritten() -> Bool {
        [to, cc, bcc, subject] != started.fields || "\(account) \(from)" != started.sender || body != started.body
            || quote != started.quote || signature != started.signature
    }

    /// Whether closing has to ask what to do with it.
    var needsAsking: Bool { draftID != nil || anythingWritten() }

    /// What's said over the tab, which this sheet covers: who another message went to, or that it didn't go.
    var notice: String? { mail.notice }

    /// What to keep and send. A draft opened again: its words, with its own HTML while they haven't changed here,
    /// and otherwise none, so the host sends the words as plain text. Started here: what's written, the signature
    /// and what's quoted, with HTML only when there's a signature, which carries its formatting and pictures.
    private var written: (text: String, html: String) {
        if fromDraft {
            if let keptHTML, body == keptText { return (body, keptHTML) }
            return (body, "")
        }
        return MailWriting.signed(body, signature: signature, quote: quote)
    }

    private func snapshot() -> MailDraftWrite {
        let answering = lost ? nil : number
        let (text, html) = written
        return MailDraftWrite(
            kind: kind, account: account, to: MailWriting.addresses(to), cc: MailWriting.addresses(cc),
            bcc: MailWriting.addresses(bcc), subject: subject.trimmingCharacters(in: .whitespacesAndNewlines), html: html,
            text: text, inReplyTo: kind == .reply || kind == .replyAll ? answering : nil,
            forward: kind == .forward ? answering : nil, answers: answers, attachments: attachments.map(\.id),
            from: fromAlias)
    }

    // MARK: Keeping it as a draft

    /// Something changed: kept a moment after the last change, not at every key.
    func changed() {
        guard !finished else { return }
        timer?.cancel()
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1.5))
            guard !Task.isCancelled else { return }
            await self?.save()
        }
    }

    /// Keeps what's written as a draft, after whatever saving is going on; true once it's kept, or there was
    /// nothing to keep. `always` keeps it even with nothing of the person's own in it, as sending does.
    @discardableResult
    func save(always: Bool = false) async -> Bool {
        timer?.cancel()
        let before = saving
        let run = Task { [weak self] () -> Bool in
            _ = await before?.value
            guard let self else { return true }
            return await self.keep(always: always)
        }
        saving = run
        return await run.value
    }

    /// It has a Message-ID, which is how the host finds the message again after the copy's index is rebuilt.
    private var namedByMessageID: Bool {
        if let answers { return !answers.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        return false
    }

    private func keep(always: Bool) async -> Bool {
        if finished { return true }
        // Nothing of the person's own yet, and nothing kept before: no draft for it. Kept all the same when the
        // message it answers was renumbered, so the host can find that message by its Message-ID.
        if !always && draftID == nil && !anythingWritten() && !(lost && namedByMessageID) { return true }
        let write = snapshot()
        if write == lastKept { return true }
        kept = .saving
        do {
            let isNew = draftID == nil
            let draft = try await mail.ask { [draftID] in try await $0.saveMailDraft(write, as: draftID) }
            draftID = draft.id
            lastKept = write
            // Lost here, found by the host: it's named by its number again, and joins its conversation.
            let again = kind == .forward ? draft.forward : kind == .new ? nil : draft.inReplyTo
            if draft.lost {
                keptLost = true
            } else if lost, let again {
                number = again
                keptLost = false
                rebuildsAtStart = mail.rebuilds
            }
            kept = .saved
            // Kept to be sent: Drafts is read again once the send has an answer.
            if isNew && !always { await mail.loadDrafts() }
            return true
        } catch {
            kept = .failed
            notKept = MailModel.words(error)
            return false
        }
    }

    /// Closed with nothing of the person's own in it: nothing to keep, and nothing more to do.
    func letGo() {
        finished = true
        timer?.cancel()
        stopSuggesting()
    }

    /// Keeps it as a draft, to close: false, saying why, when it couldn't be kept.
    func keepAndClose() async -> Bool {
        busy = true
        defer { busy = false }
        guard await save() else {
            failure = "Couldn’t save this draft. Try again, or tap Delete Draft to throw it away."
            return false
        }
        finished = true
        asking?.cancel()
        if draftID != nil {
            mail.notice = "Saved to Drafts."
            await mail.loadDrafts()
        }
        return true
    }

    /// Throws it away, and the draft it was kept as: false, saying why, when that couldn't be done.
    func discard() async -> Bool {
        finished = true
        timer?.cancel()
        asking?.cancel()
        busy = true
        defer { busy = false }
        _ = await saving?.value
        guard let draftID else { return true }
        do {
            try await mail.ask { try await $0.deleteMailDraft(draftID) }
        } catch UncloudError.refused(status: 404, _) {
            // Already gone is what was wanted.
        } catch is CancellationError {
            // Not thrown away. It's still being written, and what's written is kept.
            finished = false
            changed()
            return false
        } catch {
            finished = false
            failure = MailModel.words(error)
            return false
        }
        mail.notice = "Draft deleted."
        await mail.loadDrafts()
        return true
    }

    // MARK: Sending

    func send(answered: Set<Question> = []) async -> Sending {
        // Taken at once, before anything is waited for: a second tap while a save finishes finds it taken, and the
        // message goes once. Once it's gone, or thrown away, there's nothing more to send.
        guard !busy, !finished else { return .stayed }
        busy = true
        let outcome = await sendOnce(answered: answered)
        busy = false
        return outcome
    }

    private func sendOnce(answered: Set<Question>) async -> Sending {
        failure = nil
        // A save on its way may find the message this answers again: waited for before deciding it's lost.
        _ = await saving?.value
        // Nothing in flight, and the number still can't be trusted. Keeping it now asks the host to find the
        // message by its Message-ID (or, for a draft, by where it's kept). Only once it can't is a reply asked
        // about, or a forward refused.
        if lost && (namedByMessageID || draftID != nil) {
            guard await save() else {
                failure = notKept ?? "Couldn’t check which message this is for. Try again."
                return .stayed
            }
        }
        if kind == .forward && lost {
            failure = "Uncloud re-synced your mail while you were writing and can’t find the message you’re forwarding. Copy what you’ve written, close this, and forward the message again."
            return .stayed
        }
        if (kind == .reply || kind == .replyAll) && lost && !answered.contains(.lostReply) { return .asking(.lostReply) }
        let write = snapshot()
        if write.to.isEmpty && write.cc.isEmpty && write.bcc.isEmpty {
            failure = "Add someone to send it to."
            return .stayed
        }
        if write.subject.isEmpty && !answered.contains(.noSubject) { return .asking(.noSubject) }

        // Kept as it goes, even with nothing of the person's own in it, so a send that can't go opens again as it was,
        // or waits in Drafts; and so what goes is what the host has. Then nothing more is kept here.
        guard await save(always: true), let draftID else {
            failure = notKept ?? "Couldn’t send that message."
            return .stayed
        }
        finished = true
        timer?.cancel()
        stopSuggesting()
        let goes = lastKept ?? write
        mail.send(MailOutgoing(
            account: goes.account, to: goes.to, cc: goes.cc, bcc: goes.bcc, subject: goes.subject, text: goes.text,
            html: goes.html, inReplyTo: goes.inReplyTo, forward: goes.forward, attachments: goes.attachments,
            from: goes.from, draft: draftID))
        return .handedOver
    }

    // MARK: People to offer

    /// Offers people for the address being typed in a field, a moment after typing stops.
    /// The address people were last offered for.
    @ObservationIgnored private var askedAbout: String?

    /// Offers people for the address being typed in a field where the caret is (the end, if it isn't known), a
    /// moment after typing stops.
    func suggest(for field: Field?, at caret: String.Index? = nil) {
        asking?.cancel()
        guard let field, field == .to || field == .cc || field == .bcc, !finished else {
            stopSuggesting()
            return
        }
        let word = MailWriting.typing(value(of: field), at: Self.place(caret, in: value(of: field))).text
        guard !word.isEmpty else {
            stopSuggesting()
            return
        }
        let already = Set(MailWriting.addresses([to, cc, bcc].joined(separator: ", ")).map(Self.bare))
        asking = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(150))
            guard !Task.isCancelled, let self else { return }
            let people = (try? await mail.ask { try await $0.mailPeople(matching: word) }) ?? []
            guard !Task.isCancelled else { return }
            askedAbout = word
            suggestions = people.filter { !already.contains($0.address.lowercased()) }
            suggestingFor = suggestions.isEmpty ? nil : field
        }
    }

    /// Puts somebody in place of the address being typed where the caret is, with a comma after them for the next,
    /// and gives back where the caret goes. Nothing, when the caret has since moved to another address: the people
    /// offered were for the one it was in, and taking somebody then would replace the other.
    func take(_ person: MailPerson, for field: Field, at caret: String.Index? = nil) -> String.Index? {
        let typed = value(of: field)
        let place = Self.place(caret, in: typed)
        defer { stopSuggesting() }
        guard MailWriting.typing(typed, at: place).text == askedAbout else { return nil }
        let taken = MailWriting.taking(person, into: typed, at: place)
        switch field {
        case .to: to = taken.text
        case .cc: cc = taken.text
        case .bcc: bcc = taken.text
        default: return nil
        }
        return taken.caret
    }

    private func stopSuggesting() {
        asking?.cancel()
        askedAbout = nil
        suggestions = []
        suggestingFor = nil
    }

    /// A caret from the field, as a place in what's typed now; the end, if it isn't one any more.
    private static func place(_ caret: String.Index?, in text: String) -> String.Index {
        guard let caret, caret <= text.endIndex, let place = String.Index(caret, within: text) else { return text.endIndex }
        return place
    }

    private func value(of field: Field) -> String {
        switch field {
        case .to: to
        case .cc: cc
        case .bcc: bcc
        case .subject: subject
        case .body: body
        case .quote: quote
        }
    }

    /// An address as it's written, without the name: what's in the angle brackets, if there are any.
    private static func bare(_ written: String) -> String {
        guard let open = written.lastIndex(of: "<"), let close = written.lastIndex(of: ">"), open < close else {
            return written.lowercased()
        }
        return String(written[written.index(after: open)..<close]).lowercased()
    }

    /// A date written out in full, as a reply or forward says when the message was sent.
    static func longDate(_ date: Date) -> String {
        date.formatted(.dateTime.weekday(.abbreviated).day().month(.abbreviated).year().hour().minute())
    }
}
