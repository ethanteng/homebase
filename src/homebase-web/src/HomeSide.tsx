import type { PointerEvent as Press, RefObject } from "react";
import { ChevronDown } from "lucide-react";
import { GROUPS } from "./HomeWidgets";
import type { HomeFacts, Widget } from "./HomeWidgets";

/**
 * The widgets there are to add (docs/home.md, Editing), in groups by where they're from. Each group opens and closes by
 * itself, so that all of them can be seen at once.
 */
export default function HomeSide({ side, over, full, offered, facts, opened, onToggle, onGrab, onAdd, onConnect }: {
  side: RefObject<HTMLElement | null>;
  /** Whether one's held over it, to be taken off Home. */
  over: boolean;
  /** Whether there's no room on Home for another. */
  full: boolean;
  offered: readonly Widget[];
  facts: HomeFacts;
  opened: readonly string[];
  onToggle: (group: string) => void;
  onGrab: (event: Press, kind: string) => void;
  onAdd: (kind: string) => void;
  /** Connects their first Ask Linc. */
  onConnect: () => void;
}) {
  return (
    <aside className={`home-side${over ? " over" : ""}`} ref={side} aria-label="Widgets to add">
      <h2>Widgets</h2>
      {full && <p>Home is full</p>}
      {!full && GROUPS.map(({ id, name, mark }) => {
        const widgets = offered.filter((widget) => widget.group === id);
        if (widgets.length === 0) return null;
        const open = opened.includes(id);
        // Four that each only say Connect would be no way to tell what they are.
        const unconnected = id === "linc" && facts.lincs.length === 0;
        return (
          <section key={id} className="home-group">
            <h3>
              <button type="button" id={`home-group-${id}`} aria-expanded={open} onClick={() => onToggle(id)}>
                {mark}
                <span>{name}</span>
                <small aria-hidden="true">{widgets.length}</small>
                <ChevronDown size={18} aria-hidden="true" />
              </button>
            </h3>
            {open && (
              <div className="home-group-body">
                <ul aria-labelledby={`home-group-${id}`}>
                  {widgets.map((widget) => (
                    <Offer
                      key={widget.kind} widget={widget} facts={facts} tile={unconnected}
                      onGrab={(event) => onGrab(event, widget.kind)} onAdd={() => onAdd(widget.kind)}
                    />
                  ))}
                </ul>
                {unconnected && <button type="button" className="button secondary" onClick={onConnect}>Connect Ask Linc</button>}
              </div>
            )}
          </section>
        );
      })}
    </aside>
  );
}

function Offer({ widget: { kind, name, offeredAs = name, sizes, linc, Icon, Show }, facts, tile, onGrab, onAdd }: {
  widget: Widget;
  facts: HomeFacts;
  /** Whether it's shown by name alone, having nothing in it yet. */
  tile: boolean;
  onGrab: (event: Press) => void;
  onAdd: () => void;
}) {
  return (
    <li className="home-offer">
      {tile ? (
        <span className="home-tile">
          {Icon && <Icon size={22} aria-hidden="true" />}
          {offeredAs}
        </span>
      ) : (
        <>
          <span>{offeredAs}</span>
          <div className={`home-preview ${sizes[0]}`} inert aria-hidden="true">
            <div>
              <Show
                size={sizes[0]} place={null} linc={(linc && facts.lincs[0]?.id) || null} facts={facts}
                onChoosePlace={() => {}} onChooseLinc={() => {}}
              />
            </div>
          </div>
        </>
      )}
      <button type="button" id={`home-add-${kind}`} className="home-grip" aria-label={`Add ${offeredAs}`} onPointerDown={onGrab} onClick={onAdd} />
    </li>
  );
}
