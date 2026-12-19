import { useCallback, useEffect, useState } from "react";
import { CornerUpLeft, LoaderCircle, TriangleAlert } from "lucide-react";
import { api, SignedOutError } from "./api";
import type { Session, User } from "./api";
import type { AppAsk, AppFiles, AppNotes } from "./appsApi";
import { AppUse, FILES, LeftOut, Levels, NOTES } from "./AppUses";
import { AccountDot, AccountName, AppMark } from "./ConnectedApps";
import { SignedInAs } from "./PairApproval";
import PublicFrame from "./PublicFrame";
import SignIn from "./SignIn";

const words = (failure: unknown) => (failure instanceof Error ? failure.message : "Uncloud didn’t respond. Try again.");

const goTo = (to: string) => window.location.assign(to);

/**
 * An app asking to be let in, at /connect, where the app sent somebody's browser (docs/connected-apps.md, Connecting).
 * It's this question and nothing else: who's asking, what it can use, yes or no. They sign in first if this
 * browser isn't, and go back to the app with the answer.
 */
export default function ConnectPage({ leave = goTo }: { leave?: (to: string) => void }) {
  const [session, setSession] = useState<Session | null>(null);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<Session>("/session", { signal: controller.signal })
      .then(setSession)
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) setProblem(words(failure));
      });
    return () => controller.abort();
  }, []);

  const signedOut = useCallback(() => setSession((current) => (current ? { ...current, user: null } : current)), []);

  return (
    <PublicFrame>
      {problem ? (
        <Refused why={problem} />
      ) : !session ? (
        <p className="file-loading" role="status">
          <LoaderCircle className="spin" size={24} />
          Opening Uncloud…
        </p>
      ) : session.user ? (
        <Question
          key={session.user.id}
          me={session.user}
          leave={leave}
          onSignOut={() => {
            void api("/session", { method: "DELETE" }).catch(() => {
              // Whether or not the host heard, this browser asks who it is again.
            });
            signedOut();
          }}
          onSignedOut={signedOut}
        />
      ) : (
        <SignIn
          session={session}
          onSignedIn={(user) => setSession({ ...session, setupNeeded: false, user })}
          purpose={{
            title: "Sign in to connect an app",
            lead: "An app wants to use something of yours here. Sign in, then choose what.",
          }}
        />
      )}
    </PublicFrame>
  );
}

/** Why there's no question to answer. The app hears nothing: whoever is asking didn't say who they are. */
function Refused({ why }: { why: string }) {
  return (
    <div className="wizard">
      <section className="wizard-card">
        <span className="pair-icon" aria-hidden="true">
          <TriangleAlert size={28} />
        </span>
        <div className="wizard-title">
          <h1>This app can’t be connected</h1>
          <p role="alert">{why}</p>
        </div>
        <div className="pair-actions">
          <a className="button secondary" href="/">
            Open Uncloud
          </a>
        </div>
      </section>
    </div>
  );
}

