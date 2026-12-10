import PhotosUI
import SwiftUI
import UncloudKit

/// One mail account, from Settings: how far its copy has got, the signature for each address it sends as
/// (docs/mail.md, Signatures), and when its mail leaves the provider.
struct MailAccountView: View {
    let id: String
    @Environment(MailModel.self) private var mail: MailModel?
    @Environment(\.dismiss) private var dismiss

    private var account: MailAccount? { mail?.accounts?.first { $0.id == id } }

    var body: some View {
        Form {
            if mail == nil {
                Text("Mail is turned off.")
            } else if let account {
                Section {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(account.providerName)
                        Text(Self.copyState(account.copy))
                            .font(.caption)
                            .foregroundStyle(account.copy.state == "failed" ? AnyShapeStyle(.red) : AnyShapeStyle(.secondary))
                        if let only = MailRemoval.onlyInUncloudWords(account.copy.onlyInUncloud) {
                            Text(only)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .accessibilityElement(children: .combine)
                }
                Section("Signatures") {
                    ForEach([account.address] + account.aliases.map(\.address), id: \.self) { address in
                        NavigationLink {
                            MailSignatureView(accountID: account.id, address: address)
                        } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(address)
                                Text(Self.summary(account, address))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                            }
                            .accessibilityElement(children: .combine)
                        }
                    }
                }
                Section {
                    NavigationLink {
                        MailRemovalView(account: account)
                    } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Remove from \(account.serviceName) after it’s copied")
                            Text(account.removal.choiceWords)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        .accessibilityElement(children: .combine)
                    }
                }
            }
        }
        .readableWidth()
        .navigationTitle(account?.address ?? "")
        .navigationBarTitleDisplayMode(.inline)
        // Mail turned off under People while this page is open: back to Settings, rather than a page
        // that no longer has the accounts it reads.
        .onChange(of: mail == nil) { _, off in
            if off { dismiss() }
        }
    }

    /// What an account's copy is doing, in the web app's words.
    static func copyState(_ copy: MailAccount.Copy) -> String {
        let count = { (value: Int64) in value.formatted() }
        switch copy.state {
        case "starting": return "Starting…"
        case "reading": return copy.messages > 0 ? "Reading folders: \(count(copy.messages)) messages so far" : "Reading folders…"
        case "downloading": return "Copying: \(count(copy.downloaded)) of \(count(copy.messages)) messages"
        case "current": return "Up to date: \(count(copy.messages)) messages"
        case "paused": return copy.problem ?? "Paused for now"
        case "failed": return copy.problem ?? "Something went wrong. Uncloud will try again."
        default: return "Stopped"
        }
    }

    /// An address's signature in a few words: its first line, or that it has none or uses the account's.
    static func summary(_ account: MailAccount, _ address: String) -> String {
        let own = address.lowercased() == account.address.lowercased()
        let alias = account.aliases.first { $0.address.lowercased() == address.lowercased() }
        guard let signature = own ? account.signature : alias?.signature else { return own ? "None" : "Same as account" }
        if signature.isEmpty { return "None" }
        return signature.text.split(separator: "\n").first.map(String.init) ?? "Picture"
    }
}

/// One address's signature: its words, plain here (left as they were, they keep their bold and links from the web
/// app), its pictures, from Photos, and whether replies and forwards get it. An alias can use its account's instead.
struct MailSignatureView: View {
    let accountID: String
    let address: String
    @Environment(MailModel.self) private var mail: MailModel?
    @Environment(\.dismiss) private var dismiss
    @State private var same = false
    @State private var words = ""
    @State private var pictures: [MailSignature.Picture] = []
    @State private var replies = true
    @State private var photo: PhotosPickerItem?
    @State private var adding = false
    @State private var busy = false
    @State private var failure: String?
    /// As it was opened, to tell whether anything has changed.
    @State private var opened: Choice?

    private struct Choice: Equatable {
        var same: Bool
        var words: String
        var pictures: [MailSignature.Picture]
        var replies: Bool
    }

