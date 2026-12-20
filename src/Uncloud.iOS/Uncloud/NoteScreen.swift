import PhotosUI
import SwiftUI
import UIKit
import UncloudKit
import UniformTypeIdentifiers

/// A note as the navigation stack holds it: one there is, or a new one in a notebook or in none; or a web page that somebody
/// shares among files, which a link in one leads to.
enum NoteRoute: Hashable {
    case note(String)
    case page(String)
    case new(String?)
}

/// An open note: the page itself, sharing and the rest above it, and the bar to write with over the keyboard.
struct NoteScreen: View {
    let route: NoteRoute
    /// Opens another note or page that a link in this one leads to.
    let onOpen: (NoteRoute) -> Void
    @Environment(NotesModel.self) private var notes
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL
    @State private var id = UUID()
    @State private var busy = false
    @State private var confirmingDelete = false
    @State private var moving = false
    @State private var sharing: Shareable?
    @State private var photos: [PhotosPickerItem] = []

    var body: some View {
        @Bindable var editor = notes.editor
        // The editor may be on another note's screen, over this one.
        let mine = editor.holder == id
        let state = mine ? editor.state : nil
        NoteWebHost(view: editor.view)
            .ignoresSafeArea()
            .opacity(state?.ready == true ? 1 : 0)
            .overlay { if mine { placeholder(state) } }
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { toolbar(state) }
            .toolbar(.hidden, for: .tabBar)
            .onAppear {
                editor.follow = follow
                editor.show(route, on: id)
                // It's newly shared no more, in Files.
                if case .page(let path) = route { model.see(path) }
            }
            .onDisappear { editor.leave(id) }
            .sheet(item: mine ? $editor.picking : .constant(nil)) { picking in
                WhenSheet(when: picking.when, plans: notes.todos.plans, turns: notes.todos.turns) { chosen, _ in editor.setWhen(chosen) }
            }
            .sheet(isPresented: $moving) {
                MoveNoteSheet(books: notes.books?.notebooks ?? []) { notebook in act { await notes.move(to: notebook) } }
            }
            .sheet(item: $sharing) { ShareSheet(what: $0) }
            // One that's newly shared has been looked at once it's here.
            .onChange(of: state?.ready == true ? state?.path.flatMap { notes.about($0)?.isNew == true ? $0 : nil } : nil, initial: true) { _, path in
                if let path { notes.see(path) }
            }
            .photosPicker(isPresented: adding(.library), selection: $photos, matching: .images, preferredItemEncoding: .current)
            .onChange(of: photos) { _, picked in
                guard !picked.isEmpty else { return }
                photos = []
                Task { await add(picked, to: editor) }
            }
            .fullScreenCover(isPresented: adding(.camera)) {
                CameraView { photo in
                    Task {
                        if let photo, await editor.add([photo], on: id) { return }
                        notes.failure = String(localized: "The photo couldn’t be added to your note. Try taking it again.")
                    }
                }
                    .ignoresSafeArea()
            }
            .fileImporter(isPresented: adding(.files), allowedContentTypes: [.item], allowsMultipleSelection: true) { result in
                guard case .success(let urls) = result, !urls.isEmpty else { return }
                Task { await add(urls, to: editor) }
            }
    }

    private var isAmongFiles: Bool { if case .page = route { true } else { false } }

    @ViewBuilder
    private func placeholder(_ state: NoteState?) -> some View {
        if let failure = state?.failure {
            ContentUnavailableView {
                Label("Can’t Open This Note", systemImage: "exclamationmark.triangle")
            } description: {
                Text(failure)
            } actions: {
                Button("Try Again") { notes.editor.tryAgain() }
            }
        } else if state?.ready != true {
            ProgressView()
        }
    }

    @ToolbarContentBuilder
    private func toolbar(_ state: NoteState?) -> some ToolbarContent {
        // A page among files is only to read here: what can be done with a file is in Files.
        if !isAmongFiles, let state, state.ready {
            if state.editable, !state.editing {
                ToolbarItem(placement: .topBarTrailing) { Button("Edit") { notes.editor.edit() } }
            }
            if let path = state.path, path.hasPrefix(".shared/") {
                theirs(path, state)
            // A note that isn't made yet has nothing to share or move.
            } else if let path = state.path {
                ToolbarItemGroup(placement: .topBarTrailing) {
                    if notes.todos.plans, state.page != "other" {
                        Button("Favorite", systemImage: state.favorite ? "star.fill" : "star") {
                            Task { await notes.favorite(path, !state.favorite) }
                        }
                        .tint(state.favorite ? .favorite : .primary)
                        .accessibilityAddTraits(state.favorite ? .isSelected : [])
                    }
                    Button("Share", systemImage: "square.and.arrow.up", action: share)
                    Menu("More", systemImage: "ellipsis") {
                        Button("Move to…", systemImage: "folder") { moving = true }
                        Button("Delete", systemImage: "trash", role: .destructive) { confirmingDelete = true }
                    }
                    .confirmationDialog("Delete this note?", isPresented: $confirmingDelete, titleVisibility: .visible) {
                        Button("Delete", role: .destructive) { letGo(notes.delete) }
                    }
                }
            }
        }
    }

