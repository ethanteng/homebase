import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from "react";
import type { FormEvent, ReactNode } from "react";
import { Link2, LoaderCircle, Mic, MicOff, MonitorUp, MonitorX, PhoneOff, Users, Video, VideoOff, Volume2, X } from "lucide-react";
import type { LocalTrack, Track } from "livekit-client";
import { ProblemError } from "./api";
import { aboutCall, answerKnock, beat, joinAgain, joinCall, leaveCall, removeFromCall, waitForCall } from "./callApi";
import type { CallAbout, CallAnswer, CallRoute, CallView } from "./callApi";
import { CallRoomConnection, canCapture, canEncrypt, canShare, openDevices } from "./callRoom";
import type { OnScreen } from "./callRoom";
import { timeWords } from "./calendarTime";
import { initialOf, personHue } from "./chatApi";
import Credit from "./Credit";
import PublicFrame from "./PublicFrame";

type Inside = Extract<CallAnswer, { state: "in" }>;
/** Where somebody is with a call: at the door, waiting to be let in, on it, or no longer. */
type Phase =
  | { at: "door" }
  | { at: "waiting"; ticket: string; asking: boolean }
  | { at: "in"; answer: Inside }
  | { at: "gone"; why: string; again: boolean };

const pause = (ms: number) => new Promise((done) => setTimeout(done, ms));
const words = (failure: unknown, otherwise: string) => (failure instanceof Error && failure.message ? failure.message : otherwise);
const NAME = "uncloud-call-name";

/** The name a guest gave last time, on this browser. */
function lastName() {
  try {
    return localStorage.getItem(NAME) ?? "";
  } catch {
    return "";
  }
}

