import type { AppDiff, DiffLine } from "./appsApi";

/** What's different in a note, a line at a time: what was there and what is, as an app changed it. */
export default function ChangedLines({ diff }: { diff: AppDiff }) {
  return (
    <div className="app-diff">
      {diff.lines.map((line, index) => (
        <p key={index}>
          {line.box !== undefined && <Box line={line} />}
          {line.words.map(({ text, op }, at) => {
            const said = text.replace(/\ufffc/g, "(picture)");
            return op === "+" ? <ins key={at}>{said}</ins> : op === "-" ? <del key={at}>{said}</del> : line.marked ? <ins key={at}>{said}</ins> : <span key={at}>{said}</span>;
          })}
          {line.details?.map(({ text, op }, at) => (
            <span key={at} style={{ display: "block", whiteSpace: "pre-wrap" }}>
              {op === "+" ? <ins>{text}</ins> : <del>{text}</del>}
            </span>
          ))}
        </p>
      ))}
      {diff.more ? <p className="app-small">and {diff.more} more</p> : null}
    </div>
  );
}

const Box = ({ line }: { line: DiffLine }) => (
  <span role="img" aria-label={line.box ? "Done: " : "To do: "}>
    {line.box ? "☑ " : "☐ "}
  </span>
);
