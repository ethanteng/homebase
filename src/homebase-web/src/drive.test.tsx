import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import FileBrowser from "./FileBrowser";
import HostStorage from "./HostStorage";
import { StorageCard } from "./StorageMeter";
import type { FileMove } from "./api";

/** The drive that was added, as the folder it is in My files (docs/technical.md, An added drive). The host is stood in for. */

const GB = 1024 ** 3;
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

let connected: boolean;
let synced: { path: string; deviceIds: string[]; state?: string | null }[] | null;
let syncing: boolean;
let moves: FileMove[];
let sent: { path: string; method: string; body: unknown }[];

const row = (path: string, more: object = {}) => ({
  name: path.split("/").at(-1), path, isDirectory: true, size: null, modifiedAt: "2026-12-14T12:00:00Z", preview: null, ...more,
});

async function serve(address: string, init?: RequestInit) {
  const url = new URL(address, "http://host");
  const where = url.pathname.replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const path = url.searchParams.get("path") ?? "";
  if (method !== "GET") sent.push({ path: where, method, body: init?.body ? JSON.parse(String(init.body)) : null });
  if (where === "/shares") return json({ reachable: true, links: [] });
  if (where === "/files/shared") return json({ entries: [] });
  if (where === "/files/size") return json({ bytes: path === "Photos" ? 84 * GB : 2048, files: 3 });
  if (where === "/sync") return synced ? json({ available: syncing, devices: [{ id: "laptop" }], offers: [], folders: synced }) : json({ detail: "No." }, 500);
  if (where === "/files/moves") return json({ moves });
  if (where.startsWith("/files/moves/")) {
    moves = moves.filter((move) => !where.endsWith(move.id));
    return json({ moves });
  }
  if (where === "/files/move") {
    const move = { id: "m1", paths: JSON.parse(String(init!.body)).paths, destination: "Family Drive", to: "Family Drive", done: 0, total: 0, error: null };
    moves = [move];
    return json({ items: [], moving: move });
  }
  if (where === "/files")
    return json({
      path, skippedCount: 0, indexedAt: "", drive: "Family Drive",
      entries: path === "" ? [row("Family Drive", { driveConnected: connected }), row("Photos"), row("Taxes")] : [row(`${path}/Films`)],
    });
  return json({ detail: "Not available here." }, 404);
}

beforeEach(() => {
  connected = true;
  synced = [{ path: "", deviceIds: ["laptop"] }];
  syncing = true;
  moves = [];
  sent = [];
  vi.stubGlobal("fetch", vi.fn(serve));
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
});
afterEach(() => {
  vi.useRealTimers();
  cleanup();
  vi.unstubAllGlobals();
});

const changed = vi.fn();
const show = (path = "", drive: string | null = "Family Drive") =>
  render(<FileBrowser rootPath="/files" path={path} revision={0} drive={drive} navigate={() => {}} onChanged={changed} />);
const rowOf = async (name: string) => (await screen.findByText(name, { selector: "tr *" })).closest("tr")!;
const tick = async (name: string) => fireEvent.click(within(await rowOf(name)).getByRole("checkbox"));
async function moveToDrive() {
  await tick("Photos");
  fireEvent.click(screen.getByRole("button", { name: "Move to…" }));
  const dialog = await screen.findByRole("dialog");
  fireEvent.click(await within(dialog).findByRole("button", { name: "Family Drive" }));
  await within(dialog).findByRole("button", { name: "Films" });
  fireEvent.click(within(dialog).getByRole("button", { name: "Move here" }));
  return dialog;
}

