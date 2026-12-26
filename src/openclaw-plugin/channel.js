// OpenClaw's side of the Uncloud channel (docs/openclaw.md): one person, talking to it from their Home.
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { createApproverRestrictedNativeApprovalCapability } from "openclaw/plugin-sdk/approval-delivery-runtime";
import { resolveApprovalOverGateway } from "openclaw/plugin-sdk/approval-gateway-runtime";
import { CHANNEL_APPROVAL_NATIVE_RUNTIME_CONTEXT_CAPABILITY, createChannelApprovalNativeRuntimeAdapter } from "openclaw/plugin-sdk/approval-handler-runtime";
import { getExecApprovalReplyMetadata } from "openclaw/plugin-sdk/approval-reply-runtime";
import { buildChannelOutboundSessionRoute, createChatChannelPlugin } from "openclaw/plugin-sdk/channel-core";
import { registerChannelRuntimeContext } from "openclaw/plugin-sdk/channel-runtime-context";
import { dispatchInboundReplyWithBase } from "openclaw/plugin-sdk/inbound-reply-dispatch";
import { createPluginRuntimeStore } from "openclaw/plugin-sdk/runtime-store";
import { addressOf, Answer, Link, newId, Refused } from "./link.js";

const ID = "uncloud";
const LABEL = "Uncloud";
const ACCOUNT = "default";
/** There's only one person at the other end: the key Uncloud gave is theirs, and opens nobody else's. */
const PERSON = "me";
/** How often one that was disconnected looks whether it's let in again. */
const LOOK_AGAIN_MS = 10 * 60_000;

const store = createPluginRuntimeStore("Uncloud hasn't started yet.");
export const setRuntime = store.setRuntime;

/** The line that's open, for what OpenClaw says by itself and what it asks. */
let open = null;

