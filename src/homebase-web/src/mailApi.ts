import { api, sending, SignedOutError } from "./api";

/**
 * Mail (docs/mail.md, The API): what /api/mail answers, and the few things the Mail page works out
 * from it. Everything here is read from the person's own copy on the host.
 */

/** A service Uncloud knows the servers of, for the form that connects an account. */
export interface MailProvider {
  id: string;
  name: string;
  imap: MailServer | null;
  smtp: MailServer | null;
  /** Which password the service wants, and where it's made. */
  hint: string;
  /** False for Proton Mail until an administrator has set Proton Mail Bridge up. An older host doesn't say. */
  ready?: boolean;
}

/** Addresses at Proton, which Uncloud reaches through Proton Mail Bridge, as the host works them out too. */
const protonDomains = new Set(["proton.me", "protonmail.com", "protonmail.ch", "pm.me"]);

/** Whether an address as typed is plainly at Proton. */
export function isProtonAddress(address: string): boolean {
  const at = address.trim().lastIndexOf("@");
  return at > 0 && protonDomains.has(address.trim().slice(at + 1).toLowerCase());
}

export interface MailServer {
  host: string;
  port: number;
  security: "tls" | "starttls";
}

/** How far an account's copy has got, and what it's doing now. */
export interface MailCopy {
  state: "starting" | "reading" | "downloading" | "current" | "paused" | "failed" | "stopped";
  messages: number;
  downloaded: number;
  bytes: number;
  /** In Uncloud's own Trash: deleted at the provider, kept here for 30 days. */
  inTrash: number;
  /**
   * Taken off the provider's server by Uncloud, so here alone: deleting the copy deletes them for
   * good. Missing from a host older than this.
   */
  onlyInUncloud?: number;
  problem: string | null;
  pausedUntil: string | null;
  checkedAt: string | null;
}

/**
 * Another address an account may send as (docs/mail.md, Sending as an alias), and what checking it
 * found: Uncloud sends the account a message from it and reads who it arrived from.
 */
export interface MailAlias {
  address: string;
  /** The name to send it under, or null for the person's own. */
  name: string | null;
  /** Works; refused by the provider; rewritten to the account's own address; unchecked; or checking now. */
  state: "unchecked" | "checking" | "works" | "refused" | "rewritten";
  detail: string | null;
  checkedAt: string | null;
  /** Its own signature, empty for none; null or missing while it uses its account's. */
  signature?: MailSignature | null;
}

/** A picture in a signature, kept on the host, and how wide it's shown. */
export interface MailSignaturePicture {
  id: string;
  width: number;
  alt: string;
}

/** What goes below a message from one address (docs/mail.md, Signatures). */
export interface MailSignature {
  html: string;
  text: string;
  /** Whether replies and forwards get it too, as new messages always do. */
  replies: boolean;
  pictures: MailSignaturePicture[];
}

/** How long after it arrives an account's mail leaves the provider's server, once it's safe here. */
export type MailRemovalUnit = "hours" | "days" | "weeks" | "months" | "years";

/**
 * Whether an account's mail is taken off the provider's server once Uncloud has a copy and a
 * backup holds it (docs/mail.md, Removing mail from the provider). 0 of any unit is right away.
 */
export interface MailRemoval {
  unit: "never" | MailRemovalUnit;
  amount: number;
  /** When it was last changed to this: nothing leaves until a backup that started later. */
  since: string | null;
}

/** What a removal setting would take off the server, asked before it's saved. */
export interface MailRemovalCount {
  /** Whether the host's backups are on, which removing anything needs. */
  backups: boolean;
  /** Copied already, so they go after the next backup. */
  messages: number;
  /** Old enough but not copied yet: they follow once they're copied and backed up. */
  notCopied: number;
}

export interface MailAccount {
  id: string;
  address: string;
  provider: string;
  providerName: string;
  /** The provider as a sentence names it ("Remove from Gmail"). Missing from a host older than this. */
  serviceName?: string;
  /** Missing from a host older than this, which never removes anything. */
  removal?: MailRemoval;
  /** What it's marked with. Missing from a host older than this, where it was given by its place. */
  color?: AccountColor;
  imap: MailServer | null;
  smtp: MailServer | null;
  addedAt: string;
  copy: MailCopy;
  aliases: MailAlias[];
  /** What goes below a message from its own address. Null for none, and missing from a host older than this. */
  signature?: MailSignature | null;
}

