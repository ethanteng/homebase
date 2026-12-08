import { useCallback, useEffect, useState } from "react";
import { api, SignedOutError } from "./api";
import type { ChatGifState } from "./chatApi";
import { SettingRow, SettingsGroup, StatusLine, Switch } from "./Settings";

const RATINGS: { value: string; label: string }[] = [
  { value: "g", label: "G" },
  { value: "pg", label: "PG" },
  { value: "pg-13", label: "PG-13" },
  { value: "r", label: "R" },
];

/**
 * Chat's GIFs, for an administrator (docs/chat.md, GIFs): whether anybody can send them, and the
 * highest rating searched for. GIFs come from GIPHY, which sees who searches and who looks at one, so
 * this says so where they're turned on. Nothing shows in a copy of Uncloud built without GIPHY's keys.
 */
export default function HostChatGifs({ onSignedOut }: { onSignedOut: () => void }) {
  const [state, setState] = useState<ChatGifState | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<ChatGifState>("/host/chat/gifs", { signal: controller.signal })
      .then(setState)
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t read Chat’s GIFs.");
      });
    return () => controller.abort();
  }, [onSignedOut]);

  const change = useCallback(
    async (fields: { on?: boolean; rating?: string }) => {
      setBusy(true);
      setProblem("");
      try {
        setState(await api<ChatGifState>("/host/chat/gifs", { method: "PUT", body: JSON.stringify(fields) }));
      } catch (failure) {
        if (failure instanceof SignedOutError) return onSignedOut();
        setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      } finally {
        setBusy(false);
      }
    },
    [onSignedOut],
  );

  if ((state === null || !state.available) && !problem) return null;

  return (
    <SettingsGroup title="GIFs">
      {state && (
        <>
          <SettingRow
            label={<span id="chat-gifs-label">Allow GIFs</span>}
            value={
              state.on
                ? "People can search for and send GIFs from GIPHY."
                : "Nobody can send GIFs, and ones already sent aren’t shown."
            }
            action={
              <Switch on={state.on} onChange={(on) => void change({ on })} labelledBy="chat-gifs-label" disabled={busy} />
            }
          />
          <div className="setting-row">
            <fieldset className="setting-main segmented-row" disabled={busy || !state.on}>
              <legend className="setting-label">Highest rating</legend>
              <span className="segmented">
                {RATINGS.map((rating) => (
                  <label key={rating.value} className={state.rating === rating.value ? "chosen" : undefined}>
                    <input
                      type="radio"
                      name="gif-rating"
                      value={rating.value}
                      checked={state.rating === rating.value}
                      onChange={() => void change({ rating: rating.value })}
                    />
                    {rating.label}
                  </label>
                ))}
              </span>
            </fieldset>
          </div>
          <StatusLine tone="info">
            GIPHY can see the IP address of anyone who searches for or views a GIF, guests included, and what they search
            for.
          </StatusLine>
        </>
      )}
      {problem && <StatusLine tone="warn">{problem}</StatusLine>}
    </SettingsGroup>
  );
}
