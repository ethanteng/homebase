#!/usr/bin/env node
// What Uncloud carries that has moved on, for .github/workflows/upgrades.yml to keep in one issue:
//
//   scripts/upgrades.mjs [--issue]
//
// Two halves. The versions pinned in scripts, which Dependabot can't see: each is read from the file that
// holds it and compared with the newest stable release, with how long that has been out and whether any
// release since mentions security. And the known vulnerabilities in what is linked or bundled: govulncheck
// for the tunnel, npm audit for the web app and the backup service, and dotnet's list for the rest.
//
// Prints the report as Markdown. With --issue it also keeps the issue up to date in GITHUB_REPOSITORY with
// GITHUB_TOKEN: opened when there's something to do, a comment when something new comes up, closed when
// nothing is left. Anything it can't read or run is said, and it then exits 1, so silence never passes for
// up to date. Steps for moving a pin are in docs/technical.md, "Keeping up with upgrades".
import { spawnSync } from "node:child_process";
import { appendFileSync, mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

export const TITLE = "Upgrades waiting";
const MARKER = "<!-- upgrades";
const BOT = "github-actions[bot]";
// The vulnerability data is fetched as it runs, so an older govulncheck still sees new advisories.
const GOVULNCHECK = "golang.org/x/vuln/cmd/govulncheck@v1.11.0";
const DOCS = "docs/technical.md#keeping-up-with-upgrades";

/** "v1.2.3" or "1.2.3" as [1, 2, 3], or undefined for anything else, such as a release candidate. */
export function parse(version) {
  const found = /^v?(\d+)\.(\d+)\.(\d+)$/.exec(version ?? "");
  return found ? found.slice(1).map(Number) : undefined;
}
export const compare = (a, b) => {
  const [x, y] = [parse(a), parse(b)];
  return x[0] - y[0] || x[1] - y[1] || x[2] - y[2];
};

const SECURITY = /\bsecurity\b|\bCVE-\d{4}-\d{4,}|\bGHSA(-[0-9a-z]{4}){3}\b/i;

// Each pin, where it is, and where its releases are.
export const PINS = [
  {
    name: "Vaultwarden",
    file: "scripts/build-vaultwarden.sh",
    pattern: /^vaultwarden_version="([^"]*)"$/gm,
    releases: (ask, pinned) => ask.github("dani-garcia/vaultwarden", [pinned]),
  },
  {
    // The web vault Vaultwarden's own images carry, so its newest is the one in the newest Vaultwarden's
    // docker/DockerSettings.yaml rather than the newest there is.
    name: "Web vault",
    file: "scripts/build-vaultwarden.sh",
    pattern: /^web_vault_version="([^"]*)"$/gm,
    releases: async (ask, pinned) => {
      const vaultwarden = newestOf(await ask.github("dani-garcia/vaultwarden"));
      const settings = await ask.text(`https://raw.githubusercontent.com/dani-garcia/vaultwarden/${vaultwarden.tag}/docker/DockerSettings.yaml`);
      const carried = /^vault_version:\s*"?([^"\s]+)"?\s*$/m.exec(settings)?.[1];
      if (!parse(carried)) throw new Error(`Vaultwarden ${vaultwarden.tag}'s DockerSettings.yaml names no web vault this can read.`);
      const releases = await ask.github("dani-garcia/bw_web_builds", [pinned, carried]);
      if (!releases.some((release) => compare(release.version, carried) === 0)) {
        throw new Error(`Vaultwarden ${vaultwarden.tag} carries web vault ${carried}, which isn't among dani-garcia/bw_web_builds's releases.`);
      }
      return releases.filter((release) => compare(release.version, carried) <= 0);
    },
  },
  {
    name: "Syncthing",
    file: "scripts/fetch-syncthing.sh",
    pattern: /^syncthing_version="([^"]*)"$/gm,
    releases: (ask, pinned) => ask.github("syncthing/syncthing", [pinned]),
  },
  {
    name: "restic",
    file: "scripts/fetch-restic.sh",
    pattern: /^restic_version="([^"]*)"$/gm,
    releases: (ask, pinned) => ask.github("restic/restic", [pinned]),
  },
  {
    // The release the tunnel is built with: GOTOOLCHAIN=auto takes go.mod's toolchain line if it has one,
    // and otherwise its go line.
    name: "Go, for the tunnel",
    file: "tools/uncloud-tunnel/go.mod",
    pattern: (text) => (/^toolchain /m.test(text) ? /^toolchain go(\S*)$/gm : /^go (\S*)$/gm),
    releases: async (ask) => goReleases(await ask.text("https://go.dev/doc/devel/release")),
  },
];