    private var account: MailAccount? { mail?.accounts?.first { $0.id == accountID } }
    private var isAlias: Bool { account.map { $0.address.lowercased() != address.lowercased() } ?? false }
    private var choice: Choice { Choice(same: same, words: words, pictures: pictures, replies: replies) }

    var body: some View {
        Form {
            if mail == nil {
                Text("Mail is turned off.")
            } else {
                if isAlias, let account {
                    Section {
                        Toggle("Same as \(account.address)", isOn: $same)
                    }
                }
                if !same {
                    Section {
                        TextEditor(text: $words)
                            .frame(minHeight: 110)
                            .accessibilityLabel("Signature")
                    }
                    Section("Pictures") {
                        ForEach($pictures) { $picture in
                            VStack(alignment: .leading, spacing: 10) {
                                SignaturePicture(picture: picture)
                                TextField("Description", text: $picture.alt)
                                    .textInputAutocapitalization(.sentences)
                                Picker("Size", selection: $picture.width) {
                                    ForEach(MailWriting.pictureWidths, id: \.width) { size in
                                        Text(size.name).tag(size.width)
                                    }
                                }
                                .pickerStyle(.segmented)
                            }
                            .padding(.vertical, 4)
                            .swipeActions {
                                Button("Remove", role: .destructive) { pictures.removeAll { $0.id == picture.id } }
                            }
                        }
                        if pictures.count < 5 {
                            PhotosPicker(selection: $photo, matching: .images) {
                                if adding {
                                    ProgressView()
                                } else {
                                    Label("Add Picture", systemImage: "photo")
                                }
                            }
                            .disabled(adding)
                        }
                    }
                    Section {
                        Toggle("Replies and Forwards", isOn: $replies)
                    }
                }
            }
        }
        .readableWidth()
        .navigationTitle("Signature")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                Button("Save") { Task { await save() } }
                    .disabled(busy || adding || choice == opened)
            }
        }
        .onAppear(perform: open)
        .onChange(of: mail == nil) { _, off in
            if off { dismiss() }
        }
        .onChange(of: photo) { _, item in
            guard let item else { return }
            photo = nil
            Task { await add(item) }
        }
        .alert("Can’t Do That", isPresented: Binding(get: { failure != nil }, set: { if !$0 { failure = nil } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(failure ?? "")
        }
    }

    /// Starts from the address's own signature, or for an alias using its account's, from that.
    private func open() {
        guard opened == nil, let account else { return }
        let alias = account.aliases.first { $0.address.lowercased() == address.lowercased() }
        same = isAlias && alias?.signature == nil
        let start = (isAlias ? alias?.signature : nil) ?? account.signature
        words = start?.text ?? ""
        pictures = start?.pictures ?? []
        replies = start?.replies ?? true
        opened = choice
    }

    private func add(_ item: PhotosPickerItem) async {
        adding = true
        defer { adding = false }
        guard let mail else { return }
        do {
            guard let data = try await item.loadTransferable(type: Data.self), let image = UIImage(data: data) else {
                failure = "Couldn’t read that picture."
                return
            }
            let (bytes, type) = Self.prepared(image, from: data)
            let upload = try await mail.ask { try await $0.uploadMailPicture(bytes, type: type) }
            pictures.append(MailSignature.Picture(id: upload.id, width: 200, alt: ""))
        } catch is CancellationError {
        } catch {
            failure = MailModel.words(error)
        }
    }

    private func save() async {
        guard let mail else { return }
        busy = true
        defer { busy = false }
        let (account, address, choice) = (accountID, address, choice)
        do {
            if isAlias && choice.same {
                _ = try await mail.ask { try await $0.removeMailSignature(account: account, address: address) }
            } else {
                _ = try await mail.ask {
                    try await $0.setMailSignature(account: account, address: address, text: choice.words,
                                                  pictures: choice.pictures, replies: choice.replies)
                }
            }
            await mail.loadAccounts()
            dismiss()
        } catch is CancellationError {
        } catch {
            failure = MailModel.words(error)
        }
    }

    /// A picture as it's kept, as the web app keeps one: as it is when it's a PNG, JPEG or GIF no wider than twice
    /// what a signature shows (a GIF whatever its width, so it keeps its moving); otherwise drawn again at that
    /// width, as a PNG when it may be see-through and a JPEG when it can't be.
    static func prepared(_ image: UIImage, from data: Data) -> (Data, String) {
        let pixels = CGSize(width: image.size.width * image.scale, height: image.size.height * image.scale)
        let type: String? = switch Array(data.prefix(4)) {
        case [0x89, 0x50, 0x4E, 0x47]: "image/png"
        case [0x47, 0x49, 0x46, 0x38]: "image/gif"
        case let start where start.count >= 3 && start[0] == 0xFF && start[1] == 0xD8 && start[2] == 0xFF: "image/jpeg"
        default: nil
        }
        if let type, pixels.width <= 600 || type == "image/gif" { return (data, type) }
        let scale = min(1, 600 / max(pixels.width, 1))
        let size = CGSize(width: (pixels.width * scale).rounded(), height: (pixels.height * scale).rounded())
        let clear: Bool = switch image.cgImage?.alphaInfo {
        case .first, .last, .premultipliedFirst, .premultipliedLast: true
        default: false
        }
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        format.opaque = !clear
        let drawn = UIGraphicsImageRenderer(size: size, format: format).image { _ in image.draw(in: CGRect(origin: .zero, size: size)) }
        if clear, let png = drawn.pngData() { return (png, "image/png") }
        return (drawn.jpegData(compressionQuality: 0.85) ?? Data(), "image/jpeg")
    }
}

