"use strict";

// Passes for Uncloud's calls (docs/calls.md, The relay). An Uncloud host asks here, at POST /api/calls, for what LiveKit,
// the video server, only takes from whoever holds its key:
//
//   { "do": "join", "secret": "<the host's own>", "call": "<its id for the call>", "person": "<its id for them>" }
//     → { "url": "wss://…", "pass": "…" }, which lets that person into that call and nothing else
//   { "do": "remove", … the same }  takes them off it
//   { "do": "end", "secret", "call" }  ends it
//
// It's here because LiveKit's key can't be handed out to every household's host: whoever has it can get into any call and
// end any. So it's held once, in this project's settings (LIVEKIT_URL, LIVEKIT_API_KEY, LIVEKIT_API_SECRET), and never leaves.
//
// What passes through is made-up ids. The host decides who may join, and keeps their names and the key the call is
// encrypted with, so neither this function, Vercel, LiveKit nor anyone reading their logs learns who was on a call or
// can see it.
//
// Nothing is kept. Each host makes a long random secret once and sends it each time, and the name LiveKit knows a call by
// is worked out from that, the host's id for it, and a key of this function's own (CALLS_KEY). So a host reaches only its
// own calls, and somebody on one, who can see that name, can't ask for anything with it. Every name of one host's starts
// the same, which is how its calls are counted.

const crypto = require("node:crypto");

const MAX_BODY_BYTES = 1024;
/** The most on one call, and the most calls one host can have at once. */
const MOST_PEOPLE = 10;
const MOST_CALLS = 2;
// Only getting in needs the pass: LiveKit gives whoever is in a newer one, for coming back after a dropped line. Short,
// so one that's kept is no use to somebody who has been taken off.
const PASS_SECONDS = 2 * 60;
const ASK_TIMEOUT_MS = 10_000;
// How a call is made. One that everybody has left is soon gone, and one nobody has come to once no pass to it is good, with
// LiveKit's minute's grace: a call counts for as long as somebody could still join it.
const ROOM = { emptyTimeout: PASS_SECONDS + 60, departureTimeout: 20 };

const SECRET_PATTERN = /^[A-Za-z0-9_-]{43}$/;
const CALL_PATTERN = /^[0-9a-f]{32}$/;
const PERSON_PATTERN = /^[0-9a-f]{16}$/;

const text = (value) => (typeof value === "string" ? value.trim() : "");

/** The settings, or null if any is missing or the address isn't one LiveKit could be at. */
function readConfig(env) {
  const key = text(env.LIVEKIT_API_KEY);
  const secret = text(env.LIVEKIT_API_SECRET);
  const own = text(env.CALLS_KEY);
  let url;
  try {
    // Copied as a web page's address, or without what comes before the name, it's the same server.
    const given = text(env.LIVEKIT_URL).replace(/^https:/i, "wss:");
    url = new URL(given.includes("://") ? given : `wss://${given}`);
  } catch {
    return null;
  }
  if (url.protocol !== "wss:" || !key || !secret || own.length < 32) return null;
  return { url: `wss://${url.host}`, web: `https://${url.host}`, key, secret, own };
}

const hash = (config, said) => crypto.createHmac("sha256", config.own).update(said).digest("hex").slice(0, 32);

/** What LiveKit knows one of a host's calls by, and how every one of that host's starts. */
function nameOf(config, secret, call) {
  const host = `${hash(config, `host ${secret}`)}-`;
  return { host, room: host + hash(config, `call ${secret} ${call}`) };
}

const base64url = (value) => Buffer.from(value).toString("base64url");

/** A token signed with LiveKit's key: what it lets its holder do, and who they are if they're to join. */
function sign(config, now, video, more = {}) {
  const seconds = Math.floor(now / 1000);
  const body = `${base64url(JSON.stringify({ alg: "HS256", typ: "JWT" }))}.${base64url(JSON.stringify({
    iss: config.key,
    // A little early, for a clock that isn't quite right.
    nbf: seconds - 30,
    exp: seconds + PASS_SECONDS,
    video,
    ...more
  }))}`;
  return `${body}.${crypto.createHmac("sha256", config.secret).update(body).digest("base64url")}`;
}

async function ask(config, fetchImpl, now, what, grant, body) {
  const answer = await fetchImpl(`${config.web}/twirp/livekit.RoomService/${what}`, {
    method: "POST",
    headers: { Authorization: `Bearer ${sign(config, now, grant)}`, "Content-Type": "application/json" },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(ASK_TIMEOUT_MS)
  });
  // Somebody who has left already, or a call that's over, is as it was asked to be.
  if (answer.status === 404 && (what === "DeleteRoom" || what === "RemoveParticipant")) return null;
  if (!answer.ok) throw new Error(`LiveKit answered ${what} with ${answer.status}`);
  return answer.json();
}

