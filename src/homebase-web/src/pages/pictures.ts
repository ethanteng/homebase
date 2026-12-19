import type { Node as PageNode } from "prosemirror-model";
import { Plugin, PluginKey } from "prosemirror-state";
import type { EditorState, Transaction } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { pageSchema } from "./schema";

// Pictures and files on their way into a note (docs/notes.md, Pictures and Files). Each is shown where it's going
// while it uploads, beside the page rather than in it, so a page saved meanwhile never names one that isn't there
// yet. It's in the note once it's arrived.

/** A file that's in My files already, to be copied from there. */
export interface MyFile {
  path: string;
  name: string;
  size: number;
}

/** A picture or a file on its way: what it is, and why it isn't coming, if it isn't. */
export interface Arriving {
  id: string;
  what: "picture" | "file";
  name: string;
  from: File | MyFile;
  /** The picture itself, to show meanwhile, where this browser can draw it. */
  preview: string | null;
  failed: string | null;
}

/**
 * Whether a file is a picture the host shows (Homebase.Core/Notes/NotePictures). A browser may not know a HEIC for one,
 * but its name says.
 */
export const isPicture = (file: File | MyFile) =>
  file instanceof File
    ? /^image\/(jpeg|png|gif|webp|avif|heic|heif)$/.test(file.type) || (file.type === "" && /\.(heic|heif|avif)$/i.test(file.name))
    : /\.(jpe?g|png|gif|webp|avif|heic|heif)$/i.test(file.name);

const DRAWN = /^image\/(jpeg|png|gif|webp|avif)$/;
/** A larger one is shown by its name while it uploads. */
const LARGEST_SHOWN = 12 * 1024 * 1024;

/** A picture as an address of its own, the only way the app's policy lets one be shown that isn't on the host. */
export function previewOf(file: File): Promise<string | null> {
  if (!DRAWN.test(file.type) || file.size > LARGEST_SHOWN) return Promise.resolve(null);
  return new Promise((resolve) => {
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === "string" ? reader.result : null);
    reader.onerror = () => resolve(null);
    reader.readAsDataURL(file);
  });
}

/** One let go of can leave something this long where it was shown, which whatever else was on its way there goes after. */
type Placing = { show: Arriving; at?: number } | { drop: string; left?: number };
const places = new PluginKey<DecorationSet>("arriving pictures");

/** Shows pictures where they're going, keeping their places as the page is typed in around them. */
export function arrivingPictures(act: { retry: (id: string) => void; forget: (id: string) => void }): Plugin<DecorationSet> {
  const draw = (picture: Arriving, inWords: boolean) => () => {
    const box = document.createElement(inWords ? "span" : "div");
    box.className = `page-arriving${inWords ? " in-words" : ""}${picture.failed === null ? "" : " failed"}`;
    if (picture.preview !== null) {
      const image = document.createElement("img");
      image.src = picture.preview;
      image.alt = "";
      box.append(image);
    }
    const said = document.createElement("span");
    said.setAttribute("role", picture.failed === null ? "status" : "alert");
    // Why one isn't coming may not say which it is.
    said.textContent = picture.failed === null ? `Adding ${picture.name || picture.what}…`
      : picture.what === "file" ? `${picture.name}: ${picture.failed}` : picture.failed;
    box.append(said);
    const offered = picture.failed !== null ? ([["Try again", act.retry], ["Remove", act.forget]] as const)
      : picture.what === "file" ? ([["Cancel", act.forget]] as const) : [];
    for (const [words, does] of offered) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "button secondary";
      button.textContent = words;
      button.addEventListener("click", () => does(picture.id));
      box.append(button);
    }
    return box;
  };
  const shownAt = (doc: PageNode, at: number, picture: Arriving) => {
    const inWords = doc.resolve(at).parent.inlineContent;
    return Decoration.widget(at, draw(picture, inWords), {
      id: picture.id,
      picture,
      // What's typed on from where a file was added goes after it, as it would once it's there.
      side: inWords ? -1 : 1,
      key: `${picture.id}:${picture.preview === null ? "" : "shown"}:${picture.failed ?? ""}:${inWords}`,
      stopEvent: () => true,
      ignoreSelection: true,
    });
  };
  return new Plugin<DecorationSet>({
    key: places,
    state: {
      init: () => DecorationSet.empty,
      apply(tr, before, _, now) {
        const lost: string[] = [];
        let set = before.map(tr.mapping, tr.doc, { onRemove: (spec) => lost.push(spec.id as string) });
        // What was around one has gone, as when the paragraphs either side of it are joined. It's still coming,
        // so it's shown after what's there now.
        for (const id of lost) {
          const [was] = before.find(undefined, undefined, (spec) => spec.id === id);
          const picture = (was?.spec as { picture?: Arriving } | undefined)?.picture;
          if (was && picture) set = set.add(tr.doc, [shownAt(tr.doc, afterBlock(now, tr.mapping.map(was.from)), picture)]);
        }
        const placing = tr.getMeta(places) as Placing | undefined;
        if (!placing) return set;
        const id = "drop" in placing ? placing.drop : placing.show.id;
        const there = set.find(undefined, undefined, (spec) => spec.id === id);
        // Read first: taking out one that's in a list or a quote empties what was found.
        const was = there[0]?.from;
        let left = set.remove(there);
        if ("drop" in placing) {
          if (was === undefined || !placing.left) return left;
          const after = left.find(was, was).filter((one) => one.from === was);
          const pictures = after.map((one) => (one.spec as { picture: Arriving }).picture);
          left = left.remove(after);
          return left.add(tr.doc, pictures.map((picture) => shownAt(tr.doc, was + placing.left!, picture)));
        }
        const at = was ?? placing.at;
        if (at === undefined) return left;
        const { show } = placing;
        return left.add(tr.doc, [shownAt(tr.doc, at, show)]);
      },
    },
    props: { decorations: (state) => places.getState(state) },
  });
}

