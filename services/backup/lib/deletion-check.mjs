// Every night, whether disable_delete_version still does what it says (docs/backup.md, "When a lock
// runs out"). Most of a backup is older than its lock, and that one option on a host's key is then all
// that keeps the key from destroying it. It didn't hold in October 2026 and did in December, and
// nobody said it had changed, so it's tried: on a bucket of the service's own, never a household's.

import { DeleteObjectCommand, DeleteObjectsCommand, ListBucketsCommand, ListObjectsV2Command, PutObjectCommand } from "@aws-sdk/client-s3";
import { setTimeout as wait } from "node:timers/promises";
import { clear, raise } from "./alerts.mjs";
import { before, claimCheck, failCheck, finishCheck, leaveCheck, saveCheck } from "./checks.mjs";
import { freshKey, removeKeysNamed } from "./idrive.mjs";
import { errorLabel, untilWorks, versionsUnder } from "./s3.mjs";
import { hasStorage, makeStorage, problemIn } from "./setup.mjs";

/** Two keys made and waited for, locks of ten seconds run out, and what's left counted. */
const TRYING_NEEDS = 40_000;
const FOLDER = "check/";

export async function checkDeletion(db, idrive, { now, until }) {
  const check = await claimCheck(db, now, { own: true });
  if (!check) return { result: "nothing to do" };
  try {
    const storage = await before(until, () => ownStorage(db, idrive, check, until));
    // The account is made once and kept, and the first time that's most of a call.
    if (!hasStorage(storage) || Date.now() + TRYING_NEEDS > until) {
      await leaveCheck(db, check);
      return { result: "unfinished" };
    }
    const { destroyed, of } = await withKeys(idrive, storage, until, (keys) => tryDestroying(keys, storage.bucket, idrive.briefly));
    if (destroyed) {
      await raise(db, {
        kind: "deletion",
        said: `A key with disable_delete_version destroyed ${destroyed} of ${of} versions whose lock had run out. Any host's key can now do that to the older part of its backup.`,
      }, now);
    }
    await finishCheck(db, check, now);
    await clear(db, { kinds: ["deletion", "unchecked"], since: now }, now);
    return { result: destroyed ? "destroyed" : "held" };
  } catch (error) {
    console.error(`Checking a host's key can't destroy versions: ${problemIn(error)}`);
    await failCheck(db, check, now, problemIn(error)).catch(() => {});
    return { result: "failed" };
  }
}

/** The service's own account and bucket, made the way a household's are, as far as there's time for. */
async function ownStorage(db, idrive, check, until) {
  const { rows: [storage] } = await db.query("select * from service_storage");
  return makeStorage(storage, idrive, {
    until,
    remember: async (made) => {
      const { rows: [row] } = await db.query(
        `update service_storage set account_email = coalesce($2, account_email), region = coalesce($3, region),
           storage_dn = coalesce($4, storage_dn), bucket = coalesce($5, bucket)
         where id = $1 returning *`,
        [storage.id, made.account_email ?? null, made.region ?? null, made.storage_dn ?? null, made.bucket ?? null]);
      await saveCheck(db, check, {});
      return row;
    },
  });
}

/** Two keys for as long as `work` takes: one as a host's is made, and one without the option. */
async function withKeys(idrive, storage, until, work) {
  const account = { email: storage.account_email, storageDn: storage.storage_dn };
  const names = { host: `host-${storage.id}`, control: `control-${storage.id}` };
  const made = async (name, options, probe) => {
    const s3 = idrive.s3(storage.storage_dn, await freshKey(idrive.reseller, account, name, options));
    await untilWorks(() => s3.send(probe), idrive.patience);
    return s3;
  };
  let result;
  let problem;
  try {
    result = await before(until, async () => {
      const [host, control] = await Promise.all([
        // What issueHostKey asks for (setup.mjs); a test holds the two together.
        made(names.host, {
          permissions: 2,
          buckets: [storage.bucket],
          disable_delete_bucket: true,
          disable_delete_version: true,
          bypass_governance_retention: false,
        }, new ListObjectsV2Command({ Bucket: storage.bucket, MaxKeys: 1 })),
        made(names.control, { permissions: 2 }, new ListBucketsCommand({})),
      ]);
      return work({ host, control });
    });
  } catch (error) {
    problem = error;
  }
  try {
    await before(until + 4_000, async () => {
      for (const name of Object.values(names)) await removeKeysNamed(idrive.reseller, account, name);
    });
  } catch (error) {
    problem ??= error;
  }
  if (problem) throw problem;
  return result;
}

/**
 * Writes a few versions locked for seconds, waits for the locks to run out, and tries to destroy them:
 * one with the control key, which has to work or the rest shows nothing, then one by itself and two
 * together with a key like a host's. A version that's gone was destroyed, whatever the store said. One
 * that's still there only held if the store refused: no answer, or one about the key and not what it
 * asked, would leave it there as well.
 */
async function tryDestroying({ host, control }, Bucket, { lock, margin }) {
  const until = new Date(Date.now() + lock);
  const write = async (name) => {
    const { VersionId } = await control.send(new PutObjectCommand({
      Bucket, Key: FOLDER + name, Body: "check", ChecksumAlgorithm: "CRC32", ObjectLockMode: "COMPLIANCE", ObjectLockRetainUntilDate: until,
    }));
    return { Key: FOLDER + name, VersionId };
  };
  const [unguarded, alone, ...together] = await Promise.all(["control", "alone", "together-1", "together-2"].map(write));
  await wait(Math.max(0, until - Date.now()) + margin);

  const left = async (versions) => {
    const { versions: there } = await versionsUnder(control, Bucket, FOLDER);
    return versions.filter((version) => there.some((found) => found.VersionId === version.VersionId)).length;
  };
  const allowed = await answer(() => control.send(new DeleteObjectCommand({ Bucket, ...unguarded })));
  if (await left([unguarded])) {
    throw new Error(`A key without disable_delete_version couldn't destroy a version either (${allowed}), so this shows nothing.`);
  }
  const tried = [alone, ...together];
  const said = [
    await answer(() => host.send(new DeleteObjectCommand({ Bucket, ...alone }))),
    await answer(() => host.send(new DeleteObjectsCommand({ Bucket, Delete: { Objects: together } })), together.length),
  ];
  const destroyed = tried.length - await left(tried);
  if (!destroyed && said.some((one) => one !== REFUSED)) {
    throw new Error(`Nothing was destroyed, but not because it was refused (${said.join(", then ")}), so this shows nothing.`);
  }

  // What held is cleared away, along with anything left by a night that was cut short.
  const { versions, markers } = await versionsUnder(control, Bucket, FOLDER);
  for (const { Key, VersionId } of [...versions, ...markers]) {
    await control.send(new DeleteObjectCommand({ Bucket, Key, VersionId }))
      .catch((error) => console.error(`Clearing away ${Key}: ${errorLabel(error)}`));
  }
  return { destroyed, of: tried.length };
}

const REFUSED = "AccessDenied";

/** What the store said to a deletion: REFUSED if it refused every one of `count` versions. */
async function answer(action, count = 1) {
  try {
    const { Errors = [] } = await action();
    const codes = new Set(Errors.map((error) => error.Code));
    if (codes.size === 1 && codes.has(REFUSED) && Errors.length === count) return REFUSED;
    return Errors.length ? `${Errors.length} of ${count} turned down: ${[...codes].join(", ")}` : "accepted";
  } catch (error) {
    return error?.name === REFUSED ? REFUSED : errorLabel(error);
  }
}
