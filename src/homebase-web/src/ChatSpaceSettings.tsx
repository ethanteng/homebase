import { useEffect, useState } from "react";
import type { FormEvent } from "react";
import { Hash, Undo2 } from "lucide-react";
import { api, SignedOutError } from "./api";
import { sharesTag, spaceSlug } from "./chatApi";
import type { ChatConversation, ChatJoining, ChatSpace } from "./chatApi";
import { CopyLink } from "./ChatInvite";
import { StatusLine } from "./Settings";
import Sheet from "./Sheet";

const JOINING: { id: ChatJoining; label: string }[] = [
  { id: "ask", label: "People you let in" },
  { id: "open", label: "Anyone with the address" },
  { id: "invited", label: "Only people you invite" },
];

/**
 * Making a space, or changing one (docs/chat.md, Spaces): its name and address, what it's about, who can join, and the
 * channels in it. Made, it shows the address to send.
 */
export default function ChatSpaceSettings({
  space,
  tag,
  channels,
  onChanged,
  onMade,
  onEnded,
  onClose,
  onSignedOut,
}: {
  space: ChatSpace | null;
  /** The tag it's being made from, whose name and channels it starts with. */
  tag: string | null;
  /** Every channel the administrator can see. */
  channels: ChatConversation[];
  onChanged: () => Promise<unknown>;
  onMade: (made: ChatSpace) => void;
  onEnded: (name: string) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  // #general is everybody's, and a private channel isn't for anybody else to find, so neither can be in one.
  const [possible] = useState(() =>
    channels
      .filter(
        (channel) =>
          channel.kind === "channel" &&
          !channel.private &&
          !channel.everyone &&
          !channel.archived &&
          (!channel.space || channel.space === space?.id),
      )
      .sort((a, b) => (a.name ?? "").localeCompare(b.name ?? "")),
  );
  const [had] = useState(
    () => new Set(possible.filter((channel) => (space ? channel.space === space.id : tag && sharesTag(channel.tags, [tag]))).map((channel) => channel.id)),
  );
  const [name, setName] = useState(space?.name ?? tag ?? "");
  // The address follows the name until it's written itself.
  const [slugDraft, setSlug] = useState<string | null>(space?.slug ?? null);
  const slug = slugDraft ?? spaceSlug(name);
  const [about, setAbout] = useState(space?.about ?? "");
  const [joining, setJoining] = useState<ChatJoining>(space?.joining ?? "ask");
  const [messages, setMessages] = useState(space?.messages ?? true);
  const [question, setQuestion] = useState(space?.question ?? "");
  const [chosen, setChosen] = useState<ReadonlySet<string>>(had);
  const [startChosen, setStart] = useState<string | null>(space?.start ?? null);
  const inIt = possible.filter((channel) => chosen.has(channel.id));
  const start = inIt.find((channel) => channel.id === startChosen)?.id ?? inIt[0]?.id ?? null;
  const [host, setHost] = useState<{ at: string; on: boolean; reachable: boolean } | null>(null);
  const [made, setMade] = useState<ChatSpace | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<{ at: string; on: boolean; reachable: boolean }>("/chat/spaces", { signal: controller.signal })
      .then(setHost)
      .catch((failure: unknown) => {
        if (!controller.signal.aborted && failure instanceof SignedOutError) onSignedOut();
      });
    return () => controller.abort();
  }, [onSignedOut]);

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }

  function save(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    void act(async () => {
      const already = new Set(possible.filter((channel) => space && channel.space === space.id).map((channel) => channel.id));
      const fields = {
        name: !space || name !== space.name ? name : undefined,
        slug: !space || slug !== space.slug ? slug : undefined,
        about: !space || about !== (space.about ?? "") ? about : undefined,
        joining: !space || joining !== space.joining ? joining : undefined,
        question: !space || question !== (space.question ?? "") ? question : undefined,
        messages: !space || messages !== (space.messages ?? true) ? messages : undefined,
        start: !space || start !== space.start ? start : undefined,
        add: [...chosen].filter((id) => !already.has(id)),
        remove: [...already].filter((id) => !chosen.has(id)),
      };
      const saved = await api<ChatSpace>(space ? `/chat/spaces/${space.id}` : "/chat/spaces", {
        method: space ? "PATCH" : "POST",
        body: JSON.stringify(fields),
      });
      await onChanged();
      if (space) return onClose();
      onMade(saved);
      if (saved.joining === "invited") return onClose();
      setMade(saved);
      setBusy(false);
    });
  }

  const warnings = host && (
    <>
      {!host.on && <StatusLine tone="warn">Guests are turned off on this Uncloud. An admin can turn them on in Settings.</StatusLine>}
      {host.on && !host.reachable && (
        <StatusLine tone="warn">
          Nobody outside your home can open this address until Access from anywhere is on, in Settings.
        </StatusLine>
      )}
    </>
  );

  if (made)
    return (
      <Sheet title={made.name} onClose={onClose}>
        <div className="edit-body">
          <p className="field-help">{made.joining === "open" ? "Anyone with this link can join." : "Anyone with this link can ask to join."}</p>
          {host && <CopyLink url={`${host.at}${made.slug}`} label={`${made.name}’s address`} />}
          {warnings}
          <div className="edit-actions">
            <button type="button" className="button primary" onClick={onClose}>
              Done
            </button>
          </div>
        </div>
      </Sheet>
    );

  return (
    <Sheet title={space ? space.name : "Make a space"} busy={busy} onClose={onClose}>
      <form className="edit-body" onSubmit={save}>
        {space && space.joining !== "invited" && host && (
          <CopyLink url={`${host.at}${space.slug}`} label={`${space.name}’s address`} />
        )}
        {warnings}
        <label className="rename-label" htmlFor="chat-space-name">
          Name
        </label>
        <input
          id="chat-space-name"
          className="path-input"
          value={name}
          maxLength={40}
          autoComplete="off"
          autoFocus={!space}
          disabled={busy}
          onChange={(event) => setName(event.target.value)}
        />
        <label className="rename-label" htmlFor="chat-space-slug">
          Address
        </label>
        <div className="path-input chat-space-slug">
          {host && <span aria-hidden="true">{host.at.replace(/^https?:\/\//, "")}</span>}
          <input
            id="chat-space-slug"
            value={slug}
            maxLength={40}
            autoComplete="off"
            autoCapitalize="none"
            spellCheck={false}
            disabled={busy}
            onChange={(event) => setSlug(event.target.value.toLowerCase().replace(/[\s_]+/g, "-"))}
          />
        </div>
        <label className="rename-label" htmlFor="chat-space-about">
          What it’s about
        </label>
        <input
          id="chat-space-about"
          className="path-input"
          value={about}
          maxLength={250}
          autoComplete="off"
          disabled={busy}
          onChange={(event) => setAbout(event.target.value)}
        />
        <fieldset className="chat-space-joining" disabled={busy}>
          <legend className="rename-label">Who can join</legend>
          {JOINING.map(({ id, label }) => (
            <div key={id}>
              <label>
                <input type="radio" name="chat-space-joining" checked={joining === id} onChange={() => setJoining(id)} />
                <span>{label}</span>
              </label>
              {id === "ask" && joining === "ask" && (
                <div className="chat-space-question">
                  <label className="rename-label" htmlFor="chat-space-question">
                    Ask them <span className="chat-guest-optional">(optional)</span>
                  </label>
                  <input
                    id="chat-space-question"
                    className="path-input"
                    value={question}
                    maxLength={150}
                    placeholder="What do you grow?"
                    autoComplete="off"
                    onChange={(event) => setQuestion(event.target.value)}
                  />
                </div>
              )}
            </div>
          ))}
        </fieldset>
        <div className="chat-space-messages">
          <span id="chat-space-messages">Members can message each other</span>
          <button
            type="button"
            role="switch"
            className="switch"
            aria-checked={messages}
            aria-labelledby="chat-space-messages"
            disabled={busy}
            onClick={() => setMessages(!messages)}
          />
        </div>
        <fieldset className="chat-space-chosen" disabled={busy}>
          <legend className="rename-label">Channels</legend>
          {possible.length === 0 && <p className="field-help">Make an open channel first. Private ones can’t be in a space.</p>}
          {possible.map((channel) => (
            <div key={channel.id}>
              <label>
                <input
                  type="checkbox"
                  checked={chosen.has(channel.id)}
                  onChange={() => {
                    const next = new Set(chosen);
                    if (!next.delete(channel.id)) next.add(channel.id);
                    setChosen(next);
                  }}
                />
                <Hash size={15} aria-hidden="true" />
                <span>{channel.name}</span>
              </label>
              {channel.id === start ? (
                <span className="muted">New people start here</span>
              ) : (
                chosen.has(channel.id) && (
                  <button type="button" aria-label={`Start new people in #${channel.name}`} onClick={() => setStart(channel.id)}>
                    Start here
                  </button>
                )
              )}
            </div>
          ))}
        </fieldset>
        {inIt.some((channel) => !space || channel.space !== space.id) && (
          <StatusLine tone="warn">Everyone who joins can read what’s already in these channels.</StatusLine>
        )}
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions">
          {space && (
            <button
              type="button"
              className="button secondary chat-space-end"
              disabled={busy}
              onClick={() => {
                if (!window.confirm(`Stop ${space.name} being a space? Its address stops working, and anyone waiting is turned away. Its channels stay, with everyone in them.`))
                  return;
                void act(async () => {
                  await api(`/chat/spaces/${space.id}`, { method: "DELETE" });
                  onEnded(space.name);
                });
              }}
            >
              <Undo2 size={16} />
              Stop being a space
            </button>
          )}
          <button type="button" className="button secondary" onClick={onClose} disabled={busy}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={busy || name.trim() === "" || slug === "" || inIt.length === 0}>
            {space ? "Save" : "Make the space"}
          </button>
        </div>
      </form>
    </Sheet>
  );
}
