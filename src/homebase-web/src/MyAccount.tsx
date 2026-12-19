import { useState } from "react";
import type { User } from "./api";
import AccountPanel from "./AccountPanel";
import { AppDetail, AppList, ConnectApp, useApps } from "./ConnectedApps";

/**
 * Somebody's own account: the apps they've let read their mail (docs/connected-apps.md), and their password. The apps
 * are there once an administrator lets people connect them, for whoever has mail to read.
 */
export default function MyAccount({
  me,
  onOpenAccess,
  onSignedOut,
}: {
  me: User;
  /** For an administrator: Settings, where Access from anywhere is turned on. */
  onOpenAccess?: () => void;
  onSignedOut: () => void;
}) {
  const [open, setOpen] = useState<string | null>(null);
  const [connecting, setConnecting] = useState(false);
  // Read again on the way back from an app, and once the steps to connect one are closed: it may be connected by then.
  const [round, setRound] = useState(0);
  const apps = useApps(round, onSignedOut);

  if (open)
    return (
      <AppDetail
        id={open}
        onBack={() => {
          setOpen(null);
          setRound((value) => value + 1);
        }}
        onSignedOut={onSignedOut}
      />
    );

  return (
    <div className="account-page">
      <div className="page-heading">
        <h1>My account</h1>
      </div>
      {apps?.on && (apps.mail || apps.apps.length > 0) && (
        <AppList apps={apps.apps} onOpen={setOpen} onConnect={() => setConnecting(true)} />
      )}
      <section className="account-section" aria-labelledby="password-title">
        <h2 id="password-title">Password</h2>
        <AccountPanel me={me} />
      </section>
      {connecting && apps && (
        <ConnectApp
          address={apps.address}
          reachable={apps.reachable}
          onOpenAccess={onOpenAccess}
          onClose={() => {
            setConnecting(false);
            setRound((value) => value + 1);
          }}
        />
      )}
    </div>
  );
}
