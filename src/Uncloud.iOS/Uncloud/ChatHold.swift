import SwiftUI
import UIKit
import UncloudKit

/// The six reactions offered first (docs/chat.md, Reactions).
let quickReactions = ["👍", "❤️", "😂", "😮", "😢", "🎉"]

/// A message held down (docs/chat.md, The iPhone app; design A): everything else dimmed, the message where it was, the
/// six reactions above it with + for any emoji from the emoji keyboard, and what can be done with it below, as Messages
/// shows its own. Shown over the whole tab, the tab bar included.
struct ChatHoldOverlay: View {
    let held: ChatModel.Held
    @Environment(ChatModel.self) private var chat
    @State private var appeared = false
    @State private var typing = false
    @State private var confirmingDelete = false

    private static let barHeight: CGFloat = 52
    private static let actionHeight: CGFloat = 46
    private static let gap: CGFloat = 8
    private static let tallest: CGFloat = 260

    var body: some View {
        GeometryReader { geometry in
            let space = geometry.frame(in: .global)
            let frame = held.frame.offsetBy(dx: -space.minX, dy: -space.minY)
            // As much room above it as any message has, and the same below, so it sits in its card as it sat in the
            // conversation, what it says just where it was.
            let lift = held.together ? ChatMessageRow.space - ChatMessageRow.togetherSpace : 0
            let previewHeight = min(frame.height + lift + ChatMessageRow.space, Self.tallest)
            let total = Self.barHeight + Self.gap + previewHeight + Self.gap + CGFloat(actions.count) * Self.actionHeight
            // Where it was, unless that leaves too little room above for the reactions or below for the actions.
            let top = min(max(frame.minY - lift - Self.barHeight - Self.gap, geometry.safeAreaInsets.top + 8),
                          geometry.size.height - geometry.safeAreaInsets.bottom - total - 8)
            ZStack(alignment: .topLeading) {
                Rectangle()
                    .fill(.ultraThinMaterial)
                    .ignoresSafeArea()
                    .onTapGesture { close() }
                VStack(alignment: .leading, spacing: Self.gap) {
                    if held.canReact { reactions.padding(.leading, 12) }
                    ChatMessageRow(message: held.message, author: held.people[held.message.author], people: held.people,
                                   me: held.me, together: held.together, canReact: false, onThread: nil, onHold: nil)
                        .padding(.top, lift)
                        .padding(.bottom, ChatMessageRow.space)
                        .frame(width: frame.width, height: previewHeight, alignment: .top)
                        .clipped()
                        .background(Color(.systemBackground), in: .rect(cornerRadius: 14))
                        .allowsHitTesting(false)
                    menu
                        .padding(.leading, 16)
                }
                .offset(x: frame.minX, y: max(top, 0))
                .scaleEffect(appeared ? 1 : 0.96, anchor: .center)
                .opacity(appeared ? 1 : 0)
                if typing {
                    EmojiField { emoji in
                        typing = false
                        choose(emoji)
                    }
                    .frame(width: 1, height: 1)
                    .opacity(0.01)
                }
            }
        }
        .onAppear { withAnimation(.spring(duration: 0.25)) { appeared = true } }
        .sensoryFeedback(.impact(weight: .medium), trigger: appeared)
        .confirmationDialog("Delete this message?", isPresented: $confirmingDelete, titleVisibility: .visible) {
            Button("Delete", role: .destructive) {
                let message = held.message
                close()
                Task { await chat.delete(message) }
            }
        } message: {
            Text("Everyone in the conversation will see that it was deleted.")
        }
    }

    private var reactions: some View {
        HStack(spacing: 4) {
            ForEach(quickReactions, id: \.self) { emoji in
                Button { choose(emoji) } label: {
                    Text(emoji)
                        .font(.system(size: 26))
                        .frame(width: 40, height: 40)
                        .background(mine(emoji) ? Color.accentColor.opacity(0.2) : .clear, in: .circle)
                }
                .accessibilityLabel(mine(emoji) ? "Take back \(emoji)" : "React with \(emoji)")
            }
            Button { typing = true } label: {
                Image(systemName: "plus")
                    .font(.title3.weight(.semibold))
                    .foregroundStyle(.secondary)
                    .frame(width: 40, height: 40)
                    .background(Color(.tertiarySystemFill), in: .circle)
            }
            .accessibilityLabel("Another emoji")
        }
        .padding(.horizontal, 6)
        .frame(height: Self.barHeight)
        .background(Color(.systemBackground), in: .capsule)
        .shadow(color: .black.opacity(0.12), radius: 10, y: 3)
    }

