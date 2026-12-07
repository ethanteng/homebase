import { useEffect, useState } from "react";
import type { RefObject } from "react";
import { LoaderCircle, Search } from "lucide-react";
import type { ChatGif, ChatGifSettings } from "./chatApi";
import { Popover } from "./ChatReactions";

/** How long after the last key a search is sent, so a word typed is one search and not one for each letter. */
const SEARCH_PAUSE_MS = 350;
const PAGE = 24;

/** One of GIPHY's renditions of a GIF, as its API gives it: sizes come as text. */
interface Rendition {
  url?: string;
  webp?: string;
  width?: string;
  height?: string;
}

interface GiphyGif {
  id: string;
  title?: string;
  username?: string;
  user?: { username?: string } | null;
  images: { fixed_height?: Rendition; fixed_width_small?: Rendition; fixed_height_small?: Rendition };
}

/** The picture to show and send, as GIPHY gave it, and unchanged: WebP where there is one, as it's smaller. */
function picture(rendition: Rendition | undefined): { url: string; width: number; height: number } | null {
  const url = rendition?.webp || rendition?.url;
  const width = Number(rendition?.width);
  const height = Number(rendition?.height);
  if (!url || !(width > 0) || !(height > 0)) return null;
  return { url, width, height };
}

/** A GIF as it's sent: what GIPHY gave for it, for the host to check (docs/chat.md, GIFs). */
function chosen(gif: GiphyGif): ChatGif | null {
  const shown = picture(gif.images.fixed_height);
  if (!shown) return null;
  return {
    id: gif.id,
    url: shown.url,
    width: shown.width,
    height: shown.height,
    title: gif.title?.trim() || null,
    user: gif.user?.username || gif.username || null,
  };
}

/**
 * Choosing a GIF (docs/chat.md, GIFs): searched straight from the browser to GIPHY, as GIPHY requires,
 * with what's trending until something is typed. Nothing goes to GIPHY but the key, the words searched
 * and the rating: no id for the person, and no word of what's shown or chosen.
 */
export default function GifPicker({
  anchor,
  settings,
  onChoose,
  onClose,
}: {
  anchor: RefObject<HTMLElement | null>;
  settings: ChatGifSettings;
  onChoose: (gif: ChatGif) => void;
  onClose: () => void;
}) {
  const [query, setQuery] = useState("");
  const [gifs, setGifs] = useState<GiphyGif[] | null>(null);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const words = query.trim();
    const timer = window.setTimeout(
      () => {
        const parameters = new URLSearchParams({ api_key: settings.web ?? "", limit: String(PAGE), rating: settings.rating });
        if (words) parameters.set("q", words);
        fetch(`https://api.giphy.com/v1/gifs/${words ? "search" : "trending"}?${parameters}`, {
          signal: controller.signal,
          credentials: "omit",
          referrerPolicy: "no-referrer",
        })
          .then(async (response) => {
            if (response.status === 429) throw new Error("GIPHY has had all the searches it takes for now. Try again in a while.");
            if (response.status === 401 || response.status === 403)
              throw new Error("GIPHY turned down this copy of Uncloud’s key, so GIFs can’t be searched right now.");
            if (!response.ok) throw new Error("GIPHY didn’t answer. Try again.");
            const answer = (await response.json()) as { data?: GiphyGif[] };
            setGifs(answer.data ?? []);
            setProblem("");
          })
          .catch((failure: unknown) => {
            if (controller.signal.aborted) return;
            setProblem(failure instanceof Error && failure.message.startsWith("GIPHY") ? failure.message : "Uncloud couldn’t reach GIPHY.");
          });
      },
      words ? SEARCH_PAUSE_MS : 0,
    );
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [query, settings.web, settings.rating]);

  return (
    <Popover anchor={anchor} label="Choose a GIF" className="chat-gif-picker" onClose={onClose}>
      <div className="chat-picker-search">
        <Search size={15} aria-hidden="true" />
        <input
          type="search"
          value={query}
          placeholder="Search GIPHY"
          aria-label="Search GIPHY"
          autoFocus
          onChange={(event) => setQuery(event.target.value)}
        />
      </div>
      <div className="chat-gif-scroll">
        {problem ? (
          <p className="muted chat-picker-note">{problem}</p>
        ) : gifs === null ? (
          <div className="chat-picker-note" role="status">
            <LoaderCircle className="spin" size={18} />
          </div>
        ) : gifs.length === 0 ? (
          <p className="muted chat-picker-note">No GIFs for that. Try other words.</p>
        ) : (
          <div className="chat-gif-grid">
            {gifs.map((gif) => {
              const small = picture(gif.images.fixed_width_small ?? gif.images.fixed_height_small);
              const sent = chosen(gif);
              if (!small || !sent) return null;
              return (
                <button
                  key={gif.id}
                  type="button"
                  className="chat-gif-choice"
                  aria-label={sent.title ?? "GIF"}
                  title={sent.title ?? undefined}
                  onClick={() => onChoose(sent)}
                >
                  <img src={small.url} alt="" width={small.width} height={small.height} loading="lazy" referrerPolicy="no-referrer" />
                </button>
              );
            })}
          </div>
        )}
      </div>
      <p className="chat-giphy">Powered by GIPHY</p>
    </Popover>
  );
}