    /// Over somebody else's note: whose it is, a star, and the way to be rid of it.
    @ToolbarContentBuilder
    private func theirs(_ path: String, _ state: NoteState) -> some ToolbarContent {
        let note = notes.about(path)
        if let owner = note?.owner {
            ToolbarItem(placement: .principal) {
                HStack(spacing: 8) {
                    Face(person: owner, size: 26)
                    VStack(alignment: .leading, spacing: 0) {
                        Text(owner.name).font(.headline)
                        if note?.access == SharedLink.Access.view.rawValue { Text("View only").font(.caption).foregroundStyle(.secondary) }
                    }
                }
                .accessibilityElement(children: .combine)
            }
        }
        ToolbarItemGroup(placement: .topBarTrailing) {
            Button("Favorite", systemImage: state.favorite ? "star.fill" : "star") {
                Task { await notes.favorite(path, !state.favorite) }
            }
            .tint(state.favorite ? .favorite : .primary)
            .accessibilityAddTraits(state.favorite ? .isSelected : [])
            if note?.leaves == true {
                Menu("More", systemImage: "ellipsis") {
                    Button("Remove from Shared with Me", systemImage: "minus.circle", role: .destructive) { letGo(notes.leave) }
                }
            }
        }
    }

    private func adding(_ from: NoteEditor.Adding) -> Binding<Bool> {
        Binding(get: { notes.editor.adding == from && notes.editor.holder == id }, set: { if !$0, notes.editor.adding == from { notes.editor.adding = nil } })
    }

    private func add(_ picked: [PhotosPickerItem], to editor: NoteEditor) async {
        var files: [URL] = []
        for item in picked {
            if let picture = try? await item.loadTransferable(type: PickedPicture.self) { files.append(picture.file) }
        }
        let added = await editor.add(files, on: id)
        if !added || files.count < picked.count {
            notes.failure = String(localized: "A picture couldn’t be added to your note. Try choosing it again.")
        }
    }

    private func add(_ chosen: [URL], to editor: NoteEditor) async {
        // Copied from wherever they are, which may have to be fetched first, and is only this app's to read for now.
        let files = await Task.detached { () -> [URL] in
            var copies: [URL] = []
            for url in chosen {
                let allowed = url.startAccessingSecurityScopedResource()
                defer { if allowed { url.stopAccessingSecurityScopedResource() } }
                var refused: NSError?
                NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &refused) { readable in
                    guard let copy = try? NoteParts.place(for: url.lastPathComponent), (try? FileManager.default.copyItem(at: readable, to: copy)) != nil else { return }
                    copies.append(copy)
                }
            }
            return copies
        }.value
        let added = await editor.add(files, on: id)
        if !added || files.count < chosen.count {
            notes.failure = String(localized: "A file couldn’t be added to your note. Try choosing it again.")
        }
    }

    private func follow(_ target: NoteEditor.Target) {
        switch target {
        case .web(let url): openURL(url)
        case .file(let path) where path.lowercased().hasSuffix(".html") || path.lowercased().hasSuffix(".htm"): onOpen(.note(path))
        case .page(let path): onOpen(.page(path))
        case .file(let path): Task { await model.open(fileAt: path) }
        case .theirs(let path, let from?): model.open(theirs: path, from: from)
        case .shown(let path, isFolder: true): model.folderAsked = path
        case .shown(let path, isFolder: false): Task { await model.open(fileAt: path) }
        case .theirs: notes.failure = String(localized: "Only editors can download this file.")
        }
    }

    // MARK: What's done to it

    /// Does something to the note that lets go of it, and opens it again wherever it is then.
    private func act(_ work: @escaping () async -> String?) {
        guard !busy else { return }
        busy = true
        Task {
            if let now = await work() { notes.editor.open(now, on: id) }
            busy = false
        }
    }

    private func share() {
        let title = notes.editor.state?.title ?? ""
        act {
            let now = await notes.ready()
            if let now { sharing = Shareable(path: now, title: title, kind: .note) }
            return now
        }
    }

    /// Does away with it, one way or the other, and goes back to the list.
    private func letGo(_ work: @escaping (String, String) async -> Bool) {
        let editor = notes.editor
        guard !busy, editor.holder == id, let path = editor.state?.path, let key = editor.state?.key else { return }
        busy = true
        Task {
            defer { busy = false }
            let gone = await work(path, key)
            guard editor.holder == id else { return }
            // It can have been named for its title on the way, and is wherever it is by now.
            if gone { dismiss() } else { editor.show(route, on: id) }
        }
    }
}

