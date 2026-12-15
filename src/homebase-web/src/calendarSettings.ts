import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { api, ProblemError, SignedOutError } from "./api";
import type { WeekStart } from "./calendarApi";

const SETTINGS = "/calendar/settings";
type Settings = { weekStart?: WeekStart };

function unconfirmed(failure: unknown) {
  const reason = failure instanceof ProblemError && failure.status === 409
    ? failure.message
    : "Couldn’t confirm when weeks start.";
  return `${reason} Calendar is using your browser’s default.`;
}

interface SettingsSession {
  request: Pick<RequestInit, "headers" | "signal">;
  controller: AbortController;
  writes: Promise<void>;
  latest: number;
  saving: boolean;
}

/** Shares writes across Calendar visits, for as long as the same sign-in lasts. */
export function useCalendarSettings(userId: string | undefined, open: boolean, onSignedOut: () => void) {
  const session = useRef<SettingsSession | null>(null);
  const [weekStart, setWeekStart] = useState<WeekStart>();
  const [error, setError] = useState("");

  useLayoutEffect(() => {
    setWeekStart(undefined);
    setError("");
    if (!userId) return;
    const controller = new AbortController();
    session.current = {
      request: { signal: controller.signal, headers: { "X-Homebase-Calendar-User": userId } },
      controller,
      writes: Promise.resolve(),
      latest: 0,
      saving: false,
    };
    return () => {
      controller.abort();
      session.current = null;
    };
  }, [userId]);

  useEffect(() => {
    const current = session.current;
    if (!open || !current || current.saving || current.controller.signal.aborted) return;
    const latest = current.latest;
    let closed = false;
    const overtaken = () => closed || current.controller.signal.aborted || latest !== current.latest;
    void api<Settings>(SETTINGS, current.request)
      .then((answer) => {
        if (overtaken()) return;
        setWeekStart(answer.weekStart ?? null);
        setError("");
      })
      .catch((failure: unknown) => {
        if (overtaken()) return;
        if (failure instanceof SignedOutError) {
          current.controller.abort();
          onSignedOut();
        } else {
          setWeekStart(undefined);
          setError(unconfirmed(failure));
        }
      });
    return () => {
      closed = true;
    };
  }, [open, userId, onSignedOut]);

  function choose(day: Exclude<WeekStart, null>) {
    const current = session.current;
    if (!current || current.controller.signal.aborted) return;
    const stopped = () => current.controller.signal.aborted;
    const latest = ++current.latest;
    const isLatest = () => !stopped() && latest === current.latest;
    current.saving = true;
    setWeekStart(day);
    setError("");

    current.writes = current.writes.then(async () => {
      if (stopped()) return;
      try {
        await api<Settings>(SETTINGS, { ...current.request, method: "PUT", body: JSON.stringify({ weekStart: day }) });
      } catch (failure) {
        if (stopped()) return;
        if (failure instanceof SignedOutError) {
          current.controller.abort();
          onSignedOut();
          return;
        }
        if (!isLatest()) return;

        // The host may already have kept the choice if only its answer was lost.
        try {
          const answer = await api<Settings>(SETTINGS, current.request);
          if (!isLatest()) return;
          const saved = answer.weekStart ?? null;
          setWeekStart(saved);
          if (saved !== day) setError(failure instanceof Error ? failure.message : "Couldn’t save when weeks start.");
        } catch (readFailure) {
          if (stopped()) return;
          if (readFailure instanceof SignedOutError) {
            current.controller.abort();
            onSignedOut();
          } else if (isLatest()) {
            setWeekStart(undefined);
            setError(unconfirmed(readFailure));
          }
        }
      } finally {
        if (isLatest()) current.saving = false;
      }
    });
  }

  return { weekStart, error, choose, cancel: () => session.current?.controller.abort() };
}
