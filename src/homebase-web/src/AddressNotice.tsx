import { ExternalLink, TriangleAlert } from "lucide-react";
import { api, type RemoteAccessState } from "./api";
import { MINUTE, useRead } from "./homeRead";

/** How long before the address stops that it's said. */
const AHEAD = 14 * 24 * 60 * 60 * 1000;
/** Where key expiry is turned off for a computer. */
const MACHINES = "https://login.tailscale.com/admin/machines";

/**
 * Over every page, for whoever looks after this Uncloud: its address is about to stop working, or has stopped, because
 * Tailscale wants it approved again. Once it has stopped only the host itself can open Uncloud to read this, so it's
 * said two weeks ahead too, while it can be read from anywhere. It goes by itself once it's put right.
 */
export function AddressNotice({ inAccessSettings, onSignedOut }: { inAccessSettings: boolean; onSignedOut: () => void }) {
  const { answer: remote } = useRead(
    (signal) => api<RemoteAccessState>("/remote-access", {
      signal: AbortSignal.any([signal, AbortSignal.timeout(15_000)]),
    }),
    null,
    MINUTE,
    onSignedOut,
  );

  if (!remote) return null;

  // Access from anywhere already has this button.
  if (remote.status === "needs_sign_in" && remote.signInUrl)
    return inAccessSettings ? null : (
      <Notice
        title="Your Uncloud address needs approval."
        detail="Approve this Uncloud in Tailscale to turn it on."
        href={remote.signInUrl}
        action="Approve in Tailscale"
      />
    );

  const until = remote.status === "on" && remote.approvedUntil ? new Date(remote.approvedUntil) : null;
  if (!until) return null;
  const remaining = until.getTime() - Date.now();
  if (!Number.isFinite(remaining) || remaining <= 0 || remaining > AHEAD) return null;
  return (
    <Notice
      title={`Your Uncloud address stops working on ${until.toLocaleDateString("en-US", { month: "long", day: "numeric" })}.`}
      detail="To keep it, open the … menu beside this Uncloud in Tailscale and choose Disable key expiry."
      href={MACHINES}
      action="Open Tailscale"
    />
  );
}

function Notice({ title, detail, href, action }: { title: string; detail: string; href: string; action: string }) {
  return (
    <div className="address-notice" role="alert">
      <TriangleAlert size={20} aria-hidden="true" />
      <p>
        <strong>{title}</strong> {detail}
      </p>
      <a className="button primary" href={href} target="_blank" rel="noreferrer">
        <ExternalLink size={15} />
        {action}
      </a>
    </div>
  );
}
