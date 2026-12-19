import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { EditorState } from "prosemirror-state";
import type { Node as PageNode } from "prosemirror-model";
import { undo } from "prosemirror-history";
import { FakeHost } from "./pages/fakeHost";
import { bring } from "./pages/merge";
import { PageEditor } from "./pages/PageEditor";
import { readPage } from "./pages/read";
import { toXhtml } from "./pages/serialize";
import { pageParser } from "./pages/schema";
import { abandonAll, newNote, openPage } from "./pages/sitting";
import type { Sitting } from "./pages/sitting";
import { columnWidths, roomFor, setColumnWidths } from "./pages/tables";

/**
 * Tables in a page (docs/notes.md, The web app): laid out by what's in them, until somebody drags the edge of a column,
 * and then as wide as each was made, in the page itself. How wide things are on the screen is stood in for, since jsdom
 * lays nothing out; what's made of that is not.
 */

const TABLE =
  "<table><tbody><tr><th><p>Campaign</p></th><th><p>Cost</p></th><th><p>Clicks</p></th></tr>" +
  "<tr><td><p>Search</p></td><td><p>$117.80</p></td><td><p>18</p></td></tr></tbody></table>";
const SIZED = TABLE.replace("<th><p>Campaign", '<th data-colwidth="300"><p>Campaign')
  .replace("<th><p>Cost", '<th data-colwidth="100"><p>Cost')
  .replace("<th><p>Clicks", '<th data-colwidth="80"><p>Clicks');

const tableIn = (doc: PageNode) => {
  let found: PageNode | null = null;
  doc.descendants((node) => {
    if (node.type.name === "table") found ??= node;
    return found === null;
  });
  return found!;
};
const widthsIn = (html: string) => columnWidths(tableIn(readPage(html).doc));

describe("how wide a table's columns are", () => {
  it("isn't said until somebody makes them so", () => {
    expect(widthsIn(TABLE)).toBeNull();
    expect(toXhtml(readPage(TABLE).doc)).toBe(TABLE);
  });

  it("is kept in the first row, and is every row's", () => {
    const { doc } = readPage(SIZED);
    expect(columnWidths(tableIn(doc))).toEqual([300, 100, 80]);
    expect(tableIn(doc).child(1).child(0).attrs.colwidth).toEqual([300]);
    expect(toXhtml(doc)).toBe(SIZED);
  });

  it("goes with a cell over more than one", () => {
    const html =
      '<table><tbody><tr><th colspan="2"><p>Both</p></th><th><p>C</p></th></tr>' +
      '<tr><td rowspan="2"><p>1</p></td><td><p>2</p></td><td><p>3</p></td></tr><tr><td><p>4</p></td><td><p>5</p></td></tr></tbody></table>';
    const state = EditorState.create({ doc: readPage(html).doc });
    const sized = state.apply(setColumnWidths(state.tr, 0, state.doc.child(0), [50, 60, 70])).doc;
    expect(toXhtml(sized)).toBe(html.replace('colspan="2"', 'colspan="2" data-colwidth="50,60"').replace("<th><p>C", '<th data-colwidth="70"><p>C'));
    expect(readPage(toXhtml(sized)).doc.eq(sized)).toBe(true);
    const back = EditorState.create({ doc: sized });
    expect(toXhtml(back.apply(setColumnWidths(back.tr, 0, sized.child(0), null)).doc)).toBe(html);
  });

  it.each(["0", "-5", "2001", "1000000", "12,40", "wide", "1e2", "40;x"])("is nothing that a column can't be: %s", (said) => {
    const html = TABLE.replace("<th><p>Campaign", `<th data-colwidth="${said}"><p>Campaign`);
    const { doc } = readPage(html);
    expect(columnWidths(tableIn(doc))).toBeNull();
    expect(toXhtml(doc)).toBe(TABLE);
    const pasted = new DOMParser().parseFromString(html.replaceAll("<th", "<td").replaceAll("</th>", "</td>"), "text/html");
    const slice = pageParser(() => null).parseSlice(pasted.body);
    const table = slice.content.firstChild!;
    expect(table.child(0).child(0).attrs.colwidth).toBeNull();
  });

  it("keeps widths at the limits", () => {
    expect(widthsIn(SIZED.replace('"300"', '"1"').replace('"100"', '"2000"'))).toEqual([1, 2000, 80]);
  });

  it("comes from elsewhere without undoing what's typed here, and the other way about", () => {
    const before = readPage(TABLE).doc;
    const after = readPage(SIZED).doc;
    const here = EditorState.create({ doc: before });
    const typed = here.tr.insertText("!", 12);
    const state = here.apply(typed);
    expect(toXhtml(state.apply(bring(state, before, after, typed.mapping)).doc)).toBe(SIZED.replace("Campaign", "Campaign!"));
    // The same page read twice says the same of its columns, though no list in it is the same one.
    const again = EditorState.create({ doc: readPage(SIZED).doc });
    const wider = readPage(SIZED.replace('"300"', '"420"')).doc;
    expect(toXhtml(again.apply(bring(again, after, wider, null)).doc)).toBe(SIZED.replace('"300"', '"420"'));
  });
});