export interface MailMailbox {
  /** What to ask for its conversations by: given back as it was given. */
  id: string;
  name: string;
  role: string | null;
  /** Conversations in it with something unread, where that's worth showing. */
  unread: number | null;
}

export interface MailAccountMailboxes {
  id: string;
  address: string | null;
  /** False for a copy kept after its account was disconnected. */
  connected: boolean;
  gmail: boolean;
  mailboxes: MailMailbox[];
  /** Of a kept copy alone: how many messages it has, which deleting it deletes. */
  messages?: number | null;
  /** Of a kept copy alone: how many of those Uncloud removed from the provider. */
  onlyInUncloud?: number | null;
}

export interface MailMailboxes {
  cursor: number;
  together: MailMailbox[];
  accounts: MailAccountMailboxes[];
}

export interface MailConversationSummary {
  id: number;
  account: string;
  subject: string | null;
  from: string[];
  snippet: string | null;
  messages: number;
  unread: boolean;
  flagged: boolean;
  attachments: boolean;
  latest: string;
  labels: string[];
}

export interface MailConversationPage {
  cursor: number;
  conversations: MailConversationSummary[];
  /** What to give as `before` for the next page, or null at the end. */
  next: string | null;
}

export interface MailPerson {
  name: string | null;
  address: string;
}

export interface MailAttachment {
  part: number;
  name: string | null;
  type: string;
  size: number | null;
}

export interface MailMessage {
  id: number;
  account: string;
  messageId: string | null;
  from: MailPerson[];
  to: MailPerson[];
  cc: MailPerson[];
  /** Who it asks replies to go to, where that isn't who it's from. */
  replyTo: MailPerson[];
  /** The addresses the provider delivered it to (Delivered-To), which say which alias it came to. */
  deliveredTo: string[];
  subject: string | null;
  date: string;
  unread: boolean;
  flagged: boolean;
  answered: boolean;
  labels: string[];
  folders: string[];
  /** When it went into Uncloud's Trash, if it's there. */
  deletedAt: string | null;
  /** Whether the copy has it whole yet: its details come first, the message itself after. */
  downloaded: boolean;
  text: string | null;
  html: boolean;
  attachments: MailAttachment[];
  /** How many pictures from the internet it asks for, shown only when asked. */
  pictures: number;
  /**
   * Until it's downloaded, what's happening to it, in words: on its way, since opening it asked
   * for it, or why it can't be just now. Missing from a host older than this.
   */
  waiting?: string | null;
  /**
   * Uncloud took it off the provider's server once it had a safe copy: it's here alone, and
   * what's done to it is done here alone. Missing from a host older than this.
   */
  onlyInUncloud?: boolean;
}

export interface MailConversation {
  id: number;
  account: string;
  subject: string | null;
  messages: MailMessage[];
}

export interface MailChanges {
  cursor: number;
  /** Conversations to read again; one that can't be found has gone. */
  conversations: number[];
  /** More changed than are listed: read everything shown again. */
  many: boolean;
  /** The copy's record of changes started again: read everything again. */
  reset: boolean;
}

/**
 * Uncloud's All Mail (docs/mail.md, All Mail): every account's together, `all`, or one account's,
 * `<account>:all`. Everything but Trash and Junk, whatever the provider has.
 */
export function isAllMail(mailbox: string) {
  return mailbox === "all" || /^[^:]+:all$/.test(mailbox);
}

/** What a search asks for: everything but Trash, or, searched from All Mail, what's in it. */
function searching(mailbox: string, query: string) {
  const params = new URLSearchParams({ q: query });
  if (isAllMail(mailbox)) params.set("mailbox", mailbox);
  return params;
}

/**
 * A page of a mailbox's conversations, or, given a search, of every conversation that matches it:
 * of those in All Mail alone when it's searched from there.
 */
export function conversations(
  mailbox: string,
  query: string,
  before: string | null,
  signal?: AbortSignal,
): Promise<MailConversationPage> {
  const params = query ? searching(mailbox, query) : new URLSearchParams({ mailbox });
  if (before) params.set("before", before);
  return api<MailConversationPage>(`/mail/${query ? "search" : "conversations"}?${params}`, { signal });
}

/** The newest conversations in the inboxes with something unread, for Home. */
export async function unreadConversations(most: number, signal?: AbortSignal): Promise<MailConversationSummary[]> {
  const params = new URLSearchParams({ mailbox: "inbox", unread: "true", limit: String(most) });
  return (await api<MailConversationPage>(`/mail/conversations?${params}`, { signal })).conversations;
}

