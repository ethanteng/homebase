import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { Check, MessageSquare, RefreshCw, Reply, RotateCcw, Trash2, X } from "lucide-react";
import { rememberedName, rememberName, threadsOf } from "./comments";
import type { CommentHost, CommentList, FileComment, Passage, Thread } from "./comments";
import type { Annotations } from "./pages/PageView";
import { keepHere } from "./unsaved";

const timeFormat = new Intl.DateTimeFormat(undefined, {
  month: "short",
  day: "numeric",
  hour: "numeric",
  minute: "2-digit",
});

interface Props {
  host: CommentHost;
  /** The file on the screen, as the host names it. */
  path: string;
  /** Whether it's a page, whose words can be picked to comment on. */
  page: boolean;
  /** The file itself, told where on a page the comments are. */
  children: (annotations: Annotations | undefined) => ReactNode;
}

/**
 * A file with its comments beside it: the conversations about it, open ones first, and a way to
 * start one, about the whole file or, on a page, about words picked in it. Somebody with a link
 * signs with a name they give once; the file's owner signs as themselves. The file is always drawn
 * in the same place, so opening and closing the comments never reloads it.
 */
export function Commented({ host, path, page, children }: Props) {
  const [list, setList] = useState<CommentList | null>(null);
  const [failure, setFailure] = useState("");
  const [open, setOpen] = useState<boolean | null>(null);
  const [active, setActive] = useState<string | null>(null);
  // Which passages were found on the page as it is now, once the page has said.
  const [found, setFound] = useState<string | null>(null);
  const [passage, setPassage] = useState<Passage | null>(null);
  const [name, setName] = useState(rememberedName);
  // Asking for a name: until one is given, and whenever somebody chooses to change it.
  const [naming, setNaming] = useState(() => !rememberedName());
  const [refresh, setRefresh] = useState(0);
  // A read already on its way when a comment is sent, resolved or deleted still has the file as it
  // was. It must not replace what the page just showed.
  const listEpoch = useRef(0);
  const visitor = host.signer === "visitor";
  const owner = host.signer === "owner";
  const nameId = useId();

  useEffect(() => {
    setList(null);
    setFailure("");
    setActive(null);
    setFound(null);
    setPassage(null);
  }, [host, path]);

  useEffect(() => {
    const controller = new AbortController();
    const epoch = listEpoch.current;
    host
      .list(path, controller.signal)
      .then((answer) => {
        if (controller.signal.aborted || epoch !== listEpoch.current) return;
        const result = { comments: answer.comments ?? [], commenting: !!answer.commenting };
        setList(result);
        setFailure("");
        // Open to start with when there's a conversation going on, or for somebody a link asked to comment.
        setOpen((before) =>
          before ?? ((visitor || result.comments.some((comment) => !comment.replyTo && !comment.resolvedAt))
            && window.innerWidth >= 900),
        );
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || epoch !== listEpoch.current) return;
        setFailure(error instanceof Error ? error.message : "Couldn’t read the comments.");
      });
    return () => controller.abort();
  }, [host, path, refresh, visitor]);

  // Read again now and then while they're open, for what others say meanwhile.
  useEffect(() => {
    if (!open) return;
    const timer = window.setInterval(() => {
      if (!document.hidden) setRefresh((value) => value + 1);
    }, 30_000);
    return () => window.clearInterval(timer);
  }, [open]);

  const threads = useMemo(() => threadsOf(list?.comments ?? []), [list]);
  const marks = useMemo(
    () =>
      threads
        .filter((thread) => thread.top.quote && !thread.top.resolvedAt)
        .map((thread) => ({
          id: thread.top.id,
          quote: thread.top.quote!,
          prefix: thread.top.prefix ?? "",
          suffix: thread.top.suffix ?? "",
        })),
    [threads],
  );
  const onFound = useCallback((ids: string[]) => setFound(ids.join(" ")), []);
  const onMark = useCallback((id: string) => {
    setOpen(true);
    setActive(id);
  }, []);
  const onComment = useCallback((picked: Passage) => {
    setPassage(picked);
    setActive(null);
    setOpen(true);
  }, []);

  // Comments are here for somebody it's shared with; for the owner, once anybody can comment, or has.
  const shown = !owner || (!!list && (list.comments.length > 0 || !!list.commenting));
  const annotations = useMemo<Annotations | undefined>(
    () => (page && shown ? { marks, active, onMark, onFound, onComment } : undefined),
    [page, shown, marks, active, onMark, onFound, onComment],
  );

  const signer = visitor ? name.trim() : "";
  const needName = () => {
    if (!visitor || signer) return false;
    setNaming(true);
    setFailure("Say your name first, so people know who it’s from.");
    return true;
  };

  async function act(work: () => Promise<void>) {
    setFailure("");
    try {
      await work();
      if (visitor) {
        rememberName(signer);
        setNaming(false);
      }
      return true;
    } catch (error) {
      setFailure(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
      return false;
    }
  }
  // Count this change before showing it, so a read that started earlier is left out.
  const keep = (update: (before: CommentList) => CommentList) => {
    listEpoch.current += 1;
    setList((before) => (before ? update(before) : before));
  };

  const add = (body: string, about: { passage?: Passage | null; replyTo?: string | null }) =>
    needName()
      ? Promise.resolve(false)
      : act(async () => {
          const comment = await host.add(path, body, signer, about);
          keep((before) => ({ ...before, comments: [...before.comments, comment] }));
          if (about.passage) {
            setPassage(null);
            setActive(comment.id);
          }
        });
  const resolve = (thread: Thread, resolved: boolean) => {
    if (needName()) return;
    void act(async () => {
      const changed = await host.resolve(path, thread.top.id, resolved, signer);
      keep((before) => ({
        ...before,
        comments: before.comments.map((comment) => (comment.id === changed.id ? changed : comment)),
      }));
    });
  };
  const remove = (comment: FileComment) => {
    const replies = comment.replyTo ? 0 : threads.find((thread) => thread.top.id === comment.id)?.replies.length ?? 0;
    if (!window.confirm(replies > 0 ? "Delete this comment and the replies to it?" : "Delete this comment?")) return;
    void act(async () => {
      await host.remove(path, comment.id);
      keep((before) => ({
        ...before,
        comments: before.comments.filter((other) => other.id !== comment.id && other.replyTo !== comment.id),
      }));
    });
  };

  const openThreads = threads.filter((thread) => !thread.top.resolvedAt);
  const resolved = threads.filter((thread) => thread.top.resolvedAt);
  const changed = (thread: Thread) =>
    page && !!thread.top.quote && !thread.top.resolvedAt && found !== null && !found.split(" ").includes(thread.top.id);
  const thread = (item: Thread) => (
    <ThreadView
      key={item.top.id}
      thread={item}
      active={active === item.top.id}
      changed={changed(item)}
      owner={owner}
      onPick={() => setActive(item.top.quote ? item.top.id : null)}
      onReply={(body) => add(body, { replyTo: item.top.id })}
      onResolve={(value) => resolve(item, value)}
      onRemove={remove}
    />
  );

  return (
    <div className={`commented${shown && open ? " open" : ""}`}>
      <div className="commented-main">{children(annotations)}</div>
      {shown &&
        (open ? (
          <aside className="comments-panel" aria-label="Comments">
            <div className="comments-head">
              <h2>
                <MessageSquare size={18} />
                Comments
              </h2>
              <button className="icon-button" aria-label="Hide comments" title="Hide comments" onClick={() => setOpen(false)}>
                <X size={18} />
              </button>
            </div>
            {visitor &&
              (naming ? (
                <div className="comment-name">
                  <label htmlFor={`${nameId}-name`}>Your name</label>
                  <input
                    id={`${nameId}-name`}
                    aria-describedby={`${nameId}-help`}
                    className="path-input"
                    value={name}
                    maxLength={60}
                    autoComplete="name"
                    onChange={(event) => setName(event.target.value)}
                    onBlur={() => {
                      if (name.trim()) {
                        rememberName(name.trim());
                        setNaming(false);
                      }
                    }}
                    onKeyDown={(event) => {
                      if (event.key === "Enter" && name.trim()) {
                        rememberName(name.trim());
                        setNaming(false);
                        setFailure("");
                      }
                    }}
                  />
                  <span className="field-help" id={`${nameId}-help`}>
                    Shown with your comments. This browser remembers it.
                  </span>
                </div>
              ) : (
                <p className="comment-signer">
                  Commenting as <strong>{signer}</strong>{" "}
                  <button className="link-button" onClick={() => setNaming(true)}>
                    Change
                  </button>
                </p>
              ))}
            {failure && (
              <p className="error-message" role="alert">
                {failure}
              </p>
            )}
            <div className="comments-scroll">
              {passage && (
                <div className="comment-thread active">
                  <q className="comment-quote">{passage.quote}</q>
                  <Composer
                    label="Comment on these words"
                    autoFocus
                    onSend={(body) => add(body, { passage })}
                    onCancel={() => setPassage(null)}
                  />
                </div>
              )}
              {!list && !failure && (
                <div className="folder-list-note" role="status">
                  <RefreshCw className="spin" size={15} />
                  Opening…
                </div>
              )}
              {list && threads.length === 0 && !passage && (
                <p className="muted comments-empty">
                  No comments yet.{page ? " Pick words on the page to comment on them, or comment on the whole page below." : ""}
                </p>
              )}
              {openThreads.map(thread)}
              {resolved.length > 0 && (
                <details className="comments-resolved">
                  <summary>Resolved ({resolved.length})</summary>
                  {resolved.map(thread)}
                </details>
              )}
            </div>
            {!passage && list && (
              <div className="comments-foot">
                <Composer label={page ? "Comment on this page" : "Comment on this file"} onSend={(body) => add(body, {})} />
              </div>
            )}
          </aside>
        ) : (
          <button
            className="comments-rail"
            onClick={() => setOpen(true)}
            aria-label={openThreads.length > 0 ? `Show comments (${openThreads.length})` : "Show comments"}
            title="Comments"
          >
            <MessageSquare size={19} />
            {/* Said on a phone, where this is a bar under the file rather than a strip beside it. */}
            <span className="comments-rail-label" aria-hidden="true">
              Comments
            </span>
            {openThreads.length > 0 && <span className="nav-count">{openThreads.length > 99 ? "99+" : openThreads.length}</span>}
          </button>
        ))}
    </div>
  );
}

