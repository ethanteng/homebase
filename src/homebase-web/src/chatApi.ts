import { nameTogether, ProblemError, sending, SignedOutError } from "./api";

/** Somebody as the chat shows them: the name their account shows, never their username (docs/chat.md). */
export interface ChatPerson {
  id: string;
  name: string;
  guest: boolean;
  /** False once they can't be written to or added: turned off, deleted, or Chat off for them. */
  active: boolean;
}

/** A channel or direct messages, as the person asking sees it. */
export interface ChatConversation {
  id: string;
  kind: "channel" | "direct";
  name: string | null;
  topic: string | null;
  private: boolean;
  /** #general, which everybody with Chat is in. */
  everyone: boolean;
  archived: boolean;
  /** In it, rather than looking in at an open channel. */
  joined: boolean;
  people: string[];
  readTo: number;
  unread: number;
  mentions: number;
  lastMessage: number;
  lastMessageAt: string | null;
  /** Direct messages taken out of the list until somebody writes in them again. */
  closed: boolean;
  canArchive: boolean;
  /** Deleting it, with everything in it: an administrator's, for any channel but #general. */
  canDelete: boolean;
  /** How many are on the call there now, for one they're in (docs/calls.md). Missing from an older host. */
  call?: number;
  /** What groups it with other channels (docs/chat.md, Tags). A guest looking in is given only the ones that let them. */
  tags: string[];
  /** The space it's in, by id (docs/chat.md, Spaces). Missing from an older host. */
  space?: string | null;
  /** How the person stands with direct messages that have a guest in them. Null for anything else. */
  state?: ChatDirectState | null;
}

/**
 * Direct messages with a guest in them (docs/chat.md, Direct messages with guests): nothing written yet; the person's
 * request, not accepted so far; somebody's request to them; accepted; the other blocked by them; or over, when they share
 * nothing any more or the other has blocked them, which isn't said.
 */
export type ChatDirectState = "new" | "waiting" | "request" | "open" | "blocked" | "ended";

/** Channels that stand on their own, at an address people join at or ask to (docs/chat.md, Spaces). */
export interface ChatSpace {
  id: string;
  name: string;
  /** What its address ends in, after /c/. */
  slug: string;
  about: string | null;
  joining: ChatJoining;
  /** What somebody asking to join is asked. Only administrators are given it. */
  question: string | null;
  /** The channel somebody joining starts in, or null while there's none they could. */
  start: string | null;
  /** How many are waiting to be let in, for an administrator. */
  requests: number;
  /** Of the threads with replies they haven't seen, how many are in it. */
  threads: number;
  /** Whether its people can write to each other. Missing from an older host. */
  messages?: boolean;
}

/** Who can join a space: whoever an administrator lets in, anybody with its address, or only people with an invitation. */
export type ChatJoining = "ask" | "open" | "invited";

export interface ChatRequest {
  id: string;
  name: string;
  answer: string | null;
  askedAt: string;
}

/** What a space's address shows, and how this browser stands with it. */
export interface ChatSpaceDoor {
  space: {
    id: string;
    name: string;
    slug: string;
    about: string | null;
    joining: ChatJoining;
    question: string | null;
    people: number;
    channels: string[];
  };
  account: string | null;
  guest: string | null;
  standing: "in" | "waiting" | null;
  start: string | null;
  link: string | null;
  reachable: boolean;
}

export interface ChatEntered {
  standing: "in" | "waiting";
  start: string | null;
  link: string | null;
  isNew: boolean;
  reachable: boolean;
}

export interface ChatOverview {
  cursor: number;
  me: ChatPerson;
  conversations: ChatConversation[];
  /** Open channels the person isn't in, to look in on and join: for a guest, those that share a tag or a space with one of theirs. */
  channels: ChatConversation[];
  people: ChatPerson[];
  /** How many threads they follow have replies they haven't seen (docs/chat.md, Following a thread). */
  threads: number;
  /** What to search GIPHY with while GIFs are on here, or null while they're off (docs/chat.md, GIFs). */
  gifs: ChatGifSettings | null;
  /** Whether there are calls here. Missing from an older host. */
  calls?: boolean;
  /** The spaces they're in, or every one for an administrator. Missing from an older host. */
  spaces?: ChatSpace[];
  /** Whether they may make spaces and let people in. */
  admin?: boolean;
  /** Who they can write to, by id. Missing from an older host. */
  canMessage?: string[];
  /** Who they've blocked, by id. */
  blocked?: string[];
  /** Of the threads with replies they haven't seen, how many are in direct messages. */
  directThreads?: number;
}

