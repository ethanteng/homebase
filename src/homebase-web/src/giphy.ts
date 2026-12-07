/**
 * GIPHY, as the web app reaches it (docs/chat.md, GIFs): straight from the browser, never through the
 * host, as GIPHY requires, with this app's own key and nothing about the person asking. A GIF sent in
 * a message is kept as GIPHY's id for it, never the address of its picture, which GIPHY's rules don't
 * allow keeping: the picture is asked for by id when the GIF is shown, so one GIPHY has taken down
 * stops being shown.
 */

/** One of GIPHY's renditions of a GIF, as its API gives it: sizes come as text. */
export interface Rendition {
  url?: string;
  webp?: string;
  width?: string;
  height?: string;
}

export interface GiphyGif {
  id: string;
  title?: string;
  username?: string;
  user?: { username?: string } | null;
  images: { fixed_height?: Rendition; fixed_width_small?: Rendition; fixed_height_small?: Rendition };
}

/** A picture to show: the address GIPHY gave for it, unchanged, and its size. */
export interface Picture {
  url: string;
  width: number;
  height: number;
}

/** The picture to show, as GIPHY gave it: WebP where there is one, as it's smaller. */
export function picture(rendition: Rendition | undefined): Picture | null {
  const url = rendition?.webp || rendition?.url;
  const width = Number(rendition?.width);
  const height = Number(rendition?.height);
  if (!url || !(width > 0) || !(height > 0)) return null;
  return { url, width, height };
}

/** What a GIF in a message is now: its picture, gone from GIPHY, or not to be had (GIPHY unreachable). */
export type Looked = { picture: Picture } | { gone: true } | { failed: true };

const BATCH_MS = 20;
/** How many ids GIPHY takes in one request. */
const MOST_IDS = 100;

// Asked for in this page, so each GIF is asked for once while the page is open, however often it's drawn.
const asked = new Map<string, Promise<Looked>>();
let waiting: { key: string; id: string; settle: (looked: Looked) => void }[] = [];
let timer: number | null = null;

function send(batch: typeof waiting) {
  const byKey = new Map<string, typeof waiting>();
  for (const one of batch) byKey.set(one.key, [...(byKey.get(one.key) ?? []), one]);
  for (const [key, ones] of byKey)
    for (let start = 0; start < ones.length; start += MOST_IDS) {
      const part = ones.slice(start, start + MOST_IDS);
      const parameters = new URLSearchParams({ api_key: key, ids: part.map((one) => one.id).join(",") });
      fetch(`https://api.giphy.com/v1/gifs?${parameters}`, { credentials: "omit", referrerPolicy: "no-referrer" })
        .then(async (response) => {
          if (!response.ok) throw new Error(String(response.status));
          const answer = (await response.json()) as { data?: GiphyGif[] };
          const found = new Map((answer.data ?? []).map((gif) => [gif.id, picture(gif.images.fixed_height)]));
          for (const one of part) {
            const shown = found.get(one.id);
            one.settle(shown ? { picture: shown } : { gone: true });
          }
        })
        .catch(() => {
          for (const one of part) {
            // Not had this time: asked again the next time it's drawn.
            asked.delete(`${one.key} ${one.id}`);
            one.settle({ failed: true });
          }
        });
    }
}

/**
 * The picture for a GIF sent in a message, asked of GIPHY by id. The GIFs a page shows are asked for
 * together, in as few requests as GIPHY allows.
 */
export function lookUp(id: string, key: string): Promise<Looked> {
  const cached = asked.get(`${key} ${id}`);
  if (cached) return cached;
  const looked = new Promise<Looked>((settle) => {
    waiting.push({ key, id, settle });
    timer ??= window.setTimeout(() => {
      const batch = waiting;
      waiting = [];
      timer = null;
      send(batch);
    }, BATCH_MS);
  });
  asked.set(`${key} ${id}`, looked);
  return looked;
}
