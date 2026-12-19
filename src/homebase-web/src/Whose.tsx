import { initialOf, personHue } from "./chatApi";
import type { Owner } from "./notesApi";

/** Somebody's first letter, in the color they have wherever they're shown. */
export function Face({ person, small = false }: { person: Owner; small?: boolean }) {
  return (
    <span className={`chat-avatar h${personHue(person.id)}${small ? " small" : ""}`} aria-hidden="true">
      {initialOf(person.name)}
    </span>
  );
}

/** Whose something shared is. */
export function Whose({ owner, className = "" }: { owner: Owner; className?: string }) {
  return (
    <span className={`whose ${className}`.trim()}>
      <Face person={owner} small />
      <span>{owner.name}</span>
    </span>
  );
}

/** Something that's been shared since it was last looked at. */
export const NewMark = () => <span className="new-mark" role="img" aria-label="New" />;
