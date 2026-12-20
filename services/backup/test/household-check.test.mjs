// The nightly look at each household's bucket, against a real Postgres (PGlite) and a pretend iDrive:
// what's noticed, what's put right, what the operator is told, and that every household gets its turn
// however long it takes and whatever goes wrong with another.

import { test } from "node:test";
import assert from "node:assert/strict";
import { at, backUp, quietly, result, withHouseholds } from "./nights.mjs";
import { ListBucketsCommand } from "@aws-sdk/client-s3";
import { before, withKeys } from "../lib/checks.mjs";
import { checkHouseholds } from "../lib/household-check.mjs";
import { LOCK_DAYS } from "../lib/protection.mjs";

const checks = async (db) => (await db.query("select * from checks where household_id is not null order by id")).rows;
const weaker = { ObjectLockEnabled: "Enabled", Rule: { DefaultRetention: { Mode: "COMPLIANCE", Days: 1 } } };
const until = (when) => ({ lock: { Mode: "COMPLIANCE", RetainUntilDate: new Date(when) } });

test("a quiet night looks at every household once, tells nobody anything, and leaves no key behind", async () => {
  await withHouseholds(4, async ({ db, idrive, households, call, inbox }) => {
    const done = await call(at(0));

    assert.deepEqual(result(done, "household checks"), { job: "household checks", finished: 4, unfinished: 0, failed: 0 });
    assert.deepEqual(inbox, []);
    assert.equal((await db.query("select * from alerts")).rows.length, 0);
    for (const { account } of households) assert.deepEqual(account.keys, []);

    idrive.calls.length = 0;
    assert.equal(result(await call(at(0, 1)), "household checks").finished, 0);
    assert.deepEqual(idrive.calls, [], "there's nothing left to do that night");
    assert.equal(result(await call(at(1)), "household checks").finished, 4);
  });
});

