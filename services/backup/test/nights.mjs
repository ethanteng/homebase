import { freshDatabase } from "./database.mjs";
import { fakeIdrive } from "./fake-idrive.mjs";
import { ready } from "../lib/db.mjs";
import { createInvite, redeemInvite } from "../lib/invites.mjs";
import { nightly } from "../lib/nightly.mjs";
import { advanceSetup } from "../lib/setup.mjs";

// What the tests of the nightly checks share: households backing up to the pretend iDrive, a night's
// calls, and the operator's inbox.

const DAY = 86_400_000;
const FIRST = Date.parse("2026-12-20T10:00:00Z");

/** A moment in the hour of calls on the first night, or `night` nights after it. */
export const at = (night, minute = 0) => new Date(FIRST + night * DAY + minute * 60_000);

export const ENV = { MAILTRAP_TOKEN: "mailtrap-value", ALERT_EMAIL_TO: "operator@example.com" };

export const quietly = async (run) => {
  const original = console.error;
  const said = [];
  console.error = (...words) => said.push(words.map(String).join(" "));
  try { await run(); } finally { console.error = original; }
  return said;
};

/**
 * `run` gets the database, the pretend iDrive, the households asked for, each `{ id, joined, account,
 * bucket }`, set up and with a month of nightly backups, `call` for one of the night's calls, and
 * `inbox`, the emails sent so far. `failSending` makes the next so many of those fail.
 */
export async function withHouseholds(count, run, options) {
  const db = await freshDatabase();
  try {
    await ready(db);
    const idrive = fakeIdrive(options);
    const households = [];
    for (let made = 0; made < count; made += 1) {
      const { code } = await createInvite(db, { now: at(-40) });
      const joined = await redeemInvite(db, { code, name: "Mac mini", now: at(-40) });
      const { household } = await advanceSetup(db, idrive, joined.household.id, { now: at(-40) });
      const bucket = idrive.buckets.get(household.bucket);
      households.push({ id: household.id, joined, account: idrive.users.get(household.account_email), bucket });
      idrive.write(bucket, "config", { at: at(-30, -240) });
      for (let night = -30; night <= 0; night += 1) backUp(idrive, bucket, night);
    }
    const inbox = [];
    const refusing = { next: 0 };
    const fetchImpl = async (url, request) => {
      if (refusing.next > 0) {
        refusing.next -= 1;
        return new Response("try later", { status: 503 });
      }
      inbox.push({ url, ...JSON.parse(request.body), token: request.headers["Api-Token"] });
      return new Response("{}");
    };
    const call = (now, { env = ENV, ...more } = {}) => nightly({ db, idrive, env, now, fetchImpl, ...more });
    idrive.calls.length = 0;
    await run({ db, idrive, households, call, inbox, failSending: (times) => { refusing.next = times; } });
  } finally {
    await db.close();
  }
}

/** One night's backup, a few hours before the check: a pack, and its snapshot. */
export function backUp(idrive, bucket, night) {
  const name = String(night + 1000);
  idrive.write(bucket, `data/${name}`, { at: at(night, -241) });
  idrive.write(bucket, `snapshots/${name}`, { at: at(night, -240) });
}

export const result = (done, job) => done.ran.find((one) => one.job === job);