describe("the added drive in My files", () => {
  it("can be copied and shared, and not moved, renamed or deleted", async () => {
    show();
    await tick("Family Drive");
    expect(screen.getByRole("button", { name: "Copy to…" })).toBeTruthy();
    for (const name of ["Move to…", "Rename…", "Delete"]) expect(screen.queryByRole("button", { name })).toBeNull();
    await tick("Family Drive");
    await tick("Photos");
    for (const name of ["Move to…", "Rename…", "Delete"]) expect(screen.getByRole("button", { name })).toBeTruthy();
  });

  it("says it isn't synced, at its top", async () => {
    show("Family Drive");
    expect(await screen.findByText("Not synced to computers")).toBeTruthy();
    cleanup();
    show("Family Drive/Films");
    await screen.findByText("Films", { selector: "tr *" });
    expect(screen.queryByText("Not synced to computers")).toBeNull();
  });

  it("isn't opened, ticked or measured while it isn't connected", async () => {
    connected = false;
    show();
    const away = await rowOf("Family Drive");
    expect(within(away).getByText("Drive not connected")).toBeTruthy();
    expect(within(away).getByRole("checkbox")).toHaveProperty("disabled", true);
    expect(within(away).getByRole("button", { name: /not connected/ })).toHaveProperty("disabled", true);
    expect(within(away).queryByRole("button", { name: /Browse/ })).toBeNull();
    fireEvent.click(screen.getByRole("checkbox", { name: "Select everything shown" }));
    expect(screen.getByText("2 selected")).toBeTruthy();
    expect(vi.mocked(fetch).mock.calls.some(([url]) => String(url).includes("/files/size") && String(url).includes("Family"))).toBe(false);
  });

  it("asks before a folder is removed from somebody's computers, then follows it there", async () => {
    show();
    await waitFor(async () => expect((await rowOf("Photos")).textContent).toContain("84 GB"));
    const dialog = await moveToDrive();
    expect(await within(dialog).findByText("Move to Family Drive?")).toBeTruthy();
    expect(dialog.textContent).toContain("“Photos” will be removed from your synced computers. You can still open it on the web and your iPhone.");
    expect(sent).toEqual([]);
    fireEvent.click(within(dialog).getByRole("button", { name: "Move 84 GB" }));
    await waitFor(() => expect(sent).toEqual([{ path: "/files/move", method: "POST", body: { paths: ["Photos"], destination: "Family Drive", background: true } }]));
    expect(await screen.findByText("Moving to Family Drive…")).toBeTruthy();

    // It can only be stopped until it's there.
    await tick("Photos");
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
    moves = [{ ...moves[0], done: 37, total: 100 }];
    expect(await screen.findByText("Moving to Family Drive, 37%", {}, { timeout: 4000 })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Open Photos, Moving to Family Drive, 37%" })).toBeTruthy();
    changed.mockClear();
    moves = [{ ...moves[0], finished: true }];
    expect(await screen.findByText("Moved “Photos” to Family Drive.", {}, { timeout: 4000 })).toBeTruthy();
    expect(changed).toHaveBeenCalledTimes(1);
  }, 12000);

  it.each([
    ["none of their computers has it", [{ path: "Taxes", deviceIds: ["laptop"] }, { path: "", deviceIds: [], state: "idle" }], false],
    ["one has a folder in it", [{ path: "Photos/2024", deviceIds: ["laptop"] }], true],
    ["that can't be told", null, true],
    ["what syncs them isn't running", [], true, false],
    ["it isn't known yet who has it", [{ path: "", deviceIds: [], state: null }], true],
  ])("when %s", async (_, folders, asks, running = true) => {
    synced = folders;
    syncing = running;
    show();
    const dialog = await moveToDrive();
    if (asks) expect(await within(dialog).findByText("Move to Family Drive?")).toBeTruthy();
    else await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent).toHaveLength(asks ? 0 : 1);
  });

  it("asks before it's known how much room there is, from inside another folder", async () => {
    show("Taxes", null);
    await tick("Films");
    fireEvent.click(screen.getByRole("button", { name: "Move to…" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(await within(dialog).findByRole("button", { name: "My files" }));
    fireEvent.click(await within(dialog).findByRole("button", { name: "Family Drive" }));
    await within(dialog).findByRole("button", { name: "Films" });
    fireEvent.click(within(dialog).getByRole("button", { name: "Move here" }));
    expect(await within(dialog).findByText("Move to Family Drive?")).toBeTruthy();
    expect(sent).toEqual([]);
  });

  it.each([
    ["was cut off, or stopped somewhere else", () => []],
    ["failed", (move: FileMove) => [{ ...move, error: "“Family Drive” isn’t connected." }]],
  ])("reads the list again when one %s, and doesn't say it moved", async (_, then) => {
    moves = [{ id: "m9", paths: ["Photos"], destination: "Family Drive", to: "Family Drive", done: 1, total: 2, error: null }];
    show();
    await screen.findByText("Moving to Family Drive, 50%");
    changed.mockClear();
    moves = then(moves[0]);
    await waitFor(() => expect(changed).toHaveBeenCalledTimes(1), { timeout: 4000 });
    expect(screen.queryByText(/^Moved/)).toBeNull();
  }, 8000);

  it("asks the same of what's dropped on it", async () => {
    show();
    const photos = await rowOf("Photos");
    const drive = await rowOf("Family Drive");
    const dataTransfer = { setData: () => {}, types: [], effectAllowed: "", dropEffect: "" };
    fireEvent.dragStart(photos, { dataTransfer });
    fireEvent.dragOver(drive, { dataTransfer });
    await act(async () => void fireEvent.drop(drive, { dataTransfer }));
    expect(await screen.findByText("Move to Family Drive?")).toBeTruthy();
    expect(sent).toEqual([]);
  });

  it("stops one, which says nothing of having moved", async () => {
    moves = [{ id: "m9", paths: ["Photos"], destination: "Family Drive", to: "Family Drive", done: 1, total: 2, error: null }];
    show();
    await screen.findByText("Moving to Family Drive, 50%");
    await tick("Photos");
    fireEvent.click(screen.getByRole("button", { name: "Stop moving" }));
    await waitFor(() => expect(sent).toEqual([{ path: "/files/moves/m9", method: "DELETE", body: null }]));
    await waitFor(() => expect(screen.queryByText(/^Moving to/)).toBeNull());
    expect(screen.queryByText(/^Moved/)).toBeNull();
  });

  it("says why one failed until that's been read", async () => {
    moves = [{ id: "m9", paths: ["Photos"], destination: "Family Drive", to: "Family Drive", done: 1, total: 2, error: "“Family Drive” isn’t connected." }];
    show();
    expect((await screen.findByRole("alert")).textContent).toContain("Couldn’t move “Photos” to Family Drive. “Family Drive” isn’t connected.");
    fireEvent.click(screen.getByRole("button", { name: "Dismiss" }));
    await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
    expect(sent).toHaveLength(1);
  });
});

describe("how much room two drives have", () => {
  const storage = { freeBytes: 62 * GB, totalBytes: 500 * GB, usedBytes: 40 * GB, name: "Built-in drive" };
  it("is each drive's own, in the sidebar", () => {
    render(<StorageCard isAdmin storage={{ ...storage, drive: { name: "Family Drive", connected: true, freeBytes: 3000 * GB, totalBytes: 4000 * GB, usedBytes: 10 * GB } }} />);
    expect(screen.getByText("Built-in drive").parentElement!.textContent).toContain("62 GB free");
    expect(screen.getByText("Family Drive").parentElement!.textContent).toContain("2.9 TB free");
    expect(screen.getAllByText(/You use/).map((said) => said.textContent!.trim())).toEqual(["You use 40 GB", "You use 10 GB"]);
    expect(screen.queryByText("Not connected")).toBeNull();
  });
  it("isn't said of one that isn't connected", () => {
    render(<StorageCard isAdmin storage={{ ...storage, drive: { name: "Family Drive", connected: false, freeBytes: null, totalBytes: null, usedBytes: null } }} />);
    expect(screen.getByText("Not connected")).toBeTruthy();
    expect(screen.getAllByText(/You use/)).toHaveLength(1);
  });
  it.each([true, false])("is a row each in Settings, connected: %s", async (there) => {
    vi.stubGlobal("fetch", vi.fn(async () => json({
      allotment: null, driveFreeBytes: 62 * GB, driveTotalBytes: 500 * GB, uncloudBytes: 438 * GB, freeBytes: 62 * GB, totalBytes: 500 * GB, capped: false,
      name: "Built-in drive",
      added: { name: "Family Drive", path: "/Volumes/Family Drive/Uncloud", connected: there, freeBytes: there ? 3000 * GB : null, totalBytes: there ? 4000 * GB : null, usedBytes: there ? 160 * GB : null },
    })));
    render(<HostStorage onSaved={() => {}} />);
    expect(await screen.findByText("Built-in drive")).toBeTruthy();
    expect(screen.getByText("/Volumes/Family Drive/Uncloud")).toBeTruthy();
    expect(screen.queryByText("160 GB used · 2.9 TB free") !== null).toBe(there);
    expect(screen.queryByText("Not connected") !== null).toBe(!there);
    expect(screen.getAllByRole("button")).toHaveLength(1);
  });
});
