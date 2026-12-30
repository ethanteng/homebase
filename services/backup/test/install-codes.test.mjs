// The operator's install codes for the Mac app. They're checked by the landing project
// (api/install-code.js), which shares nothing with this service but INSTALL_CODE_SECRET, so these
// check the two agree: a code made here is one that one accepts.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { readFile } from "node:fs/promises";
import { createInstallCode, idOf, ledgerToken, listInstallCodes, newInstallCode, recordPurchase, recordUse, setRevoked } from "../lib/install-codes.mjs";
import { createInstallCodeRoute, listInstallCodesRoute, recordPurchaseRoute, recordUseRoute, revokeInstallCodeRoute } from "../lib/routes.mjs";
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
    createdAt: NOW.toISOString(), firstUsedAt: null, lastUsedAt: null, uses: 0, revokedAt: null,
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
  assert.deepEqual(await landing.report("/api/ledger/install-codes", { code, session: "cs_live_a", email: "buyer@example.com" }, env, service), { recorded: true, used: false });
  const check = new Request("https://www.uncloud.life/api/install-code", { method: "POST", body: JSON.stringify({ code }) });
  assert.deepEqual(await (await landing.handle(check, env, service)).json(), { valid: true });

  const [listed] = await listInstallCodes(db, SECRET);
  assert.deepEqual([listed.code, listed.source, listed.email, listed.uses], [code, "purchase", "buyer@example.com", 1]);
  // What marking it redeemed in MailerLite goes by: whose it is, and that it has been used.
  assert.deepEqual(await landing.report("/api/ledger/install-codes/used", { code }, env, service), { recorded: true, revoked: false, email: "buyer@example.com" });
  assert.deepEqual(await landing.report("/api/ledger/install-codes", { code, session: "cs_live_a", email: "buyer@example.com" }, env, service), { recorded: true, used: true });
}));

test("a revoked code isn't counted, and the landing project is told it's revoked, until it's restored", () => withDatabase(async (db) => {
  const made = await createInstallCode(db, { secret: SECRET, note: "Sam Taylor", now: NOW });
  assert.deepEqual(await recordUse(db, { secret: SECRET, code: made.code, now: later(1) }), { revoked: false, email: null });

  const revoked = await setRevoked(db, { secret: SECRET, id: made.id, revoked: true, now: later(2) });
  assert.equal(revoked.revokedAt, later(2).toISOString());
  assert.equal(revoked.code, made.code);
  // Revoking again keeps the first time.
  assert.equal((await setRevoked(db, { secret: SECRET, id: made.id, revoked: true, now: later(3) })).revokedAt, later(2).toISOString());

  assert.deepEqual(await recordUse(db, { secret: SECRET, code: made.code, now: later(4) }), { revoked: true, email: null });
  const [afterRevoke] = await listInstallCodes(db, SECRET);
  assert.deepEqual([afterRevoke.uses, afterRevoke.lastUsedAt, afterRevoke.revokedAt], [1, later(1).toISOString(), later(2).toISOString()]);

  const restored = await setRevoked(db, { secret: SECRET, id: made.id, revoked: false, now: later(5) });
  assert.equal(restored.revokedAt, null);
  assert.deepEqual(await recordUse(db, { secret: SECRET, code: made.code, now: later(6) }), { revoked: false, email: null });
  assert.equal((await listInstallCodes(db, SECRET))[0].uses, 2);

  // A purchase's code can be revoked as well, before anybody has used it.
  const bought = landing.purchaseCode("cs_live_r", SECRET, true);
  await recordPurchase(db, { secret: SECRET, code: bought, session: "cs_live_r", email: "refund@example.com", now: later(7) });
  const [purchase] = await listInstallCodes(db, SECRET);
  await setRevoked(db, { secret: SECRET, id: purchase.id, revoked: true, now: later(8) });
  assert.deepEqual(await recordUse(db, { secret: SECRET, code: bought, now: later(9) }), { revoked: true, email: null });
  assert.equal((await listInstallCodes(db, SECRET))[0].uses, 0);

  for (const bad of [{ id: "nope", revoked: true }, { id: made.id, revoked: "yes" }, { id: undefined, revoked: true }]) {
    await assert.rejects(setRevoked(db, { secret: SECRET, ...bad, now: NOW }), refused(400, "bad_request"));
  }
  await assert.rejects(setRevoked(db, { secret: SECRET, id: "00000000-0000-0000-0000-000000000000", revoked: true, now: NOW }), refused(404, "not_found"));
}));

test("only the operator revokes, and the landing project then turns the code down", () => withDatabase(async (db) => {
  const env = { OPERATOR_TOKEN: OPERATOR, INSTALL_CODE_SECRET: SECRET };
  const made = await createInstallCode(db, { secret: SECRET, note: "Sam Taylor", now: NOW });
  const revoking = (token) => asking(token, { method: "PATCH", body: { id: made.id, revoked: true } });
  for (const token of [undefined, "guess", ledgerToken(SECRET)]) {
    await assert.rejects(revokeInstallCodeRoute(revoking(token), { db, env, now: NOW }), refused(401, "operator_only"));
  }
  const answer = await revokeInstallCodeRoute(revoking(OPERATOR), { db, env, now: later(1) });
  assert.equal(answer.status, 200);
  assert.equal((await answer.json()).installCode.revokedAt, later(1).toISOString());

  // The Mac app's check, as www.uncloud.life makes it, against this service.
  const service = async (url, options) => recordUseRoute(new Request(url, options), { db, env, now: later(2) });
  const asks = (code) => new Request("https://www.uncloud.life/api/install-code", { method: "POST", body: JSON.stringify({ code }) });
  assert.deepEqual(await (await landing.handle(asks(made.code), env, service)).json(), { valid: false });

  await revokeInstallCodeRoute(asking(OPERATOR, { method: "PATCH", body: { id: made.id, revoked: false } }), { db, env, now: later(3) });
  assert.deepEqual(await (await landing.handle(asks(made.code), env, service)).json(), { valid: true });
}));