test("a changed bucket is put right and the operator told, as a repeat if it happens again the next night", async () => {
  await withHouseholds(2, async ({ households: [changed, other], call, inbox }) => {
    changed.bucket.lock = structuredClone(weaker);
    changed.bucket.rules = [{ ID: "host-was-here", Status: "Enabled", Filter: { Prefix: "" }, Expiration: { Days: 1 } }];

    await call(at(0));

    assert.equal(changed.bucket.lock.Rule.DefaultRetention.Days, LOCK_DAYS);
    assert.deepEqual(changed.bucket.rules.map((rule) => rule.ID), ["uncloud-expire-old-versions"]);
    assert.equal(inbox.length, 1);
    assert.deepEqual(inbox[0].to, [{ email: "operator@example.com" }]);
    assert.equal(inbox[0].subject, "Uncloud Backup: a bucket's protection was changed");
    assert.match(inbox[0].text, new RegExp(`^Household ${changed.id}\n`));
    assert.match(inbox[0].text, /the default lock is 1 days, not 30 days; .*a rule expires current objects\. It's been put right\./);
    assert.ok(!inbox[0].text.includes(other.id));
    assert.ok(!/uncloud\.life|AKFAKE|secret-|mailtrap-value/.test(inbox[0].text), "no address, key or token");

    await call(at(0, 1));
    assert.equal(inbox.length, 1, "told once that night");

    changed.bucket.lock = structuredClone(weaker);
    changed.bucket.rules = [{ ID: "host-was-here", Status: "Enabled", Filter: { Prefix: "" }, Expiration: { Days: 1 } }];
    await call(at(1));
    assert.equal(inbox.length, 2);
    assert.equal(inbox[1].subject, "Uncloud Backup, a repeat: a bucket's protection was changed");
    assert.match(inbox[1].text, /A repeat, first sent on 20 December 2026\./);

    await call(at(2));
    assert.equal(inbox.length, 2, "a good night says nothing");
    changed.bucket.versioning = "Suspended";
    await call(at(3));
    assert.equal(inbox[2].subject, "Uncloud Backup: a bucket's protection was changed", "after a good night it's news again");
  });
});

test("a change is told even when it can't be put right, and putting it right is tried again", async () => {
  await withHouseholds(1, async ({ idrive, households: [{ bucket }], call, inbox }) => {
    bucket.lock = structuredClone(weaker);
    idrive.failOnce("PutObjectLockConfiguration");

    await quietly(() => call(at(0)));

    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /the default lock is 1 days, not 30 days\. Putting it right failed: /);
    assert.equal(bucket.lock.Rule.DefaultRetention.Days, 1);

    await call(at(0, 1));
    assert.equal(bucket.lock.Rule.DefaultRetention.Days, 1, "not at once");
    await call(at(0, 6));
    assert.equal(bucket.lock.Rule.DefaultRetention.Days, LOCK_DAYS);
    assert.match(inbox.at(-1).text, /It's been put right\./);
  });
});

test("a bucket that takes the settings but doesn't keep them is said to be still wrong", async () => {
  let keeps = true;
  const storesLock = (config) => (keeps ? config : structuredClone(weaker));
  await withHouseholds(1, async ({ households: [{ bucket }], call, inbox }) => {
    keeps = false;
    bucket.lock = structuredClone(weaker);
    await call(at(0));
    assert.match(inbox[0].text, /still reads back wrong: the default lock is 1 days, not 30 days\./);
  }, { storesLock });
});

test("a new version locked for too long is told once, then weekly until its lock is over, found again or not", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ id, bucket }], call, inbox }) => {
    await call(at(0));
    idrive.write(bucket, "data/held", { at: at(0, 600), ...until("2027-03-01T00:00:00Z") });

    await call(at(1));
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: something is locked past its 30 days");
    assert.match(inbox[0].text, new RegExp(`^Household ${id}\n`));
    assert.match(inbox[0].text, /1 version found, 1 of them new, locked as late as 1 March 2027\./);

    for (let night = 2; night <= 7; night += 1) await call(at(night));
    assert.equal(inbox.length, 1, "not every night");
    // Older ones are only sampled, so a night that misses it mustn't end it.
    bucket.objects = bucket.objects.filter((object) => object.key !== "data/held");
    await call(at(8));
    assert.equal(inbox.length, 2);
    assert.equal(inbox[1].subject, "Uncloud Backup, a repeat: something is locked past its 30 days");

    await call(at(80));
    const { rows: [alert] } = await db.query("select cleared_at from alerts where kind = 'long locks'");
    assert.ok(alert.cleared_at, "over, once its date has passed");
  });
});

test("an old version's lock pushed out is found by the sample, and pushed out further is news", async () => {
  await withHouseholds(1, async ({ households: [{ bucket }], call, inbox }) => {
    // Few enough that the sample takes them all.
    bucket.objects = bucket.objects.filter((object) => object.key === "config" || object.at > at(-4));
    await call(at(0));
    const config = bucket.objects.find((object) => object.key === "config");
    config.lock.RetainUntilDate = new Date("2036-01-01T00:00:00Z");

    await call(at(1));
    assert.match(inbox[0].text, /1 version found, 0 of them new, locked as late as 1 January 2036\./);
    await call(at(2));
    assert.equal(inbox.length, 1);
    config.lock.RetainUntilDate = new Date("2037-01-01T00:00:00Z");
    await call(at(3));
    assert.equal(inbox.length, 2);
    assert.match(inbox[1].text, /A repeat, first sent on 21 December 2026\.\n[^]*1 January 2037/);
  });
});

