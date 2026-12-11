import SwiftUI
import UncloudKit

/// The sheet a message is written in: To, Cc, Bcc and From, the subject, and what it says, in plain text.
/// People from the person's own mail are offered as an address is typed. Cancel asks whether to keep it as
/// a draft or throw it away; until then it's kept as it's written.
struct ComposeView: View {
    @Bindable var compose: Compose
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var scenePhase
    @FocusState private var focus: Compose.Field?
    @State private var selection: TextSelection?
    /// Where the caret is in To, Cc and Bcc, so people are offered for the address it's in.
    @State private var carets: [Compose.Field: TextSelection] = [:]
    @State private var closing = false
    @State private var question: Compose.Question?
    @State private var answered: Set<Compose.Question> = []
    /// What's said over the tab while this is open, said here too.
    @State private var said: String?

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    addresses("To:", text: $compose.to, field: .to)
                    if compose.showsCopies {
                        addresses("Cc:", text: $compose.cc, field: .cc)
                        addresses("Bcc:", text: $compose.bcc, field: .bcc)
                        fromRow
                    } else {
                        Button {
                            compose.showsCopies = true
                            focus = .cc
                        } label: {
                            row("Cc/Bcc, From:") {
                                Text(compose.from)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                            }
                        }
                        .buttonStyle(.plain)
                    }
                    row("Subject:") {
                        TextField("", text: $compose.subject)
                            .focused($focus, equals: .subject)
                            .submitLabel(.next)
                            .onSubmit { focus = .body }
                    }
                    TextField("", text: $compose.body, selection: $selection, axis: .vertical)
                        .focused($focus, equals: .body)
                        .lineLimit(compose.quotes || compose.signature != nil ? 4... : 12...)
                        .padding()
                        .accessibilityLabel("Message")
                    if let signature = compose.signature {
                        SignatureBlock(signature: signature) { compose.removeSignature() }
                            .padding(.horizontal)
                    }
                    if compose.quotes {
                        TextField("", text: $compose.quote, axis: .vertical)
                            .focused($focus, equals: .quote)
                            .foregroundStyle(.secondary)
                            .padding()
                            .accessibilityLabel("Quoted")
                    }
                    passing
                }
            }
            .scrollDismissesKeyboard(.interactively)
            .navigationTitle(compose.title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { cancel() }
                        .disabled(compose.busy)
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button {
                        Task { await send() }
                    } label: {
                        Label("Send", systemImage: "arrow.up")
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(compose.busy)
                }
            }
            .safeAreaInset(edge: .bottom) { foot }
            .confirmationDialog("Keep this message?", isPresented: $closing, titleVisibility: .hidden) {
                Button("Delete Draft", role: .destructive) {
                    Task { if await compose.discard() { dismiss() } }
                }
                Button("Save Draft") {
                    Task { if await compose.keepAndClose() { dismiss() } }
                }
            }
            .alert(questionTitle, isPresented: asking, presenting: question) { question in
                Button(question == .noSubject ? "Send" : "Send Anyway") {
                    answered.insert(question)
                    Task { await send() }
                }
                Button("Cancel", role: .cancel) {}
            } message: { question in
                if question == .lostReply {
                    Text("Uncloud re-synced your mail while you were writing, so this reply can’t be added to its conversation. It will be sent as a new message.")
                }
            }
            .alert("Can’t Do That", isPresented: $compose.showingFailure, presenting: compose.failure) { _ in
                Button("OK", role: .cancel) {}
            } message: { failure in
                Text(failure)
            }
        }
        // Swiping it away would lose what's written: Cancel says what happens to it.
        .interactiveDismissDisabled(compose.needsAsking || compose.busy)
        .onAppear {
            focus = compose.firstField
            // A reply is written above what it quotes.
            if compose.firstField == .body { selection = TextSelection(insertionPoint: compose.body.startIndex) }
        }
        .onChange(of: compose.to) { written(.to) }
        .onChange(of: compose.cc) { written(.cc) }
        .onChange(of: compose.bcc) { written(.bcc) }
        .onChange(of: compose.subject) { compose.changed() }
        .onChange(of: compose.body) { compose.changed() }
        .onChange(of: compose.quote) { compose.changed() }
        .onChange(of: focus) { compose.suggest(for: focus, at: focus.flatMap(place)) }
        .onChange(of: compose.notice) { _, notice in if let notice { said = notice } }
        .onChange(of: carets) {
            if let focus, focus != .subject, focus != .body, focus != .quote { compose.suggest(for: focus, at: place(focus)) }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase != .active { Task { await compose.save() } }
        }
    }

    private func written(_ field: Compose.Field) {
        compose.changed()
        if focus == field { compose.suggest(for: field, at: place(field)) }
    }

    private func caret(_ field: Compose.Field) -> Binding<TextSelection?> {
        Binding(get: { carets[field] }, set: { carets[field] = $0 })
    }

    /// Where the caret is in an address field, if the field has said.
    private func place(_ field: Compose.Field) -> String.Index? {
        guard case .selection(let range) = carets[field]?.indices else { return nil }
        return range.upperBound
    }

    // MARK: Rows

    private func row<Content: View>(_ label: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(spacing: 0) {
            // By their tops: an empty field has no line of text for the label to sit on.
            HStack(alignment: .top, spacing: 6) {
                Text(label)
                    .foregroundStyle(.secondary)
                content()
            }
            .padding(.horizontal)
            .padding(.vertical, 11)
            Divider()
                .padding(.leading)
        }
    }

    private func addresses(_ label: String, text: Binding<String>, field: Compose.Field) -> some View {
        VStack(spacing: 0) {
            row(label) {
                TextField("", text: text, selection: caret(field), axis: .vertical)
                    .lineLimit(1...4)
                    .focused($focus, equals: field)
                    .keyboardType(.emailAddress)
                    .textContentType(.emailAddress)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .accessibilityLabel(String(label.dropLast()))
            }
            if compose.suggestingFor == field && focus == field {
                ForEach(compose.suggestions, id: \.address) { person in
                    Button {
                        if let next = compose.take(person, for: field, at: place(field)) {
                            carets[field] = TextSelection(insertionPoint: next)
                        }
                    } label: {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(person.shown)
                            if person.name?.isEmpty == false {
                                Text(person.address)
                                    .font(.subheadline)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal)
                        .padding(.vertical, 8)
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    Divider()
                        .padding(.leading)
                }
            }
        }
    }

    @ViewBuilder
    private var fromRow: some View {
        let senders = compose.senders
        row("From:") {
            if senders.count == 1 && senders[0].addresses.count == 1 {
                Text(compose.from)
                    .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                Menu {
                    ForEach(senders, id: \.account.id) { sender in
                        Section(senders.count > 1 ? sender.account.address : "") {
                            ForEach(sender.addresses, id: \.self) { address in
                                Button {
                                    compose.choose(account: sender.account.id, from: address)
                                } label: {
                                    if address == compose.from && sender.account.id == compose.account {
                                        Label(address, systemImage: "checkmark")
                                    } else {
                                        Text(address)
                                    }
                                }
                            }
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(compose.from)
                            .lineLimit(1)
                        Image(systemName: "chevron.up.chevron.down")
                            .font(.caption)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .accessibilityLabel("From \(compose.from)")
            }
        }
    }

    /// What a forward passes on, and what a draft from the web app was kept with: they go as they are.
    @ViewBuilder
    private var passing: some View {
        let names = compose.passing + compose.attachments.map(\.name)
        if !names.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                Text("Attachments")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                ForEach(Array(names.enumerated()), id: \.offset) { _, name in
                    Label(name, systemImage: "paperclip")
                        .font(.subheadline)
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
            }
            .padding()
        }
    }

    /// What's said over the tab, which this covers, above whether it's kept.
    private var foot: some View {
        VStack(spacing: 8) {
            if let said {
                Notice(words: said) { self.said = nil }
            }
            status
        }
    }

    @ViewBuilder
    private var status: some View {
        let words: String? = switch compose.kept {
        case .nothing: nil
        case .saving: "Saving…"
        case .saved: "Saved to Drafts"
        case .failed: "Couldn’t save the draft"
        }
        if let words {
            Text(words)
                .font(.footnote)
                .foregroundStyle(compose.kept == .failed ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
                .background(.bar)
        }
    }

    // MARK: Closing and sending

    private func cancel() {
        guard compose.needsAsking else {
            compose.letGo()
            dismiss()
            return
        }
        focus = nil
        closing = true
    }

    private func send() async {
        switch await compose.send(answered: answered) {
        case .handedOver:
            // Closed by the mail model, which sends it.
            break
        case .asking(let asked):
            question = asked
        case .stayed:
            break
        }
    }

    private var asking: Binding<Bool> {
        Binding(get: { question != nil }, set: { if !$0 { question = nil } })
    }

    private var questionTitle: String {
        switch question {
        case .lostReply: "Send It as a New Message?"
        case .noSubject: "Send Without a Subject?"
        case nil: ""
        }
    }
}
