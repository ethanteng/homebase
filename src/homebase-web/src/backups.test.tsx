import { afterEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import Backups from "./Backups";
import type { BackupFolderListing, BackupList } from "./api";

/**
 * One's own files in the backups, in My files: which backup, what was in a folder then, and
 * putting something back. The host's answers are stood in for; what the page makes of them is not.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const two: BackupList = {
  configured: true,
  backups: [
    { id: "newest00", time: "2026-10-17T09:00:00Z" },
    { id: "older000", time: "2026-10-16T09:00:00Z" },
  ],
};

const top = (snapshot: string): BackupFolderListing => ({
  snapshot,
  time: snapshot === "newest00" ? "2026-10-17T09:00:00Z" : "2026-10-16T09:00:00Z",
  path: "",
  entries: [
    { name: "Photos", path: "Photos", isDirectory: true, size: null, modifiedAt: "2026-10-15T09:00:00Z" },
    { name: "notes.txt", path: "notes.txt", isDirectory: false, size: 2048, modifiedAt: "2026-10-15T09:00:00Z" },
  ],
});

const photos: BackupFolderListing = {
  snapshot: "newest00",
  time: "2026-10-17T09:00:00Z",
  path: "Photos",
  entries: [{ name: "beach.jpg", path: "Photos/beach.jpg", isDirectory: false, size: 300_000, modifiedAt: "2026-10-14T09:00:00Z" }],
};

type Route = (body: unknown) => Response;

function host(routes: Record<string, Route>) {
  const asked: { route: string; body: unknown }[] = [];
  vi.stubGlobal("fetch", (url: string, init?: RequestInit) => {
    const route = `${init?.method ?? "GET"} ${url}`;
    const body = init?.body ? JSON.parse(init.body as string) : undefined;
    asked.push({ route, body });
    const answer = routes[route];
    return Promise.resolve(answer ? answer(body) : json({ detail: "No." }, 404));
  });
  return asked;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function show(open = vi.fn(), onChanged = vi.fn()) {
  await act(async () => {
    render(<Backups open={open} onChanged={onChanged} />);
  });
  return { open, onChanged };
}

describe("backups in My files", () => {
  it("shows your files in the newest backup, and goes into a folder and back", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "GET /api/backups/newest00/files?path=Photos": () => json(photos),
    });
    await show();

    expect(screen.getByText("notes.txt")).toBeTruthy();
    expect(screen.getByText(/Latest, /)).toBeTruthy();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Photos" }));
    });
    expect(screen.getByText("beach.jpg")).toBeTruthy();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "My files" }));
    });
    expect(screen.getByText("notes.txt")).toBeTruthy();
  });

  it("looks in an older backup when one is chosen", async () => {
    const asked = host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "GET /api/backups/older000/files?path=": () => json(top("older000")),
    });
    await show();

    await act(async () => {
      fireEvent.change(screen.getByLabelText("Backup from"), { target: { value: "older000" } });
    });

    expect(asked.some((request) => request.route === "GET /api/backups/older000/files?path=")).toBe(true);
    expect(screen.getByText(/From the backup of Oct 16, 2026/)).toBeTruthy();
  });

  it("leaves nothing from one backup to restore while another is being read", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
    });
    const fetch = globalThis.fetch;
    vi.stubGlobal("fetch", (url: string, init?: RequestInit) =>
      url.startsWith("/api/backups/older000") ? new Promise<Response>(() => {}) : fetch(url, init));
    await show();
    expect(screen.getByRole("button", { name: "Restore notes.txt" })).toBeTruthy();

    await act(async () => {
      fireEvent.change(screen.getByLabelText("Backup from"), { target: { value: "older000" } });
    });

    expect(screen.queryByRole("button", { name: "Restore notes.txt" })).toBeNull();
    expect(screen.getByText("Opening the backup…")).toBeTruthy();
  });

  it("puts something back, saying where and under what name", async () => {
    const asked = host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "POST /api/backups/newest00/restore": () => json({ items: [{ from: "notes.txt", to: "notes 2.txt" }] }),
    });
    const { open, onChanged } = await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore notes.txt" }));
    });

    expect(asked.find((request) => request.route === "POST /api/backups/newest00/restore")?.body).toEqual({ paths: ["notes.txt"] });
    expect(screen.getByRole("status").textContent).toMatch(
      /Restored “notes\.txt” to My files\. It’s called “notes 2\.txt”, because “notes\.txt” is still there\./,
    );
    expect(onChanged).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Open My files" }));
    expect(open).toHaveBeenCalledWith("");
  });

  it("says why something couldn't be restored", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "POST /api/backups/newest00/restore": () =>
        json({ detail: "This would add 2 KB and only 1 KB is free on your Uncloud drive. Make some room, or restore less at once." }, 409),
    });
    await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore notes.txt" }));
    });

    expect(screen.getByRole("alert").textContent).toMatch(/restore less at once/);
  });

  it("restores everything in the folder showing, once asked if that's meant, and says what came back", async () => {
    const asked = host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "GET /api/backups/newest00/files?path=Photos": () => json(photos),
      "POST /api/backups/newest00/restore-all": () => json({ folder: "Photos", back: 3, beside: 2, unchanged: 1, emptyFolders: 0 }),
    });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const { open, onChanged } = await show();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Photos" }));
    });

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore all in Photos" }));
    });

    expect(confirm.mock.calls[0][0]).toMatch(/^Restore everything in “Photos” from the backup of Oct 17, 2026/);
    expect(confirm.mock.calls[0][0]).toMatch(/not your mail or passwords/);
    expect(asked.find((request) => request.route === "POST /api/backups/newest00/restore-all")?.body).toEqual({ path: "Photos" });
    expect(screen.getByRole("status").textContent).toMatch(
      /Restored 5 files to Photos\. 2 of them had changed since, so the backup’s copies are beside the newer ones, with a number added to their names\. 1 file was already as in the backup\./,
    );
    expect(onChanged).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Open Photos" }));
    expect(open).toHaveBeenCalledWith("Photos");
  });

  it("restores nothing when you think better of it, and says when everything is already as it was", async () => {
    const asked = host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "POST /api/backups/newest00/restore-all": () => json({ folder: "", back: 0, beside: 0, unchanged: 12, emptyFolders: 0 }),
    });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    const { onChanged } = await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore all in My files" }));
    });
    expect(asked.some((request) => request.route === "POST /api/backups/newest00/restore-all")).toBe(false);

    confirm.mockReturnValue(true);
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore all in My files" }));
    });
    expect(asked.find((request) => request.route === "POST /api/backups/newest00/restore-all")?.body).toEqual({ path: "" });
    expect(screen.getByRole("status").textContent).toMatch(/Everything in My files is already as it was in this backup\./);
    expect(onChanged).not.toHaveBeenCalled();
  });

  it("says when what came back was only empty folders, and that something did", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
      "POST /api/backups/newest00/restore-all": () => json({ folder: "", back: 0, beside: 0, unchanged: 4, emptyFolders: 1 }),
    });
    vi.spyOn(window, "confirm").mockReturnValue(true);
    const { onChanged } = await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore all in My files" }));
    });

    expect(screen.getByRole("status").textContent).toMatch(
      /Restored 1 empty folder to My files\. 4 files were already as in the backup\./,
    );
    expect(onChanged).toHaveBeenCalled();
  });

  it("keeps everything else from being restored while everything is, and says it's under way", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
    });
    const fetch = globalThis.fetch;
    vi.stubGlobal("fetch", (url: string, init?: RequestInit) =>
      url.endsWith("/restore-all") ? new Promise<Response>(() => {}) : fetch(url, init));
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore all in My files" }));
    });

    expect(screen.getByRole("status").textContent).toMatch(/Restoring everything in My files\./);
    expect((screen.getByRole("button", { name: "Restore notes.txt" }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole("button", { name: "Restore all in My files" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("says what else of yours the backups keep, and that it comes back only with the whole Uncloud", async () => {
    host({
      "GET /api/backups": () =>
        json({ ...two, alsoKept: { mail: ["me@home.test", "me@work.test"], passwords: "yours" } }),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
    });
    await show();

    const also = screen.getByRole("region", { name: "Also backed up" });
    expect(also.textContent).toMatch(/Your accounts me@home\.test and me@work\.test, every message Uncloud has copied from them/);
    expect(also.textContent).toMatch(/Your vault, still locked with your master password\./);
    expect(also.textContent).toMatch(/They come back with everything else if Uncloud is ever rebuilt from its recovery kit/);
    // Nothing in it is put back from here.
    expect(within(also).queryByRole("button")).toBeNull();
  });

  it("shows the household's vault alone to an administrator without mail or a vault of their own", async () => {
    host({
      "GET /api/backups": () => json({ ...two, alsoKept: { mail: [], passwords: "household" } }),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
    });
    await show();

    const also = screen.getByRole("region", { name: "Also backed up" });
    expect(also.textContent).not.toMatch(/Mail/);
    expect(also.textContent).toMatch(/The household’s vault, still locked with each person’s master password\./);
    expect(also.textContent).toMatch(/It comes back with everything else/);
  });

  it("says nothing else is kept when there's nothing else, or the host doesn't say", async () => {
    host({
      "GET /api/backups": () => json(two),
      "GET /api/backups/newest00/files?path=": () => json(top("newest00")),
    });
    await show();
    expect(screen.queryByRole("region", { name: "Also backed up" })).toBeNull();
  });

  it("says when there are no backups to look in, and why", async () => {
    host({ "GET /api/backups": () => json({ configured: false, backups: [] }) });
    await show();
    expect(screen.getByText("Backups aren’t set up")).toBeTruthy();
  });

  it("says when the first backup hasn't been made yet", async () => {
    host({ "GET /api/backups": () => json({ configured: true, backups: [] }) });
    await show();
    expect(screen.getByText("No backups yet")).toBeTruthy();
  });
});
