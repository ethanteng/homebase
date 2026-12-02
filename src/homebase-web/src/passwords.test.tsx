import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
import Passwords from "./Passwords";
import type { PasswordsPage, PersonVault, User } from "./api";

/**
 * The Passwords page: where Bitwarden's apps reach the vault, the address to sign in with, getting
 * back in after forgetting a master password, bringing passwords in, and for an administrator the
 * household's organization. What the server answers is stood in for.
 */

let page: PasswordsPage;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const member: User = { id: "bo", username: "bo", displayName: "Bo", isAdmin: false } as User;
const admin: User = { id: "owner", username: "owner", displayName: "Ethan", isAdmin: true } as User;
const address = "https://home.tail9f3a.ts.net:8443";

function mine(fields: Partial<PersonVault> = {}): PersonVault {
  return { email: "bo@example.com", off: false, registered: true, enabled: true, ...fields };
}

beforeEach(() => {
  page = {
    on: true,
    running: true,
    detail: null,
    address,
    account: mine(),
    admins: ["Ethan"],
    household: null,
  };
  vi.stubGlobal("fetch", () => Promise.resolve(json(page)));
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function show(me: User, onOpenPeople?: () => void) {
  await act(async () => {
    render(<Passwords me={me} onOpenPeople={onOpenPeople} />);
  });
}

describe("the Passwords page", () => {
  it("gives the server address and the address to sign in with", async () => {
    await show(member);
    expect(screen.getByText(address)).toBeInTheDocument();
    expect(screen.getByText("bo@example.com")).toBeInTheDocument();
    expect(screen.getByText(/asks where to sign in/)).toHaveTextContent("choose Self-hosted and enter this address");
    expect(screen.getByRole("link", { name: /Get the apps/ })).toHaveAttribute("href", "https://bitwarden.com/download/");
  });

  it("says how to make the account, and that nobody can reset the master password", async () => {
    page = { ...page, account: mine({ registered: false }) };
    await show(member);
    expect(screen.getByText(/Make your account with this address/)).toHaveTextContent("nobody can reset it for you");
    // Sign-ups are off, so neither the apps nor the web vault's sign-in page offer it: its own page does.
    expect(screen.getByRole("link", { name: /Make your account/ })).toHaveAttribute("href", `${address}/#/signup`);
  });

  it("points at emergency access and importing, in the web vault", async () => {
    await show(member);
    expect(screen.getByRole("link", { name: /Set up emergency access/ })).toHaveAttribute(
      "href",
      `${address}/#/settings/emergency-access`,
    );
    expect(screen.getByRole("link", { name: /Import data/ })).toHaveAttribute("href", `${address}/#/tools/import`);
    expect(screen.getByText(/holds every password in plain text/)).toBeInTheDocument();
    // Wherever they're coming from, not one password manager in particular.
    expect(screen.getByText("Any password manager or browser")).toBeInTheDocument();
    expect(screen.queryByText(/LastPass/)).not.toBeInTheDocument();
  });

  it("tells somebody without a vault who to ask", async () => {
    page = { ...page, account: null, admins: ["Ethan", "Jo"] };
    await show(member);
    expect(screen.getByText(/You don’t have a vault yet/)).toHaveTextContent("Ask Ethan or Jo for one.");
    expect(screen.queryByText("Server address")).not.toBeInTheDocument();
  });

  it("says when Passwords is off for them, and that their vault is kept", async () => {
    page = { ...page, account: mine({ off: true }) };
    await show(member);
    expect(screen.getByText(/Passwords is turned off for you/)).toHaveTextContent("Ask Ethan to turn it on again.");
    expect(screen.queryByRole("link", { name: /Import data/ })).not.toBeInTheDocument();
  });

  it("sends an administrator without a vault to People", async () => {
    page = { ...page, account: null, household: { organizations: [], people: [] } };
    const people = vi.fn();
    await show(admin, people);
    screen.getByRole("button", { name: "People" }).click();
    expect(people).toHaveBeenCalled();
  });

  it("says Bitwarden's apps need the vault carried from outside", async () => {
    page = { ...page, address: null };
    await show(admin);
    expect(screen.getByText("Not reachable from outside yet")).toBeInTheDocument();
    expect(screen.getByText(/Turn on Access from anywhere in Settings/)).toBeInTheDocument();
  });

  it("walks an administrator through making the household's organization", async () => {
    page = {
      ...page,
      account: mine({ email: "ethan@example.com", registered: false }),
      household: {
        organizations: [],
        people: [
          { name: "Bo", email: "bo@example.com", registered: true, organizations: [] },
          { name: "Ethan", email: "ethan@example.com", registered: false, organizations: [] },
        ],
      },
    };
    await show(admin);
    expect(screen.getByText("Make your own account first, with the address above.")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /New organization/ })).toHaveAttribute(
      "href",
      `${address}/#/create-organization`,
    );
    // Everybody to invite, by the address they use here.
    expect(screen.getAllByText("bo@example.com").length).toBeGreaterThan(0);
    expect(screen.getByText(/Master password requirements/)).toBeInTheDocument();
  });

  it("says who's waiting to be confirmed, and who isn't in it yet", async () => {
    page = {
      ...page,
      household: {
        organizations: [
          { id: "org-1", name: "The Tengs", members: 2, waiting: [{ name: "Bo", email: "bo@example.com" }] },
        ],
        people: [
          { name: "Bo", email: "bo@example.com", registered: true, organizations: ["org-1"] },
          { name: "Cy", email: "cy@example.com", registered: false, organizations: [] },
        ],
      },
    };
    await show(admin);
    expect(screen.getByText("The Tengs")).toBeInTheDocument();
    expect(screen.getByText("2 members")).toBeInTheDocument();
    expect(screen.getByText(/Waiting to be confirmed/)).toHaveTextContent("Waiting to be confirmed: Bo.");
    expect(screen.getByRole("link", { name: /Members/ })).toHaveAttribute(
      "href",
      `${address}/#/organizations/org-1/members`,
    );
    expect(screen.getByText("Not in it yet")).toBeInTheDocument();
    expect(screen.getByText("cy@example.com")).toBeInTheDocument();
  });

  it("shows nobody else the household's organization", async () => {
    await show(member);
    expect(screen.queryByText("The household’s organization")).not.toBeInTheDocument();
  });
});
