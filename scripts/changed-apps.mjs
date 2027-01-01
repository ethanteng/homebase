#!/usr/bin/env node
// Which of the apps a change reaches, for CI to build only those (.github/workflows/ci.yml):
//
//   scripts/changed-apps.mjs <mac base> <ios base> <linux base>
//
// Each base is the commit to compare HEAD with: on main, the one that app was last shipped from, so a
// run that failed or was cancelled leaves its changes for the next. With "" for one, there's nothing to
// compare with and that app is built. Prints mac=true|false, ios=true|false and
// linux=true|false, and why on stderr.
import { execFileSync } from "node:child_process";
import { posix } from "node:path";
import { pathToFileURL } from "node:url";

// The Mac app carries the server and the web app, and is built by most of scripts/. So everything counts
// towards it but what's known not to, and a new folder does until it's named here.
const NOT_IN_MAC_APP = [
  /^(\.gitignore|\.editorconfig|AGENTS\.md|README\.md|vercel\.json)$/,
  /^\.github\/(?!workflows\/ci\.yml$)/,
  /^(api|docs|landing|lib|services|tests)\//,
  /^scripts\/linux\//,
  /^scripts\/(changed-apps(\.test)?\.mjs|check\.sh|emoji-(data\.py|names\.(py|txt))|package-linux\.sh|rerun-unplaced-jobs\.sh|run\.sh|smoke-linux\.sh|upgrades(\.test)?\.mjs)$/,
  /^tools\/([^/]+-spike\/|uncloud-tunnel\/(.*_test\.go$|relay\/|cmd\/uncloud-relay\/))/,
  /^src\/Uncloud\.(Cli|iOS)\//,
  // The note editor's own page for the iPhone, the website's build, and the web app's tests.
  /^src\/homebase-web\/(note-editor\.html|vite\.(landing|phone)\.config\.ts|vitest\.config\.ts)$/,
  /^src\/homebase-web\/src\/(phone\/|test-setup\.ts$|pages\/fakeHost\.ts$|.*\.test\.tsx?$)/,
];

// The iPhone app is its own folder and the web app's note editor, which is one page of it: what that page
// imports is followed from here, below.
const WEB = "src/homebase-web/";
const EDITOR = `${WEB}src/phone/main.tsx`;
const STYLES = `${WEB}src/styles.css`;
const IN_IPHONE_APP = [
  /^\.github\/workflows\/ci\.yml$/,
  /^src\/Uncloud\.iOS\//,
  /^src\/homebase-web\/(note-editor\.html|package(-lock)?\.json|tsconfig\.json|vite\.phone\.config\.ts)$/,
];

// The uncloud command for Linux is a computer's half of syncing, so the host's features aren't in it, though they're
// in the same library: a change to Mail would only tell everybody with the command of an update with nothing in it.
const IN_LINUX_COMMAND = [
  /^\.github\/workflows\/ci\.yml$/,
  /^(Directory\.Build\.props|global\.json|LICENSE|THIRD_PARTY_(LICENSES\.txt|NOTICES\.md|NUGET_INVENTORY\.json|SYNCTHING\.txt))$/,
  /^scripts\/(linux\/|(dotnet|fetch-syncthing|go-notices|package-linux|smoke-linux)\.sh$)/,
  /^src\/Uncloud\.(Cli|Desktop\.Core)\//,
  /^src\/Homebase\.Core\/(?!LibraryService\.|(Apps|Backup|Calendar|Chat|Files|Home|Importing|Mail|Notes|Pages|Reminders|Sharing|Vault)\/)/,
  /^tests\/linux-smoke\//,
];

export const inMacApp = (file) => !NOT_IN_MAC_APP.some((pattern) => pattern.test(file));
export const inLinuxCommand = (file) => IN_LINUX_COMMAND.some((pattern) => pattern.test(file));

