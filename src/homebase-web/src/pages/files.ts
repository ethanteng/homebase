import type { Node as PageNode } from "prosemirror-model";
import { allowedLink } from "./urls";

// Files attached to a page (docs/notes.md, Files). In the page each is an ordinary link to something in the folder
// that's the page's own, "Lisbon in March files", so a page is still a page wherever it's opened. Here it's shown as
// the file it is, in the words and again at the foot of the page.

/** The two safe components of a relative attachment address. */
function attachmentParts(href: string | null): { folder: string; name: string } | null {
  const parts = /^(?:\.\/)?([^/?#]+)\/([^/?#]+)$/.exec(allowedLink(href) ?? "");
  if (!parts) return null;
  try {
    const [folder, name] = parts.slice(1).map(decodeURIComponent);
    return folder.endsWith(" files") && folder.length > 6 && !name.startsWith(".") && !/[/\\]/.test(folder + name) ? { folder, name } : null;
  } catch {
    return null;
  }
}

/** The name a link leads to in a companion folder, optionally restricted to this page's own folder. */
export function attachedName(href: string | null, companion?: string | null): string | null {
  const parts = attachmentParts(href);
  return parts && (companion === undefined || parts.folder === companion) ? parts.name : null;
}

/** The companion folder named by a confirmed attachment address. */
export function folderOfAttachment(href: string): string | null {
  return attachmentParts(href)?.folder ?? null;
}

/** The companion folder of a page whose actual file name is known. */
export function attachmentFolderOf(path: string | null): string | null {
  if (!path || /^\.shared\/[^/]+$/.test(path)) return null;
  const filename = path.slice(path.lastIndexOf("/") + 1);
  const dot = filename.lastIndexOf(".");
  return dot > 0 ? filename.slice(0, dot) + " files" : null;
}

/** A file attached to a page: what the page calls it by, and its own name. */
export interface Attached {
  href: string;
  name: string;
}

/** What's attached to a page, in the order it comes to it, and each once however often it's mentioned. */
export function attachedTo(doc: PageNode): Attached[] {
  const found = new Map<string, Attached>();
  doc.descendants((node) => {
    if (node.type.name !== "file") return;
    const href = node.attrs.href as string;
    if (!found.has(href)) found.set(href, { href, name: attachedName(href) ?? (node.attrs.name as string) });
  });
  return [...found.values()];
}
