import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { Check, Clock, Hash, Link2Off, Users } from "lucide-react";
import { api, ProblemError } from "./api";
import { arrive, Card, ComeBack, Frame, Loading, navigation, SaveLink } from "./ChatGuestParts";
import { CopyLink } from "./ChatInvite";
import type { ChatEntered, ChatSpaceDoor } from "./chatApi";

/** How often the page asks whether somebody's been let in, while it's being looked at. */
const ASK_AGAIN = 5000;

const people = (count: number) => `${count.toLocaleString()} ${count === 1 ? "person" : "people"}`;

/**
 * A space's own page (docs/chat.md, Spaces), at /c/<its address>: what it is, and joining it or asking
 * to. Somebody who has asked waits here, and it says when they're let in, since nothing is sent to
 * them. Whoever is in it already goes straight to their chat.
 */
export default function ChatSpacePage({ slug }: { slug: string }) {
  const [door, setDoor] = useState<ChatSpaceDoor | null>(null);
  const [failure, setFailure] = useState("");
  const [before, setBefore] = useState(false);
  const [name, setName] = useState("");
  const [answer, setAnswer] = useState("");
  const [email, setEmail] = useState("");
  const [fresh, setFresh] = useState<ChatEntered | null>(null);
  // What became of their asking, while this page was open.
  const [news, setNews] = useState<"in" | "away" | null>(null);
  const waited = useRef(false);
  // The space itself, and where it is now: its address can be changed while somebody waits.
  const place = useRef<{ id: string; slug: string } | null>(null);
  const entering = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  // Says whether it's leaving for their chat.
  const look = useCallback(
    async (signal?: AbortSignal) => {
      const ask = (at: string) => api<ChatSpaceDoor>(`/chat/space/${encodeURIComponent(at)}`, { signal });
      const known = waited.current ? place.current : null;
      const next = await ask(known?.id ?? slug).catch(async (error: unknown) => {
        // By its id, it answers only whoever is in it or waiting. Anybody else is told at its address, where another
        // space may be by now.
        if (!known || !(error instanceof ProblemError) || error.status !== 404) throw error;
        const there = await ask(known.slug);
        if (there.space.id !== known.id) throw error;
        return there;
      });
      if (signal?.aborted) return false;
      if (known && next.space.slug !== known.slug) window.history.replaceState(null, "", `/c/${next.space.slug}`);
      place.current = next.space;
      document.title = `${next.space.name} · Uncloud`;
      if (next.standing === "waiting") waited.current = true;
      else if (waited.current) setNews(next.standing === "in" ? "in" : "away");
      else if (next.standing === "in" && next.start) {
        arrive(next.start, next.account === null);
        return true;
      }
      setDoor(next);
      return false;
    },
    [slug],
  );

  useEffect(() => {
    document.title = "Chat · Uncloud";
    const controller = new AbortController();
    look(controller.signal).catch((error: unknown) => {
      if (!controller.signal.aborted) setFailure(error instanceof Error ? error.message : "Uncloud didn’t respond.");
    });
    return () => controller.abort();
  }, [look]);

  const waiting = door?.standing === "waiting" && !failure;
  useEffect(() => {
    if (!waiting) return;
    const controller = new AbortController();
    let timer = 0;
    let polling = false;
    const again = () => {
      if (controller.signal.aborted || polling) return;
      window.clearTimeout(timer);
      timer = window.setTimeout(() => {
        // A page nobody's looking at asks when they come back to it.
        if (document.visibilityState === "hidden") return;
        polling = true;
        look(controller.signal)
          .then(() => {
            polling = false;
            again();
          })
          .catch((error: unknown) => {
            polling = false;
            if (controller.signal.aborted) return;
            if (error instanceof ProblemError && error.status === 404) setFailure(error.message);
            else again();
          });
      }, ASK_AGAIN);
    };
    again();
    document.addEventListener("visibilitychange", again);
    return () => {
      controller.abort();
      window.clearTimeout(timer);
      document.removeEventListener("visibilitychange", again);
    };
  }, [waiting, look]);

  async function enter() {
    if (entering.current) return;
    entering.current = true;
    setBusy(true);
    setProblem("");
    try {
      const entered = await api<ChatEntered>(`/chat/space/${encodeURIComponent(slug)}`, {
        method: "POST",
        body: JSON.stringify(door?.account || door?.guest ? { answer } : { name, email: email.trim() || null, answer }),
      });
      if (entered.standing === "in" && entered.start) {
        // Somebody new is shown their link once, as by an invitation.
        if (entered.isNew && entered.link) setFresh(entered);
        else arrive(entered.start, !door?.account);
        return;
      }
      if (entered.standing === "waiting") {
        waited.current = true;
        setDoor((current) =>
          current && { ...current, standing: "waiting", start: null, link: entered.link, reachable: entered.reachable },
        );
      }
    } catch (error) {
      setProblem(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
    } finally {
      entering.current = false;
      setBusy(false);
    }
  }

  if (failure)
    return (
      <Frame>
        {before ? (
          <ComeBack open="Open Chat" onBack={(account) => navigation.replace(account ? "/?chat" : "/c")} />
        ) : (
          <Card icon={<Link2Off size={36} />} title="Nothing to join here">
            <p>{failure}</p>
            <Before onUse={() => setBefore(true)} />
          </Card>
        )}
      </Frame>
    );
  if (!door)
    return (
      <Frame>
        <Loading label="Opening…" />
      </Frame>
    );

  const { space } = door;
  if (fresh?.link && fresh.start)
    return (
      <Frame>
        <SaveLink
          link={fresh.link}
          reachable={fresh.reachable}
          open={`Open ${space.name}`}
          onOpen={() => arrive(fresh.start!, true)}
        />
      </Frame>
    );
  if (door.standing === "waiting")
    return (
      <Frame>
        <Card icon={<Clock size={36} />} title="Waiting to be let in">
          <p>{space.name} opens here when you’re let in.</p>
          {door.link && (
            <div className="chat-guest-form">
              <p className="muted">Your link, for later or another device. Keep it to yourself.</p>
              <CopyLink url={door.link} label="Your personal link" />
              {!door.reachable && <p className="muted">For now, this link works only on the same network as this Uncloud.</p>}
            </div>
          )}
        </Card>
      </Frame>
    );
  if (news === "in")
    return (
      <Frame>
        <Card icon={<Check size={36} />} title={door.guest ? `You’re in, ${door.guest}` : "You’re in"}>
          <p>
            {people(space.people)} {space.people === 1 ? "is" : "are"} in {space.name}.
          </p>
          <button type="button" className="button primary" onClick={() => door.start && arrive(door.start, door.account === null)}>
            Open {space.name}
          </button>
        </Card>
      </Frame>
    );
  if (news === "away")
    return (
      <Frame>
        <Card icon={<Clock size={36} />} title={space.name}>
          <p>Your request wasn’t accepted.</p>
        </Card>
      </Frame>
    );

  const joins = space.joining === "open" ? "Join" : "Ask to join";
  const asks = space.joining === "ask" && space.question;
  const question = asks && (
    <>
      <label className="rename-label" htmlFor="chat-space-answer">
        {space.question}
      </label>
      <textarea
        id="chat-space-answer"
        className="path-input chat-space-answer"
        rows={2}
        value={answer}
        maxLength={500}
        disabled={busy}
        onChange={(event) => setAnswer(event.target.value)}
      />
    </>
  );

  return (
    <Frame>
      <div className="empty-state chat-guest-card chat-space-door">
        <h1>{space.name}</h1>
        {space.about && <p>{space.about}</p>}
        <p className="muted chat-space-people">
          <Users size={16} aria-hidden="true" />
          {people(space.people)}
        </p>
        <ul className="chat-space-channels" aria-label="Channels">
          {space.channels.map((channel) => (
            <li key={channel}>
              <Hash size={13} aria-hidden="true" />
              <span>{channel}</span>
            </li>
          ))}
        </ul>
        {before ? (
          <ByEmail open={`Open ${space.name}`} joins={joins} onBack={look} onNew={() => setBefore(false)} />
        ) : (
          <form
            className="chat-guest-form"
            onSubmit={(event) => {
              event.preventDefault();
              void enter();
            }}
          >
            {door.account ? (
              <p className="muted">You’re signed in to Uncloud as {door.account}, so you’ll join as yourself.</p>
            ) : door.guest ? (
              <>
                <p className="muted">You’ll join as {door.guest}, the name you gave before.</p>
                {question}
              </>
            ) : (
              <>
                <label className="rename-label" htmlFor="chat-guest-name">
                  What should people call you?
                </label>
                <input
                  id="chat-guest-name"
                  className="path-input"
                  value={name}
                  maxLength={60}
                  autoComplete="name"
                  disabled={busy}
                  onChange={(event) => setName(event.target.value)}
                />
                {question}
                <label className="rename-label" htmlFor="chat-guest-email">
                  Email <span className="chat-guest-optional">(optional)</span>
                </label>
                <input
                  id="chat-guest-email"
                  className="path-input"
                  type="email"
                  value={email}
                  maxLength={254}
                  autoComplete="email"
                  aria-describedby="chat-guest-email-why"
                  disabled={busy}
                  onChange={(event) => setEmail(event.target.value)}
                />
                <p id="chat-guest-email-why" className="muted">
                  Only to make coming back easier. We won’t email you.
                </p>
              </>
            )}
            {problem && (
              <p className="chat-guest-problem" role="alert">
                {problem}
              </p>
            )}
            <button
              type="submit"
              className="button primary"
              disabled={busy || (!door.account && !door.guest && name.trim() === "")}
            >
              {door.account ? `Join as ${door.account}` : joins}
            </button>
            {!door.account && !door.guest && <Before disabled={busy} onUse={() => setBefore(true)} />}
          </form>
        )}
      </div>
    </Frame>
  );
}

function Before({ disabled = false, onUse }: { disabled?: boolean; onUse: () => void }) {
  return (
    <Other asked="Been here before?" label="Use your email" disabled={disabled} onUse={onUse} />
  );
}

function Other({ asked, label, disabled, onUse }: { asked: string; label: ReactNode; disabled: boolean; onUse: () => void }) {
  return (
    <p className="muted chat-space-other">
      {asked}{" "}
      <button type="button" className="chat-guest-other" disabled={disabled} onClick={onUse}>
        {label}
      </button>
    </p>
  );
}

/** Coming back by email, in the form's place: under the same heading, and with nothing to fill in but that. */
function ByEmail({
  open,
  joins,
  onBack,
  onNew,
}: {
  open: string;
  joins: string;
  onBack: () => Promise<boolean>;
  onNew: () => void;
}) {
  const [email, setEmail] = useState("");
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  async function comeBack() {
    setBusy(true);
    setProblem("");
    try {
      await api("/chat/back", { method: "POST", body: JSON.stringify({ email }) });
      // A guest here who isn't in this space gets the form, as who they are.
      if (!(await onBack())) onNew();
    } catch (error) {
      setProblem(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }

  return (
    <form
      className="chat-guest-form"
      onSubmit={(event) => {
        event.preventDefault();
        if (!busy) void comeBack();
      }}
    >
      <label className="rename-label" htmlFor="chat-back-email">
        Your email
      </label>
      <input
        id="chat-back-email"
        className="path-input"
        type="email"
        value={email}
        maxLength={254}
        autoComplete="email"
        autoFocus
        disabled={busy}
        aria-invalid={problem !== ""}
        aria-describedby={problem ? "chat-back-problem" : undefined}
        onChange={(event) => setEmail(event.target.value)}
      />
      {problem && (
        <p id="chat-back-problem" className="chat-guest-problem" role="alert">
          {problem}
        </p>
      )}
      <button type="submit" className="button primary" disabled={busy || email.trim() === ""}>
        {open}
      </button>
      <Other asked="New here?" label={joins} disabled={busy} onUse={onNew} />
    </form>
  );
}
