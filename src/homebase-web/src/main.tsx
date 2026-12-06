import { lazy, StrictMode, Suspense } from "react";
import { createRoot } from "react-dom/client";
// Latin comes from ./fonts, where the zero's slash runs the usual way; the rest as packaged.
import "@fontsource/atkinson-hyperlegible-next/latin-ext-400.css";
import "@fontsource/atkinson-hyperlegible-next/latin-ext-600.css";
import "@fontsource/atkinson-hyperlegible-next/latin-ext-700.css";
import "./fonts/fonts.css";
// What the page editor needs to draw itself, before the app's own styles so those win.
import "prosemirror-view/style/prosemirror.css";
import "prosemirror-tables/style/tables.css";
import "prosemirror-gapcursor/style/gapcursor.css";
import App from "./App";
import SharedPage from "./SharedPage";
import { guestRoute } from "./chatGuestRoute";
import { applyTheme, savedTheme } from "./theme";
import "./styles.css";

// Before the first paint, so somebody who chose dark doesn't get a flash of light first.
applyTheme(savedTheme());

// A link somebody shared is its own page, for whoever has it, with or without an account here.
const shared = /^\/s\/([A-Za-z0-9_-]+)\/?$/.exec(window.location.pathname);
// So is Chat for a guest, asked into a channel by link: an invitation, their own link to come back
// by, and their channels (docs/chat.md, Guests). Loaded only for somebody who opens one.
const guest = guestRoute(window.location.pathname);
const ChatGuestPage = lazy(() => import("./ChatGuestPage"));

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    {shared ? (
      <SharedPage token={shared[1]} />
    ) : guest ? (
      <Suspense>
        <ChatGuestPage route={guest} />
      </Suspense>
    ) : (
      <App />
    )}
  </StrictMode>,
);
