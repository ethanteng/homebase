import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TextSelection } from "prosemirror-state";
import { ProblemError, SignedOutError } from "./api";
import { FakeHost, ticked } from "./pages/fakeHost";
import { abandonAll, newNote, openPage, openSittings, resumeDraft, signedInAs } from "./pages/sitting";
import type { Draft, PageHost, Sitting } from "./pages/sitting";
import { toXhtml } from "./pages/serialize";
import { linkTo, reported, setWhen, TOOLS } from "./phone/editor";
import { keepDrafts, keyOf, resumeDrafts, withKey } from "./phone/keeping";
import type { Told } from "./phone/keeping";

/**
 * The page editor as the iPhone app carries it (docs/notes.md, The iPhone app): what's typed and isn't saved is handed
 * to the app to keep, since iOS closes it in the background, and is gone on from the next time it's open. Nothing
 * typed may be lost by that, and nothing that was saved already taken for somebody else's.
 */

let server: FakeHost;
const pass = (most: number) => vi.advanceTimersByTimeAsync(most);
const unreachable = () => Promise.reject(new TypeError("Load failed"));
const type = (sitting: Sitting, after: string, text: string) => {
  let at = -1;
  sitting.state!.doc.descendants((node, pos) => {
    if (node.isText && node.text!.includes(after)) at = pos + node.text!.indexOf(after) + after.length;
  });
  expect(at).toBeGreaterThan(0);
  sitting.dispatch(sitting.state!.tr.insertText(text, at));
};
const said = (sitting: Sitting) => toXhtml(sitting.state!.doc);
async function open(path: string, host: PageHost = server.host()) {
  const sitting = openPage(host, path);
  const leave = sitting.attach();
  void sitting.open();
  await pass(1);
  return { sitting, leave };
}

beforeEach(() => {
  vi.useFakeTimers({ now: Date.parse("2026-12-16T17:00:00Z") });
  server = new FakeHost();
  signedInAs(null);
});
afterEach(() => {
  abandonAll();
  vi.useRealTimers();
});

describe("what was typed when the app was closed", () => {
  /** The app is closed with this typed, as iOS does it, and opened again. */
  const closedAndOpened = async (sitting: Sitting): Promise<Sitting> => {
    const draft = JSON.parse(JSON.stringify(sitting.draft())) as Draft;
    abandonAll();
    server.before = server.after = null;
    return resumeDraft(server.host(), draft);
  };

  it("is saved once it's open again, and the note named", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = unreachable;
    type(sitting, "Pack", " a hat");
    await pass(3000);
    const again = await closedAndOpened(sitting);
    expect(again.unsaved).toBe(true);
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    expect(again).toMatchObject({ closed: true, unsaved: false });
    expect([...server.pages.keys()]).toEqual(["Notes/Trip.html"]);
  });

  it("isn't taken for somebody else's when the save had arrived after all", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.after = (what) => (what.startsWith("save") ? new Promise(() => undefined) : undefined);
    type(sitting, "Pack", " a hat");
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toContain("Pack a hat");
    type(sitting, "a hat", " and a coat");
    await closedAndOpened(sitting);
    await pass(1000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat and a coat</p>");
    expect([...server.pages.keys()]).toEqual(["Notes/Trip.html"]);
  });

  it("goes with a line ticked elsewhere meanwhile", async () => {
    server.put("Notes/Trip.html", '<h1>Trip</h1><p>Pack</p><ul><li data-checked="false" data-day="2026-12-14"><p>Renew passport</p></li></ul>');
    const { sitting } = await open("Notes/Trip.html");
    server.before = unreachable;
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.line("Notes/Trip.html", ticked("Renew passport"));
    await closedAndOpened(sitting);
    await pass(3000);
    expect(server.says("Notes/Trip.html")).toContain("<p>Pack a hat</p>");
    expect(server.says("Notes/Trip.html")).toContain("checked> <p>Renew passport</p>");
    expect(server.pages.size).toBe(1);
  });

  it("is kept as a copy when the note was rewritten elsewhere meanwhile", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = unreachable;
    type(sitting, "Pack", " a hat");
    await pass(1000);
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    await closedAndOpened(sitting);
    await pass(10_000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a coat</p>");
    expect(server.says("Notes/Trip copy.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
  });

  it("makes a new note once, whether or not it had been", async () => {
    for (const heard of [false, true]) {
      server = new FakeHost();
      const note = newNote(server.host(), "Notes/Travel");
      note.attach();
      if (heard) server.after = () => new Promise(() => undefined);
      else server.before = unreachable;
      note.dispatch(note.state!.tr.insertText("Porto", 1));
      await pass(1000);
      await closedAndOpened(note);
      await pass(5000);
      expect([...server.pages.keys()]).toHaveLength(1);
      expect(server.says([...server.pages.keys()][0])).toBe("<h1>Porto</h1>");
    }
  });

  it("is there to go on typing in when the note's opened before it's saved", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = unreachable;
    type(sitting, "Pack", " a hat");
    await pass(1000);
    const draft = sitting.draft()!;
    abandonAll();
    resumeDraft(server.host(), draft);
    await pass(5000);
    const { sitting: again } = await open("Notes/Trip.html");
    expect(said(again)).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    type(again, "a hat", " and gloves");
    server.before = null;
    await pass(31_000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat and gloves</p>");
  });
});

describe("a note while the host can't be reached", () => {
  it("is shown as it was last seen, and as it is once it can", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const host = server.host();
    const before = (await host.load("Notes/Trip.html"))!;
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack a coat</p>");
    server.before = unreachable;
    const { sitting } = await open("Notes/Trip.html", { ...host, kept: async () => before });
    expect(sitting.failure).toBeNull();
    expect(said(sitting)).toBe("<h1>Trip</h1><p>Pack</p>");
    server.before = null;
    await pass(21_000);
    expect(said(sitting)).toBe("<h1>Trip</h1><p>Pack a coat</p>");
  });

  it("says so when it's never been seen, and isn't shown as it was when the host says it's gone", async () => {
    server.before = unreachable;
    const { sitting } = await open("Notes/Trip.html", { ...server.host(), kept: () => Promise.reject(new ProblemError("", 404)) });
    expect(sitting.failure).toBe("Uncloud can’t be reached.");
    abandonAll();
    server.before = null;
    const kept = vi.fn();
    const { sitting: gone } = await open("Notes/Trip.html", { ...server.host(), kept });
    expect(gone.failure).toBe("This page is no longer here.");
    expect(kept).not.toHaveBeenCalled();
  });
});

