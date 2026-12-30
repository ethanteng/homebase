import { useCallback, useEffect, useState } from "react";
import { Check, Copy, Link2, Link2Off, LoaderCircle } from "lucide-react";
import { api, SignedOutError } from "./api";
import { channelNames, invitationEnds, invitationJoined } from "./chatApi";
import type { ChatConversation, ChatInvitation, ChatInvitations } from "./chatApi";
import { StatusLine } from "./Settings";

/** A link, shown to copy: selected when clicked, and copied with the button beside it. */
export function CopyLink({ url, label }: { url: string; label: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="chat-link">
      <input
        className="path-input"
        readOnly
        value={url}
        aria-label={label}
        onFocus={(event) => event.target.select()}
        onClick={(event) => event.currentTarget.select()}
      />
      <button
        type="button"
        className="button secondary"
        onClick={() => {
          void navigator.clipboard?.writeText(url).then(
            () => setCopied(true),
            () => setCopied(false),
          );
        }}
      >
        {copied ? <Check size={16} /> : <Copy size={16} />}
        {copied ? "Copied" : "Copy"}
      </button>
    </div>
  );
}

/**
 * A channel's invitations (docs/chat.md, Invitations): making a link anybody it's sent to can join
 * through, as a guest, and the links still open, each to copy again or turn off. Anybody in the
 * channel sees them all.
 */
export default function InviteGuests({
  channel,
  beside,
  onSignedOut,
}: {
  channel: { id: string; title: string };
  /** The open channels that share a tag with it, which a guest in it can read and join too (docs/chat.md, Tags). */
  beside: ChatConversation[];
  onSignedOut: () => void;
}) {
  const [state, setState] = useState<ChatInvitations | null>(null);
  const [lasts, setLasts] = useState("week");
  const [limit, setLimit] = useState("");
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  const load = useCallback(
    async (signal?: AbortSignal) => {
      const next = await api<ChatInvitations>(`/chat/conversations/${channel.id}/invitations`, { signal });
      if (!signal?.aborted) setState(next);
    },
    [channel.id],
  );

  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal).catch((failure: unknown) => {
      if (!controller.signal.aborted) failed(failure);
    });
    return () => controller.abort();
  }, [load, failed]);

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (failure) {
      failed(failure);
    } finally {
      setBusy(false);
    }
  }

  if (state === null)
    return problem ? (
      <p className="error-message" role="alert">
        {problem}
      </p>
    ) : (
      <div className="file-loading" role="status">
        <LoaderCircle className="spin" size={18} />
        Loading…
      </div>
    );

  if (!state.on)
    return <StatusLine tone="info">Guests are turned off on this Uncloud. An admin can turn them on in Settings.</StatusLine>;

  const row = (invitation: ChatInvitation) => (
    <li key={invitation.id} className="chat-invitation">
      {invitation.url ? (
        <CopyLink url={invitation.url} label={`Invitation to #${channel.title}`} />
      ) : (
        <p className="muted">This link can’t be shown again. Turn it off and make another if you need it.</p>
      )}
      <div className="chat-invitation-about">
        <span className="muted">
          {invitation.mine ? "You made it" : `${invitation.createdBy ?? "Somebody"} made it`} · works{" "}
          {invitationEnds(invitation.expiresAt)} · {invitationJoined(invitation.joined, invitation.maxPeople)}
        </span>
        <button
          type="button"
          className="button secondary"
          disabled={busy}
          onClick={() =>
            void act(async () => {
              await api(`/chat/invitations/${invitation.id}`, { method: "DELETE" });
              await load();
            })
          }
        >
          <Link2Off size={16} />
          Turn off
        </button>
      </div>
    </li>
  );

  return (
    <div className="chat-invite">
      <p className="muted">
        Anyone you send a link to can join #{channel.title} as a guest, with any name they like and no account.{" "}
        {beside.length > 0
          ? `They’ll also see ${channelNames(beside)}.`
          : "They only see this channel and the people in it."}
      </p>
      {!state.reachable && (
        <StatusLine tone="warn">
          Nobody outside your home can open these links until Access from anywhere is on, in Settings.
        </StatusLine>
      )}
      <form
        className="chat-invite-form"
        onSubmit={(event) => {
          event.preventDefault();
          void act(async () => {
            await api(`/chat/conversations/${channel.id}/invitations`, {
              method: "POST",
              body: JSON.stringify({ lasts, maxPeople: limit === "" ? null : Number(limit) }),
            });
            await load();
          });
        }}
      >
        <label>
          <span className="rename-label">Lasts</span>
          <select className="path-input" value={lasts} onChange={(event) => setLasts(event.target.value)}>
            <option value="day">A day</option>
            <option value="week">A week</option>
            <option value="month">30 days</option>
            <option value="forever">Until it’s turned off</option>
          </select>
        </label>
        <label>
          <span className="rename-label">Can be used by</span>
          <select className="path-input" value={limit} onChange={(event) => setLimit(event.target.value)}>
            <option value="">Anyone it’s sent to</option>
            <option value="1">1 person</option>
            <option value="2">2 people</option>
            <option value="5">5 people</option>
            <option value="10">10 people</option>
            <option value="20">20 people</option>
          </select>
        </label>
        <button type="submit" className="button primary" disabled={busy}>
          <Link2 size={16} />
          Make a link
        </button>
      </form>
      {problem && (
        <p className="error-message" role="alert">
          {problem}
        </p>
      )}
      {state.invitations.length > 0 && (
        <>
          <h3 className="chat-details-head">Links that work now</h3>
          <ul className="chat-invitations">{state.invitations.map(row)}</ul>
        </>
      )}
    </div>
  );
}
