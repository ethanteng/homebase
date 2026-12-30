import { StrictMode } from "react";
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
import Later, { later } from "./Later";
import SharedPage from "./SharedPage";
import { guestRoute } from "./chatGuestRoute";
import { bookingRoute } from "./bookingApi";
import { callRoute } from "./callApi";
import { isConnectRoute } from "./appsApi";
import { applyTheme, savedTheme } from "./theme";
import "./styles.css";

// Before the first paint, so somebody who chose dark doesn't get a flash of light first.
applyTheme(savedTheme());

// A link somebody shared is its own page, for whoever has it, with or without an account here.
const shared = /^\/s\/([A-Za-z0-9_-]+)\/?$/.exec(window.location.pathname);
// So is Chat for a guest, asked into a channel by link: an invitation, their own link to come back
// by, and their channels (docs/chat.md, Guests). Loaded only for somebody who opens one.
const guest = guestRoute(window.location.pathname);
const ChatGuestPage = later(() => import("./ChatGuestPage"));
// And somebody's booking pages, with a booker's own link to what they booked (docs/calendar.md, Booking links).
const booking = bookingRoute(window.location.pathname);
const BookPage = later(() => import("./BookPage"));
// And a call's, which is where everybody on one is, whoever they are (docs/calls.md).
const call = callRoute(window.location.pathname);
const CallPage = later(() => import("./CallPage"));
// And an app asking to read somebody's mail, who may have to sign in first (docs/connected-apps.md, Connecting).
const ConnectPage = later(() => import("./ConnectPage"));

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    {shared ? (
      <SharedPage token={shared[1]} />
    ) : guest ? (
      <Later>
        <ChatGuestPage route={guest} />
      </Later>
    ) : booking ? (
      <Later>
        <BookPage route={booking} />
      </Later>
    ) : call ? (
      <Later>
        <CallPage route={call} />
      </Later>
    ) : isConnectRoute(window.location.pathname) ? (
      <Later>
        <ConnectPage />
      </Later>
    ) : (
      <App />
    )}
  </StrictMode>,
);
