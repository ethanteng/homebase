// The operator's install codes for the Mac app. They're checked by the landing project
// (api/install-code.js), which shares nothing with this service but INSTALL_CODE_SECRET, so these
// check the two agree: a code made here is one that one accepts.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { readFile } from "node:fs/promises";
import { createInstallCode, idOf, ledgerToken, listInstallCodes, newInstallCode, recordPurchase, recordUse } from "../lib/install-codes.mjs";
import { createInstallCodeRoute, listInstallCodesRoute, recordPurchaseRoute, recordUseRoute } from "../lib/routes.mjs";
import { ServiceError } from "../lib/http.mjs";
import { ready } from "../lib/db.mjs";
import { freshDatabase } from "./database.mjs";

const require = createRequire(import.meta.url);
const landing = require("../../../api/install-code.js");
const { DOWNLOADS } = require("../../../api/stripe-webhook.js");

const SECRET = "install-code-secret";
const OPERATOR = "operator-token-for-tests";
const NOW = new Date("2026-11-29T12:00:00Z");

const asking = (token, { method = "POST", body = {} } = {}) => new Request("https://backup.example/api/operator/install-codes", {
  method,
  headers: { ...(token ? { authorization: `Bearer ${token}` } : {}), "content-type": "application/json" },
  body: method === "GET" ? undefined : JSON.stringify(body),
});

async function withDatabase(run) {
  const db = await freshDatabase();
  try {
    await run(await ready(db));
  } finally {
    await db.close();
  }
}

const refused = (status, code) => (error) => error instanceof ServiceError && error.status === status && error.code === code;

test("a code made here is new each time and one www.uncloud.life accepts, with the same secret only", () => {
  const code = newInstallCode(SECRET);
  assert.match(code, /^([2-9A-HJ-NP-Z]{4}-){3}[2-9A-HJ-NP-Z]{4}$/);
  assert.notEqual(newInstallCode(SECRET), code);
  assert.ok(landing.isValid(code, SECRET));
  assert.ok(!landing.isValid(code, "another secret"));
  // And the same characters for the same bytes, the way the landing project writes them.
  const bytes = landing.decode(code);
  assert.equal(landing.encode(bytes), code);
  assert.equal(landing.codeFor(bytes.subarray(0, 5), SECRET), code);
  assert.throws(() => newInstallCode(""));
});

test("only the operator makes or lists codes, and only once the secret is set", () => withDatabase(async (db) => {
  const env = { OPERATOR_TOKEN: OPERATOR, INSTALL_CODE_SECRET: SECRET };
  for (const route of [createInstallCodeRoute, listInstallCodesRoute]) {
    const method = route === listInstallCodesRoute ? "GET" : "POST";
    await assert.rejects(route(asking(undefined, { method }), { db, env, now: NOW }), refused(401, "operator_only"));
    await assert.rejects(route(asking("guess", { method }), { db, env, now: NOW }), refused(401, "operator_only"));
    await assert.rejects(route(asking(OPERATOR, { method }), { db, env: { OPERATOR_TOKEN: OPERATOR }, now: NOW }),
      refused(503, "no_install_code_secret"));
    // With no operator token set, nobody gets in, whatever they send.
    await assert.rejects(route(asking("undefined", { method }), { db, env: { INSTALL_CODE_SECRET: SECRET }, now: NOW }),
      refused(401, "operator_only"));
  }

  const answer = await createInstallCodeRoute(asking(OPERATOR, { body: { note: " Sam Taylor " } }), { db, env, now: NOW });
  assert.equal(answer.status, 201);
  assert.equal(answer.headers.get("cache-control"), "no-store");
  const made = await answer.json();
  assert.ok(landing.isValid(made.code, SECRET));
  assert.equal(made.note, "Sam Taylor");

  const listed = await listInstallCodesRoute(asking(OPERATOR, { method: "GET" }), { db, env, now: NOW });
  assert.equal(listed.status, 200);
  assert.deepEqual((await listed.json()).installCodes, [{
    id: made.id, code: made.code, source: "manual", note: "Sam Taylor", email: null, session: null,
    createdAt: NOW.toISOString(), firstUsedAt: null, lastUsedAt: null, uses: 0,
  }]);
}));

