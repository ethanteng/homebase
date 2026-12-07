import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { Commented } from "./CommentsPanel";
import { commenterKey, sharedComments } from "./comments";
import type { CommentHost, FileComment } from "./comments";
import { findPassage, pageText, passageBetween } from "./pages/anchors";
import { readPage } from "./pages/PageView";
import SharedLinks from "./SharedLinks";

/**
 * Comments on shared files: finding the words a comment is about again after a page changes, the
 * panel beside a file for somebody with a link and for its owner, and Shared links telling the
 * owner what's been said. What the host answers is stood in for; what the page sends it is not.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

async function click(element: HTMLElement) {
  await act(async () => {
    element.click();
  });
}

const comment = (overrides: Partial<FileComment>): FileComment => ({
  id: "c1",
  replyTo: null,
  author: "Bob",
  byOwner: false,
  mine: false,
  body: "Which salt?",
  quote: null,
  prefix: null,
  suffix: null,
  resolvedAt: null,
  resolvedBy: null,
  createdAt: "2026-12-01T10:00:00Z",
  ...overrides,
});

/** A host that keeps comments in memory, as the server would, and says what it was asked. */
function host(signer: CommentHost["signer"], comments: FileComment[], commenting = true) {
  let kept = [...comments];
  const fake = {
    signer,
    list: vi.fn(async () => ({ comments: kept, commenting })),
    add: vi.fn(async (_path: string, body: string, author: string, about: { replyTo?: string | null }) => {
      const added = comment({ id: `n${kept.length}`, body, author: signer === "owner" ? "Sam" : author, mine: true, replyTo: about.replyTo ?? null, byOwner: signer === "owner" });
      kept = [...kept, added];
      return added;
    }),
    resolve: vi.fn(async (_path: string, id: string, resolved: boolean, name: string) => {
      kept = kept.map((item) => (item.id === id ? { ...item, resolvedAt: resolved ? "2026-12-02T00:00:00Z" : null, resolvedBy: resolved ? name : null } : item));
      return kept.find((item) => item.id === id)!;
    }),
    remove: vi.fn(async (_path: string, id: string) => {
      kept = kept.filter((item) => item.id !== id && item.replyTo !== id);
    }),
  };
  return fake;
}

beforeEach(() => window.localStorage.clear());
afterEach(() => vi.unstubAllGlobals());

describe("finding the words a comment is about", () => {
  it("tells the same words apart by what's around them, and finds them after the page changes", () => {
    const before = pageText(readPage("<html><body><p>Buy leeks.</p><p>Wash the leeks well.</p></body></html>").doc);
    expect(before.text).toBe("Buy leeks.\nWash the leeks well.");
    const second = before.text.lastIndexOf("leeks");
    const passage = passageBetween(before, before.at[second], before.at[second + 4] + 1)!;
    expect(passage).toMatchObject({ quote: "leeks" });
    expect(passage.prefix.endsWith("Wash the ")).toBe(true);
    expect(passage.suffix.startsWith(" well.")).toBe(true);

    // A heading added above, and the first “leeks” moved: still the second one.
    const doc = readPage("<html><body><h1>Soup</h1><p>Buy two leeks.</p><p>Wash the leeks well.</p></body></html>").doc;
    const after = pageText(doc);
    const found = findPassage(after, passage)!;
    expect(doc.textBetween(found.from, found.to)).toBe("leeks");
    expect(found.from).toBe(after.at[after.text.lastIndexOf("leeks")]);
    // Gone from the page, it isn't found anywhere.
    expect(findPassage(pageText(readPage("<p>Bread</p>").doc), passage)).toBeNull();
  });

  it("picks words across paragraphs, without the break at either end", () => {
    const text = pageText(readPage("<html><body><p>One</p><p>Two</p><p>Three</p></body></html>").doc);
    // From the end of “One” to the start of “Three”.
    const passage = passageBetween(text, text.at[3], text.at[text.text.indexOf("Three")])!;
    expect(passage.quote).toBe("Two");
    expect(passageBetween(text, text.at[0], text.at[text.text.indexOf("Two") + 2] + 1)!.quote).toBe("One\nTwo");
    // Half a word picked is the whole word.
    expect(passageBetween(text, text.at[1], text.at[text.text.indexOf("Two") + 1])!.quote).toBe("One\nTwo");
  });
});

