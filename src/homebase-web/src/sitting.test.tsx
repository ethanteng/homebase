import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Node as PageNode } from "prosemirror-model";
import { Mapping } from "prosemirror-transform";
import { EditorState, TextSelection } from "prosemirror-state";
import { ProblemError, SignedOutError } from "./api";
import { FakeHost, ticked, written } from "./pages/fakeHost";
import { bring } from "./pages/merge";
import { afterBlock } from "./pages/pictures";
import { readPage } from "./pages/read";
import { toXhtml } from "./pages/serialize";
import { abandonAll, newNote, openPage, openSittings, signedInAs } from "./pages/sitting";
import type { PageHost, Sitting } from "./pages/sitting";
import { unsavedWork } from "./unsaved";

/**
 * Saving a page as it's typed (docs/notes.md, Saving as it's typed). What matters is that nothing somebody
 * types is ever lost or undone: not by a save that fails, or works without anybody hearing that it did; not
 * by the page changing somewhere else meanwhile; and not by leaving it before it's saved.
 */

let server: FakeHost;

beforeEach(() => {
  vi.useFakeTimers({ now: new Date("2026-12-16T12:00:00Z") });
  server = new FakeHost();
});

afterEach(async () => {
  abandonAll();
  signedInAs(null);
  await vi.runOnlyPendingTimersAsync();
  vi.useRealTimers();
});

const pass = (ms: number) => vi.advanceTimersByTimeAsync(ms);

/** Types at the end of the line that says this. */
function type(sitting: Sitting, after: string, text: string) {
  let at = -1;
  sitting.state!.doc.descendants((node, pos) => {
    if (at < 0 && node.isTextblock && node.textContent === after) at = pos + 1 + node.content.size;
  });
  expect(at, `a line that says “${after}”`).toBeGreaterThan(-1);
  sitting.dispatch(sitting.state!.tr.insertText(text, at));
}

const said = (sitting: Sitting) => toXhtml(sitting.state!.doc);

async function open(path: string, host: PageHost = server.host()) {
  const sitting = openPage(host, path);
  const leave = sitting.attach();
  await sitting.open();
  return { sitting, leave };
}

const LIST =
  '<h1>Trip</h1><ul><li data-checked="false" data-day="2026-12-14"><p>Renew passport</p></li>' +
  '<li data-checked="false"><p>Book flights</p></li></ul><p>Pack</p>';

