import { useEffect, useImperativeHandle, useRef } from "react";
import type { ReactNode, Ref } from "react";
import { Bold, Italic, Link2, List, ListOrdered, Quote } from "lucide-react";
import { DOMParser as ProseParser, DOMSerializer, Schema } from "prosemirror-model";
import type { DOMOutputSpec, Node as ProseNode } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import type { Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { baseKeymap, toggleMark, wrapIn } from "prosemirror-commands";
import { findWrapping, liftTarget } from "prosemirror-transform";
import { history, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";

/**
 * What a message can be written with (docs/mail.md, Writing and sending): paragraphs, bold, italics,
 * links, lists and quotes. Anything else pasted in is left out as it's read.
 */
const schema = new Schema({
  nodes: {
    doc: { content: "block+" },
    paragraph: {
      group: "block",
      content: "inline*",
      parseDOM: [{ tag: "p" }, { tag: "div" }, { tag: "h1" }, { tag: "h2" }, { tag: "h3" }],
      toDOM: (): DOMOutputSpec => ["p", 0],
    },
    blockquote: {
      group: "block",
      content: "block+",
      defining: true,
      parseDOM: [{ tag: "blockquote" }],
      toDOM: (): DOMOutputSpec => ["blockquote", 0],
    },
    bullet_list: {
      group: "block",
      content: "list_item+",
      parseDOM: [{ tag: "ul" }],
      toDOM: (): DOMOutputSpec => ["ul", 0],
    },
    ordered_list: {
      group: "block",
      content: "list_item+",
      parseDOM: [{ tag: "ol" }],
      toDOM: (): DOMOutputSpec => ["ol", 0],
    },
    list_item: {
      content: "paragraph block*",
      defining: true,
      parseDOM: [{ tag: "li" }],
      toDOM: (): DOMOutputSpec => ["li", 0],
    },
    hard_break: {
      inline: true,
      group: "inline",
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM: (): DOMOutputSpec => ["br"],
    },
    text: { group: "inline" },
  },
  marks: {
    link: {
      attrs: { href: { validate: "string" } },
      inclusive: false,
      parseDOM: [
        {
          tag: "a[href]",
          getAttrs: (dom) => {
            const href = linkTo(dom.getAttribute("href") ?? "");
            return href === null ? false : { href };
          },
        },
      ],
      toDOM: (mark): DOMOutputSpec => ["a", { href: mark.attrs.href as string }, 0],
    },
    strong: {
      parseDOM: [{ tag: "strong" }, { tag: "b" }],
      toDOM: (): DOMOutputSpec => ["strong", 0],
    },
    em: {
      parseDOM: [{ tag: "em" }, { tag: "i" }],
      toDOM: (): DOMOutputSpec => ["em", 0],
    },
  },
});

const { nodes, marks } = schema;

/** A web address or an email address to link to, as a link would have it, or null for anything else. */
export function linkTo(value: string): string | null {
  const trimmed = value.trim();
  if (/^(https?:\/\/|mailto:)\S+$/i.test(trimmed)) return trimmed;
  if (/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(trimmed)) return `mailto:${trimmed}`;
  if (/^[a-z0-9-]+(\.[a-z0-9-]+)+(\/\S*)?$/i.test(trimmed)) return `https://${trimmed}`;
  return null;
}

/** What a message starts with: paragraphs, and what it quotes. Lines in a block are kept as lines. */
export type Block = { kind: "paragraph" | "quote"; text: string };

function inline(text: string) {
  const parts: ProseNode[] = [];
  text.split("\n").forEach((line, index) => {
    if (index > 0) parts.push(nodes.hard_break.create());
    if (line) parts.push(schema.text(line));
  });
  return parts;
}

function paragraphs(text: string) {
  const blocks = text.split(/\n{2,}/).map((block) => nodes.paragraph.create(null, inline(block)));
  return blocks.length > 0 ? blocks : [nodes.paragraph.create()];
}

function documentOf(blocks: Block[]) {
  const content = blocks.flatMap((block) =>
    block.kind === "quote" ? [nodes.blockquote.create(null, paragraphs(block.text))] : paragraphs(block.text),
  );
  return nodes.doc.create(null, content.length > 0 ? content : [nodes.paragraph.create()]);
}

/** A message as plain text, beside its HTML: quotes marked with >, lists with - and numbers. */
function textOf(node: ProseNode): string {
  const lines = (child: ProseNode): string => {
    switch (child.type) {
      case nodes.paragraph: {
        let out = "";
        child.forEach((part) => {
          out += part.type === nodes.hard_break ? "\n" : (part.text ?? "");
        });
        return out;
      }
      case nodes.blockquote:
        return textOf(child)
          .split("\n")
          .map((line) => (line ? `> ${line}` : ">"))
          .join("\n");
      case nodes.bullet_list:
      case nodes.ordered_list: {
        const items: string[] = [];
        child.forEach((item, _offset, index) => {
          const marker = child.type === nodes.bullet_list ? "- " : `${index + 1}. `;
          items.push(
            textOf(item)
              .split("\n")
              .map((line, at) => (at === 0 ? marker : " ".repeat(marker.length)) + line)
              .join("\n"),
          );
        });
        return items.join("\n");
      }
      default:
        return textOf(child);
    }
  };
  const blocks: string[] = [];
  node.forEach((child) => blocks.push(lines(child)));
  return blocks.join("\n\n");
}

/**
 * Quotes what's selected, or, inside a quote, takes the quote off: only the quote, never a list it's
 * in. A list's item starts with a paragraph, so a paragraph in a list is quoted with its whole list.
 */
export const toggleQuote: Command = (state, dispatch) => {
  const { $from, $to } = state.selection;
  const quoted = $from.blockRange($to, (parent) => parent.type === nodes.blockquote);
  if (quoted) {
    const target = liftTarget(quoted);
    if (target === null) return false;
    if (dispatch) dispatch(state.tr.lift(quoted, target).scrollIntoView());
    return true;
  }
  if (wrapIn(nodes.blockquote)(state, dispatch)) return true;
  const outside = $from.blockRange(
    $to,
    (parent) => parent.type !== nodes.list_item && parent.type !== nodes.bullet_list && parent.type !== nodes.ordered_list,
  );
  const wrapping = outside && findWrapping(outside, nodes.blockquote);
  if (!outside || !wrapping) return false;
  if (dispatch) dispatch(state.tr.wrap(outside, wrapping).scrollIntoView());
  return true;
};

/** The editor's schema, for tests that build a message to work on. */
export const mailSchema = schema;

export interface MailEditorHandle {
  /** What's written, as HTML and as text, and whether anything is. */
  value: () => { html: string; text: string; empty: boolean };
  focus: () => void;
}

const run = (view: EditorView | null, command: Command) => {
  if (!view) return;
  command(view.state, view.dispatch, view);
  view.focus();
};

function addLink(view: EditorView | null) {
  if (!view) return;
  const given = window.prompt("Link to (a web address or an email address)");
  if (given === null) return;
  const href = linkTo(given);
  if (href === null) {
    window.alert("That isn’t a web address or an email address.");
    return;
  }
  const { state } = view;
  const mark = marks.link.create({ href });
  if (state.selection.empty) view.dispatch(state.tr.replaceSelectionWith(schema.text(given.trim(), [mark]), false));
  else view.dispatch(state.tr.addMark(state.selection.from, state.selection.to, mark));
  view.focus();
}

/**
 * Where a message is written: ProseMirror, as pages are edited, with a small row of buttons for
 * what a message can hold. The keyboard's own shortcuts work too (⌘B, ⌘I, ⌘Z).
 */
/**
 * What was written before, kept as HTML, read back into the editor's schema. Parsed as a document of
 * its own, which nothing in loads or runs, and only what the schema has is kept of it.
 */
function documentFromHtml(html: string) {
  const parsed = new DOMParser().parseFromString(html, "text/html");
  return ProseParser.fromSchema(schema).parse(parsed.body);
}

export default function MailEditor({
  initial,
  initialHtml,
  label,
  onFiles,
  onChange,
  ref,
}: {
  initial: Block[];
  /** What was written before, as HTML, in place of `initial`: a draft opened again. */
  initialHtml?: string;
  label: string;
  /** Files dropped on what's being written, to attach. */
  onFiles?: (files: FileList) => void;
  /** Something was written, or taken out. */
  onChange?: () => void;
  ref?: Ref<MailEditorHandle>;
}) {
  const mount = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView | null>(null);
  const dropped = useRef(onFiles);
  dropped.current = onFiles;
  const changed = useRef(onChange);
  changed.current = onChange;

  useEffect(() => {
    if (!mount.current) return;
    const editor = new EditorView(mount.current, {
      state: EditorState.create({
        doc: initialHtml !== undefined ? documentFromHtml(initialHtml) : documentOf(initial),
        plugins: [
          history(),
          keymap({
            "Mod-z": undo,
            "Shift-Mod-z": redo,
            "Mod-y": redo,
            "Mod-b": toggleMark(marks.strong),
            "Mod-i": toggleMark(marks.em),
            Enter: splitListItem(nodes.list_item),
            "Shift-Enter": (state, dispatch) => {
              if (dispatch) dispatch(state.tr.replaceSelectionWith(nodes.hard_break.create()).scrollIntoView());
              return true;
            },
            Tab: sinkListItem(nodes.list_item),
            "Shift-Tab": liftListItem(nodes.list_item),
          }),
          keymap(baseKeymap),
        ],
      }),
      attributes: { class: "mail-editor-text", role: "textbox", "aria-multiline": "true", "aria-label": label },
      dispatchTransaction(this: EditorView, transaction) {
        this.updateState(this.state.apply(transaction));
        if (transaction.docChanged) changed.current?.();
      },
      // Files are taken as they're dropped, below; none reach the text to be opened by the browser.
      handleDrop: (_view, event) => ((event as DragEvent).dataTransfer?.files.length ?? 0) > 0,
    });
    view.current = editor;
    return () => {
      editor.destroy();
      view.current = null;
    };
    // Written into once, as it opens: what's typed after that is the editor's own.
  }, []);

  useImperativeHandle(ref, () => ({
    value: () => {
      const doc = view.current?.state.doc ?? documentOf([]);
      const holder = document.createElement("div");
      holder.appendChild(DOMSerializer.fromSchema(schema).serializeFragment(doc.content));
      const text = textOf(doc);
      return { html: holder.innerHTML, text, empty: text.trim() === "" };
    },
    focus: () => view.current?.focus(),
  }));

  const button = (name: string, icon: ReactNode, command: () => void) => (
    <button
      type="button"
      className="icon-button"
      aria-label={name}
      title={name}
      // Kept from taking the focus, so what's selected in the text stays selected.
      onMouseDown={(event) => event.preventDefault()}
      onClick={command}
    >
      {icon}
    </button>
  );

  return (
    <div
      className="mail-editor"
      // Files dropped on what's being written are attached, as Attach does: taken before the editor
      // would make them part of the text, or the browser would open them.
      onDropCapture={(event) => {
        const files = event.dataTransfer?.files;
        if (!files || files.length === 0) return;
        event.preventDefault();
        event.stopPropagation();
        dropped.current?.(files);
      }}
    >
      <div className="mail-editor-tools" role="toolbar" aria-label="Formatting">
        {button("Bold", <Bold size={16} />, () => run(view.current, toggleMark(marks.strong)))}
        {button("Italic", <Italic size={16} />, () => run(view.current, toggleMark(marks.em)))}
        {button("Link", <Link2 size={16} />, () => addLink(view.current))}
        {button("Bulleted list", <List size={16} />, () => run(view.current, wrapInList(nodes.bullet_list)))}
        {button("Numbered list", <ListOrdered size={16} />, () => run(view.current, wrapInList(nodes.ordered_list)))}
        {button("Quote", <Quote size={16} />, () => run(view.current, toggleQuote))}
      </div>
      <div ref={mount} />
    </div>
  );
}
