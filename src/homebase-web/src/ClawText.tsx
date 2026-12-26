import { Fragment } from "react";
import type { ReactNode } from "react";
import { Lexer } from "marked";
import type { Token, Tokens } from "marked";

/**
 * What OpenClaw says, which it writes in Markdown. Everything is made into elements here: nothing it wrote is ever put on
 * the page as HTML, and a picture is a link to it, so that nothing is fetched just by being shown.
 */
export function ClawText({ text }: { text: string }) {
  return <>{blocks(read(text))}</>;
}

function read(text: string): Token[] {
  try {
    return new Lexer({ gfm: true, breaks: true }).lex(text);
  } catch {
    return [{ type: "text", raw: text, text }];
  }
}

const blocks = (tokens: readonly Token[]): ReactNode[] => tokens.map((token, index) => <Fragment key={index}>{block(token)}</Fragment>);
const words = (tokens: readonly Token[] | undefined, plain: string): ReactNode =>
  tokens ? tokens.map((token, index) => <Fragment key={index}>{inline(token)}</Fragment>) : unescaped(plain);

function block(token: Token): ReactNode {
  switch (token.type) {
    case "space":
    case "def":
      return null;
    case "heading":
      return <p><strong>{words(token.tokens, token.text)}</strong></p>;
    case "code":
      return <pre><code>{token.text}</code></pre>;
    case "blockquote":
      return <blockquote>{blocks(token.tokens ?? [])}</blockquote>;
    case "hr":
      return <hr />;
    case "list": {
      const { ordered, start, items } = token as Tokens.List;
      const each = items.map((item, index) => (
        <li key={index}>
          {item.task && (item.checked ? "☑ " : "☐ ")}
          {blocks(item.tokens.filter((part) => part.type !== "checkbox"))}
        </li>
      ));
      return ordered ? <ol start={start || 1}>{each}</ol> : <ul>{each}</ul>;
    }
    case "table": {
      const { header, rows } = token as Tokens.Table;
      return (
        <div className="claw-table">
          <table>
            <thead><tr>{header.map((cell, index) => <th key={index}>{words(cell.tokens, cell.text)}</th>)}</tr></thead>
            <tbody>
              {rows.map((row, at) => <tr key={at}>{row.map((cell, index) => <td key={index}>{words(cell.tokens, cell.text)}</td>)}</tr>)}
            </tbody>
          </table>
        </div>
      );
    }
    case "paragraph":
      return <p>{words(token.tokens, token.text)}</p>;
    // The words of an item in a list.
    case "text":
      return words((token as Tokens.Text).tokens, token.text);
    default:
      return <p>{token.raw}</p>;
  }
}

function inline(token: Token): ReactNode {
  switch (token.type) {
    case "strong":
      return <strong>{words(token.tokens, token.text)}</strong>;
    case "em":
      return <em>{words(token.tokens, token.text)}</em>;
    case "del":
      return <del>{words(token.tokens, token.text)}</del>;
    case "codespan":
      return <code>{token.text}</code>;
    case "br":
      return <br />;
    case "link":
      return linked(token.href, words(token.tokens, token.text));
    case "image":
      return linked(token.href, unescaped(token.text) || token.href);
    case "escape":
      return token.text;
    case "text":
      return words((token as Tokens.Text).tokens, token.text);
    default:
      return token.raw;
  }
}

function linked(address: string, said: ReactNode): ReactNode {
  if (!/^(https?:\/\/|mailto:)/i.test(address)) return said;
  return <a href={address} target="_blank" rel="noreferrer">{said}</a>;
}

const NAMED: Record<string, string> = { "&amp;": "&", "&lt;": "<", "&gt;": ">", "&quot;": '"', "&#39;": "'" };
/** Some of what's read has been made ready for HTML, which this isn't. */
const unescaped = (text: string) => text.replace(/&(?:amp|lt|gt|quot|#39);/g, (each) => NAMED[each]);

/** The words alone, on as few lines as they take, for where there's room for only a little. */
export function clawWords(text: string): string {
  const said = (tokens: readonly Token[]): string => tokens.map((token) => {
    if (token.type === "br") return " ";
    if (token.type === "list") return (token as Tokens.List).items.map((item) => said(item.tokens)).join(" ");
    if (token.type === "table") return [token.header, ...token.rows].flat().map((cell: Tokens.TableCell) => cell.text).join(" ");
    const inner = "tokens" in token && token.tokens ? said(token.tokens) : "text" in token ? String(token.text) : "";
    return ["paragraph", "heading", "code", "blockquote", "space"].includes(token.type) ? `${inner} ` : inner;
  }).join("");
  return unescaped(said(read(text))).replace(/\s+/g, " ").trim();
}
