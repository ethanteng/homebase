import { ProblemError, StalePageError } from "../api";
import type { PageKind, PageSave } from "../api";
import type { PageHost } from "./sitting";

/**
 * A host for tests that keeps pages as the real one does, as far as an open editor can tell
 * (Homebase.Core/Notes/PageTrail): a save has to be from the version there is, or from one that only this
 * same editor, or single lines ticked elsewhere, have changed since; one numbered lower than another that
 * got through is refused; lines ticked meanwhile are ticked in what's sent; and one that repeats and was
 * ticked in it has come back, a week later here however often it's to.
 */
interface Page {
  html: string;
  etag: string;
  kind: PageKind;
  steps: { from: string; sitting: string | null; change: ((html: string) => string) | null }[];
  last: { sitting: string; number: number; content: string } | null;
}

/** What somebody's editor sent, as the page the host writes. */
export function written(content: string): string {
  const body = content.replace(/<li data-checked="(true|false)"([^>]*)>/g, (_, checked: string, rest: string) =>
    `<li class="task"${rest}><input type="checkbox" disabled${checked === "true" ? " checked" : ""}> `);
  return `<!doctype html><html><head><meta name="generator" content="Uncloud"></head><body>\n<article class="page">\n${body}\n</article>\n</body></html>`;
}

/** Ticks a line, as To-dos does it. */
export const ticked = (words: string) => (html: string) =>
  html.replace(
    new RegExp(`<li class="task"((?: data-day="[^"]*")?)><input type="checkbox" disabled> <p>${words}</p>`),
    `<li class="task"$1 data-done="2026-12-16T09:00:00Z"><input type="checkbox" disabled checked> <p>${words}</p>`,
  );

