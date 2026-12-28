// The nightly try at destroying a version whose lock has run out, on a bucket of the service's own:
// that it's told when a host's key can, that a night that shows nothing isn't taken for one that held,
// and that one account does for every night.

import { test } from "node:test";
import assert from "node:assert/strict";
import { at, quietly, result, withHouseholds } from "./nights.mjs";
import { fakeStripe } from "./fake-stripe.mjs";
import { hostStorageRoute } from "../lib/routes.mjs";
import { BUDGET } from "../lib/setup.mjs";

const own = (idrive) => [...idrive.users.values()].filter((user) => user.email.startsWith("household-deletion-check-"));
const bucketOf = (idrive) => [...idrive.buckets].find(([name]) => name.startsWith("uncloud-deletion-check-"))[1];

test("a key like a host's that can't destroy old versions is a quiet night, in one account that's kept", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [household], call, inbox }) => {
    const before = structuredClone(household.bucket.objects);
    assert.equal(result(await call(at(0)), "deletion check").result, "held");
    assert.equal(result(await call(at(0, 1)), "deletion check").result, "nothing to do");
    assert.equal(result(await call(at(1)), "deletion check").result, "held");

    assert.deepEqual(inbox, []);
    assert.equal(own(idrive).length, 1);
    assert.equal(idrive.count("createUser"), 1);
    assert.deepEqual(own(idrive)[0].keys, [], "no key is left");
    assert.deepEqual(bucketOf(idrive).objects, [], "nor anything it wrote");
    assert.deepEqual(household.bucket.objects, before, "and a household's bucket is never tried on");
    const { rows: [storage] } = await db.query("select * from service_storage");
    assert.equal(storage.account_email, own(idrive)[0].email);
  });
});

test("the key it tries with is made as a host's is", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ joined, account }], call }) => {
    const made = [];
    const create = idrive.reseller.createAccessKey;
    idrive.reseller.createAccessKey = (options) => { made.push(options); return create(options); };
    await call(at(0));
    const request = new Request("https://backup.example/api/host/storage", { method: "POST", headers: { authorization: `Bearer ${joined.credential}` } });
    assert.equal((await hostStorageRoute(request, { db, idrive, env: {}, now: at(0, 30) })).status, 201);

    const asked = ({ email, storage_dn, name, buckets, ...options }) => ({ ...options, buckets: buckets?.length });
    const tried = made.find((options) => options.name.startsWith("host-deletion-check-"));
    const given = made.find((options) => options.name === `host-${joined.host.id}`);
    assert.deepEqual(asked(tried), asked(given));
    assert.equal(account.keys.length, 1);
  });
});

test("a key that can destroy them is told at once, then weekly, and it's over once it can't", async () => {
  const options = { keepsVersions: false };
  await withHouseholds(1, async ({ db, idrive, call, inbox }) => {
    assert.equal(result(await call(at(0)), "deletion check").result, "destroyed");
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: a host's key can destroy old versions");
    assert.match(inbox[0].text, /^The service\n.*destroyed 3 of 3 versions whose lock had run out\./);
    for (let night = 1; night <= 7; night += 1) await call(at(night));
    assert.equal(inbox.length, 2);
    assert.match(inbox[1].subject, /, a repeat: /);

    idrive.keepVersions(true);
    await call(at(8));
    const { rows: [alert] } = await db.query("select cleared_at from alerts where kind = 'deletion'");
    assert.ok(alert.cleared_at);
  }, options);
});

test("a confirmed deletion failure is told even when taking back the temporary keys fails", async () => {
  await withHouseholds(0, async ({ db, idrive, call, inbox }) => {
    assert.equal(result(await call(at(-1)), "deletion check").result, "held");
    idrive.keepVersions(false);
    const remove = idrive.reseller.removeAccessKey;
    idrive.reseller.removeAccessKey = async (email, storageDn, keyId) => {
      if (email.startsWith("household-deletion-check-")) throw new Error("cannot take back the key");
      return remove(email, storageDn, keyId);
    };
    await quietly(async () => {
      assert.equal(result(await call(at(0)), "deletion check").result, "failed");
    });
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /destroyed 3 of 3 versions/);
    const { rows: [check] } = await db.query("select finished_night from checks where id = 'deletion'");
    assert.equal(check.finished_night, "2026-12-19");

    idrive.reseller.removeAccessKey = remove;
    assert.equal(result(await call(at(0, 6)), "deletion check").result, "destroyed");
    assert.equal(inbox.length, 1);
    assert.deepEqual(own(idrive)[0].keys, []);
  });
});