describe("a page saved as it's typed", () => {
  it("is saved a moment after somebody stops, from the version they opened", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    await pass(500);
    expect(server.saves).toHaveLength(0);
    expect(sitting.unsaved).toBe(true);
    await pass(400);
    expect(server.saves).toMatchObject([{ content: "<h1>Trip</h1><p>Pack a hat</p>", etag: '"v1"', number: 1 }]);
    expect(sitting.unsaved).toBe(false);
  });

  it("is saved every few seconds while they don't stop", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let line = "Pack";
    for (let index = 0; index < 20; index++) {
      type(sitting, line, "!");
      line += "!";
      await pass(500);
    }
    expect(server.saves.length).toBeGreaterThanOrEqual(2);
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe(`<p>${line}</p>`);
  });

  it("sends one save at a time, and what's typed meanwhile in the next, from the version that one made", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    type(sitting, "Pack", " a hat");
    await pass(1000);
    type(sitting, "Pack a hat", " and a coat");
    await pass(6000);
    expect(server.saves).toHaveLength(1);
    server.after = null;
    arrive();
    await pass(1000);
    expect(server.saves).toMatchObject([{ number: 1, etag: '"v1"' }, { number: 2, etag: '"v2"' }]);
    expect(server.saves[0].sitting).toBe(server.saves[1].sitting);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
  });

  it("goes on from the version it had when a save's answer is lost, and loses nothing", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    // Written, but the answer never comes.
    server.after = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat</p>");
    expect(sitting.unsaved).toBe(true);
    server.after = null;
    type(sitting, "Pack a hat", " and a coat");
    await pass(3000);
    expect(server.saves).toMatchObject([{ number: 1, etag: '"v1"' }, { number: 2, etag: '"v1"' }]);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
    expect(sitting).toMatchObject({ trouble: null, unsaved: false });
  });

  it("is sent again when a save may have arrived and what it said was then undone", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    const before = sitting.state!;
    server.after = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.after = null;
    // Back to what it said to start with, which isn't what the host has.
    sitting.dispatch(sitting.state!.tr.replaceWith(0, sitting.state!.doc.content.size, before.doc.content));
    expect(sitting.unsaved).toBe(true);
    await pass(3000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack</p>");
    expect(sitting.unsaved).toBe(false);
  });

  it("is tried again, less and less often, until Uncloud can be reached, and says so after the first", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    expect(sitting.trouble).toBeNull();
    await pass(2500);
    expect(sitting.trouble).toEqual({ kind: "failing", message: "Uncloud can’t be reached." });
    const tries = server.asked.length;
    await pass(30_000);
    expect(server.asked.length - tries).toBeLessThan(5);
    server.before = null;
    await pass(31_000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat</p>");
    expect(sitting).toMatchObject({ trouble: null, unsaved: false });
  });

  it("gives up on a request that never ends, and a late one never undoes a newer", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.before = () => new Promise((resolve) => (arrive = resolve));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.before = null;
    type(sitting, "Pack a hat", " and a coat");
    await pass(40_000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
    arrive();
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
    expect(sitting.trouble).toBeNull();
  });

  it("says why when Uncloud won't take it, and keeps it", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = (what) => (what.startsWith("save") ? Promise.reject(new ProblemError("There isn’t enough room.", 400)) : undefined);
    type(sitting, "Pack", " a hat");
    await pass(1000);
    expect(sitting.trouble).toEqual({ kind: "failing", message: "There isn’t enough room." });
    expect(said(sitting)).toBe("<p>Pack a hat</p>");
    expect(sitting.unsaved).toBe(true);
  });

  it("has nothing left to say once what couldn't be saved is undone", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    const before = sitting.state!.doc;
    server.before = (what) => (what.startsWith("save") ? Promise.reject(new ProblemError("This page is too long to save here.", 413)) : undefined);
    type(sitting, "Pack", " everything");
    await pass(1000);
    expect(sitting.trouble?.kind).toBe("failing");
    sitting.dispatch(sitting.state!.tr.replaceWith(0, sitting.state!.doc.content.size, before.content));
    expect(sitting).toMatchObject({ trouble: null, unsaved: false });
    // And it's looked at again as before.
    server.put("Notes/Trip.html", "<p>Pack a hat</p>");
    await pass(21_000);
    expect(said(sitting)).toBe("<p>Pack a hat</p>");
  });

  it("keeps every space as it was typed", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", "  a  hat ");
    await pass(1000);
    leave();
    await pass(100);
    expect(said((await open("Notes/Untitled note.html")).sitting)).toBe("<p>Pack  a  hat </p>");
  });
});

describe("a new note", () => {
  it("is made with the first thing typed, once, and nothing is made if nothing is", async () => {
    const host = server.host();
    const nothing = newNote(host, null);
    const leave = nothing.attach();
    await pass(5000);
    leave();
    await pass(5000);
    expect(server.asked).toEqual([]);

    const note = newNote(host, "Notes/Travel");
    note.attach();
    type(note, "", "L");
    await pass(0);
    expect(server.asked).toEqual(["make Notes/Travel"]);
    type(note, "L", "isbon");
    await pass(1000);
    expect(server.asked).toEqual(["make Notes/Travel", "save Notes/Travel/L.html"]);
    expect(server.says("Notes/Travel/L.html")).toBe("<h1>Lisbon</h1>");
    expect(openSittings(host.id)).toEqual([note]);
  });

  it("is the same note when the answer to making it is lost", async () => {
    const note = newNote(server.host(), null);
    note.attach();
    server.after = () => Promise.reject(new TypeError("Failed to fetch"));
    type(note, "", "L");
    await pass(100);
    server.after = null;
    type(note, "L", "isbon");
    await pass(3000);
    expect([...server.pages.keys()]).toEqual(["Notes/L.html"]);
    expect(server.saves[1]).toMatchObject({ path: null, number: 2, sitting: server.saves[0].sitting });
    expect(server.says("Notes/L.html")).toBe("<h1>Lisbon</h1>");
    // Known about from then on, it's saved as any page is.
    type(note, "Lisbon", "!");
    await pass(1000);
    expect(server.saves[2]).toMatchObject({ path: "Notes/L.html", number: 3 });
  });

  it("is made all the same when its notebook has gone", async () => {
    const note = newNote(server.host(), "Notes/Gone");
    note.attach();
    type(note, "", "Lisbon");
    await pass(100);
    expect(note.path).toBe("Notes/Lisbon.html");
    expect(note.trouble).toBeNull();
  });

  it("is another note each time", async () => {
    for (const title of ["One", "Two"]) {
      const note = newNote(server.host(), null);
      const leave = note.attach();
      type(note, "", title);
      await pass(100);
      leave();
      await pass(100);
    }
    expect([...server.pages.keys()]).toEqual(["Notes/One.html", "Notes/Two.html"]);
    expect(server.saves[0].sitting).not.toBe(server.saves[1].sitting);
  });
});

