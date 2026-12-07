import { useCallback, useEffect, useState } from "react";
import { api, SignedOutError } from "./api";
import type { ChatGifState } from "./chatApi";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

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
    <SettingsGroup
      title="Chat GIFs"
      note="GIFs come from GIPHY. While they’re on, GIPHY sees the address of anyone who searches for a GIF or looks at one, guests included, and what they search for."
    >
      {state && (
        <>
          <SettingRow
            label="GIFs"
            value={state.on ? "Anyone in Chat can send GIFs" : "Off: nobody can send GIFs, and ones already sent aren’t loaded"}
            action={
              <button type="button" className="button secondary" disabled={busy} onClick={() => void change({ on: !state.on })}>
                {state.on ? "Turn off" : "Turn on"}
              </button>
            }
          />
          <SettingRow
            label="Rating"
            value="The highest rating searched for"
            action={
              <select
                className="path-input"
                aria-label="Highest GIF rating"
                value={state.rating}
                disabled={busy}
                onChange={(event) => void change({ rating: event.target.value })}
              >
                {RATINGS.map((rating) => (
                  <option key={rating.value} value={rating.value}>
                    {rating.label}
                  </option>
                ))}
              </select>
            }
          />
        </>
      )}
      {problem && <StatusLine tone="warn">{problem}</StatusLine>}
    </SettingsGroup>
  );
}