test("a night when nothing could be shown is tried again, and told after a second one", async () => {
  await withHouseholds(1, async ({ db, idrive, call, inbox }) => {
    await call(at(0));
    // The key without the option can't destroy anything either, so the other's being refused means nothing.
    const s3 = idrive.s3;
    idrive.s3 = (...connection) => {
      const client = s3(...connection);
      return { send: (command) => (command.constructor.name === "DeleteObjectCommand"
        ? Promise.reject(Object.assign(new Error("AccessDenied"), { name: "AccessDenied", $metadata: { httpStatusCode: 403 } }))
        : client.send(command)) };
    };
    const night = async (number) => {
      for (let minute = 0; minute < 30; minute += 1) await call(at(number, minute));
    };
    const said = await quietly(() => night(1));
    assert.equal(said.length, 3);
    assert.match(said[0], /so this shows nothing/);
    assert.deepEqual(inbox, []);

    await quietly(() => night(2));
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /^The service\nWhether a host's key can destroy old versions isn't getting checked: [^]*Last checked on 20 December 2026\./);
    const { rows: [check] } = await db.query("select finished_night from checks where id = 'deletion'");
    assert.equal(check.finished_night, "2026-12-20");
  });
});

const s3Error = (name, status) => Object.assign(new Error(name), { name, $metadata: { httpStatusCode: status } });
for (const [what, answer] of [
  ["no answer", () => Promise.reject(Object.assign(new Error("gone quiet"), { code: "ECONNRESET" }))],
  ["being told the key isn't known", () => Promise.reject(s3Error("InvalidAccessKeyId", 403))],
  ["being told it was done", async () => ({})],
  ["only one of the two being refused", async () => ({ Errors: [{ Code: "AccessDenied" }] })],
]) {
  test(`${what}, with nothing destroyed, isn't taken for a refusal`, async () => {
    await withHouseholds(1, async ({ idrive, call }) => {
      const s3 = idrive.s3;
      idrive.s3 = (...connection) => {
        const client = s3(...connection);
        return { send: (command) => (command.constructor.name === "DeleteObjectsCommand" ? answer() : client.send(command)) };
      };
      let done;
      const said = await quietly(async () => { done = await call(at(0)); });
      assert.equal(result(done, "deletion check").result, "failed");
      assert.match(said[0], /Nothing was destroyed, but not because it was refused/);
      assert.deepEqual(own(idrive)[0].keys, []);
    });
  });
}

test("making its account the first time can take several calls, and isn't begun twice", async (t) => {
  // Giving an account storage took iDrive up to 44 seconds.
  const slow = { onCall: (name) => { if (name === "enableUserRegion") t.mock.timers.setTime(Date.now() + 30_000); } };
  await withHouseholds(0, async ({ idrive, call, inbox }) => {
    const next = async (minute) => result(await call(at(0, minute), { until: Date.now() + 50_000 }), "deletion check").result;
    t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
    assert.equal(await next(0), "unfinished", "no time left for the bucket");
    t.mock.timers.reset();
    assert.equal(await next(1), "held");
    assert.equal(idrive.count("createUser"), 1);
    assert.equal(idrive.count("enableUserRegion"), 1);
    assert.equal(idrive.count("CreateBucket"), 1);
    assert.deepEqual(inbox, []);
  }, slow);
});

test("selling plans leaves both checks the time they need, and the plans get theirs", async () => {
  await withHouseholds(1, async ({ call }) => {
    const stripe = fakeStripe({ now: at(0) });
    const next = (minute) => call(at(0, minute), { stripe, until: Date.now() + BUDGET });
    const first = await next(0);
    assert.equal(result(first, "deletion check").result, "held");
    assert.equal(result(first, "household checks").finished, 1);
  });
  // However long the checks take, one call in three is the plans' own.
  await withHouseholds(1, async ({ db, call }) => {
    const stripe = fakeStripe({ now: at(0) });
    const done = await call(at(0, 2), { stripe, until: Date.now() + BUDGET });
    assert.ok(result(done, "plans"));
    assert.equal(result(done, "deletion check"), undefined);
    assert.equal((await db.query("select * from checks where finished_night is not null")).rows.length, 0);
  });
});