/** Each pin's version, read from its file with `read`. A pin that isn't there once, as a version, is an error. */
export function readPin(pin, read) {
  const text = read(pin.file);
  const pattern = typeof pin.pattern === "function" ? pin.pattern(text) : pin.pattern;
  const found = [...text.matchAll(pattern)].map(([, version]) => version);
  if (found.length !== 1) throw new Error(`${pin.file} should pin ${pin.name} once, and pins it ${found.length} times.`);
  if (!parse(found[0])) throw new Error(`${pin.file} pins ${pin.name} as "${found[0]}", which isn't a version this can compare.`);
  return found[0];
}

/** Every Go release on https://go.dev/doc/devel/release, with its date and what it fixes. */
export function goReleases(html) {
  const found = [];
  for (const [, version, text] of html.matchAll(/<(?:p|h2) id="go(\d+\.\d+\.\d+)">([\s\S]*?)<\/(?:p|h2)>/g)) {
    const notes = text.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
    const date = /\(released (\d{4}-\d{2}-\d{2})\)/.exec(notes)?.[1];
    if (date) found.push({ version, tag: version, date, url: `https://go.dev/doc/devel/release#go${version}`, notes });
  }
  if (!found.length) throw new Error("go.dev's release history lists no Go releases this can read.");
  return found;
}

const newestOf = (releases) => [...releases].sort((a, b) => compare(b.version, a.version))[0];

/**
 * A repository's releases from GitHub, through `page(n)`, which gives the nth page of 100: drafts and release
 * candidates left out, newest made first. It reads on until every version in `wanted` has been seen, or for one
 * page when nothing is, and no more than five. An older release isn't a sign the wanted one has been passed,
 * since a fix to an older line can be made after it.
 */
export async function githubReleases(repo, wanted, page) {
  const found = [];
  for (let at = 1; at <= 5; at++) {
    const batch = await page(at);
    for (const release of batch) {
      if (release.draft || release.prerelease || !parse(release.tag_name)) continue;
      found.push({ version: release.tag_name, tag: release.tag_name, date: release.published_at, url: release.html_url, notes: `${release.name ?? ""}\n${release.body ?? ""}` });
    }
    if (batch.length < 100 || wanted.every((version) => found.some((release) => compare(release.version, version) === 0))) break;
  }
  if (!found.length) throw new Error(`${repo} has no releases this can read.`);
  return found;
}

/** What has come out since `pinned`: every newer release, the newest, the newest in the pinned line, and those mentioning security. */
export function behind(pinned, releases) {
  if (!releases.some((release) => compare(release.version, pinned) === 0)) throw new Error(`${pinned} isn't among its releases.`);
  const newer = releases.filter((release) => compare(release.version, pinned) > 0).sort((a, b) => compare(b.version, a.version));
  const [major, minor] = parse(pinned);
  const line = newer.find((release) => parse(release.version)[0] === major && parse(release.version)[1] === minor);
  return {
    newer,
    newest: newer[0],
    line: line && line !== newer[0] ? line : undefined,
    security: newer.filter((release) => SECURITY.test(release.notes)),
  };
}

/** The values of a stream of JSON documents one after another, as govulncheck writes them. */
export function jsonValues(text) {
  const values = [];
  let depth = 0, start = -1, quoted = false, escaped = false;
  for (let at = 0; at < text.length; at++) {
    const char = text[at];
    if (quoted) {
      if (escaped) escaped = false;
      else if (char === "\\") escaped = true;
      else if (char === '"') quoted = false;
    } else if (char === '"') quoted = true;
    else if (char === "{" || char === "[") {
      if (depth++ === 0) start = at;
    } else if ((char === "}" || char === "]") && --depth === 0) values.push(JSON.parse(text.slice(start, at + 1)));
  }
  if (depth !== 0) throw new Error("The JSON stops part way through.");
  return values;
}

