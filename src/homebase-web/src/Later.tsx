import { Component, createContext, lazy, Suspense, useContext, useEffect, useRef, useState } from "react";
import type { ComponentType, ReactNode } from "react";
import { RotateCcw } from "lucide-react";
import { unsavedWork } from "./unsaved";
import type { CalendarEvent } from "./calendarApi";

/**
 * Parts of the app that are loaded when they're opened. Each is a file named for the build it's from, and an update takes
 * the last build's away. So a tab left open since before one can't have a part it hasn't opened yet: it starts again as the
 * version there is now, where somebody was going, as long as that loses nothing.
 */

/** Where somebody was going, to go on to once the page has started again. */
export interface Place {
  /** Whose it is, or null where nobody signs in. */
  user: string | null;
  view: string;
  note?: string | null;
  file?: string | null;
  reminder?: CalendarEvent | null;
}

/** Where what's being opened is, said by whatever knows. */
export const PlaceContext = createContext<Place>({ user: null, view: "" });

const PLACE = "uncloud.place";
const STARTED_FOR = "uncloud.startedFor";

/** Starts the page again. */
export const page = { startAgain: () => window.location.reload() };

/** Where somebody was going as the page started again, said once. */
export function takePlace(): Place | null {
  try {
    const kept = window.sessionStorage.getItem(PLACE);
    window.sessionStorage.removeItem(PLACE);
    const place = JSON.parse(kept ?? "null") as Place | null;
    return typeof place?.view === "string" ? place : null;
  } catch {
    return null;
  }
}

/** A part that couldn't be had, as against one that went wrong once it was there. */
class NotLoadedError extends Error {}

/** As React's lazy, for something shown in a {@link Later}. */
export const later = <T extends ComponentType<any>>(load: () => Promise<{ default: T }>) =>
  lazy(() =>
    load().catch((cause: unknown) => {
      throw new NotLoadedError(cause instanceof Error ? cause.message : "", { cause });
    }),
  );

/** The build a page is, by the script it starts with. */
const buildOf = (there: Document) => there.querySelector('script[type="module"][src]')?.getAttribute("src") ?? null;

/** The build the host has now, or null when it doesn't answer, or something else does. */
async function buildThere(): Promise<string | null> {
  try {
    const response = await fetch("/", { cache: "no-store", signal: AbortSignal.timeout(10_000) });
    if (!response.ok) return null;
    const there = new DOMParser().parseFromString(await response.text(), "text/html");
    return there.getElementById("root") && buildOf(there);
  } catch {
    return null;
  }
}

/** Starts again as the build there is now, unless this already is that or already did. Otherwise says why it can't be opened. */
async function startAgain(going: { current: Place }, wanted: () => boolean): Promise<string | null> {
  const build = await buildThere();
  if (build === null) return "Uncloud can’t be reached right now.";
  if (build === buildOf(document)) return "This couldn’t be opened.";
  try {
    // Once for each build, whatever is in the way of getting it, or it would go on for ever.
    if (window.sessionStorage.getItem(STARTED_FOR) === build) return "This couldn’t be opened.";
    if (!(await unsavedWork.nothingToLose())) return "Uncloud has been updated. Finish what you’ve been typing or sending, then reload.";
    // Gone somewhere else meanwhile, where there's nothing wrong.
    if (!wanted()) return null;
    window.sessionStorage.setItem(STARTED_FOR, build);
    window.sessionStorage.setItem(PLACE, JSON.stringify(going.current));
  } catch {
    // A browser that keeps nothing can't be told that it's been tried.
    return "Uncloud has been updated.";
  }
  page.startAgain();
  return null;
}

function NotOpened({ place, fallback }: { place: Place; fallback: ReactNode }) {
  const [why, setWhy] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const here = useRef(true);
  // As it is by then: the next file can have been opened meanwhile, which can't be had either.
  const going = useRef(place);
  going.current = place;
  useEffect(() => {
    here.current = true;
    void startAgain(going, () => here.current).then((said) => here.current && setWhy(said));
    return () => {
      here.current = false;
    };
  }, []);

  /** Asked to, it starts again whichever build there is, once there's one to have. The browser asks first about what it knows of. */
  async function reload() {
    setBusy(true);
    const there = await buildThere();
    if (!here.current) return;
    setBusy(false);
    if (there === null) return setWhy("Uncloud can’t be reached right now.");
    if (unsavedWork.onlyHere() && !window.confirm("Reload and lose what you haven’t sent?")) return;
    try {
      window.sessionStorage.setItem(PLACE, JSON.stringify(going.current));
    } catch {
      // It starts at the beginning.
    }
    page.startAgain();
  }

  if (why === null) return fallback;
  return (
    <div className="empty-state connection-error" role="alert">
      <p>{why}</p>
      <button type="button" className="button primary" disabled={busy} onClick={() => void reload()}>
        <RotateCcw size={16} />
        Reload
      </button>
    </div>
  );
}

class Boundary extends Component<{ instead: ReactNode; children: ReactNode }, { failure: unknown }> {
  state = { failure: null as unknown };
  static getDerivedStateFromError(failure: unknown) {
    return { failure };
  }
  render() {
    const { failure } = this.state;
    if (failure === null) return this.props.children;
    // Anything else that goes wrong is as it would be without this.
    if (!(failure instanceof NotLoadedError)) throw failure;
    return this.props.instead;
  }
}

/**
 * Where something that's loaded {@link later} is shown, with what's there until it is. One that takes the place of another
 * needs a key of its own, or what went wrong with that would be shown for it.
 */
export default function Later({ fallback = null, file, children }: { fallback?: ReactNode; file?: string; children: ReactNode }) {
  const place = useContext(PlaceContext);
  return (
    <Boundary instead={<NotOpened place={file === undefined ? place : { ...place, file }} fallback={fallback} />}>
      <Suspense fallback={fallback}>{children}</Suspense>
    </Boundary>
  );
}
