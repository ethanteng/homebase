import { useEffect, useImperativeHandle, useRef, useState } from "react";
import type { ReactNode, Ref } from "react";
import {
  Bold,
  ImagePlus,
  Italic,
  Link2,
  List,
  ListOrdered,
  LoaderCircle,
  Quote,
  Signature,
  Text,
  Trash2,
} from "lucide-react";
import { DOMParser as ProseParser, DOMSerializer, Fragment, Schema } from "prosemirror-model";
import type { DOMOutputSpec, Node as ProseNode } from "prosemirror-model";
import { EditorState, NodeSelection } from "prosemirror-state";
import type { Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { baseKeymap, chainCommands, toggleMark, wrapIn } from "prosemirror-commands";
import { findWrapping, liftTarget } from "prosemirror-transform";
import { history, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";

/** A picture of the person's own, kept on the host for a signature: the only kind a message shows. */
const PICTURE = /^\/api\/mail\/pictures\/[0-9a-f]{32}$/;

/**
 * What a message can be written with (docs/mail.md, Writing and sending): paragraphs, bold, italics,
 * links, lists and quotes; and a signature, with pictures of the person's own. Anything else pasted in
 * is left out as it's read, pictures from anywhere else among it.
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
    // What goes below a message (docs/mail.md, Signatures): marked so the text part can start it with
    // "-- ", and so a draft opened again finds it.
    signature: {
      group: "block",
      content: "block+",
      defining: true,
      parseDOM: [{ tag: "div.mail-signature", priority: 60 }],
      toDOM: (): DOMOutputSpec => ["div", { class: "mail-signature" }, 0],
    },
    image: {
      inline: true,
      group: "inline",
      draggable: true,
      attrs: { src: { validate: "string" }, alt: { default: "" }, width: { default: 200 } },
      parseDOM: [
        {
          tag: "img[src]",
          getAttrs: (dom) => {
            const src = dom.getAttribute("src") ?? "";
            if (!PICTURE.test(src)) return false;
            return { src, alt: dom.getAttribute("alt") ?? "", width: Number(dom.getAttribute("width")) || 200 };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec => [
        "img",
        { src: node.attrs.src as string, alt: node.attrs.alt as string, width: String(node.attrs.width as number) },
      ],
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

/**
 * What a message starts with: paragraphs, what it quotes, and a signature, as HTML. Lines in a block are kept
 * as lines.
 */
export type Block = { kind: "paragraph" | "quote"; text: string } | { kind: "signature"; html: string };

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
    block.kind === "signature"
      ? [signatureOf(block.html)]
      : block.kind === "quote"
        ? [nodes.blockquote.create(null, paragraphs(block.text))]
        : paragraphs(block.text),
  );
  return nodes.doc.create(null, content.length > 0 ? content : [nodes.paragraph.create()]);
}

/** A signature, kept as HTML, as the editor holds it. */
function signatureOf(html: string) {
  const content: ProseNode[] = [];
  documentFromHtml(html).forEach((child) => {
    // A signature kept with a signature in it is the same signature.
    if (child.type === nodes.signature) child.forEach((inner) => content.push(inner));
    else content.push(child);
  });
  return nodes.signature.create(null, content.length > 0 ? content : [nodes.paragraph.create()]);
}

/** HTML for what a part of the editor holds. */
function htmlOf(content: Fragment) {
  const holder = document.createElement("div");
  holder.appendChild(DOMSerializer.fromSchema(schema).serializeFragment(content));
  return holder.innerHTML;
}

/** Where the signature is, if the message has one: at the top, where the editor puts it. */
function signatureIn(doc: ProseNode) {
  let found: { node: ProseNode; pos: number } | null = null;
  doc.forEach((node, pos) => {
    if (!found && node.type === nodes.signature) found = { node, pos };
  });
  return found as { node: ProseNode; pos: number } | null;
}

/**
 * Where a signature goes: below what's written, above what's answered or passed on. That starts with the line
 * before the first quote ("On … wrote:", or the forwarded message's header), or the quote itself; with none,
 * it goes at the end.
 */
