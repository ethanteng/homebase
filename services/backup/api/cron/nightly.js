import { fromVercelCron } from "../../lib/cron.mjs";
import { database, ready } from "../../lib/db.mjs";
import { connectIdrive } from "../../lib/idrive.mjs";
import { connectStripe } from "../../lib/stripe.mjs";
import { nightly } from "../../lib/nightly.mjs";
import { BUDGET } from "../../lib/setup.mjs";

// Vercel Cron's nightly calls (vercel.json). See lib/nightly.mjs for what they do. Only Vercel gets
// in, by the cron secret.
export async function GET(request) {
  if (!fromVercelCron(request, process.env.CRON_SECRET)) {
    return new Response("Only Vercel Cron calls this.", { status: 401 });
  }
  const until = Date.now() + BUDGET;
  const db = database();
  const done = await nightly({
    db: db ? await ready(db) : null, idrive: connectIdrive(process.env), stripe: connectStripe(process.env), env: process.env,
    now: new Date(), until,
  });
  return Response.json(done, { headers: { "cache-control": "no-store" } });
}
