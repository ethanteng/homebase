import { Download, FileText } from "lucide-react";
import { formatSize } from "../api";
import type { Attached } from "./files";

/** Everything attached to a page, at the foot of it: each opened by pressing it, or downloaded. */
export function AttachedFiles({
  files,
  sizes,
  onOpen,
  download,
}: {
  files: Attached[];
  /** How large each is, by what the page calls it, where that's known. */
  sizes: ReadonlyMap<string, number>;
  onOpen: (href: string) => void;
  /** Where one's downloaded from, or null when it can't be. */
  download: (href: string) => string | null;
}) {
  return (
    <ul className="page-files" aria-label="Attached files">
      {files.map(({ href, name }) => {
        const from = download(href);
        const size = sizes.get(href);
        return (
          <li key={href}>
            <button type="button" title={name} onClick={() => onOpen(href)}>
              <FileText size={22} strokeWidth={1.8} aria-hidden="true" />
              <span>
                <strong>{name}</strong>
                {size !== undefined && <small>{formatSize(size)}</small>}
              </span>
            </button>
            {from && (
              <a className="icon-button" href={from} download aria-label={`Download ${name}`} title="Download">
                <Download size={17} />
              </a>
            )}
          </li>
        );
      })}
    </ul>
  );
}
