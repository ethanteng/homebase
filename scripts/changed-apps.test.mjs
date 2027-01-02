import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

const script = fileURLToPath(new URL("changed-apps.mjs", import.meta.url));
const WEB = "src/homebase-web/src/";

// A repository with one of everything that matters, for each test to change.
const START = {
  ".github/workflows/ci.yml": "on: push",
  "docs/notes.md": "Notes",
  "scripts/publish-macos.sh": "build",
  "src/Homebase.Server/Program.cs": "run",
  "src/Uncloud.iOS/Uncloud/App.swift": "app",
  "src/homebase-web/package-lock.json": "{}",
  [`${WEB}main.tsx`]: 'import { Mail } from "./Mail";\nimport { Editor } from "./pages/Editor";\nimport "./styles.css";',
  [`${WEB}Mail.tsx`]: 'export const Mail = () => <p className="mail-row" />;',
  [`${WEB}mail.test.tsx`]: 'import { Mail } from "./Mail";',
  [`${WEB}pages/Editor.tsx`]: 'import type { Mail } from "../Mail";\nimport { merge } from "./merge";\nexport const Editor = () => <p className="page" />;',
  [`${WEB}pages/merge.ts`]: "export const merge = 1;",
  [`${WEB}phone/main.tsx`]: 'import { Editor } from "../pages/Editor";\nimport "../styles.css";',
  [`${WEB}styles.css`]: ":root { --ink: black; }\n.page { color: var(--ink); }\n.mail-row { color: red; }\n@media (max-width: 600px) { .mail-row, .page { margin: 0; } }",
};

/** What the script says of these changes, as "mac", "mac ios" and so on, or "". `null` deletes a file. */
function reached(changes, { since = "HEAD^" } = {}) {
  const folder = mkdtempSync(join(tmpdir(), "changed-apps-"));
  const git = (...args) => execFileSync("git", ["-c", "user.name=test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", ...args], { cwd: folder, stdio: "pipe" });
  const commit = (files) => {
    for (const [name, text] of Object.entries(files)) {
      mkdirSync(dirname(join(folder, name)), { recursive: true });
      if (text === null) rmSync(join(folder, name));
      else writeFileSync(join(folder, name), text);
    }
    git("add", "-A");
    git("commit", "-q", "-m", "change");
  };
  try {
    git("init", "-q");
    commit(START);
    commit(changes);
    const said = execFileSync(process.execPath, [script, since, since, since], { cwd: folder, encoding: "utf8", stdio: "pipe" });
    return [...said.matchAll(/^(\w+)=true$/gm)].map(([, app]) => app).join(" ");
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }
}

const css = (from, to) => ({ [`${WEB}styles.css`]: START[`${WEB}styles.css`].replace(from, to) });

test("only the app a change is in is built", () => {
  assert.equal(reached({ "src/Homebase.Server/Program.cs": "run faster" }), "mac");
  assert.equal(reached({ "scripts/publish-macos.sh": "build it" }), "mac");
  assert.equal(reached({ "src/Uncloud.iOS/Uncloud/App.swift": "another" }), "ios");
  assert.equal(reached({ "docs/notes.md": "More notes", [`${WEB}mail.test.tsx`]: "// none" }), "");
});

test("what they are all made with builds them all", () => {
  assert.equal(reached({ ".github/workflows/ci.yml": "on: pull_request" }), "mac ios linux");
  assert.equal(reached({ "src/homebase-web/package-lock.json": '{"a":1}' }), "mac ios");
});

test("the Linux command is built for what a computer syncs with, and not for the host's features", () => {
  assert.equal(reached({ "src/Uncloud.Cli/Commands.cs": "new", "scripts/linux/install.sh": "new" }), "linux");
  assert.equal(reached({ "src/Homebase.Core/Sync/SyncthingProcess.cs": "new" }), "mac linux");
  assert.equal(reached({ "src/Uncloud.Desktop.Core/ComputerSync.cs": "new" }), "mac linux");
  assert.equal(reached({ "src/Homebase.Core/Mail/MailEngine.cs": "new", "src/Homebase.Core/LibraryService.Bin.cs": "new" }), "mac");
});

test("the relay runs on a server, so only what the tunnel shares with it is in the Mac app", () => {
  const go = "tools/uncloud-tunnel/";
  assert.equal(reached({ [`${go}relay/relay.go`]: "package relay", [`${go}cmd/uncloud-relay/main.go`]: "package main" }), "");
  assert.equal(reached({ [`${go}record/record.go`]: "package record" }), "mac");
});

test("a folder nobody has named yet counts towards the Mac app", () => {
  assert.equal(reached({ "src/Something.New/a.cs": "new" }), "mac");
});

test("the iPhone app takes the web app's files its note editor imports, and no others", () => {
  assert.equal(reached({ [`${WEB}pages/merge.ts`]: "export const merge = 2;" }), "mac ios");
  assert.equal(reached({ [`${WEB}phone/main.tsx`]: 'import "../styles.css";' }), "ios");
  // The editor imports only a type from it, which is gone once it's built.
  assert.equal(reached({ [`${WEB}Mail.tsx`]: 'export const Mail = () => <b className="mail-row" />;' }), "mac");
});

test("a file moved out of the app still counts as a change to it", () => {
  assert.equal(reached({ "src/Uncloud.iOS/Uncloud/App.swift": null, "docs/App.swift": "app" }), "ios");
});

test("the stylesheet reaches the iPhone app only by rules its note editor can use", () => {
  assert.equal(reached(css("color: red", "color: blue")), "mac");
  assert.equal(reached(css(".mail-row, .page { margin: 0", ".page { margin: 0")), "mac");
  assert.equal(reached(css("--ink: black", "--ink: navy")), "mac ios");
  assert.equal(reached(css("margin: 0", "margin: 1px")), "mac ios");
  // A class in no file's text might be put together as the page runs.
  assert.equal(reached(css(".mail-row { color: red; }", ".mail-row { color: red; } .c8 { color: red; }")), "mac ios");
});

test("with nothing to compare with, all are built", () => {
  assert.equal(reached({ "docs/notes.md": "More notes" }, { since: "" }), "mac ios linux");
});

test("here, every import the note editor follows is there", () => {
  const said = execFileSync(process.execPath, [script, "HEAD", "HEAD", "HEAD"], { cwd: dirname(script), encoding: "utf8", stdio: "pipe" });
  assert.equal(said, "mac=false\nios=false\nlinux=false\n");
});
