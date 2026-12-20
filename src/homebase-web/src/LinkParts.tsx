import { useEffect, useState } from "react";
import { Check, Copy, Globe } from "lucide-react";
import { nameTogether } from "./api";
import type { ShareAccess, ShareLink } from "./api";

/** Puts a link on the clipboard, saying whether the browser let it. */
export async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

/** What a link shares, the way somebody would say it: “Photos”, or “Photos, notes.txt and 3 more”. */
export function describeLink(link: ShareLink) {
  const names = link.items.map((item) => item.name);
  return names.length === 1 ? `“${names[0]}”` : nameTogether(names.map((name) => `“${name}”`));
}

/** Several things by name, the way somebody would say them: “Boiler”, “Quote.pdf” and 3 more. */
export const quoted = (things: { name: string }[]) => nameTogether(things.map(({ name }) => `“${name}”`));

/** What each level is called, the way Shared links and the link's own page say it. */
export const ACCESS_NAMES: Record<ShareAccess, string> = {
  view: "Viewer",
  comment: "Commenter",
  edit: "Editor",
};

/** What a level lets people do, as a sentence ends: “Anyone with this link can …”. */
export function accessSaid(access: ShareAccess, it: string) {
  return access === "edit"
    ? `look at, comment on, edit and download ${it}`
    : access === "comment"
      ? `look at and comment on ${it}`
      : `look at ${it}`;
}

/** Said wherever a link is handed out while nobody away from this computer could open it. */
export function ReachNote({ isAdmin, onOpenSettings }: { isAdmin: boolean; onOpenSettings?: () => void }) {
  return (
    <div className="reach-note share-reach">
      <Globe size={18} />
      <p>
        Nobody else can open links yet, because <strong>Access from anywhere</strong> is off.{" "}
        {isAdmin ? (
          onOpenSettings ? (
            <button className="link-button" onClick={onOpenSettings}>
              Turn it on in Settings
            </button>
          ) : (
            "Turn it on in Settings."
          )
        ) : (
          "Ask whoever looks after this Uncloud to turn it on."
        )}
      </p>
    </div>
  );
}

/** A link's address, ready to copy. */
export function LinkField({ url, label }: { url: string; label: string }) {
  const [copied, setCopied] = useState(false);
  const [field, setField] = useState<HTMLInputElement | null>(null);
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), 2500);
    return () => window.clearTimeout(timer);
  }, [copied]);
  return (
    <div className="share-link-row">
      <input
        ref={setField}
        className="path-input share-link-field"
        aria-label={label}
        value={url}
        readOnly
        onFocus={(event) => event.currentTarget.select()}
      />
      <button
        className="button primary"
        onClick={async () => {
          if (await copyText(url)) setCopied(true);
          // A browser that won't let a page near the clipboard still lets somebody copy it themselves.
          else field?.select();
        }}
      >
        {copied ? <Check size={16} /> : <Copy size={16} />}
        {copied ? "Copied" : "Copy link"}
      </button>
    </div>
  );
}