function ThreadView({
  thread,
  active,
  changed,
  owner,
  onPick,
  onReply,
  onResolve,
  onRemove,
}: {
  thread: Thread;
  active: boolean;
  /** Whether the words it's about can't be found on the page any more. */
  changed: boolean;
  /** Whether whoever is reading is the file's owner, who can delete any comment. */
  owner: boolean;
  onPick: () => void;
  onReply: (body: string) => Promise<boolean>;
  onResolve: (resolved: boolean) => void;
  onRemove: (comment: FileComment) => void;
}) {
  const [replying, setReplying] = useState(false);
  const { top, replies } = thread;
  return (
    <article
      className={`comment-thread${active ? " active" : ""}${top.resolvedAt ? " resolved" : ""}`}
      onClick={(event) => {
        if (!(event.target as Element).closest("button, textarea, input, a")) onPick();
      }}
    >
      {top.quote && <q className="comment-quote">{top.quote}</q>}
      {changed && <p className="comment-changed">These words aren’t on the page any more.</p>}
      {[top, ...replies].map((comment) => (
        <CommentView key={comment.id} comment={comment} canRemove={owner || comment.mine} onRemove={() => onRemove(comment)} />
      ))}
      {top.resolvedAt ? (
        <p className="comment-resolved">
          <Check size={14} />
          Resolved{top.resolvedBy ? ` by ${top.resolvedBy}` : ""}{" "}
          <button className="link-button" onClick={() => onResolve(false)}>
            <RotateCcw size={13} />
            Reopen
          </button>
        </p>
      ) : replying ? (
        <Composer
          label="Reply"
          autoFocus
          onSend={async (body) => {
            const sent = await onReply(body);
            if (sent) setReplying(false);
            return sent;
          }}
          onCancel={() => setReplying(false)}
        />
      ) : (
        <div className="comment-actions">
          <button className="row-action" onClick={() => setReplying(true)}>
            <Reply size={15} />
            Reply
          </button>
          <button className="row-action" onClick={() => onResolve(true)}>
            <Check size={15} />
            Resolve
          </button>
        </div>
      )}
    </article>
  );
}

