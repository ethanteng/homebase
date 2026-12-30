"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const { POST, handle, ALPHABET, codeFor, purchaseCode, isValid, decode, encode, ledgerToken } = require("./install-code.js");

const SECRET = "install-code-secret";
const CONFIGURED = { INSTALL_CODE_SECRET: SECRET };
const FORMAT = /^([2-9A-HJ-NP-Z]{4}-){3}[2-9A-HJ-NP-Z]{4}$/;

const quiet = (fn) => async (...args) => {
  const { error } = console;
  console.error = () => {};
  try { return await fn(...args); } finally { console.error = error; }
};

/** The backup service, as the check reports to it: answering as told, and keeping what it was sent. */
function ledger(answer = { ok: true, status: 200 }) {
  const calls = [];
  const fetchImpl = async (url, options) => {
    calls.push({ url, options, body: JSON.parse(options.body) });
    if (answer instanceof Error) throw answer;
    const said = answer.said;
    return { ok: answer.ok, status: answer.status, ...(said === undefined ? {} : { json: async () => said }) };
  };
  fetchImpl.calls = calls;
  return fetchImpl;
}

function check(body) {
  return new Request("https://www.uncloud.life/api/install-code", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: typeof body === "string" ? body : JSON.stringify(body)
  });
}

test("a code is sixteen characters nobody misreads, and comes back as the bytes it was made from", () => {
  assert.equal(ALPHABET.length, 32);
  for (const character of "01IO") assert.ok(!ALPHABET.includes(character));
  for (let i = 0; i < 50; i++) {
    const bytes = crypto.randomBytes(10);
    const code = encode(bytes);
    assert.match(code, FORMAT);
    assert.deepEqual(decode(code), bytes);
  }
  assert.equal(encode(Buffer.alloc(10)), "2222-2222-2222-2222");
  assert.equal(encode(Buffer.alloc(10, 255)), "ZZZZ-ZZZZ-ZZZZ-ZZZZ");
});

test("a code made with the secret checks out, typed any way, and one with any other tag doesn't", () => {
  const code = codeFor(crypto.randomBytes(5), SECRET);
  assert.match(code, FORMAT);
  assert.ok(isValid(code, SECRET));
  assert.ok(isValid(code.toLowerCase(), SECRET));
  assert.ok(isValid(` ${code.replaceAll("-", "")} `, SECRET));
  assert.ok(isValid(code.replaceAll("-", " "), SECRET));

  assert.ok(!isValid(code, "another secret"));
  assert.ok(!isValid(code, ""));
  // One character off, anywhere.
  for (let at = 0; at < code.length; at++) {
    if (code[at] === "-") continue;
    const other = ALPHABET[(ALPHABET.indexOf(code[at]) + 1) % ALPHABET.length];
    assert.ok(!isValid(code.slice(0, at) + other + code.slice(at + 1), SECRET), `changed at ${at}`);
  }
  for (const bad of ["", "K7QM-3XPD-9TWA", `${code}-2222`, code.replace(/^./, "0"), null, 42, undefined]) {
    assert.ok(!isValid(bad, SECRET), String(bad));
  }
});

test("a purchase always gets the same code, its own, and only live mode's checks out", () => {
  const live = purchaseCode("cs_live_a", SECRET, true);
  assert.equal(purchaseCode("cs_live_a", SECRET, true), live);
  assert.notEqual(purchaseCode("cs_live_b", SECRET, true), live);
  assert.ok(isValid(live, SECRET));

  const testMode = purchaseCode("cs_live_a", SECRET, false);
  assert.match(testMode, FORMAT);
  assert.ok(!isValid(testMode, SECRET));
});

test("POST says whether a code is good", async () => {
  const good = purchaseCode("cs_live_a", SECRET, true);
  let res = await handle(check({ code: good }), CONFIGURED, ledger());
  assert.equal(res.status, 200);
  assert.equal(res.headers.get("cache-control"), "no-store");
  assert.deepEqual(await res.json(), { valid: true });

  for (const code of [purchaseCode("cs_live_a", SECRET, false), "K7QM-3XPD-9TWA-HF2R", "not a code"]) {
    res = await handle(check({ code }), CONFIGURED, ledger());
    assert.equal(res.status, 200, code);
    assert.deepEqual(await res.json(), { valid: false }, code);
  }
});