describe("handing it to the app", () => {
  const told: Told[] = [];
  const flushDrafts = keepDrafts((one) => told.push(one));
  const drafts = () => told.filter((one) => one.kind === "draft");
  beforeEach(() => void (told.length = 0));

  it("happens as it's typed, before it's sent, and ends once it's saved", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting, leave } = await open("Notes/Trip.html");
    await pass(300);
    expect(drafts()).toEqual([]);
    type(sitting, "Pack", " a hat");
    await pass(300);
    expect(server.saves).toHaveLength(0);
    expect(JSON.parse(drafts()[0].draft!)).toMatchObject({ path: "Notes/Trip.html", number: 0, content: "<h1>Trip</h1><p>Pack a hat</p>" });
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    await pass(600);
    // As the save goes, what's kept knows which it was.
    expect(server.saves).toHaveLength(1);
    expect(JSON.parse(drafts().at(-1)!.draft!)).toMatchObject({ number: 1 });
    server.after = null;
    arrive();
    await pass(300);
    expect(drafts().at(-1)).toEqual({ kind: "draft", key: drafts()[0].key, draft: null });
    leave();
    await pass(100);
    expect(told.filter((one) => one.kind === "saved" || one.kind === "closed")).toEqual([
      { kind: "saved", key: drafts()[0].key, path: "Notes/Trip.html", title: "Trip", words: "Pack a hat" },
      { kind: "closed", key: drafts()[0].key, path: "Notes/Trip.html" },
    ]);
    expect(told.filter((one) => one.kind === "unsaved").map((one) => one.count)).toEqual([1, 0]);
  });

  it("hands off newer text before a session-ending response closes the editor", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    let expired = () => {};
    server.before = (what) => what.startsWith("save")
      ? new Promise((_, reject) => (expired = () => reject(new SignedOutError("Sign in again."))))
      : undefined;
    type(sitting, "Pack", " a hat");
    await pass(900);
    expect(JSON.parse(drafts().at(-1)!.draft!)).toMatchObject({ number: 1, content: "<h1>Trip</h1><p>Pack a hat</p>" });
    type(sitting, "a hat", " and gloves");
    expired();
    await pass(1);
    expect(drafts().at(-1)!.draft).not.toContain("gloves");

    flushDrafts();
    expect(JSON.parse(drafts().at(-1)!.draft!)).toMatchObject({ number: 1, content: "<h1>Trip</h1><p>Pack a hat and gloves</p>" });
  });

  it("says where a new note is, for the screen it was left on before it had a place", async () => {
    const sitting = newNote(server.host(), null);
    const leave = sitting.attach();
    sitting.dispatch(sitting.state!.tr.insertText("Trip", 1));
    const key = keyOf(sitting);
    expect(sitting.path).toBeNull();
    leave();
    await pass(1500);
    expect(sitting.closed).toBe(true);
    expect(withKey(key!)).toBeNull();
    expect(told.filter((one) => one.kind === "closed")).toEqual([{ kind: "closed", key, path: "Notes/Trip.html" }]);
  });

  it("never waits long for somebody who doesn't stop typing", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    for (let key = 0; key < 12; key++) {
      type(sitting, "Pack", "x");
      await pass(100);
    }
    expect(drafts().length).toBeGreaterThan(0);
  });

  it("goes on under the same key when it's gone on from", async () => {
    server.put("Notes/Trip.html", "<h1>Trip</h1><p>Pack</p>");
    const { sitting } = await open("Notes/Trip.html");
    server.before = unreachable;
    type(sitting, "Pack", " a hat");
    await pass(1000);
    const { key, draft } = drafts().at(-1)!;
    expect(withKey(key)).toBe(sitting);
    abandonAll();
    told.length = 0;
    resumeDrafts(server.host(), [{ key, draft: draft! }]);
    const [again] = openSittings("test");
    expect(keyOf(again)).toBe(key);
    server.before = null;
    await pass(31_000);
    expect(server.says("Notes/Trip.html")).toBe("<h1>Trip</h1><p>Pack a hat</p>");
    // The app lets go of what it kept.
    expect(drafts().at(-1)).toEqual({ kind: "draft", key, draft: null });
  });
});

