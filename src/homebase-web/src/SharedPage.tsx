import { useCallback, useEffect, useMemo, useState } from "react";
import type { ReactNode } from "react";
import {
  ArrowDownToLine,
  ChevronRight,
  Eye,
  FolderOpen,
  Link2Off,
  LoaderCircle,
  MessageSquare,
  Moon,
  Pencil,
  RefreshCw,
  Sun,
} from "lucide-react";
import { api, formatSize, sharedPath, sharedUrl } from "./api";
import type { SharedLinkInfo, SharedListing } from "./api";
import { Commented } from "./CommentsPanel";
import { sharedComments } from "./comments";
import Credit from "./Credit";
import { useFolderSizes } from "./folderSizes";
import { PlaceContext, takePlace } from "./Later";
import { EntryIcon, Preview, Viewer } from "./Preview";
import { sharedPages } from "./pages/hosts";
import PageDrafts from "./pages/PageDrafts";
import { useTheme } from "./theme";

interface Props {
  /** What the link's address ends in, which is the whole of what lets this page in. */
  token: string;
}

/** Where in what was shared the page is, kept in the address so back and forward work. */
function readPath() {
  try {
    return decodeURIComponent(window.location.hash.slice(1));
  } catch {
    return "";
  }
}

const dateFormat = new Intl.DateTimeFormat(undefined, {
  year: "numeric",
  month: "short",
  day: "numeric",
});

/** The logo and the theme switch. Nothing here leads into Uncloud: whoever has a link may have no account. */
function SharedHeader() {
  const { theme, toggle } = useTheme();
  const label = theme === "dark" ? "Switch to light theme" : "Switch to dark theme";
  return (
    <header className="app-header">
      <span className="brand">
        <img className="brand-mark" src="/uncloud.png" width="36" height="36" alt="" />
        <span className="brand-text">
          <span className="brand-name">uncloud</span>
        </span>
      </span>
      <div className="header-actions">
        <button className="round-button" onClick={toggle} aria-label={label} title={label}>
          {theme === "dark" ? <Sun size={20} /> : <Moon size={20} />}
        </button>
      </div>
    </header>
  );
}

function Frame({ children, host }: { children: ReactNode; host: string }) {
  return (
    <div className="app-shell shared-shell">
      <SharedHeader />
      <main>
        <div className="main-content">
          <PageDrafts host={host} account={null} />
          {children}
        </div>
      </main>
      <Credit>Shared from</Credit>
    </div>
  );
}

/**
 * What a shared link leads to, for anybody who has it, signed in or not: a file, a folder to look
 * through, or several things somebody picked together. Pictures, video, sound, PDFs, text and pages
 * are shown here. What else people can do is what whoever shared it chose: comment on the files,
 * or, as editors, comment, change pages and download, a folder as a zip.
 */
