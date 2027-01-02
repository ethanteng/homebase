// The "Ask a question" button on every help page, and the panel it opens (api/help-chat.js answers). The conversation is
// kept in this tab, so it's still there on the next help page and gone when the tab is closed.
const KEPT = "uncloud-help-chat";
const EMAIL = "hello@uncloud.life";
const MAX_MESSAGES = 9;
const phone = window.matchMedia("(max-width: 560px)");

const icon = (path) => `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${path}</svg>`;

/** An element with what's in it: text stays text, whatever it looks like. */
function make(tag, attributes = {}, ...children) {
  const element = document.createElement(tag);
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
  element.append(...children);
  return element;
}

const button = make("button", { type: "button", class: "help-chat-button", "aria-haspopup": "dialog" });
button.innerHTML = `${icon('<path d="M21 12a8 8 0 0 1-8 8H4l2-3.2A8 8 0 1 1 21 12Z"/>')}Ask a question`;

const panel = make("dialog", { class: "help-chat", "aria-labelledby": "help-chat-title" });
panel.innerHTML = `<header>
    <h2 id="help-chat-title">Ask a question</h2>
    <button type="button" class="help-chat-close" aria-label="Close">${icon('<path d="M6 6l12 12M18 6 6 18"/>')}</button>
  </header>
  <div class="help-chat-log" role="log" tabindex="0" aria-label="Conversation"></div>
  <form>
    <input type="text" name="question" maxlength="1000" autocomplete="off" enterkeyhint="send" aria-label="Your question" aria-describedby="help-chat-note" />
    <button type="submit" aria-label="Send">${icon('<path d="M12 19V5M5 12l7-7 7 7"/>')}</button>
  </form>
  <p id="help-chat-note" class="help-chat-note">An AI answers, from this guide. It can’t see your Uncloud.</p>`;

const log = panel.querySelector(".help-chat-log");
const form = panel.querySelector("form");
const input = form.elements.question;
const send = form.querySelector("button");

let messages = [];
let pending = null;

function keep() {
  try {
    sessionStorage.setItem(KEPT, JSON.stringify({ messages, open: panel.open && !phone.matches }));
  } catch {
    // Storage can be off. The chat still works; it just won't follow to the next page.
  }
}

function recall() {
  try {
    const kept = JSON.parse(sessionStorage.getItem(KEPT));
    return Array.isArray(kept?.messages) ? kept : null;
  } catch {
    return null;
  }
}

/** Only ours and the web's: an address of any other kind stays as words. */
const isLink = (href) => /^(https:\/\/|\/(?!\/))/.test(href);

/** **bold**, `commands` and [links](/help) in a line. */
function inline(text) {
  const parts = [];
  let end = 0;
  for (const match of text.matchAll(/\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(([^)\s]+)\)/g)) {
    parts.push(text.slice(end, match.index));
    end = match.index + match[0].length;
    const [, bold, code, words, href] = match;
    if (bold) parts.push(make("strong", {}, ...inline(bold)));
    else if (code) parts.push(make("code", {}, code));
    else if (isLink(href)) parts.push(make("a", { href }, ...inline(words)));
    else parts.push(...inline(words));
  }
  parts.push(text.slice(end));
  return parts.filter((part) => part !== "");
}

/** An answer's paragraphs and lists, with a list inside a step kept inside it. */
function formatted(text) {
  const blocks = [];
  let lists = [];
  let paragraph = null;
  for (const line of text.split("\n")) {
    if (!line.trim()) {
      paragraph = null;
      continue;
    }
    const item = line.match(/^(\s*)(?:([-*•])|(\d+)[.)])\s+(.*)$/);
    if (item) {
      paragraph = null;
      const depth = item[1].length;
      while (lists.length && lists.at(-1).depth > depth) lists.pop();
      const tag = item[2] ? "ul" : "ol";
      let list = lists.at(-1);
      if (!list || list.depth < depth || list.element.localName !== tag) {
        if (list?.depth === depth) lists.pop();
        const within = lists.at(-1)?.element.lastElementChild;
        list = { depth, element: make(tag, item[3] && item[3] !== "1" ? { start: item[3] } : {}) };
        if (within) within.append(list.element);
        else blocks.push(list.element);
        lists.push(list);
      }
      list.element.append(make("li", {}, ...inline(item[4])));
    } else if (/^\s/.test(line) && lists.length) {
      lists.at(-1).element.lastElementChild.append(make("p", {}, ...inline(line.trim())));
    } else if (paragraph) {
      paragraph.append(make("br"), ...inline(line.trim()));
    } else {
      lists = [];
      paragraph = make("p", {}, ...inline(line.trim()));
      blocks.push(paragraph);
    }
  }
  return blocks;
}

/** Starts an email with what was asked up to there: a follow-up such as "and on Windows?" says little by itself. */
function email(index) {
  let body = "";
  for (const { from, text } of messages.slice(0, index).reverse()) {
    if (from !== "you") continue;
    if (body && body.length + text.length > 1500) break;
    body = body ? `${text}\n\n${body}` : text;
  }
  // Not a link, so the question can't end up in the site's analytics as an address that was clicked.
  window.location.href = `mailto:${EMAIL}?subject=${encodeURIComponent("A question about Uncloud")}&body=${encodeURIComponent(body.replaceAll("\n", "\r\n"))}`;
}