test("a request that isn't a code is refused, and so is one too big to be one", async () => {
  for (const body of ["", "not json", "[]", "null", JSON.stringify({ code: 42 }), JSON.stringify({}), JSON.stringify({ code: "x".repeat(2000) })]) {
    const res = await handle(check(body), CONFIGURED, ledger());
    assert.equal(res.status, 400, body.slice(0, 40));
  }
});

test("unconfigured, it says so rather than calling every code wrong", quiet(async () => {
  const res = await handle(check({ code: "K7QM-3XPD-9TWA-HF2R" }), {}, ledger());
  assert.equal(res.status, 503);
}));

test("a code the app accepts is reported to the backup service, and only that", async () => {
  const good = purchaseCode("cs_live_a", SECRET, true);
  const reported = ledger();
  await handle(check({ code: good.toLowerCase() }), CONFIGURED, reported);
  assert.equal(reported.calls.length, 1);
  const [{ url, options, body }] = reported.calls;
  assert.equal(url, "https://backup.uncloud.life/api/ledger/install-codes/used");
  assert.equal(options.method, "POST");
  assert.equal(options.redirect, "error");
  assert.equal(options.headers.Authorization, `Bearer ${ledgerToken(SECRET)}`);
  assert.ok(!options.headers.Authorization.includes(SECRET));
  assert.deepEqual(body, { code: good.toLowerCase() });

  const wrong = ledger();
  await handle(check({ code: "K7QM-3XPD-9TWA-HF2R" }), CONFIGURED, wrong);
  await handle(check({ code: purchaseCode("cs_live_a", SECRET, false) }), CONFIGURED, wrong);
  assert.equal(wrong.calls.length, 0);

  // A different address for the backup service, as a Preview might use; anything but https is ignored.
  const elsewhere = ledger();
  await handle(check({ code: good }), { ...CONFIGURED, INSTALL_CODE_LEDGER_URL: "https://backup-preview.example/x" }, elsewhere);
  assert.equal(elsewhere.calls[0].url, "https://backup-preview.example/api/ledger/install-codes/used");
  const plain = ledger();
  await handle(check({ code: good }), { ...CONFIGURED, INSTALL_CODE_LEDGER_URL: "http://backup.example" }, plain);
  assert.equal(plain.calls[0].url, "https://backup.uncloud.life/api/ledger/install-codes/used");
});

test("a code the operator revoked is turned down; one the backup service says nothing about isn't", quiet(async () => {
  const good = purchaseCode("cs_live_a", SECRET, true);
  const answer = async (said) => (await handle(check({ code: good }), CONFIGURED, ledger({ ok: true, status: 200, said }))).json();
  assert.deepEqual(await answer({ recorded: false, revoked: true }), { valid: false });
  assert.deepEqual(await answer({ recorded: true, revoked: false }), { valid: true });
  assert.deepEqual(await answer({ recorded: true }), { valid: true });
  assert.deepEqual(await answer(null), { valid: true });
  assert.deepEqual(await answer("revoked"), { valid: true });
}));

test("the backup service being down or refusing never changes the answer", quiet(async () => {
  const good = purchaseCode("cs_live_a", SECRET, true);
  for (const answer of [new Error("ECONNREFUSED"), { ok: false, status: 503 }, { ok: false, status: 401 }]) {
    const res = await handle(check({ code: good }), CONFIGURED, ledger(answer));
    assert.equal(res.status, 200);
    assert.deepEqual(await res.json(), { valid: true });
  }
}));

/** The backup service saying whose code it is, and MailerLite with (or without) that person. */
function redeeming({ email = "buyer+uncloud@example.com", subscriber, status = 200, changed = 200 }) {
  const calls = [];
  const fetchImpl = async (url, options) => {
    if (url.startsWith("https://backup.uncloud.life/")) {
      return { ok: true, status: 200, json: async () => ({ recorded: true, revoked: false, email }) };
    }
    calls.push({ url, method: options.method, body: options.body && JSON.parse(options.body), key: options.headers.Authorization });
    const answered = options.method === "GET" ? status : changed;
    return { ok: answered < 400, status: answered, json: async () => ({ data: subscriber }) };
  };
  fetchImpl.calls = calls;
  return fetchImpl;
}

