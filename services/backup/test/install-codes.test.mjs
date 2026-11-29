// The operator's install codes for the Mac app. They're checked by the landing project
// (api/install-code.js), which shares nothing with this service but INSTALL_CODE_SECRET, so these
// check the two agree: a code made here is one that one accepts.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { readFile } from "node:fs/promises";
import { createInstallCode, listInstallCodes, newInstallCode } from "../lib/install-codes.mjs";
import { createInstallCodeRoute, listInstallCodesRoute } from "../lib/routes.mjs";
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
  assert.deepEqual((await listed.json()).installCodes, [{ id: made.id, code: made.code, note: "Sam Taylor", createdAt: NOW.toISOString() }]);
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
