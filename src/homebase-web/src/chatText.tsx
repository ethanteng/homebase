import type { ReactNode } from "react";
import type { ChatPerson } from "./chatApi";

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
    if (line.trimStart().startsWith("```")) {
      const code: string[] = [];
      const first = line.trimStart().slice(3);
      if (first) code.push(first);
      index++;
      while (index < lines.length && !lines[index].trimStart().startsWith("```")) code.push(lines[index++]);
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
    while (index < lines.length && !lines[index].trimStart().startsWith("```") && !/^>\s?/.test(lines[index]))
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
// stops before what usually ends a sentence, so "see https://example.com." links without the stop.
const INLINE =
  /(`[^`\n]+`)|<@([0-9a-f]{32})>|\*\*([^*\n]+)\*\*|(?<![\p{L}\p{N}_])_([^_\n]+)_(?![\p{L}\p{N}_])|(https?:\/\/[^\s<>]*[^\s<>.,;:!?)\]'"])/gu;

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

/** Mentions as somebody types them: <@id> shown as @Name, for editing what was sent. */
export function mentionsAsNames(body: string, people: Readonly<Record<string, ChatPerson>>): {
  text: string;
  mentioned: Map<string, string>;
} {
  const mentioned = new Map<string, string>();
  const text = body.replace(/<@([0-9a-f]{32})>/g, (whole, id: string) => {
    const person = people[id];
    if (!person) return whole;
    mentioned.set(person.name, id);
    return `@${person.name}`;
  });
  return { text, mentioned };
}

/**
 * What's typed, as it's sent: each @Name somebody chose from the suggestions becomes <@id>, where the
 * name ends there, so choosing Alex doesn't make @Alexandra a mention. Longer names first, so @Jo
 * doesn't take the start of @Jo Ann. A name typed without choosing it stays text.
 */
export function namesAsMentions(text: string, mentioned: ReadonlyMap<string, string>): string {
  let body = text;
  for (const [name, id] of [...mentioned].sort((a, b) => b[0].length - a[0].length)) {
    const escaped = name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    body = body.replace(new RegExp(`@${escaped}(?![\\p{L}\\p{N}_])`, "gu"), `<@${id}>`);
  }
  return body;
}
