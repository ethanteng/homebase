import { api, ProblemError, SignedOutError } from "./api";
import type { MailOutgoing } from "./MailCompose";
import type { MailKeptDraft } from "./mailApi";
import { keepHere } from "./unsaved";

/**
 * How a send in the background ended, and which send it was, counted from 1: who it went to (null when it went but
 * this page lost the answer); or why it didn't go, with its draft as it's kept, or `gone` when the draft isn't there.
 */
export type MailSendOutcome =
  | { draft: string; order: number; recipients: string[] | null }
  | { draft: string; order: number; failure: unknown; kept: MailKeptDraft | null; gone: boolean };

/** How long to wait before reading again a draft the host is still sending. */
const SENDING_AGAIN = 3000;

// Sends kept apart from the Mail screen, which goes whenever somebody moves to Files or Chat and comes back new:
// the drafts on their way, and how each send ended, wait here for whichever Mail screen is open, for as long as
// this page is. Signing out forgets them, and anything still on its way then is let go of when it answers.
let signedIn = 0;
let started = 0;
let sending: readonly string[] = [];
let finished: MailSendOutcome[] = [];
const listeners = new Set<() => void>();
// What went needs nobody told of it. What didn't has only this to say so.
keepHere(() => sending.length > 0 || finished.some((outcome) => "failure" in outcome));

function changed() {
  for (const listener of listeners) listener();
}

/** Sends a message kept as a draft, whatever happens to the screen that asked. */
export function sendInBackground(message: MailOutgoing) {
  const asked = signedIn;
  const order = ++started;
  sending = [...sending, message.draft];
  changed();
  void api<{ recipients: string[] }>("/mail/send", { method: "POST", body: JSON.stringify(message) })
    .then(
      (sent): MailSendOutcome => ({ draft: message.draft, order, recipients: sent.recipients }),
      (failure: unknown) => afterFailure(message.draft, order, failure, asked),
    )
    .then((outcome) => {
      if (asked !== signedIn) return;
      // One send of this draft, not every one: another of it may still be on its way.
      const index = sending.indexOf(message.draft);
      sending = index < 0 ? sending : [...sending.slice(0, index), ...sending.slice(index + 1)];
      finished = [...finished, outcome];
      changed();
    });
}

/**
 * A send that failed, its draft read back. An answer lost to a dropped connection or a gateway that gave up says
 * nothing of the send itself: while the host is still sending it, it's waited for, still out of Drafts, so it isn't
 * opened again to be sent twice. Gone then, it went; still there, the host says why it couldn't go.
 */
async function afterFailure(draft: string, order: number, failure: unknown, asked: number): Promise<MailSendOutcome> {
  if (failure instanceof SignedOutError) return { draft, order, failure, kept: null, gone: false };
  // The host said no to this send itself: it isn't going.
  const refused = failure instanceof ProblemError && failure.status < 500;
  let waited = false;
  for (;;) {
    let kept: MailKeptDraft;
    try {
      kept = await api<MailKeptDraft>(`/mail/drafts/${draft}`);
    } catch (again) {
      if (again instanceof SignedOutError) return { draft, order, failure: again, kept: null, gone: false };
      const gone = again instanceof ProblemError && again.status === 404;
      // The host ends a draft once its message has gone. Said no to this send, and not seen going since, it was thrown
      // away meanwhile.
      if (gone && (!refused || waited)) return { draft, order, recipients: null };
      return { draft, order, failure, kept: null, gone };
    }
    if (kept.sending && asked === signedIn) {
      waited = true;
      await new Promise((resolve) => window.setTimeout(resolve, SENDING_AGAIN));
      continue;
    }
    // Unless the host said no to this send, it says why it couldn't go: this page only knows it lost the answer.
    return { draft, order, failure: !refused && kept.notSent ? new Error(kept.notSent) : failure, kept, gone: false };
  }
}

/** Which send was started last, so one that answers later doesn't speak over it. */
export const latestSend = () => started;

/** The drafts on their way now; the same list until one starts or ends. */
export const outgoingNow = () => sending;

/** Told whenever a send starts or ends. */
export function onOutgoing(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** How sends ended since this was last asked, each said once. */
export function takeFinished(): MailSendOutcome[] {
  const taken = finished;
  finished = [];
  return taken;
}

/** Signed out: nothing of one person's sends is shown to whoever signs in next. */
export function forgetOutgoing() {
  signedIn += 1;
  sending = [];
  finished = [];
  changed();
}
