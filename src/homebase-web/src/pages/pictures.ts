import type { Node as PageNode } from "prosemirror-model";
import { Plugin, PluginKey } from "prosemirror-state";
import type { EditorState, Transaction } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { pageSchema } from "./schema";

// Pictures on their way into a note (docs/notes.md, Pictures). Each is shown where it's going while it
// uploads, beside the page rather than in it, so a page saved meanwhile never names a picture that isn't
// there yet. It's in the note once it's arrived.

/** A picture on its way: what it is, and why it isn't coming, if it isn't. */
export interface Arriving {
  id: string;
  file: File;
  /** The picture itself, to show meanwhile, where this browser can draw it. */
  preview: string | null;
  failed: string | null;
}

/** What to pick from, for choosing a picture: what the host takes (Homebase.Core/Notes/NotePictures). */
export const PICTURES = "image/jpeg,image/png,image/gif,image/webp,image/avif,image/heic,image/heif,.heic,.heif";

/** Whether a file is a picture the host takes. A browser may not know a HEIC for one, but its name says. */
export const isPicture = (file: File) =>
  /^image\/(jpeg|png|gif|webp|avif|heic|heif)$/.test(file.type) || (file.type === "" && /\.(heic|heif|avif)$/i.test(file.name));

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

type Placing = { show: Arriving; at?: number } | { drop: string };
const places = new PluginKey<DecorationSet>("arriving pictures");

/** Shows pictures where they're going, keeping their places as the page is typed in around them. */
export function arrivingPictures(act: { retry: (id: string) => void; forget: (id: string) => void }): Plugin<DecorationSet> {
  const draw = (picture: Arriving) => () => {
    const box = document.createElement("div");
    box.className = `page-arriving${picture.failed === null ? "" : " failed"}`;
    if (picture.preview !== null) {
      const image = document.createElement("img");
      image.src = picture.preview;
      image.alt = "";
      box.append(image);
    }
    const said = document.createElement("span");
    said.setAttribute("role", picture.failed === null ? "status" : "alert");
    said.textContent = picture.failed ?? `Adding ${picture.file.name || "picture"}…`;
    box.append(said);
    if (picture.failed !== null)
      for (const [words, does] of [["Try again", act.retry], ["Remove", act.forget]] as const) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "button secondary";
        button.textContent = words;
        button.addEventListener("click", () => does(picture.id));
        box.append(button);
      }
    return box;
  };
  const shownAt = (at: number, picture: Arriving) =>
    Decoration.widget(at, draw(picture), {
      id: picture.id,
      picture,
      side: 1,
      key: `${picture.id}:${picture.preview === null ? "" : "shown"}:${picture.failed ?? ""}`,
      stopEvent: () => true,
      ignoreSelection: true,
    });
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
          if (was && picture) set = set.add(tr.doc, [shownAt(afterBlock(now, tr.mapping.map(was.from)), picture)]);
        }
        const placing = tr.getMeta(places) as Placing | undefined;
        if (!placing) return set;
        const id = "drop" in placing ? placing.drop : placing.show.id;
        const there = set.find(undefined, undefined, (spec) => spec.id === id);
        // Read first: taking out one that's in a list or a quote empties what was found.
        const was = there[0]?.from;
        const left = set.remove(there);
        if ("drop" in placing) return left;
        const at = was ?? placing.at;
        if (at === undefined) return left;
        const { show } = placing;
        return left.add(tr.doc, [shownAt(at, show)]);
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

export const showArriving = (tr: Transaction, show: Arriving, at?: number) => tr.setMeta(places, { show, at } satisfies Placing);
export const dropArriving = (tr: Transaction, id: string) => tr.setMeta(places, { drop: id } satisfies Placing);

/**
 * Puts a picture that's arrived where it was shown, in a paragraph of its own: the empty one ahead of it,
 * if there is one. Null when its place has gone, taken out along with what was around it.
 */
export function putPicture(state: EditorState, id: string, src: string): Transaction | null {
  const [there] = places.getState(state)?.find(undefined, undefined, (spec) => spec.id === id) ?? [];
  if (!there) return null;
  const tr = dropArriving(state.tr, id);
  const where = state.doc.resolve(there.from);
  const paragraph = pageSchema.nodes.paragraph;
  const picture: PageNode = paragraph.create(null, pageSchema.nodes.image.create({ src }));
  const ahead = where.nodeBefore;
  const from = ahead?.type === paragraph && ahead.content.size === 0 && where.parent.childCount > 1 ? there.from - ahead.nodeSize : there.from;
  // Somewhere to go on typing, under it.
  const after = where.nodeAfter ? [picture] : [picture, paragraph.create()];
  return tr.replaceWith(from, there.from, after);
}
