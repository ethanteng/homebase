import { useCallback, useEffect, useState } from "react";
import { Link2Off, UserMinus } from "lucide-react";
import { api, SignedOutError } from "./api";
import { invitationEnds, invitationJoined } from "./chatApi";
import type { ChatHostGuests } from "./chatApi";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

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

  return (
    <SettingsGroup title="Chat guests" note="People without an account, invited to a channel by link. They only see that channel.">
      {state && (
        <SettingRow
          label="Guests"
          value={state.on ? "Anyone in a channel can invite guests" : "Off: nobody can be invited, and guests can’t sign in"}
          action={
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() => {
                if (
                  state.on &&
                  !window.confirm(
                    "Turn guests off? Every guest is signed out and every invitation stops working. Their channels and messages are kept.",
                  )
                )
                  return;
                void act(() => api("/host/chat/guests", { method: "PUT", body: JSON.stringify({ on: !state.on }) }));
              }}
            >
              {state.on ? "Turn off" : "Turn on"}
            </button>
          }
        >
          {!state.on && (
            <StatusLine tone="info">
              If you turn guests back on, they can sign in again with their own links. Old invitations stay off, since they may
              have been passed on.
            </StatusLine>
          )}
        </SettingRow>
      )}
      {state?.guests.map((guest) => (
        <SettingRow
          key={guest.id}
          label={guest.name}
          value={
            <>
              {guest.channels.length > 0 ? guest.channels.map((channel) => `#${channel.name}`).join(", ") : "In no channel"}
              {" · "}
              {guest.invitedBy ? `invited by ${guest.invitedBy}` : "invited by someone who’s gone"}
              {" · last here "}
              {day.format(new Date(guest.seenAt))}
            </>
          }
          action={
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
          }
        />
      ))}
      {state?.invitations.map((invitation) => (
        <SettingRow
          key={invitation.id}
          label={`Invitation to #${invitation.channel ?? "a channel"}`}
          value={`${invitation.createdBy ? `Made by ${invitation.createdBy}` : "Made by somebody"} · works ${invitationEnds(
            invitation.expiresAt,
          )} · ${invitationJoined(invitation.joined, invitation.maxPeople)}`}
          action={
            <button
              type="button"
              className="button secondary"
              aria-label={`Turn off the invitation to #${invitation.channel ?? "a channel"}`}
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
