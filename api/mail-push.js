"use strict";

// New-mail, new-message, new-booking and somebody-at-your-room notifications for the iPhone app: an Uncloud host asks here, at POST
// /api/mail-push { "token": "<the phone's push address>", "sandbox": false }, and this tells Apple's push service to
// show "New mail" on that phone; or, with "kind": "chat", "New message" (docs/chat.md, Notifications), and with
// "kind": "booking", "New booking" (docs/calendar.md, The iPhone app), and with "kind": "call", "Somebody is at your room"
// (docs/calls.md, The iPhone app). With "kind": "reminders" nothing shows: the app
// is woken to look again at what it's to remind somebody of (docs/calendar.md, Reminders).
//
// It's here because a host can't do it itself. Apple only takes a push for the app from whoever holds
// the app's push key, and that key can't be handed out to every household's host. So it's held once,
// in this project's settings (APNS_KEY, APNS_KEY_ID, APNS_TEAM_ID), and never leaves.
//
// What makes that acceptable is how little passes through. The host sends a push address and
// nothing else, and every push says the same thing, so this function, Vercel, Apple and anyone
// reading their logs learn that some phone got new mail at some time, and nothing about the mail.
// There's nothing to choose in the message: nothing from the request ends up in it.
//
// A push address is something only the phone and its own host know, made by Apple per phone and per
// app, and too long to guess. Somebody who did get hold of one could send that phone "New mail" and
// nothing else. That's the whole of the risk, which is why this has no other check and keeps nothing.
//
// Apple's answer is passed back: a phone that's gone (the app deleted, notifications reset) is 410,
// and the host forgets it.

const crypto = require("node:crypto");
const http2 = require("node:http2");

// The app's bundle id, which is what Apple calls the topic. APNS_TOPIC is for somebody running
// their own build of the app against their own key and relay.
const TOPIC = "life.uncloud.ios";
const PRODUCTION = "https://api.push.apple.com";
const SANDBOX = "https://api.sandbox.push.apple.com";
// A push address is hex: 32 bytes today, and Apple says it may grow, so up to 100.
const TOKEN_PATTERN = /^[0-9a-f]{64,200}$/i;
const MAX_BODY_BYTES = 1024;
// Apple turns down a provider token that's older than an hour, and one made again sooner than
// twenty minutes after the last. Kept for fifty.
const PROVIDER_TOKEN_SECONDS = 50 * 60;
const SEND_TIMEOUT_MS = 10_000;

// What the phone shows: one of four, chosen by the kind the host names, and nothing else from the request. The thread
// is how the app tells which was tapped, to open Mail, Chat, Calendar or Calls. "mutable-content" has the app's extension on the
// phone see it first, to ask the host for the number on the app's icon: that never comes this way (docs/ios.md, The number
// on the icon).
const says = (body, thread) =>
  JSON.stringify({ aps: { alert: { body }, sound: "default", "thread-id": thread, "mutable-content": 1 } });
const PAYLOAD = says("New mail", "mail");
const CHAT_PAYLOAD = says("New message", "chat");
const BOOKING_PAYLOAD = says("New booking", "calendar");
const CALL_PAYLOAD = says("Somebody is at your room", "calls");
const WAKE_PAYLOAD = JSON.stringify({ aps: { "content-available": 1 } });
// How long Apple keeps one for a phone that's off: a day, after which it's old news.
const DAY = 24 * 60 * 60;
const MAIL = { body: PAYLOAD, collapse: "new-mail", type: "alert", priority: "10", keep: DAY };
// Anything that isn't here, and nothing at all, from a host from before there was another, is mail, as it always was.
const KINDS = new Map([
  ["chat", { ...MAIL, body: CHAT_PAYLOAD, collapse: "new-chat" }],
  ["booking", { ...MAIL, body: BOOKING_PAYLOAD, collapse: "new-booking" }],
  // Somebody at a door is there for minutes, not for a day.
  ["call", { ...MAIL, body: CALL_PAYLOAD, collapse: "at-your-room", keep: 5 * 60 }],
  // Apple takes one that only wakes the app at this priority and no other.
  ["reminders", { body: WAKE_PAYLOAD, collapse: "reminders", type: "background", priority: "5", keep: DAY }]
]);

function text(value) {
  return typeof value === "string" ? value.trim() : "";
}

/**
 * The push key from its setting: the .p8 file's text, with its line breaks or written as `\n`, or the
 * whole file in base64, whichever Vercel's settings made easier to paste. Null when there isn't one.
 */
function readKey(value) {
  let pem = text(value).replace(/\\n/g, "\n");
  if (!pem) return null;
  if (!pem.includes("BEGIN")) pem = Buffer.from(pem, "base64").toString("utf8");
  try {
    return crypto.createPrivateKey(pem);
  } catch {
    return null;
  }
}

/** The settings, or null if any is missing. */
function readConfig(env) {
  const key = readKey(env.APNS_KEY);
  const keyId = text(env.APNS_KEY_ID);
  const teamId = text(env.APNS_TEAM_ID);
  if (!key || !keyId || !teamId) return null;
  return { key, keyId, teamId, topic: text(env.APNS_TOPIC) || TOPIC };
}