function show(message, index) {
  if (message.from === "you") return make("p", { class: "help-chat-asked" }, message.text);
  const answer = make("div", { class: "help-chat-answer" }, ...formatted(message.text));
  const next = make("div", { class: "help-chat-next" });
  if (message.email) {
    const write = make("button", { type: "button", class: "help-chat-email" });
    write.innerHTML = `${icon('<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/>')}Email us this question`;
    write.addEventListener("click", () => email(index));
    next.append(write);
  }
  for (const { href, title } of message.sources ?? []) if (isLink(href)) next.append(make("a", { href }, title));
  if (next.childElementCount) answer.append(next);
  return answer;
}

/** Puts something new at the end, scrolled to where it starts, so a long answer is read from the top. */
function add(element) {
  log.append(element);
  log.scrollTop += element.getBoundingClientRect().top - log.getBoundingClientRect().top - 16;
}

function label() {
  input.placeholder = messages.length ? "Ask another question" : "Ask a question";
}

function showRetry(message) {
  const again = make("button", { type: "button" }, "Try again");
  again.addEventListener("click", () => {
    input.focus();
    ask();
  });
  add(make("div", { class: "help-chat-failed" },
    make("p", {}, message, " You can also email ", make("a", { href: `mailto:${EMAIL}` }, EMAIL), "."), again));
}

function showConversation() {
  log.replaceChildren(...messages.map(show));
  if (messages.at(-1)?.from === "you") showRetry("This question is still unanswered.");
  label();
  log.scrollTop = log.scrollHeight;
}

/** Asks the last question there is, which has no answer yet. */
async function ask() {
  if (pending) return;
  const request = new AbortController();
  pending = request;
  send.disabled = true;
  log.querySelector(".help-chat-failed")?.remove();
  const looking = make("p", { class: "help-chat-looking" }, "Looking in the guide…");
  add(looking);
  let answer = null;
  const timeout = setTimeout(() => request.abort(), 60_000);
  try {
    const response = await fetch("/api/help-chat", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ messages: messages.slice(-MAX_MESSAGES).map(({ from, text }) => ({ from, text })) }),
      signal: request.signal,
    });
    const result = await response.json();
    if (response.ok && typeof result.answer === "string") answer = { from: "help", text: result.answer, sources: result.sources, email: result.email };
  } catch {
    // Offline, too slow, or not our own answer: they can try again.
  } finally {
    clearTimeout(timeout);
  }
  if (pending !== request) return;
  looking.remove();
  pending = null;
  send.disabled = false;
  if (answer) {
    messages.push(answer);
    keep();
    add(show(answer, messages.length - 1));
    return;
  }
  showRetry("That didn’t work. You can try again later.");
}

function open() {
  if (panel.open) return;
  // On a phone it's the whole screen, so the page behind it is out of reach. Beside the page, both can be used.
  if (phone.matches) panel.showModal();
  else panel.show();
  button.hidden = true;
  label();
  fit();
  log.scrollTop = log.scrollHeight;
  keep();
}

button.addEventListener("click", () => {
  open();
  input.focus();
});
panel.querySelector(".help-chat-close").addEventListener("click", () => panel.close());
panel.addEventListener("keydown", (event) => {
  if (event.key !== "Escape" || event.isComposing) return;
  event.preventDefault();
  panel.close();
});
panel.addEventListener("close", () => {
  // Open again already: it only changed between covering the page and sitting beside it.
  if (panel.open) return;
  button.hidden = false;
  button.focus();
  keep();
});
// A link leads to a part of the guide, which on a phone is behind the panel.
log.addEventListener("click", (event) => {
  if (phone.matches && event.target.closest("a[href^='/']")) panel.close();
});

form.addEventListener("submit", (event) => {
  event.preventDefault();
  const text = input.value.trim();
  if (!text || pending) return;
  // One that failed is replaced by what's asked instead.
  if (messages.at(-1)?.from === "you") {
    messages.pop();
    [...log.querySelectorAll(".help-chat-asked")].at(-1)?.remove();
  }
  input.value = "";
  messages.push({ from: "you", text });
  keep();
  label();
  add(show(messages.at(-1)));
  // The send button can't keep the focus while it's off. On a phone, letting go puts the keyboard away from the answer.
  if (phone.matches) input.blur();
  else input.focus();
  ask();
});

/** Keeps the box above a phone's keyboard, which covers the page rather than making it shorter. */
function fit() {
  const view = window.visualViewport;
  if (!view) return;
  panel.style.setProperty("--help-chat-top", `${view.offsetTop}px`);
  panel.style.setProperty("--help-chat-height", `${view.height}px`);
}
window.visualViewport?.addEventListener("resize", fit);
window.visualViewport?.addEventListener("scroll", fit);

// Turning a phone or narrowing a window changes which of the two it is.
phone.addEventListener("change", () => {
  if (!panel.open) return;
  panel.close();
  open();
});

const kept = recall();
messages = kept?.messages ?? [];
showConversation();
document.body.append(button, panel);
if (kept?.open && !phone.matches) {
  open();
  // Opening takes the focus, which on a new page belongs to the page.
  document.activeElement?.blur();
}

// A restored page can be older than the conversation in this tab. A request made by that page
// must never replace answers from a page the visitor has since used.
window.addEventListener("pagehide", () => {
  pending?.abort();
  pending = null;
});
window.addEventListener("pageshow", (event) => {
  if (!event.persisted) return;
  messages = recall()?.messages ?? messages;
  send.disabled = false;
  showConversation();
});
