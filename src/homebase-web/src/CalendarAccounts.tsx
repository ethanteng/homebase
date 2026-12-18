import { useCallback, useEffect, useId, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { Check, ChevronDown, ChevronRight, LoaderCircle, Plus } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import { accountTitle, CALENDAR_COLORS, calendarMark, COLORS_IN_ORDER, copyWords, isOwn } from "./calendarApi";
import type { CalendarAccount, CalendarColor, CalendarGroup, CalendarProvider, CalendarView, GoogleStart, WeekStart } from "./calendarApi";
import { AskDisconnect, KeepRows } from "./CalendarKeeping";
import CalendarSheet from "./CalendarSheet";
import { ReminderChoice } from "./ReminderFields";
import type { MailAccount } from "./mailApi";

type Choice = Partial<Pick<CalendarView, "shown" | "busy" | "color">>;

/** What's being connected: something new, or an account its provider stopped taking what Uncloud had for. */
export interface Connecting {
  again?: CalendarAccount;
}

const colorName = (color: CalendarColor) => color.charAt(0).toUpperCase() + color.slice(1);

function Switch({ on, label, onChange }: { on: boolean; label: string; onChange: () => void }) {
  return <button type="button" role="switch" className="switch" aria-checked={on} aria-label={label} onClick={onChange} />;
}

/** A calendar's color, which opens the rest there are to choose another. */
function ColorChoice({ calendar, onChoose }: { calendar: CalendarView; onChoose: (choice: Choice) => void }) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const shown = calendarMark(calendar.color);
  useEffect(() => {
    if (!open) return;
    wrap.current?.querySelector<HTMLInputElement>("input:checked")?.focus();
    const away = (event: Event) => {
      if (!wrap.current?.contains(event.target as Node)) setOpen(false);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      setOpen(false);
      button.current?.focus();
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", escape);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", escape);
    };
  }, [open]);
  return (
    <span className="calendar-color" ref={wrap}>
      <button
        ref={button}
        type="button"
        className="calendar-color-button"
        aria-expanded={open}
        aria-label={`Color of ${calendar.name}: ${colorName(CALENDAR_COLORS[shown])}`}
        onClick={() => setOpen((was) => !was)}
      >
        <span className={`account-mark m${shown}`} aria-hidden="true" />
        <ChevronDown size={14} aria-hidden="true" />
      </button>
      {open && (
        <span className="calendar-colors" role="radiogroup" aria-label={`Color of ${calendar.name}`}>
          {COLORS_IN_ORDER.map((color) => (
            <label key={color} className="mail-color-swatch" title={colorName(color)}>
              <input
                type="radio"
                name={`calendar-color-${calendar.id}`}
                checked={color === CALENDAR_COLORS[shown]}
                onChange={() => onChoose({ color })}
                // Chosen with a click, it's done with; with the arrows, they may be on their way to another.
                onClick={(event) => event.detail > 0 && setOpen(false)}
                aria-label={colorName(color)}
              />
              <span className={`account-mark m${calendarMark(color)}`} aria-hidden="true">
                {color === CALENDAR_COLORS[shown] && <Check size={14} strokeWidth={3} />}
              </span>
            </label>
          ))}
        </span>
      )}
    </span>
  );
}

/**
 * Calendar › Accounts (docs/calendar.md, The web app): the person's own Uncloud calendar, then every account they've
 * connected, each with how its copy is getting on and its calendars: their colors, whether they're shown, and whether
 * they count as busy. With their own is how long before a new event they're reminded of it. Under them all, the day the person's weeks start on.
 */
