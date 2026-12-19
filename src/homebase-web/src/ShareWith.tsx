import { useCallback, useEffect, useState } from "react";
import { ChevronDown, Link2, RefreshCw } from "lucide-react";
import { api } from "./api";
import type { ShareAccess, ShareLink, ShareList } from "./api";
import { listPeople, shareWith } from "./notesApi";
import type { PersonShare } from "./notesApi";
import { ACCESS_NAMES, LinkField, ReachNote } from "./LinkParts";
import { listFilePeople, shareFilesWith } from "./sharedFiles";
import Sheet from "./Sheet";
import { Face } from "./Whose";

/** A note, a notebook or a to-do list that's being shared; or files and folders, one or several together. */
export type Shareable =
  | { kind: "note" | "notebook" | "list"; path: string; name: string; peopleSupported: boolean }
  | { kind: "files"; entries: { path: string; name: string }[] };

/** Somebody here, with what they can do with what's being shared. */
interface Person {
  id: string;
  name: string;
  access: ShareAccess | null;
  /** Whether that isn't the same for all of it, when there are several. */
  mixed: boolean;
  /** What they can do with it because what it's in is shared with them. */
  above: ShareAccess | null;
}

const ofNote = ({ notebook, ...person }: PersonShare): Person => ({ ...person, mixed: false, above: notebook });
const ofFiles = ({ folder, ...person }: Awaited<ReturnType<typeof listFilePeople>>[number]): Person => ({ ...person, above: folder });

/** Who can do what with it now. Nobody's listed by a host that's too old for people here to share with each other. */
const read = async (what: Shareable, signal: AbortSignal): Promise<Person[]> =>
  what.kind === "files" ? (await listFilePeople(pathsOf(what), signal)).map(ofFiles)
    : what.peopleSupported ? (await listPeople(what.path, signal)).map(ofNote)
    : [];
const share = async (what: Shareable, person: string, access: ShareAccess | null): Promise<Person[]> =>
  what.kind === "files" ? (await shareFilesWith(pathsOf(what), person, access)).map(ofFiles)
    : (await shareWith(what.path, person, access)).map(ofNote);
const pathsOf = (what: Shareable) => (what.kind === "files" ? what.entries.map((entry) => entry.path) : [what.path]);

/** Whether a link shares exactly these, in whatever order. */
function sharesExactly(link: ShareLink, paths: string[]) {
  const shared = new Set(link.items.map((item) => item.path));
  return shared.size === paths.length && paths.every((path) => shared.has(path));
}

/** What a choice of level is for none at all, and for not being the same for everything. */
const NONE = "";
const MIXED = "mixed";

/** What somebody can do, or that they can't: a menu, since there's one of these for everybody here. */
function Level({
  label,
  access,
  mixed = false,
  none,
  levels,
  disabled,
  onChange,
}: {
  label: string;
  access: ShareAccess | null;
  mixed?: boolean;
  none: string;
  levels: ShareAccess[];
  disabled: boolean;
  onChange: (access: ShareAccess | null) => void;
}) {
  return (
    <span className={`share-level${access ? "" : " none"}`}>
      <select
        aria-label={label}
        value={mixed ? MIXED : (access ?? NONE)}
        disabled={disabled}
        onChange={(event) => onChange(event.target.value === NONE ? null : (event.target.value as ShareAccess))}
      >
        <option value={NONE}>{none}</option>
        {mixed && (
          <option value={MIXED} disabled>
            Mixed
          </option>
        )}
        {/* One it has that isn't offered any more is still what it has. */}
        {(["view", "comment", "edit"] as const).filter((level) => levels.includes(level) || level === access).map((level) => (
          <option key={level} value={level}>
            {ACCESS_NAMES[level]}
          </option>
        ))}
      </select>
      <ChevronDown size={16} aria-hidden="true" />
    </span>
  );
}

/**
 * Sharing a note, a notebook or a to-do list (docs/notes.md, Sharing with people), or files and folders (docs/technical.md,
 * Sharing with people here): everybody here, each with what they can do with it, and under them whoever has a link to it.
 * Each choice is made as it's chosen.
 */
