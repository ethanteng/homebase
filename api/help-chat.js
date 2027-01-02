"use strict";

// Answers the questions people ask in the help pages' chat (landing/help-chat.js). Claude gets the whole help guide and FAQ
// (landing/help-guide.json) with every question and answers from those alone, so there's no search index to keep. The
// guide is cached, which makes a question soon after another about a tenth of the price.
//
//   { "messages": [{ "from": "you", "text": "…" }, { "from": "help", "text": "…" }, { "from": "you", "text": "…" }] }
//     → { "answer": "…", "sources": [{ "href": "/help/files#trash", "title": "Trash" }], "email": false }
//
// Nothing is kept, and what was asked is never logged. Every question costs money, so each visitor gets so many; the
// firewall's own limit and the key's spending cap (landing/README.md) hold when there are many servers or many visitors.

const { guide, faq, titles } = require("../landing/help-guide.json");

const MODEL = "claude-sonnet-5-6";
const SITES = ["https://www.uncloud.life", "https://uncloud.life"];
const MAX_QUESTION = 1000;
const MAX_ANSWER = 4000;
/** How much of a conversation Claude is reminded of: the last four questions with their answers, and the new one. */
const MAX_MESSAGES = 9;
const ASK_TIMEOUT_MS = 45_000;
const LIMIT = { questions: 20, every: 10 * 60_000 };

const SYSTEM = `You answer questions on the help pages of Uncloud, a personal cloud that runs on a Mac at home. People reading are customers, members of their household, and people thinking about buying. Most aren't technical. You speak for Uncloud, so say "we" and "us".

Everything you know about Uncloud is in the help guide and FAQ below.

- Answer only from the guide and FAQ. If they don't answer the question, say so plainly and suggest emailing hello@uncloud.life. Never guess at features, prices, dates or steps, and don't fill gaps from what you know about other products.
- If only part of a question is answered there, answer that part and say which part isn't.
- If something in the question is mistaken, correct it.
- Mention anything in the guide that could lose the person's files, passwords or access if they missed it.
- Be brief: a sentence or two, or short numbered steps when there are steps. Use the exact names of buttons and menus, in bold.
- Write in American English, in plain words.
- You can't see anyone's Uncloud, account or purchase, and can't change anything for them. If someone pastes a password, install code or recovery kit, tell them not to share it here.
- If asked about this chat: answers are written by Claude, an AI made by Anthropic, which gets what's typed here. We don't keep it ourselves. Our [privacy policy](/privacy) says more.
- If asked about anything other than Uncloud, say you can only help with Uncloud.

What you give back:
- "answer" is Markdown: paragraphs, lists, **bold**, \`commands\`, and links only to addresses in the guide. No headings, tables or code blocks.
- "sources" is the one or two sections that answer it best, each an address shown in square brackets in the guide, such as /help/files#trash. The page shows them as buttons under the answer, so don't list them in the answer as well. Leave it empty if nothing there helps.
- "email" is true when the person needs to write to us: the guide doesn't have all of the answer, or says to email us. The page then shows a button that starts the email.

<guide>
${guide}
</guide>

<faq>
${faq}
</faq>`;

const FORMAT = {
  type: "json_schema",
  schema: {
    type: "object",
    properties: { answer: { type: "string" }, sources: { type: "array", items: { type: "string" } }, email: { type: "boolean" } },
    required: ["answer", "sources", "email"],
    additionalProperties: false
  }
};

/** The conversation as Claude takes it, or null if it isn't one that ends with a question. */
function readConversation(request) {
  let body;
  try {
    // Vercel parses the body when it's first read, and throws if it isn't JSON.
    body = typeof request.body === "string" ? JSON.parse(request.body) : request.body;
  } catch {
    return null;
  }
  if (!Array.isArray(body?.messages)) return null;
  const messages = [];
  for (const [index, one] of body.messages.slice(-MAX_MESSAGES).entries()) {
    const text = typeof one?.text === "string" ? one.text.trim() : "";
    const asked = index % 2 === 0;
    if (!text || one.from !== (asked ? "you" : "help") || (asked && text.length > MAX_QUESTION)) return null;
    messages.push({ role: asked ? "user" : "assistant", content: text.slice(0, MAX_ANSWER) });
  }
  return messages.length % 2 === 1 ? messages : null;
}

