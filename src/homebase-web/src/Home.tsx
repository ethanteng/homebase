import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from "react";
import type { KeyboardEvent as KeyPress } from "react";
import { KeyRound, LoaderCircle, MapPin, Minus, TriangleAlert } from "lucide-react";
import { SignedOutError } from "./api";
import { MOST, newId, readHome } from "./homeApi";
import type { HomeState, PlacedWidget, WidgetSize } from "./homeApi";
import { homeDraft, saveHome, subscribeHome } from "./homeSaves";
import HomePlaceSheet from "./HomePlace";
import HomeLincSheet from "./HomeLincSheet";
import type { LincConnection } from "./lincApi";
import { GAP, moveTo, pixels, place, ROW, styles, usual, WIDE } from "./homeLayout";
import { WIDGETS } from "./HomeWidgets";
import type { HomeFacts } from "./HomeWidgets";
import { useGridDrag } from "./useGridDrag";
import { MINUTE } from "./homeRead";

const SIZES: readonly [WidgetSize, string, string][] = [
  ["small", "S", "Small"],
  ["medium", "M", "Medium"],
  ["large", "L", "Large"],
];
const byKind = new Map(WIDGETS.map((widget) => [widget.kind, widget]));

/** What each widget is told that Home itself doesn't say. */
type Given = Omit<HomeFacts, "weather" | "lincs" | "lincChanged">;

interface Props extends Given {
  mail: boolean;
  calendar: boolean;
  chat: boolean;
}

/**
 * The first page there is (docs/home.md): widgets each person chooses, sizes and puts where they like. Each says what's
 * new or on today, and opens the page it's from.
 */
