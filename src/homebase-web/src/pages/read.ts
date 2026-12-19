import type { Node as PageNode } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import { fixTables } from "prosemirror-tables";
import { cleanPage, unstyled } from "./clean";
import type { Simplified } from "./clean";
import { pageParser } from "./schema";
import { toXhtml } from "./serialize";

/** What a page Uncloud saved says made it (Homebase.Core/Pages/PageSource). */
const OURS = "Uncloud";

/** A page's markup as the editor's document, and what an edited copy would leave out. */
export function readPage(html: string, attachmentFolder: string | null = null): { doc: PageNode; simplified: Simplified[] } {
  return read(html, false, attachmentFolder);
}

function read(html: string, ours: boolean, attachmentFolder: string | null): { doc: PageNode; simplified: Simplified[] } {
  // Parsed apart from the app, into a document that runs nothing and fetches nothing.
  const document = new DOMParser().parseFromString(unstyled(html), "text/html");
  const typedHere = ours || document.querySelector('meta[name="generator"]')?.getAttribute("content") === OURS;
  const { body, simplified } = cleanPage(document);
  // Every space in a page saved here was typed. Anywhere else, spaces and line breaks are how the file was laid out.
  const doc = pageParser(() => attachmentFolder).parse(body, { preserveWhitespace: typedHere });
  const state = EditorState.create({ doc });
  return { doc: fixTables(state)?.doc ?? doc, simplified };
}

/** What an editor here wrote (`toXhtml`), read again. */
export const readWritten = (content: string, attachmentFolder: string | null = null): PageNode => read(content, true, attachmentFolder).doc;

/**
 * Whether a page says what this does: the same page, or the same once it's been saved and read again,
 * which can leave out what a page doesn't keep.
 */
export function says(page: PageNode, doc: PageNode, attachmentFolder: string | null = null): boolean {
  return page.eq(doc) || page.eq(readWritten(toXhtml(doc), attachmentFolder));
}