/** How many conversations can be asked about by id at once. */
export const MOST_ASKED_ABOUT = 100;

/**
 * Of these conversations, those still in the mailbox (or, given a search, still matching it), as they
 * are now: how a list catches up on what changed further down than the page it reads again.
 */
export async function conversationsAmong(mailbox: string, query: string, ids: number[]): Promise<MailConversationSummary[]> {
  const found: MailConversationSummary[] = [];
  for (let start = 0; start < ids.length; start += MOST_ASKED_ABOUT) {
    const params = query ? searching(mailbox, query) : new URLSearchParams({ mailbox });
    params.set("ids", ids.slice(start, start + MOST_ASKED_ABOUT).join(","));
    const page = await api<MailConversationPage>(`/mail/${query ? "search" : "conversations"}?${params}`);
    found.push(...page.conversations);
  }
  return found;
}

/** Whether one conversation comes before another in a list, as the host orders them: newest first, then by id. */
export function comesBefore(one: MailConversationSummary, other: MailConversationSummary) {
  const a = Date.parse(one.latest);
  const b = Date.parse(other.latest);
  return a > b || (a === b && one.id > other.id);
}

/** The page a message is shown in, cleaned on the host, with the pictures it asks for or without. */
export function bodyUrl(message: number, pictures: boolean) {
  return `/api/mail/messages/${message}/body${pictures ? "?pictures=true" : ""}`;
}

export function attachmentUrl(message: number, part: number) {
  return `/api/mail/messages/${message}/attachments/${part}`;
}

/** Somebody as a message names them: their name where it gives one, or else their address. */
export function personName(person: MailPerson) {
  return person.name?.trim() || person.address;
}

/**
 * When a message came, as short as is still clear: the time today, the day this year, and the
 * whole date before that.
 */
export function shortDate(value: string, now = new Date()) {
  const date = new Date(value);
  if (date.toDateString() === now.toDateString())
    return date.toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
  if (date.getFullYear() === now.getFullYear())
    return date.toLocaleDateString(undefined, { day: "numeric", month: "short" });
  return date.toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" });
}

export function longDate(value: string) {
  return new Date(value).toLocaleString(undefined, {
    weekday: "short",
    day: "numeric",
    month: "short",
    year: "numeric",
    hour: "numeric",
    minute: "2-digit",
  });
}

/**
 * The colors an account can be marked with, as the host names them, in the order they're given out
 * (docs/mail.md, Account colors). Each one's mark is drawn as `account-mark m<its place here>`.
 */
export const ACCOUNT_COLORS = ["blue", "orange", "green", "purple", "pink", "teal", "amber", "slate"] as const;
export type AccountColor = (typeof ACCOUNT_COLORS)[number];

/** How many marks there are to tell accounts apart by: after that they come round again. */
export const ACCOUNT_MARKS = ACCOUNT_COLORS.length;

/** An account's color as a sentence names it. */
export function colorName(color: AccountColor) {
  return color.charAt(0).toUpperCase() + color.slice(1);
}

/**
 * The same mark for an account wherever it's shown: the color each connected account has, and for a
 * copy kept after its account was disconnected, the first no account here has (round again once each
 * is taken). With a host from before colors, connected accounts in order, as then.
 */
export function accountMarks(accounts: readonly MailAccount[], kept: readonly string[]) {
  const map = new Map<string, number>();
  for (const account of accounts) {
    const chosen = account.color ? ACCOUNT_COLORS.indexOf(account.color) : -1;
    map.set(account.id, chosen >= 0 ? chosen : map.size % ACCOUNT_MARKS);
  }
  for (const id of kept) {
    if (map.has(id)) continue;
    const taken = new Set(map.values());
    const free = ACCOUNT_COLORS.findIndex((_, index) => !taken.has(index));
    map.set(id, free >= 0 ? free : map.size % ACCOUNT_MARKS);
  }
  return map;
}

/** What an account's copy is doing, in a few words. */
export function copyState(copy: MailCopy) {
  const count = (value: number) => value.toLocaleString();
  switch (copy.state) {
    case "starting":
      return "Starting…";
    case "reading":
      return copy.messages > 0 ? `Reading folders: ${count(copy.messages)} messages so far` : "Reading folders…";
    case "downloading":
      return `Copying: ${count(copy.downloaded)} of ${count(copy.messages)} messages`;
    case "current":
      return `Up to date: ${count(copy.messages)} messages`;
    case "paused":
      return copy.problem ?? "Paused for now";
    case "failed":
      return copy.problem ?? "Something went wrong. Uncloud will try again.";
    case "stopped":
      return "Stopped";
  }
}