/// The one editor, on whichever screen is showing it.
private struct NoteWebHost: UIViewRepresentable {
    let view: NoteWebView

    func makeUIView(context: Context) -> Holder { Holder(view) }
    func updateUIView(_ holder: Holder, context: Context) {}

    final class Holder: UIView {
        private let view: NoteWebView

        init(_ view: NoteWebView) {
            self.view = view
            super.init(frame: .zero)
        }

        @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

        /// Taken as this comes onto the screen, from a screen it's been on before.
        override func didMoveToWindow() {
            super.didMoveToWindow()
            guard window != nil, view.superview !== self else { return }
            view.frame = bounds
            view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
            addSubview(view)
        }
    }
}

// MARK: - The bar to write with

/// Over the keyboard: how the text looks, a checklist, a list, a picture or a file, undoing, and being done.
struct NoteBar: View {
    let editor: NoteEditor

    static func accessory(_ editor: NoteEditor) -> UIView {
        let host = UIHostingController(rootView: NoteBar(editor: editor))
        host.view.frame = CGRect(x: 0, y: 0, width: 320, height: 64)
        host.view.autoresizingMask = .flexibleWidth
        host.view.backgroundColor = .clear
        host.safeAreaRegions = []
        return Accessory(host)
    }

    /// Keeps the controller for as long as its view is there.
    private final class Accessory: UIView {
        private let host: UIViewController

        init(_ host: UIViewController) {
            self.host = host
            super.init(frame: host.view.frame)
            autoresizingMask = .flexibleWidth
            addSubview(host.view)
        }

        @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }
    }

    var body: some View {
        let on = editor.state?.on ?? []
        let can = editor.state?.can ?? []
        HStack {
            HStack(spacing: 4) {
                Menu {
                    Section {
                        style("Title", "title", on)
                        style("Heading", "heading", on)
                        style("Subheading", "subheading", on)
                        style("Body", "body", on)
                    }
                    ControlGroup {
                        tool("Bold", "bold", "bold", on)
                        tool("Italic", "italic", "italic", on)
                        tool("Underline", "underline", "underline", on)
                    }
                    Section {
                        tool("Numbered List", "list.number", "numbers", on)
                        tool("Quote", "text.quote", "quote", on)
                        if can.contains("outdent") {
                            Button("Indent", systemImage: "increase.indent") { editor.run("indent") }.disabled(!can.contains("indent"))
                            Button("Outdent", systemImage: "decrease.indent") { editor.run("outdent") }
                        }
                    }
                    Button("Link…", systemImage: "link") { link() }
                } label: {
                    icon("Format", "textformat.size", on: false)
                }
                button("Checklist", "checklist", "checklist", on)
                button("List", "list.bullet", "bullets", on)
                if editor.state?.pictures == true {
                    Menu {
                        if UIImagePickerController.isSourceTypeAvailable(.camera) {
                            Button("Take Photo", systemImage: "camera") { editor.adding = .camera }
                        }
                        Button("Choose Photos", systemImage: "photo.on.rectangle") { editor.adding = .library }
                        Button("Choose Files", systemImage: "folder") { editor.adding = .files }
                    } label: {
                        icon("Attach", "paperclip", on: false)
                    }
                }
                Button { editor.run("undo") } label: { icon("Undo", "arrow.uturn.backward", on: false) }
                    .disabled(!can.contains("undo"))
                    .contextMenu { Button("Redo", systemImage: "arrow.uturn.forward") { editor.run("redo") }.disabled(!can.contains("redo")) }
            }
            .padding(.horizontal, 6)
            .barBackground(in: .capsule)
            Spacer()
            Button {
                editor.view.endEditing(true)
            } label: {
                Image(systemName: "checkmark")
                    .font(.title3.weight(.semibold))
                    .foregroundStyle(.white)
                    .frame(width: 48, height: 48)
                    .background(.tint, in: .circle)
            }
            .accessibilityLabel("Done")
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 16)
        .frame(maxWidth: .infinity, minHeight: 64)
        .tint(.accentColor)
        .disabled(editor.state?.editing != true || editor.state?.locked == true)
    }

    private func icon(_ title: LocalizedStringKey, _ symbol: String, on: Bool) -> some View {
        Image(systemName: symbol)
            .font(.system(size: 19))
            .foregroundStyle(on ? AnyShapeStyle(.tint) : AnyShapeStyle(.primary))
            .frame(width: 46, height: 48)
            .contentShape(.rect)
            .accessibilityLabel(Text(title))
            .accessibilityAddTraits(on ? .isSelected : [])
    }

    private func button(_ title: LocalizedStringKey, _ symbol: String, _ name: String, _ on: Set<String>) -> some View {
        Button { editor.run(name) } label: { icon(title, symbol, on: on.contains(name)) }
    }

    private func style(_ title: LocalizedStringKey, _ name: String, _ on: Set<String>) -> some View {
        Toggle(title, isOn: Binding(get: { on.contains(name) }, set: { _ in editor.run(name) }))
    }

    private func tool(_ title: LocalizedStringKey, _ symbol: String, _ name: String, _ on: Set<String>) -> some View {
        Toggle(title, systemImage: symbol, isOn: Binding(get: { on.contains(name) }, set: { _ in editor.run(name) }))
    }

    /// Asks for an address to link what's picked to. Presented by hand, over whatever screen the keyboard is on.
    private func link(again typed: String? = nil) {
        let now = editor.state?.link
        guard let screen = editor.view.window?.rootViewController?.topmost else { return }
        let alert = UIAlertController(title: String(localized: "Link"), message: nil, preferredStyle: .alert)
        alert.addTextField {
            $0.text = typed ?? now
            $0.placeholder = "example.com"
            $0.clearButtonMode = .whileEditing
            $0.keyboardType = .URL
            $0.textContentType = .URL
            $0.autocapitalizationType = .none
            $0.autocorrectionType = .no
        }
        alert.addAction(UIAlertAction(title: String(localized: "Cancel"), style: .cancel))
        if now != nil {
            alert.addAction(UIAlertAction(title: String(localized: "Remove Link"), style: .destructive) { [editor] _ in Task { _ = await editor.link(to: nil) } })
        }
        alert.addAction(UIAlertAction(title: String(localized: "Link"), style: .default) { [editor, weak alert] _ in
            let address = alert?.textFields?.first?.text ?? ""
            Task {
                // One that can't be a link is there to be put right.
                if await !editor.link(to: address), !address.allSatisfy(\.isWhitespace) { link(again: address) }
            }
        })
        screen.present(alert, animated: true)
    }
}