    private struct Action: Identifiable {
        let id: String
        let symbol: String
        var destructive = false
        let run: () -> Void
    }

    private var actions: [Action] {
        let message = held.message
        guard !message.deleted else { return [] }
        var all: [Action] = []
        if let reply = held.onReply {
            all.append(Action(id: "Reply in Thread", symbol: "arrowshape.turn.up.left") { close(); reply() })
        }
        if !message.body.isEmpty {
            all.append(Action(id: "Copy", symbol: "doc.on.doc") {
                UIPasteboard.general.string = ChatMarkup.plain(message.body, people: held.people)
                close()
            })
        }
        if held.canChange {
            if message.gif == nil {
                all.append(Action(id: "Edit", symbol: "pencil") { close(); held.onEdit() })
            }
            all.append(Action(id: "Delete", symbol: "trash", destructive: true) { confirmingDelete = true })
        }
        return all
    }

    private var menu: some View {
        VStack(spacing: 0) {
            ForEach(Array(actions.enumerated()), id: \.element.id) { index, action in
                if index > 0 { Divider() }
                Button(action: action.run) {
                    HStack {
                        Text(action.id)
                        Spacer()
                        Image(systemName: action.symbol)
                    }
                    .padding(.horizontal, 16)
                    .frame(height: Self.actionHeight)
                    .contentShape(.rect)
                    .foregroundStyle(action.destructive ? Color.red : .primary)
                }
                .buttonStyle(.plain)
            }
        }
        .frame(width: 250)
        .background(.regularMaterial, in: .rect(cornerRadius: 14))
        .opacity(actions.isEmpty ? 0 : 1)
    }

    private func mine(_ emoji: String) -> Bool {
        held.message.reactions?.first { $0.emoji == emoji }?.people.contains(held.me) ?? false
    }

    private func choose(_ emoji: String) {
        let message = held.message, on = !mine(emoji)
        close()
        Task { await chat.react(message, emoji: emoji, on: on) }
    }

    /// Gone at once, as it came: no sliding away.
    private func close() { chat.hold(nil) }
}

/// A field that opens on the emoji keyboard, for any emoji, and gives back the first one typed.
struct EmojiField: UIViewRepresentable {
    let onEmoji: (String) -> Void

    func makeUIView(context: Context) -> EmojiTextField {
        let field = EmojiTextField()
        field.addTarget(context.coordinator, action: #selector(Coordinator.changed(_:)), for: .editingChanged)
        DispatchQueue.main.async { field.becomeFirstResponder() }
        return field
    }

    func updateUIView(_ field: EmojiTextField, context: Context) {
        context.coordinator.onEmoji = onEmoji
    }

    func makeCoordinator() -> Coordinator { Coordinator(onEmoji: onEmoji) }

    final class Coordinator: NSObject {
        var onEmoji: (String) -> Void
        init(onEmoji: @escaping (String) -> Void) { self.onEmoji = onEmoji }

        @objc func changed(_ field: UITextField) {
            guard let typed = field.text?.last else { return }
            field.text = ""
            // Only an emoji: a letter typed on another keyboard is let go.
            guard typed.unicodeScalars.contains(where: { $0.properties.isEmojiPresentation || $0.properties.isEmoji && $0.value > 0xFF })
            else { return }
            field.resignFirstResponder()
            onEmoji(String(typed))
        }
    }
}

final class EmojiTextField: UITextField {
    // The emoji keyboard, where the phone has one, rather than whichever was used last.
    override var textInputMode: UITextInputMode? {
        UITextInputMode.activeInputModes.first { $0.primaryLanguage == "emoji" } ?? super.textInputMode
    }

    override var textInputContextIdentifier: String? { "" }
}

/// The reactions under a message: each emoji, how many chose it, and the person's own marked. Tapping one adds theirs or
/// takes it back; touching and holding one says who.
struct ChatReactionsView: View {
    let message: ChatMessage
    let people: [String: ChatPerson]
    let me: String
    let canReact: Bool

