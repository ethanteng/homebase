import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import UsersPanel from "./UsersPanel";
import type { ManagedUser, PersonVault, User } from "./api";

/**
 * People: a short list of who's here and how things stand, and each person's details beside it,
 * opened from their row, where things are changed. Passwords: turning it on for somebody with the
 * address they'll use, off again with their vault kept, deleting a vault only once it's off and only
 * when asked twice, and deleting a person asking about their vault on its own. Mail: on and off,
 * asking first only when there are accounts to stop. What the server answers is stood in for.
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
    if (method === "PUT" && path === "/users/bo/calendar")
      bo.calendar = { ...bo.calendar!, on: (JSON.parse(String(init!.body)) as { on: boolean }).on };
    if (method === "PUT" && path === "/users/bo/chat")
      bo.chat = { on: (JSON.parse(String(init!.body)) as { on: boolean }).on };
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

/** Somebody's details, opened from their row in the list. */
async function details(name: string) {
  await click(screen.getByRole("button", { name: new RegExp(`^${name} @`) }));
  return within(screen.getByRole("dialog", { name: new RegExp(`^${name}`) }));
}

describe("The list of people", () => {
  it("says how things stand for each, and opens somebody's details from their row", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: false, enabled: true };
    users[1].mail = { on: true, accounts: 2 };
    await show();
    const row = screen.getByRole("button", { name: /^Bo @bo/ }).closest("tr")!;
    expect(within(row).getByText("Member")).toBeInTheDocument();
    expect(within(row).getByText("Invited")).toBeInTheDocument();
    expect(within(row).getByText("On")).toBeInTheDocument();
    // Never turned on is a dash, said apart from Off.
    const ethan = screen.getByRole("button", { name: /^Ethan/ }).closest("tr")!;
    expect(within(ethan).getAllByText("Not set up")).toHaveLength(2);
    // Nothing to change in the list itself.
    expect(within(row).queryByRole("combobox")).not.toBeInTheDocument();
    expect(within(row).queryByRole("switch")).not.toBeInTheDocument();

    await act(async () => {
      fireEvent.click(within(row).getByText("Invited"));
    });
    const sheet = within(screen.getByRole("dialog", { name: /^Bo/ }));
    expect(sheet.getByRole("combobox", { name: "Role for Bo" })).toHaveValue("member");
    expect(sheet.getByRole("switch", { name: "Mail for Bo" })).toHaveAttribute("aria-checked", "true");
    expect(sheet.getByRole("button", { name: "Block sign-in" })).toBeInTheDocument();

    await click(sheet.getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("dialog", { name: /^Bo/ })).not.toBeInTheDocument();
  });

  it("changes somebody's role from their details", async () => {
    await show();
    const sheet = await details("Bo");
    await act(async () => {
      fireEvent.change(sheet.getByRole("combobox", { name: "Role for Bo" }), { target: { value: "admin" } });
    });
    expect(sent).toEqual([{ method: "PATCH", path: "/users/bo", body: { isAdmin: true } }]);
  });
});