export interface ChatGifSettings {
  /** This app's own key: the web's, here. */
  key: string;
  /** The highest rating to ask GIPHY for: g, pg, pg-13 or r. */
  rating: string;
}

/** GIFs as Settings shows them. */
export interface ChatGifState {
  /** Whether this copy of Uncloud was built with GIPHY's keys at all. */
  available: boolean;
  on: boolean;
  rating: string;
}

export interface ChatAttachment {
  id: string;
  name: string;
  size: number;
  /** image, video, audio, pdf or text, for what's shown; null for what's only downloaded. */
  kind: string | null;
}

export interface ChatMessage {
  id: number;
  conversation: string;
  author: string;
  /** As written, with mentions as <@id>. Empty once deleted. */
  body: string;
  createdAt: string;
  editedAt: string | null;
  deleted: boolean;
  attachments: ChatAttachment[];
  /** For a reply, the message it replies to. */
  thread: number | null;
  /** For a reply, whether it was sent to the conversation too. */
  shown: boolean;
  /** For a message with replies, its thread as the person asking sees it. */
  replies: ChatReplies | null;
  /** Each emoji somebody reacted with, in the order they were first chosen. */
  reactions: ChatReaction[];
  gif: ChatGif | null;
  /** For a reply shown in the conversation too, the start of what it replies to. */
  answers: ChatPreview | null;
  /** Says that its author started a call, as its words do. Missing from an older host. */
  call?: boolean;
}

export interface ChatReplies {
  count: number;
  lastAt: string | null;
  /** Who last replied, the most recent first, up to three. */
  people: string[];
  following: boolean;
  /** Replies from others the person hasn't seen, while they follow it. */
  unread: number;
}

export interface ChatReaction {
  emoji: string;
  people: string[];
}

/**
 * A GIF as GIPHY gave it: its id, its size, to keep its place while it loads, and its title. Never the
 * address of its picture, which GIPHY's rules don't allow keeping: it's asked for by id when it's shown.
 */
export interface ChatGif {
  id: string;
  width: number;
  height: number;
  title: string | null;
  /** Who put it on GIPHY, when GIPHY says. */
  user: string | null;
}

/** What a message says, on one line: who, the start of it, and how many files. */
export interface ChatPreview {
  author: string;
  text: string;
  attachments: number;
}

/** A thread: the message, and a page of its replies. */
export interface ChatThread {
  message: ChatMessage;
  replies: ChatMessage[];
  people: Record<string, ChatPerson>;
  more: boolean;
  readTo: number;
  following: boolean;
}

/** The threads somebody follows, the one with the newest reply first. */
export interface ChatThreads {
  threads: { message: ChatMessage; latest: ChatMessage }[];
  people: Record<string, ChatPerson>;
  more: boolean;
}

export interface ChatMessages {
  messages: ChatMessage[];
  people: Record<string, ChatPerson>;
  more: boolean;
  readTo: number;
}

export interface ChatChanges {
  cursor: number;
  conversations: string[];
  list: boolean;
  many: boolean;
  reset: boolean;
  /** A thread they follow changed, or how far they've read in one. */
  threads: boolean;
}

export interface ChatUpload {
  id: string;
  name: string;
  size: number;
  kind: string | null;
}

/**
 * Who's in a conversation, of the people the caller knows. Everybody with an account is in #general, and no guest, even
 * one the caller knows from a channel of theirs.
 */
export function peopleIn(conversation: ChatConversation, people: ReadonlyMap<string, ChatPerson>): ChatPerson[] {
  return conversation.everyone
    ? [...people.values()].filter((person) => person.active && !person.guest)
    : conversation.people.flatMap((id) => people.get(id) ?? []);
}

/** What a conversation is called: a channel's name, or who direct messages are with. */
export function conversationTitle(
  conversation: ChatConversation,
  me: string,
  people: ReadonlyMap<string, ChatPerson>,
): string {
  if (conversation.kind === "channel") return conversation.name ?? "A channel";
  const others = conversation.people.filter((id) => id !== me);
  if (others.length === 0) return "Just you";
  return nameTogether(others.map((id) => people.get(id)?.name ?? "Somebody"));
}

/**
 * What needs the person's attention, for Chat in the sidebar: new direct messages, mentions in
 * channels, threads they follow with new replies, and people waiting to be let into a space. Everything else new in a channel shows only as
 * bold in the list. Direct messages they've closed are out of the list until somebody writes in them
 * again, so they don't count until then: the number would otherwise point at a conversation they
 * can't open.
 */
