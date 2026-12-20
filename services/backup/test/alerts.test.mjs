// Getting what the night found to the operator: an email that can't go waits, one that has gone isn't
// sent again as if it were new, and setups that keep failing are among them.

import { test } from "node:test";
import assert from "node:assert/strict";
import { at, ENV, quietly, result, withHouseholds } from "./nights.mjs";
import { alertEmail, raise } from "../lib/alerts.mjs";
import { createInvite, redeemInvite } from "../lib/invites.mjs";
import { advanceSetup } from "../lib/setup.mjs";

test("an email that can't be sent goes with a later call, and only once", async () => {
  await withHouseholds(1, async ({ households: [{ bucket }], call, inbox, failSending }) => {
    bucket.versioning = "Suspended";
    failSending(2);
    const said = await quietly(async () => {
      assert.equal(result(await call(at(0)), "alerts").stopped, true);
      await call(at(0, 1));
    });
    assert.match(said[0], /Mailtrap responded 503/);
    assert.ok(!said.join().includes("mailtrap-value"));
    assert.deepEqual(inbox, []);

    assert.equal(result(await call(at(0, 2)), "alerts").sent, 1);
    await call(at(0, 3));
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: a bucket's protection was changed", "not a repeat: nobody was told before");
  });
});

test("with nowhere to send them, alerts wait until there is, even once what they say is over", async () => {
  await withHouseholds(1, async ({ households: [{ bucket }], call, inbox }) => {
    bucket.versioning = "Suspended";
    for (const env of [{}, { MAILTRAP_TOKEN: "mailtrap-value" }, { ALERT_EMAIL_TO: "operator@example.com" }]) {
      const said = await quietly(async () => assert.equal(result(await call(at(0), { env }), "alerts").waiting, 1));
      assert.match(said[0], /set MAILTRAP_TOKEN and ALERT_EMAIL_TO/);
    }
    await quietly(() => call(at(1), { env: {} }));
    await call(at(2));
    assert.equal(inbox.length, 1);
    assert.match(inbox[0].text, /versioning is suspended[^]*Found on 20 December 2026\./);
  });
});

test("the email goes through Mailtrap as the landing project's do, or to its sandbox", async () => {
  await withHouseholds(1, async ({ households: [{ bucket }], call, inbox }) => {
    bucket.versioning = "Suspended";
    await call(at(0));
    assert.equal(inbox[0].url, "https://send.api.mailtrap.io/api/send");
    assert.equal(inbox[0].token, "mailtrap-value");
    assert.deepEqual(inbox[0].from, { email: "hello@uncloud.life", name: "Uncloud Backup" });
  });
  assert.equal(alertEmail({ ...ENV, MAILTRAP_INBOX_ID: "42" }).url, "https://sandbox.api.mailtrap.io/api/send/42");
  assert.equal(alertEmail({ ...ENV, ALERT_EMAIL_FROM: "backups@example.com" }).from, "backups@example.com");
  assert.equal(alertEmail({ ...ENV, ALERT_EMAIL_TO: " " }), null);
});

test("several alerts are one email, what's new first, and a repeat among them says so", async () => {
  await withHouseholds(2, async ({ db, households: [one, two], call, inbox }) => {
    await raise(db, { household: one.id, kind: "long locks", said: "Old news.", lastsUntil: at(300) }, at(-8));
    await db.query("update alerts set untold = false, told_at = $1, first_told_at = $1", [at(-8)]);
    two.bucket.versioning = "Suspended";
    await call(at(0));
    assert.equal(inbox.length, 1);
    const [first, second] = inbox[0].text.split("\n\n");
    assert.match(first, new RegExp(`^Household ${two.id}\n.*versioning is suspended`));
    assert.match(second, new RegExp(`^Household ${one.id}\nA repeat, first sent on 12 December 2026\\.\nOld news\\.`));
    assert.equal(inbox[0].subject, "Uncloud Backup: a bucket's protection was changed");
  });
});

test("a setup that keeps failing is told, and is over once it's done", async () => {
  await withHouseholds(0, async ({ db, idrive, call, inbox }) => {
    const { code } = await createInvite(db, { now: at(-1) });
    const { household: { id } } = await redeemInvite(db, { code, name: "Mac mini", now: at(-1) });
    const failing = async (minute) => {
      idrive.failOnce("enableUserRegion");
      await quietly(() => advanceSetup(db, idrive, id, { now: at(-1, minute) }));
    };
    await failing(1);
    await failing(3);
    await call(at(0));
    assert.deepEqual(inbox, [], "twice can be iDrive having a bad moment");

    await failing(5);
    await call(at(0, 1));
    await call(at(0, 2));
    assert.equal(inbox.length, 1);
    assert.equal(inbox[0].subject, "Uncloud Backup: a household's setup keeps failing");
    assert.match(inbox[0].text, new RegExp(`^Household ${id}\nSetting it up keeps failing, at the storage step: enableUserRegion: the connection dropped`));

    await advanceSetup(db, idrive, id, { now: at(0, 3) });
    await call(at(0, 4));
    const { rows: [alert] } = await db.query("select cleared_at from alerts");
    assert.ok(alert.cleared_at);
  });
});
