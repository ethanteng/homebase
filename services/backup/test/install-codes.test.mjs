// The operator's install codes for the Mac app. They're checked by the landing project
// (api/install-code.js), which shares nothing with this service but INSTALL_CODE_SECRET, so these
// check the two agree: a code made here is one that one accepts.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { readFile } from "node:fs/promises";
import { newInstallCode } from "../lib/install-codes.mjs";
import { createInstallCodeRoute } from "../lib/routes.mjs";
import { ServiceError } from "../lib/http.mjs";

const require = createRequire(import.meta.url);
const landing = require("../../../api/install-code.js");
const { DOWNLOADS } = require("../../../api/stripe-webhook.js");

const SECRET = "install-code-secret";
const OPERATOR = "operator-token-for-tests";

const asking = (token) => new Request("https://backup.example/api/operator/install-codes", {
  method: "POST",
  headers: { ...(token ? { authorization: `Bearer ${token}` } : {}), "content-type": "application/json" },
  body: "{}",
});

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

test("only the operator gets a code, and only once the secret is set", async () => {
  const env = { OPERATOR_TOKEN: OPERATOR, INSTALL_CODE_SECRET: SECRET };
  await assert.rejects(createInstallCodeRoute(asking(), { env }), refused(401, "operator_only"));
  await assert.rejects(createInstallCodeRoute(asking("guess"), { env }), refused(401, "operator_only"));
  await assert.rejects(createInstallCodeRoute(asking(OPERATOR), { env: { OPERATOR_TOKEN: OPERATOR } }),
    refused(503, "no_install_code_secret"));
  // With no operator token set, nobody gets in, whatever they send.
  await assert.rejects(createInstallCodeRoute(asking("undefined"), { env: { INSTALL_CODE_SECRET: SECRET } }),
    refused(401, "operator_only"));

  const answer = await createInstallCodeRoute(asking(OPERATOR), { env });
  assert.equal(answer.status, 201);
  assert.equal(answer.headers.get("cache-control"), "no-store");
  const { code } = await answer.json();
  assert.ok(landing.isValid(code, SECRET));
});

test("the message the page makes links the same downloads as the purchase email", async () => {
  const script = await readFile(new URL("../public/admin/admin.js", import.meta.url), "utf8");
  for (const link of Object.values(DOWNLOADS)) assert.ok(script.includes(`"${link}"`), `admin page lacks ${link}`);
});