export function needsAttention(overview: ChatOverview): number {
  return overview.conversations.reduce(
    (total, conversation) =>
      total +
      (conversation.closed ? 0 : conversation.kind === "direct" ? conversation.unread : conversation.mentions),
    (overview.threads ?? 0) + (overview.spaces ?? []).reduce((total, space) => total + space.requests, 0),
  );
}

/** Whether the person can write in a conversation: in it, and, with a guest in it, not waiting on or cut off from them. */
export const canWrite = (conversation: ChatConversation) =>
  conversation.joined && !conversation.archived && [undefined, null, "new", "open"].includes(conversation.state);

/** Whether they can react and call there, which a request doesn't allow before it's accepted. */
export const canReach = (conversation: ChatConversation) => canWrite(conversation) && conversation.state !== "new";

/** A space's channels, with the one people start in first. */
export function spaceChannels(overview: ChatOverview, space: ChatSpace): ChatConversation[] {
  return [...overview.conversations, ...overview.channels]
    .filter((channel) => channel.space === space.id)
    .sort((a, b) =>
      a.id === space.start ? -1 : b.id === space.start ? 1 : (a.name ?? "").localeCompare(b.name ?? ""),
    );
}

/** An address for a space, made from its name: "Garden club" is at garden-club. */
export function spaceSlug(name: string): string {
  const plain = name
    .normalize("NFKD")
    .replace(/\p{M}/gu, "")
    .toLowerCase()
    .replace(/['’]/g, "")
    .replace(/[^a-z0-9]+/g, "-");
  return plain.replace(/^-+/, "").slice(0, 40).replace(/-+$/, "");
}

/** The six reactions offered first (docs/chat.md, Reactions). */
export const QUICK_REACTIONS = ["👍", "❤️", "😂", "😮", "😢", "🎉"] as const;

export function attachmentUrl(id: string, download = false): string {
  return `/api/chat/attachments/${encodeURIComponent(id)}${download ? "?download=true" : ""}`;
}

/** A file to attach, sent as it is. The host keeps it until a message is sent with it, or for a day. */
export async function uploadAttachment(file: Blob, name: string, signal?: AbortSignal): Promise<ChatUpload> {
  const response = await sending(
    fetch(`/api/chat/uploads?${new URLSearchParams({ name })}`, {
      method: "POST",
      body: file,
      signal,
      credentials: "same-origin",
      headers: { "Content-Type": "application/octet-stream", "X-Homebase-Request": "1" },
    }),
  );
  if (!response.ok) {
    const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
    const detail = problem?.detail ?? `Couldn’t upload “${name}” (error ${response.status}).`;
    if (response.status === 401) throw new SignedOutError(detail);
    throw new ProblemError(detail, response.status);
  }
  return response.json() as Promise<ChatUpload>;
}

/** One of six colours for somebody's initial, the same wherever they're shown. */
export function personHue(id: string): number {
  let hash = 0;
  for (const character of id) hash = (hash * 31 + character.charCodeAt(0)) >>> 0;
  return hash % 6;
}

export function initialOf(name: string): string {
  return (name.trim().at(0) ?? "?").toLocaleUpperCase();
}

const sameDay = (a: Date, b: Date) =>
  a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

/** The day a message was sent, as the line between days says it: Today, Yesterday, or the date. */
export function dayLabel(when: string, now = new Date()): string {
  const date = new Date(when);
  if (sameDay(date, now)) return "Today";
  const yesterday = new Date(now);
  yesterday.setDate(now.getDate() - 1);
  if (sameDay(date, yesterday)) return "Yesterday";
  return date.toLocaleDateString(undefined, {
    weekday: "long",
    month: "long",
    day: "numeric",
    year: date.getFullYear() === now.getFullYear() ? undefined : "numeric",
  });
}

export function timeLabel(when: string): string {
  return new Date(when).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
}

export function isSameDay(a: string, b: string): boolean {
  return sameDay(new Date(a), new Date(b));
}

/** An invitation into a channel, as the people in it see it (docs/chat.md, Invitations). */
export interface ChatInvitation {
  id: string;
  /** The address to send, or null when it can't be read back any more. */
  url: string | null;
  createdBy: string | null;
  mine: boolean;
  createdAt: string;
  /** When it stops working, or null for when it's turned off. */
  expiresAt: string | null;
  maxPeople: number | null;
  joined: number;
}

export interface ChatInvitations {
  /** Whether guests are on for this Uncloud. */
  on: boolean;
  /** Whether anybody outside the house can open the links, which needs Access from anywhere. */
  reachable: boolean;
  invitations: ChatInvitation[];
}

/** What an invitation's page shows before anybody joins, and who this browser is already. */
export interface ChatJoinInfo {
  channel: { id: string; name: string | null; topic: string | null; people: number };
  from: string | null;
  account: string | null;
  guest: string | null;
  joined: boolean;
}

/** Somebody joined, and, for a new guest, their link to come back by, to show them before their channel. */
export interface ChatJoined {
  conversation: string;
  guest: boolean;
  link?: string | null;
  reachable?: boolean;
}

/** Who this browser is in Chat: a guest, with their link to come back by, or somebody with an account. */
export type ChatMe =
  | { kind: "guest"; id: string; name: string; link: string | null; reachable: boolean; waiting?: string | null }
  | { kind: "account"; id: string; name: string };

/** Every guest and open invitation on the host, for Settings. */
export interface ChatHostGuests {
  on: boolean;
  guests: {
    id: string;
    name: string;
    invitedBy: string | null;
    createdAt: string;
    seenAt: string;
    hasEmailRecovery: boolean;
    channels: { id: string; name: string }[];
    /** The space they're in, or waiting to be let into, by name. */
    space?: string | null;
    waiting?: boolean;
  }[];
  invitations: {
    id: string;
    channel: string | null;
    createdBy: string | null;
    createdAt: string;
    expiresAt: string | null;
    maxPeople: number | null;
    joined: number;
  }[];
}

/** When an invitation stops working, as people say it. */
export function invitationEnds(expiresAt: string | null): string {
  if (expiresAt === null) return "until it’s turned off";
  return `until ${new Date(expiresAt).toLocaleDateString(undefined, { month: "short", day: "numeric" })}`;
}

/** How many have joined through an invitation, and how many it's for. */
export function invitationJoined(joined: number, maxPeople: number | null): string {
  const people = (count: number) => `${count.toLocaleString()} ${count === 1 ? "person" : "people"}`;
  return maxPeople === null ? `${joined.toLocaleString()} joined` : `${joined.toLocaleString()} of ${people(maxPeople)} joined`;
}

const tagKey = (tag: string) => tag.toLowerCase();

/**
 * A tag being typed, as the host will keep it (ChatService.Tag): without a leading #, characters that can't be seen, or
 * more than one space together. Who it lets in is worked out from this, before it's saved.
 */
export const plainTag = (typed: string) =>
  typed
    .replace(/[\p{Cc}\u200e\u200f\u202a-\u202e\u2066-\u2069]/gu, "")
    .replace(/^\p{White_Space}*#*/u, "")
    .split(/\p{White_Space}+/u)
    .filter((word) => word !== "")
    .join(" ");

/** Whether two channels share a tag, whatever its case. */
export const sharesTag = (tags: string[], others: string[]) =>
  tags.some((tag) => others.some((other) => tagKey(tag) === tagKey(other)));

/** A tag, and the channels that have it. */
export interface ChatTagGroup {
  tag: string;
  channels: ChatConversation[];
}

/**
 * The channels that share each tag of a channel the person is in, by tag: theirs and the open ones they aren't in alike.
 * One with several tags is under each. Tags only on channels they aren't in are left to Find channels.
 */
export function tagGroups(overview: ChatOverview): ChatTagGroup[] {
  const groups = new Map<string, ChatTagGroup>();
  for (const channel of overview.conversations)
    for (const tag of channel.tags) if (!groups.has(tagKey(tag))) groups.set(tagKey(tag), { tag, channels: [] });
  for (const channel of [...overview.conversations, ...overview.channels])
    for (const tag of channel.tags) groups.get(tagKey(tag))?.channels.push(channel);
  for (const group of groups.values()) group.channels.sort((a, b) => (a.name ?? "").localeCompare(b.name ?? ""));
  return [...groups.values()].sort((a, b) => a.tag.localeCompare(b.tag));
}

/** Channels as a sentence names them, every one: "#meals, #gear and #trails". Who a tag lets in is never "and 3 more". */
export function channelNames(channels: ChatConversation[]): string {
  const names = channels.map((channel) => `#${channel.name}`);
  return names.length <= 1 ? (names[0] ?? "") : `${names.slice(0, -1).join(", ")} and ${names.at(-1)}`;
}