function Question({
  me,
  leave,
  onSignOut,
  onSignedOut,
}: {
  me: User;
  leave: (to: string) => void;
  onSignOut: () => void;
  onSignedOut: () => void;
}) {
  const [ask, setAsk] = useState<Extract<AppAsk, { name: string }> | null>(null);
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const [notes, setNotes] = useState<AppNotes>("none");
  const [files, setFiles] = useState<AppFiles>("none");
  const [leftOut, setLeftOut] = useState<readonly string[]>([]);
  const [busy, setBusy] = useState(false);
  const [answered, setAnswered] = useState<"yes" | "no" | null>(null);
  const [refused, setRefused] = useState("");
  const [problem, setProblem] = useState("");
  // Exactly what the app asked, which the host checks again when it's answered.
  const query = window.location.search;

  useEffect(() => {
    const controller = new AbortController();
    api<AppAsk>(`/apps/ask${query}`, { signal: controller.signal })
      .then((found) => {
        if (controller.signal.aborted) return;
        if ("back" in found) return leave(found.back);
        setAsk(found);
        setChosen(new Set(found.accounts.filter((account) => account.on).map((account) => account.id)));
        setNotes(found.notes ?? "none");
        setFiles(found.files ?? "none");
        setLeftOut(found.leftOut ?? []);
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setRefused(words(failure));
      });
    return () => controller.abort();
  }, [query, leave, onSignedOut]);

  async function answer(allow: boolean) {
    setBusy(true);
    setProblem("");
    try {
      const { back } = await api<{ back: string }>(`/apps/ask${query}`, {
        method: "POST",
        body: JSON.stringify(allow ? {
          allow, accounts: [...chosen],
          ...(ask?.notes !== undefined && ask.files !== undefined ? { notes, files, leftOut } : {}),
        } : { allow }),
      });
      setAnswered(allow ? "yes" : "no");
      leave(back);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(words(failure));
      setBusy(false);
    }
  }

  function turn(id: string) {
    setChosen((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }

  if (refused) return <Refused why={refused} />;
  if (!ask)
    return (
      <p className="file-loading" role="status">
        <LoaderCircle className="spin" size={24} />
        Finding out who’s asking…
      </p>
    );

  if (answered)
    return (
      <div className="wizard">
        <section className="wizard-card" aria-live="polite">
          <span className={`pair-icon${answered === "yes" ? " done" : ""}`} aria-hidden="true">
            <CornerUpLeft size={28} />
          </span>
          <div className="wizard-title">
            <h1>{answered === "yes" ? `${ask.name} is connected` : `${ask.name} wasn’t connected`}</h1>
            <p>Taking you back…</p>
          </div>
        </section>
      </div>
    );

  const nothing = chosen.size === 0 && notes === "none" && files === "none";
  return (
    <div className="wizard">
      <section className="wizard-card connect-ask">
        <AppMark name={ask.name} host={ask.host} large />
        <div className="wizard-title">
          <h1>What can {ask.name} use?</h1>
          <p>
            {ask.onThisComputer ? (
              <>
                Asked by <strong>an app on this computer</strong>. Only allow it if you’re connecting one now.
              </>
            ) : (
              <>
                Asked by <strong>{ask.host}</strong>.
              </>
            )}
          </p>
          <SignedInAs me={me} onSignOut={onSignOut} disabled={busy} />
        </div>
        {ask.accounts.length > 0 && (
          <fieldset className="connect-accounts">
            <legend>Mail</legend>
            <div className="settings-card app-list">
              {ask.accounts.map((account) => (
                <label key={account.id} className="app-row">
                  <input type="checkbox" checked={chosen.has(account.id)} onChange={() => turn(account.id)} disabled={busy} />
                  <AccountName account={account} />
                  <AccountDot account={account} />
                </label>
              ))}
            </div>
          </fieldset>
        )}
        {ask.notes !== undefined && ask.files !== undefined && (
          <fieldset className="connect-accounts">
            <legend>Notes and files</legend>
            <div className="settings-card app-list">
              <AppUse
                choose={
                  <label className="app-choose">
                    <input type="checkbox" checked={notes !== "none"} onChange={() => setNotes(notes === "none" ? "read" : "none")} disabled={busy} />
                    <strong>Notes</strong>
                  </label>
                }
                levels={notes !== "none" && <Levels label="What it can do with notes" levels={NOTES} level={notes} onChange={setNotes} disabled={busy} />}
              />
              <AppUse
                choose={
                  <label className="app-choose">
                    <input type="checkbox" checked={files !== "none"} onChange={() => setFiles(files === "none" ? "names" : "none")} disabled={busy} />
                    <strong>Files</strong>
                  </label>
                }
                levels={files !== "none" && <Levels label="What it can search in files" levels={FILES} level={files} onChange={setFiles} disabled={busy} />}
                under={
                  files !== "none" && (
                    <LeftOut
                      folders={leftOut}
                      onChange={(folder, out) => setLeftOut((now) => (out ? [...now.filter((one) => one !== folder), folder] : now.filter((one) => one !== folder)))}
                      disabled={busy}
                    />
                  )
                }
              />
            </div>
          </fieldset>
        )}
        <p>
          {ask.accounts.length > 0 && "It can’t send, move or delete mail. "}
          {notes === "change" && "Notes it changes or deletes can be put back for 30 days. "}
          {(ask.accounts.length > 0 || notes === "change") && <br />}
          What it finds and reads leaves your Uncloud and goes to {ask.host}.
        </p>
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="pair-actions">
          <button type="button" className="button primary" onClick={() => void answer(true)} disabled={busy || nothing}>
            Allow
          </button>
          <button type="button" className="button secondary" onClick={() => void answer(false)} disabled={busy}>
            Don’t allow
          </button>
        </div>
      </section>
    </div>
  );
}
