// Telling the operator. Whatever the night finds is written down here first, then emailed, so an
// email that can't be sent goes with the next call, and nothing is told twice as if it were new.
//
// Something new is emailed at once, and again when it has got worse or happened again. Something
// that only goes on is emailed once a week, and whatever was told before says when.
//
// An email goes out through Mailtrap, as the landing project's do (api/stripe-webhook.js). It names a
// household by its id and nothing else: GET /api/operator/households has the rest.

import { EXPIRE_DAYS, LOCK_DAYS } from "./protection.mjs";

/** What each kind is, in a subject line. */
const KINDS = {
  bucket: "a bucket's protection was changed",
  "long locks": `something is locked past its ${LOCK_DAYS} days`,
  "short locks": "a new backup isn't locked as it should be",
  config: "a backup has been hidden",
  snapshots: "snapshots have been hidden",
  deletion: "a host's key can destroy old versions",
  setup: "a household's setup keeps failing",
  unchecked: "a check isn't getting done",
  removal: "a backup is due to be removed",
  "paid twice": "a household is paying twice",
};

const DAY = 86_400_000;
/** How often something that only goes on is told again: a week, less the hour a night is spread over. */
const REMIND_EVERY = 7 * DAY - 3_600_000;
const SEND_TIMEOUT = 5_000;
const FROM = "hello@uncloud.life";

export const day = (at) =>
  new Date(at).toLocaleDateString("en-GB", { day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });

/** When whatever was hidden at this time is cleared away for good. */
export const expiresOn = (hiddenAt) => day(new Date(hiddenAt).getTime() + EXPIRE_DAYS * DAY);

/**
 * Writes down something for the operator. `said` is what makes it news: said differently, it's told
 * again. `detail` is told with it but changes from night to night, like a count. `again` says it has
 * happened afresh, which is told again too, once a night. `lastsUntil` is for what goes on until
 * then whether or not it's found again, and is told again when it's later than before. A rising
 * `severity` count or becoming `critical` also makes it news.
 */
export async function raise(db, { household = null, kind, said, detail = null, again = false, lastsUntil = null, severity = null, critical = false }, now) {
  await db.query(
    `insert into alerts (household_id, kind, said, detail, first_at, last_at, lasts_until, severity, critical)
     values ($1, $2, $3, $4, $5, $5, $6, $9, $10)
     on conflict (coalesce(household_id::text, ''), kind) where cleared_at is null do update set
       untold = alerts.untold or alerts.said <> excluded.said
         or coalesce(excluded.lasts_until > alerts.lasts_until, false)
         or coalesce(excluded.severity > alerts.severity, excluded.severity is not null)
         or (excluded.critical and not alerts.critical)
         or ($7 and alerts.told_at < $8),
       said = excluded.said, detail = excluded.detail, last_at = excluded.last_at,
       severity = excluded.severity, critical = excluded.critical,
       lasts_until = greatest(alerts.lasts_until, excluded.lasts_until)`,
    [household, kind, said, detail, now, lastsUntil, again, new Date(now.toISOString().slice(0, 10)), severity, critical]);
}

/** Ends whichever of these kinds haven't been found since `since`, so finding one again is news. */
export async function clear(db, { household = null, kinds, since }, now) {
  await db.query(
    `update alerts set cleared_at = $4
     where household_id is not distinct from $1 and kind = any($2) and cleared_at is null
       and last_at < $3 and (lasts_until is null or lasts_until <= $4)`,
    [household, kinds, since, now]);
}

const text = (value) => (typeof value === "string" ? value.trim() : "");

/** The required alert email settings, normalized for both delivery and health checks. */
export function alertEmailCredentials(env) {
  return { token: text(env.MAILTRAP_TOKEN), to: text(env.ALERT_EMAIL_TO) };
}

/** How the service sends email, from the environment, or null until there's a token to send with. */
export function mailer(env) {
  const token = text(env.MAILTRAP_TOKEN);
  if (!token) return null;
  const inbox = text(env.MAILTRAP_INBOX_ID);
  return {
    token,
    from: text(env.ALERT_EMAIL_FROM) || FROM,
    // An inbox id routes to Mailtrap's sandbox, which keeps mail instead of delivering it, to try it out.
    url: inbox
      ? `https://sandbox.api.mailtrap.io/api/send/${encodeURIComponent(inbox)}`
      : "https://send.api.mailtrap.io/api/send",
  };
}

/** Where alerts go, from the environment, or null until both the address and the token are there. */
export function alertEmail(env) {
  const { to } = alertEmailCredentials(env);
  const settings = mailer(env);
  return to && settings ? { ...settings, to } : null;
}

/**
 * Emails whatever is due, all in one. The alerts are held while it's sent, and only marked told once
 * it has been, so two calls don't both send one and one that fails goes with the next call.
 */
export async function sendAlerts(db, env, { now, fetchImpl = fetch }) {
  const settings = alertEmail(env);
  return db.transaction(async (tx) => {
    // Something that came and went before it could be told is still told.
    const { rows: due } = await tx.query(
      `select * from alerts where untold or (cleared_at is null and told_at <= $1)
       order by first_told_at nulls first, first_at, kind, id for update skip locked`,
      [new Date(now.getTime() - REMIND_EVERY)]);
    if (!due.length) return { sent: 0 };
    if (!settings) {
      console.error(`${due.length} for the operator, and nowhere to send it: set MAILTRAP_TOKEN and ALERT_EMAIL_TO.`);
      return { sent: 0, waiting: due.length };
    }
    await send(message(due), settings, fetchImpl);
    await tx.query(
      "update alerts set untold = false, told_at = $2, first_told_at = coalesce(first_told_at, $2) where id = any($1::uuid[])",
      [due.map((alert) => alert.id), now]);
    return { sent: due.length };
  });
}

/** The email for these alerts: its subject and its words. */
export function message(alerts) {
  const news = alerts.filter((alert) => !alert.first_told_at);
  const about = (news.length ? news : alerts);
  const kinds = new Set(about.map((alert) => alert.kind));
  const what = kinds.size === 1
    ? `${KINDS[about[0].kind] ?? about[0].kind}${about.length > 1 ? ` (${about.length})` : ""}`
    : `${about.length} alerts`;
  return {
    subject: `Uncloud Backup${news.length ? "" : ", a repeat"}: ${what}`,
    text: [
      ...alerts.map((alert) => [
        alert.household_id ? `Household ${alert.household_id}` : "The service",
        ...(alert.first_told_at ? [`A repeat, first sent on ${day(alert.first_told_at)}.`] : []),
        alert.said,
        ...(alert.detail ? [alert.detail] : []),
        `Found on ${day(alert.last_at)}.`,
      ].join("\n")),
      "What each means: docs/backup.md, “What the service watches”.",
    ].join("\n\n") + "\n",
  };
}

/** Sends one email, or throws. */
export async function send({ subject, text, html, category = "backup-alert" }, { url, token, from, to }, fetchImpl) {
  const response = await fetchImpl(url, {
    method: "POST",
    headers: { "Api-Token": token, "Content-Type": "application/json" },
    body: JSON.stringify({ from: { email: from, name: "Uncloud Backup" }, to: [{ email: to }], subject, text, ...(html ? { html } : {}), category }),
    signal: AbortSignal.timeout(SEND_TIMEOUT),
  });
  if (!response.ok) {
    const detail = await response.text().catch(() => "");
    throw new Error(`Mailtrap responded ${response.status}: ${detail.slice(0, 300)}`);
  }
}