/** A call's own page (docs/calls.md): its door, with the camera to check, and then the call. */
export default function CallPage({ route }: { route: CallRoute }) {
  const [about, setAbout] = useState<CallAbout | null>(null);
  const [problem, setProblem] = useState("");
  const [phase, setPhase] = useState<Phase>({ at: "door" });
  const [want, setWant] = useState({ mic: true, camera: true });
  const devices = useDevices(want, about === null || phase.at === "gone" ? "off" : phase.at === "in" ? "handed on" : "on");

  useEffect(() => {
    const controller = new AbortController();
    aboutCall(route, controller.signal).then(
      (found) => {
        if (controller.signal.aborted) return;
        setAbout(found);
        document.title = `${found.title} · Uncloud`;
      },
      (failure: unknown) => {
        if (!controller.signal.aborted) setProblem(words(failure, "Uncloud couldn’t open this call."));
      },
    );
    return () => controller.abort();
  }, [route]);

  // Back from the browser's memory, the page would show a call it has left.
  useEffect(() => {
    const back = (event: PageTransitionEvent) => {
      if (event.persisted) window.location.reload();
    };
    window.addEventListener("pageshow", back);
    return () => window.removeEventListener("pageshow", back);
  }, []);

  const waiting = phase.at === "waiting" ? phase.ticket : null;
  /** Why somebody who may come in can't yet, such as a call that's full. */
  const [held, setHeld] = useState("");
  const ticket = useRef(waiting);
  ticket.current = waiting;
  const came = useCallback((answer: CallAnswer) => {
    if (answer.state === "in") setPhase({ at: "in", answer });
    else if (answer.state === "away") setPhase({ at: "gone", why: "Nobody let you in this time.", again: true });
    else setPhase({ at: "waiting", ticket: answer.ticket, asking: answer.state === "asking" });
  }, []);

  // Asked again for as long as they wait. Each answer comes when there's one, or after a little while.
  useEffect(() => {
    if (waiting === null) return;
    const controller = new AbortController();
    const close = () => leaveCall(ticket.current ?? waiting, true);
    window.addEventListener("pagehide", close);
    void (async () => {
      while (!controller.signal.aborted) {
        try {
          const answer = await waitForCall(route, ticket.current ?? waiting, controller.signal);
          if (controller.signal.aborted) return;
          setHeld("");
          came(answer);
          if (answer.state !== "asking" && answer.state !== "early") return;
          ticket.current = answer.ticket;
        } catch (failure) {
          if (controller.signal.aborted) return;
          if (failure instanceof ProblemError && failure.status < 500 && failure.status !== 409 && failure.status !== 429)
            return setPhase({ at: "gone", why: failure.message, again: true });
          setHeld(failure instanceof ProblemError && failure.status < 500 ? failure.message : "");
          await pause(3000);
        }
      }
    })();
    return () => {
      controller.abort();
      setHeld("");
      window.removeEventListener("pagehide", close);
    };
    // The ticket is a new one with each answer, and this goes on with it.
  }, [route, came, waiting === null]);

  if (phase.at === "in" && about)
    return (
      <OnCall
        about={about}
        answer={phase.answer}
        want={want}
        door={devices}
        onGone={(why, again) => setPhase({ at: "gone", why, again })}
      />
    );

  return (
    <PublicFrame className="call-door" footer={<Credit>Calls by</Credit>}>
      {problem ? (
        <div className="empty-state">
          <h1>{problem}</h1>
        </div>
      ) : !about ? (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={22} />
          Loading…
        </div>
      ) : phase.at === "gone" ? (
        <div className="empty-state">
          <h1>{phase.why}</h1>
          {phase.again && (
            <button type="button" className="button primary" onClick={() => setPhase({ at: "door" })}>
              Join again
            </button>
          )}
        </div>
      ) : (
        <div className="call-lobby">
          <div className="call-preview">
            {devices.camera ? <Picture track={devices.camera} mirrored /> : <span className="call-off">{!want.camera ? "Camera off" : devices.asked ? "No camera" : ""}</span>}
            <div className="call-preview-buttons">
              <button
                type="button" className={want.mic ? "" : "off"}
                aria-label={want.mic ? "Mute" : "Unmute"} title={want.mic ? "Mute" : "Unmute"}
                onClick={() => setWant({ ...want, mic: !want.mic })}
              >
                {want.mic && !devices.noMic ? <Mic size={20} /> : <MicOff size={20} />}
              </button>
              <button
                type="button" className={want.camera ? "" : "off"}
                aria-label={want.camera ? "Stop video" : "Start video"} title={want.camera ? "Stop video" : "Start video"}
                onClick={() => setWant({ ...want, camera: !want.camera })}
              >
                {want.camera ? <Video size={20} /> : <VideoOff size={20} />}
              </button>
            </div>
          </div>
          <div className="call-ask">
            <h1>{about.title}</h1>
            {phase.at === "waiting" ? (
              <div className="call-waiting" role="status">
                <LoaderCircle className="spin" size={22} />
                <p>{held || (about.ask || phase.asking ? "Waiting to be let in" : "Waiting for somebody to start the call")}</p>
                <button
                  type="button" className="button secondary"
                  onClick={() => {
                    leaveCall(phase.ticket, true);
                    setPhase({ at: "door" });
                  }}
                >
                  Cancel
                </button>
              </div>
            ) : (
              <Door about={about} trouble={devices.trouble} onJoin={async (name) => came(await joinCall(route, name))} />
            )}
          </div>
        </div>
      )}
    </PublicFrame>
  );
}

function Door({ about, trouble, onJoin }: { about: CallAbout; trouble: string; onJoin: (name: string | null) => Promise<void> }) {
  const [name, setName] = useState(lastName);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState(() => (canEncrypt() ? "" : "This browser is too old to keep a call private. Update it, or try another."));

  async function join(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setProblem("");
    try {
      if (about.name === null)
        try {
          localStorage.setItem(NAME, name.trim());
        } catch {
          /* Asked for again next time. */
        }
      await onJoin(about.name === null ? name : null);
    } catch (failure) {
      setProblem(words(failure, "Uncloud couldn’t join the call. Try again."));
      setBusy(false);
    }
  }

  return (
    <form onSubmit={(event) => void join(event)}>
      {about.name === null && (
        <label className="field">
          <strong>Your name</strong>
          <input className="path-input" value={name} onChange={(event) => setName(event.target.value)} autoComplete="name" maxLength={60} required autoFocus />
        </label>
      )}
      <button type="submit" className="button primary" disabled={busy || !canEncrypt()}>
        {busy && <LoaderCircle className="spin" size={18} />}
        {about.ask ? "Ask to join" : "Join"}
      </button>
      {(problem || trouble) && (
        <p className="call-problem" role="alert">
          {problem || trouble}
        </p>
      )}
    </form>
  );
}