/** The vulnerabilities govulncheck found the tunnel's code calling, one per advisory. */
export function govulncheckFindings(stdout) {
  const messages = jsonValues(stdout);
  if (!messages.some((message) => message.config)) throw new Error("govulncheck said nothing this can read.");
  const summaries = new Map(messages.filter((message) => message.osv).map(({ osv }) => [osv.id, osv.summary ?? ""]));
  const called = new Map();
  for (const { finding } of messages.filter((message) => message.finding)) {
    const [symbol] = finding.trace ?? [];
    if (!symbol?.function || called.has(finding.osv)) continue;
    const fixed = finding.fixed_version ? `, fixed in ${finding.fixed_version}` : ", not fixed yet";
    called.set(finding.osv, {
      id: finding.osv,
      line: `[${finding.osv}](https://pkg.go.dev/vuln/${finding.osv}) ${symbol.module} ${symbol.version}${fixed}: ${summaries.get(finding.osv) ?? ""}`.trim(),
    });
  }
  return [...called.values()];
}

/** The advisories `npm audit --json` found, one per advisory. */
export function npmAuditFindings(stdout) {
  const audit = JSON.parse(stdout);
  if (audit.error || !audit.metadata?.vulnerabilities) throw new Error(`npm audit: ${audit.error?.summary ?? "no report this can read"}`);
  const found = new Map();
  for (const entry of Object.values(audit.vulnerabilities ?? {})) {
    for (const via of entry.via ?? []) {
      if (typeof via !== "object" || found.has(via.url)) continue;
      const fix = entry.fixAvailable ? "" : ", no fix yet";
      found.set(via.url, { id: via.url, line: `[${via.name} ${via.range}](${via.url}), ${via.severity}${fix}: ${via.title}` });
    }
  }
  return [...found.values()];
}

/** The vulnerable packages `dotnet list package --vulnerable --format json` found, once each. */
export function dotnetFindings(stdout) {
  const listed = JSON.parse(stdout);
  const problems = (listed.problems ?? []).filter((problem) => problem.level === "error");
  if (problems.length) throw new Error(problems.map((problem) => problem.text).join(" "));
  if (!Array.isArray(listed.projects) || !listed.projects.length) throw new Error("dotnet listed no projects.");
  const found = new Map();
  for (const framework of listed.projects.flatMap((project) => project.frameworks ?? [])) {
    for (const item of [...(framework.topLevelPackages ?? []), ...(framework.transitivePackages ?? [])]) {
      for (const vulnerability of item.vulnerabilities ?? []) {
        const id = `${item.id} ${item.resolvedVersion} ${vulnerability.advisoryurl}`;
        if (!found.has(id)) found.set(id, { id, line: `[${item.id} ${item.resolvedVersion}](${vulnerability.advisoryurl}), ${vulnerability.severity.toLowerCase()}` });
      }
    }
  }
  return [...found.values()];
}

// What's linked into or bundled with what ships. `run` runs a command and gives its exit code and output;
// each check returns its findings, or throws if it couldn't tell.
const ran = (what, result) => {
  if (result.code !== 0) throw new Error(`${what} ${result.code === null ? "couldn't start" : `exited ${result.code}`}: ${(result.stderr || result.stdout).trim().split("\n").slice(-3).join(" ")}`);
  return result.stdout;
};
export const CHECKS = [
  {
    // With the Go release go.mod pins, so the standard library's advisories are those of the Go it's built
    // with. govulncheck is built first, since `go run` doesn't pass on its exit code.
    name: "Tunnel",
    tool: "govulncheck",
    check: (run, { go }) => {
      const bin = mkdtempSync(join(tmpdir(), "govulncheck-"));
      try {
        ran("go install", run("go", ["install", GOVULNCHECK], { env: { GOBIN: bin, GOTOOLCHAIN: "auto" } }));
        const said = ran("govulncheck", run(join(bin, "govulncheck"), ["-format", "json", "./..."], { cwd: "tools/uncloud-tunnel", env: { GOTOOLCHAIN: `go${go}` } }));
        return govulncheckFindings(said);
      } finally {
        rmSync(bin, { recursive: true, force: true });
      }
    },
  },
  ...[
    ["Web app", "src/homebase-web"],
    ["Backup service", "services/backup"],
  ].map(([name, cwd]) => ({
    name,
    tool: "npm audit",
    // What's shipped, not the tools it's built with. It exits 1 when it finds something.
    check: (run) => {
      const result = run("npm", ["audit", "--omit=dev", "--json"], { cwd });
      if (result.code !== 0 && result.code !== 1) ran("npm audit", result);
      return npmAuditFindings(result.stdout);
    },
  })),
  {
    // Restored without NuGet's own audit, which TreatWarningsAsErrors would turn into a failed restore and
    // which this is in place of.
    name: "Server and apps",
    tool: "dotnet",
    check: (run) => {
      ran("dotnet restore", run("./scripts/dotnet.sh", ["restore", "Homebase.slnx", "-p:NuGetAudit=false", "--verbosity", "quiet"]));
      return dotnetFindings(ran("dotnet list", run("./scripts/dotnet.sh", ["list", "Homebase.slnx", "package", "--vulnerable", "--include-transitive", "--format", "json"])));
    },
  },
];