/** Has each repeating line that's been ticked come back after itself, as the host does with what an editor sends. */
const comeBack = (html: string) =>
  html.replace(
    /<li class="task" data-day="([\d-]+)"((?: data-time="[^"]*")?) data-repeat="([^"]*)"((?: data-turn="[^"]*")?)((?: data-order="[^"]*")?)((?: data-done="[^"]*")?)><input type="checkbox" disabled checked> (<p>.*?<\/p>)<\/li>/g,
    (_, day: string, time: string, repeat: string, turn: string, order: string, done: string, words: string) => {
      const next = new Date(Date.parse(`${/[\d-]{10}/.exec(turn)?.[0] ?? day}T00:00:00Z`) + 7 * 86_400_000).toISOString().slice(0, 10);
      return (
        `<li class="task" data-day="${day}"${time}${order}${done}><input type="checkbox" disabled checked> ${words}</li>` +
        `<li class="task" data-day="${next}"${time} data-repeat="${repeat}"><input type="checkbox" disabled> ${words}</li>`
      );
    },
  );

export class FakeHost {
  pages = new Map<string, Page>();
  /** Whether this host understands table widths. */
  supportsColumnWidths = true;
  /** Everything asked of it, in order. */
  asked: string[] = [];
  saves: { path: string | null; content: string; etag: string | null; sitting: string; number: number }[] = [];
  /** Set to make the next requests go wrong, or wait: before the host hears of them, or after it's done them. */
  before: ((what: string) => Promise<void> | void) | null = null;
  after: ((what: string) => Promise<void> | void) | null = null;
  private versions = 0;
  private made = new Map<string, string>();
  private copies = new Map<string, string>();

  put(path: string, content: string, kind: PageKind = "uncloud") {
    const page: Page = { html: kind === "uncloud" ? written(content) : content, etag: this.tag(), kind, steps: [], last: null };
    this.pages.set(path, page);
    return page;
  }

  private tag = () => `"v${++this.versions}"`;

  private page(path: string): Page {
    const page = this.pages.get(path);
    if (!page) throw new ProblemError("This page is no longer here.", 404);
    return page;
  }

  /** What the page says, without what's around it. */
  says(path: string): string {
    return /<article class="page">\n([\s\S]*)\n<\/article>/.exec(this.page(path).html)?.[1] ?? this.page(path).html;
  }

  /** One line changed from somewhere else, as To-dos does. */
  line(path: string, change: (html: string) => string) {
    const page = this.page(path);
    const etag = this.tag();
    page.steps.push({ from: page.etag, sitting: null, change });
    page.html = change(page.html);
    page.etag = etag;
  }

  /** The host forgets whose saves were whose, as when it restarts. */
  restart() {
    for (const page of this.pages.values()) {
      page.steps = [];
      page.last = null;
    }
    this.made.clear();
  }

  private save(path: string, content: string, expected: string, { sitting, number }: PageSave) {
    const page = this.page(path);
    const late = page.last?.sitting === sitting && number <= page.last.number && (number !== page.last.number || content !== page.last.content);
    const from = page.etag === expected ? page.steps.length : page.steps.map((step) => step.from).lastIndexOf(expected);
    const since = from < 0 ? null : page.steps.slice(from);
    if (!since || since.some((step) => !step.change && step.sitting !== sitting) || late) throw new StalePageError("This page changed since you opened it.");
    const sent = written(this.widthsItKeeps(content));
    const html = since.reduce((now, step) => step.change?.(now) ?? now, comeBack(sent));
    page.steps.push({ from: page.etag, sitting, change: null });
    Object.assign(page, { html, etag: this.tag(), kind: "uncloud", last: { sitting, number, content } });
    return { etag: page.etag, merged: html !== sent, supportsColumnWidths: this.supportsColumnWidths };
  }

  private widthsItKeeps(content: string) {
    return this.supportsColumnWidths ? content : content.replace(/ data-colwidth="[0-9,]+"/g, "");
  }

  /** What a note calls something kept beside it. */
  private beside = (path: string, name: string) =>
    `${encodeURIComponent(path.slice(path.lastIndexOf("/") + 1, -5))}%20files/${encodeURIComponent(name)}`;

  private async through<T>(what: string, work: () => T): Promise<T> {
    this.asked.push(what);
    await this.before?.(what);
    const answer = work();
    await this.after?.(what);
    return answer;
  }

  /** The editor's way to it. */
  host(more: Partial<PageHost> = {}): PageHost {
    return {
      id: "test",
      load: (path, known) =>
        this.through(`get ${path}`, () => {
          const page = this.page(path);
          return page.etag === known ? null : { html: page.html, kind: page.kind, editable: page.kind !== "other", etag: page.etag, supportsColumnWidths: this.supportsColumnWidths };
        }),
      picture: (_page, _src, resolved) => `/files/${resolved}`,
      file: () => null,
      save: (path, content, etag, save) =>
        this.through(`save ${path}`, () => {
          this.saves.push({ path, content, etag, sitting: save.sitting, number: save.number });
          return this.save(path, content, etag, save);
        }),
      saveCopy: (path, content, sitting) =>
        this.through(`copy ${path}`, () => {
          const asked = `${sitting} ${content}`;
          const kept = this.copies.get(asked);
          if (kept !== undefined) return kept;
          this.page(path);
          let copy = path.replace(/\.html$/, " copy.html");
          for (let number = 2; this.pages.has(copy); number++) copy = path.replace(/\.html$/, ` copy ${number}.html`);
          this.put(copy, content);
          this.copies.set(asked, copy);
          return copy;
        }),
      days: () => true,
      notes: {
        has: () => true,
        make: (notebook, content, save) =>
          this.through(`make ${notebook ?? ""}`.trim(), () => {
            this.saves.push({ path: null, content, etag: null, sitting: save.sitting, number: save.number });
            if (notebook === "Notes/Gone") throw new ProblemError("That notebook is no longer here.", 404);
            const there = this.made.get(save.sitting);
            if (there) {
              const [path, etag] = there.split("\n");
              return { path, ...this.save(path, content, etag, save) };
            }
            const title = /<h1>(.*?)<\/h1>/.exec(content)?.[1] || "Untitled note";
            const path = `${notebook ?? "Notes"}/${title}.html`;
            const page = this.put(path, this.widthsItKeeps(content));
            page.last = { sitting: save.sitting, number: save.number, content };
            this.made.set(save.sitting, `${path}\n${page.etag}`);
            return { path, etag: page.etag, merged: false, supportsColumnWidths: this.supportsColumnWidths };
          }),
        addPicture: (path, picture) =>
          this.through(`picture ${path}`, () => {
            this.page(path);
            return this.beside(path, picture.name);
          }),
        addFile: (path, file) =>
          this.through(`file ${path}`, () => {
            this.page(path);
            return { src: this.beside(path, file.name), size: file.size };
          }),
        copyMine: (path, from, what) =>
          this.through(`copy ${from.path} to ${path} as a ${what}`, () => {
            this.page(path);
            return { src: this.beside(path, from.name), size: from.size };
          }),
        name: (path) =>
          this.through(`name ${path}`, () => {
            const page = this.page(path);
            const title = /<h1>(.*?)<\/h1>/.exec(page.html)?.[1] || "Untitled note";
            const to = `${path.slice(0, path.lastIndexOf("/"))}/${title}.html`;
            if (to !== path) {
              this.pages.delete(path);
              this.pages.set(to, Object.assign(page, { etag: this.tag(), steps: [], last: null }));
            }
            return { path: to };
          }),
      },
      ...more,
    };
  }
}