const base64url = (value) => Buffer.from(value).toString("base64url");

/** The signed token Apple asks of whoever sends a push: who the key is, whose team, and when. */
function providerToken(config, now) {
  const header = base64url(JSON.stringify({ alg: "ES256", kid: config.keyId }));
  const claims = base64url(JSON.stringify({ iss: config.teamId, iat: Math.floor(now / 1000) }));
  const signature = crypto.sign("sha256", Buffer.from(`${header}.${claims}`), {
    key: config.key,
    dsaEncoding: "ieee-p1363"
  });
  return `${header}.${claims}.${signature.toString("base64url")}`;
}

// One token for as long as Apple takes it, while this function stays warm.
let cached = null;
function currentToken(config, now) {
  if (!cached || cached.keyId !== config.keyId || cached.teamId !== config.teamId ||
      now - cached.made > PROVIDER_TOKEN_SECONDS * 1000) {
    cached = { keyId: config.keyId, teamId: config.teamId, made: now, token: providerToken(config, now) };
  }
  return cached.token;
}

/** Sends one push to Apple over HTTP/2, which is all it speaks, and answers with its status and reason. */
function send({ origin, path, headers, body }) {
  return new Promise((resolve, reject) => {
    const session = http2.connect(origin);
    const finish = (outcome, value) => {
      session.close();
      outcome(value);
    };
    session.setTimeout(SEND_TIMEOUT_MS, () => {
      session.destroy();
      reject(new Error("Apple's push service didn't answer in time"));
    });
    session.on("error", reject);
    const stream = session.request({ ":method": "POST", ":path": path, ...headers });
    let status = 0;
    let answer = "";
    stream.setEncoding("utf8");
    stream.on("response", (response) => { status = response[":status"]; });
    stream.on("data", (chunk) => { answer += chunk; });
    stream.on("end", () => {
      let reason = null;
      try { reason = JSON.parse(answer).reason ?? null; } catch {}
      finish(resolve, { status, reason });
    });
    stream.on("error", (failure) => finish(reject, failure));
    stream.end(body);
  });
}

const reply = (status, body) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" }
  });

// What Apple says when the push address is no good for this app any more, or never was.
const GONE = new Set(["Unregistered", "BadDeviceToken", "DeviceTokenNotForTopic"]);

/** The work of POST, with its settings, the clock and the way to Apple passed in so tests can supply their own. */
async function handle(request, env, sendImpl, now = Date.now()) {
  const config = readConfig(env);
  if (!config) {
    console.error("Mail push not configured; missing APNS_KEY, APNS_KEY_ID or APNS_TEAM_ID");
    return reply(503, { error: "Not configured." });
  }

  let payload;
  try {
    const body = await request.text();
    if (Buffer.byteLength(body, "utf8") > MAX_BODY_BYTES) throw new Error("too large");
    payload = JSON.parse(body);
  } catch {
    return reply(400, { error: "The request needs a JSON object with a token." });
  }
  const token = payload && typeof payload === "object" ? text(payload.token) : "";
  if (!TOKEN_PATTERN.test(token)) return reply(400, { error: "The request needs a JSON object with a token." });
  const sandbox = payload.sandbox === true;
  const kind = KINDS.get(payload.kind) ?? MAIL;

  let answer;
  try {
    answer = await sendImpl({
      origin: sandbox ? SANDBOX : PRODUCTION,
      path: `/3/device/${token.toLowerCase()}`,
      headers: {
        authorization: `bearer ${currentToken(config, now)}`,
        "apns-topic": config.topic,
        "apns-push-type": kind.type,
        "apns-priority": kind.priority,
        // Several before the phone looks are one: "New mail" once, not once for each.
        "apns-collapse-id": kind.collapse,
        "apns-expiration": String(Math.floor(now / 1000) + kind.keep),
        "content-type": "application/json"
      },
      body: kind.body
    });
  } catch (failure) {
    console.error("Couldn't reach Apple's push service:", failure.message);
    return reply(502, { error: "Couldn't reach Apple's push service." });
  }

  if (answer.status === 200) return reply(200, { sent: true });
  if (answer.status === 410 || GONE.has(answer.reason)) return reply(410, { gone: true, reason: answer.reason });
  if (answer.status === 429) return reply(429, { error: "Too many for this phone just now.", reason: answer.reason });
  // Anything else is this end's doing (the key, the topic), not the host's: said in the logs.
  console.error(`Apple's push service answered ${answer.status} ${answer.reason ?? ""}`);
  return reply(502, { error: "Apple's push service turned it down.", reason: answer.reason });
}

// Vercel calls a Web handler as handler(request, event), so the second argument is the runtime's
// event, never settings: the handler reads process.env itself and passes it on.
const POST = (request) => handle(request, process.env, send);

module.exports = { POST, handle, send, readConfig, readKey, providerToken, PAYLOAD, CHAT_PAYLOAD, BOOKING_PAYLOAD, CALL_PAYLOAD, WAKE_PAYLOAD, TOPIC, PRODUCTION, SANDBOX };