test("each code made is listed, newest first, made again from an id that opens nothing alone", () => withDatabase(async (db) => {
  const first = await createInstallCode(db, { secret: SECRET, note: "Sam Taylor", now: NOW });
  const second = await createInstallCode(db, { secret: SECRET, note: "   ", now: new Date(NOW.getTime() + 60_000) });
  assert.equal(second.note, null);
  assert.notEqual(first.code, second.code);

  const list = await listInstallCodes(db, SECRET);
  assert.deepEqual(list.map((made) => [made.code, made.note]), [[second.code, null], [first.code, "Sam Taylor"]]);
  for (const made of list) assert.ok(landing.isValid(made.code, SECRET));

  // What's kept is the id alone: no code, and nothing in the table checks out without the secret.
  const { rows } = await db.query("select * from install_codes");
  const kept = JSON.stringify(rows);
  for (const made of list) {
    assert.ok(!kept.includes(made.code));
    assert.ok(!kept.includes(made.code.replaceAll("-", "")));
  }
  assert.deepEqual(rows.map((row) => row.code_id).sort(),
    [first.code, second.code].map((code) => landing.decode(code).subarray(0, 5).toString("hex")).sort());

  await assert.rejects(createInstallCode(db, { secret: SECRET, note: "x".repeat(201), now: NOW }), refused(400, "bad_request"));
  await assert.rejects(createInstallCode(db, { secret: SECRET, note: 42, now: NOW }), refused(400, "bad_request"));
}));

test("the message the page makes links the same downloads as the purchase email", async () => {
  const script = await readFile(new URL("../public/admin/admin.js", import.meta.url), "utf8");
  for (const link of Object.values(DOWNLOADS)) assert.ok(script.includes(`"${link}"`), `admin page lacks ${link}`);
});

const later = (minutes) => new Date(NOW.getTime() + minutes * 60_000);

test("the landing project's token and checks agree with these, and come from the secret alone", () => {
  assert.equal(ledgerToken(SECRET), landing.ledgerToken(SECRET));
  assert.notEqual(ledgerToken(SECRET), ledgerToken("another secret"));
  assert.ok(!ledgerToken(SECRET).includes(SECRET));
  const live = landing.purchaseCode("cs_live_a", SECRET, true);
  assert.equal(idOf(live, SECRET), landing.decode(live).subarray(0, 5).toString("hex"));
  assert.equal(idOf(live.toLowerCase().replaceAll("-", " "), SECRET), idOf(live, SECRET));
  assert.equal(idOf(landing.purchaseCode("cs_live_a", SECRET, false), SECRET), null);
  assert.equal(idOf(live, "another secret"), null);
  assert.equal(idOf("nonsense", SECRET), null);
});

