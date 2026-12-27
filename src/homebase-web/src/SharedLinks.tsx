import { useEffect, useRef, useState } from "react";
import { Check, Copy, ExternalLink, File, Folder, Link2, Link2Off, MessageSquare, RefreshCw, TriangleAlert, X } from "lucide-react";
import { api } from "./api";
import type { ShareAccess, ShareItem, ShareLink, ShareList } from "./api";
import type { RecentComments } from "./comments";
import { accessSaid, ACCESS_NAMES, copyText, describeLink, quoted, ReachNote } from "./LinkParts";

interface Props {
  isAdmin: boolean;
  /** Opens a folder in My files. */
  open: (folder: string) => void;
  /** Opens a file in My files, in the viewer, where its comments are. */
  openFile?: (path: string) => void;
  /** After the comments listed here have been seen, with how many are still new, for the sidebar. */
  onSeen?: (unseen: number) => void;
  onOpenSettings?: () => void;
}

const dateFormat = new Intl.DateTimeFormat(undefined, {
  year: "numeric",
  month: "short",
  day: "numeric",
});
const folderOf = (path: string) => (path.includes("/") ? path.slice(0, path.lastIndexOf("/")) : "");

/** Where one thing a link shares is, said the way My files would. */
function where(item: ShareItem) {
  if (!item.here) return "No longer there";
  const folder = folderOf(item.path);
  return folder ? `In ${folder}` : "In My files";
}

/**
 * Every link this account has made, in one place: what each shares, whether people can download
 * from it, its address to copy again, and a way to turn it off.
 */