export default function SharedPage({ token }: Props) {
  const [info, setInfo] = useState<SharedLinkInfo | null>(null);
  const [failure, setFailure] = useState("");
  const [path, setPath] = useState(readPath);
  const pages = useMemo(() => sharedPages(token, info?.access ?? "view"), [token, info?.access]);
  const comments = useMemo(() => (info && info.access !== "view" ? sharedComments(token) : undefined), [token, info]);
  const canDownload = info?.access === "edit";
  // The page on the screen, once a link in the one that's shared has led to another that goes with it.
  const [shown, setShown] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    api<SharedLinkInfo>(`/shared/${encodeURIComponent(token)}`, { signal: controller.signal })
      .then(setInfo)
      .catch((error: unknown) => {
        if (!controller.signal.aborted)
          setFailure(error instanceof Error ? error.message : "Uncloud didn’t respond.");
      });
    return () => controller.abort();
  }, [token]);

  useEffect(() => {
    const onHash = () => setPath(readPath());
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  const only = info?.items.length === 1 ? info.items[0] : null;
  // A folder the address is in that isn't in the one thing that's shared, but that the page there links to and leads on to.
  const beyond = only && path && path !== only.path && !path.startsWith(`${only.path}/`) ? path.split("/")[0] : null;
  const title = beyond ?? (only ? only.name : info ? `${info.items.length} items` : "");
  useEffect(() => {
    if (title) document.title = `${title} · Uncloud`;
  }, [title]);

  const navigate = useCallback((next: string) => {
    window.location.hash = encodeURIComponent(next);
    setPath(next);
    window.scrollTo({ top: 0 });
  }, []);

  if (failure)
    return (
      <Frame host={pages.id}>
        <div className="empty-state connection-error" role="alert">
          <Link2Off size={36} />
          <h1>This link doesn’t work</h1>
          <p>{failure}</p>
          <p className="muted">Ask whoever sent it for a new one.</p>
        </div>
      </Frame>
    );

  if (!info)
    return (
      <Frame host={pages.id}>
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={24} />
          Opening…
        </div>
      </Frame>
    );

  if (info.items.length === 0)
    return (
      <Frame host={pages.id}>
        <div className="empty-state connection-error" role="status">
          <FolderOpen size={36} />
          <h1>Nothing here any more</h1>
          <p>What was shared by this link has been moved or deleted.</p>
        </div>
      </Frame>
    );

  const access = (
    <span className="private-chip">
      {info.access === "edit" ? <Pencil size={15} /> : info.access === "comment" ? <MessageSquare size={15} /> : <Eye size={15} />}
      {info.access === "edit" ? "You can edit" : info.access === "comment" ? "You can comment" : "View only"}
    </span>
  );
  const heading = (actions?: ReactNode) => (
    <div className="page-heading">
      <div>
        <div className="page-title">
          <h1>{title}</h1>
          {access}
        </div>
        <p>Shared by {info.sharedBy}</p>
      </div>
      {actions && <div className="heading-actions">{actions}</div>}
    </div>
  );

  // One file: it's the page.
  if (only && !only.isDirectory && !beyond)
    return (
      <Frame host={pages.id}>
        {heading(
          canDownload && (
            <a className="button primary" href={sharedUrl(token, "download", shown ?? only.path)} download>
              <ArrowDownToLine size={16} />
              Download
            </a>
          ),
        )}
        <div className={only.preview === "page" ? "shared-single shared-page" : "shared-single"}>
          {comments ? (
            <Commented host={comments} path={shown ?? only.path} page={only.preview === "page"}>
              {(annotations) => (
                <Preview
                  entry={only}
                  src={sharedUrl(token, "file", only.path)}
                  download={canDownload ? sharedUrl(token, "download", only.path) : null}
                  pages={pages}
                  onPage={setShown}
                  annotations={annotations}
                />
              )}
            </Commented>
          ) : (
            <Preview
              entry={only}
              src={sharedUrl(token, "file", only.path)}
              download={canDownload ? sharedUrl(token, "download", only.path) : null}
              pages={pages}
              onPage={setShown}
            />
          )}
        </div>
      </Frame>
    );

  // A folder, or several things: looked through like My files. A link to one folder starts in it.
  const base = beyond ?? (only ? only.path : "");
  return (
    <Frame host={pages.id}>
      <SharedFolder
        token={token}
        info={info}
        base={base}
        path={path || base}
        navigate={navigate}
        heading={heading}
      />
    </Frame>
  );
}

function SharedFolder({
  token,
  info,
  base,
  path,
  navigate,
  heading,
}: {
  token: string;
  info: SharedLinkInfo;
  /** Where the link starts: its one folder, or the list of what it shares. */
  base: string;
  path: string;
  navigate: (path: string) => void;
  heading: (actions?: ReactNode) => ReactNode;
}) {
  const [listing, setListing] = useState<SharedListing | null>(null);
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [viewing, setViewing] = useState<number | null>(null);
  // The file that was being opened when the page had to start again as a newer version of itself.
  const [returning, setReturning] = useState(takePlace);
  const pages = useMemo(() => sharedPages(token, info.access), [token, info.access]);
  const comments = useMemo(() => (info.access !== "view" ? sharedComments(token) : undefined), [token, info.access]);
  const canDownload = info.access === "edit";

  useEffect(() => {
    const controller = new AbortController();
    setListing(null);
    setError("");
    setViewing(null);
    api<SharedListing>(sharedPath(token, "files", path), { signal: controller.signal })
      .then((result) => {
        if (!controller.signal.aborted) setListing(result);
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted)
          setError(failure instanceof Error ? failure.message : "Couldn’t open this folder.");
      });
    return () => controller.abort();
  }, [token, path, refresh]);

  const sizes = useFolderSizes(
    (listing?.entries ?? []).filter((entry) => entry.isDirectory).map((entry) => entry.path),
    (folder) => sharedPath(token, "size", folder),
  );
  const entries = listing?.entries ?? [];
  const files = entries.filter((entry) => !entry.isDirectory);
  useEffect(() => {
    if (!listing || !returning) return;
    setReturning(null);
    const index = listing.entries.filter((entry) => !entry.isDirectory).findIndex((entry) => entry.path === returning.file);
    if (index >= 0 && returning.view === token) setViewing(index);
  }, [listing, returning, token]);

  // The way back up, starting from where the link starts rather than anywhere above it.
  const rootLabel = base || "Shared files";
  const below = base ? (path === base ? "" : path.slice(base.length + 1)) : path;
  const crumbs = below.split("/").filter(Boolean);

  return (
    <>
      {heading(
        canDownload && entries.length > 0 && (
          <a className="button primary" href={sharedUrl(token, "zip", path)} download>
            <ArrowDownToLine size={16} />
            {path === base ? "Download all" : "Download this folder"}
          </a>
        ),
      )}
      <div className="browser-layout">
        <section className="file-panel" aria-label="Shared files" aria-busy={!listing && !error}>
          <div className="file-toolbar">
            <nav aria-label="Folder path" className="breadcrumbs">
              <button
                aria-current={crumbs.length === 0 ? "location" : undefined}
                onClick={() => navigate(base)}
              >
                {rootLabel.split("/").at(-1)}
              </button>
              {crumbs.map((part, index) => {
                const folder = [base, ...crumbs.slice(0, index + 1)].filter(Boolean).join("/");
                return (
                  <span key={index}>
                    <ChevronRight size={14} />
                    <button
                      aria-current={index === crumbs.length - 1 ? "location" : undefined}
                      onClick={() => navigate(folder)}
                    >
                      {part}
                    </button>
                  </span>
                );
              })}
            </nav>
          </div>
          {error ? (
            <div className="empty-state" role="alert">
              <FolderOpen size={36} />
              <h2>Couldn’t open this folder</h2>
              <p>{error}</p>
              <div className="empty-actions">
                <button className="button secondary" onClick={() => setRefresh((value) => value + 1)}>
                  Try again
                </button>
                {path !== base && (
                  <button className="button secondary" onClick={() => navigate(base)}>
                    Back to the start
                  </button>
                )}
              </div>
            </div>
          ) : !listing ? (
            <div className="file-loading" role="status">
              <RefreshCw className="spin" size={23} />
              <span>Opening…</span>
            </div>
          ) : entries.length === 0 ? (
            <div className="empty-state">
              <FolderOpen size={38} />
              <h2>This folder is empty</h2>
            </div>
          ) : (
            <div className="table-scroll">
              <table className="shared-table">
                <thead>
                  <tr>
                    <th scope="col">Name</th>
                    <th scope="col">Date modified</th>
                    <th scope="col">Size</th>
                    <th scope="col">
                      <span className="sr-only">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {entries.map((entry) => (
                    <tr key={entry.path}>
                      <td>
                        <button
                          className="file-name"
                          aria-label={entry.isDirectory ? `Open ${entry.name}` : `View ${entry.name}`}
                          onClick={() =>
                            entry.isDirectory ? navigate(entry.path) : setViewing(files.indexOf(entry))
                          }
                        >
                          <span className={`file-icon ${entry.isDirectory ? "directory" : ""}`}>
                            <EntryIcon entry={entry} />
                          </span>
                          <span>{entry.name}</span>
                        </button>
                      </td>
                      <td className="date-cell">{dateFormat.format(new Date(entry.modifiedAt))}</td>
                      <td className="size-cell">
                        {entry.isDirectory && sizes[entry.path] === undefined ? (
                          <span className="measuring" title="Measuring…">
                            …
                          </span>
                        ) : (
                          formatSize(entry.isDirectory ? (sizes[entry.path]?.bytes ?? null) : entry.size)
                        )}
                      </td>
                      <td className="action-cell">
                        {entry.isDirectory ? (
                          <button
                            className="icon-button"
                            aria-label={`Browse ${entry.name}`}
                            onClick={() => navigate(entry.path)}
                          >
                            <ChevronRight size={17} />
                          </button>
                        ) : (
                          canDownload && (
                            <a
                              className="icon-button"
                              href={sharedUrl(token, "download", entry.path)}
                              download
                              aria-label={`Download ${entry.name}`}
                            >
                              <ArrowDownToLine size={17} />
                            </a>
                          )
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <div className="file-footer">
            <span>{listing ? `${entries.length} ${entries.length === 1 ? "item" : "items"}` : ""}</span>
            <span>
              {listing?.skippedCount
                ? `${listing.skippedCount} item${listing.skippedCount === 1 ? "" : "s"} can’t be shown here`
                : ""}
            </span>
          </div>
        </section>
      </div>
      <PlaceContext value={{ user: null, view: token }}>
        <Viewer
          files={files}
          index={viewing}
          onIndex={setViewing}
          src={(entry) => sharedUrl(token, "file", entry.path)}
          download={canDownload ? (entry) => sharedUrl(token, "download", entry.path) : null}
          pages={pages}
          comments={comments}
        />
      </PlaceContext>
    </>
  );
}