test("a buyer's code is marked redeemed in MailerLite when the app first accepts it, and their email isn't given away", async () => {
  const code = purchaseCode("cs_live_a", SECRET, true);
  const env = { ...CONFIGURED, MAILERLITE_API_KEY: "ml-key" };
  const subscriber = { id: "42", fields: { unc_activation_code: code, unc_activation_code_redeemed: 0 } };
  const fetchImpl = redeeming({ subscriber });
  const res = await handle(check({ code: code.toLowerCase().replaceAll("-", "") }), env, fetchImpl);
  assert.deepEqual(await res.json(), { valid: true });
  const base = "https://connect.mailerlite.com/api/subscribers";
  assert.deepEqual(fetchImpl.calls, [
    { url: `${base}/buyer%2Buncloud%40example.com`, method: "GET", body: undefined, key: "Bearer ml-key" },
    { url: `${base}/42`, method: "PUT", body: { fields: { unc_activation_code_redeemed: 1 } }, key: "Bearer ml-key" }
  ]);

  // Nothing to change: already marked, a newer purchase's code there, or none, or nobody there at all.
  for (const answer of [
    { subscriber: { id: "42", fields: { ...subscriber.fields, unc_activation_code_redeemed: 1 } } },
    { subscriber: { id: "42", fields: { ...subscriber.fields, unc_activation_code: purchaseCode("cs_live_b", SECRET, true) } } },
    { subscriber: { id: "42", fields: { unc_activation_code: null, unc_activation_code_redeemed: null } } },
    { status: 404 }
  ]) {
    const unchanged = redeeming(answer);
    assert.deepEqual(await (await handle(check({ code }), env, unchanged)).json(), { valid: true });
    assert.deepEqual(unchanged.calls.map(({ method }) => method), ["GET"]);
  }

  // A code that wasn't bought has nobody to look up, and without a key nobody is.
  for (const [settings, answer] of [[env, { email: null }], [CONFIGURED, { subscriber }]]) {
    const unasked = redeeming(answer);
    await handle(check({ code }), settings, unasked);
    assert.equal(unasked.calls.length, 0);
  }
});

test("MailerLite failing never stops a buyer setting up", quiet(async () => {
  const code = purchaseCode("cs_live_a", SECRET, true);
  const env = { ...CONFIGURED, MAILERLITE_API_KEY: "ml-key" };
  const subscriber = { id: "42", fields: { unc_activation_code: code } };
  for (const answer of [{ status: 503 }, { status: 401 }, { subscriber: null }, { subscriber, changed: 500 }]) {
    const res = await handle(check({ code }), env, redeeming(answer));
    assert.equal(res.status, 200);
    assert.deepEqual(await res.json(), { valid: true });
  }
}));

test("an unreadable MailerLite response cannot put buyer data in the logs", async (t) => {
  const error = t.mock.method(console, "error", () => {});
  const code = purchaseCode("cs_live_a", SECRET, true);
  const email = "buyer@example.com";
  const env = { ...CONFIGURED, MAILERLITE_API_KEY: "ml-key" };
  const res = await handle(check({ code }), env, async (url) => {
    if (url.startsWith("https://backup.uncloud.life/")) return Response.json({ revoked: false, email });
    return new Response(email);
  });
  assert.deepEqual(await res.json(), { valid: true });
  assert.equal(error.mock.callCount(), 1);
  const logged = error.mock.calls[0].arguments.join(" ");
  assert.ok(!logged.includes(email));
});

test("on Vercel, POST reads process.env, not the event the runtime passes as its second argument", async () => {
  const saved = { secret: process.env.INSTALL_CODE_SECRET, fetch: globalThis.fetch };
  process.env.INSTALL_CODE_SECRET = SECRET;
  globalThis.fetch = ledger();
  try {
    const res = await POST(check({ code: purchaseCode("cs_live_a", SECRET, true) }), { waitUntil() {} });
    assert.deepEqual(await res.json(), { valid: true });
    assert.equal(globalThis.fetch.calls.length, 1);
  } finally {
    globalThis.fetch = saved.fetch;
    if (saved.secret === undefined) delete process.env.INSTALL_CODE_SECRET;
    else process.env.INSTALL_CODE_SECRET = saved.secret;
  }
});
