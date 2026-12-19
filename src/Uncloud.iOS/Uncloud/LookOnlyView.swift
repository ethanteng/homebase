import QuickLook
import SwiftUI

/// A file that's shared with the person only to look at, which has been fetched to show.
struct LookOnly: Identifiable {
    let file: URL
    let name: String
    var id: URL { file }
}

/// It as Quick Look shows it, under a bar of the app's own: Quick Look's has a button that would share or keep the file.
struct LookOnlyView: View {
    let what: LookOnly
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Look(file: what.file)
                .ignoresSafeArea(edges: .bottom)
                .navigationTitle(what.name)
                .navigationBarTitleDisplayMode(.inline)
                .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close", systemImage: "xmark") { dismiss() } } }
        }
    }
}

/// Quick Look inside another screen, where it has no bar of its own.
private struct Look: UIViewControllerRepresentable {
    let file: URL

    func makeCoordinator() -> Source { Source(file: file) }

    func makeUIViewController(context: Context) -> UIViewController {
        let holder = UIViewController()
        let look = QLPreviewController()
        look.dataSource = context.coordinator
        holder.addChild(look)
        look.view.frame = holder.view.bounds
        look.view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        holder.view.addSubview(look.view)
        look.didMove(toParent: holder)
        return holder
    }

    func updateUIViewController(_ holder: UIViewController, context: Context) {}

    final class Source: NSObject, QLPreviewControllerDataSource {
        let file: URL
        init(file: URL) { self.file = file }

        func numberOfPreviewItems(in controller: QLPreviewController) -> Int { 1 }
        func previewController(_ controller: QLPreviewController, previewItemAt index: Int) -> any QLPreviewItem { file as NSURL }
    }
}