function CommentView({ comment, canRemove, onRemove }: { comment: FileComment; canRemove: boolean; onRemove: () => void }) {
  return (
    <div className={comment.replyTo ? "comment reply" : "comment"}>
      <div className="comment-meta">
        <strong>{comment.author}</strong>
        {(comment.byOwner || !comment.byPerson) && <span className="comment-tag">{comment.byOwner ? "Owner" : "Through the link"}</span>}
        <span className="muted">{timeFormat.format(new Date(comment.createdAt))}</span>
        {canRemove && (
          <button className="icon-button comment-delete" aria-label="Delete comment" title="Delete comment" onClick={onRemove}>
            <Trash2 size={14} />
          </button>
        )}
      </div>
      <p className="comment-body">{comment.body}</p>
    </div>
  );
}

/** The forms with something typed in them that hasn't been sent. */
const writing = new Set<string>();
keepHere(() => writing.size > 0);

/** Somewhere to write a comment or a reply, sent with the button or ⌘/Ctrl-Enter. */
function Composer({
  label,
  autoFocus,
  onSend,
  onCancel,
}: {
  label: string;
  autoFocus?: boolean;
  /** Says whether it was sent, so what was written stays when it wasn't. */
  onSend: (body: string) => Promise<boolean>;
  onCancel?: () => void;
}) {
  const [body, setBody] = useState("");
  const [busy, setBusy] = useState(false);
  const id = useId();
  const written = body.trim() !== "";
  useLayoutEffect(() => {
    if (!written) return;
    writing.add(id);
    return () => void writing.delete(id);
  }, [id, written]);
  const field = useRef<HTMLTextAreaElement | null>(null);
  useEffect(() => {
    if (autoFocus) field.current?.focus();
  }, [autoFocus]);
  const send = async () => {
    if (!body.trim() || busy) return;
    setBusy(true);
    try {
      if (await onSend(body.trim())) setBody("");
    } finally {
      setBusy(false);
    }
  };
  return (
    <form
      className="comment-composer"
      onSubmit={(event) => {
        event.preventDefault();
        void send();
      }}
    >
      <textarea
        ref={field}
        className="path-input"
        aria-label={label}
        placeholder={`${label}…`}
        value={body}
        rows={2}
        maxLength={5000}
        onChange={(event) => setBody(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter" && (event.metaKey || event.ctrlKey)) {
            event.preventDefault();
            void send();
          }
          if (event.key === "Escape" && onCancel) {
            event.preventDefault();
            event.stopPropagation();
            onCancel();
          }
        }}
      />
      <div className="comment-composer-actions">
        {onCancel && (
          <button type="button" className="button secondary" onClick={onCancel} disabled={busy}>
            Cancel
          </button>
        )}
        <button type="submit" className="button primary" disabled={busy || !body.trim()}>
          {busy ? "Sending…" : "Comment"}
        </button>
      </div>
    </form>
  );
}