function signaturePlace(doc: ProseNode) {
  let quote = -1;
  doc.forEach((node, _pos, index) => {
    if (quote < 0 && node.type === nodes.blockquote) quote = index;
  });
  if (quote < 0) return doc.content.size;
  const start = quote > 1 && doc.child(quote - 1).type === nodes.paragraph ? quote - 1 : quote;
  let pos = 0;
  for (let index = 0; index < start; index++) pos += doc.child(index).nodeSize;
  return pos;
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
      case nodes.signature: {
        // A line each, under the "-- " mail apps know a signature by; its pictures aren't words.
        const words: string[] = [];
        child.forEach((inner) => {
          const line = lines(inner);
          if (line.trim() !== "") words.push(line);
        });
        return words.length > 0 ? `-- \n${words.join("\n")}` : "";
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
  node.forEach((child) => {
    const text = lines(child);
    if (child.type !== nodes.signature || text !== "") blocks.push(text);
  });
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
  /** The signature as it is now, as HTML, or null when there's none. */
  signature: () => string | null;
  /**
   * Puts this signature in place of the one there, or where one goes; null takes it out. Gives back the
   * signature as the editor holds it, to tell later whether it's been changed.
   */
  setSignature: (html: string | null) => string | null;
  /** Once every picture being added has been added, or has failed. */
  settled: () => Promise<void>;
}

/**
 * How a signature's pictures are kept on the host: `upload` gives back where one is; while one is on its way,
 * `onBusy` says so, for nothing to be saved without it.
 */
export interface PictureUploads {
  upload: (file: File) => Promise<string>;
  onProblem: (problem: string) => void;
  onBusy?: (busy: boolean) => void;
}

/** The sizes a picture can be shown at, by width. */
export const PICTURE_WIDTHS = [
  { name: "Small", short: "S", width: 100 },
  { name: "Medium", short: "M", width: 200 },
  { name: "Large", short: "L", width: 300 },
] as const;

/** How many pictures a signature holds (docs/mail.md, Signatures). The host keeps no more. */
const MOST_PICTURES = 5;

function imagesIn(doc: ProseNode) {
  let count = 0;
  doc.descendants((node) => {
    if (node.type === nodes.image) count++;
  });
  return count;
}

const lineBreak: Command = (state, dispatch) => {
  if (dispatch) dispatch(state.tr.replaceSelectionWith(nodes.hard_break.create()).scrollIntoView());
  return true;
};

/** Enter in a message's signature: a line, as the signature was written, not a paragraph mail apps space apart. */
export const breakInSignature: Command = (state, dispatch) => {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if ($from.node(depth).type === nodes.signature) return lineBreak(state, dispatch);
  return false;
};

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

/**
 * A signature shown as it will be sent, read through the editor's schema like everything written, so only
 * what a signature can hold is drawn.
 */
export function SignaturePreview({ html, className }: { html: string; className?: string }) {
  const holder = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const element = holder.current;
    if (!element) return;
    element.replaceChildren(DOMSerializer.fromSchema(schema).serializeFragment(documentFromHtml(html).content));
  }, [html]);
  return <div ref={holder} className={className} />;
}

