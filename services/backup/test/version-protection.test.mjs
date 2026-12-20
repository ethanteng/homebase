import assert from "node:assert/strict";
import { test } from "node:test";
import { storageAnswer } from "../scripts/version-protection.mjs";

const versions = [{ Key: "try/one", VersionId: "1" }, { Key: "try/two", VersionId: "2" }];
const denied = (version) => ({ ...version, Code: "AccessDenied" });

test("a version deletion is refused only when the store said access was denied", async () => {
  const response = async (error) => storageAnswer(async () => { throw error; }, versions);
  assert.equal((await response(Object.assign(new Error("denied"), { name: "AccessDenied", $metadata: { httpStatusCode: 403 } }))).refused, true);
  assert.equal((await response(Object.assign(new Error("connection reset"), { code: "ECONNRESET" }))).refused, false);
  assert.equal((await response(Object.assign(new Error("service unavailable"), { $metadata: { httpStatusCode: 503 } }))).refused, false);
  assert.equal((await response(Object.assign(new Error("denied locally"), { name: "AccessDenied" }))).refused, false);
});

test("a batch deletion must refuse every version, with no missing or unrelated denials", async () => {
  const response = async (Errors) => storageAnswer(async () => ({ Errors }), versions);
  assert.equal((await response(versions.map(denied))).refused, true);
  assert.equal((await response([denied(versions[0])])).refused, false);
  assert.equal((await response([denied(versions[0]), denied({ ...versions[1], VersionId: "wrong" })])).refused, false);
  assert.equal((await response([denied(versions[0]), { ...versions[1], Code: "InternalError" }])).refused, false);
  const accepted = await response([]);
  assert.equal(accepted.refused, false);
  assert.equal(accepted.accepted, true);
});