test("new versions that aren't locked, or not for long enough, are told, and old ones whose lock is over aren't", async () => {
  await withHouseholds(1, async ({ idrive, households: [{ bucket }], call, inbox }) => {
    idrive.write(bucket, "data/old", { at: at(-35), lock: null });
    await call(at(0));
    assert.deepEqual(inbox, []);

    idrive.write(bucket, "data/bare", { at: at(0, 600), lock: null });
    idrive.write(bucket, "data/brief", { at: at(0, 600), ...until(at(1, 600)) });
    idrive.write(bucket, "data/loose", { at: at(0, 600), lock: { Mode: "GOVERNANCE", RetainUntilDate: at(LOCK_DAYS, 600) } });
    await call(at(1));
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /New versions in its bucket aren't locked for their 30 days\.\n3 versions\./);
  });
});

test("a hidden config is told, with when it's cleared for good, and so is one that has been replaced or is gone", async () => {
  await withHouseholds(3, async ({ idrive, households: [hidden, replaced, gone], call, inbox }) => {
    idrive.hide(hidden.bucket, "config", { at: at(-1) });
    idrive.hide(replaced.bucket, "config", { at: at(-2) });
    idrive.write(replaced.bucket, "config", { at: at(-2, 30) });
    gone.bucket.objects = gone.bucket.objects.filter((object) => object.key !== "config");

    await call(at(0));

    assert.equal(inbox.length, 1, "all in one email");
    assert.equal(inbox[0].subject, "Uncloud Backup: a backup has been hidden (3)");
    const about = (id) => inbox[0].text.split("\n\n").find((part) => part.includes(id));
    assert.match(about(hidden.id), /config is hidden.*\nWhat's hidden is cleared for good from 18 January 2027\./);
    assert.match(about(replaced.id), /config has been replaced.*\nWhat's hidden is cleared for good from 17 January 2027\./);
    assert.match(about(gone.id), /config is gone/);
  });
});

test("snapshots hidden beyond what tidying leaves are told, and an untouched or empty household isn't", async () => {
  await withHouseholds(3, async ({ idrive, households: [wiped, tidied, empty], call, inbox }) => {
    for (const { key } of wiped.bucket.objects.filter((object) => object.key.startsWith("snapshots/"))) {
      idrive.hide(wiped.bucket, key, { at: at(0, -60) });
    }
    // What the host's own tidying leaves of a month: a week of nights, the Sundays before, and November's last.
    const keeps = new Set([-6, -5, -4, -3, -2, -1, 0, -7, -14, -20].map((night) => `snapshots/${night + 1000}`));
    for (const { key } of tidied.bucket.objects.filter((object) => object.key.startsWith("snapshots/") && !keeps.has(object.key))) {
      idrive.hide(tidied.bucket, key, { at: at(0, -60) });
    }
    empty.bucket.objects = [];

    await call(at(0));

    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: snapshots have been hidden");
    assert.match(inbox[0].text, new RegExp(`^Household ${wiped.id}\n[^]*, with 0 still there\\. What's hidden is cleared for good from 19 January 2027\\.`));
  });
});

test("snapshot loss is told again when it grows, but not on unchanged or improving nights", async () => {
  await withHouseholds(1, async ({ idrive, households: [{ bucket }], call, inbox }) => {
    idrive.hide(bucket, "snapshots/1000", { at: at(0) });
    await call(at(0));
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /1 of them, with 30 still there/);

    await call(at(1));
    assert.equal(inbox.length, 1);

    idrive.hide(bucket, "snapshots/999", { at: at(2) });
    await call(at(2));
    assert.equal(inbox.length, 2);
    assert.match(inbox[1].text, /A repeat[^]*2 of them, with 29 still there/);

    // Restore one snapshot, leaving an alert open.
    bucket.objects = bucket.objects.filter((object) => !(object.key === "snapshots/999" && object.marker));
    await call(at(3));
    assert.equal(inbox.length, 2);

    for (const { key } of bucket.objects.filter((object) => object.key.startsWith("snapshots/") && !object.marker && !["snapshots/1000", "snapshots/970"].includes(object.key))) {
      idrive.hide(bucket, key, { at: at(4) });
    }
    await call(at(4));
    assert.equal(inbox.length, 3);
    assert.match(inbox[2].text, /30 of them, with 1 still there/);

    // Older hidden snapshots can expire at the same time as the last visible snapshot is hidden.
    bucket.objects = bucket.objects.filter((object) => !["snapshots/999", "snapshots/998"].includes(object.key));
    idrive.hide(bucket, "snapshots/970", { at: at(5) });
    await call(at(5));
    assert.equal(inbox.length, 4);
    assert.match(inbox[3].text, /29 of them, with 0 still there/);

    await call(at(6));
    assert.equal(inbox.length, 4);
  });
});

test("a check cut short goes on from the page it had got to, and forgets nothing it had found", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ bucket }], call, inbox }) => {
    idrive.write(bucket, "a-first", { at: at(-1), ...until("2030-01-01T00:00:00Z") });
    const send = [];
    const s3 = idrive.s3;
    idrive.s3 = (...connection) => {
      const client = s3(...connection);
      return { send: (command) => {
        if (command.constructor.name === "ListObjectVersionsCommand" && !command.input.Prefix) {
          send.push(command.input.KeyMarker);
          if (send.length === 3) throw Object.assign(new Error("gone quiet"), { code: "ECONNRESET" });
        }
        return client.send(command);
      } };
    };

    await quietly(() => call(at(0)));
    assert.equal((await checks(db))[0].finished_night, null);
    assert.match((await checks(db))[0].problem, /gone quiet/);
    assert.equal(send.length, 3);
    assert.equal(inbox.length, 1, "what it found so far is told already");

    await call(at(0, 6));
    assert.equal(send[3], send[2], "the page it had failed on, not the first");
    assert.notEqual(send[3], undefined);
    const [check] = await checks(db);
    assert.equal(check.finished_night, "2026-12-20");
    assert.equal(new Date(check.finished_start).toISOString(), at(0).toISOString(), "the next goes on from when this one began");
    assert.equal(inbox.length, 1);
  }, { pageSize: 20 });
});