export default function MailEditor({
  initial,
  initialHtml,
  label,
  onFiles,
  onChange,
  signature,
  pictures,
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
  /** A message's Signature button: whether its From has one, and what pressing it does. */
  signature?: { available: boolean; onToggle: () => void };
  /** Writing a signature: where its pictures are kept, and what to say while one is on its way. */
  pictures?: PictureUploads;
  ref?: Ref<MailEditorHandle>;
}) {
  const mount = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView | null>(null);
  const picker = useRef<HTMLInputElement>(null);
  const dropped = useRef(onFiles);
  dropped.current = onFiles;
  const changed = useRef(onChange);
  changed.current = onChange;
  // What the buttons show: whether there's a signature, and the picture chosen, if one is.
  const [signed, setSigned] = useState(false);
  const [chosen, setChosen] = useState<{ width: number; alt: string } | null>(null);
  const [adding, setAdding] = useState(false);
  const [images, setImages] = useState(0);
  // Pictures on their way, for what saves the signature to wait for.
  const arriving = useRef<Promise<void>>(Promise.resolve());
  const busy = useRef(pictures?.onBusy);
  busy.current = pictures?.onBusy;
  useEffect(() => busy.current?.(adding), [adding]);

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
            // A signature is lines, not paragraphs, which most mail apps space far apart.
            Enter: pictures ? lineBreak : chainCommands(breakInSignature, splitListItem(nodes.list_item)),
            "Shift-Enter": lineBreak,
            Tab: sinkListItem(nodes.list_item),
            "Shift-Tab": liftListItem(nodes.list_item),
          }),
          keymap(baseKeymap),
        ],
      }),
      attributes: { class: "mail-editor-text", role: "textbox", "aria-multiline": "true", "aria-label": label },
      dispatchTransaction(this: EditorView, transaction) {
        this.updateState(this.state.apply(transaction));
        noticed(this.state);
        if (transaction.docChanged) changed.current?.();
      },
      // Files are taken as they're dropped, below; none reach the text to be opened by the browser.
      handleDrop: (_view, event) => ((event as DragEvent).dataTransfer?.files.length ?? 0) > 0,
    });
    view.current = editor;
    noticed(editor.state);
    return () => {
      editor.destroy();
      view.current = null;
    };
    // Written into once, as it opens: what's typed after that is the editor's own.
  }, []);

  function noticed(state: EditorState) {
    setSigned(signatureIn(state.doc) !== null);
    const { selection } = state;
    setChosen(
      selection instanceof NodeSelection && selection.node.type === nodes.image
        ? { width: selection.node.attrs.width as number, alt: selection.node.attrs.alt as string }
        : null,
    );
    // Writing a signature: the add button stops at five, which is all the host keeps.
    if (pictures) setImages(imagesIn(state.doc));
  }

  useImperativeHandle(ref, () => ({
    value: () => {
      const doc = view.current?.state.doc ?? documentOf([]);
      const text = textOf(doc);
      return { html: htmlOf(doc.content), text, empty: text.trim() === "" };
    },
    focus: () => view.current?.focus(),
    signature: () => {
      const doc = view.current?.state.doc;
      const found = doc && signatureIn(doc);
      return found ? htmlOf(found.node.content) : null;
    },
    setSignature: (html) => {
      const editor = view.current;
      if (!editor) return null;
      const { state } = editor;
      const found = signatureIn(state.doc);
      const replacement = html === null ? null : signatureOf(html);
      let transaction = state.tr;
      if (found && replacement) transaction = transaction.replaceWith(found.pos, found.pos + found.node.nodeSize, replacement);
      else if (found) transaction = transaction.delete(found.pos, found.pos + found.node.nodeSize);
      else if (replacement) transaction = transaction.insert(signaturePlace(state.doc), replacement);
      if (transaction.docChanged) editor.dispatch(transaction);
      return replacement ? htmlOf(replacement.content) : null;
    },
    settled: () => arriving.current,
  }));

  /** Changes the picture chosen: its width, or its description. */
  function setPicture(attrs: { width?: number; alt?: string }) {
    const editor = view.current;
    if (!editor || !(editor.state.selection instanceof NodeSelection)) return;
    const { from, node } = editor.state.selection;
    if (node.type !== nodes.image) return;
    const transaction = editor.state.tr.setNodeMarkup(from, null, { ...node.attrs, ...attrs });
    editor.dispatch(transaction.setSelection(NodeSelection.create(transaction.doc, from)));
    editor.focus();
  }

  function describe() {
    const given = window.prompt("Describe the picture, for people who can’t see it", chosen?.alt ?? "");
    if (given !== null) setPicture({ alt: given.trim().slice(0, 200) });
  }

  function addPicture(file: File | undefined) {
    if (picker.current) picker.current.value = "";
    if (!file || !pictures) return;
    const adding = arriving.current.then(() => add(file, pictures));
    arriving.current = adding;
  }

  async function add(file: File, pictures: PictureUploads) {
    const editor = view.current;
    if (!editor) return;
    if (imagesIn(editor.state.doc) >= MOST_PICTURES) {
      pictures.onProblem("A signature can have up to 5 pictures.");
      return;
    }
    setAdding(true);
    try {
      const src = await pictures.upload(file);
      const current = view.current;
      if (!current) return;
      if (imagesIn(current.state.doc) >= MOST_PICTURES) {
        pictures.onProblem("A signature can have up to 5 pictures.");
        return;
      }
      const picture = nodes.image.create({ src, alt: "", width: 200 });
      const transaction = current.state.tr.replaceSelectionWith(picture, false);
      current.dispatch(transaction.scrollIntoView());
      current.focus();
    } catch (failure) {
      pictures.onProblem(failure instanceof Error ? failure.message : "Couldn’t add that picture.");
    } finally {
      setAdding(false);
    }
  }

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
        {!pictures && (
          <>
            {button("Bulleted list", <List size={16} />, () => run(view.current, wrapInList(nodes.bullet_list)))}
            {button("Numbered list", <ListOrdered size={16} />, () => run(view.current, wrapInList(nodes.ordered_list)))}
            {button("Quote", <Quote size={16} />, () => run(view.current, toggleQuote))}
          </>
        )}
        {pictures && (
          <>
            <button
              type="button"
              className="icon-button"
              aria-label="Add a picture"
              title={images >= MOST_PICTURES ? "A signature can have up to 5 pictures" : "Add a picture"}
              disabled={adding || images >= MOST_PICTURES}
              onMouseDown={(event) => event.preventDefault()}
              onClick={() => picker.current?.click()}
            >
              {adding ? <LoaderCircle className="spin" size={16} /> : <ImagePlus size={16} />}
            </button>
            <input
              ref={picker}
              type="file"
              accept="image/png,image/jpeg,image/gif,image/webp"
              hidden
              aria-label="Picture to add"
              onChange={(event) => addPicture(event.target.files?.[0])}
            />
          </>
        )}
        {chosen && (
          <div className="mail-editor-picture" role="group" aria-label="Picture">
            {PICTURE_WIDTHS.map((size) => (
              <button
                key={size.width}
                type="button"
                className="mail-editor-size"
                aria-label={size.name}
                title={size.name}
                aria-pressed={chosen.width === size.width}
                onMouseDown={(event) => event.preventDefault()}
                onClick={() => setPicture({ width: size.width })}
              >
                {size.short}
              </button>
            ))}
            {button("Description", <Text size={16} />, describe)}
            {button("Remove picture", <Trash2 size={16} />, () => run(view.current, (state, dispatch) => {
              if (dispatch) dispatch(state.tr.deleteSelection());
              return true;
            }))}
          </div>
        )}
        {signature && (
          <button
            type="button"
            className="icon-button mail-editor-signature"
            aria-label="Signature"
            title={signature.available ? "Signature" : "No signature for this address"}
            aria-pressed={signed}
            disabled={!signature.available && !signed}
            onMouseDown={(event) => event.preventDefault()}
            onClick={signature.onToggle}
          >
            <Signature size={16} />
          </button>
        )}
      </div>
      <div ref={mount} />
    </div>
  );
}
