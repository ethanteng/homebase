import { api } from "./api";
import type { MailOutgoing } from "./MailCompose";

/** How a send in the background ended: who it went to, or why it didn't go. */
export type MailSendOutcome = { draft: string; recipients: string[] } | { draft: string; failure: unknown };

// Sends kept apart from the Mail screen, which goes whenever somebody moves to Files or Chat and comes back new:
// the drafts on their way, and how each send ended, wait here for whichever Mail screen is open, for as long as
// this page is. Signing out forgets them, and anything still on its way then is let go of when it answers.
let signedIn = 0;
let sending: readonly string[] = [];
let finished: MailSendOutcome[] = [];
const listeners = new Set<() => void>();

function changed() {
  for (const listener of listeners) listener();
}

/** Sends a message kept as a draft, whatever happens to the screen that asked. */
export function sendInBackground(message: MailOutgoing) {
  const asked = signedIn;
  sending = [...sending, message.draft];
  changed();
  void api<{ recipients: string[] }>("/mail/send", { method: "POST", body: JSON.stringify(message) })
    .then(
      (sent): MailSendOutcome => ({ draft: message.draft, recipients: sent.recipients }),
      (failure: unknown): MailSendOutcome => ({ draft: message.draft, failure }),
    )
    .then((outcome) => {
      if (asked !== signedIn) return;
      sending = sending.filter((each) => each !== message.draft);
      finished = [...finished, outcome];
      changed();
    });
}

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