describe("the comments beside a file", () => {
  it("asks somebody with a link for their name once, then signs their comments with it", async () => {
    const comments = host("visitor", [comment({})]);
    render(
      <Commented host={comments} path="Recipes/notes.txt" page={false}>
        {() => <p>The file</p>}
      </Commented>,
    );
    const panel = await screen.findByRole("complementary", { name: "Comments" });
    expect(screen.getByText("The file")).toBeInTheDocument();
    await within(panel).findByText("Which salt?");
    expect(within(panel).getByText("Through the link")).toBeInTheDocument();
    // Somebody else's comment isn't theirs to delete.
    expect(within(panel).queryByRole("button", { name: "Delete comment" })).toBeNull();

    fireEvent.change(within(panel).getByRole("textbox", { name: "Comment on this file" }), { target: { value: "Sea salt" } });
    await click(within(panel).getByRole("button", { name: "Comment" }));
    expect(within(panel).getByRole("alert")).toHaveTextContent("Say your name first");
    expect(comments.add).not.toHaveBeenCalled();

    fireEvent.change(within(panel).getByRole("textbox", { name: "Your name" }), { target: { value: "Alice" } });
    await click(within(panel).getByRole("button", { name: "Comment" }));
    expect(comments.add).toHaveBeenCalledWith("Recipes/notes.txt", "Sea salt", "Alice", {});
    await within(panel).findByText("Sea salt");
    expect(window.localStorage.getItem("uncloud.commenter.name")).toBe("Alice");
    expect(within(panel).getByText(/Commenting as/)).toHaveTextContent("Commenting as Alice");
    // Their own they can delete.
    expect(within(panel).getAllByRole("button", { name: "Delete comment" })).toHaveLength(1);

    // Resolving closes the conversation, under the name they gave.
    await click(within(panel).getAllByRole("button", { name: "Resolve" })[0]);
    expect(comments.resolve).toHaveBeenCalledWith("Recipes/notes.txt", "c1", true, "Alice");
    await within(panel).findByText("Resolved (1)");
  });

  it("shows the owner nothing until somebody can comment, then every comment, each theirs to delete", async () => {
    const quiet = host("owner", [], false);
    const { unmount } = render(
      <Commented host={quiet} path="diary.txt" page={false}>
        {() => <p>Diary</p>}
      </Commented>,
    );
    await waitFor(() => expect(quiet.list).toHaveBeenCalled());
    expect(screen.queryByRole("complementary", { name: "Comments" })).toBeNull();
    expect(screen.queryByRole("button", { name: /Show comments/ })).toBeNull();
    unmount();

    const busy = host("owner", [comment({}), comment({ id: "c2", replyTo: "c1", author: "Alice", body: "Rock salt" })]);
    render(
      <Commented host={busy} path="notes.txt" page={false}>
        {() => <p>Notes</p>}
      </Commented>,
    );
    const panel = await screen.findByRole("complementary", { name: "Comments" });
    await within(panel).findByText("Rock salt");
    // The owner signs as themselves: no name to give.
    expect(within(panel).queryByRole("textbox", { name: "Your name" })).toBeNull();
    expect(within(panel).getAllByRole("button", { name: "Delete comment" })).toHaveLength(2);
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await click(within(panel).getAllByRole("button", { name: "Delete comment" })[0]);
    expect(busy.remove).toHaveBeenCalledWith("notes.txt", "c1");
    await waitFor(() => expect(within(panel).queryByText("Rock salt")).toBeNull());
  });

  it("keeps a comment just sent when an older read of the file comes back afterwards", async () => {
    vi.useFakeTimers({ toFake: ["setInterval"] });
    try {
      const original = comment({});
      let calls = 0;
      let releaseOlder: (value: { comments: FileComment[]; commenting: boolean }) => void = () => {};
      const comments = host("owner", [original]);
      comments.list.mockImplementation(() => {
        calls += 1;
        if (calls === 1) return Promise.resolve({ comments: [original], commenting: true });
        return new Promise((resolve) => {
          releaseOlder = resolve;
        });
      });
      render(
        <Commented host={comments} path="notes.txt" page={false}>
          {() => <p>Notes</p>}
        </Commented>,
      );
      const panel = await screen.findByRole("complementary", { name: "Comments" });
      await act(async () => {
        await vi.advanceTimersByTimeAsync(30_000);
      });
      expect(calls).toBe(2);

      fireEvent.change(within(panel).getByRole("textbox", { name: "Comment on this file" }), { target: { value: "Sea salt" } });
      await click(within(panel).getByRole("button", { name: "Comment" }));
      await within(panel).findByText("Sea salt");

      await act(async () => {
        releaseOlder({ comments: [original], commenting: true });
      });
      expect(within(panel).getByText("Sea salt")).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });

  it("sends a link's comments with this browser's key and the name given", async () => {
    const sent: { url: string; headers: Record<string, string>; body: unknown }[] = [];
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      sent.push({ url: String(input), headers: init?.headers as Record<string, string>, body: init?.body ? JSON.parse(String(init.body)) : null });
      return Promise.resolve(json(comment({ mine: true })));
    });
    const link = sharedComments("T");
    await link.add("Photos/beach.jpg", "Lovely", "Alice", {});
    await link.list("Photos/beach.jpg");
    expect(sent[0].url).toBe("/api/shared/T/comments?path=Photos%2Fbeach.jpg");
    expect(sent[0].body).toEqual({ body: "Lovely", author: "Alice", replyTo: null });
    const key = sent[0].headers["X-Uncloud-Commenter"];
    expect(key).toMatch(/^[A-Za-z0-9_-]{43}$/);
    // The same key every time, so the browser can delete what it wrote.
    expect(sent[1].headers["X-Uncloud-Commenter"]).toBe(key);
  });

  it("keeps one key for the page in a browser that refuses storage", async () => {
    vi.spyOn(window, "localStorage", "get").mockImplementation(() => {
      throw new DOMException("Storage is turned off.", "SecurityError");
    });
    const first = commenterKey();
    expect(first).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(commenterKey()).toBe(first);
    vi.restoreAllMocks();
  });
});

