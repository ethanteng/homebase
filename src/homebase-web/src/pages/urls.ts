// Where a link or a picture in a page leads. A page is somebody else's markup — an export, or a page
// saved from the web — so every address in it is checked here before the app does anything with it,
// and the same rules as the server's (Homebase.Core/Pages) decide what's kept when a page is saved.

/** Takes out spaces and control characters, which browsers ignore inside a scheme: "java script:" is "javascript:". */
export function squash(value: string): string {
  let kept = "";
  for (const character of value) if (character > " " && !/\p{Cc}/u.test(character)) kept += character;
  return kept;
}

/** A path as a browser reads one: tabs and line breaks out, spaces at the ends trimmed, the rest kept. */
function tidy(value: string): string | null {
  const path = value.replace(/[\t\n\r]/g, "").replace(/^ +| +$/g, "");
  return path.length === 0 || /\p{Cc}/u.test(path) ? null : path;
}

function hasScheme(clean: string, ...schemes: string[]): boolean {
  const lower = clean.toLowerCase();
  return schemes.some((scheme) => lower.startsWith(scheme));
}

/** A path from the page to something beside it, or a place in the page: no scheme, and never from the top. */
function relative(clean: string): boolean {
  if (clean.length === 0 || clean.startsWith("/") || clean.includes("\\")) return false;
  const colon = clean.indexOf(":");
  const stop = clean.search(/[/?#]/);
  return colon < 0 || (stop >= 0 && stop < colon);
}

/** A link as it may be kept: to the web, email or a phone, or a path beside the page. Null for anything else. */
export function allowedLink(value: string | null): string | null {
  if (value === null) return null;
  const clean = squash(value);
  if (hasScheme(clean, "http:", "https:", "mailto:", "tel:")) return clean;
  return relative(clean) ? tidy(value) : null;
}

// Pictures written into the page itself. However large, they're within the most a page can be,
// which the server holds a saved page to.
const EMBEDDED = /^data:image\/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=]+$/i;

/** A picture as it may be kept: beside the page, written into it, or on the web. Null for anything else. */
export function allowedPicture(value: string | null): string | null {
  if (value === null) return null;
  const clean = squash(value);
  if (hasScheme(clean, "http:", "https:")) return clean;
  if (EMBEDDED.test(clean)) return clean;
  return relative(clean) && !clean.startsWith("#") ? tidy(value) : null;
}

/**
 * Where a path in a page leads, from the page's own place, or null when it leads nowhere a page can
 * reach: out of the folder, to a hidden name, or anywhere that isn't a path. Each part is decoded
 * once, as a browser would. The server checks again whatever it's asked for.
 */
export function resolvePath(pagePath: string, link: string): string | null {
  const cut = link.search(/[?#]/);
  const path = cut < 0 ? link : link.slice(0, cut);
  if (path.length === 0 || path.startsWith("/") || path.includes("\\") || /\p{Cc}/u.test(path)) return null;
  const colon = path.indexOf(":");
  const slash = path.indexOf("/");
  if (colon >= 0 && (slash < 0 || colon < slash)) return null;

  const parts = pagePath.split("/").filter((part) => part.length > 0);
  parts.pop();
  for (const raw of path.split("/")) {
    let part: string;
    try {
      part = decodeURIComponent(raw);
    } catch {
      return null;
    }
    if (part.length === 0 || part === ".") continue;
    if (part === "..") {
      if (parts.length === 0) return null;
      parts.pop();
      continue;
    }
    if (part.startsWith(".") || part.includes("/") || part.includes("\\") || /\p{Cc}/u.test(part)) return null;
    parts.push(part);
  }
  return parts.length === 0 ? null : parts.join("/");
}

/** What a kept link is, for following it. */
export type LinkTarget =
  | { kind: "web"; href: string }
  | { kind: "place" }
  | { kind: "path"; path: string };

export function linkTarget(pagePath: string, href: string): LinkTarget | null {
  const clean = squash(href);
  if (hasScheme(clean, "http:", "https:", "mailto:", "tel:")) return { kind: "web", href: clean };
  if (clean.startsWith("#")) return { kind: "place" };
  const path = resolvePath(pagePath, href);
  return path === null ? null : { kind: "path", path };
}

/**
 * Whether a link to the web reads like one to something here: a note, a file or a folder, by the address it opens at. The
 * host says whether it is, since it's the one that knows what it's reached by.
 */
export function looksLikeOurs(href: string): boolean {
  let address: URL;
  try {
    address = new URL(href);
  } catch {
    return false;
  }
  if (!/^https?:$/.test(address.protocol)) return false;
  return address.pathname === "/"
    ? address.hash.length > 1 && ["", "?note", "?note=", "?file", "?file="].includes(address.search)
    : ["/api/files/file", "/api/files/download"].includes(address.pathname);
}

/** What a kept picture is, for showing it. Pictures on the web are never fetched: the page could be told when it's read. */
export type PictureSource = { kind: "web" } | { kind: "embedded"; src: string } | { kind: "path"; path: string };

export function pictureSource(pagePath: string, src: string): PictureSource | null {
  const clean = squash(src);
  if (hasScheme(clean, "http:", "https:")) return { kind: "web" };
  if (EMBEDDED.test(clean)) return { kind: "embedded", src: clean };
  const path = resolvePath(pagePath, src);
  return path === null ? null : { kind: "path", path };
}

export function isPage(path: string): boolean {
  return /\.html?$/i.test(path);
}

// The kinds the server shows in the page rather than only downloading (Homebase.Core/Sharing/SharePreview).
const SHOWN = new Set([
  "jpg", "jpeg", "png", "gif", "webp", "avif", "bmp", "heic", "heif", "mp4", "m4v", "mov", "webm", "ogv",
  "mp3", "m4a", "aac", "wav", "flac", "ogg", "oga", "opus", "pdf", "txt", "md", "markdown", "csv", "tsv", "log", "json",
]);

/** Whether a file of this name can be opened in the browser rather than downloaded. */
export function shown(path: string): boolean {
  const dot = path.lastIndexOf(".");
  return dot >= 0 && SHOWN.has(path.slice(dot + 1).toLowerCase());
}
