import { afterEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import HostBackup, { forgetUnsaved, page } from "./HostBackup";
import type { BackupAccount, BackupCheck, BackupPlan, BackupRebuild, BackupStatus } from "./api";

/**
 * Uncloud Backup in Settings: joining with an invite, the password shown once and only put away
 * once it's kept, storage being set up, and how the backups are going. The host's answers are
 * stood in for; what the panel makes of them is not.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

// What a host makes for the backup: six groups of five. Made up here, so nothing real is in it.
const SHOWN_ONCE = ["K7QMX", "3XPD9", "TWAHF", "2RBCD", "EFGHJ", "KLMNP"].join("-");
const RECOVERY = ["RCVRY", "22222", "33333", "44444", "55555", "66666"].join("-");

const notJoined: BackupAccount = {
  joined: false, service: null, household: null, host: null, hostName: null, joinedAt: null,
  storage: null, step: null, bucket: null, recoveryKitMadeAt: null, paused: false,
};
const ready: BackupAccount = {
  joined: true, service: "https://backup.uncloud.life/", household: "h1", host: "host1", hostName: "Mac mini",
  joinedAt: "2026-10-15T12:00:00Z", storage: "ready", step: null, bucket: "uncloud-h1",
  recoveryKitMadeAt: "2026-10-15T12:00:00Z", paused: false,
};
const never: BackupStatus = {
  configured: false, running: false, lastStarted: null, lastFinished: null, lastOutcome: null, message: null,
  lastSucceeded: null, snapshot: null, filesNew: null, filesChanged: null, bytesAdded: null, totalFiles: null,
  totalBytes: null, lastPruned: null,
};

const notRebuilt: BackupRebuild = {
  running: false, stage: null, started: null, snapshot: null, snapshotTime: null, files: null, bytes: null,
  filesRestored: null, bytesRestored: null, message: null, rebuiltAt: null, rebuiltFrom: null,
};
const twoKept = {
  snapshots: [
    { id: "aaaaaaaa11111111", time: "2026-10-10T09:00:00Z" },
    { id: "bbbbbbbb22222222", time: "2026-10-17T09:00:00Z" },
  ],
};

type Route = (body: unknown) => Response;

/** Answers each request by its method and path; what was asked is kept to look at after. */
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
  forgetUnsaved();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

async function show() {
  let view!: ReturnType<typeof render>;
  await act(async () => {
    view = render(<HostBackup />);
  });
  return view;
}

describe("backing up offsite", () => {
  it("joins with an invite and shows the password once, until it's been kept", async () => {
    let joined = false;
    const asked = host({
      "GET /api/host/backup/account": () => json(joined ? ready : notJoined),
      "GET /api/host/backup": () => json(joined ? { ...never, configured: true } : never),
      "POST /api/host/backup/account": () => {
        joined = true;
        return json({ password: SHOWN_ONCE, kit: { password: SHOWN_ONCE, recovery: RECOVERY, household: "h1", madeAt: "2026-10-15T12:00:00Z" }, account: ready }, 201);
      },
    });
    await show();

    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    const join = screen.getByRole("button", { name: "Turn on backup" }) as HTMLButtonElement;
    expect(join.disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "  K7QM-3XPD-9TWA-HF2R " } });
    await act(async () => {
      fireEvent.click(join);
    });

    expect(asked.find((request) => request.route === "POST /api/host/backup/account")?.body).toEqual({
      invite: "K7QM-3XPD-9TWA-HF2R",
    });
    expect(screen.getByLabelText("Your backup’s password").textContent).toBe(SHOWN_ONCE);
    expect(screen.getByText(/only time it’s shown/)).toBeTruthy();
    const done = screen.getByRole("button", { name: "Done" }) as HTMLButtonElement;
    expect(done.disabled).toBe(true);

    fireEvent.click(screen.getByLabelText("I’ve saved it somewhere other than this Mac"));
    expect(done.disabled).toBe(false);
    fireEvent.click(done);

    expect(screen.queryByText(SHOWN_ONCE)).toBeNull();
    expect(screen.getByText(/Not backed up yet/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Back up now" })).toBeTruthy();
  });

  it("keeps the password through Settings being closed mid-join, and asks before the page is left", async () => {
    let joined = false;
    let answer!: (response: Response) => void;
    host({
      "GET /api/host/backup/account": () => json(joined ? { ...ready, storage: "setting_up", step: "bucket" } : notJoined),
      "GET /api/host/backup": () => json(never),
    });
    const fetch = globalThis.fetch;
    vi.stubGlobal("fetch", (url: string, init?: RequestInit) =>
      init?.method === "POST"
        ? new Promise<Response>((resolve) => (answer = resolve))
        : fetch(url, init));
    const first = await show();
    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "K7QM-3XPD-9TWA-HF2R" } });
    fireEvent.click(screen.getByRole("button", { name: "Turn on backup" }));

    // Settings closed before the answer came.
    first.unmount();
    joined = true;
    await act(async () => {
      answer(json({ password: SHOWN_ONCE, kit: null, account: { ...ready, storage: "setting_up", step: "bucket" } }, 201));
    });

    const second = await show();
    expect(screen.getByLabelText("Your backup’s password").textContent).toBe(SHOWN_ONCE);
    const leaving = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(leaving);
    expect(leaving.defaultPrevented).toBe(true);

    // And closed again before Done: still there.
    second.unmount();
    await show();
    fireEvent.click(screen.getByLabelText("I’ve saved it somewhere other than this Mac"));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.queryByText(SHOWN_ONCE)).toBeNull();
    const later = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(later);
    expect(later.defaultPrevented).toBe(false);
  });

  it("says it copied the password only when it did, and otherwise selects it to copy by hand", async () => {
    host({
      "GET /api/host/backup/account": () => json(notJoined),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/account": () => json({ password: SHOWN_ONCE, kit: { password: SHOWN_ONCE, recovery: RECOVERY, household: "h1", madeAt: "2026-10-15T12:00:00Z" }, account: ready }, 201),
    });
    await show();
    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "K7QM-3XPD-9TWA-HF2R" } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Turn on backup" }));
    });

    // Plain HTTP from another computer: no clipboard for a page to write to.
    vi.stubGlobal("navigator", { ...navigator, clipboard: undefined });
    await act(async () => {
      fireEvent.click(screen.getAllByRole("button", { name: "Copy" })[0]);
    });
    expect(screen.queryByRole("button", { name: "Copied" })).toBeNull();
    expect(screen.getByText(/Copying was blocked/)).toBeTruthy();
    expect(window.getSelection()?.toString()).toBe(SHOWN_ONCE);

    const written: string[] = [];
    vi.stubGlobal("navigator", { ...navigator, clipboard: { writeText: async (text: string) => void written.push(text) } });
    await act(async () => {
      fireEvent.click(screen.getAllByRole("button", { name: "Copy" })[0]);
    });
    expect(written).toEqual([SHOWN_ONCE]);
    expect(screen.getByRole("button", { name: "Copied" })).toBeTruthy();
  });

  it("shows the whole recovery kit on joining, and lets it be downloaded", async () => {
    host({
      "GET /api/host/backup/account": () => json(notJoined),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/account": () =>
        json({ password: SHOWN_ONCE, kit: { password: SHOWN_ONCE, recovery: RECOVERY, household: "h1", madeAt: "2026-10-15T12:00:00Z" }, account: ready }, 201),
    });
    const saved: string[] = [];
    vi.stubGlobal("URL", { ...URL, createObjectURL: (blob: Blob) => (void blob.text().then((text) => saved.push(text)), "blob:kit"), revokeObjectURL: () => {} });
    await show();
    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "K7QM-3XPD-9TWA-HF2R" } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Turn on backup" }));
    });

    expect(screen.getByLabelText("Your backup’s password").textContent).toBe(SHOWN_ONCE);
    expect(screen.getByLabelText("Your recovery token").textContent).toBe(RECOVERY);
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Download kit" }));
    });
    expect(saved[0]).toContain(`Backup password: ${SHOWN_ONCE}`);
    expect(saved[0]).toContain(`Recovery token:  ${RECOVERY}`);
    expect(saved[0]).toContain("Use your recovery kit");
  });

  it("says when there's no recovery kit yet, and makes one, asking first before replacing one", async () => {
    let account: BackupAccount = { ...ready, recoveryKitMadeAt: null };
    const asked = host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "POST /api/host/backup/kit": () => {
        account = { ...ready, recoveryKitMadeAt: "2026-10-18T12:00:00Z" };
        return json({ kit: { password: SHOWN_ONCE, recovery: RECOVERY, household: "h1", madeAt: "2026-10-18T12:00:00Z" }, account }, 201);
      },
    });
    await show();

    expect(screen.getByText(/Not made yet/)).toBeTruthy();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Make recovery kit" }));
    });
    expect(screen.getByLabelText("Your recovery token").textContent).toBe(RECOVERY);
    fireEvent.click(screen.getByLabelText("I’ve saved it somewhere other than this Mac"));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.getByText(/^Made /)).toBeTruthy();

    // Another replaces it, so that's asked about first, and nothing happens if the answer is no.
    vi.stubGlobal("confirm", () => false);
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Make a new kit" }));
    });
    expect(asked.filter((request) => request.route === "POST /api/host/backup/kit")).toHaveLength(1);
  });

  it("takes a lost Uncloud's place with its kit, then waits to be resumed before backing up", async () => {
    let account: BackupAccount = notJoined;
    const asked = host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: account.joined }),
      "POST /api/host/backup/recover": () => {
        account = { ...ready, paused: true };
        return json({ account }, 201);
      },
      "POST /api/host/backup/resume": () => {
        account = { ...ready, paused: false };
        return json(account);
      },
    });
    await show();

    fireEvent.click(screen.getByRole("button", { name: "Use your recovery kit" }));
    fireEvent.change(screen.getByLabelText("Recovery token"), { target: { value: ` ${RECOVERY} ` } });
    fireEvent.change(screen.getByLabelText("Backup password"), { target: { value: SHOWN_ONCE } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Open the backup" }));
    });

    expect(asked.find((request) => request.route === "POST /api/host/backup/recover")?.body).toEqual({ recovery: RECOVERY, password: SHOWN_ONCE });
    expect(screen.getByText(/isn’t adding to it yet/)).toBeTruthy();
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(true);

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Resume backups" }));
    });
    expect(screen.queryByText(/isn’t adding to it yet/)).toBeNull();
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(false);
  });

  it("rebuilds a recovered Uncloud from the newest backup, follows it, and starts again at signing in", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const startOver = vi.spyOn(page, "startOver").mockImplementation(() => {});
    let rebuild: BackupRebuild = notRebuilt;
    let answering = true;
    const asked = host({
      "GET /api/host/backup/account": () => json({ ...ready, paused: true }),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "GET /api/host/backup/snapshots": () => json(twoKept),
      "GET /api/host/backup/rebuild": () => (answering ? json(rebuild) : json({ detail: "Sign in." }, 401)),
      "POST /api/host/backup/rebuild": () => {
        rebuild = { ...notRebuilt, running: true, stage: "restoring", snapshotTime: "2026-10-17T09:00:00Z", bytes: 2 * 1024 ** 3, bytesRestored: 0 };
        return json(rebuild, 202);
      },
    });
    await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore everything" }));
    });

    expect(confirm.mock.calls[0][0]).toMatch(/account you’re signed in with goes/);
    expect(asked.find((request) => request.route === "POST /api/host/backup/rebuild")?.body).toEqual({
      snapshot: "bbbbbbbb22222222",
      confirm: true,
    });
    expect(screen.getByRole("status").textContent).toMatch(/of 2 GB done/);
    // Nothing else can be done to the backup while this Uncloud is being restored from it.
    expect(screen.queryByRole("button", { name: "Resume backups" })).toBeNull();

    rebuild = { ...rebuild, stage: "restarting", bytesRestored: rebuild.bytes };
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2000);
    });
    expect(screen.getByRole("status").textContent).toMatch(/Uncloud is restarting; then sign in with your old account/);
    expect(startOver).not.toHaveBeenCalled();

    // Started again as the host in the backup, which doesn't know this session.
    answering = false;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2000);
    });
    expect(startOver).toHaveBeenCalled();
  });

  it("says when Uncloud hasn't started again by itself after a rebuild, and why one stopped short", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.spyOn(window, "confirm").mockReturnValue(true);
    let rebuild: BackupRebuild = { ...notRebuilt, running: true, stage: "restoring", bytes: 2 * 1024 ** 3, bytesRestored: 1024 ** 3 };
    let answering = true;
    host({
      "GET /api/host/backup/account": () => json({ ...ready, paused: true }),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "GET /api/host/backup/snapshots": () => json(twoKept),
      "GET /api/host/backup/rebuild": () => (answering ? json(rebuild) : json({ detail: "Gone." }, 502)),
    });
    await show();
    expect(screen.getByRole("status").textContent).toMatch(/1 GB of 2 GB done/);

    // Out of reach while it's restoring: the rebuild goes on all the same, and nobody is told to quit.
    answering = false;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(94_000);
    });
    expect(screen.getByRole("status").textContent).toMatch(/1 GB of 2 GB done/);

    // Then about to start again, and quiet a minute and a half on.
    rebuild = { ...rebuild, stage: "restarting" };
    answering = true;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2000);
    });
    expect(screen.getByRole("status").textContent).toMatch(/Uncloud is restarting/);
    answering = false;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(94_000);
    });
    expect(screen.getByRole("status").textContent).toMatch(/Quit Uncloud and open it again/);

    // Heard from again, so it isn't said to be stuck any more.
    answering = true;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2000);
    });
    expect(screen.getByRole("status").textContent).not.toMatch(/Quit Uncloud/);

    rebuild = { ...notRebuilt, message: "There isn’t room for everything in the backup." };
    answering = true;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2000);
    });
    expect(screen.getByRole("alert").textContent).toMatch(/didn’t finish. There isn’t room/);
    expect((screen.getByRole("button", { name: "Restore everything" }) as HTMLButtonElement).disabled).toBe(false);
  });

  it("says an Uncloud was rebuilt, from which backup, and that computers pair again", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "GET /api/host/backup/rebuild": () =>
        json({ ...notRebuilt, rebuiltAt: "2026-10-18T10:00:00Z", rebuiltFrom: "2026-10-17T09:00:00Z" }),
    });
    await show();

    expect(screen.getByText(/Restored .* from the backup of /)).toBeTruthy();
    expect(screen.getByText(/synced with the old Uncloud need to be connected again/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Restore everything" })).toBeNull();
  });

  it("keeps a rebuild going when the first look at it comes back after it was started", async () => {
    vi.spyOn(window, "confirm").mockReturnValue(true);
    let release!: (response: Response) => void;
    host({
      "GET /api/host/backup/account": () => json({ ...ready, paused: true }),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "GET /api/host/backup/snapshots": () => json(twoKept),
      "POST /api/host/backup/rebuild": () =>
        json({ ...notRebuilt, running: true, stage: "restoring", snapshotTime: "2026-10-17T09:00:00Z", bytes: 2 * 1024 ** 3, bytesRestored: 0 }, 202),
    });
    const fetch = globalThis.fetch;
    vi.stubGlobal("fetch", (url: string, init?: RequestInit) => {
      if (`${init?.method ?? "GET"} ${url}` === "GET /api/host/backup/rebuild")
        return new Promise<Response>((resolve) => (release = resolve));
      return fetch(url, init);
    });
    await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Restore everything" }));
    });
    expect(screen.getByRole("status").textContent).toMatch(/of 2 GB done/);

    await act(async () => {
      release(json(notRebuilt));
    });
    expect(screen.getByRole("status").textContent).toMatch(/of 2 GB done/);
    // Nothing else can be done to the backup while this Uncloud is being restored from it.
    expect(screen.queryByRole("button", { name: "Resume backups" })).toBeNull();
  });

  it("says why a recovery kit wasn't taken, and keeps what was typed but the password", async () => {
    host({
      "GET /api/host/backup/account": () => json(notJoined),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/recover": () =>
        json({ detail: "That password doesn’t open this household’s backup. Check it against the recovery kit, then try again." }, 400),
    });
    await show();

    fireEvent.click(screen.getByRole("button", { name: "Use your recovery kit" }));
    fireEvent.change(screen.getByLabelText("Recovery token"), { target: { value: RECOVERY } });
    fireEvent.change(screen.getByLabelText("Backup password"), { target: { value: "not it" } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Open the backup" }));
    });

    expect(screen.getByRole("alert").textContent).toMatch(/doesn’t open this household’s backup/);
    expect((screen.getByLabelText("Recovery token") as HTMLInputElement).value).toBe(RECOVERY);
  });

  it("tells the page when backups come to be set up, once, and not when they already were", async () => {
    let joined = false;
    host({
      "GET /api/host/backup/account": () => json(joined ? ready : notJoined),
      "GET /api/host/backup": () => json({ ...never, configured: joined }),
      "POST /api/host/backup/account": () => {
        joined = true;
        return json({ password: SHOWN_ONCE, account: ready }, 201);
      },
    });
    const changed = vi.fn();
    await act(async () => {
      render(<HostBackup onChanged={changed} />);
    });
    expect(changed).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "K7QM-3XPD-9TWA-HF2R" } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Turn on backup" }));
    });
    expect(changed).toHaveBeenCalledTimes(1);

    const already = vi.fn();
    await act(async () => {
      render(<HostBackup onChanged={already} />);
    });
    expect(already).not.toHaveBeenCalled();
  });

  it("says why an invite wasn't taken, in the host's words, and stays ready to try another", async () => {
    host({
      "GET /api/host/backup/account": () => json(notJoined),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/account": () =>
        json({ detail: "That invite code isn't one Uncloud Backup knows, or it has been used, or it has expired." }, 400),
    });
    await show();

    fireEvent.click(screen.getByRole("button", { name: "Enter your code" }));
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "AAAA-AAAA-AAAA-AAAA" } });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Turn on backup" }));
    });

    expect(screen.getByRole("alert").textContent).toMatch(/isn't one Uncloud Backup knows/);
    expect(screen.getByLabelText("Code")).toBeTruthy();
    expect(screen.queryByText(/password/)).toBeNull();
  });

  it("follows the household's storage being set up until it's ready", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    let account: BackupAccount = { ...ready, storage: "setting_up", step: "bucket", bucket: null };
    host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: account.storage === "ready" }),
    });
    await show();

    expect(screen.getByRole("status").textContent).toMatch(/Getting backup storage ready: making somewhere to keep the backup/);
    expect(screen.queryByRole("button", { name: "Back up now" })).toBeNull();

    account = ready;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000);
    });

    expect(screen.getByText(/Not backed up yet/)).toBeTruthy();
  });

  it("says when setting the storage up keeps failing, without asking anything of anybody", async () => {
    host({
      "GET /api/host/backup/account": () => json({ ...ready, storage: "failing", step: "storage", bucket: null }),
      "GET /api/host/backup": () => json(never),
    });
    await show();

    expect(screen.getByText(/having trouble getting ready \(giving it storage\)/)).toBeTruthy();
  });

  it("says how the last backup went, and starts one when asked", async () => {
    const asked = host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () =>
        json({
          ...never, configured: true, lastOutcome: "Succeeded", lastStarted: "2026-10-15T09:00:00Z",
          lastFinished: "2026-10-15T09:30:00Z", lastSucceeded: "2026-10-15T09:30:00Z", totalFiles: 1234,
          totalBytes: 5 * 1024 ** 3, bytesAdded: 3 * 1024 ** 2,
        }),
      "POST /api/host/backup": () => json({ ...never, configured: true, running: true }, 202),
    });
    await show();

    expect(screen.getByText("1,234 files, 5 GB · 3 MB new")).toBeTruthy();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Back up now" }));
    });

    expect(asked.some((request) => request.route === "POST /api/host/backup")).toBe(true);
    expect(screen.getByRole("status").textContent).toMatch(/Backing up now/);
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("says when a backup worked but older ones couldn't be tidied away", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () =>
        json({
          ...never, configured: true, lastOutcome: "Succeeded", lastFinished: "2026-10-15T09:30:00Z",
          lastSucceeded: "2026-10-15T09:30:00Z",
          message: "Older backups weren't tidied away: Uncloud couldn't tidy older backups: repository is locked",
        }),
    });
    await show();

    expect(screen.getByText(/Older backups weren't tidied away/)).toBeTruthy();
  });

  it("says a backup that didn't work didn't, with why, and when the last good one was", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () =>
        json({
          ...never, configured: true, lastOutcome: "Refused", lastFinished: "2026-10-15T09:30:00Z",
          lastSucceeded: "2026-10-14T09:30:00Z",
          message: "The backup storage refused to let Uncloud back up. It may be full, or this Uncloud's key may no longer work.",
        }),
    });
    await show();

    expect(screen.getByText(/ · didn’t work$/)).toBeTruthy();
    expect(screen.getByText(/The backup storage refused .* The last one that worked was/)).toBeTruthy();
  });

  const backedUp: BackupStatus = {
    ...never, configured: true, lastOutcome: "Succeeded", lastFinished: "2026-10-15T23:14:00Z",
    lastSucceeded: "2026-10-15T23:14:00Z", totalFiles: 364, totalBytes: 571_000_000, bytesAdded: 505_000_000,
  };
  const unchecked: BackupCheck = {
    running: false, started: null, finished: null, passed: null, message: null, snapshot: null, snapshotTime: null,
    filesInBackup: null, bytesInBackup: null, files: null, bytes: null, sampled: false, matched: null,
    changedSince: null, goneSince: null, mismatched: null, missing: null, hostKeyMatched: null,
  };
  const checked: BackupCheck = {
    ...unchecked, started: "2026-10-16T09:00:00Z", finished: "2026-10-16T09:02:00Z", passed: true,
    snapshot: "4fa2b9c1", snapshotTime: "2026-10-15T23:14:00Z", filesInBackup: 364, bytesInBackup: 571_000_000,
    files: 364, bytes: 571_000_000, matched: 364, changedSince: 0, goneSince: 0, mismatched: 0, missing: 0,
    hostKeyMatched: true,
  };

  it("says how the last check went, and which backups are kept", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () => json(backedUp),
      "GET /api/host/backup/check": () => json(checked),
      "GET /api/host/backup/snapshots": () =>
        json({ snapshots: [{ id: "a1", time: "2026-10-14T23:14:00Z" }, { id: "4fa2b9c1", time: "2026-10-15T23:14:00Z" }] }),
    });
    await show();

    expect(screen.getByText(/ · All 364 files restored and matched \(544\.5 MB\)$/)).toBeTruthy();
    expect(screen.getByText(/^From the backup of .*\. This Uncloud’s key matched too\.$/)).toBeTruthy();
    expect(screen.getByText(/2 backups kept, back to/)).toBeTruthy();
  });

  it("says a sample was checked, and that files changed or gone since aren't a fault", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () => json(backedUp),
      "GET /api/host/backup/check": () =>
        json({ ...checked, sampled: true, filesInBackup: 50_000, files: 2_000, matched: 1_996, changedSince: 3, goneSince: 1 }),
    });
    await show();

    expect(screen.getByText(/2,000 of 50,000 files, chosen at random, restored and matched/)).toBeTruthy();
    expect(screen.getByText(/3 files changed and 1 file removed here since then, so not compared\./)).toBeTruthy();
  });

  it("says when files came back wrong, without saying which", async () => {
    host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () => json(backedUp),
      "GET /api/host/backup/check": () => json({ ...checked, passed: false, matched: 362, mismatched: 1, missing: 1 }),
    });
    await show();

    expect(screen.getByText(/1 file came back different from what’s here, and 1 file didn’t come back at all\. Uncloud’s log says which\./)).toBeTruthy();
  });

  it("checks the backup when asked", async () => {
    const asked = host({
      "GET /api/host/backup/account": () => json(ready),
      "GET /api/host/backup": () => json(backedUp),
      "GET /api/host/backup/check": () => json(unchecked),
      "POST /api/host/backup/check": () => json({ ...unchecked, running: true }, 202),
    });
    await show();

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Check now" }));
    });

    expect(asked.some((request) => request.route === "POST /api/host/backup/check")).toBe(true);
    expect(screen.getByText("Checking now")).toBeTruthy();
    expect(screen.getByText(/Restoring the latest backup to a temporary folder.*Nothing here changes\./)).toBeTruthy();
    expect((screen.getByRole("button", { name: "Check now" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("isn't there when the host can't be asked", async () => {
    host({});
    const view = await show();

    expect(view.container.innerHTML).toBe("");
  });
});

describe("paying for backup", () => {
  const GB = 1024 ** 3;
  const PAY = "https://checkout.stripe.test/pay";
  const waiting: BackupAccount = {
    ...notJoined, checkout: { url: PAY, tb: 2, billed: "month", startedAt: "2026-12-27T12:00:00Z" },
  };
  const plan: BackupPlan = {
    tb: 1, billed: "year", state: "active", renewsAt: "2027-12-27T18:00:00Z", endsAt: null, keptUntil: null, payBy: null,
    usedBytes: 612 * GB, full: false,
  };
  const tab = () => {
    const opened = { opener: {}, location: { href: "" }, close: vi.fn() };
    vi.spyOn(window, "open").mockReturnValue(opened as unknown as Window);
    return opened;
  };
  const planned = (changes: Partial<BackupPlan>) => {
    const account = { ...ready, plan: { ...plan, ...changes } };
    return host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "POST /api/host/backup/plan": () => json(account),
      "POST /api/host/backup/plan/portal": () => json({ url: "https://billing.stripe.test/plan" }),
    });
  };

  it("suggests a size that fits, and opens payment for the one chosen in another tab", async () => {
    let account = notJoined;
    const asked = host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json(never),
      "GET /api/host/storage": () => json({ uncloudBytes: 1000 * GB, added: { usedBytes: 100 * GB } }),
      "POST /api/host/backup/checkout": () => {
        account = waiting;
        return json({ url: PAY, account }, 201);
      },
      "POST /api/host/backup/checkout/check": () => json({ state: "open", justJoined: false, account }),
      "DELETE /api/host/backup/checkout": () => {
        account = notJoined;
        return json(account);
      },
    });
    const opened = tab();
    await show();

    expect(screen.getByText(/so 2 TB is enough/)).toBeTruthy();
    expect((screen.getByLabelText(/^2 TB/) as HTMLInputElement).checked).toBe(true);
    expect(screen.getByText("$109 a year")).toBeTruthy();
    fireEvent.click(screen.getByLabelText("Monthly"));
    fireEvent.click(screen.getByLabelText(/^3 TB/));
    expect(screen.getByText("$17 a month")).toBeTruthy();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Continue to payment" }));
    });

    expect(asked.find((request) => request.route === "POST /api/host/backup/checkout")?.body).toEqual({ tb: 3, billed: "month" });
    expect(opened.location.href).toBe(PAY);
    expect(screen.getByText("Waiting for your payment")).toBeTruthy();
    expect(screen.getByRole("link", { name: "Open payment again" }).getAttribute("href")).toBe(PAY);

    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    });
    expect(screen.getByRole("button", { name: "Continue to payment" })).toBeTruthy();
  });

  it("closes the tab and says why when payment can't be started", async () => {
    host({
      "GET /api/host/backup/account": () => json(notJoined),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/checkout": () => json({ detail: "Checkout isn’t available." }, 409),
    });
    const opened = tab();
    await show();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Continue to payment" }));
    });
    expect(opened.close).toHaveBeenCalled();
    expect(screen.getByRole("alert").textContent).toBe("Checkout isn’t available.");
  });

  it("shows the recovery kit once it's paid, even if Settings was closed and opened meanwhile", async () => {
    let account = waiting;
    let answer!: (response: Response) => void;
    const asked = host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: account.joined }),
      "POST /api/host/backup/kit": () =>
        json({ kit: { password: SHOWN_ONCE, recovery: RECOVERY, household: "h1", madeAt: "2026-12-27T12:01:00Z" }, account: ready }, 201),
    });
    const others = globalThis.fetch;
    vi.stubGlobal("fetch", (url: string, init?: RequestInit) =>
      url.endsWith("/checkout/check") ? new Promise<Response>((resolve) => (answer = resolve)) : others(url, init));
    const first = await show();
    expect(screen.getByText("Waiting for your payment")).toBeTruthy();
    first.unmount();

    account = { ...ready, recoveryKitMadeAt: null };
    await show();
    await act(async () => {
      answer(json({ state: "paid", justJoined: true, account }));
    });

    expect(screen.getByLabelText("Your backup’s password").textContent).toBe(SHOWN_ONCE);
    expect(asked.filter((request) => request.route === "POST /api/host/backup/kit")).toHaveLength(1);
  });

  it("leaves the kit alone when some other window was the one that joined", async () => {
    let account = waiting;
    const asked = host({
      "GET /api/host/backup/account": () => json(account),
      "GET /api/host/backup": () => json({ ...never, configured: account.joined }),
      "POST /api/host/backup/checkout/check": () => {
        account = ready;
        return json({ state: "paid", justJoined: false, account });
      },
    });
    await show();
    expect(screen.getByText("Recovery kit")).toBeTruthy();
    expect(asked.some((request) => request.route === "POST /api/host/backup/kit")).toBe(false);
  });

  it.each([
    ["expired", /nothing was charged/],
    ["failed", /didn’t go through/],
  ])("clears a %s checkout after the bank payment was processing", async (terminal, message) => {
    let state = "processing";
    const account = () => state === terminal ? notJoined : waiting;
    host({
      "GET /api/host/backup/account": () => json(account()),
      "GET /api/host/backup": () => json(never),
      "POST /api/host/backup/checkout/check": () =>
        json({ state, justJoined: false, account: account() }),
    });
    await show();
    expect(screen.getByText("Your payment is on its way")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Cancel" })).toBeNull();

    state = terminal;
    await act(async () => {
      window.dispatchEvent(new Event("focus"));
    });
    expect(screen.getByRole("alert").textContent).toMatch(message);
    expect(screen.getByRole("button", { name: "Continue to payment" })).toBeTruthy();
  });

  it("shows the plan, how much is used and when it renews, and opens Stripe's page for it", async () => {
    const asked = planned({});
    const opened = tab();
    await show();
    expect(screen.getByText("1 TB, $49 a year")).toBeTruthy();
    expect(screen.getByText("612 GB used. Renews December 27, 2027.")).toBeTruthy();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Manage plan" }));
    });
    expect(opened.location.href).toBe("https://billing.stripe.test/plan");
    expect(asked.find((request) => request.route.endsWith("/portal"))?.body).toEqual({});
  });

  it.each([
    [{ full: true }, "Your backup is full", "Add storage", "size", true],
    [{ state: "past_due", payBy: "2027-01-10T18:00:00Z" }, "Update your card by January 10, 2027 to keep backing up.", "Update card", "card", false],
    [{ state: "unpaid" }, "Your payment didn’t go through", "Update card", "card", true],
    [{ state: "canceling", endsAt: "2027-12-27T18:00:00Z", keptUntil: "2028-01-26T18:00:00Z" }, "Backup stops December 27, 2027", "Keep my plan", undefined, false],
  ] as [Partial<BackupPlan>, string, string, string | undefined, boolean][])("says what a plan needs: %j", async (changes, said, action, open, held) => {
    const asked = planned(changes);
    tab();
    await show();
    expect(screen.getByText(said)).toBeTruthy();
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(held);
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: action }));
    });
    expect(asked.find((request) => request.route.endsWith("/portal"))?.body).toEqual(open ? { open } : {});
  });

  it("points a full backup of the largest size to us", async () => {
    planned({ tb: 5, full: true });
    await show();
    expect(screen.getByRole("link", { name: "Contact us" }).getAttribute("href")).toMatch(/^mailto:hello@uncloud\.life/);
  });

  it("offers the plans again once one has ended, with what's kept still there to restore", async () => {
    planned({ state: "ended", renewsAt: null, endsAt: "2027-12-27T18:00:00Z", keptUntil: "2028-01-26T18:00:00Z" });
    await show();
    expect(screen.getByText("Backup has stopped")).toBeTruthy();
    expect(screen.getByText(/You can restore until January 26, 2028/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Continue to payment" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Manage plan" })).toBeNull();
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("shows no plan to a household that joined with an invite", async () => {
    host({
      "GET /api/host/backup/account": () => json({ ...ready, plan: null }),
      "GET /api/host/backup": () => json({ ...never, configured: true }),
      "POST /api/host/backup/plan": () => json({ ...ready, plan: null }),
    });
    await show();
    expect(screen.queryByText("Plan")).toBeNull();
    expect((screen.getByRole("button", { name: "Back up now" }) as HTMLButtonElement).disabled).toBe(false);
  });
});
