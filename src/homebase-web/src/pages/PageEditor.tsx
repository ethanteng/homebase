import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import type { DragEvent as Dragging, ReactNode } from "react";
import {
  Bold,
  Code,
  ExternalLink,
  Folder,
  Heading2,
  Italic,
  Link as LinkIcon,
  List,
  ListChecks,
  ListOrdered,
  LoaderCircle,
  MessageSquarePlus,
  Monitor,
  Paperclip,
  Pencil,
  Quote,
  Redo2,
  Undo2,
} from "lucide-react";
import { DOMSerializer } from "prosemirror-model";
import type { Command, EditorState } from "prosemirror-state";
import { Decoration, DecorationSet, EditorView } from "prosemirror-view";
import type { DirectEditorProps } from "prosemirror-view";
import { lift, setBlockType, toggleMark, wrapIn } from "prosemirror-commands";
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { wrapInList } from "prosemirror-schema-list";
import { nameTogether, ProblemError } from "../api";
import { today } from "../calendarTime";
import type { AppDiff } from "../appsApi";
import type { Passage } from "../comments";
import DayPicker from "../DayPicker";
import { chosenOver } from "../days";
import type { When } from "../days";
import Menu, { MenuItem } from "../Menu";
import PickFiles from "../PickFiles";
import { findPassage, MAX_QUOTE, pageText, passageBetween } from "./anchors";
import { AttachedFiles } from "./AttachedFiles";
import { changedMarks } from "./changed";
import { cleanPage, unstyled } from "./clean";
import type { Simplified } from "./clean";
import { atTitle, checklist, within } from "./commands";
import { attachedName, attachedTo } from "./files";
import { formatted, fromMarkdown } from "./markdown";
import { DownloadPageDraft } from "./PageDrafts";
import { isPicture } from "./pictures";
import type { MyFile } from "./pictures";
import { pageParser, pageSchema } from "./schema";
import type { Lead, Sitting } from "./sitting";
import { CellView, TableView } from "./tables";
import { allowedLink, isPage, linkTarget } from "./urls";
import type { LinkTarget } from "./urls";
import { FileView, ItemView, PictureView, whenOf } from "./views";
import type { Picking } from "./views";

const { nodes, marks } = pageSchema;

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

/** What an app around the editor does itself, as the iPhone app does: the buttons, the days and opening links. */
export interface Around {
  /** The editor, for its buttons to change, and null once it's gone. */
  onEditor: (editor: EditorView | null) => void;
  /** Picks a checklist line's day. */
  onPickDay: (line: Picking) => void;
  /** Opens what a link in the page leads to, given how the page says it. */
  onFollow: (target: LinkTarget, href: string) => void;
  /** Opens what the host says a link leads to. */
  onLead: (lead: Lead) => void;
}

const NOT_SHOWN = "This can’t be shown here, and only editors can download it.";

/** Draws again whenever anything about an open page changes. */
export function useSitting(sitting: Sitting | null): number {
  return useSyncExternalStore(
    useCallback((listener: () => void) => sitting?.subscribe(listener) ?? (() => undefined), [sitting]),
    () => sitting?.version ?? 0,
  );
}

/** The checklist line the cursor is in, which an app without a pointer to hover with offers a day on. */
function lineHere(state: EditorState): DecorationSet {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--)
    if ($from.node(depth).type === nodes.list_item)
      return DecorationSet.create(state.doc, [Decoration.node($from.before(depth), $from.after(depth), { class: "here" })]);
  return DecorationSet.empty;
}

type NodeViews = NonNullable<DirectEditorProps["nodeViews"]>;

/** Where something is in the scrolling page, for drawing beside it. */
interface Spot {
  top: number;
  left: number;
}

/** The files somebody has dropped, without any folders among them, and whether there were some. */
function dropped(data: DataTransfer | null): { files: File[]; folders: boolean } {
  const files = Array.from(data?.files ?? []);
  const items = Array.from(data?.items ?? []).filter((item) => item.kind === "file");
  const kept = files.filter((_, index) => items[index]?.webkitGetAsEntry?.()?.isDirectory !== true);
  return { files: kept, folders: kept.length < files.length };
}

