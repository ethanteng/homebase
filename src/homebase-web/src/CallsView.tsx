import { useCallback, useEffect, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { CalendarDays, Check, Copy, DoorOpen, Ellipsis, Link2, LoaderCircle, Plus, TriangleAlert, Video } from "lucide-react";
import { api, nameTogether, SignedOutError } from "./api";
import { sinceWords } from "./callApi";
import type { CallRoom, CallsPage, CallToday } from "./callApi";
import { timeWords, today, zoneHere } from "./calendarTime";
import { initialOf, personHue } from "./chatApi";
import Sheet from "./Sheet";
import { SettingsGroup, Switch } from "./Settings";

const saying = (failure: unknown, otherwise: string) => (failure instanceof Error && failure.message ? failure.message : otherwise);

/** Copies a link, and says so for a moment. Over plain http there's no clipboard, so it's offered to be copied by hand. */
function useCopied() {
  const [copied, setCopied] = useState<string | null>(null);
  useEffect(() => {
    if (copied === null) return;
    const timer = setTimeout(() => setCopied(null), 1800);
    return () => clearTimeout(timer);
  }, [copied]);
  const copy = (link: string) => {
    const byHand = () => void window.prompt("Copy the link", link);
    if (navigator.clipboard) navigator.clipboard.writeText(link).then(() => setCopied(link), byHand);
    else byHand();
  };
  return { copied, copy };
}

/** Calls (docs/calls.md): what's happening now, today's events with a call, and rooms. Each call opens in a tab of its own. */
export default function CallsView({ onSignedOut, onOpenAccess }: {
  onSignedOut: () => void;
  /** Where Access from anywhere is, for an administrator. */
  onOpenAccess?: () => void;
}) {
  const [page, setPage] = useState<CallsPage | null>(null);
  const [problem, setProblem] = useState("");
  const [busy, setBusy] = useState(false);
  const [sheet, setSheet] = useState<"new" | string | null>(null);
  const { copied, copy } = useCopied();

  const load = useCallback(
    async (signal?: AbortSignal) => {
      try {
        const next = await api<CallsPage>(`/calls?day=${today()}&zone=${encodeURIComponent(zoneHere())}`, { signal });
        if (signal?.aborted) return;
        setPage(next);
        setProblem("");
      } catch (failure) {
        if (signal?.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(saying(failure, "Uncloud couldn’t read your calls."));
      }
    },
    [onSignedOut],
  );

  // Who's on a call, and who's at a door, comes and goes while this is open.
  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    const look = () => {
      if (document.visibilityState === "visible") void load(controller.signal);
    };
    const timer = setInterval(look, 8000);
    document.addEventListener("visibilitychange", look);
    return () => {
      controller.abort();
      clearInterval(timer);
      document.removeEventListener("visibilitychange", look);
    };
  }, [load]);

  async function start() {
    // Opened while the press still counts as one, which a browser asks of a new tab.
    const tab = window.open("", "_blank");
    setBusy(true);
    try {
      const { path } = await api<{ path: string }>("/calls", { method: "POST" });
      if (tab) tab.location.replace(path);
      else window.location.assign(path);
    } catch (failure) {
      tab?.close();
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(saying(failure, "Uncloud couldn’t start a call."));
    } finally {
      setBusy(false);
    }
  }

  const room = page?.rooms.find((each) => each.id === sheet);
  return (
    <div className="calls">
      <div className="page-heading">
        <h1>Calls</h1>
        <div className="calls-actions">
          <button type="button" className="button secondary" disabled={!page} onClick={() => setSheet("new")}>
            <Plus size={18} />
            New room
          </button>
          <button type="button" className="button primary" disabled={busy || !page} onClick={() => void start()}>
            <Video size={18} />
            New call
          </button>
        </div>
      </div>
      {problem && <p className="error-message" role="alert">{problem}</p>}
      {!page ? (
        !problem && (
          <div className="file-loading" role="status">
            <LoaderCircle className="spin" size={24} />
            Loading…
          </div>
        )
      ) : (
        <>
          {!page.reachable && (
            <p className="share-reach">
              <TriangleAlert size={18} aria-hidden="true" />
              <span>
                Nobody outside your home can join until Access from anywhere is on.
                {onOpenAccess && (
                  <>
                    {" "}
                    <button type="button" className="link-button" onClick={onOpenAccess}>Turn it on</button>
                  </>
                )}
              </span>
            </p>
          )}
          {page.now.length > 0 && (
            <SettingsGroup title="Happening now">
              {page.now.map((call) => (
                <Row
                  key={call.path} title={call.title} about={`${nameTogether(call.people)} · ${sinceWords(call.startedAt)}`}
                  mark={
                    <span className="calls-people">
                      {call.people.slice(0, 3).map((name, index) => (
                        <span key={index} className={`chat-avatar h${personHue(name)}`}>{initialOf(name)}</span>
                      ))}
                    </span>
                  }
                >
                  <Enter path={call.path} primary title={call.title}>Join</Enter>
                </Row>
              ))}
            </SettingsGroup>
          )}
          {page.today.length > 0 && (
            <SettingsGroup title="Today">
              {page.today.map((event) => (
                <Row key={event.id} title={event.title || "No title"} about={whenWords(event)} mark={<span className="calls-mark"><CalendarDays size={20} /></span>}>
                  <Enter path={event.path} title={event.title || "No title"}>Join</Enter>
                </Row>
              ))}
            </SettingsGroup>
          )}
          <SettingsGroup title="Rooms">
            {page.rooms.map((each) => (
              <Row
                key={each.id} title={each.name ?? "Your room"}
                about={each.waiting.length > 0 ? <em>{nameTogether(each.waiting)} {each.waiting.length === 1 ? "is" : "are"} waiting</em> : each.path}
                mark={<span className={`calls-mark${each.own ? "" : " other"}`}><DoorOpen size={20} /></span>}
              >
                <button
                  type="button" className="icon-button" onClick={() => copy(each.link)}
                  aria-label={copied === each.link ? "Copied" : `Copy the link to ${each.name ?? "your room"}`} title={copied === each.link ? "Copied" : "Copy link"}
                >
                  {copied === each.link ? <Check size={20} /> : <Link2 size={20} />}
                </button>
                <button type="button" className="icon-button" aria-label={`${each.name ?? "Your room"} settings`} title="Room settings" onClick={() => setSheet(each.id)}>
                  <Ellipsis size={20} />
                </button>
                <Enter path={each.path} primary={each.waiting.length > 0} title={each.name ?? "your room"}>Open</Enter>
              </Row>
            ))}
          </SettingsGroup>
        </>
      )}
      <span className="sr-only" role="status">{copied ? "Copied" : ""}</span>
      {(sheet === "new" || room) && (
        <RoomSheet
          room={room} onSignedOut={onSignedOut} onClose={() => setSheet(null)}
          onChanged={(changed) => {
            if (changed) setPage((now) => now && { ...now, rooms: now.rooms.map((each) => (each.id === changed.id ? changed : each)) });
            void load();
          }}
        />
      )}
    </div>
  );
}

