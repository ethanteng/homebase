import { useEffect } from "react";
import { api } from "./api";

/**
 * Says that Mail, Chat or Calendar is being looked at (docs/ios.md, The number on the icon), as it comes on screen and
 * again as it's left, for what came meanwhile. Nothing here waits for it, nor says when it couldn't be said: the number on
 * the person's phone goes down the next time.
 *
 * @param user Whose it is, said with each: as it's left, somebody else can have signed in to this browser already.
 */
export function useLooked(user: string | null, section: "mail" | "chat" | "calendar" | null) {
  useEffect(() => {
    if (user === null || section === null) return;
    // keepalive, as the page can be on its way out.
    const say = () =>
      void api("/badge/looked", { method: "POST", body: JSON.stringify({ section }), keepalive: true, headers: { "X-Homebase-User": user } }).catch(() => {});
    if (!document.hidden) say();
    document.addEventListener("visibilitychange", say);
    return () => {
      document.removeEventListener("visibilitychange", say);
      if (!document.hidden) say();
    };
  }, [user, section]);
}