test("a call that runs out of time leaves the rest to the next, until every household is done", async (t) => {
  const started = Date.now();
  const onCall = (name) => { if (name === "ListObjectVersions" && clock.running) t.mock.timers.setTime(Date.now() + 4_000); };
  const clock = { running: false };
  await withHouseholds(5, async ({ db, call, inbox }) => {
    t.mock.timers.enable({ apis: ["Date"], now: started });
    clock.running = true;
    let calls = 0;
    while ((await checks(db)).filter((check) => check.finished_night === "2026-12-20").length < 5) {
      calls += 1;
      assert.ok(calls < 30, "it gets there");
      const began = Date.now();
      await call(at(0, calls), { until: began + 50_000 });
    }
    assert.ok(calls > 1, "it took more than one call");
    assert.deepEqual(inbox, [], "and not finishing in one isn't trouble");
  }, { pageSize: 20, onCall });
});

test("slow retention reads still advance the first check through a large bucket", async (t) => {
  let retentionReads = 0;
  const onCall = (name) => {
    if (name === "GetObjectRetention" && retentionReads++ % 30 === 0) {
      t.mock.timers.setTime(Date.now() + 2_000);
    }
  };
  await withHouseholds(1, async ({ db, idrive, households: [{ bucket }] }) => {
    for (let index = 0; index < 1_000; index += 1) {
      idrive.write(bucket, `data/version-${index}`, { at: at(-1) });
    }
    t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
    const go = async (minute) => {
      const deadline = Date.now() + 50_000;
      await checkHouseholds(db, idrive, { now: at(0, minute), until: deadline });
      assert.ok(Date.now() <= deadline, "each call stays within its budget");
      return (await checks(db))[0];
    };

    let check = await go(0);
    assert.equal(check.finished_night, null);
    assert.ok(check.progress.from, "a complete page was saved");
    assert.ok(retentionReads < 1_000, "the first call didn't have to check a thousand versions at once");
    for (let minute = 1; !check.finished_night && minute < 10; minute += 1) {
      check = await go(minute);
    }
    assert.equal(check.finished_night, "2026-12-20");
    assert.equal(retentionReads, bucket.objects.length, "every version was checked once");
  }, { onCall });
});

