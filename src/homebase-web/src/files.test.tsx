import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { TextSelection } from "prosemirror-state";
import { ProblemError } from "./api";
import { findPassage, pageText, passageBetween } from "./pages/anchors";
import { FakeHost } from "./pages/fakeHost";
import { attachedName } from "./pages/files";
import { PageEditor } from "./pages/PageEditor";
import { readPage } from "./pages/read";
import { toXhtml } from "./pages/serialize";
import { abandonAll, newNote, openPage } from "./pages/sitting";
import type { PageHost, Sitting } from "./pages/sitting";
import { noteWords } from "./noteWords";

/** Files attached to a note (docs/notes.md, Files): links in its own folder, shown in its words and at its foot. */

const LINK = '<a href="Trip%20files/Boarding%20passes.pdf">Boarding passes.pdf</a>';

let server: FakeHost;
let leave: () => void = () => undefined;

beforeEach(() => {
  server = new FakeHost();
  Range.prototype.getClientRects = () => [] as unknown as DOMRectList;
  Range.prototype.getBoundingClientRect = () => new DOMRect();
});
afterEach(() => {
  leave();
  cleanup();
  abandonAll();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function show(sitting: Sitting) {
  leave = sitting.attach();
  if (sitting.path !== null) await act(() => sitting.open());
  render(<PageEditor sitting={sitting} onOpen={() => undefined} />);
  return { sitting, page: document.querySelector<HTMLElement>(".page-content")! };
}
async function open(content: string, host: PageHost = server.host()) {
  server.put("Notes/Trip.html", content);
  const shown = await show(openPage(host, "Notes/Trip.html"));
  const { sitting } = shown;
  if (sitting.editing) act(() => sitting.dispatch(sitting.state!.tr.setSelection(TextSelection.atEnd(sitting.state!.doc))));
  return shown;
}
const said = (sitting: Sitting) => toXhtml(sitting.state!.doc);
const pdf = (name = "Boarding passes.pdf") => new File(["%PDF-1.7"], name, { type: "application/pdf" });
const choose = (...files: File[]) => fireEvent.change(screen.getByLabelText("Choose files"), { target: { files } });
const settled = (sitting: Sitting) => waitFor(() => expect(sitting.pictures).toEqual([]));

describe("what's a file attached to a page", () => {
  it.each([
    ["Trip%20files/a.pdf", "a.pdf"],
    ["./Trip files/Boarding%20passes.pdf", "Boarding passes.pdf"],
    ["Lisbon%20%26%20Porto%20files/50%25.txt", "50%.txt"],
  ])("%s", (href, name) => expect(attachedName(href)).toBe(name));
  it.each(["https://example.com/Trip%20files/a.pdf", "Trip/a.pdf", "../Trip%20files/a.pdf", "Trip%20files/in/a.pdf", "Trip%20files/", "%20files/a.pdf",
    "Trip%20files/.hidden", "Trip%20files/a%2Fb", "Trip%20files/%E0%A4%A", "#files/a", "Trip%20files/a.pdf?x", "javascript:x files/a", null])(
    "not %s", (href) => expect(attachedName(href)).toBeNull());

  it("is read and written as the link it is, whatever's around it", () => {
    for (const content of [`<p>Print ${LINK} twice</p>`, `<p><strong>${LINK}</strong></p>`, `<ul><li data-checked="false"><p>${LINK}</p></li></ul>`])
      expect(toXhtml(readPage(content, "Trip files").doc)).toBe(content);
    // Evernote's own class for one goes, as any does, and a picture that's linked is still a picture.
    expect(toXhtml(readPage(`<p><a class="attachment" href="Trip files/a.pdf">My  ticket</a></p>`, "Trip files").doc)).toBe('<p><a href="Trip files/a.pdf">My ticket</a></p>');
    const picture = '<p><a href="Trip%20files/a.pdf"><img src="Trip%20files/a.png"/></a></p>';
    expect(readPage(picture, "Trip files").doc.firstChild!.firstChild!.type.name).toBe("image");
  });

  it("only parses attachments in the actual companion folder", () => {
    const other = '<a href="Project%20files/reference.pdf">Reference</a>';
    const { doc } = readPage(`<p>${LINK} ${other}</p>`, "Trip files");
    expect(doc.firstChild!.firstChild!.type.name).toBe("file");
    expect(doc.firstChild!.lastChild!.type.name).toBe("text");
    expect(doc.firstChild!.lastChild!.marks[0].attrs.href).toBe("Project%20files/reference.pdf");
    expect(toXhtml(doc)).toBe(`<p>${LINK} ${other}</p>`);
    expect(readPage(`<p>${LINK}</p>`).doc.firstChild!.firstChild!.type.name).toBe("text");
  });

  it("is in the note's words, for the list and for comments about it", () => {
    const { doc } = readPage(`<h1>Trip</h1><p>Print ${LINK} twice</p>`, "Trip files");
    expect(noteWords(doc).words).toBe("Print Boarding passes.pdf twice");
    const text = pageText(doc);
    expect(text.text).toBe("Trip\nPrint Boarding passes.pdf twice");
    const passage = passageBetween(text, 13, 14)!;
    expect(passage.quote).toBe("Boarding passes.pdf");
    expect(findPassage(text, passage)).toEqual({ from: 13, to: 14 });
  });
});

describe("attaching files to a note", () => {
  it("goes in the words where the cursor is, and is listed at the foot with how large it is", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print</p>");
    expect(screen.queryByRole("list", { name: "Attached files" })).toBeNull();
    choose(pdf(), pdf("Agreement.docx"));
    await settled(sitting);
    expect(said(sitting)).toBe(`<h1>Trip</h1><p>Print ${LINK} <a href="Trip%20files/Agreement.docx">Agreement.docx</a> </p>`);
    const foot = within(screen.getByRole("list", { name: "Attached files" }));
    expect(foot.getAllByRole("listitem").map((one) => one.textContent)).toEqual(["Boarding passes.pdf8 B", "Agreement.docx8 B"]);
    expect(page.querySelectorAll("a.page-file")).toHaveLength(2);
    // Saved as any change is.
    await waitFor(() => expect(server.says("Notes/Trip.html")).toContain("Agreement.docx</a>"), { timeout: 3000 });
  });

  it("stays ahead of what's typed while it uploads", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print </p>");
    let arrive = () => {};
    server.after = (what) => (what.startsWith("file") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    choose(pdf(), pdf("b.pdf"));
    expect(page.querySelector(".page-arriving.in-words")).toHaveTextContent("Adding Boarding passes.pdf…");
    await waitFor(() => expect(server.asked).toContain("file Notes/Trip.html"));
    act(() => sitting.dispatch(sitting.state!.tr.insertText("twice")));
    expect(said(sitting)).toBe("<h1>Trip</h1><p>Print twice</p>");
    server.after = null;
    await act(async () => arrive());
    await settled(sitting);
    expect(said(sitting)).toBe(`<h1>Trip</h1><p>Print ${LINK} <a href="Trip%20files/b.pdf">b.pdf</a> twice</p>`);
  });

  it("never goes in a note's title, or in code", async () => {
    const sitting = newNote(server.host(), null);
    await show(sitting);
    act(() => sitting.dispatch(sitting.state!.tr.insertText("Trip", 1)));
    choose(pdf());
    await settled(sitting);
    expect(said(sitting)).toBe(`<h1>Trip</h1><p>${LINK}</p><p></p>`);
    leave();
    cleanup();
    abandonAll();
    const code = await open("<h1>Trip</h1><pre><code>ls</code></pre>");
    choose(pdf());
    await settled(code.sitting);
    expect(said(code.sitting)).toBe(`<h1>Trip</h1><pre><code>ls</code></pre><p>${LINK}</p><p></p>`);
  });

  it("shows a picture as a picture, and anything else dropped or pasted as a file", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print</p>");
    const photo = new File(["…"], "tram.jpg", { type: "image/jpeg" });
    fireEvent.paste(page, { clipboardData: { files: [photo, pdf()], getData: (kind: string) => (kind === "text/plain" ? "tram.jpg" : "") } });
    await settled(sitting);
    expect(said(sitting)).toBe(`<h1>Trip</h1><p>Print ${LINK} </p><p><img src="Trip%20files/tram.jpg"/></p><p></p>`);
    // Beside the words rather than on them, where a browser would open it instead.
    const around = document.querySelector(".page-scroll")!;
    const dataTransfer = { files: [pdf("c.zip"), new File([], "Folder")], types: ["Files"],
      items: [false, true].map((isDirectory) => ({ kind: "file", webkitGetAsEntry: () => ({ isDirectory }) })) };
    expect(fireEvent.drop(around, { dataTransfer })).toBe(false);
    await settled(sitting);
    expect(said(sitting)).toContain('<a href="Trip%20files/c.zip">c.zip</a>');
    expect(said(sitting)).not.toContain("Folder");
    expect(screen.getByText(/Folders can’t be attached/)).toBeInTheDocument();
  });

  it("says why one couldn't be, and tries it again or lets go of it", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print</p>");
    server.before = (what) => {
      if (what.startsWith("file")) throw new ProblemError("A file in a note can be up to 100 MB.", 413);
    };
    choose(pdf());
    const alert = await waitFor(() => within(page).getByRole("alert"));
    expect(alert).toHaveTextContent("Boarding passes.pdf: A file in a note can be up to 100 MB.");
    server.before = null;
    fireEvent.click(within(page).getByRole("button", { name: "Try again" }));
    await settled(sitting);
    expect(said(sitting)).toContain(LINK);
  });

  it("can be called off while it uploads", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print</p>");
    let signal: AbortSignal | null = null;
    const host = sitting.host.notes!;
    const discard = host.discard = vi.fn();
    vi.spyOn(host, "addFile").mockImplementation((_path, _file, _id, its) => {
      signal = its;
      return new Promise((_, refuse) => its.addEventListener("abort", () => refuse(new Error("off"))));
    });
    choose(pdf());
    await waitFor(() => expect(signal).not.toBeNull());
    fireEvent.click(within(page).getByRole("button", { name: "Cancel" }));
    expect(signal!.aborted).toBe(true);
    expect(discard).toHaveBeenCalledWith(expect.any(File));
    await settled(sitting);
    expect(said(sitting)).toBe("<h1>Trip</h1><p>Print</p>");
    expect(sitting.unsaved).toBe(false);
  });

  it("preserves staged files for retry and releases them when removed or abandoned", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Print</p>");
    const discard = sitting.host.notes!.discard = vi.fn();
    server.before = (what) => {
      if (what.startsWith("file")) throw new ProblemError("Too large.", 413);
    };
    const first = pdf();
    choose(first);
    await waitFor(() => within(page).getByRole("alert"));
    expect(discard).not.toHaveBeenCalled();
    fireEvent.click(within(page).getByRole("button", { name: "Try again" }));
    await waitFor(() => within(page).getByRole("alert"));
    expect(discard).not.toHaveBeenCalled();
    fireEvent.click(within(page).getByRole("button", { name: "Remove" }));
    expect(discard).toHaveBeenCalledWith(first);
    const next = pdf("second.pdf");
    choose(next);
    await waitFor(() => within(page).getByRole("alert"));
    act(() => sitting.abandon());
    expect(discard).toHaveBeenCalledWith(next);
  });

  it("comes out of My files as a copy, pictures as pictures", async () => {
    const entry = (path: string, isDirectory = false) => ({ name: path.split("/").at(-1), path, isDirectory, size: isDirectory ? null : 2048, modifiedAt: "" });
    vi.stubGlobal("fetch", vi.fn(async (url: string) => {
      const path = new URL(url, "http://localhost").searchParams.get("path");
      return Response.json({ path, skippedCount: 0, indexedAt: "", entries: path === "" ? [entry("Travel", true), entry("a.pdf")]
        : [entry("Travel/map.png"), entry("Travel/Page.html")] });
    }));
    const { sitting } = await open("<h1>Trip</h1><p>Print</p>");
    fireEvent.click(screen.getByRole("button", { name: "Attach" }));
    expect(screen.getAllByRole("menuitem").map((one) => one.textContent)).toEqual(["From this computer", "From My files"]);
    fireEvent.click(screen.getByRole("menuitem", { name: "From My files" }));
    const dialog = within(screen.getByRole("dialog", { name: "Attach from My files" }));
    expect(dialog.getByRole("button", { name: "Attach" })).toBeDisabled();
    fireEvent.click(await dialog.findByRole("checkbox", { name: /a\.pdf/ }));
    fireEvent.click(dialog.getByRole("button", { name: "Travel" }));
    fireEvent.click(await dialog.findByRole("checkbox", { name: /map\.png/ }));
    expect(dialog.getByRole("checkbox", { name: /Page\.html/ })).toBeDisabled();
    fireEvent.click(dialog.getByRole("button", { name: "Attach 2 files" }));
    await settled(sitting);
    expect(server.asked.filter((one) => one.startsWith("copy"))).toEqual(["copy a.pdf to Notes/Trip.html as a file", "copy Travel/map.png to Notes/Trip.html as a picture"]);
    expect(said(sitting)).toBe('<h1>Trip</h1><p>Print <a href="Trip%20files/a.pdf">a.pdf</a> </p><p><img src="Trip%20files/map.png"/></p><p></p>');
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("files a note has", () => {
  it("open when they're pressed, in the words or at the foot, even while it's being changed", async () => {
    const opened = vi.spyOn(window, "open").mockReturnValue(null);
    const file: PageHost["file"] = (_page, _href, resolved) => `/open/${resolved}`;
    const { sitting, page } = await open(`<h1>Trip</h1><p>Print ${LINK}</p>`, server.host({ file, download: (_page, _href, resolved) => `/download/${resolved}` }));
    expect(sitting.editing).toBe(true);
    fireEvent.click(page.querySelector("a.page-file")!);
    const foot = within(screen.getByRole("list", { name: "Attached files" }));
    fireEvent.click(foot.getByRole("button", { name: /Boarding passes\.pdf/ }));
    expect(opened.mock.calls.map(([url]) => url)).toEqual(["/open/Notes/Trip files/Boarding passes.pdf", "/open/Notes/Trip files/Boarding passes.pdf"]);
    expect(foot.getByRole("link", { name: "Download Boarding passes.pdf" })).toHaveAttribute("href", "/download/Notes/Trip files/Boarding passes.pdf");
  });

  it("say so when somebody can only look", async () => {
    const { page } = await open(`<h1>Trip</h1><p>Print ${LINK}</p>`, server.host({ save: undefined, download: () => null }));
    expect(screen.queryByRole("link", { name: /Download/ })).toBeNull();
    fireEvent.click(page.querySelector("a.page-file")!);
    expect(screen.getByRole("status")).toHaveTextContent("only editors can download it");
  });

  it("are listed once each, and go from the foot when they're taken out of the words", async () => {
    const { sitting } = await open(`<h1>Trip</h1><p>${LINK} and ${LINK}</p>`);
    expect(within(screen.getByRole("list", { name: "Attached files" })).getAllByRole("listitem")).toHaveLength(1);
    act(() => sitting.dispatch(sitting.state!.tr.delete(7, sitting.state!.doc.content.size - 1)));
    expect(screen.queryByRole("list", { name: "Attached files" })).toBeNull();
  });

  it("replaces the attachment size snapshot even when the note text is unchanged", async () => {
    const host = server.host();
    const load = host.load;
    let files = [{ href: "Trip%20files/Boarding%20passes.pdf", size: 8 }];
    // A host that hasn't shipped representation tags yet still answers with the current sizes when asked.
    host.load = async (path, known) => known === "text" ? null : ({ ...(await load(path))!, etag: "text", files });
    const { sitting } = await open(`<h1>Trip</h1><p>${LINK}</p>`, host);
    expect(sitting.sizes.get(files[0].href)).toBe(8);
    files = [{ ...files[0], size: 32 }];
    await act(() => sitting.look());
    expect(sitting.sizes.get(files[0].href)).toBe(32);
    files = [];
    await act(() => sitting.look());
    expect(sitting.sizes.size).toBe(0);
    expect(said(sitting)).toContain(LINK);
  });

  it("keeps ordinary sibling-folder links when pasted into a note", async () => {
    const html = '<p><a href="Project%20files/reference.pdf">Reference</a></p>';
    const { sitting, page } = await open(`<h1>Trip</h1>${html}`);
    expect(page.querySelector("a.page-file")).toBeNull();
    const from = sitting.state!.doc.firstChild!.nodeSize + 1;
    act(() => sitting.dispatch(sitting.state!.tr.setSelection(TextSelection.create(sitting.state!.doc, from, from + "Reference".length))));
    const copied = new Map<string, string>();
    fireEvent.copy(page, { clipboardData: { clearData: () => copied.clear(), setData: (type: string, words: string) => copied.set(type, words) } });
    expect(copied.get("text/html")).toContain('href="Project%20files/reference.pdf"');
    leave();
    cleanup();
    server.put("Notes/Other.html", "<h1>Other</h1><p></p>");
    const other = await show(openPage(server.host(), "Notes/Other.html"));
    act(() => other.sitting.dispatch(other.sitting.state!.tr.setSelection(TextSelection.atEnd(other.sitting.state!.doc))));
    fireEvent.paste(other.page, { clipboardData: { files: [], getData: (kind: string) => copied.get(kind) ?? "" } });
    expect(said(other.sitting)).toBe(`<h1>Other</h1>${html}`);
  });

  it("are copied within a note, and as their names into another", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p></p>");
    const copied = (from: string) => `<p><a data-file="Trip%20files/Boarding%20passes.pdf" data-page="${from}">Boarding passes.pdf</a></p>`;
    const paste = (html: string) => fireEvent.paste(page, { clipboardData: { files: [], getData: (kind: string) => (kind === "text/html" ? html : "x") } });
    paste(copied("Notes/Trip.html"));
    expect(said(sitting)).toBe(`<h1>Trip</h1><p>${LINK}</p>`);
    act(() => sitting.dispatch(sitting.state!.tr.delete(7, sitting.state!.doc.content.size - 1)));
    paste(copied("Notes/Other.html"));
    expect(said(sitting)).toBe("<h1>Trip</h1><p>Boarding passes.pdf</p>");
  });
});