/** When each visitor asked lately. Each server has its own, so this slows one visitor down and no more. */
const asked = new Map();
function tooMany(visitor, now) {
  const recent = (asked.get(visitor) ?? []).filter((time) => now - time < LIMIT.every);
  if (recent.length >= LIMIT.questions) return true;
  asked.delete(visitor);
  asked.set(visitor, [...recent, now]);
  // Oldest first, so what goes is whoever hasn't asked for longest.
  if (asked.size > 5000) asked.delete(asked.keys().next().value);
  return false;
}

/** An answer with any link the guide doesn't have left as words. */
const withRealLinks = (answer) => answer.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (link, words, href) =>
  Object.hasOwn(titles, href) || href === "/privacy" || guide.includes(`(${href})`) || faq.includes(`(${href})`) ? link : words);

/** What Claude said, as the page shows it, or null if it isn't a whole answer. */
function readAnswer(message) {
  if (message?.stop_reason === "refusal") return { answer: "I can’t help with that here. You can email us instead.", sources: [], email: true };
  if (message?.stop_reason !== "end_turn") return null;
  try {
    const said = JSON.parse(message.content.filter((block) => block.type === "text").map((block) => block.text).join(""));
    if (typeof said.answer !== "string" || !said.answer.trim() || !Array.isArray(said.sources)) return null;
    const sources = [...new Set(said.sources)].filter((href) => Object.hasOwn(titles, href)).slice(0, 2);
    return { answer: withRealLinks(said.answer.trim()), sources: sources.map((href) => ({ href, title: titles[href] })), email: said.email === true };
  } catch {
    return null;
  }
}

async function handler(request, response, env = process.env, fetchImpl = fetch, now = Date.now()) {
  response.setHeader("Cache-Control", "no-store");

  if (request.method !== "POST") {
    response.setHeader("Allow", "POST");
    return response.status(405).json({ error: "method" });
  }
  // Browsers always say which site a request like this is from, so another site can't put its visitors' questions on our
  // bill. A Preview's own address is allowed, but only production has the key.
  const { origin, host } = request.headers;
  if (!SITES.includes(origin) && origin !== `https://${host}`) return response.status(403).json({ error: "origin" });

  const messages = readConversation(request);
  if (!messages) return response.status(400).json({ error: "messages" });

  const key = env.ANTHROPIC_API_KEY?.trim();
  if (!key) {
    console.error("Help chat: ANTHROPIC_API_KEY isn't set.");
    return response.status(503).json({ error: "off" });
  }
  // Vercel sets this itself, so a visitor can't make one up.
  if (tooMany(request.headers["x-real-ip"] ?? "unknown", now)) return response.status(429).json({ error: "limit" });

  try {
    const answered = await fetchImpl("https://api.anthropic.com/v1/messages", {
      method: "POST",
      headers: { "content-type": "application/json", "x-api-key": key, "anthropic-version": "2023-06-01" },
      body: JSON.stringify({
        model: MODEL,
        max_tokens: 4000,
        output_config: { effort: "medium", format: FORMAT },
        system: [{ type: "text", text: SYSTEM, cache_control: { type: "ephemeral" } }],
        messages
      }),
      redirect: "error",
      signal: AbortSignal.timeout(ASK_TIMEOUT_MS)
    });
    const message = await answered.json().catch(() => null);
    if (!answered.ok) {
      // The kind of error only: its message can quote what was asked.
      console.error(`Help chat: Claude responded ${answered.status} ${message?.error?.type ?? ""}`.trim());
      return response.status(502).json({ error: "claude" });
    }
    const answer = readAnswer(message);
    if (answer) return response.status(200).json(answer);
    console.error(`Help chat: no whole answer (${message?.stop_reason}).`);
  } catch (error) {
    console.error(`Help chat: Claude couldn't be asked (${error?.name}).`);
  }
  return response.status(502).json({ error: "claude" });
}

module.exports = handler;
module.exports.forget = () => asked.clear();