const days = (from, to) => {
  const count = Math.max(0, Math.floor((to - Date.parse(from)) / 86_400_000));
  return count === 1 ? "1 day" : `${count} days`;
};
const link = (release) => `[${release.tag}](${release.url})`;
const some = (releases) => (releases.length > 3 ? `${releases.slice(0, 3).map(link).join(", ")} and ${releases.length - 3} more` : releases.map(link).join(", "));

/**
 * Everything, as { markdown, keys, lines, failed, waiting }. `ask` fetches ({ github(repo), text(url) }), `run` runs
 * commands, `read` reads the repository's files, and `now` is the date to count from.
 */
export async function report({ ask, run, read, now, where = {} }) {
  const today = now.toISOString().slice(0, 10);
  const failures = [];
  const lines = new Map();
  const rows = [];
  const current = [];
  const pins = {};
  for (const pin of PINS) {
    try {
      const pinned = readPin(pin, read);
      pins[pin.name] = pinned;
      const { newest, line, security } = behind(pinned, await pin.releases(ask, pinned));
      if (!newest) {
        current.push(`${pin.name} ${pinned}`);
        continue;
      }
      const also = line ? ` (${link(line)} in ${parse(pinned).slice(0, 2).join(".")})` : "";
      rows.push(`| ${pin.name} | ${pinned} | ${link(newest)}${also} | ${days(newest.date, now)} | ${some(security) || "—"} | \`${pin.file}\` |`);
      const key = `release ${pin.name} ${newest.tag}${line ? ` ${line.tag}` : ""}`;
      lines.set(key, `${pin.name} ${newest.tag} is out${line ? `, and ${line.tag}` : ""}${security.length ? ", with security fixes" : ""} (pinned ${pinned}).`);
    } catch (error) {
      failures.push([pin.name, error.message]);
    }
  }

  const advisories = [];
  for (const { name, tool, check } of CHECKS) {
    try {
      if (name === "Tunnel" && !pins["Go, for the tunnel"]) throw new Error("go.mod's Go release couldn't be read.");
      const found = check(run, { go: pins["Go, for the tunnel"] }).sort((a, b) => a.line.localeCompare(b.line));
      advisories.push(`**${name}** (${tool}): ${found.length ? `${found.length} affecting it.` : "none."}`);
      for (const finding of found) {
        advisories.push(`- ${finding.line}`);
        lines.set(`advisory ${name} ${finding.id}`, `${name}: ${finding.line}`);
      }
      advisories.push("");
    } catch (error) {
      failures.push([`${name} (${tool})`, error.message]);
    }
  }
  for (const [name] of failures) lines.set(`failed ${name}`, `Couldn't check ${name}.`);

  const steps = where.repo ? `[Steps](${where.server}/${where.repo}/blob/HEAD/${DOCS})` : 'Steps: docs/technical.md, "Keeping up with upgrades"';
  const out = [
    `Security fixes within days, the rest in the monthly round. ${steps}.`,
    "",
    "## Releases",
    "",
    ...(rows.length ? ["| | Pinned | Newest | Out for | Security | Pin |", "|---|---|---|---|---|---|", ...rows, ""] : []),
    current.length ? `Up to date: ${current.join(", ")}.` : "",
    "",
    "## Advisories",
    "",
    ...advisories,
    ...(failures.length ? ["## Couldn't check", "", ...failures.map(([name, why]) => `- ${name}: ${why}`), ""] : []),
    `Checked ${today}${where.run ? ` by [this run](${where.run})` : ""}.`,
  ];
  return {
    markdown: out.join("\n").replace(/\n{3,}/g, "\n\n"),
    keys: [...lines.keys()].sort(),
    lines,
    failed: failures.length > 0,
    waiting: lines.size > 0,
  };
}

// GitHub refuses an issue or a comment longer than 65,536 characters.
const fit = (text) => (text.length > 60_000 ? `${text.slice(0, 60_000)}\n\nCut short here: the run's own page has all of it.` : text);

