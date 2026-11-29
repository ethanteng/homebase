"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const { POST, handle, ALPHABET, codeFor, purchaseCode, isValid, decode, encode } = require("./install-code.js");

const SECRET = "install-code-secret";
const CONFIGURED = { INSTALL_CODE_SECRET: SECRET };
const FORMAT = /^([2-9A-HJ-NP-Z]{4}-){3}[2-9A-HJ-NP-Z]{4}$/;

const quiet = (fn) => async (...args) => {
  const { error } = console;
  console.error = () => {};
  try { return await fn(...args); } finally { console.error = error; }
};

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
  let res = await handle(check({ code: good }), CONFIGURED);
  assert.equal(res.status, 200);
  assert.equal(res.headers.get("cache-control"), "no-store");
  assert.deepEqual(await res.json(), { valid: true });

  for (const code of [purchaseCode("cs_live_a", SECRET, false), "K7QM-3XPD-9TWA-HF2R", "not a code"]) {
    res = await handle(check({ code }), CONFIGURED);
    assert.equal(res.status, 200, code);
    assert.deepEqual(await res.json(), { valid: false }, code);
  }
});

test("a request that isn't a code is refused, and so is one too big to be one", async () => {
  for (const body of ["", "not json", "[]", "null", JSON.stringify({ code: 42 }), JSON.stringify({}), JSON.stringify({ code: "x".repeat(2000) })]) {
    const res = await handle(check(body), CONFIGURED);
    assert.equal(res.status, 400, body.slice(0, 40));
  }
});

test("unconfigured, it says so rather than calling every code wrong", quiet(async () => {
  const res = await handle(check({ code: "K7QM-3XPD-9TWA-HF2R" }), {});
  assert.equal(res.status, 503);
}));

test("on Vercel, POST reads process.env, not the event the runtime passes as its second argument", async () => {
  const saved = process.env.INSTALL_CODE_SECRET;
  process.env.INSTALL_CODE_SECRET = SECRET;
  try {
    const res = await POST(check({ code: purchaseCode("cs_live_a", SECRET, true) }), { waitUntil() {} });
    assert.deepEqual(await res.json(), { valid: true });
  } finally {
    if (saved === undefined) delete process.env.INSTALL_CODE_SECRET;
    else process.env.INSTALL_CODE_SECRET = saved;
  }
});
