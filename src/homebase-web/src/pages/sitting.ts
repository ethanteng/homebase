import type { Node as PageNode } from "prosemirror-model";
import { EditorState } from "prosemirror-state";
import type { Plugin, Transaction } from "prosemirror-state";
import { Mapping } from "prosemirror-transform";
import { hasColumnWidths, ProblemError, requireColumnWidths, SignedOutError, StalePageError } from "../api";
import type { PageData, PageKind, PageSave, SavedPage } from "../api";
import { newId } from "../ids";
import { inTime, within } from "../patience";
import { keepWork } from "../unsaved";
import { editing } from "./commands";
import type { Simplified } from "./clean";
import { pageDrafts } from "./drafts";
import { bring } from "./merge";
import { attachedName, attachedTo, attachmentFolderOf, folderOfAttachment } from "./files";
import { afterBlock, arrivingPictures, dropArriving, inWords, isPicture, previewOf, putFile, putPicture, showArriving } from "./pictures";
import type { Arriving, MyFile } from "./pictures";
import { readPage, readWritten, says } from "./read";
import { pageSchema } from "./schema";
import { toXhtml } from "./serialize";
import type { LinkTarget } from "./urls";

/**
 * Where pages come from and go to: your own in My files, or a shared link's. Pictures and files a
 * page names are given by the address the page has for them, and where that leads.
 */
export interface PageHost {
  /** Tells these pages from another host's of the same path. */
  id: string;
  /** A page as it is now; or, given the version already here, null when it's still that. */
  load: (path: string, known?: string) => Promise<PageData | null>;
  /** A page as it was last seen here, to show while the host can't be reached. Null when it's not been. */
  kept?: (path: string) => Promise<PageData | null>;
  /** Where a picture beside the page is shown from. */
  picture: (page: string, src: string, resolved: string) => string;
  /** Where a link to a file beside the page opens, or null when it can't be. */
  file: (page: string, href: string, resolved: string) => string | null;
  /** Where a file attached to the page is downloaded from, or null when it can't be. Left out where the app around this does it. */
  download?: (page: string, href: string, resolved: string) => string | null;
  /**
   * Asks where a link leads for whoever's reading, or null when there's no need to: it says where something is in the files of
   * whoever wrote it, which means nothing in anybody else's. Refused, with why, when that isn't shared with them.
   */
  lead?: (page: string, href: string, target: LinkTarget | null) => Promise<Lead> | null;
  /** Saving: your own pages, and a link's that lets people edit. */
  save?: (path: string, content: string, etag: string, save: PageSave) => Promise<SavedPage>;
  /**
   * A path, for a page of your own or a copy the link can open, or `{ inLink: false }` when a link
   * saved the copy into its owner's folder only. The same sitting asking again to keep the same thing gets
   * the same copy.
   */
  saveCopy?: (path: string, content: string, sitting: string) => Promise<string | { name: string; inLink: boolean }>;
  /** What only your own notes have: making one, naming its file, and pictures. */
  notes?: NoteHost;
  /** Whether a checklist line of this page can have a day, which puts it in To-dos. */
  days?: (path: string) => boolean;
  /** Back to signing in, when the session has ended. */
  signedOut?: () => void;
  /** Whether a page is somebody else's, for what's said about where an older version goes: to your Trash, or theirs. */
  shared?: (path: string) => boolean;
}

/** Where a link leads. */
export interface Lead {
  /**
   * A page that opens here, in place of this one; something that comes along with the page, opened as ever; or somewhere
   * else, which is a page when it's in Notes and this is among files, or the other way round.
   */
  place: "here" | "beside" | "note" | "page" | "file" | "folder" | "web";
  /** What it's known by to whoever's reading. */
  path: string;
  /** Where it opens, when that's not here; empty when it can't be. */
  url: string;
}

export interface NoteHost {
  /** Whether a page is a note. */
  has: (path: string) => boolean;
  make: (notebook: string | null, content: string, save: PageSave) => Promise<SavedPage & { path: string }>;
  addPicture: (path: string, picture: File, id: string, signal: AbortSignal) => Promise<string>;
  /** Attaches a file of any other kind. Says what the note calls it by, and how large it is. */
  addFile?: (path: string, file: File, id: string, signal: AbortSignal) => Promise<{ src: string; size: number }>;
  /** Copies one out of My files, as a picture or as a file. */
  copyMine?: (path: string, from: MyFile, what: Arriving["what"], id: string, signal: AbortSignal) => Promise<{ src: string; size?: number }>;
  /** Lets go of a locally staged file when the editor no longer needs it. */
  discard?: (file: File) => void;
  /** A picture to show while it's added, as an address of its own, where that isn't just the file. */
  preview?: (picture: File) => Promise<string | null>;
  /** Names the note's file for its title once the note is left, and says where it is then. */
  name?: (path: string) => Promise<{ path: string }>;
}

/** Why what's here isn't saved. */
export type Trouble =
  /** It couldn't be just now, and is being tried again. */
  | { kind: "failing"; message: string }
  /** The page was changed somewhere else, and whoever's typing has to say which to keep. */
  | { kind: "changed" }
  /** The page was deleted or moved somewhere else. */
  | { kind: "gone" }
  /** The session has ended. */
  | { kind: "ended" };

/**
 * What's typed in a page and isn't known to be saved, with all it takes to go on saving it. Whatever keeps it can
 * outlast this window, as the iPhone app does: iOS closes an app that's in the background whenever it likes.
 */
