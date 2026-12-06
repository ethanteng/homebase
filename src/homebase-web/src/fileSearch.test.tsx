import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import FileBrowser from "./FileBrowser";

/**
 * Searching My files: the folder on screen and every folder under it. What the host finds is stood
 * in for; what the page asks it, and how it shows the answer, is not.
 */

const entry = (path: string, isDirectory = false) => ({
  name: path.split("/").at(-1)!,
  path,
  isDirectory,
  size: isDirectory ? null : 10,
  modifiedAt: "2026-01-01T00:00:00Z",
  preview: null,
});

const WORK = [entry("Work/2024", true), entry("Work/Taxes.pdf"), entry("Work/notes.txt")];
const FOUND = [entry("Work/Taxes.pdf"), entry("Work/2024/Q1/tax return.pdf"), entry("Work/2024/Old taxes", true)];

let searches: URLSearchParams[] = [];
let found: { entries: ReturnType<typeof entry>[]; complete: boolean };
let failSearch = false;
let sent: { path: string; body: unknown }[] = [];

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });

beforeEach(() => {
  searches = [];
  sent = [];
  failSearch = false;
  found = { entries: FOUND, complete: true };
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const query = new URLSearchParams(path.split("?")[1]);
    if (init?.method === "POST") {
      sent.push({ path, body: JSON.parse(String(init.body)) });
      return Promise.resolve(json({ items: [] }));
    }
    if (path.startsWith("/files/search")) {
      searches.push(query);
      if (failSearch) return Promise.resolve(json({ detail: "The drive isn’t available." }, 409));
      return Promise.resolve(json({ path: query.get("path"), ...found }));
    }
    if (path.startsWith("/files/size")) return Promise.resolve(json({ bytes: 0, files: 0 }));
    if (path.startsWith("/shares")) return Promise.resolve(json({ links: [] }));
    const folder = query.get("path") ?? "";
    return Promise.resolve(
      json({ path: folder, entries: folder === "Work" ? WORK : [], skippedCount: 0, indexedAt: "" }),
    );
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function open(navigate = vi.fn()) {
  render(
    <FileBrowser
      rootPath="/Users/ethan/Uncloud"
      path="Work"
      revision={0}
      navigate={navigate}
      onAdd={() => {}}
      onChanged={() => {}}
      onDropFiles={async () => {}}
    />,
  );
  await screen.findByText("notes.txt");
  return navigate;
}

async function type(value: string) {
  await act(async () => {
    fireEvent.change(screen.getByRole("searchbox", { name: "Search this folder and the folders in it" }), {
      target: { value },
    });
  });
}

/** Lets the pause after typing go by, and the search it starts answer. */
async function pause() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(300);
  });
}

