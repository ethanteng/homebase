import { useEffect, useState } from "react";
import { ArrowLeft, LoaderCircle } from "lucide-react";
import { api, SignedOutError } from "./api";
import { dayLabel, timeLabel } from "./chatApi";
import type { ChatRequest, ChatSpace } from "./chatApi";
import { Avatar } from "./ChatConversation";

/**
 * Who's waiting to be let into a space (docs/chat.md, Spaces), for an administrator: what they said, and letting them
 * in or turning them away.
 */
export default function ChatRequests({
  space,
  revision,
  onAnswered,
  onBack,
  onSignedOut,
}: {
  space: ChatSpace;
  /** Moves on whenever the list has been read again. */
  revision: number;
  onAnswered: () => Promise<unknown>;
  onBack: () => void;
  onSignedOut: () => void;
}) {
  const [requests, setRequests] = useState<ChatRequest[] | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<{ requests: ChatRequest[] }>(`/chat/spaces/${space.id}/requests`, { signal: controller.signal })
      .then((answer) => {
        if (!controller.signal.aborted) setRequests(answer.requests);
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t read the requests.");
      });
    return () => controller.abort();
  }, [space.id, revision, onSignedOut]);

  async function answer(request: ChatRequest, letIn: boolean) {
    setBusy(request.id);
    setProblem("");
    try {
      await api(`/chat/spaces/${space.id}/requests/${request.id}`, { method: "POST", body: JSON.stringify({ letIn }) });
      setRequests((current) => current?.filter((other) => other.id !== request.id) ?? null);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    }
    // Answered here or by somebody else first, the list says who's left.
    await onAnswered();
    setBusy(null);
  }

  return (
    <section className="chat-conversation" aria-label="Requests">
      <header className="chat-head">
        <button type="button" className="icon-button chat-back" aria-label="All conversations" onClick={onBack}>
          <ArrowLeft size={20} />
        </button>
        <div className="chat-head-title">
          <h2>
            <span>Requests</span>
          </h2>
          {space.question && <p className="muted chat-topic">{space.question}</p>}
        </div>
      </header>
      <div className="chat-messages chat-requests">
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        {requests === null ? (
          !problem && (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          )
        ) : requests.length === 0 ? (
          <div className="chat-empty">
            <p className="muted">Nobody’s waiting.</p>
          </div>
        ) : (
          <ul>
            {requests.map((request) => (
              <li key={request.id}>
                <Avatar person={{ id: request.id, name: request.name, guest: true, active: true }} />
                <div className="chat-request-said">
                  <p>
                    <strong>{request.name}</strong>{" "}
                    <time className="muted" dateTime={request.askedAt}>
                      {dayLabel(request.askedAt)}, {timeLabel(request.askedAt)}
                    </time>
                  </p>
                  {request.answer && <p>{request.answer}</p>}
                </div>
                <div className="chat-request-answers">
                  <button
                    type="button"
                    className="button secondary"
                    aria-label={`Turn ${request.name} away`}
                    disabled={busy !== null}
                    onClick={() => void answer(request, false)}
                  >
                    Turn away
                  </button>
                  <button
                    type="button"
                    className="button primary"
                    aria-label={`Let ${request.name} in`}
                    disabled={busy !== null}
                    onClick={() => void answer(request, true)}
                  >
                    Let in
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}