/** Every file of the web app that `entry` takes in, itself included. `read` gives a file's text, or undefined. */
export function importsOf(entry, read) {
  const found = new Set();
  const follow = (file) => {
    if (found.has(file)) return;
    found.add(file);
    if (!/\.tsx?$/.test(file)) return;
    // An import of types alone is gone by the time it's built.
    const code = read(file).replace(/^(import|export) type\b[^;]*?\bfrom\s*["'][^"']*["']/gm, "");
    for (const [, path] of code.matchAll(/(?:\bfrom|\bimport|\bimport\()\s*["'](\.[^"']+)["']/g)) {
      const target = posix.join(posix.dirname(file), path);
      const real = ["", ".ts", ".tsx", "/index.ts", "/index.tsx"].map((end) => target + end).find((name) => read(name) !== undefined);
      if (!real) throw new Error(`${file} imports ${path}, which isn't there.`);
      follow(real);
    }
  };
  follow(entry);
  return found;
}

/**
 * The rules of the web app's one stylesheet that can apply in the note editor, as text to compare. Most are for
 * another screen: they name a class that `elsewhere` has and `editor` doesn't. One in neither might be put
 * together as it runs, so it stays.
 */
export function editorStyles(css, editor, elsewhere) {
  const others = (selector) =>
    [...selector.replace(/\([^()]*\)/g, "").matchAll(/[.#]([A-Za-z_][\w-]*)/g)].some(([, name]) => elsewhere.has(name) && !editor.has(name));
  const kept = [];
  const rules = (text, within) => {
    let start = 0;
    for (let at = 0; at < text.length; at++) {
      if (text[at] === ";") {
        kept.push(`${within}${text.slice(start, at).trim()};`);
        start = at + 1;
      }
      if (text[at] !== "{") continue;
      const head = text.slice(start, at).trim().replace(/\s+/g, " ");
      let end = at;
      for (let depth = 0; end < text.length; end++) {
        if (text[end] === "{") depth++;
        if (text[end] === "}" && --depth === 0) break;
      }
      const body = text.slice(at + 1, end);
      if (/^@(media|supports|container|layer)\b/.test(head)) rules(body, `${within}${head} `);
      else {
        const mine = head.startsWith("@") ? [head] : head.split(/,(?![^(]*\))/).filter((selector) => !others(selector));
        if (mine.length) kept.push(`${within}${mine.map((one) => one.trim()).join(", ")} {${body.trim().replace(/\s+/g, " ")}}`);
      }
      start = at = end + 1;
      at--;
    }
  };
  rules(css.replace(/\/\*[\s\S]*?\*\//g, ""), "");
  return kept.join("\n");
}

const git = (...args) => execFileSync("git", args, { encoding: "utf8", maxBuffer: 1 << 28, stdio: ["ignore", "pipe", "pipe"] });

/** Reads files as they were at a commit. */
function at(commit) {
  const there = new Set(git("ls-tree", "-r", "--name-only", "-z", commit, "--", WEB).split("\0"));
  const texts = new Map();
  const read = (file) => {
    if (there.has(file) && !texts.has(file)) texts.set(file, git("show", `${commit}:${file}`));
    return texts.get(file);
  };
  const code = [...there].filter((file) => /\.tsx?$/.test(file) && inMacApp(file));
  return { read, code, editor: there.has(EDITOR) ? importsOf(EDITOR, read) : new Set() };
}

// The stylesheet is one of the editor's files, and names every screen's classes: only code says which are used.
const words = (side, files) => [...files].filter((file) => /\.tsx?$/.test(file)).flatMap((file) => side.read(file)?.match(/[A-Za-z_][\w-]*/g) ?? []);

function inIPhoneApp(files, base) {
  const now = at("HEAD");
  if (!now.editor.size) throw new Error(`${EDITOR}, the iPhone app's note editor, isn't there. Has it moved?`);
  const reached = files.filter((file) => file !== STYLES && (IN_IPHONE_APP.some((pattern) => pattern.test(file)) || now.editor.has(file)));
  if (reached.length || !files.includes(STYLES)) return reached;
  const before = at(base);
  const sides = [before, now];
  const editor = new Set(sides.flatMap((side) => words(side, side.editor)));
  const elsewhere = new Set(sides.flatMap((side) => words(side, side.code.filter((file) => !side.editor.has(file)))));
  const [was, is] = sides.map((side) => editorStyles(side.read(STYLES) ?? "", editor, elsewhere));
  return was === is ? [] : [STYLES];
}

function main([macBase, iosBase, linuxBase]) {
  process.chdir(git("rev-parse", "--show-toplevel").trim());
  const decide = (app, base, reached) => {
    if (!base) {
      console.error(`${app}: building, with nothing to compare with.`);
      return true;
    }
    const files = git("diff", "--name-only", "--no-renames", "-z", base, "HEAD").split("\0").filter(Boolean);
    const hits = reached(files, base);
    console.error(`${app}: ${hits.length} of ${files.length} files changed since ${base.slice(0, 12)} are in it${hits.length ? ", so building" : ""}.`);
    for (const file of hits.slice(0, 20)) console.error(`  ${file}`);
    return hits.length > 0;
  };
  const mac = decide("Mac app", macBase, (files) => files.filter(inMacApp));
  const ios = decide("iPhone app", iosBase, inIPhoneApp);
  const linux = decide("Linux command", linuxBase, (files) => files.filter(inLinuxCommand));
  console.log(`mac=${mac}\nios=${ios}\nlinux=${linux}`);
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) main(process.argv.slice(2));