test("an ordinary night in a big bucket lists it a thousand at a time, and reads few of its old locks", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ bucket }] }) => {
    for (let index = 0; index < 2_500; index += 1) idrive.write(bucket, `data/version-${index}`, { at: at(-1) });
    const go = (now) => checkHouseholds(db, idrive, { now, until: Date.now() + 50_000 });
    await go(at(0));
    for (let index = 0; index < 150; index += 1) idrive.write(bucket, `data/a-new-one-${index}`, { at: at(0, 600) });
    idrive.calls.length = 0;

    assert.equal((await go(at(1))).finished, 1);

    // The config and the snapshots are a listing each. The new ones come first, so one step ends among them.
    assert.equal(idrive.count("ListObjectVersions"), 2 + 4);
    const reads = idrive.count("GetObjectRetention");
    assert.ok(reads >= 150 + 25 && reads <= 150 + 30, `${reads} locks read`);
  });
});

test("one household failing stops no other, and after a second night of it the operator is told", async () => {
  await withHouseholds(3, async ({ db, idrive, households: [broken, ...others], call, inbox }) => {
    await call(at(0));
    idrive.users.delete(`household-${broken.id}@uncloud.life`);

    const said = await quietly(async () => {
      assert.deepEqual(result(await call(at(1)), "household checks"), { job: "household checks", finished: 2, unfinished: 0, failed: 1 });
      for (let minute = 1; minute < 60; minute += 1) await call(at(1, minute));
    });
    const nights = new Map((await checks(db)).map((check) => [check.household_id, check.finished_night]));
    assert.equal(nights.get(broken.id), "2026-12-20");
    for (const { id } of others) assert.equal(nights.get(id), "2026-12-21");
    assert.equal(said.length, 3, "three goes at it, and no more");
    assert.deepEqual(inbox, [], "one bad night is made up for by the next");

    await quietly(async () => { for (let minute = 0; minute < 30; minute += 1) await call(at(2, minute)); });
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: a check isn't getting done");
    assert.match(inbox[0].text, new RegExp(`^Household ${broken.id}\n[^]*account_non_existant\nLast checked on 20 December 2026\\.`));
  });
});

test("a check that gets a little further every night, or never gets its turn, is told after two nights too", async () => {
  await withHouseholds(2, async ({ db, households: [slow, waiting], call, inbox }) => {
    await call(at(0));
    // Time enough to start nothing: neither is tried, so neither uses up its goes.
    const none = { until: Date.now() + 1_000 };
    await db.query("update checks set finished_night = '2026-12-30' where id = 'deletion'");
    for (const night of [1, 2]) {
      // As saving a page leaves it.
      await db.query("update checks set tried_night = $2, tries = 0, progress = '{\"listed\": false}' where id = $1",
        [slow.id, at(night).toISOString().slice(0, 10)]);
      await call(at(night), none);
      await call(at(night, 59), none);
    }
    assert.deepEqual(inbox, [], "there was still time on the second night");

    await call(at(3), none);
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: a check isn't getting done (2)");
    for (const { id } of [slow, waiting]) {
      assert.match(inbox[0].text, new RegExp(`Household ${id}\nIts bucket isn't getting checked: there hasn't been time to finish\nLast checked on 20 December 2026\\.`));
    }

    await call(at(3, 1));
    const { rows } = await db.query("select count(*)::int as open from alerts where cleared_at is null");
    assert.equal(rows[0].open, 0, "over as soon as they're checked");
  });
});

