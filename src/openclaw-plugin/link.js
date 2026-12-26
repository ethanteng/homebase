// The line between OpenClaw and Uncloud (docs/openclaw.md). This side always does the asking: it keeps one request
// waiting at Uncloud, which answers as soon as there's something for OpenClaw. Nothing here listens for anybody.
// It uses nothing of OpenClaw's, so it can be tested without it.
import { randomBytes } from "node:crypto";
import { chmod, mkdir, readFile, rename, writeFile } from "node:fs/promises";
import { hostname } from "node:os";
import { dirname } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";

/** How long Uncloud may hold a request that's waiting, and how long to give it to answer at all. */
const WAIT_SECONDS = 25;
const ANSWER_MS = 20_000;
/** How often a reply that's still being written is sent. */
const PARTIAL_MS = 400;
/** The longest a reply may be. Uncloud keeps no more than this either. */
export const LONGEST = 100_000;

export const newId = () => randomBytes(16).toString("hex");

/** Uncloud understood and said no, so asking the same again is no use. */
export class Refused extends Error {
  constructor(status, message) {
    super(message);
    this.name = "Refused";
    this.status = status;
  }
}

/**
 * An address to connect to, without a slash at its end. What's said and the key go there, so it has to be https, except
 * for an address on this computer or the home network, where Uncloud itself is often only http.
 */
export function addressOf(typed) {
  let url;
  try { url = new URL(String(typed ?? "").trim()); } catch { throw new Error("That isn't an address. It starts with https://."); }
  const host = url.hostname.replace(/^\[|\]$/g, "").toLowerCase();
  const near = host === "localhost" || host === "::1" || host.endsWith(".local") || !/[.:]/.test(host)
    || /^(127|10)\.\d+\.\d+\.\d+$/.test(host) || /^192\.168\.\d+\.\d+$/.test(host) || /^172\.(1[6-9]|2\d|3[01])\.\d+\.\d+$/.test(host);
  if (url.protocol !== "https:" && !(url.protocol === "http:" && near)) throw new Error("Uncloud's address has to start with https://.");
  if (url.username || url.password) throw new Error("Uncloud's address can't have a name or password in it.");
  return url.origin;
}

export class Link {
  /**
   * @param {{ url: string, code: string, file: string, version?: string, log?: (line: string) => void }} options
   * `file` is where the key is kept, readable by nobody else on this computer.
   */
  constructor({ url, code, file, version = "", log = () => {} }) {
    this.url = addressOf(url);
    this.code = code;
    this.file = file;
    this.version = version;
    this.log = log;
    // Uncloud tells one start of this from the next by it: what an earlier one was doing has stopped.
    this.run = newId();
    this.key = null;
  }

  async send(method, path, body, { signal, timeout = ANSWER_MS } = {}) {
    const within = AbortSignal.timeout(timeout);
    const response = await fetch(this.url + path, {
      method,
      headers: { ...(this.key ? { Authorization: `Bearer ${this.key}` } : {}), ...(body ? { "Content-Type": "application/json" } : {}) },
      // Half of an emoji, as a model's words or a cut can leave, isn't anything Uncloud can read.
      body: body ? JSON.stringify(body, (_, value) => (typeof value === "string" ? value.toWellFormed() : value)) : undefined,
      signal: signal ? AbortSignal.any([signal, within]) : within,
      // The key is for this address and no other.
      redirect: "error",
    });
    const text = await response.text();
    let said = null;
    try { said = JSON.parse(text); } catch { /* A page from something in between, which says nothing. */ }
    if (response.ok && said) return said;
    // Only a no from Uncloud itself is one. Something in between answers in its own way while Uncloud is away.
    const refusal = response.status >= 400 && response.status < 500 && response.status !== 408 && response.status !== 429 && said?.uncloud === true;
    if (refusal) throw new Refused(response.status, said.detail || `Uncloud answered ${response.status}.`);
    throw new Error(`Uncloud answered ${response.status}.`);
  }

  /** The same, asked again until it's answered: for what Uncloud mustn't miss. Each can be said twice without harm. */
  async sure(method, path, body, signal) {
    for (let tries = 0; ; tries++) {
      try { return await this.send(method, path, body, { signal }); }
      catch (error) {
        if (error instanceof Refused || signal?.aborted) throw error;
        await pause(tries, signal);
      }
    }
  }

  /**
   * Trades the code for a key, once. The key is made here and kept before it's sent, so an answer that goes missing
   * can't lose it: the same code with the same key is taken again.
   */
  async connect(signal) {
    let kept = null;
    try { kept = JSON.parse(await readFile(this.file, "utf8")); } catch { /* Not connected before. */ }
    if (kept?.url !== this.url || kept?.code !== this.code || !kept?.key) {
      kept = { url: this.url, code: this.code, key: randomBytes(32).toString("base64url"), connected: false };
      await this.keep(kept);
    }
    if (!kept.connected) {
      await this.sure("POST", "/openclaw/connect", { code: this.code, key: kept.key, name: hostname(), version: this.version }, signal);
      await this.keep({ ...kept, connected: true });
    }
    this.key = kept.key;
  }

