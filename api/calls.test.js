"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const { handle, readConfig, nameOf, MOST_PEOPLE, MOST_CALLS } = require("./calls.js");

const SET = { LIVEKIT_URL: "wss://uncloud.livekit.cloud", LIVEKIT_API_KEY: "APIkey", LIVEKIT_API_SECRET: "livekit-secret", CALLS_KEY: "k".repeat(43) };
const SECRET = "s".repeat(43);
const CALL = "ab".repeat(16);
const PERSON = "cd".repeat(8);
const NOW = Date.UTC(2026, 11, 29, 12, 0, 0);

const quiet = (fn) => async (...args) => {
  const { error } = console;
  console.error = () => {};
  try { return await fn(...args); } finally { console.error = error; }
};

const request = (body) =>
  new Request("https://www.uncloud.life/api/calls", { method: "POST", body: typeof body === "string" ? body : JSON.stringify(body) });

/** LiveKit, with these calls going on, keeping what it was asked. */
function livekit(rooms = [], status = 200) {
  const asked = [];
  const fetchImpl = async (url, init) => {
    const body = JSON.parse(init.body);
    asked.push({ url, token: read(init.headers.Authorization.slice("Bearer ".length)), body });
    if (url.endsWith("CreateRoom")) rooms = [...rooms, { name: body.name, creation_time: "5" }];
    if (url.endsWith("DeleteRoom")) rooms = rooms.filter((each) => each.name !== body.room);
    return new Response(JSON.stringify(url.endsWith("ListRooms") ? { rooms } : {}), { status });
  };
  return { asked, fetchImpl };
}

/** What a token says, once its signature is found to be LiveKit's key's. */
function read(token) {
  const [head, body, signature] = token.split(".");
  assert.equal(signature, crypto.createHmac("sha256", SET.LIVEKIT_API_SECRET).update(`${head}.${body}`).digest("base64url"));
  assert.deepEqual(JSON.parse(Buffer.from(head, "base64url")), { alg: "HS256", typ: "JWT" });
  return JSON.parse(Buffer.from(body, "base64url"));
}

const join = { do: "join", secret: SECRET, call: CALL, person: PERSON };

test("without its settings it says so and asks nobody", quiet(async () => {
  for (const missing of [...Object.keys(SET).map((name) => ({ ...SET, [name]: "" })), { ...SET, LIVEKIT_URL: "ws://uncloud.livekit.cloud" }, { ...SET, CALLS_KEY: "short" }]) {
    const { asked, fetchImpl } = livekit();
    assert.equal((await handle(request(join), missing, fetchImpl, NOW)).status, 503);
    assert.equal(asked.length, 0);
  }
}));

test("LiveKit's address may be given as a web page's, or without what comes before the name", async () => {
  for (const given of ["https://uncloud.livekit.cloud", "uncloud.livekit.cloud", " wss://uncloud.livekit.cloud/ "]) {
    const { asked, fetchImpl } = livekit();
    const answer = await handle(request(join), { ...SET, LIVEKIT_URL: given }, fetchImpl, NOW);
    assert.equal(answer.status, 200, given);
    assert.equal((await answer.json()).url, "wss://uncloud.livekit.cloud");
    assert.ok(asked.length > 0);
  }
});

test("a pass lets one person into one call, for two minutes, and says nothing of who they are", async () => {
  const { fetchImpl } = livekit();
  const answer = await handle(request({ ...join, name: "Nana" }), SET, fetchImpl, NOW);
  assert.equal(answer.status, 200);
  assert.equal(answer.headers.get("cache-control"), "no-store");
  const { url, pass } = await answer.json();
  assert.equal(url, "wss://uncloud.livekit.cloud");
  const said = read(pass);
  assert.equal(said.iss, "APIkey");
  assert.equal(said.sub, PERSON);
  assert.equal(said.exp - NOW / 1000, 120);
  assert.deepEqual(said.video, { room: nameOf(readConfig(SET), SECRET, CALL).room, roomJoin: true, canPublish: true, canSubscribe: true, canPublishData: false });
  assert.equal(said.roomConfig.maxParticipants, MOST_PEOPLE);
  assert.doesNotMatch(JSON.stringify(said), /Nana/);
  assert.ok(!JSON.stringify(said).includes(SECRET) && !JSON.stringify(said).includes(CALL));
});

test("another host asking for the same call gets another call", () => {
  const config = readConfig(SET);
  const mine = nameOf(config, SECRET, CALL);
  const theirs = nameOf(config, "t".repeat(43), CALL);
  assert.notEqual(mine.host, theirs.host);
  assert.notEqual(mine.room, theirs.room);
  assert.ok(nameOf(config, SECRET, "ef".repeat(16)).room.startsWith(mine.host));
});

test("a full call and a third call are refused, but not joining one that's going on, nor another host's", async () => {
  const config = readConfig(SET);
  const { room } = nameOf(config, SECRET, CALL);
  const other = (letter) => nameOf(config, SECRET, letter.repeat(32)).room;
  const ask = async (rooms) => handle(request(join), SET, livekit(rooms).fetchImpl, NOW);

  const full = await ask([{ name: room, num_participants: MOST_PEOPLE }]);
  assert.equal(full.status, 409);
  assert.equal((await full.json()).why, "full");

  const going = [{ name: other("1"), num_participants: 2 }, { name: other("2"), numParticipants: 1 }];
  assert.equal(going.length, MOST_CALLS);
  const busy = await ask(going);
  assert.equal(busy.status, 409);
  assert.equal((await busy.json()).why, "busy");

  assert.equal((await ask([going[0], { name: room, num_participants: 1 }])).status, 200);
  // One that somebody has been given a pass to is one, whether or not they've joined it yet.
  assert.equal((await ask([going[0], { name: other("2"), num_participants: 0 }])).status, 409);
  assert.equal((await ask([going[0]])).status, 200);
  const strangers = ["3", "4", "5"].map((letter) => ({ name: nameOf(config, "t".repeat(43), letter.repeat(32)).room, num_participants: 5 }));
  assert.equal((await ask(strangers)).status, 200);
});

