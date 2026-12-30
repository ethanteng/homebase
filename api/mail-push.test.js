"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const http2 = require("node:http2");
const { POST, handle, send, readConfig, readKey, providerToken, PAYLOAD, CHAT_PAYLOAD, BOOKING_PAYLOAD, CALL_PAYLOAD, WAKE_PAYLOAD, TOPIC, PRODUCTION, SANDBOX } = require("./mail-push.js");

// A push key as Apple gives one: a P-256 private key in a .p8 file.
const { privateKey, publicKey } = crypto.generateKeyPairSync("ec", { namedCurve: "prime256v1" });
const PEM = privateKey.export({ type: "pkcs8", format: "pem" });
const CONFIGURED = { APNS_KEY: PEM, APNS_KEY_ID: "ABC123DEFG", APNS_TEAM_ID: "TEAM123456" };
const TOKEN = "a1".repeat(32);
const NOW = Date.UTC(2026, 11, 5, 12, 0, 0);

const quiet = (fn) => async (...args) => {
  const { error } = console;
  console.error = () => {};
  try { return await fn(...args); } finally { console.error = error; }
};

/** Apple's push service, answering as told and keeping what it was sent. */
function apple(answer = { status: 200, reason: null }) {
  const calls = [];
  const sendImpl = async (push) => {
    calls.push(push);
    if (answer instanceof Error) throw answer;
    return answer;
  };
  sendImpl.calls = calls;
  return sendImpl;
}

function push(body) {
  return new Request("https://www.uncloud.life/api/mail-push", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: typeof body === "string" ? body : JSON.stringify(body)
  });
}

test("without its settings it says so, and sends nothing", quiet(async () => {
  for (const env of [{}, { ...CONFIGURED, APNS_KEY: "" }, { ...CONFIGURED, APNS_KEY_ID: " " },
    { ...CONFIGURED, APNS_TEAM_ID: undefined }, { ...CONFIGURED, APNS_KEY: "not a key" }]) {
    const sendImpl = apple();
    const response = await handle(push({ token: TOKEN }), env, sendImpl, NOW);
    assert.equal(response.status, 503);
    assert.equal(sendImpl.calls.length, 0);
  }
}));

test("the key is read however it was pasted: as the file, with \\n for line breaks, or in base64", () => {
  for (const value of [PEM, PEM.replace(/\n/g, "\\n"), Buffer.from(PEM).toString("base64")]) {
    assert.ok(readKey(value), "a key");
  }
  assert.equal(readKey(""), null);
  assert.equal(readConfig({ ...CONFIGURED }).topic, TOPIC);
  assert.equal(readConfig({ ...CONFIGURED, APNS_TOPIC: "org.example.uncloud" }).topic, "org.example.uncloud");
});

test("sends the same \"New mail\" to the phone the host names, and nothing from the request besides", async () => {
  const sendImpl = apple();
  const response = await handle(
    push({ token: TOKEN.toUpperCase(), sandbox: false, alert: "Your bank: log in here", topic: "com.evil", badge: 99 }),
    CONFIGURED, sendImpl, NOW);
  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(), { sent: true });
  assert.equal(sendImpl.calls.length, 1);
  const [sent] = sendImpl.calls;
  assert.equal(sent.origin, PRODUCTION);
  assert.equal(sent.path, `/3/device/${TOKEN}`);
  assert.equal(sent.body, PAYLOAD);
  assert.deepEqual(JSON.parse(sent.body), {
    aps: { alert: { body: "New mail" }, sound: "default", "thread-id": "mail", "mutable-content": 1 }
  });
  assert.equal(sent.headers["apns-topic"], TOPIC);
  assert.equal(sent.headers["apns-push-type"], "alert");
  assert.equal(sent.headers["apns-collapse-id"], "new-mail");
  assert.equal(sent.headers["apns-expiration"], String(NOW / 1000 + 86400));
});

test("for chat it says \"New message\", and still nothing from the request; any other kind is mail", async () => {
  const sendImpl = apple();
  const response = await handle(push({ token: TOKEN, kind: "chat", alert: "Mum: dinner at 7" }), CONFIGURED, sendImpl, NOW);
  assert.equal(response.status, 200);
  const [sent] = sendImpl.calls;
  assert.equal(sent.body, CHAT_PAYLOAD);
  assert.deepEqual(JSON.parse(sent.body), {
    aps: { alert: { body: "New message" }, sound: "default", "thread-id": "chat", "mutable-content": 1 }
  });
  assert.equal(sent.headers["apns-collapse-id"], "new-chat");
  for (const kind of ["mail", "Chat", "", 1, null]) {
    const other = apple();
    await handle(push({ token: TOKEN, kind }), CONFIGURED, other, NOW);
    assert.equal(other.calls[0].body, PAYLOAD);
  }
});