test("every code is listed with where it came from, and whether and when the app accepted it", () => withDatabase(async (db) => {
  const manual = await createInstallCode(db, { secret: SECRET, note: "Sam Taylor", now: NOW });
  const bought = landing.purchaseCode("cs_live_a", SECRET, true);
  await recordPurchase(db, { secret: SECRET, code: bought, session: "cs_live_a", email: "buyer@example.com", now: later(1) });
  // Stripe delivering the same event again changes nothing.
  await recordPurchase(db, { secret: SECRET, code: bought, session: "cs_live_a", email: "buyer@example.com", now: later(2) });

  await recordUse(db, { secret: SECRET, code: bought.toLowerCase(), now: later(10) });
  await recordUse(db, { secret: SECRET, code: bought, now: later(20) });
  // One emailed before codes were recorded, or while the backup service couldn't be reached.
  const missed = landing.purchaseCode("cs_live_b", SECRET, true);
  await recordUse(db, { secret: SECRET, code: missed, now: later(30) });

  const list = await listInstallCodes(db, SECRET);
  assert.deepEqual(list.map((made) => [made.code, made.source, made.note, made.email, made.session, made.firstUsedAt, made.lastUsedAt, made.uses]), [
    [missed, "unknown", null, null, null, later(30).toISOString(), later(30).toISOString(), 1],
    [bought, "purchase", null, "buyer@example.com", "cs_live_a", later(10).toISOString(), later(20).toISOString(), 2],
    [manual.code, "manual", "Sam Taylor", null, null, null, null, 0],
  ]);

  // A code first heard of when it was used, reported as a purchase later, becomes the purchase's.
  await recordPurchase(db, { secret: SECRET, code: missed, session: "cs_live_b", email: "late@example.com", now: later(40) });
  const [now] = await listInstallCodes(db, SECRET);
  assert.deepEqual([now.code, now.source, now.email, now.uses, now.createdAt], [missed, "purchase", "late@example.com", 1, later(30).toISOString()]);

  // Nothing that isn't a live code made with this secret is recorded.
  for (const code of ["K7QM-3XPD-9TWA-HF2R", landing.purchaseCode("cs_test_a", SECRET, false), landing.purchaseCode("cs_live_c", "another secret", true), 42]) {
    await assert.rejects(recordUse(db, { secret: SECRET, code, now: NOW }), refused(400, "not_an_install_code"));
    await assert.rejects(recordPurchase(db, { secret: SECRET, code, session: "cs_live_c", now: NOW }), refused(400, "not_an_install_code"));
  }
  await assert.rejects(recordPurchase(db, { secret: SECRET, code: bought, session: "", now: NOW }), refused(400, "bad_request"));
  assert.equal((await listInstallCodes(db, SECRET)).length, 3);
}));

test("only the landing project, with its token, records a purchase or a use", () => withDatabase(async (db) => {
  const env = { OPERATOR_TOKEN: OPERATOR, INSTALL_CODE_SECRET: SECRET };
  const code = landing.purchaseCode("cs_live_a", SECRET, true);
  for (const [route, body] of [[recordPurchaseRoute, { code, session: "cs_live_a" }], [recordUseRoute, { code }]]) {
    for (const token of [undefined, OPERATOR, SECRET, ledgerToken("another secret")]) {
      await assert.rejects(route(asking(token, { body }), { db, env, now: NOW }), refused(401, "landing_only"));
    }
    await assert.rejects(route(asking(ledgerToken(SECRET), { body }), { db, env: { OPERATOR_TOKEN: OPERATOR }, now: NOW }),
      refused(503, "no_install_code_secret"));
    const answer = await route(asking(ledgerToken(SECRET), { body }), { db, env, now: NOW });
    assert.equal(answer.status, 200);
  }
  // And the landing project's token isn't the operator's.
  await assert.rejects(listInstallCodesRoute(asking(ledgerToken(SECRET), { method: "GET" }), { db, env, now: NOW }), refused(401, "operator_only"));
}));

test("what the landing project sends is what this service records", () => withDatabase(async (db) => {
  const env = { INSTALL_CODE_SECRET: SECRET };
  const routes = {
    "/api/ledger/install-codes": recordPurchaseRoute,
    "/api/ledger/install-codes/used": recordUseRoute,
  };
  // The backup service as the landing project reaches it: each request to its route.
  const service = async (url, options) => {
    const { pathname } = new URL(url);
    return routes[pathname](new Request(url, options), { db, env, now: NOW });
  };
  const code = landing.purchaseCode("cs_live_a", SECRET, true);
  assert.equal(await landing.report("/api/ledger/install-codes", { code, session: "cs_live_a", email: "buyer@example.com" }, env, service), true);
  const check = new Request("https://www.uncloud.life/api/install-code", { method: "POST", body: JSON.stringify({ code }) });
  assert.deepEqual(await (await landing.handle(check, env, service)).json(), { valid: true });

  const [listed] = await listInstallCodes(db, SECRET);
  assert.deepEqual([listed.code, listed.source, listed.email, listed.uses], [code, "purchase", "buyer@example.com", 1]);
}));