export function CalendarAccountsPage({
  accounts,
  groups,
  problem,
  onChoose,
  onConnect,
  first,
  onWeekStart,
  reminders,
  onReminders,
  onKept,
  onDisconnected,
  onError,
}: {
  accounts: CalendarAccount[] | null;
  groups: readonly CalendarGroup[];
  problem: ReactNode;
  onChoose: (calendar: number, choice: Choice) => void;
  onConnect: (connecting: Connecting) => void;
  /** The day weeks start on now, 0 for Sunday, whether chosen or as the browser's language has it. */
  first: number;
  onWeekStart: (day: Exclude<WeekStart, null>) => void;
  /** How many minutes before a new event they're reminded of it; none for not at all. Undefined while the host can't say. */
  reminders: readonly number[] | undefined;
  onReminders: (reminders: number[]) => void;
  /** What becomes of an account's events has been changed. */
  onKept: (account: CalendarAccount) => void;
  onDisconnected: (said: string) => void;
  onError: (failure: unknown) => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const own = groups.find(isOwn)?.calendars[0];

  const [leaving, setLeaving] = useState<{ account: CalendarAccount; title: string } | null>(null);
  async function disconnect(account: CalendarAccount, title: string) {
    setLeaving(null);
    setBusy(account.id);
    try {
      await api(`/calendar/accounts/${account.id}`, { method: "DELETE" });
      onDisconnected(`${title} is disconnected.`);
    } catch (failure) {
      onError(failure);
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="calendar-accounts">
      <div className="page-heading">
        <h1>Accounts</h1>
        <button type="button" className="button primary" onClick={() => onConnect({})}>
          <Plus size={18} aria-hidden="true" />
          Connect
        </button>
      </div>
      {problem}
      {accounts === null && !problem && (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={24} />
          Loading…
        </div>
      )}
      {accounts !== null && own && (
        <section className="calendar-account calendar-own" aria-label={own.name}>
          <table>
            <thead>
              <tr>
                <th />
                <th scope="col">Shown</th>
                <th scope="col">Busy</th>
                <th />
              </tr>
            </thead>
            <tbody>
              <tr>
                <th scope="row">
                  <span className="calendar-name">
                    <ColorChoice calendar={own} onChoose={(choice) => onChoose(own.id, choice)} />
                    <h2>{own.name}</h2>
                  </span>
                </th>
                <td>
                  <Switch on={own.shown} label={`Show ${own.name}`} onChange={() => onChoose(own.id, { shown: !own.shown })} />
                </td>
                <td colSpan={2}>
                  <Switch on={own.busy} label={`${own.name} counts as busy`} onChange={() => onChoose(own.id, { busy: !own.busy })} />
                </td>
              </tr>
            </tbody>
          </table>
          {reminders && (
            <div className="calendar-keep-row">
              <div>
                <span>Remind me about new events</span>
              </div>
              <ReminderChoice label="Remind me about new events" minutes={reminders[0] ?? null} onChange={(minutes) => onReminders(minutes === null ? [] : [minutes])} />
            </div>
          )}
        </section>
      )}
      {accounts?.map((account) => {
        const calendars = groups.find((group) => group.id === account.id)?.calendars ?? [];
        const title = accountTitle(account, calendars);
        const { state } = account.copy;
        return (
          <section key={account.id} className="calendar-account" aria-label={title}>
            <table>
              <thead>
                <tr>
                  <th scope="col">
                    <h2>{title}</h2>
                    <span className={`calendar-copy${state === "failed" || state === "signin" ? " problem" : ""}`}>
                      {/* What went wrong says whose it is already. */}
                      <span>{account.copy.problem ?? `${account.providerName} · ${copyWords(account.copy)}`}</span>
                      {state === "signin" && (
                        <button type="button" className="link-button" onClick={() => onConnect({ again: account })}>
                          Connect again
                        </button>
                      )}
                    </span>
                  </th>
                  <th scope="col">{calendars.length > 0 && "Shown"}</th>
                  <th scope="col">{calendars.length > 0 && "Busy"}</th>
                  <th>
                    <button
                      type="button"
                      className="row-action danger"
                      disabled={busy === account.id}
                      aria-label={`Disconnect ${title}`}
                      onClick={() => setLeaving({ account, title })}
                    >
                      Disconnect
                    </button>
                  </th>
                </tr>
              </thead>
              <tbody>
                {calendars.map((calendar) => (
                  <tr key={calendar.id}>
                    <th scope="row">
                      <span className="calendar-name">
                        <ColorChoice calendar={calendar} onChoose={(choice) => onChoose(calendar.id, choice)} />
                        <span>
                          {calendar.name}
                          {calendar.problem && <span className="calendar-problem">{calendar.problem}</span>}
                        </span>
                      </span>
                    </th>
                    <td>
                      <Switch on={calendar.shown} label={`Show ${calendar.name}`} onChange={() => onChoose(calendar.id, { shown: !calendar.shown })} />
                    </td>
                    <td colSpan={2}>
                      <Switch
                        on={calendar.busy}
                        label={`${calendar.name} counts as busy`}
                        onChange={() => onChoose(calendar.id, { busy: !calendar.busy })}
                      />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            {account.keeping && state !== "starting" && state !== "copying" && (
              <KeepRows account={{ ...account, keeping: account.keeping }} onChanged={onKept} onError={onError} />
            )}
          </section>
        );
      })}
      {leaving && <AskDisconnect {...leaving} onDisconnect={() => void disconnect(leaving.account, leaving.title)} onClose={() => setLeaving(null)} />}
      {accounts !== null && (
        <section className="calendar-account calendar-preference">
          <h2 id="calendar-week-start">Week starts on</h2>
          <div className="calendar-views" role="group" aria-labelledby="calendar-week-start">
            <button type="button" aria-pressed={first === 0} onClick={() => onWeekStart("sunday")}>
              Sunday
            </button>
            <button type="button" aria-pressed={first === 1} onClick={() => onWeekStart("monday")}>
              Monday
            </button>
          </div>
        </section>
      )}
    </div>
  );
}

/** What each service is called where one is chosen, shorter than its whole name. */
export const SERVICES: Record<string, string> = {
  google: "Google",
  icloud: "iCloud",
  fastmail: "Fastmail",
  zoho: "Zoho",
  proton: "Proton",
  feed: "A calendar’s link",
  custom: "Another server",
};
/** The order they're offered in: the last two are for what the rest don't cover. */
const ORDER = ["google", "icloud", "fastmail", "zoho", "proton", "custom", "feed"];

const isGoogle = (provider: CalendarProvider) => provider.kind === "google";

/** Opens a tab while the click that asked for it is still in hand, to point at Google once the host says where. */
function claimTab() {
  const tab = window.open("", "_blank");
  if (tab)
    try {
      tab.opener = null;
    } catch {
      // Some browsers refuse this; the tab is going to Google either way.
    }
  return tab;
}

/**
 * Connecting a calendar (docs/calendar.md, Connecting calendars): the service, then what that one needs. An
 * account its provider stopped taking what Uncloud had for goes straight to its own.
 */
export function ConnectCalendar({
  connecting,
  accounts,
  onConnected,
  onClose,
  onSignedOut,
}: {
  connecting: Connecting;
  accounts: readonly CalendarAccount[];
  onConnected: (account: CalendarAccount) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const { again } = connecting;
  const [providers, setProviders] = useState<CalendarProvider[] | null>(null);
  const [chosen, setChosen] = useState<string | null>(again?.provider ?? null);
  const [google, setGoogle] = useState<GoogleStart | null>(null);
  const [error, setError] = useState("");

  const fail = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Couldn’t connect that calendar.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    const controller = new AbortController();
    api<CalendarProvider[]>("/calendar/providers", { signal: controller.signal })
      .then(setProviders)
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) fail(failure);
      });
    return () => controller.abort();
  }, [fail]);

  // Only the newest sign-in asked for is waited on, and its tab is the only one pointed anywhere.
  const starts = useRef(0);
  async function signIn() {
    const mine = ++starts.current;
    const tab = claimTab();
    setChosen("google");
    setError("");
    try {
      const start = await api<GoogleStart>("/calendar/accounts/google", { method: "POST", body: JSON.stringify({ app: "desktop" }) });
      if (mine !== starts.current) {
        tab?.close();
        return;
      }
      setGoogle(start);
      if (tab && !tab.closed) tab.location.replace(start.url);
    } catch (failure) {
      tab?.close();
      if (mine === starts.current) fail(failure);
    }
  }

  const back = again
    ? undefined
    : () => {
        starts.current += 1;
        setGoogle(null);
        setChosen(null);
        setError("");
      };
  const provider = providers?.find((each) => each.id === chosen) ?? null;
  const offered = ORDER.map((id) => providers?.find((each) => each.id === id)).filter(
    (each): each is CalendarProvider => each !== undefined && (!isGoogle(each) || (each.ready && each.apps?.includes("desktop") !== false)),
  );
  const title = provider ? (SERVICES[provider.id] ?? provider.name) : "Connect a calendar";

  return (
    <CalendarSheet title={title} className="calendar-connect" onClose={onClose}>
      {providers === null && !error ? (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={22} />
          Loading…
        </div>
      ) : provider === null ? (
        <ul className="calendar-services">
          {offered.map((each) => (
            <li key={each.id}>
              <button
                type="button"
                onClick={() => {
                  if (isGoogle(each)) void signIn();
                  else setChosen(each.id);
                }}
              >
                {SERVICES[each.id] ?? each.name}
                <ChevronRight size={20} aria-hidden="true" />
              </button>
            </li>
          ))}
        </ul>
      ) : isGoogle(provider) ? (
        <GoogleStep start={google} onOpen={() => void signIn()} onBack={back} onConnected={onConnected} onError={fail} onBusy={() => setError("")} />
      ) : (
        <ServiceForm
          key={provider.id}
          provider={provider}
          again={again}
          accounts={accounts}
          // A refusal says it again, and it's said once.
          hint={!error.includes(provider.hint)}
          onBack={back}
          onConnected={onConnected}
          onError={fail}
          onBusy={() => setError("")}
        />
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
    </CalendarSheet>
  );
}

/** How often the host is asked whether a sign-in has been finished somewhere else. */
const ASK_EVERY = 2000;

/**
 * Signing in through Google, which goes on in a tab of its own. It finishes by itself where something on this
 * computer catches it: the host, if this is it, or the Uncloud app. Anywhere else the tab ends on a page that
 * won't open, whose address is pasted here.
 */
function GoogleStep({
  start,
  onOpen,
  onBack,
  onConnected,
  onError,
  onBusy,
}: {
  start: GoogleStart | null;
  onOpen: () => void;
  onBack?: () => void;
  onConnected: (account: CalendarAccount) => void;
  onError: (failure: unknown) => void;
  onBusy: () => void;
}) {
  const id = useId();
  const [address, setAddress] = useState("");
  const [busy, setBusy] = useState(false);
  // Connected once, whichever of the two hears of it first.
  const done = useRef(false);
  const finished = useRef<(account: CalendarAccount) => void>(() => {});
  finished.current = (account) => {
    if (done.current) return;
    done.current = true;
    onConnected(account);
  };
  const failed = useRef(onError);
  failed.current = onError;

  const state = start?.state;
  useEffect(() => {
    if (!state) return;
    const controller = new AbortController();
    const timer = window.setInterval(() => {
      api<{ account: CalendarAccount | null }>(`/calendar/accounts/google/${encodeURIComponent(state)}`, { signal: controller.signal })
        .then((answer) => {
          if (answer.account && !controller.signal.aborted) finished.current(answer.account);
        })
        .catch((failure: unknown) => {
          if (controller.signal.aborted) return;
          // Expired: there's nothing to wait for. Anything else is the host out of reach for a moment.
          if (failure instanceof SignedOutError || (failure instanceof ProblemError && failure.status === 404)) {
            window.clearInterval(timer);
            failed.current(failure);
          }
        });
    }, ASK_EVERY);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, [state]);

  async function finish(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    onBusy();
    try {
      finished.current(
        await api<CalendarAccount>("/calendar/accounts/google/finish", {
          method: "POST",
          body: JSON.stringify({ address: address.trim(), state }),
        }),
      );
    } catch (failure) {
      if (!done.current) onError(failure);
    } finally {
      setBusy(false);
    }
  }

  // Connecting one again starts here, where a tab can only be opened with a click.
  if (!start)
    return (
      <div className="calendar-form-actions">
        <button type="button" className="button primary" onClick={onOpen}>
          Sign in with Google
        </button>
        {onBack && (
          <button type="button" className="button secondary" onClick={onBack}>
            Back
          </button>
        )}
      </div>
    );
  return (
    <form className="calendar-form" onSubmit={(event) => void finish(event)}>
      <p>
        <a href={start.url} target="_blank" rel="noopener noreferrer">
          Open Google sign-in
        </a>{" "}
        if a tab didn’t open. If the tab ends on a page that won’t load, copy that page’s address and paste it here.
      </p>
      <div className="field">
        <label htmlFor={id}>Address</label>
        <input
          id={id}
          className="path-input"
          value={address}
          onChange={(event) => setAddress(event.target.value)}
          placeholder="http://127.0.0.1…"
          autoCapitalize="none"
          autoCorrect="off"
          spellCheck={false}
          autoComplete="off"
          autoFocus
          required
        />
      </div>
      <div className="calendar-form-actions">
        <button className="button primary" disabled={busy}>
          {busy && <LoaderCircle className="spin" size={16} />}
          {busy ? "Signing in…" : "Connect"}
        </button>
        <button type="button" className="button secondary" onClick={onOpen}>
          Start a new sign-in
        </button>
      </div>
    </form>
  );
}

/** A hint as the host words it, with the page it names to make a password on opening from it. */
function Hint({ text }: { text: string }) {
  const [before, after] = text.split("account.apple.com");
  if (after === undefined) return text;
  return (
    <>
      {before}
      <a href="https://account.apple.com/" target="_blank" rel="noopener noreferrer">
        account.apple.com
      </a>
      {after}
    </>
  );
}

/** Mail's accounts at the same service, to start an address from. Not their passwords, which may be for mail alone. */
function useMailAddresses(provider: CalendarProvider) {
  const [addresses, setAddresses] = useState<string[]>([]);
  useEffect(() => {
    if (provider.kind !== "caldav" || provider.id === "custom") return;
    const controller = new AbortController();
    api<MailAccount[]>("/mail/accounts", { signal: controller.signal })
      .then((accounts) => setAddresses(accounts.filter((account) => account.provider === provider.id).map((account) => account.address)))
      .catch(() => {
        // No Mail for this person, or an older host: nothing to start from.
      });
    return () => controller.abort();
  }, [provider]);
  return addresses;
}

/** An address and app password for a CalDAV service, or a calendar's link. */
function ServiceForm({
  provider,
  again,
  accounts,
  hint,
  onBack,
  onConnected,
  onError,
  onBusy,
}: {
  provider: CalendarProvider;
  again?: CalendarAccount;
  accounts: readonly CalendarAccount[];
  /** Whether to say what the service wants to connect. */
  hint: boolean;
  onBack?: () => void;
  onConnected: (account: CalendarAccount) => void;
  onError: (failure: unknown) => void;
  onBusy: () => void;
}) {
  const id = useId();
  const custom = provider.id === "custom";
  const feed = provider.kind === "feed";
  // Zoho answers at another address in each part of the world.
  const asksServer = custom || provider.id === "zoho";
  const usual = provider.server ?? "";
  const [address, setAddress] = useState<string | null>(again && !feed ? again.address : null);
  const [password, setPassword] = useState("");
  const [server, setServer] = useState(again?.server ?? usual);
  // Its own only where it isn't the address, which an account at a service Uncloud knows can have too, if its server was
  // typed in when it was first connected.
  const saved = again?.username && again.username !== again.address ? again.username : "";
  const asksUsername = custom || saved !== "";
  const [username, setUsername] = useState(saved);
  const [link, setLink] = useState("");
  const [name, setName] = useState(again?.name ?? "");
  const [busy, setBusy] = useState(false);
  const mail = useMailAddresses(provider);
  const offered = mail.filter((each) => !accounts.some((account) => account.address.toLowerCase() === each.toLowerCase()));
  const shown = address ?? offered[0] ?? "";

  async function connect(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    onBusy();
    try {
      onConnected(
        await api<CalendarAccount>("/calendar/accounts", {
          method: "POST",
          body: JSON.stringify(
            feed
              ? { provider: provider.id, link: link.trim(), name: name.trim() || undefined }
              : {
                  provider: provider.id,
                  address: shown.trim(),
                  password,
                  // One connected again is the same one only from the same place.
                  server: (asksServer ? server.trim() !== usual && server.trim() : again?.server) || undefined,
                  username: (asksUsername && username.trim()) || undefined,
                },
          ),
        }),
      );
    } catch (failure) {
      onError(failure);
    } finally {
      setBusy(false);
    }
  }

  const field = (
    key: string,
    label: string,
    value: string,
    change: (value: string) => void,
    { type = "text", required = true, help, focus = false }: { type?: string; required?: boolean; help?: ReactNode; focus?: boolean } = {},
  ) => (
    <div className="field">
      <label htmlFor={`${id}-${key}`}>{label}</label>
      <input
        id={`${id}-${key}`}
        className="path-input"
        type={type}
        value={value}
        onChange={(event) => change(event.target.value)}
        list={key === "address" && offered.length > 1 ? `${id}-mail` : undefined}
        autoCapitalize="none"
        spellCheck={false}
        autoComplete="off"
        required={required}
        autoFocus={focus}
        aria-describedby={help ? `${id}-${key}-help` : undefined}
      />
      {help && (
        <p id={`${id}-${key}-help`} className="field-help">
          {help}
        </p>
      )}
    </div>
  );

  return (
    <form className="calendar-form" onSubmit={(event) => void connect(event)}>
      {feed ? (
        <>
          {field("link", "Link", link, setLink, { help: hint && provider.hint, focus: true })}
          {field("name", "Name (optional)", name, setName, { required: false })}
        </>
      ) : (
        <>
          {field("address", "Email address", shown, setAddress, { type: "email", focus: !shown })}
          {offered.length > 1 && (
            <datalist id={`${id}-mail`}>
              {offered.map((each) => (
                <option key={each} value={each} />
              ))}
            </datalist>
          )}
          {field("password", custom ? "Password" : "App password", password, setPassword, {
            type: "password",
            focus: shown !== "" && address === (again?.address ?? null),
            help: !custom && hint && <Hint text={provider.hint} />,
          })}
          {asksServer && field("server", "Server", server, setServer)}
          {asksUsername && field("username", "Username, if it isn’t the address", username, setUsername, { required: false })}
        </>
      )}
      <div className="calendar-form-actions">
        <button className="button primary" disabled={busy}>
          {busy && <LoaderCircle className="spin" size={16} />}
          {busy ? "Connecting…" : "Connect"}
        </button>
        {onBack && (
          <button type="button" className="button secondary" onClick={onBack}>
            Back
          </button>
        )}
      </div>
    </form>
  );
}