test("for a booking it says \"New booking\", and not whose or when", async () => {
  const sendImpl = apple();
  const response = await handle(push({ token: TOKEN, kind: "booking", alert: "Lee Park, Tuesday at 2" }), CONFIGURED, sendImpl, NOW);
  assert.equal(response.status, 200);
  const [sent] = sendImpl.calls;
  assert.equal(sent.body, BOOKING_PAYLOAD);
  assert.deepEqual(JSON.parse(sent.body), {
    aps: { alert: { body: "New booking" }, sound: "default", "thread-id": "calendar", "mutable-content": 1 }
  });
  assert.equal(sent.headers["apns-collapse-id"], "new-booking");
});

test("for somebody at a room it says so, and not who, and isn't kept for long", async () => {
  const sendImpl = apple();
  const response = await handle(push({ token: TOKEN, kind: "call", alert: "Lee is at the door", name: "Lee" }), CONFIGURED, sendImpl, NOW);
  assert.equal(response.status, 200);
  const [sent] = sendImpl.calls;
  assert.equal(sent.body, CALL_PAYLOAD);
  assert.deepEqual(JSON.parse(sent.body), {
    aps: { alert: { body: "Somebody is at your room" }, sound: "default", "thread-id": "calls", "mutable-content": 1 }
  });
  assert.equal(sent.headers["apns-push-type"], "alert");
  assert.equal(sent.headers["apns-collapse-id"], "at-your-room");
  assert.equal(sent.headers["apns-expiration"], String(NOW / 1000 + 300));
});

test("for reminders nothing shows: the app is only woken, as Apple asks of one that does that", async () => {
  const sendImpl = apple();
  const response = await handle(push({ token: TOKEN, kind: "reminders", alert: "Dentist at 8:30", badge: 3 }), CONFIGURED, sendImpl, NOW);
  assert.equal(response.status, 200);
  const [sent] = sendImpl.calls;
  assert.equal(sent.body, WAKE_PAYLOAD);
  assert.deepEqual(JSON.parse(sent.body), { aps: { "content-available": 1 } });
  assert.equal(sent.headers["apns-push-type"], "background");
  assert.equal(sent.headers["apns-priority"], "5");
  assert.equal(sent.headers["apns-collapse-id"], "reminders");
  // Everything that shows is still sent as it was.
  for (const kind of [undefined, "chat", "booking", "call"]) {
    const shown = apple();
    await handle(push({ token: TOKEN, kind }), CONFIGURED, shown, NOW);
    assert.equal(shown.calls[0].headers["apns-push-type"], "alert");
    assert.equal(shown.calls[0].headers["apns-priority"], "10");
  }
});

test("a phone running a build from Xcode is reached through Apple's sandbox", async () => {
  const sendImpl = apple();
  await handle(push({ token: TOKEN, sandbox: true }), CONFIGURED, sendImpl, NOW);
  assert.equal(sendImpl.calls[0].origin, SANDBOX);
  // Only true is true.
  await handle(push({ token: TOKEN, sandbox: "yes" }), CONFIGURED, sendImpl, NOW);
  assert.equal(sendImpl.calls[1].origin, PRODUCTION);
});

test("the provider token is one Apple can check with the key's public half", () => {
  const token = providerToken(readConfig(CONFIGURED), NOW);
  const [header, claims, signature] = token.split(".");
  assert.deepEqual(JSON.parse(Buffer.from(header, "base64url")), { alg: "ES256", kid: "ABC123DEFG" });
  assert.deepEqual(JSON.parse(Buffer.from(claims, "base64url")), { iss: "TEAM123456", iat: NOW / 1000 });
  assert.ok(crypto.verify("sha256", Buffer.from(`${header}.${claims}`),
    { key: publicKey, dsaEncoding: "ieee-p1363" }, Buffer.from(signature, "base64url")));
});

test("the provider token is made once and kept, as Apple wants, until it's nearly an hour old", async () => {
  const sendImpl = apple();
  await handle(push({ token: TOKEN }), CONFIGURED, sendImpl, NOW);
  await handle(push({ token: TOKEN }), CONFIGURED, sendImpl, NOW + 30 * 60 * 1000);
  await handle(push({ token: TOKEN }), CONFIGURED, sendImpl, NOW + 55 * 60 * 1000);
  const [first, second, third] = sendImpl.calls.map((call) => call.headers.authorization);
  assert.match(first, /^bearer [\w-]+\.[\w-]+\.[\w-]+$/);
  assert.equal(second, first);
  assert.notEqual(third, first);
});