/** The provider as a sentence names it: "Remove from Gmail", "from the mail server". */
export function serviceName(account: MailAccount) {
  return account.serviceName ?? account.providerName;
}

/** "3 days", "1 week". */
export function removalAge(amount: number, unit: MailRemovalUnit) {
  return `${amount.toLocaleString()} ${amount === 1 ? unit.slice(0, -1) : unit}`;
}

/** The choice an account's removal setting is, as it's offered: "Never", "Right away", "After 3 weeks". */
export function removalChoiceWords(removal: MailRemoval | undefined) {
  if (!removal || removal.unit === "never") return "Never";
  if (removal.amount === 0) return "Right away";
  return `After ${removalAge(removal.amount, removal.unit)}`;
}

/** Whether, and when, an account's mail leaves the provider's server, in a sentence. */
export function removalWords(removal: MailRemoval | undefined, service: string) {
  if (!removal || removal.unit === "never") return `Mail stays on ${service}.`;
  if (removal.amount === 0) return `Mail is removed from ${service} once it’s copied and backed up.`;
  return `Mail is removed from ${service} ${removalAge(removal.amount, removal.unit)} after it arrives, once it’s copied and backed up.`;
}

/** Asked before a removal setting is saved: how many messages it takes off the server. */
export function removalQuestion(count: MailRemovalCount, service: string) {
  const messages = (value: number) => `${value.toLocaleString()} ${value === 1 ? "message" : "messages"}`;
  const now =
    count.messages > 0
      ? `This will remove ${messages(count.messages)} from ${service} after Uncloud’s next backup.`
      : `Nothing copied so far is old enough to remove from ${service}.`;
  const later =
    count.notCopied === 1
      ? " Another message will follow once it’s copied and backed up."
      : count.notCopied > 1
        ? ` Another ${messages(count.notCopied)} will follow once they’re copied and backed up.`
        : "";
  const all = count.messages + count.notCopied;
  const kept = all === 0 ? "" : all === 1 ? " It stays here, and in Uncloud’s backups." : " They stay here, and in Uncloud’s backups.";
  return `${now}${later}${kept} Go ahead?`;
}

/** "6 messages only in Uncloud", or nothing when there are none. */
export function onlyInUncloudWords(count: number | undefined) {
  if (!count) return null;
  return `${count.toLocaleString()} ${count === 1 ? "message" : "messages"} only in Uncloud`;
}

/** What checking an alias found, in a few words. */
export function aliasState(alias: MailAlias, account: MailAccount) {
  switch (alias.state) {
    case "works":
      return "Sends as this";
    case "checking":
      return "Checking…";
    case "refused":
      return `${account.providerName} won’t send as this`;
    case "rewritten":
      return `${account.providerName} sends as ${account.address} instead`;
    case "unchecked":
      return alias.checkedAt ? "Couldn’t tell yet" : "Not checked yet";
  }
}

/** A message to send, as the host takes it (docs/mail.md, Writing and sending). */
export interface MailDraft {
  account: string;
  to: string[];
  cc: string[];
  bcc: string[];
  subject: string;
  text: string;
  html: string;
  inReplyTo?: number;
  forward?: number;
  attachments: string[];
  /** The address to send it as, when it isn't the account's own: one of its aliases that works. */
  from?: string;
}

/** A file uploaded to go with a message, named by its id when it's sent. */
export interface MailUpload {
  id: string;
  name: string;
  type: string;
  size: number;
}

/** Sends a file to the host to attach, as it is: the request's body is the file. */
export async function uploadAttachment(file: File, signal?: AbortSignal): Promise<MailUpload> {
  const response = await sending(
    fetch(`/api/mail/uploads?${new URLSearchParams({ name: file.name })}`, {
      method: "POST",
      body: file,
      signal,
      credentials: "same-origin",
      headers: { "Content-Type": file.type || "application/octet-stream", "X-Homebase-Request": "1" },
    }),
  );
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
    const detail = problem?.detail ?? `Couldn’t upload ${file.name} (error ${response.status}).`;
    if (response.status === 401) throw new SignedOutError(detail);
    throw new Error(detail);
  }
  return (await response.json()) as MailUpload;
}