/**
 * The camera and microphone while somebody's at the door, on as long as they want them, and handed on to the call as they
 * are. The browser can still be asking them about it when they go in, so what it then opens is the call's too.
 */
function useDevices(want: { mic: boolean; camera: boolean }, use: "on" | "handed on" | "off") {
  const held = useRef<LocalTrack[]>([]);
  const opening = useRef<Promise<void>>(Promise.resolve());
  const now = useRef({ want, use });
  now.current = { want, use };
  const [found, setFound] = useState<{ camera: LocalTrack | null; mic: LocalTrack | null; asked: boolean }>({ camera: null, mic: null, asked: false });

  const show = useCallback((asked: boolean) => {
    const of = (kind: string) => held.current.find((track) => track.kind === kind) ?? null;
    setFound({ camera: of("video"), mic: of("audio"), asked });
  }, []);

  useEffect(() => {
    if (use === "handed on") return;
    const has = (kind: string) => held.current.some((track) => track.kind === kind);
    const keep = (track: LocalTrack) => now.current.use !== "off" && (track.kind === "video" ? now.current.want.camera : now.current.want.mic);
    for (const track of held.current) if (!keep(track)) track.stop();
    held.current = held.current.filter(keep);
    show(false);
    if (use === "off") return;
    const mine = openDevices({ mic: want.mic && !has("audio"), camera: want.camera && !has("video") }).then((opened) => {
      for (const track of opened)
        if (keep(track) && !has(track.kind)) held.current = [...held.current, track];
        else track.stop();
      // One asked for since is the one to say what there is.
      if (opening.current === mine) show(true);
    });
    opening.current = mine;
  }, [want.mic, want.camera, use, show]);

  useEffect(
    () => () => {
      now.current = { ...now.current, use: "off" };
      held.current.forEach((track) => track.stop());
      held.current = [];
    },
    [],
  );

  const missing = [want.mic && !found.mic && "microphone", want.camera && !found.camera && "camera"].filter(Boolean);
  return {
    camera: found.camera,
    /** Whether the browser has answered, which can wait on the person. */
    asked: found.asked,
    noMic: found.asked && !found.mic,
    /** Until the browser has answered, however long the person takes over it. */
    opened: useCallback(() => opening.current, []),
    /** What's on now, which is the call's from then on. */
    take: useCallback(() => {
      const tracks = held.current;
      held.current = [];
      return tracks;
    }, []),
    trouble: !found.asked || missing.length === 0 ? ""
      : !canCapture() ? "The camera and microphone only work over https."
      : `This page can’t use your ${missing.join(" or ")}. Check the browser’s permissions.`,
  };
}

function Picture({ track, mirrored = false }: { track: Track; mirrored?: boolean }) {
  const video = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    const element = video.current;
    if (!element) return;
    track.attach(element);
    return () => void track.detach(element);
  }, [track]);
  return <video ref={video} className={mirrored ? "mirrored" : undefined} autoPlay playsInline muted />;
}

const nothing = { people: [], connected: false, silent: false };

