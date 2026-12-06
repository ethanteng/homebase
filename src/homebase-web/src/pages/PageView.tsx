import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import {
  ArrowLeft,
  Bold,
  Code,
  Heading2,
  Italic,
  Link as LinkIcon,
  List,
  ListChecks,
  ListOrdered,
  LoaderCircle,
  MessageSquarePlus,
  Pencil,
  Quote,
  Redo2,
  Undo2,
} from "lucide-react";
import { DOMParser as PageParser, Fragment, Slice } from "prosemirror-model";
import type { Node as PageNode, NodeType } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import type { Command, Plugin } from "prosemirror-state";
import { Decoration, DecorationSet, EditorView } from "prosemirror-view";
import type { NodeView, ViewMutationRecord } from "prosemirror-view";
import { baseKeymap, chainCommands, lift, setBlockType, toggleMark, wrapIn } from "prosemirror-commands";
import { history, redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";
import { fixTables, goToNextCell, tableEditing } from "prosemirror-tables";
import { gapCursor } from "prosemirror-gapcursor";
import { nameTogether, SignedOutError, StalePageError } from "../api";
import type { PageData } from "../api";
import type { Passage } from "../comments";
import { findPassage, MAX_QUOTE, pageText, passageBetween } from "./anchors";
import { cleanPage, unstyled } from "./clean";
import type { Simplified } from "./clean";
import { pageSchema } from "./schema";
import { toXhtml } from "./serialize";
import { allowedLink, isPage, linkTarget, pictureSource } from "./urls";

/**
 * Where pages come from and go to: your own in My files, or a shared link's. Pictures and files a
 * page names are given by the address the page has for them, and where that leads.
 */
export interface PageHost {
  load: (path: string) => Promise<PageData>;
  /** Where a picture beside the page is shown from. */
  picture: (page: string, src: string, resolved: string) => string;
  /** Where a link to a file beside the page opens, or null when it can't be. */
  file: (page: string, href: string, resolved: string) => string | null;
  /** Saving: your own pages, and a link's that lets people edit. */
  save?: (path: string, content: string, etag: string) => Promise<string>;
  /**
   * A path, for a page of your own or a copy the link can open, or `{ inLink: false }` when a link
   * saved the copy into its owner's folder only.
   */
  saveCopy?: (path: string, content: string) => Promise<string | { name: string; inLink: boolean }>;
  /** Back to signing in, when the session has ended. */
  signedOut?: () => void;
  /** Whose pages these are, for what's said about where an older version goes: yours, or whoever shared them. */
  shared?: boolean;
}

const nodes = pageSchema.nodes;
const marks = pageSchema.marks;

/** A page's markup as the editor's document, and what an edited copy would leave out. */
export function readPage(html: string): { doc: PageNode; simplified: Simplified[] } {
  // Parsed apart from the app, into a document that runs nothing and fetches nothing.
  const document = new DOMParser().parseFromString(unstyled(html), "text/html");
  const { body, simplified } = cleanPage(document);
  return { doc: PageParser.fromSchema(pageSchema).parse(body), simplified };
}

function initialState(doc: PageNode): EditorState {
  const state = EditorState.create({ doc });
  const fixed = fixTables(state);
  return fixed ? state.apply(fixed) : state;
}

/** A picture: from beside the page, or written into it. One on the web is never fetched. */
class PictureView implements NodeView {
  dom: HTMLElement;
  constructor(node: PageNode, host: PageHost, page: string) {
    const src = node.attrs.src as string;
    const alt = node.attrs.alt as string;
    const source = pictureSource(page, src);
    const placeholder = (why: string) => {
      const box = document.createElement("span");
      box.className = "page-picture-missing";
      box.textContent = alt ? `${why}: ${alt}` : why;
      return box;
    };
    if (source?.kind === "path" || source?.kind === "embedded") {
      // Held in a box of its own, so a picture that can't be found can be said to be, in the same place.
      const frame = document.createElement("span");
      frame.className = "page-picture";
      const image = document.createElement("img");
      image.alt = alt;
      image.src = source.kind === "path" ? host.picture(page, src, source.path) : source.src;
      image.addEventListener("error", () => image.replaceWith(placeholder("Picture not found")), { once: true });
      frame.append(image);
      this.dom = frame;
    } else this.dom = placeholder("Picture from another website");
  }
  ignoreMutation(): boolean {
    return true;
  }
}

/** A list item, with a box in front when it's on a checklist, ticked or not by clicking it while editing. */
class ItemView implements NodeView {
  dom: HTMLLIElement;
  contentDOM: HTMLElement;
  private box: HTMLInputElement | null = null;
  constructor(
    private node: PageNode,
    view: EditorView,
    getPos: () => number | undefined,
  ) {
    this.dom = document.createElement("li");
    if (node.attrs.checked === null) {
      this.contentDOM = this.dom;
      return;
    }
    this.dom.className = "page-task";
    const box = document.createElement("input");
    box.type = "checkbox";
    box.checked = node.attrs.checked as boolean;
    box.disabled = !view.editable;
    box.contentEditable = "false";
    box.setAttribute("aria-label", "Done");
    box.addEventListener("change", () => {
      const at = getPos();
      if (at === undefined || !view.editable) {
        box.checked = this.node.attrs.checked as boolean;
        return;
      }
      view.dispatch(view.state.tr.setNodeMarkup(at, undefined, { ...this.node.attrs, checked: box.checked }));
    });
    this.box = box;
    this.contentDOM = document.createElement("div");
    this.dom.append(box, this.contentDOM);
  }
  update(node: PageNode): boolean {
    if (node.type !== this.node.type || (node.attrs.checked === null) !== (this.node.attrs.checked === null)) return false;
    this.node = node;
    if (this.box) this.box.checked = node.attrs.checked as boolean;
    return true;
  }
  stopEvent(event: Event): boolean {
    return event.target === this.box;
  }
  ignoreMutation(mutation: ViewMutationRecord): boolean {
    return mutation.target === this.box;
  }
}

/** Pictures can't be added yet, so pasting or dropping one adds nothing. */
function withoutPictures(fragment: Fragment): Fragment {
  const kept: PageNode[] = [];
  fragment.forEach((child) => {
    if (child.type === nodes.image) return;
    kept.push(child.isLeaf ? child : child.copy(withoutPictures(child.content)));
  });
  return Fragment.fromArray(kept);
}

/** Where the cursor is in a list item, and that item. */
function itemAround(state: EditorState): PageNode | null {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if ($from.node(depth).type === nodes.list_item) return $from.node(depth);
  return null;
}

/** A new item after a checklist item is on the checklist too, not yet ticked. */
const splitItem: Command = (state, dispatch) =>
  splitListItem(nodes.list_item, itemAround(state)?.attrs.checked === null ? undefined : { checked: false })(state, dispatch);

/** Makes the items around the cursor checklist items, or ordinary ones again. */
const toggleChecklist: Command = (state, dispatch) => {
  const { from, to } = state.selection;
  const items: { at: number; node: PageNode }[] = [];
  state.doc.nodesBetween(from, to, (node, at) => {
    if (node.type === nodes.list_item) items.push({ at, node });
  });
  if (items.length === 0) return false;
  if (dispatch) {
    const checked = items.every((item) => item.node.attrs.checked === null) ? false : null;
    const tr = state.tr;
    for (const item of items) tr.setNodeMarkup(item.at, undefined, { ...item.node.attrs, checked });
    dispatch(tr);
  }
  return true;
};

const editing: Plugin[] = [
  history(),
  keymap({
    "Mod-z": undo,
    "Shift-Mod-z": redo,
    "Mod-y": redo,
    "Mod-b": toggleMark(marks.strong),
    "Mod-i": toggleMark(marks.em),
    "Mod-u": toggleMark(marks.underline),
    "Mod-`": toggleMark(marks.code),
    Enter: splitItem,
    "Shift-Enter": (state, dispatch) => {
      if (dispatch) dispatch(state.tr.replaceSelectionWith(nodes.hard_break.create()).scrollIntoView());
      return true;
    },
    Tab: chainCommands(goToNextCell(1), sinkListItem(nodes.list_item)),
    "Shift-Tab": chainCommands(goToNextCell(-1), liftListItem(nodes.list_item)),
  }),
  keymap(baseKeymap),
  tableEditing(),
  gapCursor(),
];

function within(state: EditorState, type: NodeType): boolean {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth >= 0; depth--) if ($from.node(depth).type === type) return true;
  return false;
}

