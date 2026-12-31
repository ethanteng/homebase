"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const handler = require("./signup.js");
const { SIGNUPS_GROUP, CUSTOMERS_GROUP } = require("../lib/customer-list.js");

const ENV = { MAILERLITE_API_KEY: "ml-key" };
const SITE = { origin: "https://www.uncloud.life", host: "www.uncloud.life" };

/** Sends one signup, with MailerLite answering each request with the next of `statuses`. */
async function send(body, { statuses = [201], answer = {}, env = ENV, headers = SITE, method = "POST" } = {}) {
  const calls = [];
  const logs = [];
  const fetchImpl = async (url, options) => {
    calls.push({ url, options, body: JSON.parse(options.body) });
    const status = statuses[Math.min(calls.length, statuses.length) - 1];
    if (status === "down") throw new TypeError("fetch failed for dana@example.com");
    return { ok: status < 400, status, json: async () => answer };
  };
  const response = {
    headers: {},
    setHeader(name, value) { this.headers[name] = value; },
    status(code) { this.code = code; return this; },
    json(payload) { this.body = payload; return this; }
  };
  const original = console.error;
  console.error = (...args) => logs.push(args.join(" "));
  try {
    await handler({ method, headers, body }, response, env, fetchImpl);
  } finally {
    console.error = original;
  }
  return { ...response, calls, logs: logs.join("\n") };
}

test("a signup joins the signups group and no other, with what they were offered", async () => {
  const { code, body, calls, headers } = await send({ email: " dana@example.com " });
  assert.equal(code, 200);
  assert.deepEqual(body, { ok: true });
  assert.equal(headers["Cache-Control"], "no-store");
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "https://connect.mailerlite.com/api/subscribers");
  assert.equal(calls[0].options.headers.Authorization, "Bearer ml-key");
  assert.equal(calls[0].options.redirect, "error");
  assert.deepEqual(calls[0].body, {
    email: "dana@example.com", fields: { unc_signup_promo: "6-months free 1TB backup" }, groups: [SIGNUPS_GROUP], status: "active"
  });
  assert.notEqual(SIGNUPS_GROUP, CUSTOMERS_GROUP);
});

test("somebody already on the list gets the same answer", async () => {
  const again = await send({ email: "dana@example.com" }, { statuses: [200] });
  assert.equal(again.code, 200);
  assert.deepEqual(again.body, { ok: true });
});

test("an address that can't be right is turned down before MailerLite hears of it", async () => {
  for (const email of [undefined, "", "dana", "dana@example", "a@b.com,c@d.com", "dana@example.com\r\nBcc: x@y.com", `${"a".repeat(250)}@example.com`, { $ne: 1 }]) {
    const { code, body, calls } = await send({ email });
    assert.equal(code, 400, String(email));
    assert.equal(body.error, "Please check your email address.");
    assert.equal(calls.length, 0);
  }
});

test("an address MailerLite refuses is the visitor's to fix", async () => {
  const { code, body, calls } = await send({ email: "dana@example.com" }, { statuses: [422], answer: { errors: { email: ["Invalid."] } } });
  assert.equal(code, 400);
  assert.equal(body.error, "Please check your email address.");
  assert.equal(calls.length, 1);
  // Anything else it refuses, such as a group that's gone, is ours to fix, so it has to show in the log.
  const ours = await send({ email: "dana@example.com" }, { statuses: [422], answer: { errors: { "groups.0": ["Invalid."] } } });
  assert.equal(ours.code, 502);
  assert.match(ours.logs, /responded 422/);
});

test("unusual but real addresses are accepted", async () => {
  for (const email of ["o'brien@example.com", "dana+uncloud@example.co.uk", "dana@example.xn--p1ai"]) {
    assert.equal((await send({ email })).code, 200, email);
  }
});

test("MailerLite is tried twice, and a failure is never called saved or logged with the address", async () => {
  assert.equal((await send({ email: "dana@example.com" }, { statuses: [500, 201] })).code, 200);
  assert.equal((await send({ email: "dana@example.com" }, { statuses: ["down", 201] })).code, 200);
  for (const statuses of [[500], [429], ["down"], [401]]) {
    const { code, body, logs } = await send({ email: "dana@example.com" }, { statuses });
    assert.equal(code, 502, String(statuses));
    assert.ok(body.error && !body.ok);
    assert.match(logs, /A signup wasn't added/);
    assert.doesNotMatch(logs, /dana|ml-key/);
  }
});

test("without the key, as on a Preview, nothing is sent and the visitor is told", async () => {
  const { code, calls, logs } = await send({ email: "dana@example.com" }, { env: {} });
  assert.equal(code, 502);
  assert.equal(calls.length, 0);
  assert.match(logs, /MAILERLITE_API_KEY/);
});

test("bots, other sites, other methods and unreadable bodies add nobody", async () => {
  const email = "dana@example.com";
  const bot = await send({ email, website: "https://spam.example" });
  assert.equal(bot.code, 200);
  const cases = [
    [bot, 200],
    [await send({ email }, { headers: { ...SITE, origin: "https://elsewhere.example" } }), 403],
    [await send({ email }, { method: "GET" }), 405],
    [await send("not json"), 400],
    [await send(`{"email":"${email}","x":"${"x".repeat(3000)}"}`), 400],
    [await send([email]), 400],
    [await send(undefined), 400]
  ];
  for (const [result, code] of cases) {
    assert.equal(result.code, code);
    assert.equal(result.calls.length, 0);
  }
  const preview = { origin: "https://homebase-abc.vercel.app", host: "homebase-abc.vercel.app" };
  assert.equal((await send(`{"email":"${email}"}`, { headers: preview })).code, 200);
});