/// A message's signature, below what's written: as it's set, with its pictures. It goes as it is, or not at all.
struct SignatureBlock: View {
    let signature: MailSignature
    let onRemove: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text("Signature")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                Spacer()
                Button("Remove", action: onRemove)
                    .font(.footnote)
                    .accessibilityLabel("Remove Signature")
            }
            if !signature.text.isEmpty {
                Text(signature.text)
            }
            ForEach(signature.pictures) { picture in
                SignaturePicture(picture: picture)
            }
        }
        .padding(.top, 10)
        .overlay(alignment: .top) {
            Line()
                .stroke(style: StrokeStyle(lineWidth: 1, dash: [4, 3]))
                .foregroundStyle(.separator)
                .frame(height: 1)
        }
    }

    private struct Line: Shape {
        func path(in rect: CGRect) -> Path {
            Path { $0.move(to: CGPoint(x: rect.minX, y: rect.midY)); $0.addLine(to: CGPoint(x: rect.maxX, y: rect.midY)) }
        }
    }
}

/// A signature's picture, from the host, as wide as it's set to be shown.
struct SignaturePicture: View {
    let picture: MailSignature.Picture
    @Environment(MailModel.self) private var mail: MailModel?
    @State private var image: UIImage?

    var body: some View {
        Group {
            if let image {
                Image(uiImage: image)
                    .resizable()
                    .scaledToFit()
                    .frame(maxWidth: CGFloat(picture.width), alignment: .leading)
            } else {
                Color.clear.frame(width: CGFloat(picture.width), height: 24)
            }
        }
        .accessibilityLabel(picture.alt.isEmpty ? "Picture" : picture.alt)
        .task(id: picture.id) {
            guard let mail else { return }
            image = await Self.load(picture.id, mail: mail)
        }
    }

    /// Pictures already fetched, by id: a picture kept on the host never changes.
    private static var kept: [String: UIImage] = [:]

    private static func load(_ id: String, mail: MailModel) async -> UIImage? {
        if let image = kept[id] { return image }
        guard let data = try? await mail.ask({ try await $0.mailPictureData(id) }), let image = UIImage(data: data) else { return nil }
        kept[id] = image
        return image
    }
}