    @Environment(ChatModel.self) private var chat

    var body: some View {
        if let reactions = message.reactions, !reactions.isEmpty {
            FlowLayout(spacing: 6) {
                ForEach(reactions) { reaction in
                    let mine = reaction.people.contains(me)
                    Button {
                        Task { await chat.react(message, emoji: reaction.emoji, on: !mine) }
                    } label: {
                        HStack(spacing: 4) {
                            Text(reaction.emoji)
                            Text(reaction.people.count, format: .number).font(.caption.weight(.semibold))
                        }
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3)
                        .foregroundStyle(mine ? Color.accentColor : .secondary)
                        .background(mine ? Color.accentColor.opacity(0.15) : Color(.secondarySystemFill), in: .capsule)
                        .overlay { Capsule().stroke(mine ? Color.accentColor : .clear, lineWidth: 1) }
                    }
                    .buttonStyle(.plain)
                    .disabled(!canReact)
                    .contextMenu {
                        Section("\(reaction.emoji) from") {
                            ForEach(reaction.people, id: \.self) { person in
                                Text(person == me ? "You" : people[person]?.name ?? "Somebody")
                            }
                        }
                    }
                    .accessibilityLabel("\(reaction.emoji), \(reaction.people.count)\(mine ? ", yours" : "")")
                }
            }
        }
    }
}

/// A message's thread under it: who last replied, how many replies, how many are new, and when the last came.
struct ChatRepliesLine: View {
    let replies: ChatReplies
    let people: [String: ChatPerson]
    let onOpen: () -> Void

    var body: some View {
        Button(action: onOpen) {
            HStack(spacing: 6) {
                HStack(spacing: -6) {
                    ForEach(replies.people, id: \.self) { person in
                        ChatAvatar(person: people[person], size: 20)
                            .overlay { Circle().stroke(Color(.systemBackground), lineWidth: 1.5) }
                    }
                }
                Text(replies.count == 1 ? "1 reply" : "\(replies.count) replies")
                    .font(.footnote.weight(replies.unread > 0 ? .bold : .semibold))
                if replies.unread > 0 {
                    Text("\(replies.unread) new").font(.footnote.weight(.bold))
                }
                if let last = replies.lastAt {
                    Text(ChatTime.list(last)).font(.caption).foregroundStyle(.secondary)
                }
                Image(systemName: "chevron.right").font(.caption2.weight(.semibold)).foregroundStyle(.tertiary)
            }
            .foregroundStyle(Color.accentColor)
        }
        .buttonStyle(.plain)
        .accessibilityLabel("\(replies.count) \(replies.count == 1 ? "reply" : "replies")\(replies.unread > 0 ? ", \(replies.unread) new" : "")")
    }
}

/// Views side by side, on as many lines as they need.
struct FlowLayout: Layout {
    var spacing: CGFloat = 8

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let rows = arrange(subviews, width: proposal.width ?? .infinity)
        return CGSize(width: rows.map(\.width).max() ?? 0, height: rows.last.map { $0.y + $0.height } ?? 0)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        for row in arrange(subviews, width: bounds.width) {
            var x = bounds.minX
            for index in row.indices {
                let size = subviews[index].sizeThatFits(.unspecified)
                subviews[index].place(at: CGPoint(x: x, y: bounds.minY + row.y), proposal: ProposedViewSize(size))
                x += size.width + spacing
            }
        }
    }

    private struct Row {
        var indices: [Int] = []
        var y: CGFloat = 0
        var width: CGFloat = 0
        var height: CGFloat = 0
    }

    private func arrange(_ subviews: Subviews, width: CGFloat) -> [Row] {
        var rows: [Row] = [Row()]
        for index in subviews.indices {
            let size = subviews[index].sizeThatFits(.unspecified)
            if !rows[rows.count - 1].indices.isEmpty, rows[rows.count - 1].width + spacing + size.width > width {
                let last = rows[rows.count - 1]
                rows.append(Row(y: last.y + last.height + spacing))
            }
            var row = rows[rows.count - 1]
            row.width += (row.indices.isEmpty ? 0 : spacing) + size.width
            row.height = max(row.height, size.height)
            row.indices.append(index)
            rows[rows.count - 1] = row
        }
        return rows
    }
}