describe("the room a cell has when nobody has said", () => {
  const cell = (words: string) => roomFor(tableIn(readPage(`<table><tr><td><p>${words}</p></td></tr></table>`).doc).child(0).child(0));
  it("is all of a few words, some of a phrase, and more of a paragraph", () => {
    expect(cell("")).toEqual({ letters: 0, breaks: false });
    expect(cell("18")).toEqual({ letters: 2, breaks: false });
    expect(cell("US Display Dark vs Light")).toEqual({ letters: 12, breaks: false });
    expect(cell("word ".repeat(60).trim())).toEqual({ letters: 18, breaks: false });
  });
  it("doesn't let one address take the whole page", () => {
    expect(cell(`See https://example.com/${"a".repeat(200)}`)).toEqual({ letters: 24, breaks: true });
  });
});

describe("the edges of a table's columns", () => {
  let server: FakeHost;
  let leave: () => void = () => undefined;
  const layout = HTMLElement.prototype.getBoundingClientRect;

  beforeEach(() => {
    server = new FakeHost();
    Range.prototype.getClientRects = () => [] as unknown as DOMRectList;
    Range.prototype.getBoundingClientRect = () => new DOMRect();
    // Columns of 200, 100 and 50, unless they've been made something else, from 10 across the window.
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      const widths = Array.from(this.closest("table")?.querySelectorAll("col") ?? [], (column) => parseFloat(column.style.width));
      const all = widths.length > 0 ? widths : [200, 100, 50];
      if (!(this instanceof HTMLTableCellElement)) return new DOMRect(10, 0, all.reduce((total, width) => total + width, 0), 100);
      const left = 10 + all.slice(0, this.cellIndex).reduce((total, width) => total + width, 0);
      return new DOMRect(left, 0, all[this.cellIndex], 30);
    };
  });
  afterEach(() => {
    HTMLElement.prototype.getBoundingClientRect = layout;
    leave();
    cleanup();
    abandonAll();
  });

  async function open(html = TABLE, access?: "evernote") {
    server.put("Notes/Ads.html", access ? `<html><body>${html}</body></html>` : html, access);
    const sitting = openPage(server.host(), "Notes/Ads.html");
    leave = sitting.attach();
    await act(() => sitting.open());
    render(<PageEditor sitting={sitting} onOpen={() => undefined} />);
    return sitting;
  }
  const box = () => document.querySelector<HTMLElement>(".page-table")!;
  const edge = () => document.querySelector<HTMLElement>(".page-column-edge")!;
  const said = (sitting: Sitting) => columnWidths(tableIn(sitting.state!.doc));
  const at = (clientX: number, buttons = 0) => ({ clientX, clientY: 10, button: 0, buttons, pointerId: 1, pointerType: "mouse" });
  const drag = (from: number, to: number) => {
    fireEvent.pointerMove(box(), at(from));
    fireEvent.pointerDown(edge(), at(from, 1));
    fireEvent.pointerMove(window, at(to, 1));
  };

  it("shows where the pointer is on one, and nowhere else", async () => {
    await open();
    expect(edge().hidden).toBe(true);
    fireEvent.pointerMove(box(), at(208));
    expect(edge().hidden).toBe(false);
    expect(edge().style.left).toBe("200px");
    fireEvent.pointerMove(box(), at(260));
    expect(edge().hidden).toBe(true);
    // The last has nothing after it to be dragged into.
    fireEvent.pointerMove(box(), at(355));
    expect(edge().classList.contains("last")).toBe(true);
    fireEvent.pointerMove(box(), at(363));
    expect(edge().hidden).toBe(true);
    fireEvent.pointerMove(box(), at(208));
    fireEvent.pointerLeave(box());
    expect(edge().hidden).toBe(true);
  });

  it("makes one column wider and leaves the others, as one thing to undo, and saved", async () => {
    const sitting = await open();
    drag(210, 250);
    // Seen as it's dragged, and not said until it's let go of.
    expect(box().querySelector("table")!.style.width).toBe("390px");
    expect(said(sitting)).toBeNull();
    fireEvent.pointerUp(window, at(250));
    expect(said(sitting)).toEqual([240, 100, 50]);
    expect(box().querySelector("table")!.className).toBe("sized");
    drag(250, 240);
    fireEvent.pointerUp(window, at(240));
    expect(said(sitting)).toEqual([230, 100, 50]);
    act(() => void undo(sitting.state!, (tr) => sitting.dispatch(tr)));
    expect(said(sitting)).toEqual([240, 100, 50]);
    act(() => void undo(sitting.state!, (tr) => sitting.dispatch(tr)));
    expect(said(sitting)).toBeNull();
    expect(box().querySelector("table")!.className).toBe("");
    expect(box().querySelector("table")!.style.width).toBe("");
    drag(310, 400);
    fireEvent.pointerUp(window, at(400));
    await act(async () => void (await sitting.end()));
    expect(server.saves.at(-1)!.content).toContain('<th data-colwidth="190"><p>Cost</p></th>');
  });

  it("abandons a drag when another editor has changed a column", async () => {
    const sitting = await open(SIZED);
    drag(310, 350);
    expect(box().querySelector("table")!.style.width).toBe("520px");
    server.put("Notes/Ads.html", SIZED.replace('"100"', '"180"'));
    await act(() => sitting.look());
    expect(said(sitting)).toEqual([300, 180, 80]);
    expect(box().querySelector("table")!.style.width).toBe("560px");
    fireEvent.pointerUp(window, at(350));
    expect(said(sitting)).toEqual([300, 180, 80]);
    expect(sitting.unsaved).toBe(false);
  });

  it("never makes one too narrow to find again", async () => {
    const sitting = await open();
    drag(210, -500);
    fireEvent.pointerUp(window, at(-500));
    expect(said(sitting)).toEqual([40, 100, 50]);
  });

  it("goes back to how it was with Escape, and is no change when it's only pressed", async () => {
    const sitting = await open(SIZED);
    const before = sitting.state!.doc;
    drag(310, 400);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(box().querySelector("table")!.style.width).toBe("480px");
    fireEvent.pointerUp(window, at(400));
    fireEvent.pointerMove(box(), at(310));
    fireEvent.pointerDown(edge(), at(310, 1));
    fireEvent.pointerUp(window, at(310));
    expect(sitting.state!.doc).toBe(before);
    expect(sitting.unsaved).toBe(false);
  });

  it("is laid out by what's in it again when one is pressed twice", async () => {
    const sitting = await open(SIZED);
    fireEvent.pointerMove(box(), at(310));
    fireEvent.pointerDown(edge(), at(310, 1));
    fireEvent.pointerUp(window, at(310));
    // Still there for the second press.
    expect(edge().hidden).toBe(false);
    fireEvent.doubleClick(edge());
    expect(said(sitting)).toBeNull();
    expect(toXhtml(sitting.state!.doc)).toBe(TABLE);
  });

  it("does not offer resizing against a host that cannot keep it", async () => {
    server.supportsColumnWidths = false;
    const sitting = await open();
    fireEvent.pointerMove(box(), at(208));
    expect(edge().hidden).toBe(true);
    expect(said(sitting)).toBeNull();
    act(() => sitting.dispatch(sitting.state!.tr.insertText("!", 12)));
    await act(async () => void (await sitting.end()));
    expect(server.saves.at(-1)!.content).toContain("Campaign!");
  });

  it("pastes ordinary tables against an older host", async () => {
    server.supportsColumnWidths = false;
    const sitting = await open("<p>Start</p>");
    fireEvent.paste(screen.getByRole("textbox", { name: "Page" }), {
      clipboardData: { files: [], getData: (type: string) => (type === "text/html" ? SIZED : "Campaign") },
    });
    expect(columnWidths(tableIn(sitting.state!.doc))).toBeNull();
    expect(toXhtml(sitting.state!.doc)).toContain(TABLE);
    await act(async () => void (await sitting.end()));
    expect(server.saves.at(-1)!.content).toContain(TABLE);
  });

  it("learns whether a new note can have widths once it is created", async () => {
    const sitting = newNote(server.host(), null);
    leave = sitting.attach();
    expect(sitting.supportsColumnWidths).toBe(false);
    act(() => sitting.dispatch(sitting.state!.tr.insertText("New table", 1)));
    await waitFor(() => expect(sitting.path).not.toBeNull());
    expect(sitting.supportsColumnWidths).toBe(true);
  });

  it("keeps a changed, sized table unsaved until an older host is updated", async () => {
    server.supportsColumnWidths = false;
    const sitting = await open(SIZED);
    act(() => {
      sitting.dispatch(sitting.state!.tr.insertText("!", 12));
      sitting.hurry();
    });
    await waitFor(() => expect(sitting.trouble).toMatchObject({ kind: "failing", message: expect.stringContaining("table widths") }));
    expect(server.saves).toHaveLength(0);
    expect(sitting.unsaved).toBe(true);
    server.supportsColumnWidths = true;
    act(() => sitting.hurry());
    await waitFor(() => expect(sitting.unsaved).toBe(false));
    expect(server.saves.at(-1)!.content).toBe(SIZED.replace("Campaign", "Campaign!"));
    expect(sitting.supportsColumnWidths).toBe(true);
  });

  it("does not acknowledge a width-bearing save when the host's answer lacks support", async () => {
    const sitting = await open(SIZED);
    server.supportsColumnWidths = false;
    act(() => {
      sitting.dispatch(sitting.state!.tr.insertText("!", 12));
      sitting.hurry();
    });
    await waitFor(() => expect(sitting.trouble).toMatchObject({ kind: "failing", message: expect.stringContaining("table widths") }));
    expect(sitting.unsaved).toBe(true);
    expect(sitting.savedAt).toBeNull();
    expect(server.says("Notes/Ads.html")).not.toContain("data-colwidth");
  });

  it("aren't there to drag in a page that's only being read", async () => {
    await open(TABLE, "evernote");
    expect(screen.getByRole("button", { name: "Edit" })).toBeInTheDocument();
    fireEvent.pointerMove(box(), at(208));
    expect(edge().hidden).toBe(true);
  });

  it("lets a cell be typed in with nothing lost of how wide it is", async () => {
    const sitting = await open(SIZED);
    act(() => sitting.dispatch(sitting.state!.tr.insertText("!", 12)));
    expect(toXhtml(sitting.state!.doc)).toBe(SIZED.replace("Campaign", "Campaign!"));
    expect(box().querySelectorAll("col")).toHaveLength(3);
    expect(box().querySelector("th")!.textContent).toBe("Campaign!");
  });
});
