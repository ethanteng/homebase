import assert from "node:assert/strict";
import { mkdtemp, readFile, rm, stat, writeFile } from "node:fs/promises";
import http from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { addressOf, Answer, Link, LONGEST, Refused } from "../link.js";

/** An Uncloud that answers with what a test gives it, and a Link to it. */
async function uncloud(t, answer) {
  const asked = [];
  const server = http.createServer(async (request, response) => {
    let body = "";
    for await (const chunk of request) body += chunk;
    const call = { path: request.url, key: request.headers.authorization, body: body ? JSON.parse(body) : null };
    asked.push(call);
    const [status, said] = await answer(call, asked.length);
    if (status === 0) return request.socket.destroy();
    response.writeHead(status, { "content-type": "application/json", ...(status === 302 ? { location: "http://127.0.0.1:1/" } : {}) });
    response.end(typeof said === "string" ? said : JSON.stringify(said));
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const folder = await mkdtemp(join(tmpdir(), "uncloud-link-"));
  t.after(async () => { server.closeAllConnections(); server.close(); await rm(folder, { recursive: true, force: true }); });
  const file = join(folder, "uncloud", "link.json");
  // Exercise real request/response handling without changing certificate trust in the test process.
  const fetch = globalThis.fetch;
  const origin = `http://127.0.0.1:${server.address().port}`;
  t.mock.method(globalThis, "fetch", (input, options) => {
    const url = new URL(input);
    assert.equal(url.origin, "https://home.example");
    return fetch(origin + url.pathname + url.search, options);
  });
  const make = (code = "K7PM-4XQD") => new Link({ url: "https://home.example/", code, file });
  return { asked, file, make };
}

test("only takes an address the key is safe to be sent to", () => {
  assert.equal(addressOf(" https://home.example.ts.net/ "), "https://home.example.ts.net");
  assert.equal(addressOf("https://mini.local:5210"), "https://mini.local:5210");
  for (const wrong of [
    "http://home.example.com", "http://192.168.1.20:5210", "http://mini.local:5210", "http://127.0.0.1:5210",
    "http://[::1]:5210", "ftp://mini.local", "https://me:pass@home.example.com", "home.example.com", "", null,
  ])
    assert.throws(() => addressOf(wrong));
});

test("connects once, with a key kept before it's sent and readable by nobody else", async (t) => {
  let kept;
  const { asked, file, make } = await uncloud(t, async (call, count) => {
    kept ??= JSON.parse(await readFile(file, "utf8")).key;
    // The first answer goes missing.
    return count === 1 ? [0] : [200, { connected: true }];
  });
  const link = make();
  await link.connect();
  assert.equal(asked.length, 2);
  assert.equal(asked[0].body.key, kept);
  assert.equal(asked[1].body.key, kept);
  assert.equal(link.key, kept);
  assert.equal((await stat(file)).mode & 0o777, 0o600);
  // Started again, it's still connected; with another code, it's another connection.
  await make().connect();
  assert.equal(asked.length, 2);
  await make("AAAA-BBBB").connect();
  assert.notEqual(asked[2].body.key, kept);
});

test("a malformed saved link stays untouched and is not replaced with a new key", async (t) => {
  const { asked, file, make } = await uncloud(t, () => [200, { connected: true }]);
  await make().connect();
  const valid = await readFile(file, "utf8");
  for (const malformed of [valid.slice(0, -1), JSON.stringify({ ...JSON.parse(valid), connected: "true" })]) {
    await writeFile(file, malformed);
    await assert.rejects(make().connect(), /Couldn't read the saved Uncloud link/);
    assert.equal(await readFile(file, "utf8"), malformed);
    assert.equal(asked.length, 1);
  }
  await writeFile(file, valid);
  const restarted = make();
  await restarted.connect();
  assert.equal(restarted.key, JSON.parse(valid).key);
});

test("gives up only when Uncloud itself says no", async (t) => {
  const { asked, make } = await uncloud(t, (call, count) => (count === 1 ? [404, "<html>no such site</html>"] : [404, { uncloud: true, detail: "That code has run out." }]));
  await assert.rejects(make().connect(), (error) => error instanceof Refused && error.message === "That code has run out.");
  assert.equal(asked.length, 2);
});

test("never sends the key to where it's redirected", async (t) => {
  const { make } = await uncloud(t, () => [302, {}]);
  const link = make();
  link.key = "secret";
  await assert.rejects(link.send("GET", "/openclaw/next"));
});

test("asks with what it last saw, passes on what there is, and stops when it's disconnected", async (t) => {
  const { asked, make } = await uncloud(t, (call, count) => (count === 1
    ? [200, { seen: "a.1", messages: ["m1"], stops: ["m0"], decisions: [{ id: "x", allow: true }, { id: "y", allow: "yes" }] }]
    : [401, { uncloud: true, detail: "Not connected." }]));
  const link = make();
  const got = [];
  await assert.rejects(link.listen({ message: (id) => got.push(id), stop: (id) => got.push(`stop ${id}`), decision: (id, allow) => got.push(`${id} ${allow}`) },
    new AbortController().signal), Refused);
  assert.deepEqual(got, ["m1", "stop m0", "x true", "y false"]);
  assert.match(asked[1].path, /seen=a\.1&/);
});

test("a message that isn't there to be taken is nothing to answer", async (t) => {
  const { make } = await uncloud(t, () => [409, { uncloud: true, detail: "Not waiting." }]);
  assert.equal(await make().take("m1"), null);
});

test("sends what's written so far without flooding, then the whole of it, then the end", async (t) => {
  const { asked, make } = await uncloud(t, () => [200, {}]);
  const answer = new Answer(make(), "m1");
  for (let i = 1; i <= 50; i++) answer.partial({ text: "word ".repeat(i) });
  await answer.whole("All of it.");
  await answer.whole("And another.");
  await answer.end("done");
  const said = asked.filter((call) => call.path === "/openclaw/say").map((call) => call.body);
  assert.ok(said.length <= 4, `${said.length} were sent`);
  const wholes = said.filter((each) => each.done);
  assert.deepEqual(wholes.map((each) => each.text), ["All of it.", "And another."]);
  assert.notEqual(wholes[0].id, wholes[1].id);
  assert.ok(said.every((each) => each.to === "m1"));
  assert.equal(asked.at(-1).path, "/openclaw/finish");
  assert.equal(asked.at(-1).body.how, "done");
});

test("half of an emoji is never sent", async (t) => {
  const { asked, make } = await uncloud(t, () => [200, {}]);
  await make().tell("a".repeat(LONGEST - 1) + "\u{1F600}");
  assert.equal(asked[0].body.text.length, LONGEST);
  assert.ok(asked[0].body.text.isWellFormed());
});

test("what was said whole isn't said again by what's told of late", async (t) => {
  const { asked, make } = await uncloud(t, () => [200, {}]);
  const answer = new Answer(make(), "m1");
  await answer.whole("The first part.");
  answer.partial({ text: "The first part." });
  answer.partial({ text: "The first" });
  await answer.sending;
  assert.equal(asked.length, 1);
  answer.partial({ text: "The first part.\n\nAnd the next" });
  await answer.end("done");
  const said = asked.filter((call) => call.path === "/openclaw/say").map((call) => call.body.text);
  assert.deepEqual(said, ["The first part.", "And the next"]);
});