describe("comments in Shared links", () => {
  it("lists what people said lately, marks it seen, and opens the file it's about", async () => {
    const posted: string[] = [];
    let seenThrough = "";
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (init?.method === "POST") posted.push(path);
      if (path === "/shares") return Promise.resolve(json({ reachable: true, links: [] }));
      if (path === "/comments/recent")
        return Promise.resolve(
          json({
            unseen: 1,
            seenAt: "2026-12-01T00:00:00Z",
            comments: [
              { id: "c2", path: "Recipes/Soup.html", name: "Soup.html", here: true, author: "Alice", body: "More leeks?", quote: "Buy leeks", reply: false, createdAt: "2026-12-03T00:00:00Z" },
              { id: "c1", path: "Old.txt", name: "Old.txt", here: false, author: "Bob", body: "Hi", quote: null, reply: true, createdAt: "2026-11-01T00:00:00Z" },
            ],
          }),
        );
      if (path === "/comments/seen") {
        seenThrough = JSON.parse(String(init!.body)).through;
        return Promise.resolve(json({ unseen: 0 }));
      }
      return Promise.resolve(json({ detail: "No." }, 404));
    });
    const onSeen = vi.fn();
    const openFile = vi.fn();
    render(<SharedLinks isAdmin open={() => {}} openFile={openFile} onSeen={onSeen} />);

    const recent = await screen.findByRole("region", { name: /Comments/ });
    expect(recent).toHaveTextContent("1 new");
    expect(recent).toHaveTextContent("Alice commented on Soup.html");
    expect(recent).toHaveTextContent("Bob replied on Old.txt");
    expect(within(recent).getByText("(new)", { exact: false })).toBeInTheDocument();
    await waitFor(() => expect(onSeen).toHaveBeenCalledWith(0));
    expect(posted).toEqual(["/comments/seen"]);
    // Seen up to the newest one listed, and no further.
    expect(seenThrough).toBe("c2");
    // A file that's gone can't be opened; one that's there opens where its comments are.
    expect(within(recent).queryByRole("button", { name: "Old.txt" })).toBeNull();
    await click(within(recent).getByRole("button", { name: "Soup.html" }));
    expect(openFile).toHaveBeenCalledWith("Recipes/Soup.html");
  });
});