/** Keeps the one issue in step with `result`, through `api(method, path, body)` on the repository. */
export async function keepIssue(result, api) {
  let open;
  for (let page = 1; page <= 10 && !open; page++) {
    const issues = await api("GET", `/issues?state=open&per_page=100&page=${page}`);
    open = issues.find((issue) => !issue.pull_request && issue.user?.login === BOT && issue.body?.startsWith(MARKER));
    if (issues.length < 100) break;
  }
  const body = fit(`${MARKER} ${JSON.stringify(result.keys)} -->\n${result.markdown}`);
  if (!result.waiting) {
    if (!open) return "Nothing waiting, and no issue open.";
    await api("PATCH", `/issues/${open.number}`, { body, state: "closed", state_reason: "completed" });
    return `Nothing waiting: closed #${open.number}.`;
  }
  if (!open) {
    const made = await api("POST", "/issues", { title: TITLE, body });
    return `Opened #${made.number}.`;
  }
  let before = [];
  try {
    before = JSON.parse(open.body.slice(MARKER.length, open.body.indexOf("-->")));
  } catch {
    // An issue whose list can't be read has everything new in it.
  }
  const fresh = result.keys.filter((key) => !before.includes(key));
  await api("PATCH", `/issues/${open.number}`, { title: TITLE, body });
  if (fresh.length) await api("POST", `/issues/${open.number}/comments`, { body: fit(["New since the last check:", "", ...fresh.map((key) => `- ${result.lines.get(key)}`)].join("\n")) });
  return `Updated #${open.number}${fresh.length ? `, with ${fresh.length} new` : ""}.`;
}

// The network, for `ask`. A token, when there is one, is only ever sent to GitHub's API.
function asker(token) {
  const get = async (url, headers = {}) => {
    const response = await fetch(url, { headers: { "User-Agent": "uncloud-upgrades", ...headers }, signal: AbortSignal.timeout(60_000) });
    if (!response.ok) throw new Error(`${url} answered ${response.status}.`);
    return response;
  };
  const githubHeaders = { Accept: "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28", ...(token ? { Authorization: `Bearer ${token}` } : {}) };
  const cache = new Map();
  return {
    text: async (url) => (await get(url)).text(),
    github: (repo, wanted = []) => {
      const key = `${repo} ${wanted.join(" ")}`;
      if (!cache.has(key)) {
        cache.set(key, githubReleases(repo, wanted, async (page) => (await get(`https://api.github.com/repos/${repo}/releases?per_page=100&page=${page}`, githubHeaders)).json()));
      }
      return cache.get(key);
    },
  };
}

// No tool it runs needs GitHub's token, so none is given it.
function runner(command, args, { cwd = ".", env = {} } = {}) {
  const { GITHUB_TOKEN: _, ...rest } = process.env;
  const result = spawnSync(command, args, { cwd, env: { ...rest, ...env }, encoding: "utf8", maxBuffer: 1 << 28 });
  return { code: result.status, stdout: result.stdout ?? "", stderr: result.stderr || (result.error ? `${result.error.message}, in ${cwd}` : "") };
}

async function main(args) {
  process.chdir(runner("git", ["rev-parse", "--show-toplevel"]).stdout.trim() || ".");
  const { GITHUB_TOKEN: token, GITHUB_REPOSITORY: repo, GITHUB_SERVER_URL: server = "https://github.com", GITHUB_RUN_ID: runId } = process.env;
  const where = repo ? { repo, server, run: runId ? `${server}/${repo}/actions/runs/${runId}` : undefined } : {};
  const result = await report({ ask: asker(token), run: runner, read: (file) => readFileSync(file, "utf8"), now: new Date(), where });
  console.log(result.markdown);
  // The run's own page shows it too.
  if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, `${result.markdown}\n`);
  if (args.includes("--issue")) {
    if (!token || !repo) throw new Error("--issue needs GITHUB_TOKEN and GITHUB_REPOSITORY.");
    const api = async (method, path, body) => {
      const response = await fetch(`https://api.github.com/repos/${repo}${path}`, {
        method,
        headers: { Accept: "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28", Authorization: `Bearer ${token}`, "User-Agent": "uncloud-upgrades" },
        body: body && JSON.stringify(body),
        signal: AbortSignal.timeout(60_000),
      });
      if (!response.ok) throw new Error(`${method} ${path} answered ${response.status}.`);
      return response.json();
    };
    console.error(await keepIssue(result, api));
  }
  if (result.failed) {
    console.error("Some of it couldn't be checked; see \"Couldn't check\" above.");
    process.exitCode = 1;
  }
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) {
  main(process.argv.slice(2)).catch((error) => {
    console.error(error.message);
    process.exit(1);
  });
}