test("a call is made before anybody is let into it, and not twice", async () => {
  const { room } = nameOf(readConfig(SET), SECRET, CALL);
  const { asked, fetchImpl } = livekit();
  assert.equal((await handle(request(join), SET, fetchImpl, NOW)).status, 200);
  const making = asked.find((each) => each.url.endsWith("CreateRoom"));
  assert.deepEqual(making.token.video, { roomCreate: true });
  assert.deepEqual(making.body, { name: room, max_participants: MOST_PEOPLE, empty_timeout: 180, departure_timeout: 20 });
  assert.equal((await handle(request(join), SET, fetchImpl, NOW)).status, 200);
  assert.equal(asked.filter((each) => each.url.endsWith("CreateRoom")).length, 1);
});

test("of calls asked for all at once, only as many as there may be are left", async () => {
  const { asked, fetchImpl } = livekit();
  // Each finds nothing going on, having looked before any was made.
  let looking = 4;
  let looked;
  const all = new Promise((done) => (looked = done));
  const together = async (url, init) => {
    const answer = await fetchImpl(url, init);
    if (url.endsWith("ListRooms") && looking > 0) {
      if (--looking === 0) looked();
      await all;
    }
    return answer;
  };
  const answers = await Promise.all(["1", "2", "3", "4"].map((letter) => handle(request({ ...join, call: letter.repeat(32) }), SET, together, NOW)));
  assert.equal(answers.filter((each) => each.status === 200).length, MOST_CALLS);
  assert.equal(asked.filter((each) => each.url.endsWith("DeleteRoom")).length, 4 - MOST_CALLS);
});

test("taking somebody off and ending a call ask LiveKit for just that, with a token for just that", async () => {
  const { room } = nameOf(readConfig(SET), SECRET, CALL);
  const { asked, fetchImpl } = livekit();
  assert.equal((await handle(request({ ...join, do: "remove" }), SET, fetchImpl, NOW)).status, 200);
  assert.equal((await handle(request({ do: "end", secret: SECRET, call: CALL }), SET, fetchImpl, NOW)).status, 200);
  assert.match(asked[0].url, /RemoveParticipant$/);
  assert.deepEqual(asked[0].token.video, { room, roomAdmin: true });
  assert.deepEqual(asked[0].body, { room, identity: PERSON, revoke_token_ts: NOW / 1000 });
  assert.match(asked[1].url, /DeleteRoom$/);
  assert.deepEqual(asked[1].token.video, { roomCreate: true });
  assert.deepEqual(asked[1].body, { room });
});

test("somebody who has left, or a call that's over, is no trouble", async () => {
  for (const what of ["remove", "end"])
    assert.equal((await handle(request({ ...join, do: what }), SET, livekit([], 404).fetchImpl, NOW)).status, 200);
});

test("a missing room service operation cannot produce a join pass", quiet(async () => {
  for (const missing of ["ListRooms", "CreateRoom"]) {
    const { fetchImpl } = livekit();
    const answer = await handle(request(join), SET, (url, init) =>
      url.endsWith(missing) ? new Response(null, { status: 404 }) : fetchImpl(url, init), NOW);
    assert.equal(answer.status, 502, missing);
  }
}));

test("LiveKit refusing, or not there, is said without what it said", quiet(async () => {
  assert.equal((await handle(request(join), SET, livekit([], 401).fetchImpl, NOW)).status, 502);
  const gone = await handle(request(join), SET, async () => { throw new Error("secret detail"); }, NOW);
  assert.equal(gone.status, 502);
  assert.doesNotMatch(await gone.text(), /secret detail/);
}));

test("anything else is refused before LiveKit is asked", async () => {
  const { asked, fetchImpl } = livekit();
  for (const body of ["", "null", "[]", "{", "x".repeat(2000), { ...join, do: "list" }, { ...join, secret: "short" }, { ...join, call: "../rooms" },
    { ...join, person: "" }, { ...join, do: "remove", person: undefined }, { ...join, secret: [SECRET] }])
    assert.equal((await handle(request(body), SET, fetchImpl, NOW)).status, 400);
  assert.equal(asked.length, 0);
});

test("the body limit cancels an oversized stream before it finishes", async () => {
  let cancelled = false;
  const body = new ReadableStream({
    start(controller) {
      controller.enqueue(new Uint8Array(700));
      controller.enqueue(new Uint8Array(700));
    },
    cancel() { cancelled = true; }
  });
  const streamed = new Request("https://www.uncloud.life/api/calls", { method: "POST", body, duplex: "half" });
  const { asked, fetchImpl } = livekit();
  assert.equal((await handle(streamed, SET, fetchImpl, NOW)).status, 400);
  assert.equal(cancelled, true);
  assert.equal(asked.length, 0);
});
