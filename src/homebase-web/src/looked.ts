import { useEffect } from "react";
import { ownApi } from "./api";

/**
 * Says that Mail, Chat or Calendar is being looked at (docs/ios.md, The number on the icon), as it comes on screen and
 * again as it's left, for what came meanwhile. Nothing here waits for it, nor says when it couldn't be said: the number on
 * the person's phone goes down the next time.
 */
export function useLooked(section: "mail" | "chat" | "calendar" | null) {
  useEffect(() => {
    if (!section) return;
    // keepalive, as the page can be on its way out.
    const say = () => void ownApi("/badge/looked", { method: "POST", body: JSON.stringify({ section }), keepalive: true }).catch(() => {});
    if (!document.hidden) say();
    document.addEventListener("visibilitychange", say);
    return () => {
      document.removeEventListener("visibilitychange", say);
      if (!document.hidden) say();
    };
  }, [section]);
}