describe("searching My files", () => {
  it("searches the folder on screen and every folder under it, once typing stops", async () => {
    const navigate = await open();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    expect(screen.getByRole("searchbox")).toHaveAttribute("placeholder", "Search Work…");

    await type("t");
    await type("ta");
    await type("tax ");
    // What's on screen narrows straight away; deeper down waits for the host.
    expect(screen.getByRole("button", { name: "Details for Taxes.pdf" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Details for notes.txt" })).toBeNull();
    expect(searches).toEqual([]);

    await pause();
    expect(searches.map((query) => Object.fromEntries(query))).toEqual([{ path: "Work", q: "tax" }]);
    const found = screen.getByRole("button", { name: "Details for tax return.pdf, in 2024 › Q1" });
    // Each says where it is below here; what's right here says nothing.
    expect(found).toHaveTextContent("2024 › Q1");
    expect(screen.getByRole("button", { name: "Details for Taxes.pdf" })).toHaveTextContent(/^Taxes\.pdf$/);
    expect(screen.getByText("3 matches")).toBeInTheDocument();

    // A folder found is opened where it is.
    await act(async () => {
      screen.getByRole("button", { name: "Open Old taxes, in 2024" }).click();
    });
    expect(navigate).toHaveBeenCalledWith("Work/2024/Old taxes");
  });

  it("says when nothing is found, and when there was too much to show", async () => {
    await open();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    found = { entries: [], complete: true };
    await type("zebra");
    await pause();
    expect(screen.getByRole("heading", { name: "Nothing found" })).toBeInTheDocument();
    expect(screen.getByText(/Nothing in Work, or in the folders in it, is called that/)).toBeInTheDocument();

    found = { entries: FOUND, complete: false };
    await type("ta");
    await pause();
    expect(screen.getByText("Showing the first 3. Type more of the name to narrow it down.")).toBeInTheDocument();

    // The warning belongs to the search that stopped, not to whatever is typed next.
    failSearch = true;
    await type("tax extra");
    await pause();
    expect(screen.queryByText(/Showing the first/)).toBeNull();
    expect(screen.getByRole("heading", { name: "Couldn’t search Work" })).toBeInTheDocument();

    await act(async () => {
      fireEvent.change(screen.getByRole("searchbox"), { target: { value: "" } });
    });
    expect(screen.getByRole("button", { name: "Details for notes.txt" })).toBeInTheDocument();
    expect(screen.getByText("3 items")).toBeInTheDocument();
  });

  it("shows everything the host found for what's typed, however it matched", async () => {
    await open();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    // The host sets more aside than a browser can, such as hiragana against katakana.
    found = { entries: [entry("Work/カタカナ.txt"), entry("Work/ﾒﾓ.txt")], complete: true };
    await type("かたかな");
    await pause();
    expect(screen.getByRole("button", { name: "Details for カタカナ.txt" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Details for ﾒﾓ.txt" })).toBeInTheDocument();

    // Until the next search answers, what's on screen narrows by what the browser can tell.
    await type("かたかなx");
    expect(screen.queryByRole("button", { name: "Details for カタカナ.txt" })).toBeNull();
    await type("かたか");
    expect(screen.getByRole("button", { name: "Details for カタカナ.txt" })).toBeInTheDocument();
  });

  it("moves what it found further down into the folder on screen", async () => {
    await open();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await type("return");
    await pause();
    await act(async () => {
      screen.getByRole("checkbox", { name: "Select tax return.pdf, in 2024 › Q1" }).click();
    });
    await act(async () => {
      screen.getByRole("button", { name: /Move to/ }).click();
    });
    const dialog = screen.getByRole("dialog");
    const move = within(dialog).getByRole("button", { name: "Move here" });
    expect(move).toBeEnabled();
    await act(async () => {
      move.click();
    });
    expect(sent).toEqual([
      { path: "/files/move", body: { paths: ["Work/2024/Q1/tax return.pdf"], destination: "Work" } },
    ]);
  });

  it("does not drop a folder into itself, or a file into the folder it is already in", async () => {
    vi.stubGlobal("DragEvent", MouseEvent);
    found = {
      entries: [
        entry("Work/2024", true),
        entry("Work/2024/Old taxes", true),
        entry("Work/2024/notes.txt"),
      ],
      complete: true,
    };
    await open();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await type("notes");
    await pause();

    const carry = (altKey = false) => ({
      altKey,
      dataTransfer: {
        types: ["application/x-uncloud-paths"],
        items: [],
        files: [],
        dropEffect: "none",
        effectAllowed: "all",
        setData: vi.fn(),
        setDragImage: vi.fn(),
      },
    });
    const row = (name: string) => screen.getByRole("button", { name }).closest("tr")!;
    const folder = row("Open 2024");
    const nested = row("Open Old taxes, in 2024");

    fireEvent.dragStart(folder, carry());
    fireEvent.dragOver(nested, carry());
    await act(async () => {
      fireEvent.drop(nested, carry());
    });
    // Copying into a folder inside it is how a second copy gets there.
    fireEvent.dragStart(folder, carry(true));
    fireEvent.dragOver(nested, carry(true));
    await act(async () => {
      fireEvent.drop(nested, carry(true));
    });
    fireEvent.dragStart(row("Details for notes.txt, in 2024"), carry());
    fireEvent.dragOver(folder, carry());
    await act(async () => {
      fireEvent.drop(folder, carry());
    });

    expect(sent).toEqual([
      { path: "/files/copy", body: { paths: ["Work/2024"], destination: "Work/2024/Old taxes" } },
    ]);
  });
});
