import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { api, ProblemError, SignedOutError } from "./api";
import type { WeekStart } from "./calendarApi";
import { sameReminders } from "./reminding";

const SETTINGS = "/calendar/settings";
/** What somebody can choose. reminders is how many minutes before a new event they're reminded of it, missing from an older host. */
type Choice = { weekStart?: Exclude<WeekStart, null>; reminders?: number[] };
type Settings = { weekStart?: WeekStart; reminders?: number[] };

/** How long after the host couldn't say it's asked again. */
const TRY_AGAIN = 3000;

/** Refused, asking again would be too: only the host being out of reach passes by itself. */
const refused = (failure: unknown) => failure instanceof ProblemError && failure.status < 500;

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
  /** Chosen, and not kept when it was sent: it goes with whatever is chosen next. */
  unkept: Choice;
  /** Whether what's shown is what the host said, or somebody chose, since they signed in. */
  known: boolean;
  /** What the host last said of reminders, to go back to. */
  reminders?: number[];
  /** Reminders that were chosen, and that the host couldn't be asked about after they couldn't be sent: it's said if it hasn't them. */
  unsure?: number[];
}

const NOT_SAVED = "Couldn’t save that. Choose it again.";

/** Shares writes across Calendar visits, for as long as the same sign-in lasts. */
export function useCalendarSettings(userId: string | undefined, open: boolean, onSignedOut: () => void) {
  const session = useRef<SettingsSession | null>(null);
  const [weekStart, setWeekStart] = useState<WeekStart>();
  const [reminders, setReminders] = useState<number[]>();
  const [error, setError] = useState("");
  // Goes up to ask the host again.
  const [asking, setAsking] = useState(0);
  const askAgain = (current: SettingsSession) =>
    window.setTimeout(() => {
      if (!current.controller.signal.aborted) setAsking((count) => count + 1);
    }, TRY_AGAIN);

  useLayoutEffect(() => {
    setWeekStart(undefined);
    setReminders(undefined);
    setError("");
    if (!userId) return;
    const controller = new AbortController();
    session.current = {
      request: { signal: controller.signal, headers: { "X-Homebase-Calendar-User": userId } },
      controller,
      writes: Promise.resolve(),
      latest: 0,
      saving: false,
      unkept: {},
      known: false,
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
        current.known = true;
        setWeekStart(answer.weekStart ?? null);
        current.reminders = answer.reminders;
        setReminders(answer.reminders);
        const lost = current.unsure && !sameReminders(current.unsure, answer.reminders ?? null);
        current.unsure = undefined;
        setError(lost ? NOT_SAVED : "");
      })
      .catch((failure: unknown) => {
        if (overtaken()) return;
        if (failure instanceof SignedOutError) {
          current.controller.abort();
          onSignedOut();
          return;
        }
        // What the host said earlier in this sign-in still stands while it's out of reach.
        if (refused(failure) || !current.known) {
          current.known = false;
          setWeekStart(undefined);
          setError(unconfirmed(failure));
        }
        if (!refused(failure)) askAgain(current);
      });
    return () => {
      closed = true;
    };
  }, [open, userId, asking, onSignedOut]);

  function choose(choice: Choice) {
    const current = session.current;
    if (!current || current.controller.signal.aborted) return;
    const stopped = () => current.controller.signal.aborted;
    const latest = ++current.latest;
    const isLatest = () => !stopped() && latest === current.latest;
    current.saving = true;
    current.known = true;
    if (choice.weekStart !== undefined) setWeekStart(choice.weekStart);
    if (choice.reminders !== undefined) {
      current.unsure = undefined;
      setReminders(choice.reminders);
    }
    setError("");

    current.writes = current.writes.then(async () => {
      if (stopped()) return;
      const sent = { ...current.unkept, ...choice };
      current.unkept = {};
      try {
        await api<Settings>(SETTINGS, { ...current.request, method: "PUT", body: JSON.stringify(sent) });
        if (sent.reminders) current.reminders = sent.reminders;
      } catch (failure) {
        if (stopped()) return;
        if (failure instanceof SignedOutError) {
          current.controller.abort();
          onSignedOut();
          return;
        }
        if (!isLatest()) {
          current.unkept = sent;
          return;
        }

        // The host may already have kept the choice if only its answer was lost.
        try {
          const answer = await api<Settings>(SETTINGS, current.request);
          if (stopped()) return;
          current.reminders = answer.reminders;
          const unkept: Choice = {};
          if (sent.weekStart !== undefined && answer.weekStart !== sent.weekStart) unkept.weekStart = sent.weekStart;
          if (sent.reminders !== undefined && !sameReminders(answer.reminders ?? null, sent.reminders)) unkept.reminders = sent.reminders;
          if (!isLatest()) {
            current.unkept = unkept;
            return;
          }
          setWeekStart(answer.weekStart ?? null);
          setReminders(answer.reminders);
          if (unkept.weekStart !== undefined || unkept.reminders !== undefined)
            setError(failure instanceof Error ? failure.message : "Couldn’t save that.");
        } catch (readFailure) {
          if (stopped()) return;
          if (readFailure instanceof SignedOutError) {
            current.controller.abort();
            onSignedOut();
          } else if (!isLatest()) {
            current.unkept = sent;
          } else {
            if (sent.reminders) {
              current.unsure = sent.reminders;
              setReminders(current.reminders);
              setError(NOT_SAVED);
            }
            if (sent.weekStart) {
              current.known = false;
              setWeekStart(undefined);
              setError(unconfirmed(readFailure));
            }
            if (!refused(readFailure)) askAgain(current);
          }
        }
      } finally {
        if (isLatest()) current.saving = false;
      }
    });
  }

  return { weekStart, reminders, error, choose, cancel: () => session.current?.controller.abort() };
}
