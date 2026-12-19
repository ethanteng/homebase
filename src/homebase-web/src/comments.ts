import { useEffect, useRef, useState } from "react";
import { api, SignedOutError } from "./api";

/**
 * A comment on a file, as whoever is reading it sees it: who wrote it, whether it's the file's
 * owner, whether it's theirs, and, on a page, the passage it's about.
 */
export interface FileComment {
  id: string;
  /** The comment this answers, or null for one that starts a conversation. */
  replyTo: string | null;
  author: string;
  byOwner: boolean;
  /** Whether it's by somebody here that the file is shared with, rather than through a link. */
  byPerson?: boolean;
  /** Whether whoever is reading wrote it: they can delete it. */
  mine: boolean;
  body: string;
  /** The words of a page it's about, with a little of what came before and after, to find them again. */
  quote: string | null;
  prefix: string | null;
  suffix: string | null;
  resolvedAt: string | null;
  resolvedBy: string | null;
  createdAt: string;
}

/** Words picked out of a page to comment on, with a little either side to tell them from the same words elsewhere. */
export interface Passage {
  quote: string;
  prefix: string;
  suffix: string;
}

/** A comment that starts a conversation, with the replies to it, oldest first. */
export interface Thread {
  top: FileComment;
  replies: FileComment[];
}

export interface CommentList {
  comments: FileComment[];
  /** For a file of your own: whether anybody but you can comment on it now, through any link. */
  commenting?: boolean;
}

/**
 * Where comments are read and written: your own files' in My files, under your name; a note's that
 * somebody here shares with you, under your name too; or a link's, under the name somebody gives once
 * and this browser remembers.
 */
export interface CommentHost {
  signer: "owner" | "person" | "visitor";
  list: (path: string, signal?: AbortSignal) => Promise<CommentList>;
  add: (path: string, body: string, author: string, about: { passage?: Passage | null; replyTo?: string | null }) => Promise<FileComment>;
  resolve: (path: string, id: string, resolved: boolean, name: string) => Promise<FileComment>;
  remove: (path: string, id: string) => Promise<void>;
}

const query = (path: string) => new URLSearchParams({ path });

/** Comments on your own files. You sign with your own name, and can resolve and delete any of them. */
export const ownComments: CommentHost = {
  signer: "owner",
  list: (path, signal) => api<CommentList>(`/files/comments?${query(path)}`, { signal }),
  add: (path, body, _author, about) =>
    api<FileComment>(`/files/comments?${query(path)}`, {
      method: "POST",
      body: JSON.stringify({ body, ...about.passage, replyTo: about.replyTo ?? null }),
    }),
  resolve: (path, id, resolved) =>
    api<FileComment>(`/files/comments/${encodeURIComponent(id)}/resolve?${query(path)}`, {
      method: "POST",
      body: JSON.stringify({ resolved }),
    }),
  remove: async (path, id) => {
    await api(`/files/comments/${encodeURIComponent(id)}?${query(path)}`, { method: "DELETE" });
  },
};

/** The same on files somebody here shares with you to comment on, under your own name. Only yours are yours to delete. */
export const personComments: CommentHost = { ...ownComments, signer: "person" };

/** Comments on a link's files, for whoever has a link that lets them comment. */
export function sharedComments(token: string): CommentHost {
  const at = `/shared/${encodeURIComponent(token)}/comments`;
  const headers = () => ({ "X-Uncloud-Commenter": commenterKey() });
  return {
    signer: "visitor",
    list: (path, signal) => api<CommentList>(`${at}?${query(path)}`, { signal, headers: headers() }),
    add: (path, body, author, about) =>
      api<FileComment>(`${at}?${query(path)}`, {
        method: "POST",
        headers: headers(),
        body: JSON.stringify({ body, author, ...about.passage, replyTo: about.replyTo ?? null }),
      }),
    resolve: (path, id, resolved, name) =>
      api<FileComment>(`${at}/${encodeURIComponent(id)}/resolve?${query(path)}`, {
        method: "POST",
        headers: headers(),
        body: JSON.stringify({ resolved, name }),
      }),
    remove: async (path, id) => {
      await api(`${at}/${encodeURIComponent(id)}?${query(path)}`, { method: "DELETE", headers: headers() });
    },
  };
}

const NAME_KEY = "uncloud.commenter.name";
const KEY_KEY = "uncloud.commenter.key";

/** Somewhere to keep things in this browser, or nowhere, in a private window that won't. */
function store(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

/** The name this browser comments with, once somebody has given it. */
export function rememberedName(): string {
  return store()?.getItem(NAME_KEY) ?? "";
}

export function rememberName(name: string) {
  try {
    store()?.setItem(NAME_KEY, name);
  } catch {
    // Asked again next time instead.
  }
}

/** The key this page made, kept for as long as it's open whether or not the browser keeps it too. */
let madeKey: string | null = null;

/**
 * The key this browser's comments carry, which lets it delete them again and nothing else: 32
 * random bytes, made the first time it comments and kept. Somewhere that keeps nothing, such as a
 * browser that refuses storage altogether, it lasts as long as the page, and is the same one every
 * time meanwhile, so what was written can still be deleted.
 */
export function commenterKey(): string {
  const storage = store();
  let kept: string | null = null;
  try {
    kept = storage?.getItem(KEY_KEY) ?? null;
  } catch {
    kept = null;
  }
  if (kept && /^[A-Za-z0-9_-]{43}$/.test(kept)) return kept;
  if (!madeKey) {
    const bytes = crypto.getRandomValues(new Uint8Array(32));
    madeKey = btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
  }
  try {
    storage?.setItem(KEY_KEY, madeKey);
  } catch {
    // Kept for this page only.
  }
  return madeKey;
}

/** Comments gathered into conversations: each that starts one, with its replies, in the order they came. */
export function threadsOf(comments: FileComment[]): Thread[] {
  const threads = new Map<string, Thread>();
  for (const comment of comments) if (!comment.replyTo) threads.set(comment.id, { top: comment, replies: [] });
  for (const comment of comments) if (comment.replyTo) threads.get(comment.replyTo)?.replies.push(comment);
  return [...threads.values()];
}

/** What people have said lately on your files, for Shared links. */
export interface RecentComments {
  unseen: number;
  seenAt: string | null;
  comments: {
    id: string;
    path: string;
    name: string;
    /** Whether the file is still there to open. */
    here: boolean;
    author: string;
    body: string;
    quote: string | null;
    reply: boolean;
    createdAt: string;
  }[];
}

/**
 * How many comments on your files are new since you last looked, for Shared links in the sidebar.
 * Asked once a minute while the page is in sight; the setter lets Shared links say they've been seen.
 */
export function useUnseenComments(who: string | null, onSignedOut: () => void) {
  const [unseen, setUnseen] = useState<number | null>(null);
  const signedOut = useRef(onSignedOut);
  signedOut.current = onSignedOut;

  useEffect(() => setUnseen(null), [who]);

  useEffect(() => {
    if (!who) return;
    const controller = new AbortController();
    const read = () => {
      if (document.hidden) return;
      api<{ unseen: number }>("/comments/unseen", { signal: controller.signal })
        .then((result) => {
          if (!controller.signal.aborted) setUnseen(result.unseen);
        })
        .catch((failure: unknown) => {
          if (failure instanceof SignedOutError && !controller.signal.aborted) signedOut.current();
        });
    };
    read();
    const timer = window.setInterval(read, 60_000);
    document.addEventListener("visibilitychange", read);
    return () => {
      controller.abort();
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", read);
    };
  }, [who]);

  return [unseen, setUnseen] as const;
}