/** Where a picture goes that's added at some place in the page: after the paragraph or heading that's at. */
export function afterBlock(state: EditorState, at: number): number {
  const where = state.doc.resolve(Math.min(Math.max(at, 0), state.doc.content.size));
  for (let depth = where.depth; depth > 0; depth--) if (where.node(depth).isTextblock) return where.after(depth);
  return where.pos;
}

/** Where a file goes that's added at some place in the page: there, among the words, or after what it can't be in. */
export function inWords(state: EditorState, at: number): number {
  const where = state.doc.resolve(Math.min(Math.max(at, 0), state.doc.content.size));
  return where.parent.type === pageSchema.nodes.paragraph ? where.pos : afterBlock(state, at);
}

export const showArriving = (tr: Transaction, show: Arriving, at?: number) => tr.setMeta(places, { show, at } satisfies Placing);
export const dropArriving = (tr: Transaction, id: string, left?: number) => tr.setMeta(places, { drop: id, left } satisfies Placing);

const placeOf = (state: EditorState, id: string) =>
  places.getState(state)?.find(undefined, undefined, (spec) => spec.id === id)[0]?.from ?? null;

/**
 * Puts a picture that's arrived where it was shown, in a paragraph of its own: the empty one ahead of it,
 * if there is one. Null when its place has gone, taken out along with what was around it.
 */
export function putPicture(state: EditorState, id: string, src: string): Transaction | null {
  const at = placeOf(state, id);
  return at === null ? null : putLine(dropArriving(state.tr, id), at, pageSchema.nodes.image.create({ src }));
}

/** Puts something in a line of its own between others, in place of an empty one ahead of it. */
function putLine(tr: Transaction, at: number, what: PageNode): Transaction {
  const where = tr.doc.resolve(at);
  const paragraph = pageSchema.nodes.paragraph;
  const line: PageNode = paragraph.create(null, what);
  const ahead = where.nodeBefore;
  const from = ahead?.type === paragraph && ahead.content.size === 0 && where.parent.childCount > 1 ? at - ahead.nodeSize : at;
  // Somewhere to go on typing, under it.
  const after = where.nodeAfter ? [line] : [line, paragraph.create()];
  return tr.replaceWith(from, at, after);
}

/**
 * Puts a file that's arrived where it was shown: among the words there, kept apart from those either side of it, or
 * in a line of its own. Null when its place has gone.
 */
export function putFile(state: EditorState, id: string, href: string, name: string): Transaction | null {
  const at = placeOf(state, id);
  if (at === null) return null;
  const file = pageSchema.nodes.file.create({ href, name });
  const where = state.doc.resolve(at);
  if (!where.parent.inlineContent) return putLine(dropArriving(state.tr, id), at, file);
  const { nodeBefore, nodeAfter } = where;
  const apart = (node: PageNode | null, edge: RegExp) => node !== null && node.type !== pageSchema.nodes.hard_break && !edge.test(node.text ?? "");
  const put = [
    ...(apart(nodeBefore, /[\s([{“‘"']$/) ? [pageSchema.text(" ")] : []),
    file,
    // And somewhere to go on typing from.
    ...(nodeAfter === null || apart(nodeAfter, /^[\s.,;:!?)\]}”’"']/) ? [pageSchema.text(" ")] : []),
  ];
  const long = put.reduce((size, node) => size + node.nodeSize, 0);
  return dropArriving(state.tr, id, long).insert(at, put);
}
