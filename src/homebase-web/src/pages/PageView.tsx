import { useEffect, useRef, useState } from "react";
import { ArrowLeft } from "lucide-react";
import { PageEditor, useSitting } from "./PageEditor";
import type { Annotations } from "./PageEditor";
import { openPage } from "./sitting";
import type { PageHost, Sitting } from "./sitting";

export { readPage } from "./read";
export type { Annotations } from "./PageEditor";
export type { PageHost } from "./sitting";

/**
 * A web page shown as a page in the app, and changed there when it's yours and Uncloud brought it in,
 * or a link's that lets people edit. Only what the page schema has is ever on the screen. Links to
 * other pages open here, in turn.
 */
export function PageView({
  path,
  host,
  download,
  onDirty,
  onPage,
  annotations,
}: {
  path: string;
  host: PageHost;
  /** Where to download the page from when it can't be shown, or null when it can't be. */
  download: string | null;
  /** Told whenever there start or stop being changes that can't be saved as things are, so leaving may lose them. */
  onDirty?: (dirty: boolean) => void;
  /** Told which page is on the screen, as links lead from one to another and Back returns. */
  onPage?: (path: string) => void;
  annotations?: Annotations;
}) {
  const [trail, setTrail] = useState<string[]>([path]);
  const current = trail[trail.length - 1];
  const [sitting, setSitting] = useState<Sitting | null>(null);
  useSitting(sitting);

  const shown = useRef(onPage);
  shown.current = onPage;
  useEffect(() => shown.current?.(current), [current]);

  // Each page is opened as it's come to, and saves itself if it's left with anything to save.
  useEffect(() => {
    const opened = openPage(host, current);
    const leave = opened.attach();
    setSitting(opened);
    void opened.open();
    return leave;
  }, [host, current]);

  const dirty = !!sitting && sitting.trouble !== null && sitting.unsaved;
  const told = useRef(onDirty);
  told.current = onDirty;
  useEffect(() => told.current?.(dirty), [dirty]);

  const name = current.slice(current.lastIndexOf("/") + 1);
  const back = trail.length > 1 && (
    <>
      <button className="button secondary" onClick={() => setTrail((steps) => steps.slice(0, -1))}>
        <ArrowLeft size={16} />
        Back
      </button>
      <span className="page-bar-name">{name}</span>
    </>
  );

  if (!sitting) return null;
  if (sitting.failure !== null)
    return (
      <div className="page-view">
        {back && <div className="page-bar">{back}</div>}
        <div className="preview-unshowable">
          <strong>{name}</strong>
          <p>{sitting.failure}</p>
          <div className="empty-actions">
            <button className="button secondary" onClick={() => void sitting.open()}>
              Try again
            </button>
            {download && trail.length === 1 && (
              <a className="button primary" href={download} download>
                Download
              </a>
            )}
          </div>
        </div>
      </div>
    );
  return (
    <PageEditor
      key={current}
      sitting={sitting}
      annotations={annotations}
      onOpen={(next) => setTrail((steps) => [...steps, next])}
      lead={back || undefined}
    />
  );
}
