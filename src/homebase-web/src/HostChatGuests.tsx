import { useCallback, useEffect, useState } from "react";
import { Link2Off, MailX, UserMinus } from "lucide-react";
import { api, SignedOutError } from "./api";
import { invitationEnds, invitationJoined } from "./chatApi";
import type { ChatHostGuests } from "./chatApi";
import { SettingRow, SettingsGroup, StatusLine, Switch } from "./Settings";

const day = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", year: "numeric" });

/**
 * Chat's guests, for an administrator (docs/chat.md, Removing guests): whether anybody can be asked
 * in by link at all, every guest with their channels, who asked them in and when they were last
 * here, and every invitation that still works. Taking a guest out here takes them out of everything.
 */
export default function HostChatGuests({ onSignedOut }: { onSignedOut: () => void }) {
  const [state, setState] = useState<ChatHostGuests | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  const load = useCallback(async (signal?: AbortSignal) => {
    const next = await api<ChatHostGuests>("/host/chat/guests", { signal });
    if (!signal?.aborted) setState(next);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t read Chat’s guests.");
    });
    return () => controller.abort();
  }, [load, onSignedOut]);

  async function act(work: () => Promise<unknown>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
      await load();
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    } finally {
      setBusy(false);
    }
  }

  if (state === null && !problem) return null;

  function turn(on: boolean) {
    if (
      !on &&
      !window.confirm(
        "Turn guests off? Every guest is signed out and every invite link stops working. Their channels and messages are kept.",
      )
    )
      return;
    void act(() => api("/host/chat/guests", { method: "PUT", body: JSON.stringify({ on }) }));
  }

  return (
    <SettingsGroup title="Guests">
      {state && (
        <SettingRow
          label={<span id="chat-guests-label">Allow guests</span>}
          value={
            state.on
              ? "Anyone in a channel can invite someone without an account. A guest sees only the channel they were invited to."
              : "Nobody can be invited, and guests can’t sign in."
          }
          action={<Switch on={state.on} onChange={turn} labelledBy="chat-guests-label" disabled={busy} />}
        >
          {!state.on && (
            <p className="field-help">
              Turning guests back on lets them sign in again with their own links. Old invite links stay off, since they
              may have been passed on.
            </p>
          )}
        </SettingRow>
      )}
      {state && state.guests.length > 0 && (
        <div className="settings-subhead">{state.guests.length === 1 ? "1 guest" : `${state.guests.length} guests`}</div>
      )}
      {state?.guests.map((guest) => (
        <SettingRow
          key={guest.id}
          label={guest.name}
          value={
            <>
              {guest.channels.length > 0 ? guest.channels.map((channel) => `#${channel.name}`).join(", ") : guest.waiting ? `Waiting to join ${guest.space}` : "In no channel"}
              {" · "}
              {guest.invitedBy
                ? `invited by ${guest.invitedBy}`
                : guest.space
                  ? `came to ${guest.space}`
                  : "invited by someone who’s gone"}
              {" · last here "}
              {day.format(new Date(guest.seenAt))}
            </>
          }
          action={
            <>
              {guest.hasEmailRecovery && (
                <button
                  type="button"
                  className="button secondary"
                  aria-label={`Turn off email sign-in for ${guest.name}`}
                  disabled={busy}
                  onClick={() => {
                    if (!window.confirm(`Turn off email sign-in for ${guest.name}? They’ll be signed out everywhere and can sign in again with their personal link.`))
                      return;
                    void act(() => api(`/host/chat/guests/${guest.id}/email-recovery`, { method: "DELETE" }));
                  }}
                >
                  <MailX size={16} />
                  Turn off email sign-in
                </button>
              )}
              <button
                type="button"
                className="button secondary"
                aria-label={`Remove ${guest.name}`}
                disabled={busy}
                onClick={() => {
                  if (!window.confirm(`Remove ${guest.name}? They’ll be removed from every channel and won’t be able to sign in again. Their messages stay.`))
                    return;
                  void act(() => api(`/host/chat/guests/${guest.id}`, { method: "DELETE" }));
                }}
              >
                <UserMinus size={16} />
                Remove
              </button>
            </>
          }
        />
      ))}
      {state && state.invitations.length > 0 && (
        <div className="settings-subhead">
          {state.invitations.length === 1 ? "1 invite link still open" : `${state.invitations.length} invite links still open`}
        </div>
      )}
      {state?.invitations.map((invitation) => (
        <SettingRow
          key={invitation.id}
          label={`#${invitation.channel ?? "a channel"}`}
          value={`${invitation.createdBy ? `Made by ${invitation.createdBy}` : "Made by somebody"} · works ${invitationEnds(
            invitation.expiresAt,
          )} · ${invitationJoined(invitation.joined, invitation.maxPeople)}`}
          action={
            <button
              type="button"
              className="button secondary"
              aria-label={`Turn off the invite link to #${invitation.channel ?? "a channel"}`}
              disabled={busy}
              onClick={() => void act(() => api(`/host/chat/invitations/${invitation.id}`, { method: "DELETE" }))}
            >
              <Link2Off size={16} />
              Turn off
            </button>
          }
        />
      ))}
      {problem && <StatusLine tone="warn">{problem}</StatusLine>}
    </SettingsGroup>
  );
}