/**
 * Addresses as somebody types them, a comma or a semicolon between: but not one inside a quoted
 * name ("Doe, Jane" <jane@example.test>) or inside the angle brackets around an address.
 */
/**
 * Where the addresses in what's typed are separated: each comma or semicolon outside a quoted name
 * and outside angle brackets, as `addresses` reads them.
 */
export function separators(typed: string) {
  const found: number[] = [];
  let quoted = false;
  let bracketed = false;
  for (let at = 0; at < typed.length; at++) {
    const character = typed[at];
    if (quoted && character === "\\" && at + 1 < typed.length) {
      at++;
      continue;
    }
    if (character === '"' && !bracketed) quoted = !quoted;
    else if (character === "<" && !quoted) bracketed = true;
    else if (character === ">" && !quoted) bracketed = false;
    else if ((character === "," || character === ";") && !quoted && !bracketed) found.push(at);
  }
  return found;
}

export function addresses(typed: string) {
  const found: string[] = [];
  let current = "";
  let quoted = false;
  let bracketed = false;
  for (let at = 0; at < typed.length; at++) {
    const character = typed[at];
    if (quoted && character === "\\" && at + 1 < typed.length) {
      current += character + typed[++at];
      continue;
    }
    if (character === '"' && !bracketed) quoted = !quoted;
    else if (character === "<" && !quoted) bracketed = true;
    else if (character === ">" && !quoted) bracketed = false;
    else if ((character === "," || character === ";") && !quoted && !bracketed) {
      found.push(current);
      current = "";
      continue;
    }
    current += character;
  }
  found.push(current);
  return found.map((part) => part.trim()).filter((part) => part.length > 0);
}

/**
 * Who a reply goes to: whoever the message asks replies to go to, or else who it's from; and for
 * reply all, everybody else it went to as well. Never the person's own addresses: a reply to what
 * they sent themselves goes on to whoever they sent it to.
 */
export function answerRecipients(message: MailMessage, ours: ReadonlySet<string>, everybody: boolean) {
  const seen = new Set<string>();
  const others = (people: MailPerson[]) =>
    people.filter((person) => {
      const address = person.address.toLowerCase();
      if (ours.has(address) || seen.has(address)) return false;
      seen.add(address);
      return true;
    });
  let to = others(message.replyTo.length > 0 ? message.replyTo : message.from);
  const theirOwn = to.length === 0;
  if (theirOwn) to = others(message.to);
  const cc = everybody ? others([...message.to, ...message.cc]) : [];
  return { to, cc };
}

/** The addresses an account can send from: its own, then its aliases that work. */
export function sendsFrom(account: MailAccount) {
  return [account.address, ...account.aliases.filter((alias) => alias.state === "works").map((alias) => alias.address)];
}

/**
 * The signature for a message from one of an account's addresses: an alias's own, or its account's while it has none
 * of its own. Null when there's nothing to add.
 */
export function signatureFor(account: MailAccount | undefined, address: string): MailSignature | null {
  if (!account) return null;
  const alias = account.aliases.find((each) => each.address.toLowerCase() === address.toLowerCase());
  const signature = alias?.signature ?? account.signature ?? null;
  return signature && (signature.text !== "" || signature.pictures.length > 0) ? signature : null;
}

/** The widths a signature's picture can be shown at. */
export const PICTURE_SIZES = { small: 100, medium: 200, large: 300 } as const;

/**
 * Keeps a picture for a signature: made smaller first, if it's wider than a signature shows one, so it goes with every
 * message without weighing it down. Gives back the place the signature names it by.
 */
export async function uploadPicture(file: File, signal?: AbortSignal): Promise<{ id: string; url: string }> {
  const body = await shrunk(file);
  const response = await sending(
    fetch("/api/mail/pictures", {
      method: "POST",
      body,
      signal,
      credentials: "same-origin",
      headers: { "Content-Type": body.type || "application/octet-stream", "X-Homebase-Request": "1" },
    }),
  );
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
    const detail = problem?.detail ?? `Couldn’t add that picture (error ${response.status}).`;
    if (response.status === 401) throw new SignedOutError(detail);
    throw new Error(detail);
  }
  return (await response.json()) as { id: string; url: string };
}

/** Twice the largest a signature shows, for sharp screens. */
const WIDEST_PICTURE = 600;

/**
 * A picture as it's kept: as it is when it's a PNG, JPEG or GIF no wider than that (a GIF keeps its moving), and
 * otherwise drawn again at that width, as a PNG when it may be see-through and a JPEG when it can't be.
 */