describe("a line that repeats", () => {
  const BINS = '<h1>House</h1><ul><li data-checked="false" data-day="2026-12-16" data-time="19:00" data-repeat="FREQ=WEEKLY;BYDAY=WE"><p>Bins</p></li></ul><p>Pack</p>';
  /** Ticks or unticks the first line that says this, as its box does. */
  const tick = (sitting: Sitting, words: string, checked: boolean) => {
    let done = false;
    sitting.state!.doc.descendants((node, pos) => {
      if (done || node.type.name !== "list_item" || node.firstChild?.textContent !== words) return;
      done = true;
      sitting.dispatch(sitting.state!.tr.setNodeMarkup(pos, undefined, { ...node.attrs, checked, done: checked ? "2026-12-16T12:00:00Z" : null }));
    });
  };
  const next = '<li data-checked="false" data-day="2026-12-23" data-time="19:00" data-repeat="FREQ=WEEKLY;BYDAY=WE"><p>Bins</p></li>';

  it("comes back under itself once it's ticked, once, with what's being typed", async () => {
    server.put("Notes/House.html", BINS);
    const { sitting } = await open("Notes/House.html");
    tick(sitting, "Bins", true);
    let arrive = () => {};
    server.after = (what) => (what.startsWith("get") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    await pass(1000);
    type(sitting, "Pack", " a hat");
    server.after = null;
    arrive();
    await pass(2000);
    const done = '<li data-checked="true" data-day="2026-12-16" data-time="19:00" data-done="2026-12-16T12:00:00Z"><p>Bins</p></li>';
    expect(said(sitting)).toBe(`<h1>House</h1><ul>${done}${next}</ul><p>Pack a hat</p>`);
    type(sitting, "Pack a hat", " or two");
    await pass(1000);
    expect(server.says("Notes/House.html").match(/<p>Bins<\/p>/g)).toHaveLength(2);
    // Put back, it's one more to do, and the next is still there.
    tick(sitting, "Bins", false);
    await pass(1000);
    expect(said(sitting)).toContain(`<li data-checked="false" data-day="2026-12-16" data-time="19:00"><p>Bins</p></li>${next}`);
  });

  it("comes back once however many times the save is sent", async () => {
    server.put("Notes/House.html", BINS);
    const { sitting } = await open("Notes/House.html");
    server.after = (what) => (what.startsWith("save") ? Promise.reject(new TypeError("Failed to fetch")) : undefined);
    tick(sitting, "Bins", true);
    await pass(1000);
    server.after = null;
    await pass(60_000);
    expect(sitting.unsaved).toBe(false);
    expect(said(sitting).match(/<p>Bins<\/p>/g)).toHaveLength(2);
    expect(said(sitting)).toContain(next);
  });

  it("keeps all that's said of it, and nothing that isn't what it should be", () => {
    const line = (rest: string) => `<ul><li data-checked="false"${rest}><p>Bins</p></li></ul>`;
    const all = ' data-day="2026-12-16" data-time="19:00" data-repeat="FREQ=DAILY;INTERVAL=3" data-turn="2026-12-15" data-order="2026-12-16/-2048"';
    const read = (rest: string) => toXhtml(readPage(written(line(rest))).doc);
    expect(read(all)).toBe(line(all));
    expect(read(' data-time="19:00" data-repeat="FREQ=DAILY" data-order="2026-12-16/1"')).toBe(line(""));
    expect(read(' data-day="2026-12-16" data-time="7pm" data-repeat="often" data-turn="2026-12-15" data-order="first"')).toBe(line(' data-day="2026-12-16"'));
    expect(read(' data-day="2026-12-16" data-repeat="FREQ=DAILY" data-turn="then"')).toBe(line(' data-day="2026-12-16" data-repeat="FREQ=DAILY"'));
  });
});

describe("a line ticked somewhere else", () => {
  it("is ticked here too, with what was being typed, and stays ticked", async () => {
    server.put("Notes/Trip.html", LIST);
    const { sitting } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a h");
    server.line("Notes/Trip.html", ticked("Renew passport"));
    await pass(1000);
    // Read again before anything else is sent.
    expect(server.asked).toEqual(["get Notes/Trip.html", "save Notes/Trip.html", "get Notes/Trip.html"]);
    expect(said(sitting)).toContain('<li data-checked="true" data-day="2026-12-14" data-done="2026-12-16T09:00:00Z"><p>Renew passport</p></li>');
    expect(sitting.unsaved).toBe(false);
    type(sitting, "Pack a h", "at");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toContain("checked> <p>Renew passport</p>");
    expect(server.says("Notes/Trip.html")).toContain("<p>Pack a hat</p>");
  });

  it("doesn't take away what's typed while the page is read again", async () => {
    server.put("Notes/Trip.html", LIST);
    const { sitting } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a");
    server.line("Notes/Trip.html", ticked("Renew passport"));
    let arrive = () => {};
    server.after = (what) => (what.startsWith("get") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    await pass(1000);
    type(sitting, "Pack a", " hat");
    type(sitting, "Book flights", " today");
    server.after = null;
    arrive();
    await pass(1500);
    for (const page of [said(sitting), server.says("Notes/Trip.html")]) {
      expect(page).toContain("<p>Pack a hat</p>");
      expect(page).toContain("<p>Book flights today</p>");
    }
    expect(server.says("Notes/Trip.html")).toContain("checked> <p>Renew passport</p>");
  });

  it("isn't undone when the page can't be read again: the next save is from the version before", async () => {
    server.put("Notes/Trip.html", LIST);
    const { sitting } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a");
    server.line("Notes/Trip.html", ticked("Renew passport"));
    server.before = (what) => (what.startsWith("get") ? Promise.reject(new TypeError("Failed to fetch")) : undefined);
    await pass(1000);
    type(sitting, "Pack a", " hat");
    await pass(2500);
    expect(server.saves.map((save) => save.etag)).toEqual(['"v1"', '"v1"']);
    expect(server.says("Notes/Trip.html")).toContain("checked> <p>Renew passport</p>");
    server.before = null;
    await pass(10_000);
    expect(said(sitting)).toContain('data-checked="true"');
    expect(said(sitting)).toContain("<p>Pack a hat</p>");
    expect(sitting.unsaved).toBe(false);
  });
});

describe("a page changed somewhere else", () => {
  it("is shown as it is now when nothing here is waiting, and left alone when something is", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.put("Notes/Trip.html", "<p>Pack a hat</p>");
    await pass(21_000);
    expect(said(sitting)).toBe("<p>Pack a hat</p>");
    expect(server.saves).toEqual([]);

    server.put("Notes/Trip.html", "<p>Pack a coat</p>");
    type(sitting, "Pack a hat", " or two");
    await sitting.look();
    expect(said(sitting)).toBe("<p>Pack a hat or two</p>");
  });

  it("isn't written over: what was typed waits for somebody to choose, and can be kept as a copy", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<p>Pack a coat</p>");
    await pass(1000);
    expect(sitting.trouble).toEqual({ kind: "changed" });
    type(sitting, "Pack a hat", "!");
    await pass(60_000);
    expect(server.saves).toHaveLength(1);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a coat</p>");

    expect(await sitting.keepCopy()).toEqual({ name: "Trip copy.html", path: "Notes/Trip copy.html" });
    expect(server.says("Notes/Trip copy.html")).toBe("<p>Pack a hat!</p>");
    expect(said(sitting)).toBe("<p>Pack a coat</p>");
    type(sitting, "Pack a coat", "?");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a coat?</p>");
  });

  it("still has what was typed when the newer version was asked for and couldn't be read", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await pass(1000);
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    await expect(sitting.takeTheirs()).rejects.toThrow();
    expect(sitting).toMatchObject({ trouble: { kind: "changed" }, unsaved: true });
    server.before = null;
    leave();
    await pass(1000);
    expect(server.says("Notes/Trip copy.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
  });

  it("is kept as a copy when somebody leaves it without choosing", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    leave();
    await pass(100);
    expect(server.says("Notes/Trip copy.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a coat</p>");
    expect(sitting.closed).toBe(true);
  });

  it("is kept as a copy in the end, however often that fails after it's left", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await pass(1000);
    expect(sitting.trouble).toEqual({ kind: "changed" });
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    leave();
    await pass(10_000);
    expect(server.pages.size).toBe(1);
    server.before = null;
    await pass(31_000);
    expect(server.says("Notes/Trip copy.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting.closed).toBe(true);
  });

  it("is kept as a new note when it's gone by the time what was typed is saved, with nobody there", async () => {
    server.put("Notes/Travel/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Travel/Trip.html");
    type(sitting, "Pack", " a hat");
    // Named for a new title by a phone that left it.
    server.pages.set("Notes/Travel/Lisbon.html", server.pages.get("Notes/Travel/Trip.html")!);
    server.pages.delete("Notes/Travel/Trip.html");
    leave();
    await pass(1000);
    expect(server.says("Notes/Travel/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting.closed).toBe(true);

    // The same when it changed first, and went before a copy could be put beside it.
    server.put("Notes/Other.html", "<h1>Other</h1><p>Pack</p>");
    const { sitting: other, leave: shut } = await open("Notes/Other.html");
    type(other, "Pack", " a coat");
    server.put("Notes/Other.html", "<h1>Other</h1><p>Unpack</p>");
    await pass(1000);
    server.pages.delete("Notes/Other.html");
    shut();
    await pass(10_000);
    expect(server.says("Notes/Other.html")).toBe("<h1>Other</h1><p>Pack a coat</p>");
  });

  it.each(["regular file", "shared page"])("retains a detached draft after a %s disappears", async (kind) => {
    const path = "Projects/Trip.html";
    server.put(path, "<h1>Trip</h1><p>Pack</p>");
    const own = server.host();
    const host: PageHost = {
      ...own,
      notes: kind === "shared page" ? undefined : { ...own.notes!, has: () => false },
    };
    const { sitting, leave } = await open(path, host);
    let finish!: () => void;
    server.before = (what) => what.startsWith("save") ? new Promise((resolve) => (finish = resolve)) : undefined;
    type(sitting, "Pack", " a hat");
    await pass(1000);
    leave();
    await pass(10);
    server.pages.delete(path);
    finish();
    await pass(10_000);

    expect(sitting).toMatchObject({ attached: false, closed: false, needsRecovery: true, unsaved: true });
    expect(openSittings(host.id)).toContain(sitting);
    expect(openPage(host, path)).toBe(sitting);
    expect(said(sitting)).toContain("<p>Pack a hat</p>");
    // Signing out asks first, and letting go of it is for somebody to choose.
    expect(await sitting.settle()).toBe(false);
    sitting.abandon();
    expect(openSittings(host.id)).toEqual([]);
  });

  it("is kept as one copy, even if it's left while that's being made", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await pass(1000);
    let arrive = () => {};
    server.after = (what) => (what.startsWith("copy") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    const keeping = sitting.keepCopy();
    await pass(10);
    leave();
    await pass(5000);
    server.after = null;
    arrive();
    await keeping;
    await pass(60_000);
    expect(server.asked.filter((what) => what.startsWith("copy"))).toHaveLength(1);
    expect(sitting.closed).toBe(true);
  });

  it("is kept as one copy when nobody heard that it was, however often it's asked for again", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await pass(1000);
    server.after = (what) => (what.startsWith("copy") ? Promise.reject(new TypeError("Failed to fetch")) : undefined);
    leave();
    await pass(20_000);
    expect(server.asked.filter((what) => what.startsWith("copy")).length).toBeGreaterThan(2);
    server.after = null;
    await pass(31_000);
    expect([...server.pages.keys()]).toEqual(["Notes/Trip.html", "Notes/Trip copy.html"]);
    expect(sitting.closed).toBe(true);
  });

  it("isn't read again the moment its window is, while the cursor is on its way to where somebody tapped", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p><p>Passport</p>");
    window.dispatchEvent(new Event("focus"));
    await pass(300);
    expect(said(sitting)).not.toContain("Passport");
    await pass(400);
    expect(said(sitting)).toContain("Passport");
  });

  it("is looked at again when it's come back to", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const host = server.host();
    const opened = openPage(host, "Notes/Trip.html");
    await opened.open();
    server.put("Notes/Trip.html", "<p>Pack a hat</p>");
    const { sitting } = await open("Notes/Trip.html", host);
    expect(sitting).toBe(opened);
    await pass(10);
    expect(said(sitting)).toBe("<p>Pack a hat</p>");
  });

  it("isn't a conflict when Uncloud has only forgotten whose the last save was", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.after = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.after = null;
    server.restart();
    type(sitting, "Pack a hat", " and a coat");
    await pass(5000);
    expect(sitting.trouble).toBeNull();
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
  });

  it("can be kept as a new note when it's been deleted", async () => {
    server.put("Notes/Travel/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Travel/Trip.html");
    type(sitting, "Pack", " a hat");
    server.pages.clear();
    await pass(1000);
    expect(sitting.trouble).toEqual({ kind: "gone" });
    await sitting.keepAsNew();
    expect(server.says("Notes/Travel/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting).toMatchObject({ trouble: null, unsaved: false, path: "Notes/Travel/Trip.html" });
  });
});

describe("leaving a page", () => {
  it("saves what's still being typed, and then names the file for its title", async () => {
    const host = server.host();
    const note = newNote(host, null);
    const leave = note.attach();
    type(note, "", "L");
    await pass(100);
    type(note, "L", "isbon in March");
    leave();
    await pass(100);
    expect(server.asked).toEqual(["make", "save Notes/L.html", "name Notes/L.html"]);
    expect([...server.pages.keys()]).toEqual(["Notes/Lisbon in March.html"]);
    expect(openSittings(host.id)).toEqual([]);
  });

  it("names nothing while a save is on its way, nor a note that was only read", async () => {
    server.put("Notes/Old.html", "<h1>New</h1><p>Pack</p>");
    const { leave: shut } = await open("Notes/Old.html");
    shut();
    await pass(100);
    expect(server.asked).toEqual(["get Notes/Old.html"]);

    const { sitting, leave } = await open("Notes/Old.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    type(sitting, "Pack", " a hat");
    await pass(1000);
    leave();
    await pass(5000);
    expect(server.asked.at(-1)).toBe("save Notes/Old.html");
    server.after = null;
    arrive();
    await pass(100);
    expect(server.asked.at(-1)).toBe("name Notes/Old.html");
  });

  it("finds it as it was typed when it's come back to before it's saved", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const host = server.host();
    const { sitting, leave } = await open("Notes/Trip.html", host);
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    leave();
    await pass(5000);
    const back = await open("Notes/Trip.html", host);
    expect(back.sitting).toBe(sitting);
    expect(said(back.sitting)).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    server.before = null;
    await pass(10_000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting.closed).toBe(false);
  });

  it("goes on trying to save after it's left", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    leave();
    await pass(5000);
    server.before = null;
    await pass(31_000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting.closed).toBe(true);
  });

  it("opens it under its new name when it's come back to while it's being named", async () => {
    server.put("Notes/L.html", "<h1>L</h1>");
    const host = server.host();
    const { sitting, leave } = await open("Notes/L.html", host);
    type(sitting, "L", "isbon");
    await pass(1000);
    let arrive = () => {};
    server.after = (what) => (what.startsWith("name") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    leave();
    await pass(10);
    const back = openPage(host, "Notes/L.html");
    back.attach();
    const opening = back.open();
    await pass(10);
    server.after = null;
    arrive();
    await opening;
    expect(back.path).toBe("Notes/Lisbon.html");
    expect(said(back)).toBe("<h1>Lisbon</h1>");
  });

  it("asks before the tab is closed on something that isn't saved, and sends it", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    const closing = () => {
      const event = new Event("beforeunload", { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };
    expect(closing()).toBe(false);
    type(sitting, "Pack", " a hat");
    expect(closing()).toBe(true);
    await pass(0);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat</p>");
    expect(closing()).toBe(false);
  });

  it("sends what's been typed since the save that's on its way, when the page may be going", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.after = null;
    type(sitting, "Pack a hat", " and a coat");
    window.dispatchEvent(new Event("pagehide"));
    await pass(0);
    expect(server.saves.map((save) => save.number)).toEqual([1, 2]);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat</p>");
    // The first one's answer comes last, and says nothing any more.
    arrive();
    await pass(1000);
    type(sitting, "Pack a hat and a coat", "!");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<p>Pack a hat and a coat!</p>");
    expect(sitting.trouble).toBeNull();
  });
});

describe("a session that ends", () => {
  it("keeps what was typed for whoever typed it, and saves it once they're back", async () => {
    signedInAs("ada");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const host = server.host();
    const { sitting, leave } = await open("Notes/Trip.html", host);
    server.before = () => Promise.reject(new SignedOutError("Sign in."));
    type(sitting, "Pack", " a hat");
    await pass(1000);
    expect(sitting.trouble).toEqual({ kind: "ended" });
    signedInAs(null);
    leave();
    await pass(1000);

    // Somebody else on this computer neither sees it nor has it saved as theirs.
    server.before = null;
    signedInAs("bo");
    const asked = server.asked.length;
    await pass(60_000);
    expect(server.asked).toHaveLength(asked);
    expect(openSittings(host.id)).toEqual([]);

    signedInAs(null);
    signedInAs("ada");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
  });

  it("keeps what was typed in a note that had changed elsewhere too", async () => {
    signedInAs("ada");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    type(sitting, "Pack", " a hat");
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await pass(1000);
    server.before = () => Promise.reject(new SignedOutError("Sign in."));
    leave();
    await pass(1000);
    signedInAs(null);
    server.before = null;
    await pass(60_000);
    expect(server.pages.size).toBe(1);
    signedInAs("ada");
    await pass(5000);
    expect(server.says("Notes/Trip copy.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
  });

  it("never sends one person's note as another, whatever was still on its way", async () => {
    signedInAs("ada");
    const note = newNote(server.host(), null);
    note.attach();
    let fail = (_: unknown) => {};
    server.before = () => new Promise((_, reject) => (fail = reject));
    type(note, "", "Ada’s");
    note.addPictures([new File(["…"], "a.jpg", { type: "image/jpeg" }), new File(["…"], "b.jpg", { type: "image/jpeg" })], note.state!.doc.content.size);
    await pass(100);
    // She signs out, knowing it isn't saved, and somebody else signs in.
    abandonAll();
    signedInAs(null);
    signedInAs("bo");
    server.before = null;
    fail(new TypeError("Failed to fetch"));
    await pass(60_000);
    expect(server.asked).toEqual(["make"]);
    expect(server.pages.size).toBe(0);
  });

  it("asks for nothing more as another, when an answer comes after they've signed in", async () => {
    signedInAs("ada");
    server.put("Notes/Trip.html", LIST);
    const { sitting, leave } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    type(sitting, "Pack", " a hat");
    // A merged answer, which has the page read again.
    server.line("Notes/Trip.html", ticked("Renew passport"));
    await pass(1000);
    leave();
    signedInAs(null);
    signedInAs("bo");
    const asked = server.asked.length;
    server.after = null;
    arrive();
    await pass(60_000);
    expect(server.asked).toHaveLength(asked);

    // Hers again, it's certain once more, and nothing's lost.
    signedInAs("ada");
    await pass(5000);
    expect(server.says("Notes/Trip.html")).toContain("<p>Pack a hat</p>");
    expect(server.says("Notes/Trip.html")).toContain("checked> <p>Renew passport</p>");
    expect(sitting.closed).toBe(true);
  });

  it("is let go of when somebody says to, and doesn't wait for an answer that comes after", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    type(sitting, "Pack", " a hat");
    const settling = sitting.settle();
    await pass(1000);
    abandonAll();
    arrive();
    expect(await settling).toBe(false);
  });

  it("saves everything before signing out, or says it couldn't", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    type(sitting, "Pack", " a hat");
    const tried = unsavedWork.finish();
    await pass(6000);
    expect(await tried).toBe(false);
    expect(sitting).toMatchObject({ closed: false, locked: false });

    server.before = null;
    const done = unsavedWork.finish();
    await pass(6000);
    expect(await done).toBe(true);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(sitting.closed).toBe(true);
  });
});

describe("pictures", () => {
  const photo = (name = "tram.jpg") => new File(["…"], name, { type: "image/jpeg" });

  it("are kept beside the note, made first if it isn't yet, and in it once they've arrived", async () => {
    const note = newNote(server.host(), null);
    note.attach();
    note.addPictures([photo(), photo("castle.jpg")], note.state!.doc.content.size);
    expect(note.unsaved).toBe(true);
    await pass(2000);
    expect(server.asked.slice(0, 3)).toEqual(["make", "picture Notes/Untitled note.html", "picture Notes/Untitled note.html"]);
    expect(server.says("Notes/Untitled note.html")).toBe(
      '<h1></h1><p><img src="Untitled%20note%20files/tram.jpg"/></p><p><img src="Untitled%20note%20files/castle.jpg"/></p><p></p>',
    );
    expect(note.unsaved).toBe(false);
  });

  it("wait where they were put while the page is typed in, and the note isn't named until they're in", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Before</p><p>After</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("picture") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    sitting.addPictures([photo()], sitting.state!.doc.resolve(8).after(1));
    type(sitting, "Before", " it");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Before it</p><p>After</p>");
    leave();
    await pass(1000);
    expect(server.asked.some((what) => what.startsWith("name"))).toBe(false);
    server.after = null;
    arrive();
    await pass(100);
    expect(server.says("Notes/Trip.html")).toBe('<h1>Trip</h1><p>Before it</p><p><img src="Trip%20files/tram.jpg"/></p><p>After</p>');
    expect(server.asked.at(-1)).toBe("name Notes/Trip.html");
  });

  it.each([
    ["a list", "<ul><li><p>Pack</p></li></ul>", '<ul><li><p>Pack</p><p><img src="Trip%20files/tram.jpg"/></p>'],
    ["a checklist", '<ul><li data-checked="false"><p>Pack</p></li></ul>', '<p>Pack</p><p><img src="Trip%20files/tram.jpg"/></p>'],
    ["a quote", "<blockquote><p>Pack</p></blockquote>", '<blockquote><p>Pack</p><p><img src="Trip%20files/tram.jpg"/></p>'],
  ])("are put in %s, once there's something to show of them and then they've arrived", async (_, page, after) => {
    server.put("Notes/Trip.html", page);
    const host = server.host();
    const { sitting } = await open("Notes/Trip.html", { ...host, notes: { ...host.notes!, preview: async () => "data:image/jpeg;base64,AA==" } });
    let arrive = () => {};
    server.after = (what) => (what.startsWith("picture") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    sitting.addPictures([photo()], afterBlock(sitting.state!, 4));
    await pass(10);
    expect(sitting.pictures).toMatchObject([{ preview: "data:image/jpeg;base64,AA==" }]);
    server.after = null;
    arrive();
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toContain(after);
  });

  it("still arrive when the paragraphs either side of one are joined", async () => {
    server.put("Notes/Trip.html", "<p>Before</p><p>After</p>");
    const { sitting } = await open("Notes/Trip.html");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("picture") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    sitting.addPictures([photo()], 8);
    await pass(10);
    sitting.dispatch(sitting.state!.tr.join(8));
    server.after = null;
    arrive();
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe('<p>BeforeAfter</p><p><img src="Trip%20files/tram.jpg"/></p><p></p>');
  });

  it("say why when they can't be added, and can be tried again", async () => {
    server.put("Notes/Trip.html", "<p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = (what) => (what.startsWith("picture") ? Promise.reject(new ProblemError("A picture in a note can be up to 50 MB.", 413)) : undefined);
    sitting.addPictures([photo()], sitting.state!.doc.content.size);
    await pass(100);
    expect(sitting.pictures).toMatchObject([{ failed: "A picture in a note can be up to 50 MB." }]);
    expect(await sitting.settle()).toBe(false);
  });
});

describe("what changed elsewhere, brought into what's here", () => {
  const doc = (content: string) => readPage(written(content)).doc;
  /** The page here after typing, and after bringing in what it became elsewhere. */
  function both(before: string, after: string, typing: (state: EditorState) => EditorState["tr"] = (state) => state.tr) {
    const start = EditorState.create({ doc: doc(before) });
    const tr = typing(start);
    const here = start.apply(tr);
    return toXhtml(here.apply(bring(here, start.doc, doc(after), tr.docChanged ? new Mapping([...tr.mapping.maps]) : null)).doc);
  }
  const at = (node: PageNode, words: string) => {
    let found = -1;
    node.descendants((one, pos) => {
      if (found < 0 && one.isTextblock && one.textContent === words) found = pos + 1;
    });
    return found;
  };
  const line = (words: string, more = "") => `<li data-checked="false"${more}><p>${words}</p></li>`;

  it("ticks, adds, removes and rewords single lines, and leaves the rest as it's typed", () => {
    const before = `<ul>${line("Milk")}${line("Limes")}${line("Rice")}</ul>`;
    const after = `<ul>${line("Oat milk")}${line("Rice", ' data-day="2026-12-18"')}${line("Coffee")}</ul>`;
    expect(both(before, after)).toBe(after);
    expect(both(before, after, (state) => state.tr.insertText("Brown ", at(state.doc, "Rice")))).toBe(
      `<ul>${line("Oat milk")}${line("Brown Rice", ' data-day="2026-12-18"')}${line("Coffee")}</ul>`,
    );
  });

  it("keeps what's typed in a line that was removed or reworded elsewhere", () => {
    const before = `<ul>${line("Milk")}${line("Limes")}</ul>`;
    const typing = (state: EditorState) => state.tr.insertText("Four ", at(state.doc, "Limes"));
    expect(both(before, `<ul>${line("Milk")}</ul>`, typing)).toBe(`<ul>${line("Milk")}${line("Four Limes")}</ul>`);
    expect(both(before, `<ul>${line("Milk")}${line("Lemons")}</ul>`, typing)).toBe(`<ul>${line("Milk")}${line("Four Limes")}</ul>`);
  });

  it("doesn't lose a line added elsewhere to a list that's been deleted here", () => {
    const before = `<p>Shop</p><ul>${line("Milk")}</ul>`;
    expect(
      both(before, `<p>Shop</p><ul>${line("Milk")}${line("Limes")}</ul>`, (state) => state.tr.delete(6, state.doc.content.size)),
    ).toBe(`<p>Shop</p><ul>${line("Limes")}</ul>`);
  });

  it("leaves the cursor where it is, and isn't something to undo", () => {
    const start = EditorState.create({ doc: doc(`<ul>${line("Milk")}${line("Limes")}</ul>`) });
    const here = start.apply(start.tr.setSelection(TextSelection.create(start.doc, at(start.doc, "Limes") + 2)));
    const now = here.apply(bring(here, start.doc, doc(`<ul>${line("Oat milk")}${line("Limes")}</ul>`), null));
    expect(now.selection.$from.parent.textContent).toBe("Limes");
    expect(now.selection.$from.parentOffset).toBe(2);
  });
});
