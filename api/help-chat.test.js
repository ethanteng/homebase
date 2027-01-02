const test = require("node:test");
const assert = require("node:assert/strict");

const handler = require("./help-chat.js");

const SITE = "https://www.uncloud.life";
const ENV = { ANTHROPIC_API_KEY: "sk-ant-test" };
const asks = (...texts) => ({ messages: texts.map((text, index) => ({ from: index % 2 ? "help" : "you", text })) });
const says = (said, stop = "end_turn") => ({ stop_reason: stop, content: [{ type: "thinking", thinking: "" }, { type: "text", text: typeof said === "string" ? said : JSON.stringify(said) }] });

/** Asks the function, with Claude answering what's given, and returns what it said, asked and logged. */
async function ask({ body = asks("Where is the Trash?"), claude = says({ answer: "Here.", sources: [], email: false }), status = 200, env = ENV, method = "POST", headers = {}, now = 0, keep = false } = {}) {
  if (!keep) handler.forget();
  const calls = [];
  const logs = [];
  const response = { headers: {}, setHeader(name, value) { this.headers[name] = value; }, status(code) { this.code = code; return this; }, json(value) { this.body = value; return this; } };
  const real = console.error;
  console.error = (...parts) => logs.push(parts.join(" "));
  try {
    await handler({ method, headers: { origin: SITE, host: "www.uncloud.life", "x-real-ip": "203.0.113.1", ...headers }, body }, response, env, async (url, options) => {
      calls.push({ url, ...options, body: JSON.parse(options.body) });
      if (claude instanceof Error) throw claude;
      return new Response(JSON.stringify(claude), { status });
    }, now);
  } finally {
    console.error = real;
  }
  return { response, calls, logs };
}

test("a question goes to Claude with the whole guide, cached, and the answer comes back with its sections named", async () => {
  const { response, calls } = await ask({ claude: says({ answer: "Open **Trash**.", sources: ["/help/files#trash", "/help/files#trash", "/help/nowhere"], email: false }) });
  assert.equal(response.code, 200);
  assert.equal(response.headers["Cache-Control"], "no-store");
  assert.deepEqual(response.body, { answer: "Open **Trash**.", sources: [{ href: "/help/files#trash", title: "Trash" }], email: false });
  assert.equal(calls.length, 1);
  const [{ url, headers, body }] = calls;
  assert.equal(url, "https://api.anthropic.com/v1/messages");
  assert.equal(headers["x-api-key"], "sk-ant-test");
  assert.equal(body.model, "claude-sonnet-5-6");
  assert.deepEqual(body.system[0].cache_control, { type: "ephemeral" });
  for (const part of ["[/help/files#trash]", "[/help/privacy]", "### Can I get a refund? [/faq]"]) assert.ok(body.system[0].text.includes(part), `the guide lacks ${part}`);
  assert.deepEqual(body.messages, [{ role: "user", content: "Where is the Trash?" }]);
});

test("a follow-up brings what was said before it, up to the last four questions", async () => {
  const { calls } = await ask({ body: asks("One?", "First.", "Two?") });
  assert.deepEqual(calls[0].body.messages, [{ role: "user", content: "One?" }, { role: "assistant", content: "First." }, { role: "user", content: "Two?" }]);
  const long = await ask({ body: asks(...Array.from({ length: 21 }, (_, index) => `${index}`)) });
  assert.deepEqual(long.calls[0].body.messages.map((one) => one.content), ["12", "13", "14", "15", "16", "17", "18", "19", "20"]);
  assert.equal(long.calls[0].body.messages[0].role, "user");
});

test("links that aren't in the guide are left as words", async () => {
  const answer = "See [Trash](/help/files#trash), [this](https://evil.example/x), [that](/help/made-up), [Get it](https://login.tailscale.com/admin/machines) and [privacy](/privacy).";
  const { response } = await ask({ claude: says({ answer, sources: [], email: true }) });
  assert.equal(response.body.answer, "See [Trash](/help/files#trash), this, that, [Get it](https://login.tailscale.com/admin/machines) and [privacy](/privacy).");
  assert.equal(response.body.email, true);
});

test("only our own pages can ask, and only with a conversation that ends in a question", async () => {
  for (const origin of ["https://evil.example", "null", undefined, "http://www.uncloud.life"]) {
    const { response, calls } = await ask({ headers: { origin } });
    assert.equal(response.code, 403, `${origin} was let in`);
    assert.equal(calls.length, 0);
  }
  assert.equal((await ask({ headers: { origin: "https://preview.vercel.app", host: "preview.vercel.app" } })).response.code, 200);
  const bad = [null, "", "not json", "[]", {}, { messages: "hi" }, { messages: [] }, asks("Question?", "Answer."), asks("  "), asks("x".repeat(1001)),
    { messages: [{ from: "help", text: "x" }] }, { messages: [{ from: "you", text: 5 }] }, { messages: [null] }, { messages: [{ from: "system", text: "x" }] }];
  for (const body of bad) {
    const { response, calls } = await ask({ body });
    assert.equal(response.code, 400, `${JSON.stringify(body)?.slice(0, 60)} was let in`);
    assert.equal(calls.length, 0);
  }
  assert.equal((await ask({ body: JSON.stringify(asks("As text?")) })).response.code, 200);
  const got = await ask({ method: "GET" });
  assert.equal(got.response.code, 405);
  assert.equal(got.response.headers.Allow, "POST");
});

test("one visitor gets twenty questions in ten minutes, and nobody else is held up", async () => {
  handler.forget();
  for (let n = 0; n < 20; n += 1) assert.equal((await ask({ keep: true, now: n })).response.code, 200);
  const over = await ask({ keep: true, now: 20 });
  assert.equal(over.response.code, 429);
  assert.equal(over.calls.length, 0);
  assert.equal((await ask({ keep: true, now: 20, headers: { "x-real-ip": "203.0.113.2" } })).response.code, 200);
  assert.equal((await ask({ keep: true, now: 10 * 60_000 + 5 })).response.code, 200);
});

test("an answer that was cut short, garbled or refused never shows as one", async () => {
  for (const claude of [says({ answer: "Half", sources: [], email: false }, "max_tokens"), says({ answer: "x", sources: [], email: false }, "schema_enforcement_failed"), says("{"), says({ answer: " ", sources: [], email: false }), {}]) {
    const { response, logs } = await ask({ claude });
    assert.equal(response.code, 502);
    assert.equal(logs.length, 1);
  }
  const { response } = await ask({ claude: { stop_reason: "refusal", content: [] } });
  assert.equal(response.code, 200);
  assert.equal(response.body.email, true);
});

test("when Claude can't be asked it says so, and no log has the question or the key", async () => {
  const body = asks("My secret question?");
  const error = { type: "error", error: { type: "invalid_request_error", message: "My secret question? sk-ant-test" } };
  const failures = [await ask({ body, env: {} }), await ask({ body, claude: error, status: 400 }), await ask({ body, claude: new TypeError("My secret question?") })];
  assert.deepEqual(failures.map(({ response }) => response.code), [503, 502, 502]);
  for (const { logs, response } of failures) {
    assert.equal(logs.length, 1);
    assert.doesNotMatch(logs.join() + JSON.stringify(response.body), /secret|sk-ant/);
  }
});