extension View {
    /// Behind a bar that floats over what's under it: glass, on an iOS that has it.
    @ViewBuilder
    func barBackground(in shape: some Shape) -> some View {
        if #available(iOS 26, *) {
            glassEffect(.regular.interactive(), in: shape)
        } else {
            background(.regularMaterial, in: shape)
        }
    }
}

// MARK: - Pictures

/// A photo chosen from the library, as its own file: not made into anything else on the way.
struct PickedPicture: Transferable {
    let file: URL

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(importedContentType: .image) { received in
            let folder = try NoteParts.room().appendingPathComponent(UUID().uuidString, isDirectory: true)
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let file = folder.appendingPathComponent(received.file.lastPathComponent)
            try FileManager.default.copyItem(at: received.file, to: file)
            return PickedPicture(file: file)
        }
    }
}

/// The camera, for one photo.
struct CameraView: UIViewControllerRepresentable {
    let taken: (URL?) -> Void
    @Environment(\.dismiss) private var dismiss

    func makeCoordinator() -> Coordinator { Coordinator(self) }

    func makeUIViewController(context: Context) -> UIImagePickerController {
        let camera = UIImagePickerController()
        camera.sourceType = .camera
        camera.delegate = context.coordinator
        return camera
    }

    func updateUIViewController(_ camera: UIImagePickerController, context: Context) {}

    @MainActor
    final class Coordinator: NSObject, UIImagePickerControllerDelegate, UINavigationControllerDelegate {
        private let camera: CameraView
        init(_ camera: CameraView) { self.camera = camera }

        func imagePickerController(_ picker: UIImagePickerController, didFinishPickingMediaWithInfo info: [UIImagePickerController.InfoKey: Any]) {
            let photo = (info[.originalImage] as? UIImage)?.jpegData(compressionQuality: 0.9)
            let named = Date.now.formatted(.verbatim("\(year: .defaultDigits)-\(month: .twoDigits)-\(day: .twoDigits) \(hour: .twoDigits(clock: .twentyFourHour, hourCycle: .zeroBased)).\(minute: .twoDigits).\(second: .twoDigits)", locale: Locale(identifier: "en_US_POSIX"), timeZone: .current, calendar: .init(identifier: .gregorian)))
            let file = try? NoteParts.room().appendingPathComponent("Photo \(named).jpg")
            if let photo, let file, (try? photo.write(to: file)) != nil { camera.taken(file) } else { camera.taken(nil) }
            camera.dismiss()
        }

        func imagePickerControllerDidCancel(_ picker: UIImagePickerController) { camera.dismiss() }
    }
}
