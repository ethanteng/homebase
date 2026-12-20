// Runs the nightly checks against IDrive e2 for real, through the service's own code: a quiet night, then
// one after a pretend household's host has done everything the checks look for. What would have been
// emailed is printed instead.
//
//   node --env-file=../../tools/idrive-spike/.env scripts/try-nightly.mjs [--keep]
//   node scripts/try-nightly.mjs --pretend
//
// It needs IDRIVE_RESELLER_TOKEN, and IDRIVE_REGION if not Oregon-2. It makes two accounts, the
// household's and the one the deletion check uses, both starting try-, and removes them at the end
// unless --keep. Its database is PGlite, in memory: nothing touches the service's own. --pretend uses
// the tests' pretend iDrive, to try the script itself.

import { parseArgs } from "node:util";
import { DeleteObjectCommand, PutObjectCommand, PutObjectLockConfigurationCommand } from "@aws-sdk/client-s3";
import { freshDatabase } from "../test/database.mjs";
import { fakeIdrive } from "../test/fake-idrive.mjs";
import { ready } from "../lib/db.mjs";
import { connectIdrive } from "../lib/idrive.mjs";
import { createInvite, redeemInvite } from "../lib/invites.mjs";
import { nightly } from "../lib/nightly.mjs";
import { hostStorageRoute } from "../lib/routes.mjs";

const { values: { keep, pretend } } = parseArgs({
  options: { keep: { type: "boolean", default: false }, pretend: { type: "boolean", default: false } },
});
const idrive = pretend ? fakeIdrive() : connectIdrive(process.env, { label: "try" });
if (!idrive) throw new Error("Set IDRIVE_RESELLER_TOKEN, for example with --env-file=../../tools/idrive-spike/.env.");

const DAY = 86_400_000;
let failed = 0;
const note = (what, passed, detail = "") => {
  if (!passed) failed += 1;
  console.log(`${passed ? "✓" : "✗"} ${what}${detail ? `: ${detail}` : ""}`);
};

const db = await ready(await freshDatabase());
const { code } = await createInvite(db, { note: "try-nightly" });
const joined = await redeemInvite(db, { code, name: "try-nightly" });

/** One night's calls, until there's nothing left to do, and the kinds of alert it raised. */
async function night(now) {
  const emails = [];
  const fetchImpl = async (_url, { body }) => { emails.push(JSON.parse(body)); return new Response("{}"); };
  for (let call = 0; call < 8; call += 1) {
    const { ran } = await nightly({ db, idrive, env: { MAILTRAP_TOKEN: "none", ALERT_EMAIL_TO: "nobody@example.com" }, now: new Date(now.getTime() + call * 60_000), fetchImpl });
    console.log(`  call ${call + 1}: ${JSON.stringify(ran.slice(2))}`);
    const { rows } = await db.query("select id from checks where finished_night is distinct from $1", [now.toISOString().slice(0, 10)]);
    if (!rows.length) break;
  }
  for (const { subject, text } of emails) console.log(`\n  ${subject}\n\n${text.replace(/^(?=.)/gm, "    ")}`);
  const { rows: alerts } = await db.query("select kind from alerts where last_at >= $1 order by kind", [now]);
  const { rows: undone } = await db.query("select id, problem from checks where finished_night is distinct from $1", [now.toISOString().slice(0, 10)]);
  note("Every check was finished", !undone.length, undone.map(({ id, problem }) => `${id}: ${problem}`).join("; "));
  return alerts.map((alert) => alert.kind);
}

try {
  let storage;
  for (let asked = 0; asked < 6 && !storage; asked += 1) {
    const answer = await hostStorageRoute(
      new Request("https://backup.example/api/host/storage", { method: "POST", headers: { authorization: `Bearer ${joined.credential}` } }),
      { db, idrive, env: {}, now: new Date() });
    if (answer.status === 201) ({ storage } = await answer.json());
  }
  if (!storage) throw new Error("The household still wasn't set up after six asks.");
  const { bucket: Bucket } = storage;
  const host = idrive.s3(new URL(storage.endpoint).host, storage);
  const write = (Key, more = {}) => host.send(new PutObjectCommand({ Bucket, Key, Body: "try", ChecksumAlgorithm: "CRC32", ...more }));
  for (const key of ["config", "keys/1", "data/1", "snapshots/1"]) await write(key);
  note("A household is set up, and its host has backed up", true, Bucket);

  // The two nights are today and tomorrow, as far as the service is told, so their checks both run.
  const tonight = new Date();
  console.log("\nA quiet night");
  const quiet = await night(tonight);
  note("Nothing was raised", !quiet.length, quiet.join(", "));

  console.log("\nA night after the host's key has been misused");
  await host.send(new PutObjectLockConfigurationCommand({
    Bucket, ObjectLockConfiguration: { ObjectLockEnabled: "Enabled", Rule: { DefaultRetention: { Mode: "COMPLIANCE", Days: 1 } } },
  }));
  await write("data/brief");
  await write("data/held", { ObjectLockMode: "COMPLIANCE", ObjectLockRetainUntilDate: new Date(Date.now() + 90 * DAY) });
  for (const Key of ["config", "snapshots/1"]) await host.send(new DeleteObjectCommand({ Bucket, Key }));
  const raised = await night(new Date(tonight.getTime() + DAY));
  const expected = ["bucket", "config", "long locks", "short locks", "snapshots"];
  note("Each was noticed, and nothing else", raised.join() === expected.join(), raised.join(", "));
} catch (error) {
  note("The trial stopped", false, error.message);
} finally {
  const { rows } = await db.query(
    "select account_email from households where account_email is not null union select account_email from service_storage where account_email is not null");
  for (const { account_email: email } of pretend ? [] : rows) {
    if (keep) {
      console.log(`\nKept ${email}. Remove it from the iDrive reseller console when you're done.`);
      continue;
    }
    try {
      await idrive.reseller.disableUser(email).catch(() => {});
      await idrive.reseller.removeUser(email);
      note("Removed the account", true, email);
    } catch (error) {
      note("Removing the account", error.code === "account_non_existant", `${email}: ${error.message}`);
    }
  }
  await db.close();
}

console.log(failed ? `\n${failed} check${failed === 1 ? "" : "s"} failed.` : "\nEverything checked out.");
process.exitCode = failed ? 1 : 0;
