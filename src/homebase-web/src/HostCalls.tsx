import { useEffect, useState } from "react";
import { api, SignedOutError } from "./api";
import { SettingRow, SettingsGroup, StatusLine, Switch } from "./Settings";

export interface CallsState {
  on: boolean;
  /** Whether anybody outside the house can open a call's link. */
  reachable: boolean;
}

/** Whether there are calls here at all, for an administrator (docs/calls.md, Turning calls on). */
export default function HostCalls({ onOpenAccess, onChanged, onSignedOut }: { onOpenAccess: () => void; onChanged: (on: boolean) => void; onSignedOut: () => void }) {
  const [state, setState] = useState<CallsState | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<CallsState>("/host/calls", { signal: controller.signal })
      .then(setState)
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t read this setting.");
      });
    return () => controller.abort();
  }, [onSignedOut]);

  async function turn(on: boolean) {
    if (!on && !window.confirm("Turn calls off? Any call going on now ends, and links to calls stop working until they’re on again.")) return;
    setBusy(true);
    setProblem("");
    try {
      const now = await api<CallsState>("/host/calls", { method: "PUT", body: JSON.stringify({ on }) });
      setState(now);
      onChanged(now.on);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <SettingsGroup>
      {state && (
        <SettingRow
          label={<span id="calls-on-label">Allow calls</span>}
          value="Calls go through a video server run by LiveKit. They’re encrypted, so it can’t see or hear them."
          action={<Switch on={state.on} onChange={(on) => void turn(on)} labelledBy="calls-on-label" disabled={busy} />}
        />
      )}
      {state?.on && !state.reachable && (
        <StatusLine tone="info" action={<button type="button" className="button secondary" onClick={onOpenAccess}>Open</button>}>
          Nobody outside your home can join until Access from anywhere is on.
        </StatusLine>
      )}
      {problem && <StatusLine tone="warn">{problem}</StatusLine>}
    </SettingsGroup>
  );
}