/** How wide the days to pick from are, with a little room either side of them. */
const PICKER = 312;

/** Where a link goes as it's shown: no longer than it has to be, and another page by its name. */
const shortAddress = (href: string) => {
  const web = /^(https?:\/\/(www\.)?|mailto:|tel:)/i;
  let plain = href.replace(web, "").replace(/\/$/, "");
  if (!web.test(href))
    try {
      plain = decodeURIComponent(plain).replace(/^.*\//, "").replace(/\.html?$/i, "");
    } catch {
      // Not written as an address is, so it's shown as it's written.
    }
  return plain.length > 42 ? `${plain.slice(0, 40)}…` : plain;
};

/**
 * One open page: what it says, the buttons to change it with, and whatever somebody has to be told about
 * saving it. It saves itself as it's typed (sitting.ts), so there's no button for that. A page made here
 * is always being changed; one from Evernote or Notion is once somebody says so. Comments on its passages
 * show as highlights.
 *
 * It knows nothing of what's around it, so it can be a note beside the list of them, a file over My files,
 * a shared link's page, or all there is in a window of its own.
 */
export function PageEditor({
  sitting,
  onOpen,
  annotations,
  lead,
  actions,
  notice,
  changed,
  focus = false,
  around,
}: {
  sitting: Sitting;
  /** Opens another page this one links to. */
  onOpen: (path: string) => void;
  annotations?: Annotations;
  /** Ahead of the buttons: the way back, or what it's called. */
  lead?: ReactNode;
  /** After them. */
  actions?: ReactNode;
  /** Over the page, under the buttons. */
  notice?: ReactNode;
  /** What an app changed in it, to mark where that is, for as long as the page is as it was left. */
  changed?: AppDiff | null;
  /** Starts with the cursor in it. */
  focus?: boolean;
  /** Does without buttons and days of its own. */
  around?: Around;
}) {
  useSitting(sitting);
  const { host, state, editing, trouble } = sitting;
  const theirs = sitting.path !== null && host.shared?.(sitting.path) === true;
  const ready = state !== null;
  const [message, setMessage] = useState<string | null>(null);
  const mount = useRef<HTMLDivElement | null>(null);
  const view = useRef<EditorView | null>(null);
  const scroller = useRef<HTMLDivElement | null>(null);
  const chooser = useRef<HTMLInputElement | null>(null);
  const focusing = useRef(focus);
  // The highlights on the page, read by the editor whenever it draws.
  const highlights = useRef<DecorationSet>(DecorationSet.empty);
  // What an app changed, marked in the page it was worked out for and no other.
  const byApp = useRef<{ doc: EditorState["doc"]; marks: Decoration[] } | null>(null);
  const notes = useRef(annotations);
  notes.current = annotations;
  // Words picked to comment on, and where the button to do it goes.
  const [picked, setPicked] = useState<({ passage: Passage } & Spot) | null>(null);
  // The checklist line whose day is being picked, and the link the cursor is in.
  const [picking, setPicking] = useState<(Picking & Spot) | null>(null);
  // What's been chosen in it so far, and what's done with that.
  const choosing = useRef<When | null>(null);
  const finish = useRef<(when: When) => void>(() => {});
  const [link, setLink] = useState<({ href: string } & Spot) | null>(null);
  // Choosing out of My files, for where the cursor was.
  const [choosingMine, setChoosingMine] = useState(false);

  /** Finds each comment's passage in the page as it is now, highlights it, and says which were found. */
  const paint = useCallback((shown: EditorState) => {
    const marks = notes.current?.marks;
    if (!marks?.length) {
      highlights.current = DecorationSet.empty;
      notes.current?.onFound([]);
      return;
    }
    const active = notes.current?.active ?? null;
    const text = pageText(shown.doc);
    const found: string[] = [];
    const decorations: Decoration[] = [];
    for (const mark of marks) {
      const where = findPassage(text, mark);
      if (!where) continue;
      found.push(mark.id);
      decorations.push(
        Decoration.inline(where.from, where.to, {
          class: mark.id === active ? "comment-mark active" : "comment-mark",
          "data-comment": mark.id,
        }),
      );
    }
    highlights.current = DecorationSet.create(shown.doc, decorations);
    notes.current?.onFound(found);
  }, []);

  const opens = useRef(onOpen);
  opens.current = onOpen;
  const outside = useRef(around);
  outside.current = around;
  const following = useRef(0);
  useLayoutEffect(() => () => {
    following.current++;
  }, [sitting, host]);
  const follow = useCallback(
    (href: string) => {
      const number = ++following.current;
      const path = sitting.path ?? "";
      const target = linkTarget(path, href);
      const asSaid = () => {
        if (target && outside.current) return outside.current.onFollow(target, href);
        if (target?.kind === "web") {
          window.open(target.href, "_blank", "noopener,noreferrer");
          return;
        }
        if (target?.kind === "place") return;
        if (target?.kind === "path" && isPage(target.path)) {
          setMessage(null);
          opens.current(target.path);
          return;
        }
        const url = target?.kind === "path" ? host.file(path, href, target.path) : null;
        if (url) window.open(url, "_blank", "noopener");
        else setMessage(attachedName(href, sitting.attachmentFolder) !== null ? NOT_SHOWN : "That link leads to something that can’t be opened here.");
      };
      // Resolve a shared page's relative links on the host, even if they go above its reader's shortened address.
      // What's attached to the page comes along with it.
      const asked = allowedLink(href) !== null && attachedName(href, sitting.attachmentFolder) === null ? host.lead?.(path, href, target) : null;
      if (!asked) return asSaid();
      setMessage(null);
      asked.then(
        (lead) => {
          if (following.current !== number || (sitting.path ?? "") !== path) return;
          if (lead.place === "beside") asSaid();
          else if (outside.current) outside.current.onLead(lead);
          else if (lead.place === "here") opens.current(lead.path);
          else if (lead.url) window.open(lead.url, "_blank", "noopener,noreferrer");
          else setMessage(NOT_SHOWN);
        },
        (failure: unknown) => {
          if (following.current !== number || (sitting.path ?? "") !== path) return;
          // Older hosts answered with the app itself, or with the generic missing-endpoint problem.
          if (failure instanceof SyntaxError || (failure instanceof ProblemError && failure.status === 404 && failure.message === "This endpoint doesn’t exist.")) asSaid();
          else if (failure instanceof ProblemError) setMessage(failure.message);
          // Not reached: a page is followed as it's written, since the iPhone can still show one that's been read before.
          else if (target?.kind === "path" && isPage(target.path)) asSaid();
          else setMessage("Uncloud can’t be reached.");
        },
      );
    },
    [sitting, host],
  );

  /** Adds whatever somebody has chosen, dropped or pasted: where that is, or else where the cursor is. */
  const add = useCallback(
    (files: (File | MyFile)[], at?: number) => {
      const editor = view.current;
      if (!editor) return;
      // An app around this, or a host, that takes only pictures.
      const taken = sitting.holdsFiles ? files : files.filter(isPicture);
      setMessage(taken.length < files.length ? "Only pictures can be added: JPEG, PNG, GIF, WebP, AVIF or HEIC." : null);
      sitting.add(taken, at ?? editor.state.selection.to);
    },
    [sitting],
  );
  /** What's dropped on the page, or around it, where a browser would otherwise open it in place of everything here. */
  const drop = useCallback(
    (data: DataTransfer | null, at?: number) => {
      const { files, folders } = dropped(data);
      if (files.length > 0) add(files, at);
      if (folders) setMessage("Folders can’t be attached. Compress one first, then attach that.");
    },
    [add],
  );

  // The page on the screen: shown, or changed, from the same document.
  useEffect(() => {
    if (!ready || !mount.current) return;
    paint(sitting.state!);
    /** Where a part of the window is in the page as it scrolls. */
    const spot = (left: number, bottom: number, most: number): Spot => {
      const area = scroller.current!;
      const frame = area.getBoundingClientRect();
      return {
        top: bottom - frame.top + area.scrollTop + 4,
        left: Math.max(8, Math.min(left - frame.left + area.scrollLeft, frame.width - most)),
      };
    };
    const pick = (line: Picking) => {
      if (outside.current) return outside.current.onPickDay(line);
      // The button that opened it shuts it, with whatever's been chosen.
      if (choosing.current) return finish.current(choosing.current);
      const box = line.anchor.getBoundingClientRect();
      choosing.current = line.when;
      setPicking({ ...line, ...spot(box.left, box.bottom, PICKER) });
    };
    const views = (): NodeViews => ({
      image: (node) => new PictureView(node, host, sitting.path ?? ""),
      file: (node) => new FileView(node),
      table: (node, editorView, getPos) => new TableView(node, editorView, getPos, () => sitting.supportsColumnWidths),
      table_cell: (node) => new CellView(node),
      table_header: (node) => new CellView(node),
      list_item: (node, editorView, getPos) =>
        new ItemView(node, editorView, getPos, sitting.path === null || host.days?.(sitting.path) ? pick : null),
    });
    // "Tomorrow" isn't, the day after: in a page left open overnight, each line's day is said again.
    let drawn = today();
    const checkDay = () => {
      if (drawn === today()) return;
      drawn = today();
      editor.setProps({ nodeViews: views() });
    };
    window.addEventListener("focus", checkDay);
    const dayTimer = window.setInterval(checkDay, 60_000);
    // The words alone of what's being pasted or dropped, which an app can send along with the same in its own font.
    let words = "";
    const parser = pageParser(() => sitting.attachmentFolder);
    const editor: EditorView = new EditorView(mount.current, {
      state: sitting.state!,
      editable: () => sitting.editing && !sitting.locked,
      decorations: (state) =>
        outside.current ? lineHere(state)
        // A copy, since the list that's added is emptied.
        : byApp.current?.doc === state.doc ? highlights.current.add(state.doc, [...byApp.current.marks])
        : highlights.current,
      attributes: { class: "page-content", "aria-label": "Page", ...(editing ? { role: "textbox", "aria-multiline": "true" } : {}) },
      nodeViews: views(),
      // A picture or a file is copied with the page it's in, which is the only one its address means anything from.
      clipboardSerializer: new DOMSerializer(
        {
          ...DOMSerializer.nodesFromSchema(pageSchema),
          image: (node) => ["img", { alt: node.attrs.alt as string, "data-src": node.attrs.src as string, "data-page": sitting.path ?? "" }],
          file: (node) => ["a", { "data-file": node.attrs.href as string, "data-page": sitting.path ?? "" }, node.attrs.name as string],
        },
        {
          ...DOMSerializer.marksFromSchema(pageSchema),
          link: (mark) => ["a", { href: mark.attrs.href as string }, 0],
        },
      ),
      domParser: parser,
      clipboardParser: parser,
      transformPastedHTML: (html) => {
        const pasted = new DOMParser().parseFromString(unstyled(html), "text/html");
        const meant = formatted(pasted.body) ? null : fromMarkdown(words);
        if (meant !== null) return meant;
        for (const image of pasted.querySelectorAll("img")) {
          const src = image.getAttribute("data-page") === sitting.path ? image.getAttribute("data-src") : null;
          if (src === null) image.remove();
          else image.setAttribute("src", src);
        }
        // Only its name goes into another page.
        for (const file of pasted.querySelectorAll("a[data-file]"))
          if (file.getAttribute("data-page") === sitting.path) file.setAttribute("href", file.getAttribute("data-file")!);
        // An older host only keeps the table itself. Show pasted tables at their automatic widths there.
        if (!sitting.supportsColumnWidths)
          for (const cell of pasted.querySelectorAll("td[data-colwidth], th[data-colwidth]")) cell.removeAttribute("data-colwidth");
        return cleanPage(pasted).body.innerHTML;
      },
      clipboardTextParser: (text, $context, plain) => {
        const meant = plain ? null : fromMarkdown(text);
        // Nothing has the editor put it in as it is, a line to a paragraph, though its types don't say so.
        if (meant === null) return null!;
        const { body } = new DOMParser().parseFromString(meant, "text/html");
        return parser.parseSlice(body, { context: $context });
      },
      handlePaste: (_view, event) => {
        const files = Array.from(event.clipboardData?.files ?? []);
        if (!(sitting.holdsFiles ? files.length > 0 : files.some(isPicture)) || !sitting.holdsPictures) return false;
        // Some apps put a picture of the words on the clipboard along with them.
        const html = event.clipboardData!.getData("text/html");
        if (new DOMParser().parseFromString(html, "text/html").body.textContent?.trim()) return false;
        add(files);
        return true;
      },
      handleDrop: (_view, event) => {
        const { dataTransfer, clientX, clientY } = event as DragEvent;
        if (!dataTransfer?.files.length) return false;
        if (sitting.holdsPictures) drop(dataTransfer, editor.posAtCoords({ left: clientX, top: clientY })?.pos);
        return true;
      },
      handleDOMEvents: {
        paste: (_view, event) => {
          words = event.clipboardData?.getData("text/plain") ?? "";
        },
        drop: (_view, event) => {
          words = event.dataTransfer?.getData("text/plain") ?? "";
        },
        click: (_view, event) => {
          const comment = (event.target as Element | null)?.closest?.("[data-comment]");
          if (comment && window.getSelection()?.isCollapsed !== false) notes.current?.onMark(comment.getAttribute("data-comment") ?? "");
          const pressed = (event.target as Element | null)?.closest?.("a[data-href]");
          if (!pressed) return false;
          event.preventDefault();
          // In a page being changed, a click puts the cursor in the link, and the way to open it beside it. A file is one
          // thing, with nothing in it to change.
          if (editing && !event.metaKey && !event.ctrlKey && !pressed.classList.contains("page-file")) return false;
          follow(pressed.getAttribute("data-href") ?? "");
          return true;
        },
        keydown: (_view, event) => {
          const pressed = (event.target as Element | null)?.closest?.("a[data-href]");
          if (editing || !pressed || event.key !== "Enter") return false;
          event.preventDefault();
          follow(pressed.getAttribute("data-href") ?? "");
          return true;
        },
      },
      dispatchTransaction: (tr) => sitting.dispatch(tr),
    });
    view.current = editor;
    outside.current?.onEditor(editor);

    const linkAt = (shown: EditorState) => {
      const { $from, empty } = shown.selection;
      const mark = editing && empty && editor.hasFocus() ? marks.link.isInSet($from.marks()) : undefined;
      if (!mark) return setLink(null);
      try {
        const at = editor.coordsAtPos($from.pos);
        setLink({ href: mark.attrs.href as string, ...spot(at.left, at.bottom, 60) });
      } catch {
        setLink(null);
      }
    };
    let locked = sitting.locked;
    const stop = sitting.subscribe(() => {
      const next = sitting.state;
      if (next && next !== editor.state) {
        // Found again in the page as it is now, so a highlight is never drawn where its words no longer are.
        if (!next.doc.eq(editor.state.doc) && notes.current?.marks.length) paint(next);
        editor.updateState(next);
        linkAt(next);
      }
      if (locked !== sitting.locked) {
        locked = sitting.locked;
        editor.setProps({});
      }
    });
    if (focusing.current && editing) {
      focusing.current = false;
      sitting.dispatch(atTitle(sitting.state!));
      editor.focus();
    }
    return () => {
      stop();
      window.removeEventListener("focus", checkDay);
      window.clearInterval(dayTimer);
      choosing.current = null;
      setPicking(null);
      setLink(null);
      editor.destroy();
      if (view.current === editor) {
        view.current = null;
        outside.current?.onEditor(null);
      }
    };
  }, [sitting, ready, editing, host, follow, paint, add, drop]);

  // The passages comments are about, highlighted where they're found, and the one picked most of all:
  // drawn whenever the comments change, and whenever the page is drawn afresh.
  const commentMarks = annotations?.marks;
  const active = annotations?.active ?? null;
  useEffect(() => {
    if (!view.current) return;
    paint(view.current.state);
    view.current.setProps({});
  }, [ready, editing, commentMarks, active, paint]);

  // What an app changed, marked when somebody asks to see it, and no longer once they type.
  useEffect(() => {
    const editor = view.current;
    if (!editor) return;
    byApp.current = changed ? { doc: editor.state.doc, marks: changedMarks(editor.state.doc, changed) } : null;
    editor.setProps({});
  }, [ready, editing, changed]);

  // The passage of the comment picked in the list, brought into sight.
  useEffect(() => {
    if (!active) return;
    mount.current?.querySelector(`[data-comment="${CSS.escape(active)}"]`)?.scrollIntoView({ block: "center", behavior: "smooth" });
  }, [active]);

  // Words picked, offered to comment on.
  const canComment = !!annotations?.onComment;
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
  }, [canComment, ready]);

  const commentOnPicked = () => {
    if (!picked) return;
    annotations?.onComment?.(picked.passage);
    window.getSelection()?.removeAllRanges();
    setPicked(null);
  };

  const run = (command: Command) => {
    const editor = view.current;
    if (!editor) return;
    command(editor.state, editor.dispatch);
    editor.focus();
  };

  const addLink = () => {
    const editor = view.current;
    if (!editor) return;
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
    const mark = marks.link.create({ href });
    editor.dispatch(
      empty ? editor.state.tr.insert(from, pageSchema.text(typed.trim(), [mark])) : editor.state.tr.addMark(from, to, mark),
    );
    editor.focus();
  };

  const pickDay = (chosen: When) => {
    const editor = view.current;
    const at = picking?.at();
    const shown = picking?.when;
    choosing.current = null;
    setPicking(null);
    const line = editor && at !== undefined ? editor.state.doc.nodeAt(at) : null;
    if (!editor || !shown || at === undefined || line?.type !== nodes.list_item || line.attrs.checked === null) return;
    const now = whenOf(line);
    const { day, time, repeat, turn } = chosenOver(now, shown, chosen);
    const same = now.day === day && now.time === time && now.repeat === repeat && now.turn === turn;
    // Where it was among one day's says nothing of where it is among another's.
    const order = line.attrs.day === day ? (line.attrs.order as string | null) : null;
    if (!same) editor.dispatch(editor.state.tr.setNodeMarkup(at, undefined, { ...line.attrs, day, time, repeat, turn, order }));
    editor.focus();
  };
  finish.current = pickDay;

  /** What somebody has chosen to do about a page that can't be saved, saying so if that can't be done either. */
  const resolve = async (work: () => Promise<string | null>) => {
    setMessage(null);
    try {
      setMessage(await work());
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
    }
  };
  const keepCopy = () =>
    resolve(async () => {
      const copy = await sitting.keepCopy();
      const where = copy.path !== null || !theirs ? "beside this one" : "for whoever shared it";
      return `Your changes are saved as “${copy.name}”, ${where}. This is the newer version.`;
    });
  const takeTheirs = () => {
    if (!window.confirm("What you typed will be lost. Show the newer version anyway?")) return;
    void resolve(async () => {
      await sitting.takeTheirs();
      return null;
    });
  };

  const { locked } = sitting;
  const bar = !around && (!!lead || !!actions || editing || sitting.editable);
  const first = state?.doc.firstChild;
  const untitled = editing && first?.type === nodes.heading && first.content.size === 0;

  const doc = state?.doc;
  const attached = useMemo(() => (doc ? attachedTo(doc) : []), [doc]);
  const files = attached.length > 0 && (
    <AttachedFiles
      files={attached}
      sizes={sitting.sizes}
      onOpen={follow}
      download={(href) => {
        // An app around this opens a file where it can be kept from.
        if (around) return null;
        const target = linkTarget(sitting.path ?? "", href);
        return (target?.kind === "path" && host.download?.(sitting.path ?? "", href, target.path)) || null;
      }}
    />
  );
  const takes = editing && !locked && sitting.holdsPictures;
  const dropping = (event: Dragging) => takes && !event.defaultPrevented && event.dataTransfer.types.includes("Files");

  return (
    <div
      className="page-view"
      onDragOver={(event) => {
        if (dropping(event)) event.preventDefault();
      }}
      onDrop={(event) => {
        if (!dropping(event)) return;
        event.preventDefault();
        drop(event.dataTransfer);
      }}
    >
      {bar && (
        <div className="page-bar">
          {lead}
          {editing && state && (
            <div className="page-toolbar" role="toolbar" aria-label="Formatting">
              <span className="page-tools">
                <ToolButton disabled={locked} label="Bold" onClick={() => run(toggleMark(marks.strong))} icon={<Bold size={17} />} />
                <ToolButton disabled={locked} label="Italic" onClick={() => run(toggleMark(marks.em))} icon={<Italic size={17} />} />
                <ToolButton
                  disabled={locked}
                  label="Heading"
                  pressed={within(state, nodes.heading)}
                  onClick={() =>
                    run(within(state, nodes.heading) ? setBlockType(nodes.paragraph) : setBlockType(nodes.heading, { level: 2 }))
                  }
                  icon={<Heading2 size={17} />}
                />
              </span>
              <span className="page-tools">
                <ToolButton disabled={locked} label="Bulleted list" onClick={() => run(wrapInList(nodes.bullet_list))} icon={<List size={17} />} />
                <ToolButton disabled={locked} label="Numbered list" onClick={() => run(wrapInList(nodes.ordered_list))} icon={<ListOrdered size={17} />} />
                <ToolButton
                  disabled={locked}
                  label="Checklist"
                  onClick={() => run(checklist)}
                  icon={<ListChecks size={17} />}
                />
              </span>
              <span className="page-tools">
                <ToolButton disabled={locked} label="Link" onClick={addLink} icon={<LinkIcon size={17} />} />
                {sitting.holdsMine ? (
                  <Menu label="Attach" trigger={<Paperclip size={17} />} disabled={locked}>
                    <MenuItem icon={<Monitor size={18} />} onClick={() => chooser.current?.click()}>
                      From this computer
                    </MenuItem>
                    <MenuItem icon={<Folder size={18} />} onClick={() => setChoosingMine(true)}>
                      From My files
                    </MenuItem>
                  </Menu>
                ) : (
                  sitting.holdsPictures && (
                    <ToolButton disabled={locked} label="Attach" onClick={() => chooser.current?.click()} icon={<Paperclip size={17} />} />
                  )
                )}
                <ToolButton
                  disabled={locked}
                  label="Quote"
                  pressed={within(state, nodes.blockquote)}
                  onClick={() => run(within(state, nodes.blockquote) ? lift : wrapIn(nodes.blockquote))}
                  icon={<Quote size={17} />}
                />
                <ToolButton
                  disabled={locked}
                  label="Code"
                  pressed={within(state, nodes.code_block)}
                  onClick={() => run(within(state, nodes.code_block) ? setBlockType(nodes.paragraph) : setBlockType(nodes.code_block))}
                  icon={<Code size={17} />}
                />
              </span>
              <span className="page-tools">
                <ToolButton label="Undo" disabled={locked || undoDepth(state) === 0} onClick={() => run(undo)} icon={<Undo2 size={17} />} />
                <ToolButton label="Redo" disabled={locked || redoDepth(state) === 0} onClick={() => run(redo)} icon={<Redo2 size={17} />} />
              </span>
            </div>
          )}
          <span className="page-bar-end">
            {sitting.late && !trouble && (
              <span className="page-saving" role="status">
                Saving…
              </span>
            )}
            {!editing && sitting.editable && (
              <button className="button secondary page-edit" onClick={() => sitting.edit()}>
                <Pencil size={16} />
                Edit
              </button>
            )}
            {actions}
          </span>
        </div>
      )}
      {editing && (sitting.kind === "evernote" || sitting.kind === "notion") && (
        <p className="page-notice">
          Your first change switches this page to Uncloud’s simpler layout
          {sitting.simplified.length > 0 && `, without its ${nameTogether(sitting.simplified.map((what) => SIMPLIFIED[what]))}`}.
          {theirs
            ? " The page as it is now goes to the Trash of whoever shared it, where they can get it back for 30 days."
            : " The page as it is now goes to Trash, where you can get it back for 30 days."}
        </p>
      )}
      {notice}
      {trouble?.kind === "changed" && (
        <div className="page-notice page-warning" role="alert">
          <p>This page changed on another computer or in another window, so your changes to it aren’t saved yet.</p>
          <div className="page-notice-actions">
            {host.saveCopy && (
              <button className="button primary" onClick={() => void keepCopy()} disabled={locked}>
                Save mine as a copy
              </button>
            )}
            {!host.saveCopy && sitting.unsaved && <DownloadPageDraft sitting={sitting} disabled={locked} />}
            <button className="button secondary" onClick={takeTheirs} disabled={locked}>
              Show the newer version
            </button>
          </div>
        </div>
      )}
      {trouble?.kind === "gone" && (
        <div className="page-notice page-warning" role="alert">
          <p>
            {theirs ? "This page has been deleted, or isn’t shared with you any more." : "This page isn’t here any more. It’s been deleted, moved or renamed."}
          </p>
          {sitting.unsaved && (
            <div className="page-notice-actions">
              {sitting.canKeepAsNote ? (
                <button className="button primary" onClick={() => void sitting.keepAsNew()}>
                  Save as a new note
                </button>
              ) : (
                <DownloadPageDraft sitting={sitting} />
              )}
            </div>
          )}
        </div>
      )}
      {trouble?.kind === "ended" && (
        <div className="page-notice page-warning" role="alert">
          <p>You’ve been signed out, so your latest changes aren’t saved. They’re kept in this window until you sign in again.</p>
          {host.signedOut && (
            <div className="page-notice-actions">
              <button className="button primary" onClick={() => host.signedOut?.()}>
                Sign in again
              </button>
            </div>
          )}
        </div>
      )}
      {trouble?.kind === "failing" && (
        <p className="page-notice page-warning" role="alert">
          Your latest changes aren’t saved yet. {trouble.message}
        </p>
      )}
      {message && (
        <p className="page-notice" role="status">
          {message}
        </p>
      )}
      {!ready && (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={22} />
          Opening…
        </div>
      )}
      <div className="page-scroll" ref={scroller}>
        <div ref={mount} className={untitled ? "page-sheet untitled" : "page-sheet"} />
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
        {link && !picked && (
          <button
            type="button"
            className="page-open-link"
            style={{ top: link.top, left: link.left }}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => follow(link.href)}
          >
            <ExternalLink size={14} />
            {shortAddress(link.href)}
          </button>
        )}
        {picking && (
          <DayPicker
            when={picking.when}
            onChange={(chosen) => {
              choosing.current = chosen;
            }}
            onClose={pickDay}
            opener={picking.anchor}
            style={{ top: picking.top, left: picking.left }}
          />
        )}
        {around && files}
      </div>
      {!around && files}
      <input
        ref={chooser}
        type="file"
        multiple
        hidden
        aria-label="Choose files"
        onChange={(event) => {
          const chosen = Array.from(event.target.files ?? []);
          event.target.value = "";
          if (chosen.length > 0) add(chosen);
          view.current?.focus();
        }}
      />
      {choosingMine && (
        <PickFiles
          onClose={() => setChoosingMine(false)}
          onPick={(chosen) => {
            setChoosingMine(false);
            add(chosen);
            view.current?.focus();
          }}
        />
      )}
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