function whenWords(event: CallToday) {
  const when = event.allDay ? "All day" : timeWords(new Date(event.start));
  return `${when}${event.with.length > 0 ? ` with ${nameTogether(event.with)}` : ""}${event.on > 0 ? ` · ${event.on} on now` : ""}`;
}

function Row({ title, about, mark, children }: { title: string; about: ReactNode; mark: ReactNode; children: ReactNode }) {
  return (
    <div className="calls-row">
      <span aria-hidden="true">{mark}</span>
      <div>
        <strong>{title}</strong>
        <span>{about}</span>
      </div>
      <div className="calls-row-actions">{children}</div>
    </div>
  );
}

const Enter = ({ path, primary = false, title, children }: { path: string; primary?: boolean; title: string; children: string }) => (
  <a className={`button ${primary ? "primary" : "secondary"}`} href={path} target="_blank" rel="noopener" aria-label={`${children} ${title}`}>
    {children}
  </a>
);

function RoomSheet({ room, onSignedOut, onClose, onChanged }: {
  /** Absent for a new one. */
  room?: CallRoom;
  onSignedOut: () => void;
  onClose: () => void;
  onChanged: (room?: CallRoom) => void;
}) {
  const [name, setName] = useState(room?.name ?? "");
  const [ask, setAsk] = useState(room?.ask ?? true);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const { copied, copy } = useCopied();

  async function act(work: () => Promise<CallRoom | void>, close: boolean) {
    setBusy(true);
    setProblem("");
    try {
      const changed = await work();
      onChanged(changed ?? undefined);
      if (close) onClose();
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(saying(failure, "Uncloud couldn’t do that."));
    } finally {
      setBusy(false);
    }
  }
  const patch = (fields: object) => api<CallRoom>(`/calls/rooms/${room!.id}`, { method: "PATCH", body: JSON.stringify(fields) });

  function save(event: FormEvent) {
    event.preventDefault();
    void act(() => (room ? patch({ name, ask }) : api<CallRoom>("/calls/rooms", { method: "POST", body: JSON.stringify({ name }) })), true);
  }

  return (
    <Sheet title={room ? (room.name ?? "Your room") : "New room"} busy={busy} onClose={onClose}>
      <form className="edit-body calls-room" onSubmit={save}>
        <label className="rename-label" htmlFor="call-room-name">Name</label>
        <input
          id="call-room-name" className="path-input" value={name} onChange={(event) => setName(event.target.value)} maxLength={60} autoComplete="off"
          required={!room?.own} placeholder={room?.own ? "Your room" : "Book club"} autoFocus={!room}
        />
        {room && (
          <>
            <label className="rename-label" htmlFor="call-room-link">Link</label>
            <div className="calls-link">
              <input id="call-room-link" className="path-input" value={room.link} readOnly onFocus={(event) => event.target.select()} />
              <button type="button" className="button secondary" onClick={() => copy(room.link)}>
                {copied ? <Check size={18} /> : <Copy size={18} />}
                {copied ? "Copied" : "Copy"}
              </button>
            </div>
            <button
              type="button" className="link-button" disabled={busy}
              onClick={() => {
                if (window.confirm("Change the link? The one people have now stops working.")) void act(() => patch({ newLink: true }), false);
              }}
            >
              Change the link
            </button>
            <div className="calls-switch">
              <span id="call-room-ask">Guests ask to be let in</span>
              <Switch on={ask} onChange={setAsk} labelledBy="call-room-ask" disabled={busy} />
            </div>
          </>
        )}
        {problem && <p className="error-message" role="alert">{problem}</p>}
        <div className="calls-room-actions">
          <button type="submit" className="button primary" disabled={busy || (!room?.own && !name.trim())}>{room ? "Save" : "Create"}</button>
          {room && !room.own && (
            <button
              type="button" className="button danger-outline" disabled={busy}
              onClick={() => {
                if (window.confirm(`Delete ${room.name ?? "this room"}? Its link stops working.`))
                  void act(async () => void (await api(`/calls/rooms/${room.id}`, { method: "DELETE" })), true);
              }}
            >
              Delete room
            </button>
          )}
        </div>
      </form>
    </Sheet>
  );
}
