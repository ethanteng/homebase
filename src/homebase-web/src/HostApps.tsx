import { useEffect, useState } from "react";
import { api, SignedOutError } from "./api";
import type { HostApps as State } from "./appsApi";
import { SettingRow, SettingsGroup, StatusLine, Switch } from "./Settings";

/**
 * Whether people here can connect apps, for an administrator (docs/connected-apps.md): off until it's turned on. They see
 * who has connected one, and nothing of which, or what it reads.
 */
export default function HostApps({ onOpenAccess, onSignedOut }: { onOpenAccess: () => void; onSignedOut: () => void }) {
  const [state, setState] = useState<State | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<State>("/host/apps", { signal: controller.signal })
      .then(setState)
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t respond. Try again.");
      });
    return () => controller.abort();
  }, [onSignedOut]);

  async function turn(on: boolean) {
    setBusy(true);
    setProblem("");
    try {
      setState(await api<State>("/host/apps", { method: "PUT", body: JSON.stringify({ on }) }));
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t respond. Try again.");
    } finally {
      setBusy(false);
    }
  }

  if (state === null && !problem) return null;
  return (
    <SettingsGroup>
      {state && (
        <SettingRow
          label={<span id="connecting-apps">Connecting apps</span>}
          value={state.on ? "Each person chooses what theirs can read, in My account." : "No app can read anything here."}
          action={<Switch on={state.on} onChange={(on) => void turn(on)} labelledBy="connecting-apps" disabled={busy} />}
        />
      )}
      {state?.on && (
        <SettingRow
          label="Access from anywhere"
          value={state.reachable ? "Claude and ChatGPT can reach this Uncloud." : "Claude and ChatGPT can’t reach this Uncloud without it."}
          action={
            state.reachable ? (
              <span className="chip ok">On</span>
            ) : (
              <button type="button" className="button secondary" onClick={onOpenAccess}>
                Turn it on
              </button>
            )
          }
        />
      )}
      {state?.on && state.people.length > 0 && <SettingRow label="In use by" value={state.people.join(", ")} />}
      {problem && <StatusLine tone="warn">{problem}</StatusLine>}
    </SettingsGroup>
  );
}