export default function Home({ mail, calendar, chat, ...given }: Props) {
  const { onSignedOut } = given;
  const [home, setHome] = useState<HomeState | null>(null);
  const [failed, setFailed] = useState("");
  const [tries, setTries] = useState(0);
  const readingLincs = useRef<AbortController | null>(null);
  const onLinc = useCallback((connections: LincConnection[]) => {
    // A read started before this local change may still be on its way back.
    readingLincs.current?.abort();
    setHome((current) => current && { ...current, linc: { connections } });
  }, []);
  useEffect(() => {
    const controller = new AbortController();
    // The read may start before the last save commits and finish after it. Keep that arrangement either way.
    const draft = homeDraft(given.userId);
    void readHome(controller.signal, given.userId).then(
      (state) => {
        if (controller.signal.aborted) return;
        const latest = homeDraft(given.userId) ?? draft;
        setHome(latest ? { ...state, widgets: latest.widgets } : state);
        setFailed("");
      },
      (failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setFailed(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
      },
    );
    return () => controller.abort();
  }, [tries, onSignedOut, given.userId]);

  // Layout edits are kept locally, but the connection chooser needs changes made in other tabs as well.
  const opened = home !== null;
  useEffect(() => {
    if (!opened) return;
    const refresh = async () => {
      if (document.hidden) return;
      readingLincs.current?.abort();
      const controller = new AbortController();
      readingLincs.current = controller;
      try {
        const state = await readHome(controller.signal, given.userId);
        if (!controller.signal.aborted)
          setHome((current) => current && { ...current, linc: state.linc });
      } catch (failure) {
        if (!controller.signal.aborted && failure instanceof SignedOutError) onSignedOut();
        // Keep the last known list if a refresh fails, and try again when Home is looked at.
      }
    };
    const timer = window.setInterval(() => void refresh(), 10 * MINUTE);
    const back = () => void refresh();
    document.addEventListener("visibilitychange", back);
    return () => {
      readingLincs.current?.abort();
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", back);
    };
  }, [opened, given.userId, onSignedOut]);

  if (!home)
    return failed ? (
      <div className="empty-state" role="alert">
        <TriangleAlert size={35} />
        <h1>Home couldn’t be opened</h1>
        <p>{failed}</p>
        <button type="button" className="button primary" onClick={() => setTries(tries + 1)}>Try again</button>
      </div>
    ) : (
      <div className="file-loading" role="status">
        <LoaderCircle className="spin" size={24} />
        Opening Home…
      </div>
    );

  const have = { mail, calendar, chat, weather: home.weather.available };
  return (
    <Widgets
      home={home}
      has={(kind) => {
        const widget = byKind.get(kind);
        return !!widget && (!widget.needs || have[widget.needs]);
      }}
      facts={given}
      onWeather={(weather) => setHome((current) => current && { ...current, weather })}
      onLinc={onLinc}
    />
  );
}

function Widgets({
  home,
  has,
  facts: given,
  onWeather,
  onLinc,
}: {
  home: HomeState;
  /** Whether there's a widget of a kind, and it's any use to them. */
  has: (kind: string) => boolean;
  facts: Given;
  onWeather: (weather: HomeState["weather"]) => void;
  onLinc: (connections: LincConnection[]) => void;
}) {
  const [kept, setKept] = useState(home.widgets);
  // Those they've put here that can't be shown (Mail's, say, while it's off for them) keep their place for when they can.
  const all = kept ?? usual(has);
  const items = all.filter((each) => has(each.kind));
  const setItems = (next: PlacedWidget[]) => setKept([...next, ...all.filter((each) => !has(each.kind))]);

  const [editing, setEditing] = useState(false);
  // The one a place is being chosen for.
  const [choosing, setChoosing] = useState<string | null>(null);
  // The one an Ask Linc is being chosen for.
  const [connecting, setConnecting] = useState<{ id: string; again: boolean } | null>(null);
  const [lincChanged, setLincChanged] = useState(0);
  const lincs = home.linc.connections;
  const isLinc = ({ kind }: PlacedWidget) => !!byKind.get(kind)?.linc;
  const draft = useSyncExternalStore(subscribeHome, () => homeDraft(given.userId));
  const [said, setSaid] = useState("");
  const facts: HomeFacts = { ...given, weather: home.weather, lincs, lincChanged };
  const { onSignedOut } = given;

  const save = (next: PlacedWidget[]) =>
    saveHome(given.userId, [...next, ...all.filter((each) => !has(each.kind))], onSignedOut);
  const change = (next: PlacedWidget[]) => {
    setItems(next);
    save(next);
  };

  const grid = useRef<HTMLUListElement>(null);
  const side = useRef<HTMLElement>(null);
  const [columns, setColumns] = useState(4);
  const [width, setWidth] = useState(0);
  const fit = useCallback(() => {
    const across = grid.current?.clientWidth ?? 0;
    setWidth(across);
    // Nothing to measure is nothing to fit.
    if (across > 0) setColumns(across >= WIDE ? 4 : 2);
  }, []);
  useLayoutEffect(() => {
    fit();
    if (!grid.current || typeof ResizeObserver === "undefined") return;
    const watch = new ResizeObserver(fit);
    watch.observe(grid.current);
    return () => watch.disconnect();
  }, [fit]);

  const { held, frozen, grab, wasDragged } = useGridDrag({ items, columns, grid, side, setItems, onDrop: save });
  // Over the side, the rest close up as they will once it's gone.
  const { spots, rows } = place(held?.out ? items.filter((each) => each.id !== held.id) : items, columns);
  const drawn = frozen
    ? [...items].sort((one, other) => frozen.indexOf(one.id) - frozen.indexOf(other.id))
    : items;
  const offered = WIDGETS.filter((widget) => has(widget.kind));
  // Not while one's being brought in, which would take what's held away with the rest.
  const full = all.length >= MOST && !held;

  // Where the keyboard goes once what it was on has moved to the other side.
  const goTo = useRef<string | null>(null);
  useEffect(() => {
    if (goTo.current === null) return;
    document.getElementById(goTo.current)?.focus();
    goTo.current = null;
  });

  // Each by its name and what it's for, and those that are still alike by the number in their id.
  const plainly = ({ kind, place, linc }: PlacedWidget) =>
    [byKind.get(kind)!.name, place?.name, lincs.length > 1 && lincs.find((each) => each.id === linc)?.name].filter(Boolean).join(", ");
  const nameOf = (one: PlacedWidget) => {
    const name = plainly(one);
    const alike = items.some((each) => each.id !== one.id && plainly(each) === name);
    return alike && one.id !== one.kind ? `${name} ${one.id.slice(one.kind.length + 1)}` : name;
  };
  const fresh = (kind: string): PlacedWidget => {
    const { sizes, linc } = byKind.get(kind)!;
    return { id: newId(kind, all), kind, size: sizes[0], place: null, linc: (linc && lincs[0]?.id) || null };
  };
  const add = (kind: string) => {
    if (wasDragged()) return;
    const added = fresh(kind);
    change([...items, added]);
    goTo.current = `home-${added.id}`;
    setSaid(`${byKind.get(kind)!.name} added`);
  };
  const remove = (one: PlacedWidget) => {
    change(items.filter((each) => each.id !== one.id));
    goTo.current = `home-add-${one.kind}`;
    setSaid(`${nameOf(one)} removed`);
  };
  const alter = (id: string, how: Partial<PlacedWidget>) => change(items.map((each) => (each.id === id ? { ...each, ...how } : each)));
  const chosen = items.find((each) => each.id === choosing);
  const asking = items.find((each) => each.id === connecting?.id);
  const press = (event: KeyPress, one: PlacedWidget) => {
    if (event.key === "Delete" || event.key === "Backspace") {
      event.preventDefault();
      return remove(one);
    }
    const step = event.key === "ArrowLeft" || event.key === "ArrowUp" ? -1 : event.key === "ArrowRight" || event.key === "ArrowDown" ? 1 : 0;
    if (step === 0 || event.metaKey || event.ctrlKey || event.altKey) return;
    event.preventDefault();
    const to = items.findIndex((each) => each.id === one.id) + step;
    if (to < 0 || to >= items.length) return;
    change(moveTo(items, one.id, to));
    setSaid(`${nameOf(one)}, ${to + 1} of ${items.length}`);
  };

  const slot = held && spots.get(held.id);
  const height = Math.max(rows, editing ? 2 : 0) * (ROW + GAP) - GAP;
  return (
    <div className={`home${editing ? " editing" : ""}`}>
      <div className="home-main">
        <div className="page-heading">
          <h1>Home</h1>
          <button
            type="button"
            className={`button ${editing ? "primary" : "secondary"}`}
            onClick={() => {
              setEditing(!editing);
              setSaid("");
            }}
          >
            {editing ? "Done" : "Edit"}
          </button>
        </div>
        {draft?.failed && (
          <div className="edit-notice failed" role="alert">
            <TriangleAlert size={16} />
            <span>Your changes to Home couldn’t be saved.</span>
            <button type="button" className="button secondary" onClick={() => void save(items)}>Try again</button>
          </div>
        )}
        <p className="sr-only" role="status">{said}</p>
        <ul className="home-grid" ref={grid} style={{ height: Math.max(0, height) }} aria-label="Widgets on Home">
          {slot && <li className="home-slot" aria-hidden="true" style={styles(slot, columns)} />}
          {drawn.map((one) => {
            const { id, kind, size } = one;
            const widget = byKind.get(kind)!;
            const name = nameOf(one);
            const up = held?.id === id;
            const spot = spots.get(id) ?? place([one], columns).spots.get(id)!;
            const placeable = !!widget.place && home.weather.available;
            const sizes = SIZES.filter(([each]) => widget.sizes.includes(each));
            // One the size of what it was kept as, if it doesn't come in that any more, is the size it's added at.
            const shown = widget.sizes.includes(size) ? size : widget.sizes[0];
            const { width: across, height: down } = pixels(spot, columns, width);
            return (
              <li
                key={id}
                className={`home-widget${up ? " held" : ""}`}
                style={up ? { left: held.left, top: held.top, width: across, height: down } : styles(spot, columns)}
              >
                <div className="home-show" inert={editing}>
                  <widget.Show
                    size={shown} place={one.place} linc={one.linc} facts={facts}
                    onChoosePlace={() => setChoosing(id)} onChooseLinc={(again) => setConnecting({ id, again })}
                  />
                </div>
                {editing && (
                  <>
                    <button
                      type="button"
                      id={`home-${id}`}
                      className="home-grip"
                      aria-label={`Move ${name}`}
                      onPointerDown={(event) => grab(event, one)}
                      onKeyDown={(event) => press(event, one)}
                      // There's nothing else to do with it until it's for somewhere, or has somewhere to read.
                      onClick={
                        widget.place === "must" && !one.place ? () => !wasDragged() && setChoosing(id)
                          : widget.linc && !lincs.some((each) => each.id === one.linc) ? () => !wasDragged() && setConnecting({ id, again: false }) : undefined
                      }
                    />
                    <button type="button" className="home-remove" aria-label={`Remove ${name}`} onClick={() => remove(one)}>
                      <span><Minus size={16} aria-hidden="true" /></span>
                    </button>
                    {(sizes.length > 1 || placeable || widget.linc) && (
                      <div className="home-sizes">
                        {placeable && (
                          <button type="button" aria-label={`Choose a place for ${name}`} title="Choose a place" onClick={() => setChoosing(id)}>
                            <MapPin size={16} aria-hidden="true" />
                          </button>
                        )}
                        {widget.linc && (
                          <button type="button" aria-label={`Ask Linc account for ${name}`} title="Ask Linc account" onClick={() => setConnecting({ id, again: false })}>
                            <KeyRound size={16} aria-hidden="true" />
                          </button>
                        )}
                        {sizes.length > 1 && (
                          <div role="group" aria-label={`Size of ${name}`}>
                            {sizes.map(([each, letter, word]) => (
                              <button key={each} type="button" aria-label={word} title={word} aria-pressed={each === shown} onClick={() => alter(id, { size: each })}>
                                {letter}
                              </button>
                            ))}
                          </div>
                        )}
                      </div>
                    )}
                  </>
                )}
              </li>
            );
          })}
        </ul>
        {items.length === 0 && !editing && <p className="home-bare">Nothing here yet</p>}
      </div>
      {editing && (
        <aside className={`home-side${held?.out ? " over" : ""}`} ref={side} aria-label="Widgets to add">
          <h2>Widgets</h2>
          {full && <p>Home is full</p>}
          <ul>
            {!full && offered.map((widget) => (
              <li key={widget.kind} className="home-offer">
                <div className={`home-preview ${widget.sizes[0]}`} inert aria-hidden="true">
                  <div>
                    <widget.Show
                      size={widget.sizes[0]} place={null} linc={(widget.linc && lincs[0]?.id) || null} facts={facts}
                      onChoosePlace={() => {}} onChooseLinc={() => {}}
                    />
                  </div>
                </div>
                <span>{widget.name}</span>
                <button
                  type="button"
                  id={`home-add-${widget.kind}`}
                  className="home-grip"
                  aria-label={`Add ${widget.name}`}
                  onPointerDown={(event) => grab(event, fresh(widget.kind), true)}
                  onClick={() => add(widget.kind)}
                />
              </li>
            ))}
          </ul>
        </aside>
      )}
      <HomePlaceSheet
        open={chosen ? { kind: chosen.kind, name: byKind.get(chosen.kind)!.name, place: chosen.place } : null}
        weather={home.weather}
        onPlace={(place) => chosen && alter(chosen.id, { place })}
        onWeather={onWeather}
        onClose={() => setChoosing(null)}
        onSignedOut={onSignedOut}
      />
      {asking && (
        <HomeLincSheet
          connections={lincs}
          chosen={asking.linc}
          again={!!connecting?.again}
          onChoose={(linc) => alter(asking.id, { linc })}
          onAdded={(linc, connections) => {
            onLinc(connections);
            setLincChanged((times) => times + 1);
            // Those with nothing to show have this too, so that connecting the first is enough for all of them.
            change(items.map((each) =>
              each.id === asking.id || (isLinc(each) && !lincs.some(({ id }) => id === each.linc)) ? { ...each, linc } : each));
          }}
          onChanged={(connections) => {
            onLinc(connections);
            // A rename changes the heading that belongs to the answer even when the key stays the same.
            setLincChanged((times) => times + 1);
          }}
          onClose={() => setConnecting(null)}
          onSignedOut={onSignedOut}
        />
      )}
    </div>
  );
}
