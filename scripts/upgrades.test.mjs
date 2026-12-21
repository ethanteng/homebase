import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { PINS, TITLE, behind, dotnetFindings, githubReleases, goReleases, govulncheckFindings, jsonValues, keepIssue, npmAuditFindings, readPin, report } from "./upgrades.mjs";

const root = fileURLToPath(new URL("..", import.meta.url));
const pin = (name) => PINS.find((one) => one.name === name);

test("every pin is read from the file that holds it", () => {
  const read = (file) => readFileSync(root + file, "utf8");
  for (const one of PINS) assert.match(readPin(one, read), /^v?\d+\.\d+\.\d+$/, one.name);
  const goMod = read("tools/uncloud-tunnel/go.mod");
  assert.equal(readPin(pin("Go, for the tunnel"), read), (/^toolchain go(\S+)$/m.exec(goMod) ?? /^go (\S+)$/m.exec(goMod))[1]);
});

test("a pin that's missing, doubled or not a version is an error naming its file", () => {
  const syncthing = pin("Syncthing");
  const reading = (text) => () => text;
  assert.throws(() => readPin(syncthing, reading("version=v2.1.5\n")), /scripts\/fetch-syncthing\.sh should pin Syncthing once, and pins it 0 times/);
  assert.throws(() => readPin(syncthing, reading('syncthing_version="v2.1.5"\nsyncthing_version="v2.1.6"\n')), /pins it 2 times/);
  assert.throws(() => readPin(syncthing, reading('syncthing_version="latest"\n')), /"latest", which isn't a version/);
  assert.equal(readPin(syncthing, reading('# syncthing_version="v1.0.0" in a comment\nsyncthing_version="v2.1.5"\n')), "v2.1.5");
});

test("Go's pin is go.mod's toolchain line when it has one", () => {
  const go = pin("Go, for the tunnel");
  assert.equal(readPin(go, () => "module x\n\ngo 1.26.6\n"), "1.26.6");
  assert.equal(readPin(go, () => "module x\n\ngo 1.26.0\n\ntoolchain go1.26.6\n"), "1.26.6");
});

const release = (version, notes = "", date = "2026-12-01T10:00:00Z") => ({ version, tag: version, date, url: `https://example.com/${version}`, notes });

test("what's newer than a pin: the newest, the newest in its line, and every one mentioning security", () => {
  const releases = [release("2.2.0", "Faster."), release("2.1.7"), release("2.1.6", "Fixes CVE-2026-12345."), release("2.1.5"), release("2.1.4", "security")];
  const found = behind("v2.1.5", releases);
  assert.deepEqual(found.newer.map((one) => one.version), ["2.2.0", "2.1.7", "2.1.6"]);
  assert.equal(found.newest.version, "2.2.0");
  assert.equal(found.line.version, "2.1.7");
  assert.deepEqual(found.security.map((one) => one.version), ["2.1.6"]);
  assert.equal(behind("2.2.0", releases).newest, undefined);
  assert.equal(behind("2.1.7", releases.slice(0, 3)).line, undefined, "the newest in the line is only said when it isn't the newest");
  assert.throws(() => behind("2.1.9", releases), /2\.1\.9 isn't among its releases/);
});

// A page of 100 GitHub releases: these, then drafts to fill it.
const pageOf = (...tags) => [...tags.map((tag) => ({ tag_name: tag, published_at: "2026-12-01T00:00:00Z", html_url: `https://example.com/${tag}` })), ...Array.from({ length: 100 - tags.length }, () => ({ tag_name: "v0.0.1", draft: true }))];

test("GitHub's releases are read until the pinned one, past any older one before it", async () => {
  const pages = [pageOf("v2.2.0", "v2.0.9"), pageOf("v2.1.6-rc.1", "v2.1.5"), pageOf("v2.1.4")];
  const asked = [];
  const page = async (n) => (asked.push(n), pages[n - 1]);
  const found = await githubReleases("syncthing/syncthing", ["v2.1.5"], page);
  assert.deepEqual(asked, [1, 2], "a fix to an older line made after the pin isn't where the pin is");
  assert.deepEqual(found.map((one) => one.version), ["v2.2.0", "v2.0.9", "v2.1.5"], "drafts and release candidates left out");
  assert.equal(behind("v2.1.5", found).newest.version, "v2.2.0");

  asked.length = 0;
  await githubReleases("dani-garcia/bw_web_builds", ["v2.1.5", "v2.0.9"], page);
  assert.deepEqual(asked, [1, 2], "every version wanted");
  asked.length = 0;
  await githubReleases("dani-garcia/vaultwarden", [], page);
  assert.deepEqual(asked, [1], "only the newest wanted");
  asked.length = 0;
  await githubReleases("syncthing/syncthing", ["v9.9.9"], async (n) => (asked.push(n), pageOf("v2.2.0")));
  assert.deepEqual(asked, [1, 2, 3, 4, 5], "no more than five pages");
  await assert.rejects(githubReleases("x/y", [], async () => []), /x\/y has no releases this can read/);
});

test("Go's releases are read from go.dev's release history", () => {
  const html = `
    <h2 id="go1.27.0">go1.27.0 (released 2026-08-11)</h2>
    <h3 id="go1.27.minor">Minor revisions</h3>
    <p id="go1.27.1">
      go1.27.1
      (released 2026-09-02)
      includes
        security
        fixes to the <code>net/http</code> package.
    </p>
    <p id="go1.26.7">go1.26.7 (released 2026-08-19) includes fixes to the <code>net/http</code> package.</p>
    <h2 id="go1.20">go1.20 (released 2023-02-01)</h2>`;
  const found = goReleases(html);
  assert.deepEqual(found.map((one) => [one.version, one.date]), [["1.27.0", "2026-08-11"], ["1.27.1", "2026-09-02"], ["1.26.7", "2026-08-19"]]);
  assert.match(found[1].notes, /security fixes to the net\/http package/);
  assert.equal(found[1].url, "https://go.dev/doc/devel/release#go1.27.1");
  assert.throws(() => goReleases("<p>Moved.</p>"), /lists no Go releases/);
});

test("a stream of JSON documents is read one after another", () => {
  assert.deepEqual(jsonValues('{"a": "}{"}\n{\n "b": [1, {"c": "\\" ]"}]\n}'), [{ a: "}{" }, { b: [1, { c: '" ]' }] }]);
  assert.throws(() => jsonValues('{"a": 1'), /stops part way/);
});

const govulncheck = (...findings) =>
  [
    { config: { scanner_name: "govulncheck", go_version: "go1.26.6" } },
    { osv: { id: "GO-2026-1", summary: "Crash in net/http" } },
    { osv: { id: "GO-2026-2", summary: "Never called" } },
    ...findings.map((finding) => ({ finding })),
  ]
    .map((message) => JSON.stringify(message, null, 2))
    .join("\n");
const calledFinding = { osv: "GO-2026-1", fixed_version: "v1.26.9", trace: [{ module: "stdlib", version: "v1.26.6", package: "net/http", function: "Serve" }, { module: "x", function: "main" }] };

test("govulncheck's findings are those the code calls, once each", () => {
  const found = govulncheckFindings(
    govulncheck(
      calledFinding,
      calledFinding,
      { osv: "GO-2026-2", trace: [{ module: "golang.org/x/net", version: "v0.56.0", package: "golang.org/x/net/idna" }] },
      { osv: "GO-2026-2", trace: [{ module: "golang.org/x/net", version: "v0.56.0" }] },
    ),
  );
  assert.deepEqual(found, [{ id: "GO-2026-1", line: "[GO-2026-1](https://pkg.go.dev/vuln/GO-2026-1) stdlib v1.26.6, fixed in v1.26.9: Crash in net/http" }]);
  assert.deepEqual(govulncheckFindings(govulncheck()), []);
  assert.throws(() => govulncheckFindings('{"progress": {"message": "Scanning"}}'), /said nothing this can read/);
});

const npmAudit = (vulnerabilities = {}) => JSON.stringify({ auditReportVersion: 2, vulnerabilities, metadata: { vulnerabilities: { total: Object.keys(vulnerabilities).length } } });

test("npm audit's advisories are listed once each, and its errors are failures", () => {
  const advisory = { source: 1, name: "pg", title: "SQL injection", url: "https://github.com/advisories/GHSA-aaaa-bbbb-cccc", severity: "high", range: "<8.24.0" };
  const found = npmAuditFindings(
    npmAudit({
      pg: { name: "pg", severity: "high", via: [advisory], fixAvailable: true },
      "pg-pool": { name: "pg-pool", severity: "high", via: ["pg"], fixAvailable: false },
      other: { name: "other", severity: "high", via: [advisory], fixAvailable: true },
    }),
  );
  assert.deepEqual(found, [{ id: advisory.url, line: "[pg <8.24.0](https://github.com/advisories/GHSA-aaaa-bbbb-cccc), high: SQL injection" }]);
  assert.deepEqual(npmAuditFindings(npmAudit()), []);
  assert.throws(() => npmAuditFindings(JSON.stringify({ error: { code: "ENOLOCK", summary: "This command requires an existing lockfile." } })), /requires an existing lockfile/);
});

const dotnetList = (packages = []) =>
  JSON.stringify({ version: 1, projects: [{ path: "a.csproj", frameworks: [{ framework: "net10.0", topLevelPackages: packages, transitivePackages: packages }] }, { path: "b.csproj" }] });

test("dotnet's vulnerable packages are listed once each, and a project it can't read is a failure", () => {
  const vulnerable = { id: "MailKit", resolvedVersion: "5.0.0", vulnerabilities: [{ severity: "High", advisoryurl: "https://github.com/advisories/GHSA-1" }] };
  assert.deepEqual(dotnetFindings(dotnetList([vulnerable, { id: "Markdig", resolvedVersion: "1.8.0" }])), [
    { id: "MailKit 5.0.0 https://github.com/advisories/GHSA-1", line: "[MailKit 5.0.0](https://github.com/advisories/GHSA-1), high" },
  ]);
  assert.deepEqual(dotnetFindings(dotnetList()), []);
  assert.throws(() => dotnetFindings(JSON.stringify({ version: 1, problems: [{ level: "error", text: "No assets file was found." }], projects: [] })), /No assets file/);
  assert.throws(() => dotnetFindings(JSON.stringify({ version: 1, projects: [] })), /listed no projects/);
});

// The repository, the releases and the tools, as each test wants them.
const FILES = {
  "scripts/build-vaultwarden.sh": 'vaultwarden_version="1.38.0"\nweb_vault_version="v2026.11.5"\n',
  "scripts/fetch-syncthing.sh": 'syncthing_version="v2.1.5"\n',
  "scripts/fetch-restic.sh": 'restic_version="0.20.0"\n',
  "tools/uncloud-tunnel/go.mod": "module x\n\ngo 1.26.6\n",
};
const RELEASES = {
  "dani-garcia/vaultwarden": [release("1.38.0")],
  // v2026.12.0 is out, but no Vaultwarden carries it yet.
  "dani-garcia/bw_web_builds": [release("v2026.12.0"), release("v2026.11.6", "", "2026-12-15T00:00:00Z"), release("v2026.11.5")],
  "syncthing/syncthing": [release("v2.2.0", "## Security\nA fix.", "2026-12-08T00:00:00Z"), release("v2.1.5")],
  "restic/restic": [release("v0.20.0"), release("v0.19.1")],
};
const GO_HISTORY = '<p id="go1.26.6">go1.26.6 (released 2026-08-05)</p><p id="go1.26.7">go1.26.7 (released 2026-08-19) includes security fixes.</p>';
const TEXTS = {
  "https://raw.githubusercontent.com/dani-garcia/vaultwarden/1.38.0/docker/DockerSettings.yaml": '---\nvault_version: "v2026.11.6"\nvault_image_digest: "sha256:1"\n',
  "https://go.dev/doc/devel/release": GO_HISTORY,
};

function world({ files = FILES, releases = RELEASES, texts = TEXTS, tools = {} } = {}) {
  const runs = [];
  const answer = {
    go: () => ({ code: 0, stdout: "", stderr: "" }),
    govulncheck: () => ({ code: 0, stdout: govulncheck(calledFinding), stderr: "" }),
    npm: () => ({ code: 0, stdout: npmAudit(), stderr: "" }),
    dotnet: (args) => ({ code: 0, stdout: args[0] === "list" ? dotnetList() : "", stderr: "" }),
    ...tools,
  };
  return {
    runs,
    read: (file) => {
      if (!(file in files)) throw new Error(`ENOENT: ${file}`);
      return files[file];
    },
    ask: {
      github: async (repo) => releases[repo] ?? Promise.reject(new Error(`https://api.github.com/repos/${repo}/releases answered 403.`)),
      text: async (url) => texts[url] ?? Promise.reject(new Error(`${url} answered 404.`)),
    },
    run: (command, args, options = {}) => {
      runs.push({ command, args, ...options });
      const tool = command.endsWith("govulncheck") ? "govulncheck" : command.endsWith("dotnet.sh") ? "dotnet" : command;
      return answer[tool](args, options);
    },
    now: new Date("2026-12-21T12:00:00Z"),
  };
}

test("the report says what's behind, how long since, whether security is mentioned, and what the tools found", async () => {
  const here = world();
  const result = await report(here);
  assert.equal(result.failed, false);
  assert.equal(result.waiting, true);
  const row = (name) => result.markdown.split("\n").find((line) => line.startsWith(`| ${name} |`));
  assert.equal(row("Syncthing"), "| Syncthing | v2.1.5 | [v2.2.0](https://example.com/v2.2.0) | 13 days | [v2.2.0](https://example.com/v2.2.0) | `scripts/fetch-syncthing.sh` |");
  assert.match(row("Web vault"), /\| v2026\.11\.5 \| \[v2026\.11\.6\]/, "the web vault the newest Vaultwarden carries, not the newest there is");
  assert.match(row("Go, for the tunnel"), /\| 1\.26\.6 \| \[1\.26\.7\].* \| \[1\.26\.7\]/);
  assert.match(result.markdown, /Up to date: Vaultwarden 1\.38\.0, restic 0\.20\.0\./);
  assert.match(result.markdown, /\*\*Tunnel\*\* \(govulncheck\): 1 affecting it\.\n- \[GO-2026-1\]/);
  assert.match(result.markdown, /\*\*Web app\*\* \(npm audit\): none\./);
  assert.match(result.markdown, /\*\*Server and apps\*\* \(dotnet\): none\./);
  assert.doesNotMatch(result.markdown, /Couldn't check/);
  assert.deepEqual(result.keys, [
    "advisory Tunnel GO-2026-1",
    "release Go, for the tunnel 1.26.7",
    "release Syncthing v2.2.0",
    "release Web vault v2026.11.6",
  ]);
  assert.equal(result.lines.get("release Syncthing v2.2.0"), "Syncthing v2.2.0 is out, with security fixes (pinned v2.1.5).");

  // The tunnel is checked against the standard library of the Go it's built with.
  const scan = here.runs.find((one) => one.command.endsWith("govulncheck"));
  assert.deepEqual([scan.args, scan.cwd, scan.env.GOTOOLCHAIN], [["-format", "json", "./..."], "tools/uncloud-tunnel", "go1.26.6"]);
  assert.deepEqual(here.runs.filter((one) => one.command === "npm").map((one) => [one.cwd, one.args.join(" ")]), [
    ["src/homebase-web", "audit --omit=dev --json"],
    ["services/backup", "audit --omit=dev --json"],
  ]);
});

test("anything that can't be read or run is said, and fails the run", async () => {
  const { "restic/restic": _, ...releases } = RELEASES;
  const { "tools/uncloud-tunnel/go.mod": __, ...files } = FILES;
  const result = await report(world({ releases, files, tools: { npm: (args, { cwd }) => (cwd === "services/backup" ? { code: 1, stdout: '{"error": {"summary": "Network unreachable"}}', stderr: "" } : { code: 0, stdout: npmAudit(), stderr: "" }) } }));
  assert.equal(result.failed, true);
  assert.equal(result.waiting, true, "an issue stays open while anything can't be checked");
  const couldnt = result.markdown.slice(result.markdown.indexOf("## Couldn't check"));
  assert.match(couldnt, /- restic: https:\/\/api\.github\.com\/repos\/restic\/restic\/releases answered 403\./);
  assert.match(couldnt, /- Go, for the tunnel: ENOENT: tools\/uncloud-tunnel\/go\.mod/);
  assert.match(couldnt, /- Tunnel \(govulncheck\): go\.mod's Go release couldn't be read\./);
  assert.match(couldnt, /- Backup service \(npm audit\): npm audit: Network unreachable/);
  assert.doesNotMatch(result.markdown, /restic 0\.20\.0/, "nothing it couldn't check is called up to date");
  assert.ok(result.keys.includes("failed restic"));

  const broken = await report(world({ tools: { govulncheck: () => ({ code: 2, stdout: "", stderr: "loading packages: no Go files\n" }), dotnet: () => ({ code: null, stdout: "", stderr: "spawn ENOENT" }) } }));
  assert.match(broken.markdown, /- Tunnel \(govulncheck\): govulncheck exited 2: loading packages: no Go files/);
  assert.match(broken.markdown, /- Server and apps \(dotnet\): dotnet restore couldn't start: spawn ENOENT/);
});

test("a web vault no Vaultwarden release names, or no release carries, can't be checked", async () => {
  const unnamed = await report(world({ texts: { ...TEXTS, "https://raw.githubusercontent.com/dani-garcia/vaultwarden/1.38.0/docker/DockerSettings.yaml": "rust_version: 1.90\n" } }));
  assert.match(unnamed.markdown, /- Web vault: Vaultwarden 1\.38\.0's DockerSettings\.yaml names no web vault/);
  const missing = await report(world({ texts: { ...TEXTS, "https://raw.githubusercontent.com/dani-garcia/vaultwarden/1.38.0/docker/DockerSettings.yaml": 'vault_version: "v2027.1.0"\n' } }));
  assert.match(missing.markdown, /- Web vault: Vaultwarden 1\.38\.0 carries web vault v2027\.1\.0, which isn't among dani-garcia\/bw_web_builds's releases\./);
});

test("nothing behind and nothing found is a short report with nothing waiting", async () => {
  const result = await report(world({
    files: { ...FILES, "scripts/fetch-syncthing.sh": 'syncthing_version="v2.2.0"\n', "scripts/build-vaultwarden.sh": 'vaultwarden_version="1.38.0"\nweb_vault_version="v2026.11.6"\n', "tools/uncloud-tunnel/go.mod": "go 1.26.7\n" },
    tools: { govulncheck: () => ({ code: 0, stdout: govulncheck(), stderr: "" }) },
  }));
  assert.equal(result.waiting, false);
  assert.equal(result.failed, false);
  assert.doesNotMatch(result.markdown, /\| Pinned \|/);
  assert.match(result.markdown, /Up to date: Vaultwarden 1\.38\.0, Web vault v2026\.11\.6, Syncthing v2\.2\.0, restic 0\.20\.0, Go, for the tunnel 1\.26\.7\./);
});

// GitHub's issues, as far as keepIssue uses them.
function github(issues = []) {
  const calls = [];
  const api = async (method, path, body) => {
    calls.push([method, path, body]);
    if (method === "GET") return issues;
    if (method === "POST" && path === "/issues") return { number: 7 };
    return {};
  };
  return { api, calls, changes: () => calls.filter(([method]) => method !== "GET") };
}
const ours = (number, keys, extra = {}) => ({ number, user: { login: "github-actions[bot]" }, body: `<!-- upgrades ${JSON.stringify(keys)} -->\nOld report`, ...extra });
const waiting = (keys) => ({ markdown: "Report", keys, lines: new Map(keys.map((key) => [key, `Line for ${key}`])), waiting: keys.length > 0 });

test("the issue is opened when something is waiting, and only the bot's own issue is ever taken for it", async () => {
  const somebody = { number: 3, user: { login: "ethanteng" }, body: '<!-- upgrades [] -->\nCopied by hand' };
  const pull = { ...ours(4, []), pull_request: {} };
  const gh = github([somebody, pull, { number: 5, user: { login: "github-actions[bot]" }, body: "Something else" }]);
  assert.equal(await keepIssue(waiting(["release Syncthing v2.2.0"]), gh.api), "Opened #7.");
  assert.deepEqual(gh.changes(), [["POST", "/issues", { title: TITLE, body: '<!-- upgrades ["release Syncthing v2.2.0"] -->\nReport' }]]);
});

test("the open issue is kept up to date, with a comment only for what's new", async () => {
  const gh = github([ours(9, ["release Syncthing v2.2.0"])]);
  assert.equal(await keepIssue(waiting(["release Syncthing v2.2.0", "advisory Tunnel GO-2026-1"]), gh.api), "Updated #9, with 1 new.");
  assert.deepEqual(gh.changes(), [
    ["PATCH", "/issues/9", { title: TITLE, body: '<!-- upgrades ["release Syncthing v2.2.0","advisory Tunnel GO-2026-1"] -->\nReport' }],
    ["POST", "/issues/9/comments", { body: "New since the last check:\n\n- Line for advisory Tunnel GO-2026-1" }],
  ]);

  const quiet = github([ours(9, ["release Syncthing v2.2.0"])]);
  assert.equal(await keepIssue(waiting(["release Syncthing v2.2.0"]), quiet.api), "Updated #9.");
  assert.equal(quiet.changes().length, 1, "nothing new, no comment");
});

test("the issue is closed when nothing is waiting, and left alone when there isn't one", async () => {
  const gh = github([ours(9, ["release Syncthing v2.2.0"])]);
  assert.equal(await keepIssue(waiting([]), gh.api), "Nothing waiting: closed #9.");
  assert.deepEqual(gh.changes(), [["PATCH", "/issues/9", { body: "<!-- upgrades [] -->\nReport", state: "closed", state_reason: "completed" }]]);

  const none = github([]);
  assert.equal(await keepIssue(waiting([]), none.api), "Nothing waiting, and no issue open.");
  assert.deepEqual(none.changes(), []);
});

test("a report too long for GitHub is cut short, with the marker kept", async () => {
  const gh = github([]);
  const long = { ...waiting(["advisory Web app x"]), markdown: "x".repeat(70_000) };
  await keepIssue(long, gh.api);
  const [[, , { body }]] = gh.changes();
  assert.ok(body.length < 65_536);
  assert.match(body, /^<!-- upgrades \["advisory Web app x"\] -->\n/);
  assert.match(body, /Cut short here: the run's own page has all of it\.$/);
});
