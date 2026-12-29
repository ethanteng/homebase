import type { ReactNode } from "react";
import type { ChatPerson } from "./chatApi";

export function isCodeFence(line: string): boolean {
  return line.trimStart().startsWith("```");
}

/**
 * A message's text, with the little formatting chat allows (docs/chat.md, Messages): **bold**,
 * _italics_, `code`, blocks of code between three backticks, > quotes, addresses made into links,
 * and mentions, kept as <@id> and drawn with the person's name as it is now. Everything is made
 * into elements here; nothing anybody wrote is ever put on the page as HTML.
 */
export function ChatText({
  body,
  people,
  me,
}: {
  body: string;
  people: Readonly<Record<string, ChatPerson>>;
  me: string;
}) {
  const blocks: ReactNode[] = [];
  const lines = body.split("\n");
  let index = 0;
  while (index < lines.length) {
    const line = lines[index];
    if (isCodeFence(line)) {
      const code: string[] = [];
      const first = line.trimStart().slice(3);
      if (first) code.push(first);
      index++;
      while (index < lines.length && !isCodeFence(lines[index])) code.push(lines[index++]);
      index++;
      blocks.push(
        <pre key={blocks.length} className="chat-code">
          <code>{code.join("\n")}</code>
        </pre>,
      );
      continue;
    }
    if (/^>\s?/.test(line)) {
      const quoted: string[] = [];
      while (index < lines.length && /^>\s?/.test(lines[index])) quoted.push(lines[index++].replace(/^>\s?/, ""));
      blocks.push(
        <blockquote key={blocks.length} className="chat-quote">
          {joined(quoted, people, me)}
        </blockquote>,
      );
      continue;
    }
    const plain: string[] = [];
    while (index < lines.length && !isCodeFence(lines[index]) && !/^>\s?/.test(lines[index]))
      plain.push(lines[index++]);
    blocks.push(
      <p key={blocks.length} className="chat-paragraph">
        {joined(plain, people, me)}
      </p>,
    );
  }
  return <>{blocks}</>;
}

function joined(lines: string[], people: Readonly<Record<string, ChatPerson>>, me: string): ReactNode[] {
  return lines.flatMap((line, at) => [
    ...(at > 0 ? [<br key={`b${at}`} />] : []),
    <span key={`l${at}`}>{inline(line, people, me)}</span>,
  ]);
}

// One of: `code`, a mention, **bold**, _italics_ (not inside a word), or an address. An address
// stops before what usually ends a sentence, so "see https://example.com." links without the stop,
// and "(see https://example.com)" without the bracket. Brackets that open and close inside it are
// its own, as in https://en.wikipedia.org/wiki/Mercury_(planet).
const INLINE =
  /(`[^`\n]+`)|<@([0-9a-f]{32})>|\*\*([^*\n]+)\*\*|(?<![\p{L}\p{N}_])_([^_\n]+)_(?![\p{L}\p{N}_])|(https?:\/\/(?:[^\s<>()]|\([^\s<>()]*\))*(?:[^\s<>().,;:!?\]'"]|\([^\s<>()]*\)))/gu;

function inline(text: string, people: Readonly<Record<string, ChatPerson>>, me: string): ReactNode[] {
  const parts: ReactNode[] = [];
  let last = 0;
  for (const match of text.matchAll(INLINE)) {
    const at = match.index;
    if (at > last) parts.push(text.slice(last, at));
    const key = parts.length;
    const [, code, mention, bold, italic, link] = match;
    if (code) parts.push(<code key={key}>{code.slice(1, -1)}</code>);
    else if (mention) {
      const person = people[mention];
      parts.push(
        <span key={key} className={`chat-mention${mention === me ? " own" : ""}`}>
          @{person?.name ?? "somebody"}
        </span>,
      );
    } else if (bold) parts.push(<strong key={key}>{inline(bold, people, me)}</strong>);
    else if (italic) parts.push(<em key={key}>{inline(italic, people, me)}</em>);
    else if (link)
      parts.push(
        <a key={key} href={link} target="_blank" rel="noopener noreferrer">
          {link}
        </a>,
      );
    last = at + match[0].length;
  }
  if (last < text.length) parts.push(text.slice(last));
  return parts;
}

/** Somebody chosen from the suggestions: where the @ of their name is in what's typed, and who. */
export interface Chosen {
  at: number;
  name: string;
  id: string;
}

/** Mentions as somebody types them: <@id> shown as @Name, for editing what was sent. */
export function mentionsAsNames(
  body: string,
  people: Readonly<Record<string, ChatPerson>>,
): { text: string; chosen: Chosen[] } {
  const chosen: Chosen[] = [];
  let text = "";
  let last = 0;
  for (const match of body.matchAll(/<@([0-9a-f]{32})>/g)) {
    const person = people[match[1]];
    if (!person) continue;
    text += body.slice(last, match.index);
    chosen.push({ at: text.length, name: person.name, id: person.id });
    text += `@${person.name}`;
    last = match.index + match[0].length;
  }
  return { text: text + body.slice(last), chosen };
}

/**
 * Who was chosen, after what's typed changed from `before` to `after`: those before the change stay
 * where they are, those after it move along with it, and one the change went into is no longer a
 * mention. Only where the text differs counts, so typing at either end of a name keeps it.
 */
export function keepChosen(chosen: readonly Chosen[], before: string, after: string): Chosen[] {
  const shorter = Math.min(before.length, after.length);
  let start = 0;
  while (start < shorter && before[start] === after[start]) start++;
  let end = 0;
  while (end < shorter - start && before[before.length - 1 - end] === after[after.length - 1 - end]) end++;
  const changedTo = before.length - end;
  const moved = after.length - before.length;
  return chosen.flatMap((one) => {
    if (one.at + 1 + one.name.length <= start) return [one];
    if (one.at >= changedTo) return [{ ...one, at: one.at + moved }];
    return [];
  });
}

/**
 * What's typed, as it's sent: each @Name somebody chose from the suggestions becomes <@id>, just
 * there, and only while it still reads @Name with the name ending there (choosing Alex and then
 * typing "andra" after it is @Alexandra, which isn't Alex). The same name typed anywhere else, or
 * somebody else's who happens to have that name, stays as it was written.
 */
export function namesAsMentions(text: string, chosen: readonly Chosen[]): string {
  let body = "";
  let last = 0;
  for (const one of [...chosen].sort((a, b) => a.at - b.at)) {
    const written = `@${one.name}`;
    const stop = one.at + written.length;
    if (one.at < last || text.slice(one.at, stop) !== written || /[\p{L}\p{N}_]/u.test(text.charAt(stop))) continue;
    body += text.slice(last, one.at) + `<@${one.id}>`;
    last = stop;
  }
  return body + text.slice(last);
}
