import { createContext, useContext, useRef, useState } from "react";
import { Ban, SquarePen } from "lucide-react";
import type { ChatConversation, ChatPerson } from "./chatApi";
import { Avatar } from "./ChatConversation";
import { Popover } from "./ChatReactions";

/** What the person can do about somebody they see in Chat (docs/chat.md, Direct messages with guests). */
export interface PersonActions {
  me: ChatPerson;
  /** Who they can write to. */
  canMessage: ReadonlySet<string>;
  blocked: ReadonlySet<string>;
  message: (person: ChatPerson) => void;
  block: (person: ChatPerson, on: boolean) => void;
}

export const PersonActionsContext = createContext<PersonActions | null>(null);

/** Whether the person can block somebody: only where one of the two is a guest. */
export const blockable = (me: ChatPerson, other: ChatPerson) =>
  me.id !== other.id && other.active && (me.guest || other.guest);

/** Somebody's name on a message, which opens a card to write to them or block them, where either can be done. */
export function PersonName({ person }: { person: ChatPerson | undefined }) {
  const actions = useContext(PersonActionsContext);
  const button = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const name = person?.name ?? "Somebody";
  if (!person || !actions || person.id === actions.me.id) return <strong>{name}</strong>;
  const blocked = actions.blocked.has(person.id);
  const writes = actions.canMessage.has(person.id);
  const blocks = blockable(actions.me, person);
  if (!writes && !blocks) return <strong>{name}</strong>;
  const act = (work: () => void) => () => {
    setOpen(false);
    work();
  };
  return (
    <>
      <button ref={button} type="button" className="chat-name" aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(!open)}>
        <strong>{name}</strong>
      </button>
      {open && (
        <Popover start anchor={button} label={name} className="chat-person-card" onClose={() => setOpen(false)}>
          <div className="chat-person-card-head">
            <Avatar person={person} />
            <strong>{name}</strong>
            {person.guest && <span className="chat-guest">Guest</span>}
          </div>
          <div className="chat-person-card-actions">
            {writes && (
              <button type="button" className="button primary" onClick={act(() => actions.message(person))}>
                <SquarePen size={16} />
                Message
              </button>
            )}
            {blocks && (
              <button type="button" className="button secondary" onClick={act(() => actions.block(person, !blocked))}>
                <Ban size={16} />
                {blocked ? "Unblock" : "Block"}
              </button>
            )}
          </div>
        </Popover>
      )}
    </>
  );
}

/** What's in place of writing in direct messages with a guest: a request to answer, or why nothing can be sent. */
export function DirectBar({
  conversation,
  other,
  onAnswer,
}: {
  conversation: ChatConversation;
  other: ChatPerson | undefined;
  onAnswer: (accept: boolean) => Promise<void>;
}) {
  const actions = useContext(PersonActionsContext);
  const [busy, setBusy] = useState(false);
  const name = other?.name ?? "Somebody";
  const answer = async (accept: boolean) => {
    setBusy(true);
    await onAnswer(accept);
    setBusy(false);
  };
  if (conversation.state === "request")
    return (
      <div className="chat-bar chat-request">
        <strong>{name} wants to message you</strong>
        <div>
          <button type="button" className="button primary" disabled={busy} onClick={() => void answer(true)}>
            Accept
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={() => void answer(false)}>
            Delete
          </button>
          {other && actions && (
            <button type="button" className="button secondary" disabled={busy} onClick={() => actions.block(other, true)}>
              Block
            </button>
          )}
        </div>
      </div>
    );
  if (conversation.state === "blocked")
    return (
      <div className="chat-bar">
        <span>You blocked {name}.</span>
        {other && actions && (
          <button type="button" className="button secondary" onClick={() => actions.block(other, false)}>
            Unblock
          </button>
        )}
      </div>
    );
  return (
    <p className="chat-bar">
      {conversation.state === "waiting" ? `You can write more once ${name} accepts.` : `You can’t message ${name} any more.`}
    </p>
  );
}
