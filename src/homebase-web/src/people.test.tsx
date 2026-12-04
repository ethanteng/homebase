import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
import UsersPanel from "./UsersPanel";
import type { ManagedUser, PersonVault, User } from "./api";

/**
 * Passwords under People: turning it on for somebody with the address they'll use, off again with
 * their vault kept, deleting a vault only once it's off and only when asked twice, and deleting a
 * person asking about their vault on its own. Mail under People: on and off, asking first only when
 * there are accounts to stop. What the server answers is stood in for.
 */

let users: ManagedUser[];
let vaultOn: boolean;
let sent: { method: string; path: string; body?: unknown }[] = [];

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const me: User = { id: "owner", username: "owner", displayName: "Ethan", isAdmin: true } as User;

function person(id: string, vault: PersonVault | null, fields: Partial<ManagedUser> = {}): ManagedUser {
  return {
    id,
    username: id,
    displayName: id[0].toUpperCase() + id.slice(1),
    isAdmin: false,
    createdAt: "2026-11-01T00:00:00Z",
    disabledAt: null,
    usedBytes: 0,
    vault,
    mail: { on: false, accounts: 0 },
    ...fields,
  } as ManagedUser;
}

beforeEach(() => {
  vaultOn = true;
  sent = [];
  users = [person("owner", null, { isAdmin: true, displayName: "Ethan" }), person("bo", null)];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    if (method !== "GET") sent.push({ method, path, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    if (path === "/vault") return Promise.resolve(json({ on: vaultOn }));
    const bo = users.find((user) => user.id === "bo")!;
    if (method === "PUT" && path === "/users/bo/vault") {
      const body = JSON.parse(String(init!.body)) as { on: boolean; email?: string };
      bo.vault = body.on
        ? { email: body.email?.toLowerCase() ?? bo.vault!.email, off: false, registered: false, enabled: true }
        : { ...bo.vault!, off: true, enabled: false };
    }
    if (method === "DELETE" && path === "/users/bo/vault") bo.vault = null;
    if (method === "PUT" && path === "/users/bo/mail")
      bo.mail = { ...bo.mail, on: (JSON.parse(String(init!.body)) as { on: boolean }).on };
    if (method === "DELETE" && (path === "/users/bo" || path.startsWith("/users/bo?"))) {
      users = users.filter((user) => user.id !== "bo");
      return Promise.resolve(json({ deleted: true, filesRemainAt: null }));
    }
    return Promise.resolve(json(path === "/users" ? users : {}));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function show() {
  await act(async () => {
    render(<UsersPanel me={me} />);
  });
}

async function click(element: HTMLElement) {
  await act(async () => {
    element.click();
  });
}

describe("Passwords under People", () => {
  it("isn't there while the vault is off", async () => {
    vaultOn = false;
    await show();
    expect(screen.queryByRole("columnheader", { name: "Passwords" })).not.toBeInTheDocument();
  });

  it("turns Passwords on for somebody with the address they'll use", async () => {
    await show();
    expect(screen.getByRole("columnheader", { name: "Passwords" })).toBeInTheDocument();
    vi.spyOn(window, "prompt").mockReturnValue(" Bo@Example.com ");
    await click(screen.getByRole("button", { name: "Turn on Passwords for Bo" }));

    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: true, email: "Bo@Example.com" } }]);
    expect(screen.getByText("bo@example.com")).toBeInTheDocument();
    expect(screen.getByText("Invited")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Bo can make their vault now, with bo@example.com.");
  });

  it("turns it off keeping their vault, which is deleted only when asked twice", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    expect(screen.queryByRole("button", { name: "Delete Bo’s vault" })).not.toBeInTheDocument();

    const asked = vi.spyOn(window, "confirm").mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Turn off Passwords for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: false } }]);
    expect(screen.getByText("Off · vault kept")).toBeInTheDocument();

    asked.mockReset();
    asked.mockReturnValueOnce(true).mockReturnValueOnce(false);
    await click(screen.getByRole("button", { name: "Delete Bo’s vault" }));
    expect(asked).toHaveBeenCalledTimes(2);
    expect(sent).toHaveLength(1);

    asked.mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Delete Bo’s vault" }));
    expect(sent.at(-1)).toEqual({ method: "DELETE", path: "/users/bo/vault", body: undefined });
    expect(screen.getByRole("button", { name: "Turn on Passwords for Bo" })).toBeInTheDocument();
  });

  it("turns it on again with their vault as it was", async () => {
    users[1].vault = { email: "bo@example.com", off: true, registered: true, enabled: false };
    await show();
    await click(screen.getByRole("button", { name: "Turn on" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: true } }]);
  });

  it("asks separately whether a person's vault goes with them", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    // Yes to deleting Bo, no to their vault: it stays, turned off.
    vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    await click(screen.getByRole("button", { name: "Delete Bo" }));
    expect(sent).toEqual([{ method: "DELETE", path: "/users/bo", body: undefined }]);
  });

  it("deletes a person's vault with them when told to", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Delete Bo" }));
    expect(sent).toEqual([{ method: "DELETE", path: "/users/bo?vault=delete", body: undefined }]);
  });
});

describe("Mail under People", () => {
  it("is there for everybody, off until it's turned on", async () => {
    await show();
    expect(screen.getByRole("columnheader", { name: "Mail" })).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Turn on Mail for Bo" }));

    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: true } }]);
    expect(screen.getByRole("button", { name: "Turn off Mail for Bo" })).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Mail is on for Bo.");
  });

  it("asks before turning it off for somebody with accounts, and keeps them", async () => {
    users[1].mail = { on: true, accounts: 2 };
    await show();
    expect(screen.getByText("On · 2 accounts")).toBeInTheDocument();

    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await click(screen.getByRole("button", { name: "Turn off Mail for Bo" }));
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sent).toEqual([]);

    asked.mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Turn off Mail for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: false } }]);
    expect(screen.getByText("Off · 2 accounts kept")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Their accounts and what’s copied are kept.");
  });

  it("turns it off without asking for somebody with no accounts", async () => {
    users[1].mail = { on: true, accounts: 0 };
    await show();
    const asked = vi.spyOn(window, "confirm");
    await click(screen.getByRole("button", { name: "Turn off Mail for Bo" }));
    expect(asked).not.toHaveBeenCalled();
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: false } }]);
  });

  it("does not say a blocked person’s accounts are copying", async () => {
    users[1].disabledAt = "2026-12-01T00:00:00Z";
    users[1].mail = { on: false, accounts: 2 };
    await show();
    await click(screen.getByRole("button", { name: "Turn on Mail for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: true } }]);
    expect(screen.getByRole("status")).toHaveTextContent("Copying starts when they can sign in.");
    expect(screen.getByText("Can’t sign in · 2 accounts")).toBeInTheDocument();
  });
});