async function shrunk(file: File): Promise<Blob> {
  const plain = ["image/png", "image/jpeg", "image/gif"].includes(file.type);
  if (typeof createImageBitmap !== "function") return file;
  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    // Not something the browser can draw: the host says what's wrong with it.
    return file;
  }
  try {
    if (plain && (bitmap.width <= WIDEST_PICTURE || file.type === "image/gif")) return file;
    const scale = Math.min(1, WIDEST_PICTURE / bitmap.width);
    const canvas = document.createElement("canvas");
    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    canvas.getContext("2d")?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    const type = file.type === "image/jpeg" ? "image/jpeg" : "image/png";
    return await new Promise<Blob>((resolve) => canvas.toBlob((blob) => resolve(blob ?? file), type, 0.88));
  } finally {
    bitmap.close();
  }
}

/** The person's own addresses, their aliases among them, which a reply never goes back to. */
export function ownAddresses(accounts: readonly { address: string; aliases: { address: string }[] }[]) {
  return new Set(
    accounts.flatMap((account) => [account.address, ...account.aliases.map((alias) => alias.address)]).map((address) =>
      address.toLowerCase(),
    ),
  );
}

/**
 * The address a reply goes from (docs/mail.md, Sending as an alias): the one the message was sent to,
 * when that's one of the account's aliases that works, To before Cc before Delivered-To, the first
 * in each; otherwise the account's own.
 */
export function replyFrom(message: MailMessage, account: MailAccount) {
  const working = new Map(
    account.aliases.filter((alias) => alias.state === "works").map((alias) => [alias.address.toLowerCase(), alias.address]),
  );
  const named = [...message.to.map((person) => person.address), ...message.cc.map((person) => person.address), ...message.deliveredTo];
  for (const address of named) {
    const alias = working.get(address.toLowerCase());
    if (alias) return alias;
  }
  return account.address;
}

/** Somebody as they're written to: "Name <address>", or just the address. */
export function written(person: MailPerson) {
  const name = person.name?.trim();
  return name ? `${/[",;<>@]/.test(name) ? JSON.stringify(name) : name} <${person.address}>` : person.address;
}

/** A subject with Re: or Fwd: in front, unless it already starts with one. */
export function prefixed(prefix: "Re:" | "Fwd:", subject: string | null) {
  const plain = (subject ?? "").trim();
  return new RegExp(`^${prefix}`, "i").test(plain) ? plain : `${prefix} ${plain}`.trim();
}

/** How a message being written started, as a draft remembers it. */
export type MailDraftKind = "new" | "reply" | "replyAll" | "forward";

/** A message being written, kept on the host until it's sent or thrown away. */
export interface MailKeptDraft {
  id: string;
  kind: MailDraftKind;
  account: string | null;
  to: string[];
  cc: string[];
  bcc: string[];
  subject: string;
  html: string;
  text: string;
  /** What it answers or passes on, by its number in the copy as it is now. */
  inReplyTo: number | null;
  forward: number | null;
  /** The Message-ID of that message, which finds it again after the copy's index is rebuilt. */
  answers: string | null;
  attachments: MailUpload[];
  saved: string;
  /** What it answers or passes on can't be found any more. */
  lost: boolean;
  /** Where that message is kept in the copy, which names it when it has no Message-ID. */
  source?: string | null;
  /** The address it's to go from, when it isn't the account's own. */
  from?: string | null;
  /** For a forward, the names of what's attached to the message it passes on, which go with it. */
  passing?: (string | null)[] | null;
  /** The host is sending it now. */
  sending?: boolean;
  /** Why it couldn't go the last time it was sent, within the hour. */
  notSent?: string | null;
}

/** A kept draft as the list shows it. */
export interface MailDraftSummary {
  id: string;
  kind: MailDraftKind;
  account: string | null;
  to: string[];
  subject: string;
  snippet: string;
  attachments: number;
  saved: string;
  /** The host is sending it now: for another page or app, or for this one before it was reloaded. */
  sending?: boolean;
}

/** What's saved of a message being written. */
export interface MailDraftWrite {
  kind: MailDraftKind;
  account: string;
  to: string[];
  cc: string[];
  bcc: string[];
  subject: string;
  html: string;
  text: string;
  inReplyTo?: number;
  forward?: number;
  /** The Message-ID of the message it answers or passes on, as the copy stores it. */
  answers?: string;
  attachments: string[];
  from?: string;
}