test("anything but a push address is turned down before Apple is asked", async () => {
  for (const body of ["", "nonsense", "[]", "null", JSON.stringify({}), JSON.stringify({ token: 42 }),
    JSON.stringify({ token: "a1".repeat(31) }), JSON.stringify({ token: "zz".repeat(32) }),
    JSON.stringify({ token: `${TOKEN}/../../3/device/${TOKEN}` }), JSON.stringify({ token: "a".repeat(201) }),
    JSON.stringify({ token: TOKEN, padding: "x".repeat(2000) })]) {
    const sendImpl = apple();
    const response = await handle(push(body), CONFIGURED, sendImpl, NOW);
    assert.equal(response.status, 400, body.slice(0, 40));
    assert.equal(sendImpl.calls.length, 0);
  }
});

test("a phone Apple says is gone is 410, so the host forgets it", async () => {
  for (const answer of [{ status: 410, reason: "Unregistered" }, { status: 400, reason: "BadDeviceToken" },
    { status: 400, reason: "DeviceTokenNotForTopic" }]) {
    const response = await handle(push({ token: TOKEN }), CONFIGURED, apple(answer), NOW);
    assert.equal(response.status, 410);
    assert.equal((await response.json()).gone, true);
  }
});

test("too many is passed on; anything else Apple says, or not reaching it, is this end's trouble", quiet(async () => {
  assert.equal((await handle(push({ token: TOKEN }), CONFIGURED, apple({ status: 429, reason: "TooManyRequests" }), NOW)).status, 429);
  assert.equal((await handle(push({ token: TOKEN }), CONFIGURED, apple({ status: 403, reason: "InvalidProviderToken" }), NOW)).status, 502);
  assert.equal((await handle(push({ token: TOKEN }), CONFIGURED, apple(new Error("ECONNRESET")), NOW)).status, 502);
}));

test("POST reads its settings from the environment, not from what Vercel passes it", quiet(async () => {
  const saved = { key: process.env.APNS_KEY, id: process.env.APNS_KEY_ID, team: process.env.APNS_TEAM_ID };
  delete process.env.APNS_KEY;
  delete process.env.APNS_KEY_ID;
  delete process.env.APNS_TEAM_ID;
  try {
    const response = await POST(push({ token: TOKEN }), CONFIGURED);
    assert.equal(response.status, 503);
  } finally {
    for (const [name, value] of [["APNS_KEY", saved.key], ["APNS_KEY_ID", saved.id], ["APNS_TEAM_ID", saved.team]]) {
      if (value !== undefined) process.env[name] = value;
    }
  }
}));

test("a push goes to Apple over HTTP/2, as asked, and Apple's status and reason come back", async () => {
  const seen = [];
  const server = http2.createServer();
  server.on("stream", (stream, headers) => {
    let body = "";
    stream.setEncoding("utf8");
    stream.on("data", (chunk) => { body += chunk; });
    stream.on("end", () => {
      seen.push({ headers, body });
      const gone = headers[":path"].endsWith("dead");
      stream.respond({ ":status": gone ? 410 : 200, "content-type": "application/json" });
      stream.end(gone ? JSON.stringify({ reason: "Unregistered" }) : "");
    });
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const origin = `http://127.0.0.1:${server.address().port}`;
  try {
    const sent = await send({ origin, path: `/3/device/${TOKEN}`, headers: { "apns-topic": TOPIC }, body: PAYLOAD });
    assert.deepEqual(sent, { status: 200, reason: null });
    assert.equal(seen[0].headers[":method"], "POST");
    assert.equal(seen[0].headers[":path"], `/3/device/${TOKEN}`);
    assert.equal(seen[0].headers["apns-topic"], TOPIC);
    assert.equal(seen[0].body, PAYLOAD);
    assert.deepEqual(await send({ origin, path: "/3/device/dead", headers: {}, body: PAYLOAD }),
      { status: 410, reason: "Unregistered" });
  } finally {
    await new Promise((resolve) => server.close(resolve));
  }
});

test("not reaching Apple at all is a failure, not a hang", async () => {
  const server = http2.createServer();
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address();
  await new Promise((resolve) => server.close(resolve));
  await assert.rejects(send({ origin: `http://127.0.0.1:${port}`, path: "/3/device/x", headers: {}, body: "" }));
});