const reply = (status, body) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" }
  });

async function readRequest(request) {
  const reader = request.body?.getReader();
  if (!reader) return null;
  const bytes = new Uint8Array(MAX_BODY_BYTES);
  let length = 0;
  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) return JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes.subarray(0, length)));
      if (length + value.byteLength > bytes.length) {
        void reader.cancel().catch(() => {});
        throw new Error("Request too large");
      }
      bytes.set(value, length);
      length += value.byteLength;
    }
  } finally {
    reader.releaseLock();
  }
}

/** The work of POST, with its settings, the way to LiveKit and the clock passed in so tests can supply their own. */
async function handle(request, env, fetchImpl, now = Date.now()) {
  const config = readConfig(env);
  if (!config) {
    console.error("Calls not configured; missing LIVEKIT_URL, LIVEKIT_API_KEY, LIVEKIT_API_SECRET or CALLS_KEY");
    return reply(503, { error: "Not configured." });
  }

  let asked;
  try {
    asked = await readRequest(request);
  } catch {
    return reply(400, { error: "That isn't a request about a call." });
  }
  const { do: what, secret, call, person } = asked && typeof asked === "object" ? asked : {};
  if (!["join", "remove", "end"].includes(what) || !SECRET_PATTERN.test(text(secret)) || !CALL_PATTERN.test(text(call))
    || (what !== "end" && !PERSON_PATTERN.test(text(person)))) return reply(400, { error: "That isn't a request about a call." });
  const { host, room } = nameOf(config, secret, call);

  try {
    if (what === "end") {
      await ask(config, fetchImpl, now, "DeleteRoom", { roomCreate: true }, { room });
      return reply(200, { done: true });
    }
    if (what === "remove") {
      // The time has LiveKit's cloud refuse every pass they were given before it, without a minute's grace.
      await ask(config, fetchImpl, now, "RemoveParticipant", { room, roomAdmin: true },
        { room, identity: person, revoke_token_ts: Math.floor(now / 1000) });
      return reply(200, { done: true });
    }
    const theirs = async () => {
      const listed = await ask(config, fetchImpl, now, "ListRooms", { roomList: true }, {});
      return (listed?.rooms ?? []).filter((each) => typeof each.name === "string" && each.name.startsWith(host))
        .map((each) => ({
          name: each.name,
          people: each.num_participants ?? each.numParticipants ?? 0,
          made: Number(each.creation_time_ms ?? each.creationTimeMs ?? 0) || Number(each.creation_time ?? each.creationTime ?? 0) * 1000
        }));
    };
    const going = await theirs();
    const here = going.find((each) => each.name === room);
    if (here && here.people >= MOST_PEOPLE) return reply(409, { error: "That call is full.", why: "full" });
    if (!here) {
      const busy = () => reply(409, { error: "There are enough calls already.", why: "busy" });
      if (going.length >= MOST_CALLS) return busy();
      // Made before anybody is let in, and counted from then on, so asking for many and joining them after gets no more. That
      // holds with LiveKit's own making of calls off (docs/calls.md, What only the publisher can do).
      await ask(config, fetchImpl, now, "CreateRoom", { roomCreate: true },
        { name: room, max_participants: MOST_PEOPLE, empty_timeout: ROOM.emptyTimeout, departure_timeout: ROOM.departureTimeout });
      // Asked for at the same moment, more could have been made than there may be. The first ones stay.
      const first = (await theirs()).sort((a, b) => a.made - b.made || (a.name < b.name ? -1 : 1)).slice(0, MOST_CALLS);
      if (first.length === MOST_CALLS && !first.some((each) => each.name === room)) {
        await ask(config, fetchImpl, now, "DeleteRoom", { roomCreate: true }, { room });
        return busy();
      }
    }
  } catch (failure) {
    console.error("Couldn't ask LiveKit:", failure.message);
    return reply(502, { error: "Couldn't reach the video server." });
  }

  return reply(200, {
    url: config.url,
    pass: sign(config, now, { room, roomJoin: true, canPublish: true, canSubscribe: true, canPublishData: false },
      // Should it have gone meanwhile, it's made again with these, so LiveKit holds to the number itself.
      { sub: person, roomConfig: { maxParticipants: MOST_PEOPLE, ...ROOM } })
  });
}

// Vercel calls a Web handler as handler(request, event), so the second argument is the runtime's event, never settings.
const POST = (request) => handle(request, process.env, fetch);

module.exports = { POST, handle, readConfig, nameOf, MOST_PEOPLE, MOST_CALLS };