export interface Draft {
  path: string | null;
  notebook: string | null;
  sitting: string;
  number: number;
  etag: string | null;
  kind: PageKind;
  /** The page the host has, as far as anybody here knew, and the page as it's typed. */
  base: string;
  content: string;
  attachmentFolder?: string | null;
  supportsColumnWidths?: boolean;
}

/** How long after the last key a page is saved, and how long somebody can go on typing before it is anyway. */
const PAUSE = 800;
const MOST = 4000;
/** How long before a save that failed is tried again: longer each time, up to the last. */
const AGAIN = [2000, 4000, 8000, 15_000, 30_000];
/** How often an open page is looked at again, and how long after somebody comes back to it. */
const LOOK = 20_000;
const SETTLE = 600;
/** How long something typed can go unsaved before the page says it's still saving. */
const LATE = 8000;

/** A page as a new note starts: a title to type, and nothing else. */
const blank = () => pageSchema.nodes.doc.create(null, pageSchema.nodes.heading.create({ level: 1 }));

/** The save version is the content tag, without the separately changing attachment snapshot. */
const contentVersion = (tag: string) => tag.replace(/-files-[0-9a-f]{64}"$/, '"');

/** Before the host sent the folder separately, a confirmed attachment was enough to identify it. */
const companionOf = (data: PageData): string | null =>
  data.attachmentFolder !== undefined ? data.attachmentFolder : data.files?.length ? folderOfAttachment(data.files[0].href) : null;

const HOLDS = new Set(["image", "file", "horizontal_rule"]);

/** Whether a page has anything in it worth keeping. */
function holdsSomething(doc: PageNode): boolean {
  let found = false;
  doc.descendants((node) => {
    if (node.isText ? (node.text ?? "").trim().length > 0 : HOLDS.has(node.type.name))
      found = true;
    return !found;
  });
  return found;
}

/** The notebook a note's path says it's in, or null for none. One shared by itself isn't in any that can be said. */
const notebookOf = (path: string) => {
  const folder = path.split("/").slice(0, -1).slice(0, 2).join("/");
  return folder === ".shared" ? null : folder || null;
};

/** Whether a page says, in its head, that somebody has made it a favorite. */
const saysFavorite = (html: string) => /<meta name="favorite" content="yes">/.test(html.slice(0, html.search(/<\/head>/i)));

/**
 * One page open in one editor, from opening it to leaving it (docs/notes.md, Saving as it's typed): what
 * it says here, what the host has, and getting the one to the other.
 *
 * It's apart from whatever shows it, since what's typed has to be saved whether or not anybody is still
 * looking: somebody can go to another note, or another page, the moment after the last key.
 *
 * One save is on its way at a time, each numbered more than the last and made from the version the last
 * answer gave. Until an answer is certain the version stays the one before, which is what lets the host
 * tell this editor's own saves from anybody else's: a save whose answer was lost is simply made again.
 */
export class Sitting {
  /** Where the page is, or null for a note that isn't made yet. */
  path: string | null;
  kind: PageKind = "uncloud";
  /** Whether it can be changed at all, and whether it's being. */
  editable = false;
  editing = false;
  /** Whether the host has said it can keep table column widths. */
  supportsColumnWidths = false;
  /** What saving it will leave out, of a page from Evernote or Notion. */
  simplified: Simplified[] = [];
  state: EditorState | null = null;
  /** Why it couldn't be opened. */
  failure: string | null = null;
  trouble: Trouble | null = null;
  /** Something typed has been waiting a while to be saved. */
  late = false;
  /** Held still while it's renamed, moved or copied, so nothing is typed into what's about to be replaced. */
  locked = false;
  /** When this editor last saved it. */
  savedAt: number | null = null;
  /** Whether it's a favorite of whoever's it is, as it said when it was last read, or as they've said since. */
  favorite = false;
  /** How many copies have been kept beside it. */
  copies = 0;
  /** The last of them: what it says, and what it's called. */
  private kept: { doc: PageNode; name: string; path: string | null } | null = null;
  /** Pictures and files that haven't arrived, or couldn't. */
  pictures: Arriving[] = [];
  /** How large each file attached to it is, by what the page calls it, of those known to be there. */
  sizes: ReadonlyMap<string, number> = new Map();
  private companion: string | null = null;
  get attachmentFolder(): string | null {
    return this.companion ?? attachmentFolderOf(this.path);
  }
  /** Whose it is, so that what one person typed is never sent as somebody else. */
  readonly account = account;

  get isCurrentAccount(): boolean {
    return this.account === account;
  }

  private id = newId();
  private number = 0;
  /** The page the host has, as far as anybody here knows, and which version that is. */
  private base: PageNode | null = null;
  private etag: string | null = null;
  /** What's been done here since the page last sent. */
  private since = new Mapping();
  private sent: PageNode | null = null;
  /** What's been sent that may or may not have arrived. */
  private maybe: PageNode[] = [];
  private sending: Promise<void> | null = null;
  /** Something sent may or may not have arrived, so what the host has isn't known. */
  private uncertain = false;
  private failures = 0;
  private refusals = 0;
  private retryAt = 0;
  private changedAt = 0;
  private waitingSince = 0;
  private timer: number | undefined;
  private lateTimer: number | undefined;
  private lookTimer: number | undefined;
  private looking = false;
  private uploading: Promise<void> = Promise.resolve();
  /** Calls off what's being uploaded, by its id. */
  private calledOff = new Map<string, AbortController>();
  /** About how long the page is, which says how long reading it again can take. */
  private length = 0;
  /** How many places on the screen show it. */
  private shown = 0;
  private leaving = false;
  private closing: Promise<string | null> | null = null;
  closed = false;
  private opening: Promise<void> | null = null;
  private listeners = new Set<() => void>();
  /** Goes up with every change, for whatever draws it to know. */
  version = 0;

  /**
   * @param notebook The notebook a new note goes in, or null for none.
   * @param before Where the page will be once whoever had it open before has finished with it.
   * @param draft What was typed in it before, which goes on being saved from here.
   */
  constructor(
    public host: PageHost,
    path: string | null,
    public notebook: string | null = null,
    private before: Promise<string | null> | null = null,
    draft: Draft | null = null,
  ) {
    this.path = path;
    sittings.add(this);
    if (draft) this.restore(draft);
    else if (path === null && before === null) {
      this.editable = true;
      this.start(blank(), true);
    }
  }

  /** Goes on from what was typed before. It's as though its last save had been sent and never answered. */
  private restore(draft: Draft) {
    this.id = draft.sitting;
    this.number = draft.number;
    this.etag = draft.etag;
    this.kind = draft.kind;
    this.supportsColumnWidths = draft.supportsColumnWidths === true;
    this.editable = true;
    this.length = draft.content.length;
    this.companion = draft.attachmentFolder ?? null;
    const doc = readWritten(draft.content, this.attachmentFolder);
    this.start(doc, true);
    this.base = readWritten(draft.base, this.attachmentFolder);
    this.maybe = [doc];
    this.uncertain = true;
    this.leaving = true;
    this.schedule();
  }

  /** What's typed here and not known to be saved, or null when nothing is. */
  draft(): Draft | null {
    if (!this.state || !this.base || !this.ahead || this.closed) return null;
    const { path, notebook, id: sitting, number, etag, kind } = this;
    return { path, notebook, sitting, number, etag, kind, ...(this.companion && { attachmentFolder: this.companion }), ...(this.supportsColumnWidths && { supportsColumnWidths: true }), base: toXhtml(this.base), content: toXhtml(this.state.doc) };
  }

  /** Whether a save is on its way. */
  get saving(): boolean {
    return this.sending !== null;
  }

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  private emit() {
    this.version++;
    pageDrafts.update(this);
    for (const listener of [...this.listeners]) listener();
    for (const listener of [...watching]) listener(this);
  }

  // ───────────────────────────── Opening it ─────────────────────────────

  /** Reads the page, once. */
  open(): Promise<void> {
    if (this.state) return Promise.resolve();
    if (this.opening) return this.opening;
    this.opening = this.read().finally(() => {
      this.opening = null;
    });
    this.emit();
    return this.opening;
  }

  /**
   * Asks the host for something, as whoever opened this and nobody else. Somebody else can sign in while it's
   * on its way, and then its answer isn't acted on: that would be asking for more as them.
   */
  private async ask<T>(size: number, work: (signal: AbortSignal) => Promise<T>): Promise<T> {
    const mine = () => {
      if (this.account !== account) throw new SignedOutError("Sign in again.");
    };
    mine();
    const answer = await within(size, work);
    mine();
    return answer;
  }

  private async read() {
    this.failure = null;
    try {
      if (this.before) {
        this.path = (await this.before) ?? this.path;
        this.before = null;
      }
      // How long the page is isn't known yet, so there's no saying how long is too long for it.
      const data = await this.ask(Infinity, () => this.host.load(this.path!));
      if (data) this.take(data);
    } catch (error) {
      // Nothing has been changed yet, so a session that's ended goes back to signing in, as elsewhere.
      if (error instanceof SignedOutError && this.account === account && this.host.signedOut) this.host.signedOut();
      else if (!(error instanceof ProblemError || error instanceof SignedOutError) && (await this.readKept())) {
        // Shown as it was last seen here, and looked at again once the host can be reached.
      } else this.failure = error instanceof ProblemError ? error.message : "Uncloud can’t be reached.";
    }
    this.emit();
  }

  /** The page as it was last seen here, if it has been. Says whether it was. */
  private async readKept(): Promise<boolean> {
    const { path } = this;
    if (path === null || !this.host.kept) return false;
    const data = await this.ask(0, () => this.host.kept!(path)).catch(() => null);
    if (data) this.take(data);
    return data !== null;
  }

  private take(data: PageData) {
    this.companion = companionOf(data);
    const { doc, simplified } = readPage(data.html, this.attachmentFolder);
    this.length = data.html.length;
    this.kind = data.kind;
    this.supportsColumnWidths = data.supportsColumnWidths === true;
    this.editable = data.editable && !!this.host.save;
    this.simplified = simplified;
    this.etag = data.etag;
    this.favorite = data.favorite ?? saysFavorite(data.html);
    this.measure(data.files);
    this.uncertain = false;
    // A page made here is always being edited. One from Evernote or Notion is once somebody says so, since
    // the first save changes its layout.
    this.start(doc, this.editable && data.kind === "uncloud");
  }

  private measure(files: PageData["files"] = []) {
    this.sizes = new Map(files.map(({ href, size }) => [href, size] as const));
  }

  private start(doc: PageNode, editing: boolean) {
    this.editing = editing;
    this.base = doc;
    this.since = new Mapping();
    this.state = EditorState.create({ doc, plugins: this.plugins() });
  }

  private plugins(): Plugin[] {
    return this.editing ? [arrivingPictures({ retry: this.retryPicture, forget: this.forgetPicture }), ...editing] : [];
  }

  /** Says whether it's a favorite, which is no change to what's in it. */
  mark(favorite: boolean) {
    this.favorite = favorite;
    this.emit();
  }

  /** Starts changing a page that opened to read. */
  edit() {
    if (!this.state || !this.editable || this.editing) return;
    this.editing = true;
    this.state = this.state.reconfigure({ plugins: this.plugins() });
    this.emit();
  }

  // ───────────────────────────── Changing it ─────────────────────────────

  /** Something done in the editor. Nothing changes a page that's only being read, or is held still. */
  dispatch(tr: Transaction) {
    if (tr.docChanged && (this.locked || !this.editing)) return;
    this.change(tr);
  }

  private change(tr: Transaction) {
    if (!this.state) return;
    const { state, transactions } = this.state.applyTransaction(tr);
    const changed = transactions.some((one) => one.docChanged);
    this.state = state;
    if (changed) {
      for (const one of transactions) this.since.appendMapping(one.mapping);
      this.changedAt = Date.now();
      this.schedule();
    }
    this.emit();
  }

  /** Whether the host may not have what's here. */
  private get ahead(): boolean {
    if (!this.state || !this.base) return false;
    // A new note is made with the first thing typed in it, so one that's opened and left leaves nothing behind.
    if (this.path === null && !this.uncertain) return this.pictures.length > 0 || holdsSomething(this.state.doc);
    return this.uncertain || !this.state.doc.eq(this.base);
  }

  /** Whether closing the page now could lose something. */
  get unsaved(): boolean {
    return this.sending !== null || this.ahead || this.pictures.length > 0;
  }

  /** Whether it waits for somebody to decide something, or to sign in, rather than for a moment to pass. */
  private get stuck(): boolean {
    return (this.trouble !== null && this.trouble.kind !== "failing") || this.account !== account;
  }

  // ───────────────────────────── Saving it ─────────────────────────────

  private schedule() {
    window.clearTimeout(this.timer);
    if (this.closed) return;
    if (!this.ahead) {
      this.waitingSince = 0;
      this.punctual();
      // Whatever couldn't be saved has been undone, so there's nothing left to say about it.
      if (this.trouble?.kind === "failing") this.worked();
      if (this.leaving && !this.unsaved && !this.locked) void this.close();
      return;
    }
    const now = Date.now();
    this.waitingSince ||= now;
    this.lateTimer ??= window.setTimeout(() => {
      this.late = true;
      this.emit();
    }, LATE);
    if (this.sending) return;
    if (this.stuck) {
      const canRescue = this.trouble?.kind === "gone" ? this.canKeepAsNote : this.trouble?.kind === "changed" && !!this.host.saveCopy;
      if (canRescue && this.leaving && !this.locked && this.account === account)
        this.timer = window.setTimeout(() => void this.rescue(), Math.max(0, this.retryAt - now));
      return;
    }
    // A new note is made at once, and one being left doesn't wait for more to be typed.
    const due = (this.path === null && !this.uncertain) || this.leaving ? now : Math.min(this.changedAt + PAUSE, this.waitingSince + MOST);
    // Never longer than between the last tries, whatever becomes of the clock meanwhile.
    const wait = Math.min(Math.max(due, this.retryAt) - now, AGAIN[AGAIN.length - 1]);
    this.timer = window.setTimeout(() => void this.send(), Math.max(0, wait));
  }

  private punctual() {
    window.clearTimeout(this.lateTimer);
    this.lateTimer = undefined;
    this.late = false;
  }

  /** Saves what's here now, or waits for the save that's on its way. */
  private send(): Promise<void> {
    if (this.sending) return this.sending;
    if (!this.ahead || this.stuck || this.closed) return Promise.resolve();
    return this.post();
  }

  /** Sends what's here now, whatever else is on its way. */
  private post(): Promise<void> {
    window.clearTimeout(this.timer);
    const work = this.attempt().finally(() => {
      if (this.sending !== work) return;
      this.sending = null;
      this.schedule();
      this.emit();
    });
    this.sending = work;
    this.emit();
    return work;
  }

  private async attempt(): Promise<void> {
    const doc = this.state!.doc;
    const number = ++this.number;
    this.sent = doc;
    this.maybe.push(doc);
    this.since = new Mapping();
    this.waitingSince = 0;
    // Only the last save's answer says anything: one before it was given up on.
    const latest = () => number === this.number && !this.closed;
    try {
      const content = toXhtml(doc);
      this.length = content.length;
      if (hasColumnWidths(content) && !this.supportsColumnWidths) {
        await this.checkColumnWidths(content, latest);
        if (!latest()) return;
      }
      const answer = await this.ask(content.length, async (signal) => {
        const save = { sitting: this.id, number, signal };
        return this.path !== null && this.etag !== null
          ? { ...(await this.host.save!(this.path, content, this.etag, save)), path: this.path }
          : await this.host.notes!.make(this.notebook, content, save);
      });
      if (!latest()) return;
      this.supportsColumnWidths = answer.supportsColumnWidths === true;
      requireColumnWidths(content, this.supportsColumnWidths);
      this.savedAt = Date.now();
      this.kind = "uncloud";
      this.simplified = [];
      if (answer.merged) {
        if (!(await this.catchUp(doc, answer, latest))) return;
      } else {
        this.path = answer.path;
        this.known(doc, answer.etag);
      }
      this.worked();
    } catch (error) {
      if (latest()) await this.failed(error, doc, latest);
    }
  }

  /** A draft with widths is kept until the host can keep them as well. */
  private async checkColumnWidths(content: string, latest = () => true) {
    const path = this.path;
    if (path !== null) {
      const data = await this.ask(this.length, () => this.host.load(path));
      if (!latest()) return;
      this.supportsColumnWidths = data?.supportsColumnWidths === true;
    }
    requireColumnWidths(content, this.supportsColumnWidths);
  }

  /** What the host has is certain again. */
  private known(doc: PageNode, etag: string) {
    this.base = doc;
    this.etag = etag;
    this.uncertain = false;
    this.maybe = [];
  }

  private worked() {
    this.failures = 0;
    this.refusals = 0;
    this.retryAt = 0;
    this.trouble = null;
    this.punctual();
  }

  /**
   * Lines were ticked elsewhere and the host ticked them in what was sent, so the page it has isn't quite
   * the one here. It's read again before the next save, which would otherwise take the ticks off. Says
   * whether it was: until it has been, the version this goes on from is the one before, and the host ticks
   * the lines again in whatever is sent from that.
   */
  private async catchUp(doc: PageNode, answer: SavedPage & { path: string }, latest: () => boolean): Promise<boolean> {
    this.uncertain = true;
    const data = await this.ask(this.length, () => this.host.load(answer.path));
    if (!latest() || !data) return false;
    // Something else has happened to it since, and more has been typed here: what to do about that is the
    // host's to say, when it's sent what's here from the version before both.
    if (contentVersion(data.etag) !== contentVersion(answer.etag) && !this.state!.doc.eq(doc)) {
      this.retryAt = Date.now() + PAUSE;
      return false;
    }
    this.path = answer.path;
    this.adopt(doc, data);
    return true;
  }

  /** Takes in the page as the host has it, given what it was when the two last said the same. */
  private adopt(before: PageNode, data: PageData) {
    this.companion = companionOf(data);
    this.supportsColumnWidths = data.supportsColumnWidths === true;
    const theirs = readPage(data.html, this.attachmentFolder).doc;
    const same = this.state!.doc.eq(before);
    let tr = bring(this.state!, before, theirs, same ? null : this.since);
    // With nothing typed since, it's shown just as it is.
    if (same && !tr.doc.eq(theirs)) tr = this.state!.tr.replaceWith(0, this.state!.doc.content.size, theirs.content);
    if (tr.docChanged) this.state = this.state!.apply(tr.setMeta("addToHistory", false));
    this.known(theirs, data.etag);
    this.since = new Mapping();
  }

  private async failed(error: unknown, doc: PageNode, latest: () => boolean) {
    if (error instanceof SignedOutError) {
      // Somebody else is signed in by now, and it may have been saved before they were.
      if (this.account !== account) this.uncertain = true;
      this.trouble = { kind: "ended" };
      return;
    }
    if (error instanceof StalePageError) return this.refused(doc, latest);
    if (error instanceof ProblemError && error.status === 404 && (this.path ?? this.notebook) !== null) {
      if (this.path !== null) this.trouble = { kind: "gone" };
      // The notebook a new note was going in has gone. The note hasn't.
      else this.notebook = null;
      return;
    }
    // Uncloud said no, or never answered, in which case what was sent may have arrived all the same.
    const answered = error instanceof ProblemError && error.status < 500 && error.status !== 408;
    if (!answered) this.uncertain = true;
    this.later();
    // A moment without a connection isn't worth saying anything about.
    if (answered || this.failures > 1)
      this.trouble = { kind: "failing", message: error instanceof ProblemError ? error.message : "Uncloud can’t be reached." };
  }

  /** Puts off the next try, for longer each time. */
  private later() {
    this.retryAt = Date.now() + AGAIN[Math.min(this.failures, AGAIN.length - 1)];
    this.failures++;
  }

  /**
   * The page isn't the version this started from. If it says what it did then, or something sent from here,
   * nobody else has changed it: the host restarted, say, and forgot whose the last save was. There's nothing
   * to lose by going on from it. Anything else, and somebody has to choose.
   */
  private async refused(doc: PageNode, latest: () => boolean) {
    this.refusals++;
    try {
      const data = this.refusals > 3 ? null : await this.ask(this.length, () => this.host.load(this.path!));
      if (!latest()) return;
      const theirs = data && readPage(data.html, companionOf(data) ?? this.attachmentFolder).doc;
      const ours = data && theirs && [this.base!, ...this.maybe].reverse().find((one) => says(theirs, one, companionOf(data) ?? this.attachmentFolder));
      if (data && ours) this.known(ours, data.etag);
      else {
        this.trouble = { kind: "changed" };
      }
    } catch (error) {
      if (latest()) await this.failed(error, doc, latest);
    }
  }

  /** Sends what isn't on its way yet, at once: the page may be about to go. */
  hurry() {
    if (!this.ahead || this.stuck || this.closed || (this.sending && this.state!.doc.eq(this.sent!))) return;
    void this.post();
  }

  /** Tries again at once: somebody has signed in again, or there's a connection again. */
  resume() {
    if (this.trouble?.kind === "ended" && this.account === account) this.trouble = null;
    if (this.failure !== null && this.attached) void this.open();
    this.retryAt = 0;
    this.schedule();
    this.emit();
  }

  /** Waits until everything here is saved, and says whether it is. */
  async settle(): Promise<boolean> {
    for (;;) {
      if (!this.unsaved) return true;
      // Let go of meanwhile, and nothing will save it now.
      if (this.closed) return false;
      if (this.stuck || this.pictures.some((picture) => picture.failed !== null)) return false;
      if (this.pictures.length > 0) {
        await this.uploading;
        continue;
      }
      const failures = this.failures;
      await this.send();
      if (this.failures > failures) return false;
    }
  }

  // ───────────────────────────── When it's changed elsewhere ─────────────────────────────

  /** Looks at the page again, and shows what's changed elsewhere, if nothing here is waiting to be saved. */
  async look(): Promise<void> {
    if (!this.state || this.path === null || this.looking || this.locked || this.unsaved || this.trouble || this.closed || this.stuck) return;
    const known = this.etag!;
    this.looking = true;
    try {
      const { path } = this;
      // An older host (or the answer to a save) has a content-only tag. Ask for the sizes as well.
      const version = contentVersion(known) === known && attachedTo(this.base!).length > 0 ? undefined : known;
      const data = await this.ask(this.length, () => this.host.load(path, version));
      if (!data || this.unsaved || this.etag !== known || this.closed || this.locked || path !== this.path) return;
      if (data.etag !== known || companionOf(data) !== this.companion) this.adopt(this.base!, data);
      this.favorite = data.favorite ?? saysFavorite(data.html);
      this.measure(data.files);
      this.kind = data.kind;
      this.supportsColumnWidths = data.supportsColumnWidths === true;
      this.editable = data.editable && !!this.host.save;
      const editing = this.editable && (this.editing || data.kind === "uncloud");
      if (editing !== this.editing) {
        this.editing = editing;
        this.state = this.state.reconfigure({ plugins: this.plugins() });
      }
      this.emit();
    } catch (error) {
      if (this.unsaved || this.closed) return;
      if (error instanceof SignedOutError) {
        if (this.account === account) this.host.signedOut?.();
      } else if (error instanceof ProblemError && error.status === 404) {
        this.trouble = { kind: "gone" };
        this.emit();
      }
      // Out of reach for a moment: what's here stays, and it's looked at again later.
    } finally {
      this.looking = false;
    }
  }

  /** Keeps what's here as a page beside the one that changed, and then shows that one. Says what the copy is. */
  async keepCopy(): Promise<{ name: string; path: string | null }> {
    return this.held(async () => {
      // A picture on its way belongs in what's kept. One that can't be added has to be let go of first, or
      // is when nobody's there to.
      await this.uploading;
      if (this.pictures.length > 0 && !this.leaving)
        throw new ProblemError("A picture or file couldn’t be added. Try it again, or remove it, first.", 409);
      const { doc } = this.state!;
      // Once, even if the page couldn't be read again after it.
      if (!this.kept?.doc.eq(doc)) {
        const content = toXhtml(doc);
        if (hasColumnWidths(content) && !this.supportsColumnWidths) await this.checkColumnWidths(content);
        const copy = await this.ask(content.length, () => this.host.saveCopy!(this.path!, content, this.id));
        this.copies++;
        this.kept = {
          doc,
          ...(typeof copy === "string" ? { name: copy.slice(copy.lastIndexOf("/") + 1), path: copy } : { name: copy.name, path: null }),
        };
        this.discardPictures();
        this.base = doc;
        this.uncertain = false;
        this.maybe = [];
      }
      const { name, path } = this.kept;
      if (!this.leaving) await this.again();
      return { name, path };
    });
  }

  /** Shows the page as it is elsewhere, in place of what's here. */
  takeTheirs(): Promise<void> {
    return this.held(() => this.again());
  }

  private async again() {
    const path = this.path!;
    const data = await this.ask(this.length, () => this.host.load(path));
    if (!data) return;
    // From here on it's another page: read afresh, by an editor that hasn't saved it yet. Until it has been,
    // what's here is still what somebody typed and isn't saved.
    this.number++;
    this.id = newId();
    this.maybe = [];
    this.trouble = null;
    this.discardPictures();
    this.take(data);
  }

  /** Whether it was a note, so that what's typed in it can be one again when it's gone. */
  get canKeepAsNote(): boolean {
    return this.path !== null && !!this.host.notes?.has(this.path);
  }

  /** A draft that needs somebody to recover it after leaving the editor. */
  get needsRecovery(): boolean {
    if (this.closed || !this.leaving || !this.ahead) return false;
    return this.trouble?.kind === "gone" ? !this.canKeepAsNote : this.trouble?.kind === "changed" && !this.host.saveCopy;
  }

  draftContent(): string | null {
    return this.state ? toXhtml(this.state.doc) : null;
  }

  /** Makes a note of what's here, when the one it was has gone. */
  async keepAsNew(): Promise<void> {
    const { path } = this;
    if (!this.host.notes || path === null) return;
    this.id = newId();
    this.notebook = notebookOf(path);
    this.path = null;
    this.etag = null;
    this.uncertain = true;
    this.trouble = null;
    await this.send();
  }

  /**
   * It was left without anybody choosing what to do: what was typed is kept beside the page it was typed in,
   * or as a note of its own when that page has gone. Tried until it is, since nobody's there to ask.
   */
  private async rescue() {
    if (!this.leaving || this.locked || this.closed || !this.ahead || this.account !== account) return;
    try {
      if (this.trouble?.kind === "gone" && this.canKeepAsNote) await this.keepAsNew();
      else if (this.trouble?.kind === "changed" && this.host.saveCopy) await this.keepCopy();
    } catch {
      this.later();
      this.schedule();
    }
  }

  private async held<T>(work: () => Promise<T>): Promise<T> {
    this.locked = true;
    this.emit();
    try {
      return await work();
    } catch (error) {
      if (error instanceof SignedOutError) this.trouble = { kind: "ended" };
      else if (error instanceof ProblemError && error.status === 404 && this.trouble?.kind === "changed") this.trouble = { kind: "gone" };
      throw error;
    } finally {
      this.locked = false;
      this.schedule();
      this.emit();
    }
  }

  // ───────────────────────────── Pictures and files ─────────────────────────────

  /** Whether pictures can be added to it. */
  get holdsPictures(): boolean {
    return !!this.host.notes && (this.path === null || this.host.notes.has(this.path));
  }

  /** Whether any file can be attached to it, and whether out of My files. */
  get holdsFiles(): boolean {
    return this.holdsPictures && !!this.host.notes!.addFile;
  }
  get holdsMine(): boolean {
    return this.holdsFiles && !!this.host.notes!.copyMine;
  }

  /** Adds pictures at a place between lines of the page, one after another. */
  addPictures(files: File[], at: number) {
    for (const file of files) this.arrive("picture", file, () => at);
  }

  /** Adds whatever these are where somebody is in the page: pictures under the line there, and other files in its words. */
  add(files: (File | MyFile)[], at: number) {
    for (const file of files)
      if (isPicture(file)) this.arrive("picture", file, (state) => afterBlock(state, at));
      else if (this.holdsFiles) this.arrive("file", file, (state) => inWords(state, at));
  }

  private arrive(what: Arriving["what"], from: File | MyFile, at: (state: EditorState) => number) {
    if (!this.state || !this.editing || this.locked || !this.holdsPictures) return;
    const one: Arriving = { id: newId(), what, name: from.name, from, preview: null, failed: null };
    this.pictures = [...this.pictures, one];
    this.change(showArriving(this.state.tr, one, at(this.state)));
    this.queue(one);
    if (what === "picture" && from instanceof File)
      void (this.host.notes!.preview ?? previewOf)(from).then((preview) => {
        if (preview !== null) this.redraw(one.id, { preview });
      });
  }

  /** Shows a picture on its way as it is now, if it still is. */
  private redraw(id: string, now: Partial<Arriving>): Arriving | null {
    const picture = this.pictures.find((one) => one.id === id);
    if (!picture || !this.state) return null;
    const next = { ...picture, ...now };
    this.pictures = this.pictures.map((one) => (one.id === id ? next : one));
    this.change(showArriving(this.state.tr, next));
    return next;
  }

  private queue(picture: Arriving) {
    // One at a time, so that several arrive in the order they were added.
    this.uploading = this.uploading.then(() => this.upload(picture));
  }

  private async upload({ id, what, from }: Arriving) {
    const waiting = () => this.pictures.some((one) => one.id === id);
    try {
      if (!waiting() || this.closed) return;
      // It's kept beside the note, so there has to be one.
      if (this.path === null) {
        await this.send();
        if (this.path === null) throw this.trouble?.kind === "failing" ? new ProblemError(this.trouble.message, 409) : new Error();
      }
      if (this.stuck && this.trouble?.kind !== "changed") throw new ProblemError(`This ${what} hasn’t been added.`, 409);
      const path = this.path;
      if (!waiting()) return;
      const off = new AbortController();
      this.calledOff.set(id, off);
      const { src, size } = await this.ask(from.size, async (signal) => {
        signal.addEventListener("abort", () => off.abort());
        const notes = this.host.notes!;
        if (!(from instanceof File)) return notes.copyMine!(path, from, what, id, off.signal);
        return what === "file" ? notes.addFile!(path, from, id, off.signal) : { src: await notes.addPicture(path, from, id, off.signal), size: undefined };
      });
      if (waiting() && size !== undefined) {
        this.sizes = new Map(this.sizes).set(src, size);
        if (this.attachmentFolder === null) this.companion = folderOfAttachment(src);
      }
      const tr = !waiting() || !this.state ? null
        : what === "picture" ? putPicture(this.state, id, src) : putFile(this.state, id, src, attachedName(src) ?? from.name);
      this.pictures = this.pictures.filter((one) => one.id !== id);
      if (tr) this.change(tr);
      else this.emit();
    } catch (error) {
      if (!waiting()) return;
      if (error instanceof SignedOutError) this.trouble = { kind: "ended" };
      const said = error instanceof ProblemError ? error.message : `This ${what} couldn’t be added. Uncloud can’t be reached.`;
      this.redraw(id, { failed: said });
    } finally {
      this.calledOff.delete(id);
    }
    this.schedule();
  }

  private retryPicture = (id: string) => {
    const picture = this.redraw(id, { failed: null });
    if (picture) this.queue(picture);
  };

  private discardPicture(picture: Arriving) {
    this.calledOff.get(picture.id)?.abort();
    if (picture.from instanceof File) this.host.notes?.discard?.(picture.from);
  }

  private discardPictures() {
    const pictures = this.pictures;
    this.pictures = [];
    for (const picture of pictures) this.discardPicture(picture);
  }

  private forgetPicture = (id: string) => {
    const picture = this.pictures.find((one) => one.id === id);
    this.pictures = this.pictures.filter((one) => one.id !== id);
    if (picture) this.discardPicture(picture);
    if (this.state) this.change(dropArriving(this.state.tr, id));
    this.schedule();
  };

  // ───────────────────────────── Leaving it ─────────────────────────────

  /** It's on the screen: looked at again now and then, until it's left. Says how to leave it. */
  attach(): () => void {
    this.shown++;
    const recovering = this.needsRecovery;
    this.leaving = false;
    if (recovering) this.emit();
    // Opened a while ago, and come back to.
    if (this.shown === 1 && this.state) void this.look();
    if (this.shown === 1)
      this.lookTimer = window.setInterval(() => {
        if (!document.hidden) void this.look();
      }, LOOK);
    this.emit();
    let here = true;
    return () => {
      if (!here) return;
      here = false;
      if (--this.shown > 0) return;
      window.clearInterval(this.lookTimer);
      // A moment later, in case it's only being drawn somewhere else.
      window.setTimeout(() => {
        if (this.shown > 0 || this.closed) return;
        this.leaving = true;
        this.retryAt = Math.min(this.retryAt, Date.now());
        this.schedule();
        if (this.needsRecovery) this.emit();
      }, 0);
    };
  }

  /** Whether it's on the screen. */
  get attached(): boolean {
    return this.shown > 0;
  }

  /** Everything is saved and nobody is looking: the file is named for its title, and that's the end of it. */
  private close(): Promise<string | null> {
    return (this.closing ??= (async () => {
      const from = this.path;
      let to = from;
      // Asked only by an editor that changed the note. Somebody looking at a note on a laptop that's being
      // typed on a phone would otherwise rename it under the phone.
      if (from !== null && this.savedAt !== null && this.trouble === null && this.account === account && this.host.notes?.name && this.host.notes.has(from))
        try {
          to = (await this.ask(0, () => this.host.notes!.name!(from))).path;
        } catch {
          // It keeps the name it has until it's next changed and left.
        }
      this.path = to;
      this.closed = true;
      sittings.delete(this);
      if (from !== null && to !== null && from !== to) for (const listener of [...moves]) listener(from, to);
      this.emit();
      return to;
    })());
  }

  /** Where the page will be, once it's being closed. */
  get closingTo(): Promise<string | null> | null {
    return this.closing;
  }

  /**
   * Saves everything, names the file and lets go of it, for moving the note or sharing it. Nothing can be
   * typed meanwhile. Says where it is now, or null when it couldn't all be saved and it's still open.
   */
  async end(): Promise<string | null> {
    this.locked = true;
    this.emit();
    if (!(await this.settle())) {
      this.locked = false;
      this.emit();
      return null;
    }
    return this.close();
  }

  /** Lets go of it, if it was opened to be shown and something else was instead. */
  unseen() {
    if (!this.attached && !this.unsaved) this.abandon();
  }

  /** Lets go of it as it is, for a note that's been deleted. */
  abandon() {
    window.clearTimeout(this.timer);
    window.clearInterval(this.lookTimer);
    this.punctual();
    this.discardPictures();
    this.closed = true;
    sittings.delete(this);
    this.emit();
  }
}

// ───────────────────────────── Every page that's open ─────────────────────────────

/** Every page open in this window, or left with something still to save. */
const sittings = new Set<Sitting>();
const watching = new Set<(sitting: Sitting) => void>();
const moves = new Set<(from: string, to: string) => void>();
/** Who's signed in. Nobody, on a shared link. */
let account: string | null = null;

/** Told whenever anything about an open page changes, and which. */
export function watchSittings(listener: (sitting: Sitting) => void): () => void {
  watching.add(listener);
  return () => {
    watching.delete(listener);
  };
}

/** Told when a page that was left has a new name, as its title gave it. */
export function watchMoves(listener: (from: string, to: string) => void): () => void {
  moves.add(listener);
  return () => {
    moves.delete(listener);
  };
}

/** What's open, or not yet saved, of one host's pages. */
export const openSittings = (host: string) => [...sittings].filter((one) => one.host.id === host && one.account === account);

/**
 * A page, opened. One that was left a moment ago and isn't saved yet is the same one, with all that was
 * typed in it; and one whose file is being renamed is opened once it has been.
 */
export function openPage(host: PageHost, path: string): Sitting {
  for (const one of sittings) {
    if (one.host.id !== host.id || one.account !== account || one.path !== path) continue;
    if (one.closingTo) return new Sitting(host, path, null, one.closingTo);
    one.host = host;
    return one;
  }
  return new Sitting(host, path);
}

/** A new note, which isn't made until something is typed in it. */
export const newNote = (host: PageHost, notebook: string | null) => new Sitting(host, null, notebook);

/** What was typed in a page before this window was opened, which goes on being saved. */
export const resumeDraft = (host: PageHost, draft: Draft) => new Sitting(host, draft.path, draft.notebook, null, draft);

/** Who's signed in now. What they typed before their session ended is saved once they're back. */
export function signedInAs(id: string | null) {
  account = id;
  for (const one of [...sittings]) if (one.account === id) one.resume();
}

const mine = () => [...sittings].filter((one) => one.account === account);

/** Saves everything that isn't, and says whether it could in the time there is. */
export async function settleAll(most: number): Promise<boolean> {
  let all = true;
  const settling = mine().map(async (one) => {
    if (!(await one.settle())) all = false;
  });
  return (settling.length === 0 || (await inTime(Promise.all(settling), most))) && all;
}

/** Names everything for its title and lets go of it, while there's still somebody signed in to ask. */
export async function closeAll(most: number): Promise<void> {
  await inTime(Promise.all(mine().map((one) => one.end())), most);
}

/** Lets go of everything, saved or not: somebody has signed out knowing it. */
export function abandonAll() {
  for (const one of mine()) one.abandon();
}

keepWork({ signedInAs, settleAll, closeAll, abandonAll });

if (typeof window !== "undefined") {
  const hurry = () => {
    for (const one of sittings) one.hurry();
  };
  window.addEventListener("beforeunload", (event) => {
    hurry();
    if ([...sittings].some((one) => one.unsaved)) event.preventDefault();
  });
  window.addEventListener("pagehide", hurry);
  let looking: number | undefined;
  const back = () => {
    window.clearTimeout(looking);
    if (document.hidden) return hurry();
    // Not at once: what brought somebody back is often a tap in the page, and a newer one arriving before the
    // cursor has got to where they tapped would leave it where it was.
    looking = window.setTimeout(() => {
      for (const one of sittings) if (one.attached) void one.look();
    }, SETTLE);
  };
  document.addEventListener("visibilitychange", back);
  window.addEventListener("focus", back);
  window.addEventListener("online", () => {
    for (const one of sittings) if (one.trouble?.kind !== "ended") one.resume();
  });
}