function OnCall({ about, answer, want, door, onGone }: {
  about: CallAbout;
  answer: Inside;
  want: { mic: boolean; camera: boolean };
  /** What the door has on. */
  door: { opened: () => Promise<void>; take: () => LocalTrack[] };
  onGone: (why: string, again: boolean) => void;
}) {
  const [connection, setConnection] = useState<CallRoomConnection | null>(null);
  const [view, setView] = useState<CallView | null>(null);
  const [note, setNote] = useState("Connecting…");
  const [panel, setPanel] = useState(false);
  const [copied, setCopied] = useState(false);
  const { ticket } = answer;
  const { opened, take } = door;
  /** What they've chosen to send, which the next connection starts from. */
  const [chosen, setChosen] = useState(want);
  const wanted = useRef(want);
  const [cut, setCut] = useState(false);
  const over = useRef(false);

  const call = useSyncExternalStore(
    useCallback((listener) => connection?.subscribe(listener) ?? (() => {}), [connection]),
    () => connection?.current() ?? nothing,
  );
  const gone = useRef(onGone);
  gone.current = onGone;
  const end = useCallback((why: string, again: boolean) => {
    if (over.current) return;
    over.current = true;
    gone.current(why, again);
  }, []);

  // The connection to the video server, made again when it's lost, as it is by a phone that was locked for a while.
  useEffect(() => {
    let current: CallRoomConnection | null = null;
    let stopped = false;

    async function enter(pass: Inside, first: boolean) {
      const made = new CallRoomConnection(() => void again(made));
      try {
        await made.connect(pass.url, pass.pass, pass.key);
      } catch (failure) {
        made.close();
        throw failure;
      }
      if (stopped) return made.close();
      current = made;
      setConnection(made);
      setCut(false);
      setNote("");
      // What's asked of the camera can be refused, and the call goes on without it.
      try {
        await opened();
        if (current !== made) return;
        await made.send(take(), wanted.current);
        if (!first) {
          if (wanted.current.mic) await made.setMic(true).catch(() => {});
          if (wanted.current.camera) await made.setCamera(true).catch(() => {});
        }
      } catch {
        if (!stopped) setNote("Others can’t see or hear you. Turn your video or microphone off and on.");
      }
    }

    async function again(lost: CallRoomConnection | null) {
      lost?.close();
      current = null;
      if (stopped) return;
      setCut(true);
      setNote("Reconnecting…");
      for (let tries = 1; tries <= 6 && !stopped; tries++) {
        await pause(tries * 1000);
        try {
          if (stopped) return;
          return await enter(await joinAgain(ticket), false);
        } catch (failure) {
          // It's over, or they've been taken off it, which the page hears for itself too.
          if (failure instanceof ProblemError && (failure.status === 404 || failure.status === 403)) return void (await pause(2000), stopped || end(failure.message, false));
        }
      }
      if (stopped) return;
      leaveCall(ticket);
      end("The connection was lost.", true);
    }

    // A moment later, so React's own practice run in development doesn't join twice.
    const start = setTimeout(() => void enter(answer, true).catch(() => again(null)), 0);
    const close = () => {
      leaveCall(ticket);
      current?.close();
    };
    window.addEventListener("pagehide", close);
    return () => {
      stopped = true;
      clearTimeout(start);
      current?.close();
      current = null;
      window.removeEventListener("pagehide", close);
    };
  }, [answer, ticket, opened, take, end]);

  // Says this page is still here, and hears who else is.
  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      for (let version = 0; !controller.signal.aborted; ) {
        try {
          const next = await beat(ticket, version, controller.signal);
          if (controller.signal.aborted) return;
          if (next.state === "removed") return end("You were taken off the call.", false);
          if (next.state !== "on") return end("The call is over.", true);
          version = next.version;
          setView(next);
        } catch (failure) {
          if (controller.signal.aborted) return;
          if (failure instanceof ProblemError && failure.status === 404) return end("The call is over.", true);
          await pause(3000);
        }
      }
    })();
    return () => controller.abort();
  }, [ticket, end]);

  // A phone that goes to sleep drops off the call.
  useEffect(() => {
    let lock: WakeLockSentinel | null = null;
    let stopped = false;
    const keep = () => {
      if (document.visibilityState !== "visible") return;
      navigator.wakeLock?.request("screen").then((got) => {
        if (stopped) void got.release();
        else lock = got;
      }, () => {});
    };
    keep();
    document.addEventListener("visibilitychange", keep);
    return () => {
      stopped = true;
      document.removeEventListener("visibilitychange", keep);
      void lock?.release().catch(() => {});
    };
  }, []);

  const me = call.people.find((person) => person.me);
  const nameOf = (person: OnScreen) => (person.me ? "You" : (view?.people.find((each) => each.id === person.id)?.name ?? ""));
  const sharing = call.people.filter((person) => person.screen).at(-1);
  const mic = me && !cut ? !me.muted : chosen.mic;
  const camera = me && !cut ? me.camera !== null : chosen.camera;

  async function press(what: "mic" | "camera" | "screen", on: boolean) {
    if (what !== "screen") setChosen((wanted.current = { ...wanted.current, [what]: on }));
    // Between connections it's for the next one.
    if (!connection || cut) return;
    try {
      await (what === "mic" ? connection.setMic(on) : what === "camera" ? connection.setCamera(on) : connection.setScreen(on));
      setNote("");
    } catch {
      // Closing the browser's own list of screens is an answer, not a problem.
      if (what !== "screen") setNote(`This page can’t use your ${what === "mic" ? "microphone" : "camera"}. Check the browser’s permissions.`);
    }
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(about.link!);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      window.prompt("Copy the link", about.link!);
    }
  }

  const said = note || (view?.endsAt ? `This call ends at ${timeWords(new Date(view.endsAt))}` : !call.connected && connection ? "Reconnecting…" : "");
  return (
    <div className="call-page">
      <header>
        <h1>{about.title}</h1>
        {said && <p role="status">{said}</p>}
        {about.link && (
          <button type="button" className="button" onClick={() => void copy()}>
            <Link2 size={17} />
            {copied ? "Copied" : "Copy link"}
          </button>
        )}
      </header>
      <main className={sharing ? "sharing" : undefined}>
        {sharing && (
          <figure className="call-screen">
            <Picture track={sharing.screen!} />
            <figcaption>{sharing.me ? "Your screen" : `${nameOf(sharing) || "Somebody"}’s screen`}</figcaption>
          </figure>
        )}
        <Tiles count={call.people.length} strip={sharing !== undefined}>
          {call.people.map((person) => (
            <Tile key={person.id} person={person} name={nameOf(person)} full={person.me ? (view?.people.find((each) => each.id === person.id)?.name ?? "You") : nameOf(person)} />
          ))}
        </Tiles>
        {(view?.knocking.length ?? 0) > 0 && (
          <div className="call-knocks" role="alert">
            {view!.knocking.map((each) => (
              <Knock key={each.id} name={each.name} onAnswer={(letIn) => void answerKnock(ticket, each.id, letIn).catch(() => {})} />
            ))}
          </div>
        )}
        {panel && view && (
          <aside className="call-people" aria-label="People">
            <div>
              <h2>People</h2>
              <button type="button" className="icon-button" aria-label="Close" onClick={() => setPanel(false)}>
                <X size={20} />
              </button>
            </div>
            <ul>
              {view.people.map((person) => (
                <li key={person.id}>
                  <Initial id={person.name} name={person.name} />
                  <span>
                    {person.name}
                    {person.id === answer.id && " (you)"}
                    {person.guest && <small>Guest</small>}
                  </span>
                  {!about.guest && person.guest && (
                    <button
                      type="button" className="link-button"
                      onClick={() => {
                        if (window.confirm(`Take ${person.name} off the call?`)) void removeFromCall(ticket, person.id).catch((failure: unknown) => setNote(words(failure, "")));
                      }}
                    >
                      Remove
                    </button>
                  )}
                </li>
              ))}
            </ul>
          </aside>
        )}
      </main>
      <footer>
        {call.silent && call.connected && (
          <CallButton icon={<Volume2 size={21} />} onClick={() => void connection?.playSound()}>Turn on sound</CallButton>
        )}
        <CallButton icon={mic ? <Mic size={21} /> : <MicOff size={21} />} off={!mic} onClick={() => void press("mic", !mic)}>{mic ? "Mute" : "Unmute"}</CallButton>
        <CallButton icon={camera ? <Video size={21} /> : <VideoOff size={21} />} off={!camera} onClick={() => void press("camera", !camera)}>
          {camera ? "Stop video" : "Start video"}
        </CallButton>
        {canShare() && (
          <CallButton icon={me?.screen ? <MonitorX size={21} /> : <MonitorUp size={21} />} onClick={() => void press("screen", !me?.screen)}>
            {me?.screen ? "Stop sharing" : "Share screen"}
          </CallButton>
        )}
        <CallButton icon={<Users size={21} />} pressed={panel} onClick={() => setPanel(!panel)}>People</CallButton>
        <CallButton
          icon={<PhoneOff size={21} />} leave
          onClick={() => {
            leaveCall(ticket);
            end("You left the call.", true);
          }}
        >
          Leave
        </CallButton>
      </footer>
    </div>
  );
}