test("a household never yet checked has its two nights before anybody is told", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ id }], call, inbox }) => {
    await db.query("update checks set finished_night = '2026-12-30' where id = 'deletion'");
    idrive.users.delete(`household-${id}@uncloud.life`);
    const night = (number) => quietly(async () => { for (let minute = 0; minute < 30; minute += 5) await call(at(number, minute)); });
    await night(0);
    assert.deepEqual(inbox, []);
    await night(1);
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /It never has been\./);
  });
});

test("a key iDrive was still making when time ran out is taken back once it turns up", async () => {
  await withHouseholds(1, async ({ idrive, households: [{ account }] }) => {
    const create = idrive.reseller.createAccessKey;
    idrive.reseller.createAccessKey = async (options) => {
      await new Promise((resolve) => setTimeout(resolve, 60));
      return create(options);
    };
    let worked = false;
    await assert.rejects(withKeys(idrive, { email: account.email, storageDn: "s3.or2.example" },
      [{ name: "check-late", options: { permissions: 2 }, probe: new ListBucketsCommand({}) }],
      Date.now() + 20, () => { worked = true; }), /ran out of time/);
    assert.equal(idrive.count("createAccessKey"), 1, "it was made after all");
    assert.deepEqual(account.keys, []);
    assert.equal(worked, false);
  });
});

test("a key that can't be removed at once is tried again, and while it's there the check isn't done", async () => {
  await withHouseholds(1, async ({ db, idrive, households: [{ account }], call }) => {
    // The deletion check removes keys too, and mustn't be the one that fails.
    await db.query("update checks set finished_night = '2026-12-21' where id = 'deletion'");
    await call(at(0));
    idrive.failOnce("removeAccessKey");
    await db.query("update checks set finished_night = null where household_id is not null");
    assert.equal(result(await call(at(0, 1)), "household checks").finished, 1, "a passing fault costs nothing");
    assert.deepEqual(account.keys, []);

    const remove = idrive.reseller.removeAccessKey;
    idrive.reseller.removeAccessKey = async () => { throw new Error("POST /remove_access_key answered 520"); };
    await quietly(() => call(at(1)));
    assert.deepEqual(account.keys.map((key) => key.name.slice(0, 6)), ["check-"]);
    const [check] = await checks(db);
    assert.equal(check.finished_night, "2026-12-20");
    assert.match(check.problem, /answered 520/);

    idrive.reseller.removeAccessKey = remove;
    await call(at(1, 6));
    assert.deepEqual(account.keys, []);
    assert.equal((await checks(db))[0].finished_night, "2026-12-21");
  });
});

test("two calls at once share the households out, and a call that died doesn't keep one for good", async () => {
  await withHouseholds(4, async ({ db, idrive, call }) => {
    const [one, two] = await Promise.all([call(at(0)), call(at(0))]);
    assert.equal(result(one, "household checks").finished + result(two, "household checks").finished, 4);
    assert.equal(idrive.count("GetBucketVersioning"), 4 + 1, "each once, and the service's own bucket as it was made");

    // Somebody took one the next night and was never heard from again.
    await db.query(`update checks set lease = gen_random_uuid(), lease_until = $1, tried_night = '2026-12-21', tries = 1
      where id = (select min(id) from checks where household_id is not null)`, [new Date(at(1).getTime() + 75_000)]);
    assert.equal(result(await call(at(1)), "household checks").finished, 3);
    assert.equal(result(await call(at(1, 2)), "household checks").finished, 1);
  });
});

test("what's written while a check is under way is looked at by the next", async () => {
  await withHouseholds(1, async ({ idrive, households: [{ bucket }], call, inbox }) => {
    await call(at(0));
    // Just after the check began, and under a name it had passed already.
    idrive.write(bucket, "a-late-one", { at: at(0, 0.2), lock: null });
    backUp(idrive, bucket, 1);
    await call(at(1));
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /1 version\./);
  });
});

test("work is given until its time and no longer", async () => {
  await assert.rejects(before(Date.now() + 20, () => new Promise(() => {})), /ran out of time/);
  assert.equal(await before(Date.now() + 1_000, async () => "done"), "done");
});