export default function SharedLinks({ isAdmin, open, openFile, onSeen, onOpenSettings }: Props) {
  const [list, setList] = useState<ShareList | null>(null);
  const [loadError, setLoadError] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [refresh, setRefresh] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError("");
    api<ShareList>("/shares", { signal: controller.signal })
      .then((result) => {
        if (!controller.signal.aborted) setList(result);
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted)
          setLoadError(failure instanceof Error ? failure.message : "Couldn’t read your links.");
      });
    return () => controller.abort();
  }, [refresh]);

  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(null), 2500);
    return () => window.clearTimeout(timer);
  }, [copied]);

  async function change(link: ShareLink, work: () => Promise<unknown>, said: string) {
    setBusy(link.id);
    setError("");
    setNotice("");
    try {
      await work();
      setList(await api<ShareList>("/shares"));
      setNotice(said);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change.");
    } finally {
      setBusy(null);
    }
  }

  return (
    <>
      <div className="page-heading">
        <div>
          <h1>Shared links</h1>
          <p>Anyone with one of these links can open what it shares, without an account.</p>
        </div>
      </div>
      {list && !list.reachable && list.links.length > 0 && (
        <ReachNote isAdmin={isAdmin} onOpenSettings={onOpenSettings} />
      )}
      {(notice || error) && (
        <div className={`edit-notice${error ? " failed" : ""}`} role={error ? "alert" : "status"}>
          {error ? <TriangleAlert size={16} /> : <Check size={16} />}
          <span>{error || notice}</span>
          <button
            className="icon-button"
            aria-label="Dismiss"
            onClick={() => {
              setError("");
              setNotice("");
            }}
          >
            <X size={16} />
          </button>
        </div>
      )}
      <RecentList openFile={openFile} onSeen={onSeen} />
      <section className="file-panel" aria-label="Shared links" aria-busy={!list && !loadError}>
        {loadError ? (
          <div className="empty-state" role="alert">
            <Link2 size={36} />
            <h2>Couldn’t read your links</h2>
            <p>{loadError}</p>
            <button className="button secondary" onClick={() => setRefresh((value) => value + 1)}>
              Try again
            </button>
          </div>
        ) : !list ? (
          <div className="file-loading" role="status">
            <RefreshCw className="spin" size={23} />
            <span>Opening…</span>
          </div>
        ) : list.links.length === 0 ? (
          <div className="empty-state">
            <Link2 size={38} />
            <h2>Nothing shared yet</h2>
            <p>
              To share, select files or folders in My files and choose Share. Whoever you send the link to
              can open them without an account.
            </p>
          </div>
        ) : (
          <ul className="share-list">
            {list.links.map((link) => {
              const first = link.items[0];
              const gone = link.items.every((item) => !item.here);
              return (
                <li key={link.id} className="share-row">
                  <div className="share-what">
                    <span className={`file-icon${first?.isDirectory ? " directory" : ""}`}>
                      {first?.isDirectory ? (
                        <Folder size={21} strokeWidth={1.6} fill="currentColor" fillOpacity={0.14} />
                      ) : (
                        <File size={21} strokeWidth={1.6} />
                      )}
                    </span>
                    <span className="share-names">
                      {first?.here ? (
                        <button className="link-button" onClick={() => open(folderOf(first.path))}>
                          {describeLink(link)}
                        </button>
                      ) : (
                        <strong>{describeLink(link)}</strong>
                      )}
                      <span className={gone ? "share-gone" : "muted"}>
                        {link.items.length === 1
                          ? where(first)
                          : gone
                            ? "None of these are there any more"
                            : `${where(first)}${link.items.some((item) => !item.here) ? " · some are no longer there" : ""}`}
                        {link.linked?.length ? ` · Also opens ${quoted(link.linked)}` : ""}
                        {" · "}
                        {ACCESS_NAMES[link.access]} · Made{" "}
                        {dateFormat.format(new Date(link.createdAt))}
                      </span>
                    </span>
                  </div>
                  <div className="share-actions">
                    {link.url && (
                      <>
                        <button
                          className="row-action"
                          onClick={async () => {
                            if (await copyText(link.url!)) setCopied(link.id);
                            else window.prompt("Copy this link:", link.url!);
                          }}
                        >
                          {copied === link.id ? <Check size={15} /> : <Copy size={15} />}
                          {copied === link.id ? "Copied" : "Copy link"}
                        </button>
                        <a className="row-action" href={link.url} target="_blank" rel="noreferrer">
                          <ExternalLink size={15} />
                          Open
                        </a>
                      </>
                    )}
                    <select
                      className="path-input share-access-select"
                      aria-label={`Who can do what with the link to ${describeLink(link)}`}
                      value={link.access}
                      disabled={busy === link.id}
                      onChange={(event) => {
                        const level = event.target.value as ShareAccess;
                        const them = link.items.length > 1 ? "them" : "it";
                        void change(
                          link,
                          () =>
                            api(`/shares/${encodeURIComponent(link.id)}`, {
                              method: "PATCH",
                              body: JSON.stringify({ access: level }),
                            }),
                          `People with the link to ${describeLink(link)} can ${accessSaid(level, them)} now.`,
                        );
                      }}
                    >
                      <option value="view">{ACCESS_NAMES.view}</option>
                      <option value="comment">{ACCESS_NAMES.comment}</option>
                      <option value="edit">{ACCESS_NAMES.edit}</option>
                    </select>
                    <button
                      className="row-action danger"
                      disabled={busy === link.id}
                      onClick={() =>
                        void change(
                          link,
                          () => api(`/shares/${encodeURIComponent(link.id)}`, { method: "DELETE" }),
                          `Stopped sharing ${describeLink(link)}. That link doesn’t work any more.`,
                        )
                      }
                    >
                      <Link2Off size={15} />
                      Stop sharing
                    </button>
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </section>
    </>
  );
}

const timeFormat = new Intl.DateTimeFormat(undefined, {
  month: "short",
  day: "numeric",
  hour: "numeric",
  minute: "2-digit",
});

/**
 * What people have said lately on your files, newest first, the ones since you last looked marked
 * new. Opening this page is looking: the sidebar stops counting them.
 */
function RecentList({ openFile, onSeen }: { openFile?: (path: string) => void; onSeen?: (unseen: number) => void }) {
  const [recent, setRecent] = useState<RecentComments | null>(null);
  const seen = useRef(onSeen);
  seen.current = onSeen;

  useEffect(() => {
    const controller = new AbortController();
    api<RecentComments>("/comments/recent", { signal: controller.signal })
      .then(async (result) => {
        if (controller.signal.aborted) return;
        setRecent(result);
        // Seen up to the newest one listed: one that arrives meanwhile is still new.
        if (result.unseen > 0 && result.comments.length > 0) {
          const left = await api<{ unseen: number }>("/comments/seen", {
            method: "POST",
            signal: controller.signal,
            body: JSON.stringify({ through: result.comments[0].id }),
          });
          seen.current?.(left.unseen);
        }
      })
      // Without them the links are still worth showing.
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  if (!recent || recent.comments.length === 0) return null;
  const since = recent.seenAt ? new Date(recent.seenAt).getTime() : 0;
  return (
    <section className="file-panel recent-comments" aria-labelledby="recent-comments-title">
      <h2 id="recent-comments-title">
        <MessageSquare size={18} />
        Comments
        {recent.unseen > 0 && <span className="nav-count">{recent.unseen > 99 ? "99+" : recent.unseen} new</span>}
      </h2>
      <ul>
        {recent.comments.map((comment) => {
          const fresh = new Date(comment.createdAt).getTime() > since;
          return (
            <li key={comment.id} className={fresh ? "fresh" : undefined}>
              <span className="recent-who">
                <strong>{comment.author}</strong> {comment.reply ? "replied on" : "commented on"}{" "}
                {comment.here && openFile ? (
                  <button className="link-button" onClick={() => openFile(comment.path)}>
                    {comment.name}
                  </button>
                ) : (
                  <span>{comment.name}</span>
                )}
                <span className="muted"> · {timeFormat.format(new Date(comment.createdAt))}</span>
                {fresh && <span className="sr-only"> (new)</span>}
              </span>
              {comment.quote && <q className="comment-quote">{comment.quote}</q>}
              <span className="recent-body">{comment.body}</span>
            </li>
          );
        })}
      </ul>
    </section>
  );
}