describe("Passwords under People", () => {
  it("isn't there while the vault is off", async () => {
    vaultOn = false;
    await show();
    expect(screen.queryByRole("columnheader", { name: "Passwords" })).not.toBeInTheDocument();
    const sheet = await details("Bo");
    expect(sheet.queryByRole("switch", { name: "Passwords for Bo" })).not.toBeInTheDocument();
  });

  it("turns Passwords on for somebody with the address they'll use", async () => {
    await show();
    expect(screen.getByRole("columnheader", { name: "Passwords" })).toBeInTheDocument();
    const sheet = await details("Bo");
    vi.spyOn(window, "prompt").mockReturnValue(" Bo@Example.com ");
    await click(sheet.getByRole("switch", { name: "Passwords for Bo" }));

    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: true, email: "Bo@Example.com" } }]);
    expect(sheet.getByText("bo@example.com")).toBeInTheDocument();
    expect(sheet.getByText("Invited")).toBeInTheDocument();
    expect(sheet.getByRole("switch", { name: "Passwords for Bo" })).toHaveAttribute("aria-checked", "true");
    expect(screen.getByRole("status")).toHaveTextContent("Bo can create their vault now, using bo@example.com.");
  });

  it("turns it off keeping their vault, which is deleted only when asked twice", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    const sheet = await details("Bo");
    expect(sheet.queryByRole("button", { name: "Delete Bo’s vault" })).not.toBeInTheDocument();

    const asked = vi.spyOn(window, "confirm").mockReturnValue(true);
    await click(sheet.getByRole("switch", { name: "Passwords for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: false } }]);
    expect(sheet.getByText("Off · vault kept")).toBeInTheDocument();
    expect(sheet.getByRole("switch", { name: "Passwords for Bo" })).toHaveAttribute("aria-checked", "false");

    asked.mockReset();
    asked.mockReturnValueOnce(true).mockReturnValueOnce(false);
    await click(sheet.getByRole("button", { name: "Delete Bo’s vault" }));
    expect(asked).toHaveBeenCalledTimes(2);
    expect(sent).toHaveLength(1);

    asked.mockReturnValue(true);
    await click(sheet.getByRole("button", { name: "Delete Bo’s vault" }));
    expect(sent.at(-1)).toEqual({ method: "DELETE", path: "/users/bo/vault", body: undefined });
    expect(sheet.queryByText("bo@example.com")).not.toBeInTheDocument();
    expect(sheet.getByRole("switch", { name: "Passwords for Bo" })).toHaveAttribute("aria-checked", "false");
  });

  it("turns it on again with their vault as it was", async () => {
    users[1].vault = { email: "bo@example.com", off: true, registered: true, enabled: false };
    await show();
    const sheet = await details("Bo");
    await click(sheet.getByRole("switch", { name: "Passwords for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/vault", body: { on: true } }]);
  });

  it("asks separately whether a person's vault goes with them", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    const sheet = await details("Bo");
    // Yes to deleting Bo, no to their vault: it stays, turned off.
    vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    await click(sheet.getByRole("button", { name: "Delete Bo" }));
    expect(sent).toEqual([{ method: "DELETE", path: "/users/bo", body: undefined }]);
    // Gone, and their details with them.
    expect(screen.queryByRole("dialog", { name: /^Bo/ })).not.toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Account deleted.");
  });

  it("deletes a person's vault with them when told to", async () => {
    users[1].vault = { email: "bo@example.com", off: false, registered: true, enabled: true };
    await show();
    const sheet = await details("Bo");
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await click(sheet.getByRole("button", { name: "Delete Bo" }));
    expect(sent).toEqual([{ method: "DELETE", path: "/users/bo?vault=delete", body: undefined }]);
  });
});

describe("Mail under People", () => {
  it("is there for everybody, off until it's turned on", async () => {
    await show();
    expect(screen.getByRole("columnheader", { name: "Mail" })).toBeInTheDocument();
    const sheet = await details("Bo");
    expect(sheet.getByRole("switch", { name: "Mail for Bo" })).toHaveAttribute("aria-checked", "false");
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));

    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: true } }]);
    expect(sheet.getByRole("switch", { name: "Mail for Bo" })).toHaveAttribute("aria-checked", "true");
    expect(screen.getByRole("status")).toHaveTextContent("Mail is on for Bo.");
  });

  it("asks before turning it off for somebody with accounts, and keeps them", async () => {
    users[1].mail = { on: true, accounts: 2 };
    await show();
    const sheet = await details("Bo");
    expect(sheet.getByText("On · 2 accounts")).toBeInTheDocument();

    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sent).toEqual([]);

    asked.mockReturnValue(true);
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: false } }]);
    expect(sheet.getByText("Off · 2 accounts kept")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Their accounts and mail are kept.");
  });

  it("turns it off without asking for somebody with no accounts", async () => {
    users[1].mail = { on: true, accounts: 0 };
    await show();
    const sheet = await details("Bo");
    const asked = vi.spyOn(window, "confirm");
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    expect(asked).not.toHaveBeenCalled();
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: false } }]);
  });

  it("does not say a blocked person’s accounts are copying", async () => {
    users[1].disabledAt = "2026-12-01T00:00:00Z";
    users[1].mail = { on: false, accounts: 2 };
    await show();
    const sheet = await details("Bo");
    expect(sheet.getByText("Bo can’t sign in. Their files and settings are kept.")).toBeInTheDocument();
    expect(sheet.getByRole("button", { name: "Allow sign-in" })).toBeInTheDocument();
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/mail", body: { on: true } }]);
    expect(screen.getByRole("status")).toHaveTextContent("Copying starts when they can sign in.");
    expect(sheet.getByText("Can’t sign in · 2 accounts")).toBeInTheDocument();
  });
});