describe("the app's buttons", () => {
  const editing = async (page: string, at: string) => {
    server.put("Notes/Trip.html", page);
    const { sitting } = await open("Notes/Trip.html");
    const pick = (words: string) => {
      let from = -1;
      sitting.state!.doc.descendants((node, pos) => {
        if (node.isText && node.text!.includes(words)) from = pos + node.text!.indexOf(words);
      });
      sitting.dispatch(sitting.state!.tr.setSelection(TextSelection.create(sitting.state!.doc, from, from + words.length)));
    };
    const put = () => {
      pick(at);
      sitting.dispatch(sitting.state!.tr.setSelection(TextSelection.create(sitting.state!.doc, sitting.state!.selection.to)));
    };
    put();
    return { sitting, pick, run: (name: string) => TOOLS[name].run(sitting.state!, (tr) => sitting.dispatch(tr)) };
  };

  it("start a checklist in one go, undone in one", async () => {
    const { sitting, run } = await editing("<p>Pack</p>", "Pack");
    run("checklist");
    expect(said(sitting)).toBe('<ul><li data-checked="false"><p>Pack</p></li></ul>');
    expect(reported(sitting)).toMatchObject({ on: expect.arrayContaining(["checklist"]), can: expect.arrayContaining(["undo", "outdent"]) });
    expect(reported(sitting).on).not.toContain("bullets");
    run("undo");
    expect(said(sitting)).toBe("<p>Pack</p>");
  });

  it("turn a checklist into a list, and a list into words", async () => {
    const { sitting, run } = await editing('<ul><li data-checked="false"><p>Pack</p></li></ul>', "Pack");
    run("bullets");
    expect(said(sitting)).toBe("<ul><li><p>Pack</p></li></ul>");
    run("bullets");
    expect(said(sitting)).toBe("<p>Pack</p>");
    run("numbers");
    expect(reported(sitting).on).toContain("numbers");
    run("numbers");
    expect(said(sitting)).toBe("<p>Pack</p>");
  });

  it("say how the words at the cursor look, and change it", async () => {
    const { sitting, pick, run } = await editing("<h2>Before</h2><p>Pack a <strong>hat</strong></p>", "Before");
    expect(reported(sitting).on).toEqual(["heading"]);
    run("body");
    expect(said(sitting)).toContain("<p>Before</p>");
    pick("hat");
    expect(reported(sitting).on).toEqual(["body", "bold"]);
    run("bold");
    run("italic");
    expect(said(sitting)).toContain("<em>hat</em>");
  });

  it("link what's picked, however the address is typed, and nothing that isn't one", async () => {
    const { sitting, pick } = await editing("<p>Try the museum</p>", "museum");
    const link = (address: string | null) => linkTo(address)(sitting.state!, (tr) => sitting.dispatch(tr));
    pick("museum");
    expect(link("example.com/tiles")).toBe(true);
    expect(said(sitting)).toBe('<p>Try the <a href="https://example.com/tiles">museum</a></p>');
    pick("museum");
    expect(link("ana@example.com")).toBe(true);
    expect(said(sitting)).toContain('href="mailto:ana@example.com"');
    pick("museum");
    expect(link(" ")).toBe(false);
    expect(link(null)).toBe(true);
    expect(said(sitting)).toBe("<p>Try the museum</p>");
  });

  it("change or take off the whole of the link the cursor is in, and say which it is", async () => {
    const { sitting } = await editing('<p>Try <a href="https://example.com/a">the <strong>tile</strong> museum</a> or <a href="https://example.com/b">this</a></p>', "tile");
    const link = (address: string | null) => linkTo(address)(sitting.state!, (tr) => sitting.dispatch(tr));
    expect(reported(sitting).link).toBe("https://example.com/a");
    expect(link("example.com/c")).toBe(true);
    expect(said(sitting).match(/example\.com\/c/g)).toHaveLength(said(sitting).match(/<a /g)!.length - 1);
    expect(said(sitting)).not.toContain("example.com/a");
    expect(link(null)).toBe(true);
    expect(said(sitting)).toBe('<p>Try the <strong>tile</strong> museum or <a href="https://example.com/b">this</a></p>');
    expect(reported(sitting).link).toBeNull();
    expect(sitting.state!.selection.empty).toBe(true);
  });

  it("say when a checklist line is for, and no other", async () => {
    const line = 'data-day="2026-12-18" data-time="19:00" data-repeat="FREQ=WEEKLY;BYDAY=FR" data-order="2026-12-18/1024"';
    const { sitting } = await editing(`<ul><li data-checked="false" ${line}><p>Bins</p></li><li><p>Rest</p></li></ul>`, "Bins");
    const attrs = () => sitting.state!.doc.nodeAt(1)!.attrs;
    const shown = () => ({ day: attrs().day as string | null, time: attrs().time as string | null, repeat: attrs().repeat as string | null, turn: attrs().turn as string | null });
    const set = (at: number, day: string | null, time: string | null = null, repeat: string | null = null, from = shown(), turn: string | null = null) =>
      setWhen(at, from, { day, time, repeat, turn })(sitting.state!, (tr) => sitting.dispatch(tr));
    // It has its place among a day's for as long as it's for that day.
    expect(set(1, "2026-12-18", "20:00", "FREQ=DAILY")).toBe(true);
    expect(attrs()).toMatchObject({ day: "2026-12-18", time: "20:00", repeat: "FREQ=DAILY", order: "2026-12-18/1024" });
    set(1, "2026-12-25", "20:00");
    expect(attrs()).toMatchObject({ day: "2026-12-25", time: "20:00", repeat: null, order: null });
    expect(said(sitting)).toContain('data-time="20:00"');
    // What's been changed about it since the sheet was opened stays, but for what was chosen there.
    set(1, "2026-12-26", "09:00", null, { day: "2026-12-25", time: "09:00", repeat: null, turn: null });
    expect(attrs()).toMatchObject({ day: "2026-12-26", time: "20:00", repeat: null });
    // Only this one of those that repeat.
    set(1, "2026-12-21", "20:00", "FREQ=MONTHLY;BYMONTHDAY=26", shown(), "2026-12-26");
    expect(said(sitting)).toContain('data-day="2026-12-21" data-time="20:00" data-repeat="FREQ=MONTHLY;BYMONTHDAY=26" data-turn="2026-12-26"');
    // With no day there's nothing for a time to be on.
    set(1, null, "20:00", "FREQ=DAILY");
    expect(attrs()).toMatchObject({ checked: false, day: null, time: null, repeat: null, turn: null, order: null });
    const second = 1 + sitting.state!.doc.nodeAt(1)!.nodeSize;
    expect(set(second, "2026-12-18")).toBe(false);
  });
});
