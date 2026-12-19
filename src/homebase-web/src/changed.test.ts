import { describe, expect, it } from "vitest";
import { EditorState } from "prosemirror-state";
import { DecorationSet, EditorView } from "prosemirror-view";
import type { AppDiff } from "./appsApi";
import { changedMarks } from "./pages/changed";
import { readPage } from "./pages/read";

/** What an app changed in a note, marked where it is in the note as the editor has it. */

function marked(body: string, diff: AppDiff): string {
  const { doc } = readPage(`<html><head><meta name="generator" content="Uncloud"></head><body><article class="page">\n${body}\n</article></body></html>`);
  const view = new EditorView(document.createElement("div"), { state: EditorState.create({ doc }), decorations: () => DecorationSet.create(doc, changedMarks(doc, diff)) });
  const said = [...view.dom.querySelectorAll(".by-app-new, .by-app-gone")].map((one) => `${one.classList.contains("by-app-new") ? "+" : "-"}${one.textContent}`);
  view.destroy();
  return said.join("|");
}

describe("what an app changed", () => {
  it("is marked in its line, whatever the line is in", () => {
    const body =
      "<h1>Lisbon</h1><p>We land at 11:25 and <strong>take</strong> the metro.</p>" +
      '<ul><li class="task"><input type="checkbox" disabled> <p>Sign</p></li><li class="task"><input type="checkbox" disabled> <p>Check in online</p></li></ul>' +
      "<table><tbody><tr><th><p>Tram</p></th><td><p>4</p></td></tr></tbody></table>";
    expect(
      marked(body, {
        lines: [
          { at: 1, words: [{ text: "We land at " }, { text: "10:40", op: "-" }, { text: "11:25", op: "+" }, { text: " and take the metro." }] },
          { at: 3, words: [{ text: "Check in online", op: "+" }], box: false },
          { at: 5, words: [{ text: "3", op: "-" }, { text: "4", op: "+" }] },
        ],
      }),
    ).toBe("-10:40|+11:25|+Check in online|-3|+4");
  });

  it("shows a line that's gone where it was, and one that's only another kind of line whole", () => {
    expect(marked("<p>One</p><h2>Two</h2>", { lines: [{ at: 1, words: [{ text: "Between", op: "-" }], gone: true }, { at: 1, words: [{ text: "Two" }], marked: true }, { at: 2, words: [{ text: "Last", op: "-" }], gone: true }] })).toBe(
      "-Between|+Two|-Last",
    );
  });

  it("goes over breaks, pictures and formatting", () => {
    expect(
      marked('<p>One<br>two <em>three</em> <img src="a%20files/b.jpg" alt="x"> four</p>', {
        lines: [{ at: 0, words: [{ text: "One\n" }, { text: "two three", op: "+" }, { text: " \ufffc " }, { text: "four", op: "+" }] }],
      }),
    ).toBe("+two |+three|+four");
  });

  it("marks nothing in a line that says something else by now", () => {
    expect(marked("<p>Typed over since</p>", { lines: [{ at: 0, words: [{ text: "What it said" }, { text: " then", op: "+" }] }] })).toBe("");
    expect(marked("<p>One</p>", { lines: [{ at: 7, words: [{ text: "Nowhere", op: "+" }] }] })).toBe("");
  });
});