const SIMPLIFIED: Record<Simplified, string> = {
  colours: "colours",
  columns: "columns",
  toggles: "toggles",
  callouts: "callout boxes",
  "embedded media": "embedded videos and recordings",
  equations: "equations, kept as their TeX",
  pictures: "pictures it can’t show, such as drawings",
};

/**
 * Comments on passages of the page on the screen: where each is, which is picked, and what to do
 * when somebody picks one, or picks words to comment on.
 */
export interface Annotations {
  marks: (Passage & { id: string })[];
  /** The comment picked in the list, whose passage is shown more strongly and scrolled to. */
  active: string | null;
  /** A passage clicked in the page. */
  onMark: (id: string) => void;
  /** Which of the marks were found in the page as it is now. */
  onFound: (ids: string[]) => void;
  /** Words picked to comment on, when the reader can comment. */
  onComment?: (passage: Passage) => void;
}

/**
 * A web page shown as a page in the app, and edited there when it's yours and Uncloud brought it in,
 * or a link's that lets people edit. Only what the page schema has is ever on the screen. Links to
 * other pages open here, in turn. Comments on its passages show as highlights while it's read.
 */
export function PageView({
  path,
  host,
  download,
  onDirty,
  onPage,
  annotations,
}: {
  path: string;
  host: PageHost;
  /** Where to download the page from when it can't be shown, or null when it can't be. */
  download: string | null;
  /** Told whenever there start or stop being changes that aren't saved. */
  onDirty?: (dirty: boolean) => void;
  /** Told which page is on the screen, as links lead from one to another and Back returns. */
  onPage?: (path: string) => void;
  annotations?: Annotations;
}) {
  const [trail, setTrail] = useState<string[]>([path]);
  const current = trail[trail.length - 1];
  const [page, setPage] = useState<{ data: PageData; doc: PageNode; simplified: Simplified[] } | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [mode, setMode] = useState<"read" | "edit">("read");
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  // While a save is on its way the page can't be changed, so nothing typed meanwhile is taken for saved.
  const working = useRef(false);
  const [message, setMessage] = useState<string | null>(null);
  const [conflict, setConflict] = useState(false);
  // The session ended while there were changes: they stay on the screen to be copied before signing in.
  const [ended, setEnded] = useState(false);
  const [, setTick] = useState(0);
  const mount = useRef<HTMLDivElement | null>(null);
  const view = useRef<EditorView | null>(null);
  const state = useRef<EditorState | null>(null);
  const saved = useRef<PageNode | null>(null);
  const [generation, setGeneration] = useState(0);
  const scroller = useRef<HTMLDivElement | null>(null);
  // The highlights on the page, read by the editor whenever it draws.
  const highlights = useRef<DecorationSet>(DecorationSet.empty);
  const notes = useRef(annotations);
  notes.current = annotations;
  // Words picked to comment on, and where the button to do it goes.
  const [picked, setPicked] = useState<{ passage: Passage; top: number; left: number } | null>(null);

  const told = useRef(onDirty);
  told.current = onDirty;
  const markDirty = useCallback((value: boolean) => {
    setDirty(value);
    told.current?.(value);
  }, []);

  /** Finds each comment's passage in the page as it is now, highlights it, and says which were found. */
  const paint = (editor: EditorView, reading: boolean) => {
    const marks = notes.current?.marks;
    if (!reading || !marks?.length) {
      highlights.current = DecorationSet.empty;
      editor.setProps({});
      if (reading) notes.current?.onFound([]);
      return;
    }
    const picked = notes.current?.active ?? null;
    const text = pageText(editor.state.doc);
    const found: string[] = [];
    const decorations: Decoration[] = [];
    for (const mark of marks) {
      const where = findPassage(text, mark);
      if (!where) continue;
      found.push(mark.id);
      decorations.push(
        Decoration.inline(where.from, where.to, {
          class: mark.id === picked ? "comment-mark active" : "comment-mark",
          "data-comment": mark.id,
        }),
      );
    }
    highlights.current = DecorationSet.create(editor.state.doc, decorations);
    editor.setProps({});
    notes.current?.onFound(found);
  };

  const shown = useRef(onPage);
  shown.current = onPage;
  useEffect(() => shown.current?.(current), [current]);

  // Each page, read afresh when it's opened or reloaded.
  useEffect(() => {
    let cancelled = false;
    setPage(null);
    setFailure(null);
    host
      .load(current)
      .then((data) => {
        if (cancelled) return;
        const { doc, simplified } = readPage(data.html);
        state.current = initialState(doc);
        saved.current = state.current.doc;
        setPage({ data, doc, simplified });
      })
      .catch((error: unknown) => {
        if (cancelled) return;
        // Nothing has been changed yet, so a session that's ended goes back to signing in, as elsewhere.
        if (error instanceof SignedOutError && host.signedOut) host.signedOut();
        else setFailure(error instanceof Error ? error.message : "Couldn’t open this page.");
      });
    return () => {
      cancelled = true;
    };
  }, [current, host, generation]);

  const follow = useCallback(
    (href: string) => {
      const target = linkTarget(current, href);
      if (target?.kind === "web") {
        window.open(target.href, "_blank", "noopener,noreferrer");
        return;
      }
      if (target?.kind === "place") return;
      if (target?.kind === "path" && isPage(target.path)) {
        setMessage(null);
        setTrail((steps) => [...steps, target.path]);
        return;
      }
      const url = target?.kind === "path" ? host.file(current, href, target.path) : null;
      if (url) window.open(url, "_blank", "noopener");
      else setMessage("That link leads to something that can’t be opened here.");
    },
    [current, host],
  );

  // The page on the screen: shown, or edited, from the same document.
  useEffect(() => {
    if (!page || !mount.current || !state.current) return;
    const editable = mode === "edit";
    // Highlights found in another version of the page don't belong on this one; they're found again below.
    highlights.current = DecorationSet.empty;
    state.current = state.current.reconfigure({ plugins: editable ? editing : [] });
    const editor = new EditorView(mount.current, {
      state: state.current,
      editable: () => editable && !working.current,
      decorations: () => (editable ? DecorationSet.empty : highlights.current),
      attributes: { class: "page-content", "aria-label": "Page", ...(editable ? { "aria-multiline": "true" } : {}) },
      nodeViews: {
        image: (node) => new PictureView(node, host, current),
        list_item: (node, editorView, getPos) => new ItemView(node, editorView, getPos),
      },
      transformPasted: (slice) => new Slice(withoutPictures(slice.content), slice.openStart, slice.openEnd),
      transformPastedHTML: (html) => {
        const pasted = new DOMParser().parseFromString(unstyled(html), "text/html");
        return cleanPage(pasted).body.innerHTML;
      },
      // Files dropped on the page would be pictures and attachments, which can't be added yet.
      handleDrop: (_view, event) => ((event as DragEvent).dataTransfer?.files.length ?? 0) > 0,
      handleDOMEvents: {
        click: (_view, event) => {
          const comment = (event.target as Element | null)?.closest?.("[data-comment]");
          if (comment && !editable && window.getSelection()?.isCollapsed !== false)
            notes.current?.onMark(comment.getAttribute("data-comment") ?? "");
          const link = (event.target as Element | null)?.closest?.("a[data-href]");
          if (!link) return false;
          event.preventDefault();
          if (!editable) follow(link.getAttribute("data-href") ?? "");
          return !editable;
        },
        keydown: (_view, event) => {
          const link = (event.target as Element | null)?.closest?.("a[data-href]");
          if (editable || !link || event.key !== "Enter") return false;
          event.preventDefault();
          follow(link.getAttribute("data-href") ?? "");
          return true;
        },
      },
      dispatchTransaction(tr) {
        // Nothing changes the page while a save or a copy is on its way — not a button, a key or a
        // paste — so what's on the screen when it comes back is what was sent.
        if (working.current && tr.docChanged) return;
        const next = editor.state.apply(tr);
        editor.updateState(next);
        state.current = next;
        if (tr.docChanged) markDirty(!next.doc.eq(saved.current!));
        setTick((tick) => tick + 1);
      },
    });
    view.current = editor;
    paint(editor, !editable);
    return () => {
      editor.destroy();
      if (view.current === editor) view.current = null;
    };
  }, [page, mode, host, current, follow, markDirty]);

  // The passages comments are about, highlighted where they're found, and the one picked most of all:
  // drawn whenever the comments change, and whenever the page is drawn afresh.
  const commentMarks = annotations?.marks;
  const active = annotations?.active ?? null;
  useEffect(() => {
    if (view.current && page) paint(view.current, mode === "read");
  }, [page, mode, commentMarks, active, current]);

  // The passage of the comment picked in the list, brought into sight.
  useEffect(() => {
    if (!active) return;
    mount.current?.querySelector(`[data-comment="${CSS.escape(active)}"]`)?.scrollIntoView({ block: "center", behavior: "smooth" });
  }, [active]);

  // Words picked while the page is read, offered to comment on.
  const canComment = !!annotations?.onComment && mode === "read";
  useEffect(() => {
    if (!canComment) {
      setPicked(null);
      return;
    }
    const pick = () => {
      const editor = view.current;
      const selection = window.getSelection();
      const area = scroller.current;
      if (!editor || !area || !selection || selection.isCollapsed || selection.rangeCount === 0
        || !mount.current?.contains(selection.anchorNode) || !mount.current.contains(selection.focusNode)) {
        setPicked(null);
        return;
      }
      let passage: Passage | null = null;
      try {
        const a = editor.posAtDOM(selection.anchorNode!, selection.anchorOffset);
        const b = editor.posAtDOM(selection.focusNode!, selection.focusOffset);
        passage = passageBetween(pageText(editor.state.doc), Math.min(a, b), Math.max(a, b));
      } catch {
        passage = null;
      }
      if (!passage || passage.quote.length > MAX_QUOTE) {
        setPicked(null);
        return;
      }
      const box = selection.getRangeAt(0).getBoundingClientRect();
      const frame = area.getBoundingClientRect();
      setPicked({
        passage,
        top: box.bottom - frame.top + area.scrollTop + 6,
        left: Math.min(Math.max(box.left + box.width / 2 - frame.left, 60), frame.width - 60),
      });
    };
    const settle = () => window.setTimeout(pick, 0);
    const area = scroller.current;
    area?.addEventListener("mouseup", settle);
    area?.addEventListener("keyup", settle);
    // On a touch screen words are picked by holding and dragging handles, which ends with no mouseup:
    // the button follows the selection once it stops changing. With a mouse it waits for the button
    // to be let go, so it doesn't chase the pointer.
    const touch = window.matchMedia?.("(pointer: coarse)").matches ?? false;
    let still = 0;
    const changed = () => {
      if (window.getSelection()?.isCollapsed) setPicked(null);
      else if (touch) {
        window.clearTimeout(still);
        still = window.setTimeout(pick, 350);
      }
    };
    document.addEventListener("selectionchange", changed);
    return () => {
      area?.removeEventListener("mouseup", settle);
      area?.removeEventListener("keyup", settle);
      document.removeEventListener("selectionchange", changed);
      window.clearTimeout(still);
    };
  }, [canComment, page]);

  const commentOnPicked = () => {
    if (!picked) return;
    annotations?.onComment?.(picked.passage);
    window.getSelection()?.removeAllRanges();
    setPicked(null);
  };

  // Leaving the page with changes in it asks first.
  useEffect(() => {
    if (!dirty) return;
    const stay = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", stay);
    return () => window.removeEventListener("beforeunload", stay);
  }, [dirty]);

  const run = (command: Command) => {
    const editor = view.current;
    if (!editor || working.current) return;
    command(editor.state, editor.dispatch);
    editor.focus();
  };

  const addLink = () => {
    const editor = view.current;
    if (!editor || working.current) return;
    const { from, to, empty } = editor.state.selection;
    const existing = marks.link.isInSet(editor.state.doc.resolve(from).marks())?.attrs.href as string | undefined;
    const typed = window.prompt("Link to this web address. Leave it empty to take the link off.", existing ?? "https://");
    if (typed === null) return;
    if (typed.trim() === "" || typed.trim() === "https://") {
      editor.dispatch(editor.state.tr.removeMark(from, to, marks.link));
      return;
    }
    const href = allowedLink(typed.trim());
    if (href === null) {
      setMessage("A link can go to a web address, an email address or a phone number.");
      return;
    }
    const link = marks.link.create({ href });
    editor.dispatch(
      empty
        ? editor.state.tr.insert(from, pageSchema.text(typed.trim(), [link]))
        : editor.state.tr.addMark(from, to, link),
    );
    editor.focus();
  };

  const startEditing = () => {
    setMessage(null);
    setConflict(false);
    setMode("edit");
  };

  const stopEditing = () => {
    if (dirty && !window.confirm("Leave without saving your changes?")) return;
    if (saved.current) state.current = initialState(saved.current);
    markDirty(false);
    setConflict(false);
    setMode("read");
  };

  /** Stops the page being changed while a save is on its way, and lets it be changed again after. */
  const setWorking = (value: boolean) => {
    working.current = value;
    setBusy(value);
    view.current?.setProps({});
  };

  const save = async () => {
    if (!page || !host.save || !state.current) return;
    // What's sent, kept, so only what reached the server is ever taken for saved.
    const submitted = state.current.doc;
    setWorking(true);
    setMessage(null);
    try {
      const etag = await host.save(current, toXhtml(submitted), page.data.etag);
      saved.current = submitted;
      const newer = !state.current.doc.eq(submitted);
      markDirty(newer);
      setPage({ ...page, data: { ...page.data, etag, kind: "uncloud" }, simplified: [] });
      if (newer) setMessage("Saved, apart from what changed while it was saving.");
      else {
        setMode("read");
        setMessage("Saved.");
      }
    } catch (error) {
      if (error instanceof StalePageError) setConflict(true);
      else if (error instanceof SignedOutError) setEnded(true);
      else setMessage(error instanceof Error ? error.message : "Couldn’t save this page.");
    } finally {
      setWorking(false);
    }
  };

  const saveCopy = async () => {
    if (!host.saveCopy || !state.current) return;
    setWorking(true);
    try {
      const copy = await host.saveCopy(current, toXhtml(state.current.doc));
      markDirty(false);
      setConflict(false);
      setMode("read");
      setGeneration((value) => value + 1);
      const name = typeof copy === "string" ? copy.slice(copy.lastIndexOf("/") + 1) : copy.name;
      const where = typeof copy === "string" || copy.inLink ? "beside this page" : "for whoever shared this page";
      setMessage(`Your changes are saved as “${name}”, ${where}. This is the newer version of the page.`);
    } catch (error) {
      if (error instanceof SignedOutError) setEnded(true);
      else setMessage(error instanceof Error ? error.message : "Couldn’t save a copy.");
    } finally {
      setWorking(false);
    }
  };

  const reload = () => {
    if (dirty && !window.confirm("Your changes to this page will be lost. Reload it anyway?")) return;
    markDirty(false);
    setConflict(false);
    setMode("read");
    setMessage(null);
    setGeneration((value) => value + 1);
  };

  const back = () => {
    setMessage(null);
    setTrail((steps) => steps.slice(0, -1));
  };

  const name = current.slice(current.lastIndexOf("/") + 1);
  const editor = view.current;
  const editable = !!host.save && !!page?.data.editable;

  if (failure)
    return (
      <div className="page-view">
        {trail.length > 1 && (
          <div className="page-bar">
            <button className="button secondary" onClick={back}>
              <ArrowLeft size={16} />
              Back
            </button>
          </div>
        )}
        <div className="preview-unshowable">
          <strong>{name}</strong>
          <p>{failure}</p>
          {download && trail.length === 1 && (
            <a className="button primary" href={download} download>
              Download
            </a>
          )}
        </div>
      </div>
    );

  return (
    <div className="page-view">
      {(trail.length > 1 || editable) && (
        <div className="page-bar">
          {trail.length > 1 && mode === "read" && (
            <button className="button secondary" onClick={back}>
              <ArrowLeft size={16} />
              Back
            </button>
          )}
          {trail.length > 1 && <span className="page-bar-name">{name}</span>}
          {editable && mode === "read" && (
            <button className="button secondary page-edit" onClick={startEditing} disabled={!page}>
              <Pencil size={16} />
              Edit
            </button>
          )}
          {mode === "edit" && editor && (
            <div className="page-toolbar" role="toolbar" aria-label="Formatting">
              <ToolButton disabled={busy} label="Bold" onClick={() => run(toggleMark(marks.strong))} icon={<Bold size={17} />} />
              <ToolButton disabled={busy} label="Italic" onClick={() => run(toggleMark(marks.em))} icon={<Italic size={17} />} />
              <ToolButton disabled={busy} label="Link" onClick={addLink} icon={<LinkIcon size={17} />} />
              <ToolButton
                disabled={busy}
                label="Heading"
                pressed={within(editor.state, nodes.heading)}
                onClick={() =>
                  run(
                    within(editor.state, nodes.heading)
                      ? setBlockType(nodes.paragraph)
                      : setBlockType(nodes.heading, { level: 2 }),
                  )
                }
                icon={<Heading2 size={17} />}
              />
              <ToolButton disabled={busy} label="Bulleted list" onClick={() => run(wrapInList(nodes.bullet_list))} icon={<List size={17} />} />
              <ToolButton disabled={busy} label="Numbered list" onClick={() => run(wrapInList(nodes.ordered_list))} icon={<ListOrdered size={17} />} />
              <ToolButton
                disabled={busy}
                label="Checklist"
                onClick={() => {
                  if (!itemAround(editor.state)) run(wrapInList(nodes.bullet_list));
                  run(toggleChecklist);
                }}
                icon={<ListChecks size={17} />}
              />
              <ToolButton
                disabled={busy}
                label="Quote"
                pressed={within(editor.state, nodes.blockquote)}
                onClick={() => run(within(editor.state, nodes.blockquote) ? lift : wrapIn(nodes.blockquote))}
                icon={<Quote size={17} />}
              />
              <ToolButton
                disabled={busy}
                label="Code"
                pressed={within(editor.state, nodes.code_block)}
                onClick={() =>
                  run(within(editor.state, nodes.code_block) ? setBlockType(nodes.paragraph) : setBlockType(nodes.code_block))
                }
                icon={<Code size={17} />}
              />
              <ToolButton label="Undo" disabled={busy || undoDepth(editor.state) === 0} onClick={() => run(undo)} icon={<Undo2 size={17} />} />
              <ToolButton label="Redo" disabled={busy || redoDepth(editor.state) === 0} onClick={() => run(redo)} icon={<Redo2 size={17} />} />
              <span className="page-toolbar-gap" />
              <button className="button secondary" onClick={stopEditing} disabled={busy}>
                Cancel
              </button>
              <button className="button primary" onClick={() => void save()} disabled={busy || !dirty}>
                {busy ? "Saving…" : "Save"}
              </button>
            </div>
          )}
        </div>
      )}
      {mode === "edit" && page && (page.data.kind === "evernote" || page.data.kind === "notion") && (
        <p className="page-notice">
          Saving keeps this page in Uncloud’s simpler layout
          {page.simplified.length > 0 && `, without its ${nameTogether(page.simplified.map((what) => SIMPLIFIED[what]))}`}.
          {host.shared
            ? " The page as it is now goes to the Trash of whoever shared it, where they can get it back for 30 days."
            : " The page as it is now goes to Trash, where you can get it back for 30 days."}
        </p>
      )}
      {conflict && (
        <div className="page-notice page-warning" role="alert">
          <p>
            This page changed since you opened it, on another computer or in another window. Your changes aren’t saved
            yet.
          </p>
          <div className="page-notice-actions">
            {host.saveCopy && (
              <button className="button primary" onClick={() => void saveCopy()} disabled={busy}>
                Save mine as a copy
              </button>
            )}
            <button className="button secondary" onClick={reload} disabled={busy}>
              Reload the page
            </button>
          </div>
        </div>
      )}
      {ended && (
        <div className="page-notice page-warning" role="alert">
          <p>You’ve been signed out, so your changes aren’t saved. Copy them if you want to keep them, then sign in again.</p>
          {host.signedOut && (
            <div className="page-notice-actions">
              <button className="button primary" onClick={() => host.signedOut?.()}>
                Sign in again
              </button>
            </div>
          )}
        </div>
      )}
      {message && (
        <p className="page-notice" role="status">
          {message}
        </p>
      )}
      {!page && (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={22} />
          Opening…
        </div>
      )}
      <div className="page-scroll" ref={scroller}>
        <div ref={mount} className="page-sheet" />
        {picked && canComment && (
          <button
            className="button primary comment-on-passage"
            style={{ top: picked.top, left: picked.left }}
            // Taken as soon as it's pressed: a tap can let go of the words picked before a click
            // arrives, which would take the button away first. Clicked from the keyboard, too.
            onPointerDown={(event) => {
              event.preventDefault();
              commentOnPicked();
            }}
            onMouseDown={(event) => event.preventDefault()}
            onClick={commentOnPicked}
          >
            <MessageSquarePlus size={15} />
            Comment
          </button>
        )}
      </div>
    </div>
  );
}

function ToolButton({
  label,
  icon,
  onClick,
  pressed,
  disabled,
}: {
  label: string;
  icon: ReactNode;
  onClick: () => void;
  pressed?: boolean;
  disabled?: boolean;
}) {
  return (
    <button
      className="icon-button"
      aria-label={label}
      title={label}
      aria-pressed={pressed}
      disabled={disabled}
      // Keeps the selection in the page while the button is pressed.
      onMouseDown={(event) => event.preventDefault()}
      onClick={onClick}
    >
      {icon}
    </button>
  );
}