function CallButton({ icon, off = false, leave = false, pressed, onClick, children }: {
  icon: ReactNode; off?: boolean; leave?: boolean; pressed?: boolean; onClick: () => void; children: ReactNode;
}) {
  return (
    <button type="button" className={leave ? "leave" : off ? "off" : undefined} aria-expanded={pressed} onClick={onClick}>
      {icon}
      <span>{children}</span>
    </button>
  );
}

const Initial = ({ id, name }: { id: string; name: string }) => (
  <span className={`chat-avatar h${personHue(id)}`} aria-hidden="true">{initialOf(name || "?")}</span>
);

function Tile({ person, name, full }: { person: OnScreen; name: string; full: string }) {
  return (
    <figure className={`call-tile${person.speaking ? " speaking" : ""}`}>
      {person.camera ? <Picture track={person.camera} mirrored={person.me} /> : <Initial id={full} name={full} />}
      <figcaption>
        {person.muted && <MicOff size={15} aria-label="Muted" />}
        {name}
      </figcaption>
    </figure>
  );
}

function Knock({ name, onAnswer }: { name: string; onAnswer: (letIn: boolean) => void }) {
  const [busy, setBusy] = useState(false);
  const answer = (letIn: boolean) => {
    setBusy(true);
    onAnswer(letIn);
    // Still there after a while, it didn't get through.
    setTimeout(() => setBusy(false), 5000);
  };
  return (
    <div className="call-knock">
      <p>
        <Initial id={name} name={name} />
        <span><strong>{name}</strong> wants to join</span>
      </p>
      <div>
        <button type="button" className="button primary" disabled={busy} onClick={() => answer(true)}>Let in</button>
        <button type="button" className="button secondary" disabled={busy} onClick={() => answer(false)}>Turn away</button>
      </div>
    </div>
  );
}

/** How many across fits everybody best: whatever makes a picture of 4 by 3 largest, or a square one on an upright phone. */
export function across(count: number, width: number, height: number) {
  const shape = width < height ? 1 : 4 / 3;
  let best = 1;
  let most = 0;
  for (let columns = 1; columns <= count; columns++) {
    const size = Math.min(width / columns, (height / Math.ceil(count / columns)) * shape);
    if (size > most + 0.5) [best, most] = [columns, size];
  }
  return best;
}

function Tiles({ count, strip, children }: { count: number; strip: boolean; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null);
  const [columns, setColumns] = useState(1);
  useLayoutEffect(() => {
    const element = box.current;
    if (!element || strip) return;
    const fit = () => setColumns(across(Math.max(1, count), element.clientWidth, element.clientHeight));
    fit();
    const watch = new ResizeObserver(fit);
    watch.observe(element);
    return () => watch.disconnect();
  }, [count, strip]);
  const rows = Math.ceil(Math.max(1, count) / columns);
  return (
    <div
      ref={box} className={strip ? "call-strip" : "call-grid"}
      style={strip ? undefined : { ["--across" as string]: columns, ["--down" as string]: rows }}
    >
      {children}
    </div>
  );
}