/** Whether a question has been put to them in Uncloud, waiting a little for one that's on its way there. */
async function asked(id) {
  for (let tries = 0; tries < 50; tries++) {
    if (open?.asked.has(id)) return true;
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  return false;
}

const sectionOf = (cfg) => cfg?.channels?.[ID] ?? {};

function accountOf(cfg) {
  const section = sectionOf(cfg);
  const url = typeof section.url === "string" ? section.url.trim() : "";
  const code = typeof section.code === "string" ? section.code.trim() : "";
  return { accountId: ACCOUNT, enabled: section.enabled !== false, configured: Boolean(url && code), url, code };
}

const configured = ({ cfg }) => accountOf(cfg).configured;
const fromHere = (request) => request?.request?.turnSourceChannel === ID;

const approvals = createApproverRestrictedNativeApprovalCapability({
  channel: ID,
  channelLabel: LABEL,
  listAccountIds: () => [ACCOUNT],
  hasApprovers: configured,
  isExecAuthorizedSender: ({ senderId }) => senderId === PERSON,
  isNativeDeliveryEnabled: configured,
  resolveNativeDeliveryMode: () => "channel",
  // What was asked for somewhere else is approved there.
  requireMatchingTurnSourceChannel: true,
  resolveOriginTarget: ({ request }) => (fromHere(request) ? { to: PERSON } : null),
  nativeRuntime: createChannelApprovalNativeRuntimeAdapter({
    eventKinds: ["exec", "plugin"],
    availability: { isConfigured: () => open !== null, shouldHandle: ({ request }) => fromHere(request) },
    presentation: {
      buildPendingPayload: ({ request, view, nowMs }) => ({
        id: request.id,
        command: view.commandText ?? request.request.command ?? view.title ?? "",
        folder: request.request.cwd ?? null,
        // How long from now rather than when, so it doesn't matter if the two computers' clocks differ.
        lasts: Math.max(0, Math.round((view.expiresAtMs - nowMs) / 1000)),
      }),
      buildResolvedResult: ({ resolved }) => ({ kind: "update", payload: resolved.decision === "deny" ? "denied" : "allowed" }),
      buildExpiredResult: () => ({ kind: "update", payload: "expired" }),
    },
    transport: {
      prepareTarget: () => ({ dedupeKey: PERSON, target: PERSON }),
      deliverPending: async ({ pendingPayload }) => {
        if (!open) return null;
        await open.link.ask(pendingPayload, open.signal);
        open.asked.add(pendingPayload.id);
        return { id: pendingPayload.id };
      },
      updateEntry: async ({ entry, payload }) => { await open?.link.settle(entry.id, payload, open.signal); },
    },
  }),
});

async function answer(ctx, link, message, stopped) {
  const written = new Answer(link, message.id, ctx.abortSignal);
  let how = "done";
  let unlisten = () => {};
  // Whatever goes wrong in here, Uncloud is told that it ended.
  try {
    const runtime = store.getRuntime();
    const channel = runtime.channel;
    // As they are now: OpenClaw takes most changes to them without starting this again.
    const cfg = runtime.config.loadConfig();
    const route = channel.routing.resolveAgentRoute({ cfg, channel: ID, accountId: ACCOUNT, peer: { kind: "direct", id: PERSON } });
    const storePath = channel.session.resolveStorePath(cfg.session?.store, { agentId: route.agentId });
    const at = Date.now();
    const payload = channel.reply.finalizeInboundContext({
      Body: channel.reply.formatAgentEnvelope({
        channel: LABEL,
        from: message.from,
        timestamp: at,
        previousTimestamp: channel.session.readSessionUpdatedAt({ storePath, sessionKey: route.sessionKey }),
        envelope: channel.reply.resolveEnvelopeFormatOptions(cfg),
        body: message.text,
      }),
      BodyForAgent: message.text,
      RawBody: message.text,
      CommandBody: message.text,
      From: `${ID}:${PERSON}`,
      To: PERSON,
      SessionKey: route.sessionKey,
      AccountId: ACCOUNT,
      ChatType: "direct",
      ConversationLabel: message.from,
      SenderName: message.from,
      SenderId: PERSON,
      Provider: ID,
      Surface: ID,
      MessageSid: message.id,
      MessageSidFull: message.id,
      Timestamp: at,
      OriginatingChannel: ID,
      OriginatingTo: PERSON,
      CommandAuthorized: true,
    });

    const quiet = (text) => /^\s*(NO_REPLY|HEARTBEAT_OK)/.test(text) || "NO_REPLY".startsWith(text.trim());
    const partial = (text) => { if (typeof text === "string" && !quiet(text)) written.partial({ text }); };
    // A model that's another program, as Claude Code is, doesn't call onPartialReply: what it writes is only told of here.
    unlisten = runtime.events.onAgentEvent((event) => {
      if (event.runId === message.id && event.stream === "assistant") partial(event.data?.text);
    });
    // How to approve something by typing isn't needed when the question itself is shown. It isn't shown while OpenClaw hasn't
    // let this handle approvals (openclaw devices list), and then that's the only way to answer it. What it's about is taken
    // off before a reply gets to `deliver` below, so it's looked at on the way there.
    const dispatch = (params) => channel.reply.dispatchReplyWithBufferedBlockDispatcher({
      ...params,
      dispatcherOptions: {
        ...params.dispatcherOptions,
        deliver: async (said, info) => {
          const approval = getExecApprovalReplyMetadata(said);
          if (!approval || !await asked(approval.approvalId)) await params.dispatcherOptions.deliver(said, info);
        },
      },
    });
    const core = { channel: { ...channel, reply: { ...channel.reply, dispatchReplyWithBufferedBlockDispatcher: dispatch } } };
    await dispatchInboundReplyWithBase({
      cfg, channel: ID, accountId: ACCOUNT, route, storePath, ctxPayload: payload, core,
      deliver: async (said) => {
        const files = [said?.mediaUrl, ...(said?.mediaUrls ?? [])].filter(Boolean);
        const text = [said?.text?.trim(), files.length > 0 && "(It sent a file, which can’t be shown here yet.)"].filter(Boolean).join("\n\n");
        if (text && !stopped.aborted) await written.whole(text);
      },
      onRecordError: (error) => ctx.log?.error?.(`uncloud: ${String(error)}`),
      onDispatchError: (error) => { how = "failed"; ctx.log?.error?.(`uncloud: ${String(error)}`); },
      replyOptions: {
        runId: message.id,
        abortSignal: stopped,
        // It's shown as it's written already, so it isn't sent in blocks too.
        disableBlockStreaming: true,
        onPartialReply: (said) => partial(said.text),
        onToolStart: ({ name }) => { if (name) written.partial({ doing: name }); },
      },
    });
  } catch (error) {
    how = "failed";
    ctx.log?.error?.(`uncloud: ${String(error)}`);
  } finally { unlisten(); }
  await written.end(stopped.aborted ? "stopped" : how);
}

async function start(ctx) {
  const account = ctx.account;
  if (!account.configured) throw new Error("Uncloud isn't connected. Get a code from the OpenClaw card on your Uncloud's Home.");
  const signal = ctx.abortSignal;
  const say = (more) => ctx.setStatus({ ...ctx.getStatus(), accountId: ACCOUNT, enabled: account.enabled, configured: true, ...more });
  const runtime = store.getRuntime();
  const link = new Link({ url: account.url, code: account.code, file: join(runtime.state.resolveStateDir(), ID, "link.json"), version: runtime.version ?? "" });
  const refused = (error) => {
    ctx.log?.error?.(`uncloud: ${error.message}`);
    say({ running: true, connected: false, lastError: error.message });
  };
  const working = new Map();
  const decided = new Set();
  let connected = null;
  let queue = Promise.resolve();
  try {
    await link.connect(signal);
    open = { link, signal, asked: new Set() };
    registerChannelRuntimeContext({
      channelRuntime: ctx.channelRuntime, channelId: ID, accountId: ACCOUNT,
      capability: CHANNEL_APPROVAL_NATIVE_RUNTIME_CONTEXT_CAPABILITY, context: { link }, abortSignal: signal,
    });
    const on = {
      up: () => { if (connected !== true) { connected = true; ctx.log?.info?.("uncloud: connected"); say({ running: true, connected: true, lastError: null }); } },
      down: (error) => { if (connected !== false) { connected = false; ctx.log?.warn?.(`uncloud: ${error.message} Trying again.`); say({ running: true, connected: false, lastError: error.message }); } },
      message: (id) => {
        if (working.has(id)) return;
        const stopping = new AbortController();
        working.set(id, stopping);
        // One at a time, in the order they were sent.
        queue = queue.then(async () => {
          const message = stopping.signal.aborted ? null : await link.take(id, signal);
          if (message) await answer(ctx, link, message, AbortSignal.any([signal, stopping.signal]));
        }).catch((error) => { if (!signal.aborted) ctx.log?.error?.(`uncloud: ${String(error)}`); }).finally(() => working.delete(id));
      },
      stop: (id) => {
        const stopping = working.get(id);
        if (stopping) stopping.abort();
        // It isn't being answered here any more, so it has stopped.
        else link.finish(id, "stopped", signal).catch(() => {});
      },
      decision: (id, allow) => {
        if (decided.has(id)) return;
        decided.add(id);
        resolveApprovalOverGateway({ cfg: ctx.cfg, approvalId: id, decision: allow ? "allow-once" : "deny", senderId: PERSON, clientDisplayName: LABEL })
          .catch((error) => {
            ctx.log?.warn?.(`uncloud: ${String(error)}`);
            // The gateway may have applied the decision before the response was lost.
            return link.settle(id, "unconfirmed", signal).catch(() => {});
          });
      },
    };
    while (!signal.aborted) {
      try { await link.listen(on, signal); }
      catch (error) {
        if (!(error instanceof Refused)) throw error;
        // Disconnected there, or its person turned off, who can be turned on again. It looks now and then, and does nothing else.
        // What it was in the middle of was for them, so that stops too, and is over if they're turned on again.
        connected = null;
        for (const stopping of working.values()) stopping.abort();
        link.run = newId();
        refused(error);
        await sleep(LOOK_AGAIN_MS, undefined, { signal }).catch(() => {});
      }
    }
  } catch (error) {
    if (signal.aborted) return;
    if (!(error instanceof Refused)) throw error;
    // The code was no good. Only connecting again changes that, and that starts this again.
    refused(error);
    await new Promise((resolve) => signal.addEventListener("abort", resolve, { once: true }));
  } finally {
    if (open?.link === link) open = null;
    say({ running: false, connected: false });
  }
}

const text = { type: "string" };

export const uncloud = createChatChannelPlugin({
  base: {
    id: ID,
    meta: { id: ID, label: LABEL, selectionLabel: "Uncloud (your own cloud)", docsPath: "/channels", blurb: "talk to it from your Uncloud's Home.", markdownCapable: true },
    capabilities: { chatTypes: ["direct"] },
    reload: { configPrefixes: [`channels.${ID}`] },
    configSchema: { schema: { type: "object", additionalProperties: false, properties: { enabled: { type: "boolean" }, url: text, code: text } } },
    setup: {
      validateInput: ({ input }) => {
        if (!input.url || !input.code) return "Uncloud needs --url and --code. Copy the whole command from the OpenClaw card on your Uncloud's Home.";
        try { addressOf(input.url); return null; } catch (error) { return error.message; }
      },
      applyAccountConfig: ({ cfg, input }) => ({
        ...cfg,
        channels: { ...cfg.channels, [ID]: { ...sectionOf(cfg), enabled: true, url: addressOf(input.url), code: input.code.trim() } },
      }),
    },
    config: {
      listAccountIds: () => [ACCOUNT],
      resolveAccount: accountOf,
      defaultAccountId: () => ACCOUNT,
      isEnabled: (account) => account.enabled,
      isConfigured: (account) => account.configured,
      unconfiguredReason: () => "get a code from the OpenClaw card on your Uncloud's Home",
      resolveAllowFrom: () => [PERSON],
      resolveDefaultTo: () => PERSON,
      describeAccount: (account) => ({ accountId: ACCOUNT, enabled: account.enabled, configured: account.configured, baseUrl: account.url }),
    },
    messaging: {
      normalizeTarget: () => PERSON,
      parseExplicitTarget: () => ({ to: PERSON, chatType: "direct" }),
      inferTargetChatType: () => "direct",
      targetResolver: { looksLikeId: () => true, hint: PERSON },
      resolveOutboundSessionRoute: ({ cfg, agentId }) => buildChannelOutboundSessionRoute({
        cfg, agentId, channel: ID, accountId: ACCOUNT, peer: { kind: "direct", id: PERSON }, chatType: "direct", from: `${ID}:${PERSON}`, to: PERSON,
      }),
    },
    gateway: { startAccount: start },
    approvalCapability: approvals,
  },
  security: {
    dm: { channelKey: ID, resolvePolicy: () => "allowlist", resolveAllowFrom: () => [PERSON], defaultPolicy: "allowlist" },
  },
  outbound: {
    base: { deliveryMode: "gateway" },
    attachedResults: {
      channel: ID,
      sendText: async ({ text: said }) => {
        if (!open) throw new Error("Uncloud isn't connected.");
        return { to: PERSON, messageId: await open.link.tell(said, open.signal) };
      },
    },
  },
});
