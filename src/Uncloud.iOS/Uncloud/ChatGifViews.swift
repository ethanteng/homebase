import SwiftUI
import UIKit
import UncloudKit

/// Choosing a GIF (docs/chat.md, GIFs): searched straight from the phone to GIPHY, with what's trending until something is
/// typed, and Powered by GIPHY under it, as GIPHY requires.
struct ChatGifSheet: View {
    let settings: ChatGifSettings
    let onChoose: (ChatGif) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @State private var found: [Giphy.Gif]?
    @State private var problem: String?

    var body: some View {
        NavigationStack {
            ScrollView {
                if let problem {
                    ContentUnavailableView("Can’t Search GIPHY", systemImage: "exclamationmark.bubble", description: Text(problem))
                } else if let found {
                    if found.isEmpty {
                        ContentUnavailableView.search(text: query)
                    } else {
                        HStack(alignment: .top, spacing: 4) {
                            ForEach(0..<2, id: \.self) { column in
                                LazyVStack(spacing: 4) {
                                    ForEach(Array(found.enumerated()).filter { $0.offset % 2 == column }.map(\.element)) { gif in
                                        choice(gif)
                                    }
                                }
                            }
                        }
                        .padding(.horizontal)
                    }
                } else {
                    ProgressView().padding(.top, 40)
                }
            }
            .safeAreaInset(edge: .bottom) {
                Text("Powered by GIPHY")
                    .font(.caption.weight(.bold))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .padding(.horizontal)
                    .padding(.vertical, 8)
                    .background(.bar)
            }
            .navigationTitle("GIF")
            .navigationBarTitleDisplayMode(.inline)
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: "Search GIPHY")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
            }
            // A word typed is one search, not one for each letter.
            .task(id: query) {
                let words = query.trimmingCharacters(in: .whitespaces)
                if !words.isEmpty { try? await Task.sleep(for: .milliseconds(350)) }
                guard !Task.isCancelled else { return }
                do {
                    let results = try await Giphy.search(words, settings: settings)
                    // A newer word cancelled this search: its answer, or its failure, must not replace that one's.
                    guard !Task.isCancelled else { return }
                    found = results
                    problem = nil
                } catch is CancellationError {
                } catch {
                    guard !Task.isCancelled else { return }
                    problem = (error as? LocalizedError)?.errorDescription ?? "Uncloud couldn’t reach GIPHY."
                }
            }
        }
    }

    @ViewBuilder
    private func choice(_ gif: Giphy.Gif) -> some View {
        if let small = Giphy.picture(gif.images.fixedWidthSmall ?? gif.images.fixedHeight), let chosen = gif.chosen {
            Button {
                dismiss()
                onChoose(chosen)
            } label: {
                GiphyPicture(url: small.url, largest: 300)
                    .aspectRatio(CGFloat(small.width) / CGFloat(small.height), contentMode: .fit)
                    .frame(maxWidth: .infinity)
                    .background(Color(.secondarySystemFill))
                    .clipShape(.rect(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .accessibilityLabel(chosen.title ?? "GIF")
        }
    }
}

/// A picture from GIPHY, moving, loaded when it's shown and kept no longer than that.
struct GiphyPicture: View {
    let url: URL
    let largest: Int
    @State private var picture: UIImage?

    var body: some View {
        AnimatedImage(image: picture)
            .task(id: url) { picture = await Giphy.image(url, largest: largest) }
    }
}

/// A GIF in a message (docs/chat.md, GIFs): asked of GIPHY by its id and shown from the address GIPHY gives then, its
/// place kept at its size until it comes. With GIFs off here, or GIPHY not to be reached, it's its title and a link to it
/// at GIPHY, and nothing is loaded; one GIPHY no longer has says so.
struct ChatGifView: View {
    let gif: ChatGif
    @Environment(ChatModel.self) private var chat
    @State private var looked: ChatModel.GifLook?

    var body: some View {
        let title = gif.title ?? "GIF"
        // As tall as GIPHY made it, up to a size that suits a conversation, and as wide as that makes it.
        let height = min(CGFloat(gif.height), 200)
        let width = min(CGFloat(gif.width) * height / CGFloat(max(gif.height, 1)), 280)
        Group {
            switch chat.gifs == nil ? nil : looked {
            case .picture(let picture):
                VStack(alignment: .leading, spacing: 2) {
                    AnimatedImage(image: picture)
                        .frame(width: width, height: height)
                        .clipShape(.rect(cornerRadius: 10))
                        .accessibilityLabel(title)
                    Text("GIPHY\(gif.user.map { " · \($0)" } ?? "")").font(.caption2).foregroundStyle(.secondary)
                }
            case .gone:
                Text("\(title): no longer on GIPHY").font(.subheadline).foregroundStyle(.secondary)
            case .failed:
                link(title)
            case nil:
                if chat.gifs == nil {
                    link(title)
                } else {
                    RoundedRectangle(cornerRadius: 10)
                        .fill(Color(.secondarySystemFill))
                        .frame(width: width, height: height)
                        .accessibilityLabel(title)
                }
            }
        }
        .task(id: "\(gif.id) \(chat.gifs?.key ?? "")") {
            guard chat.gifs != nil else {
                looked = nil
                return
            }
            let found = await chat.gifLook(gif)
            // Asked of GIPHY by a task of the model's own, which goes on when this one is cancelled: what it finds once
            // GIFs are turned off, or the key changes, or the row is gone, isn't shown.
            guard !Task.isCancelled, chat.gifs != nil else { return }
            looked = found
        }
    }

    private func link(_ title: String) -> some View {
        let path = gif.id.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? ""
        let destination = URL(string: "https://giphy.com/gifs/\(path)")
        return Group {
            if let destination {
                Link("GIF: \(title)", destination: destination)
            } else {
                Text("GIF: \(title)")
            }
        }
        .font(.subheadline)
    }
}

/// A picture that moves, as UIKit plays one; SwiftUI's own Image shows only the first frame.
struct AnimatedImage: UIViewRepresentable {
    let image: UIImage?

    func makeUIView(context: Context) -> UIImageView {
        let view = UIImageView()
        view.contentMode = .scaleAspectFill
        view.clipsToBounds = true
        view.setContentHuggingPriority(.defaultLow, for: .horizontal)
        view.setContentHuggingPriority(.defaultLow, for: .vertical)
        view.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        view.setContentCompressionResistancePriority(.defaultLow, for: .vertical)
        return view
    }

    func updateUIView(_ view: UIImageView, context: Context) {
        if view.image !== image { view.image = image }
    }
}