  async keep(what) {
    await mkdir(dirname(this.file), { recursive: true, mode: 0o700 });
    const next = `${this.file}.${process.pid}.new`;
    await writeFile(next, JSON.stringify(what), { mode: 0o600 });
    await chmod(next, 0o600);
    await rename(next, this.file);
  }

  /**
   * Keeps asking Uncloud what there is until it's stopped, or Uncloud says this isn't connected any more. Each answer is
   * everything that's outstanding, not only what's new, so nothing is missed when either side starts again; what's
   * called here has to take being told the same thing twice.
   * @param {{ message(id): void, stop(id): void, decision(id, allow): void, up?(): void, down?(error): void }} on
   */
  async listen(on, signal) {
    let seen = "";
    let failed = 0;
    while (!signal.aborted) {
      try {
        const now = await this.send("GET", `/openclaw/next?run=${this.run}&seen=${encodeURIComponent(seen)}&wait=${WAIT_SECONDS}`, null,
          { signal, timeout: WAIT_SECONDS * 1000 + ANSWER_MS });
        failed = 0;
        seen = now.seen;
        on.up?.();
        for (const id of now.messages) on.message(id);
        for (const id of now.stops) on.stop(id);
        for (const { id, allow } of now.decisions) on.decision(id, allow === true);
      } catch (error) {
        if (signal.aborted) return;
        if (error instanceof Refused) throw error;
        on.down?.(error);
        await pause(failed++, signal);
      }
    }
  }

  /**
   * Takes a message to answer, or null when it isn't there to be answered any more. Taken once: OpenClaw can run things,
   * so a message is never answered twice, whatever goes wrong.
   */
  async take(id, signal) {
    try { return (await this.sure("POST", "/openclaw/take", { run: this.run, id }, signal)).message; }
    catch (error) {
      if (error instanceof Refused && (error.status === 404 || error.status === 409)) return null;
      throw error;
    }
  }

  /** Something OpenClaw says by itself, that nobody has just asked for. */
  async tell(text, signal) {
    const id = newId();
    await this.sure("POST", "/openclaw/say", { run: this.run, id, text: text.slice(0, LONGEST), done: true }, signal);
    return id;
  }

  finish(message, how, signal) {
    return this.sure("POST", "/openclaw/finish", { run: this.run, id: message, how }, signal);
  }

  ask(approval, signal) {
    return this.sure("POST", "/openclaw/ask", { run: this.run, ...approval }, signal);
  }

  settle(id, how, signal) {
    return this.sure("POST", "/openclaw/settle", { run: this.run, id, how }, signal);
  }
}

/** One answer, as it's written. What's on its way is sent one at a time and only the latest, so a slow line isn't flooded. */
export class Answer {
  constructor(link, message, signal) {
    this.link = link;
    this.message = message;
    this.signal = signal;
    this.id = newId();
    this.text = "";
    /** The last piece of it that was whole. */
    this.said = "";
    this.doing = null;
    this.dirty = false;
    this.sending = null;
    this.closed = false;
  }

  /** What it says so far, or what it's doing before it says anything. */
  partial({ text, doing }) {
    if (this.closed) return;
    // Told of late, or along with what comes after it, a piece that was whole isn't said again.
    if (text !== undefined && this.said) {
      if (text.startsWith(this.said)) text = text.slice(this.said.length).trimStart();
      if (this.said.startsWith(text.trim())) text = undefined;
    }
    if (text !== undefined && text !== this.text) { this.text = text; this.doing = null; this.dirty = true; }
    if (doing !== undefined && doing !== this.doing) { this.doing = doing; this.dirty = true; }
    if (this.dirty) this.sending ??= this.flush();
  }

  async flush() {
    try {
      while (this.dirty && !this.closed) {
        this.dirty = false;
        // One that's lost is made up for by the next, or by the whole of it at the end.
        await this.link.send("POST", "/openclaw/say", this.body(false), { signal: this.signal }).catch(() => {});
        await sleep(PARTIAL_MS, undefined, { signal: this.signal }).catch(() => {});
      }
    } finally { this.sending = null; }
  }

  body(done) {
    return { run: this.link.run, id: this.id, to: this.message, text: this.text.slice(0, LONGEST), doing: this.doing, done };
  }

  /** A whole piece of the answer. There can be several, each a message of its own. */
  async whole(text) {
    this.closed = true;
    await this.sending;
    this.text = text;
    this.doing = null;
    await this.link.sure("POST", "/openclaw/say", this.body(true), this.signal);
    this.id = newId();
    this.said = text;
    this.text = "";
    this.dirty = false;
    this.closed = false;
  }

  /** No more of it, however it ended. */
  async end(how) {
    this.closed = true;
    await this.sending;
    await this.link.finish(this.message, how, this.signal);
  }
}

/** Waits longer each time, up to half a minute, and never quite as long as another would. */
async function pause(tries, signal) {
  const most = Math.min(30_000, 1000 * 2 ** Math.min(tries, 5));
  await sleep(most / 2 + Math.random() * most / 2, undefined, { signal }).catch(() => {});
}