describe("Calendar under People", () => {
  it("is off until it's turned on, and kept for somebody it's turned off for", async () => {
    users[0].calendar = { on: false, accounts: 0 };
    users[1].calendar = { on: false, accounts: 0 };
    await show();
    expect(screen.getByRole("columnheader", { name: "Calendar" })).toBeInTheDocument();
    const sheet = await details("Bo");
    const calendar = () => sheet.getByRole("switch", { name: "Calendar for Bo" });
    expect(calendar()).toHaveAttribute("aria-checked", "false");
    await click(calendar());
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/calendar", body: { on: true } }]);
    expect(calendar()).toHaveAttribute("aria-checked", "true");
    expect(screen.getByRole("status")).toHaveTextContent("Calendar is on for Bo.");

    users[1].calendar = { on: true, accounts: 1 };
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    // Read again, as People does after any change.
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    expect(sheet.getByText("On · 1 account")).toBeInTheDocument();
    sent = [];
    await click(calendar());
    expect(asked).toHaveBeenCalledWith(expect.stringContaining("Their accounts are kept"));
    expect(sent).toEqual([]);

    asked.mockReturnValue(true);
    await click(calendar());
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/calendar", body: { on: false } }]);
    expect(sheet.getByText("Off · 1 account kept")).toBeInTheDocument();
  });

  it("says that booking links stop working, for somebody who has them", async () => {
    users[1].calendar = { on: true, accounts: 1, links: false };
    await show();
    const asked = vi.spyOn(window, "confirm").mockReturnValue(false);
    const sheet = await details("Bo");
    const turnOff = () => click(sheet.getByRole("switch", { name: "Calendar for Bo" }));
    const remove = () => click(sheet.getByRole("button", { name: "Delete Bo" }));
    await turnOff();
    await remove();
    expect(asked).toHaveBeenCalledTimes(2);
    for (const [question] of asked.mock.calls) expect(question).not.toContain("booking links");

    users[1].calendar = { on: true, accounts: 1, links: true };
    // Read again, as People does after any change.
    await click(sheet.getByRole("switch", { name: "Mail for Bo" }));
    sent = [];
    await turnOff();
    expect(asked).toHaveBeenLastCalledWith(expect.stringContaining("their booking links will stop working"));
    await remove();
    expect(asked).toHaveBeenLastCalledWith(expect.stringContaining("Their booking links stop working for good."));
    expect(sent).toEqual([]);
  });

  it("warns about booking links even after the last calendar account is disconnected", async () => {
    users[1].calendar = { on: true, accounts: 0, links: true };
    await show();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    const sheet = await details("Bo");
    const toggle = sheet.getByRole("switch", { name: "Calendar for Bo" });

    await click(toggle);
    expect(asked).toHaveBeenCalledWith("Turn Calendar off for Bo? Their booking links will stop working.");
    expect(sent).toEqual([]);

    await click(toggle);
    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/calendar", body: { on: false } }]);
  });

  it("isn't there with a host from before it", async () => {
    await show();
    expect(screen.queryByRole("columnheader", { name: "Calendar" })).toBeNull();
    const sheet = await details("Bo");
    expect(sheet.queryByRole("switch", { name: "Calendar for Bo" })).toBeNull();
  });
});

describe("Chat under People", () => {
  it("is on for everybody until it's turned off, and keeps what they had", async () => {
    users[1].chat = { on: true };
    await show();
    const sheet = await details("Bo");
    expect(sheet.getByRole("switch", { name: "Chat for Bo" })).toHaveAttribute("aria-checked", "true");
    await click(sheet.getByRole("switch", { name: "Chat for Bo" }));

    expect(sent).toEqual([{ method: "PUT", path: "/users/bo/chat", body: { on: false } }]);
    expect(sheet.getByRole("switch", { name: "Chat for Bo" })).toHaveAttribute("aria-checked", "false");
    expect(screen.getByRole("status")).toHaveTextContent("Chat is off for Bo.");
  });

  it("isn't offered by a host that doesn't have Chat", async () => {
    await show();
    const sheet = await details("Bo");
    expect(sheet.queryByRole("switch", { name: "Chat for Bo" })).not.toBeInTheDocument();
  });
});
