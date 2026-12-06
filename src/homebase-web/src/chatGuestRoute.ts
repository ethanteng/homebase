/** Where Chat's guest pages are: an invitation, a guest's own link to come back by, or their Chat. */
export type GuestRoute = { page: "join"; token: string } | { page: "back"; token: string } | { page: "home" };

/**
 * The address, read as one of Chat's guest pages (docs/chat.md, Guests), or null for any other. Kept
 * apart from the pages themselves, so the app loads them, and Chat, only for somebody who opens one.
 */
export function guestRoute(pathname: string): GuestRoute | null {
  const back = /^\/c\/back\/([A-Za-z0-9_-]+)\/?$/.exec(pathname);
  if (back) return { page: "back", token: back[1] };
  const join = /^\/c\/([A-Za-z0-9_-]+)\/?$/.exec(pathname);
  if (join) return { page: "join", token: join[1] };
  if (/^\/c\/?$/.test(pathname)) return { page: "home" };
  return null;
}
