import { useCallback, useEffect, useState } from "react";
import { Check, LoaderCircle } from "lucide-react";
import { api } from "./api";
import type { DropboxAppSettings } from "./api";
import DropboxAppSteps, { AppKeyReassurance } from "./DropboxAppForm";
import { SettingRow, SettingsGroup } from "./Settings";

interface Props {
  /** Open straight onto the steps, when somebody came here to set Dropbox up. */
  expanded?: boolean;
}

/**
 * The Dropbox app this Uncloud offers everybody. Only a convenience: with it set, everybody here
 * connects their own Dropbox in one click from any device; without it, Uncloud's own app connects
 * them from any device too, but away from the Uncloud computer Dropbox ends on a code they copy
 * back by hand. Anybody can set up their own under My account. It shares nobody's files — each
 * person still signs in to their own Dropbox.
 */
export default function HostDropbox({ expanded = false }: Props) {
  const [dropbox, setDropbox] = useState<DropboxAppSettings | null>(null);
  const [appKey, setAppKey] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [open, setOpen] = useState(expanded);

  // Somebody sent here to set Dropbox up lands on the steps, even if they were here already.
  useEffect(() => {
    if (expanded) setOpen(true);
  }, [expanded]);

  const load = useCallback(async () => {
    try {
      const settings = await api<DropboxAppSettings>("/host/dropbox");
      setDropbox(settings);
      setAppKey(settings.appKey ?? "");
    } catch {
      // The rest of the settings are still worth showing without this.
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function save() {
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const result = await api<{ configured: boolean; disconnected: number }>("/host/dropbox", {
        method: "PUT",
        body: JSON.stringify({ appKey }),
      });
      setNotice(
        !result.configured
          ? dropbox?.relayProvides
            ? "Removed. People can still connect Dropbox from any device. Away from the Uncloud computer, they copy a code back from Dropbox."
            : "Removed. People can set up Dropbox themselves in My account."
          : result.disconnected > 0
            ? `Saved. ${result.disconnected} ${result.disconnected === 1 ? "person was" : "people were"} signed out of Dropbox and can reconnect from Add files.`
            : "Saved. Everyone can connect their Dropbox from Add files.",
      );
      setOpen(false);
      await load();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t save that.");
    } finally {
      setBusy(false);
    }
  }

  if (!dropbox) return null;

  // Uncloud brings its own Dropbox app, which connects from any device: in one step on the Uncloud
  // computer itself, and anywhere else with a code Dropbox shows at the end to copy back. Somebody's
  // own app only saves that copying, so that's what setting one up is for.
  const builtIn = dropbox.relayProvides && !dropbox.appKey && !dropbox.fromEnvironment;

  return (
    <SettingsGroup>
      <SettingRow
        id="dropbox-setup"
        label="People can connect"
        value={
          builtIn ? (
            <>
              <span className="ok">From any device</span>
              <small className="setting-sub">
                Away from the Uncloud computer, people copy a code back from Dropbox. A free Dropbox app of your own
                skips that step. It takes about 5 minutes to register.
              </small>
            </>
          ) : dropbox.configured ? (
            <>
              <span className="ok">From any device</span>
              <small className="setting-sub">
                {dropbox.fromEnvironment && !dropbox.appKey
                  ? "Using the Dropbox app set in Uncloud’s server configuration. People connect from Add files."
                  : "Using your Dropbox app. People connect from Add files."}
              </small>
            </>
          ) : (
            <>
              Not set up
              <small className="setting-sub">
                Register a free Dropbox app so people can connect their Dropbox. It takes about 5 minutes.
              </small>
            </>
          )
        }
        action={
          <button
            type="button"
            className="button secondary"
            aria-expanded={open}
            onClick={() => setOpen((value) => !value)}
          >
            {open ? "Cancel" : builtIn ? "Skip the code step" : dropbox.configured ? "Change key" : "Set up"}
          </button>
        }
      >
        {notice && (
          <p className="library-note" role="status">
            {notice}
          </p>
        )}
        {open && (
          <>
            <h3 className="setting-detail-title">Register a Dropbox app</h3>
            <DropboxAppSteps redirectUri={dropbox.redirectUri} scopes={dropbox.scopes} idPrefix="host-dropbox" />
            <label htmlFor="dropbox-app-key">App key</label>
            <input
              id="dropbox-app-key"
              className="path-input"
              value={appKey}
              onChange={(event) => setAppKey(event.target.value)}
              placeholder="Paste the app key here"
              autoComplete="off"
              spellCheck={false}
              disabled={busy}
              aria-describedby="app-key-help"
            />
            <p id="app-key-help" className="field-help">
              <AppKeyReassurance /> Changing the key signs out everyone who connected with the old one.
            </p>
            {dropbox.fromEnvironment && (
              <p className="field-help">A key is set in Uncloud’s server configuration. Saving one here replaces it.</p>
            )}
            {error && (
              <p className="error-message" role="alert">
                {error}
              </p>
            )}
            <button
              type="button"
              className="button primary"
              onClick={() => void save()}
              disabled={busy || appKey.trim() === (dropbox.appKey ?? "")}
            >
              {busy ? <LoaderCircle size={16} className="spin" /> : <Check size={16} />}
              {appKey.trim() === "" && dropbox.appKey ? "Remove key" : "Save app key"}
            </button>
          </>
        )}
      </SettingRow>
    </SettingsGroup>
  );
}