export default function ShareWith({
  what,
  isAdmin,
  onClose,
  onChanged,
  onShowLinks,
  onOpenSettings,
}: {
  what: Shareable;
  isAdmin: boolean;
  onClose: () => void;
  /** After what anybody can do with it changed. */
  onChanged: () => void;
  onShowLinks: () => void;
  onOpenSettings?: () => void;
}) {
  const paths = pathsOf(what);
  const [people, setPeople] = useState<Person[] | null>(null);
  const [links, setLinks] = useState<ShareList | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState("");
  const failed = useCallback((failure: unknown) => setError(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change."), []);

  useEffect(() => {
    const controller = new AbortController();
    Promise.all([read(what, controller.signal), api<ShareList>("/shares", { signal: controller.signal })])
      .then(([everybody, shares]) => {
        if (controller.signal.aborted) return;
        setPeople(everybody);
        setLinks(shares);
      })
      .catch((failure: unknown) => !controller.signal.aborted && failed(failure));
    return () => controller.abort();
  }, [what, failed]);

  const link = links?.links.find((one) => sharesExactly(one, paths)) ?? null;
  // Shared already, but together with other things or on their own, in another link.
  const elsewhere = links?.links.filter((one) => one !== link && one.items.some((item) => paths.includes(item.path))).length ?? 0;
  // A link to a whole app's folder would have all of its notebooks in it, and not only the notes that are in none.
  const linkable = what.kind !== "notebook" || what.path.includes("/");
  // A to-do list has nowhere to comment on it.
  const levels: ShareAccess[] = what.kind === "list" ? ["view", "edit"] : ["view", "comment", "edit"];
  const title = what.kind !== "files" ? `“${what.name}”` : what.entries.length === 1 ? `“${what.entries[0].name}”` : `${what.entries.length} items`;

  async function change(whose: string, work: () => Promise<void>) {
    setBusy(whose);
    setError("");
    try {
      await work();
      onChanged();
    } catch (failure) {
      failed(failure);
    } finally {
      setBusy(null);
    }
  }
  const give = (person: Person, access: ShareAccess | null) =>
    change(person.id, async () => setPeople(await share(what, person.id, access)));
  const giveLink = (access: ShareAccess | null) =>
    change("link", async () => {
      if (access === null) await api(`/shares/${encodeURIComponent(link!.id)}`, { method: "DELETE" });
      else if (link) await api<ShareLink>(`/shares/${encodeURIComponent(link.id)}`, { method: "PATCH", body: JSON.stringify({ access }) });
      else await api<ShareLink>("/shares", { method: "POST", body: JSON.stringify({ paths, access }) });
      setLinks(await api<ShareList>("/shares"));
    });

  return (
    <Sheet title={`Share ${title}`} onClose={onClose}>
      <div className="edit-body share-with">
        {people === null || links === null ? (
          !error && (
            <div className="folder-list-note" role="status">
              <RefreshCw className="spin" size={15} />
              Opening…
            </div>
          )
        ) : (
          <>
            {people.length > 0 && (
              <ul className="share-people">
                {people.map((person) => (
                  <li key={person.id}>
                    <Face person={person} />
                    <span className="share-who">
                      {person.name}
                      {person.above && (
                        <span className="muted">
                          {ACCESS_NAMES[person.above]} of its {what.kind === "files" ? "folder" : "notebook"}
                        </span>
                      )}
                    </span>
                    <Level
                      label={`What ${person.name} can do`}
                      access={person.access}
                      mixed={person.mixed}
                      none="Not shared"
                      levels={levels}
                      disabled={busy !== null}
                      onChange={(access) => void give(person, access)}
                    />
                  </li>
                ))}
              </ul>
            )}
            {linkable && (
              <div className="share-link">
                <div>
                  <span className="chat-avatar share-link-face" aria-hidden="true">
                    <Link2 size={18} />
                  </span>
                  <span className="share-who">Anyone with the link</span>
                  <Level
                    label="What anyone with the link can do"
                    access={link?.access ?? null}
                    none="Off"
                    levels={["view", "comment", "edit"]}
                    disabled={busy !== null}
                    onChange={(access) => void giveLink(access)}
                  />
                </div>
                {link &&
                  (link.url ? (
                    <LinkField url={link.url} label="Link" />
                  ) : (
                    <p className="field-help">Uncloud can’t show this link again. Turn it off, then on again for a new one.</p>
                  ))}
                {elsewhere > 0 && (
                  <p className="field-help">
                    Also in {elsewhere === 1 ? "another link" : `${elsewhere} other links`}.{" "}
                    <button type="button" className="link-button" onClick={onShowLinks}>
                      See all shared links
                    </button>
                  </p>
                )}
                {link && !links.reachable && <ReachNote isAdmin={isAdmin} onOpenSettings={onOpenSettings} />}
              </div>
            )}
          </>
        )}
      </div>
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="edit-actions">
        <button type="button" className="button primary" onClick={onClose}>
          Done
        </button>
      </div>
    </Sheet>
  );
}
