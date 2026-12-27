import { useSyncExternalStore } from "react";
import type { CSSProperties, ReactNode } from "react";
import { Eye, EyeOff } from "lucide-react";
import { daysBetween, today } from "./calendarTime";
import { dayName } from "./days";
import { CANT, MINUTE, useRead } from "./homeRead";
import type { HomeFacts, WidgetProps } from "./HomeWidgets";
import { cover, isCovered, money, readLinc, readLincTransactions, subscribeCovered } from "./lincApi";
import type { LincAnswer, LincSummary } from "./lincApi";

/** Ask Linc's L: by itself on its own green, and on a square of that green anywhere else. */
export const LincMark = ({ plain = false }: { plain?: boolean }) =>
  plain ? (
    <svg className="linc-mark" width="12" height="17" viewBox="0 0 36 50.6" aria-hidden="true">
      <path d="M0 0H10.9V41.5H36V50.6H0Z" />
    </svg>
  ) : (
    <svg className="linc-mark" width="20" height="20" viewBox="0 0 100 100" aria-hidden="true">
      <rect width="100" height="100" rx="22" />
      <path d="M32 25H42.9V66.5H68V75.6H32Z" />
    </svg>
  );

/** What the Ask Linc one of them is for says, and nothing another said, or that it said before its key was changed. */
function useLinc<T>(facts: HomeFacts, linc: string | null, read: (id: string, signal: AbortSignal) => Promise<LincAnswer<T>>) {
  const asked = `${facts.lincChanged} ${linc}`;
  const { answer, failed } = useRead(
    async (signal) => ({ asked, answer: linc === null ? ({ state: "unset", said: null } as LincAnswer<T>) : await read(linc, signal) }),
    asked, 10 * MINUTE, facts.onSignedOut,
  );
  return { answer: answer?.asked === asked ? answer.answer : null, failed };
}

/** What it's called, once there's another it could be mistaken for. */
const calledOf = (facts: HomeFacts, linc: string | null, answer: LincAnswer<unknown> | null) =>
  answer?.called !== undefined ? answer.called
    : facts.lincs.length > 1 ? (facts.lincs.find((each) => each.id === linc)?.name ?? null) : null;

const useCovered = (userId: string) => useSyncExternalStore(subscribeCovered, () => isCovered(userId));

function Cover({ userId }: { userId: string }) {
  const covered = useCovered(userId);
  const Icon = covered ? EyeOff : Eye;
  return (
    <button
      type="button" className="linc-cover" aria-pressed={covered} aria-label="Hide amounts" title={covered ? "Show amounts" : "Hide amounts"}
      onClick={() => cover(userId, !covered)}
    >
      <Icon size={18} aria-hidden="true" />
    </button>
  );
}

/** What there is instead of anything to show: why, and how to put it right. Null while there's something. */
function instead(answer: LincAnswer<unknown> | null, failed: boolean, nothing: string, onConnect: (again: boolean) => void): ReactNode {
  if (!answer) return failed ? <p>{CANT}</p> : <p />;
  if (answer.state === "ready") return null;
  if (answer.state === "empty") return <p>{nothing}</p>;
  if (answer.state === "unverified") return <p>Verify your email address in Ask Linc.</p>;
  const again = answer.state === "refused";
  return (
    <div className="linc-connect">
      {again && <p>Ask Linc didn’t accept the key.</p>}
      <button type="button" onClick={() => onConnect(again)}>{again ? "Connect again" : "Connect"}</button>
    </div>
  );
}

/** What it is, with whose it is under that: Ask Linc's, and which one's where there are several. */
const Heading = ({ plain, called, children }: { plain?: boolean; called: string | null; children: string }) => {
  const from = children === "Ask Linc" ? null : "Ask Linc";
  return (
    <h2>
      <a href="https://asklinc.com/finances" target="_blank" rel="noreferrer">
        <LincMark plain={plain} />
        <span className="linc-title">
          <span>{children}</span>{" "}
          {(from || called) && (
            <span className={`linc-called${from && called ? " both" : ""}`} title={called ?? undefined}>
              {from && <span>{from}{called && " ·"}</span>}{" "}
              {called}
            </span>
          )}
        </span>
      </a>
    </h2>
  );
};

const monthDay = (day: Date) =>
  day.toLocaleDateString(undefined, { month: "short", day: "numeric", ...(day.getFullYear() !== new Date().getFullYear() && { year: "numeric" }) });
const asOf = (old: string) => `As of ${monthDay(new Date(old))}`;
/** When it was last read, where it couldn't be since. That's never more than an hour ago. */
const cachedNote = (cachedAt?: string | null) => cachedAt
  ? `Not refreshed since ${new Date(cachedAt).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" })}`
  : null;

const listed = (words: string[]) => new Intl.ListFormat(undefined, { type: "conjunction" }).format(words);

/** Under net worth: what has to be known to read it rightly, or else how far it's come. */
function underneath(said: LincSummary, covered: boolean, cachedAt?: string | null): string {
  const notes = [
    cachedNote(cachedAt),
    said.leavesOut.length > 0 && `Leaves out ${listed(said.leavesOut)}`,
    said.missing && "May be missing accounts",
    said.old && asOf(said.old),
    said.reconnect && "Reconnect a bank",
  ].filter(Boolean);
  if (notes.length > 0) return notes.join(" · ");
  if (!said.change || covered) return "";
  const { amount, days } = said.change;
  const since = days === 1 ? "since yesterday" : `in ${days} days`;
  if (Math.round(amount) === 0) return `No change ${since}`;
  return `${amount > 0 ? "Up" : "Down"} ${money(Math.abs(amount), said.currency)} ${since}`;
}

/** Net worth day by day, in however much room there is. Each day's where it falls, so one that's missing is a gap. */
function Line({ points }: { points: LincSummary["points"] }) {
  if (points.length < 2) return null;
  const across = daysBetween(points[0].day, points.at(-1)!.day);
  const worths = points.map((point) => point.netWorth);
  const least = Math.min(...worths);
  const range = Math.max(...worths) - least;
  const at = points.map(({ day, netWorth }) =>
    `${((daysBetween(points[0].day, day) / across) * 100).toFixed(2)} ${(range === 0 ? 50 : 92 - ((netWorth - least) / range) * 86).toFixed(2)}`);
  return (
    <svg className="linc-line" viewBox="0 0 100 100" preserveAspectRatio="none" role="img" aria-label={`Net worth over ${across} days`}>
      <path className="under" d={`M${at.join("L")}L100 100L0 100Z`} />
      <path className="over" d={`M${at.join("L")}`} />
    </svg>
  );
}

const Amount = ({ amount, currency, covered, ...how }: { amount: number | null; currency: string | null; covered: boolean; cents?: boolean; signed?: boolean }) =>
  amount === null ? <strong aria-label="Not known">—</strong>
    : covered ? <strong aria-label="Hidden">{money(amount, currency, { covered })}</strong> : <strong>{money(amount, currency, how)}</strong>;

function NetWorth({ size, facts, linc, onChooseLinc, heading }: WidgetProps & { heading: string }) {
  const { answer, failed } = useLinc(facts, linc, readLinc);
  const called = calledOf(facts, linc, answer);
  const covered = useCovered(facts.userId);
  const other = instead(answer, failed, "No accounts in Ask Linc yet", onChooseLinc);
  const said = answer?.said;
  if (other || !said)
    return (
      <div className={`home-card home-linc ${size}`}>
        <Heading plain called={called}>{heading}</Heading>
        {other}
      </div>
    );
  const words = underneath(said, covered, answer?.cachedAt);
  const length = said.netWorth === null ? 1 : money(said.netWorth, said.currency, { covered }).length;
  return (
    <div className={`home-card home-linc ${size}`}>
      <div className="linc-head">
        <Heading plain called={called}>Net worth</Heading>
        <Cover userId={facts.userId} />
      </div>
      <div className="linc-now">
        <div className="linc-worth">
          <span className="linc-number" style={{ "--letters": length } as CSSProperties}>
            <Amount amount={said.netWorth} currency={said.currency} covered={covered} />
          </span>
          {words && <span className="linc-words">{words}</span>}
        </div>
        {size !== "small" && <Line points={said.points} />}
      </div>
      {size === "large" && (
        <dl>
          {([["Cash", said.cash], ["Investments", said.investments], ...(said.homeValue === null ? [] : [["Home", said.homeValue]]), ["Debt", said.debt]] as [string, number | null][])
            .map(([name, amount]) => (
              <div key={name}>
                <dt>{name}</dt>
                <dd><Amount amount={amount} currency={said.currency} covered={covered} /></dd>
              </div>
            ))}
        </dl>
      )}
    </div>
  );
}

/** Net worth, how it's been going, and what it's made of. */
export const LincWidget = (props: WidgetProps) => <NetWorth {...props} heading="Ask Linc" />;

export const NetWorthWidget = (props: WidgetProps) => <NetWorth {...props} heading="Net worth" />;

/** How many rows there's room for, which is one fewer under a line about them. */
const rows = (size: string, status: string | null) => (size === "large" ? 5 : 2) - (status ? 1 : 0);

/** A list from Ask Linc on a card like Uncloud's own. */
function MoneyList({ size, userId, name, called, note, status, other, children }: {
  size: string;
  userId: string;
  name: string;
  /** Which Ask Linc it's from, where there are several. */
  called: string | null;
  note: string | null;
  /** What has to be known to read them rightly, on a line of its own. */
  status: string | null;
  /** What there is instead of the list. */
  other: ReactNode;
  children: ReactNode;
}) {
  return (
    <div className={`home-card home-listed home-linc-list ${size}`}>
      <div className="linc-head">
        <Heading called={called}>{name}</Heading>
        {!other && note && <span className="home-more">{note}</span>}
        {!other && <Cover userId={userId} />}
      </div>
      {status && <p className="linc-list-status">{status}</p>}
      {other ? <div className="linc-instead">{other}</div> : <ul>{children}</ul>}
    </div>
  );
}

function MoneyRow({ name, about, children }: { name: string; about: string; children: ReactNode }) {
  return (
    <li>
      <span className="linc-what">
        <span className="home-words">{name}</span>
        <span className="home-words">{about}</span>
      </span>
      {children}
    </li>
  );
}

const GROUPS: Record<string, string> = { cash: "Cash", investments: "Investments", debt: "Debt" };

/** What's in each account, the most first. */
export function AccountsWidget({ size, facts, linc, onChooseLinc }: WidgetProps) {
  const { answer, failed } = useLinc(facts, linc, readLinc);
  const covered = useCovered(facts.userId);
  const accounts = [...(answer?.said?.accounts ?? [])].sort((one, other) => (other.balance ?? -Infinity) - (one.balance ?? -Infinity) || 0);
  const { missing = false } = answer?.said ?? {};
  // One that's old says so on its own row.
  const status = [cachedNote(answer?.cachedAt), missing && accounts.length > 0 && "May be missing accounts"].filter(Boolean).join(" · ") || null;
  const shown = accounts.slice(0, rows(size, status));
  const count = answer?.said?.accountCount ?? accounts.length;
  const nothing = "No accounts in Ask Linc yet";
  return (
    <MoneyList
      size={size} userId={facts.userId} name="Accounts" called={calledOf(facts, linc, answer)}
      note={count > shown.length ? `${count - shown.length} more` : null}
      status={status}
      other={instead(answer, failed, nothing, onChooseLinc) ?? (accounts.length === 0 ? <p>{missing ? CANT : nothing}</p> : null)}
    >
      {shown.map((each, index) => (
        <MoneyRow
          key={each.id || index}
          name={each.name ?? each.institution ?? "Account"}
          about={[GROUPS[each.group] ?? "Other", each.old && asOf(each.old)].filter(Boolean).join(" · ")}
        >
          <Amount amount={each.balance} currency={each.currency} covered={covered} />
        </MoneyRow>
      ))}
    </MoneyList>
  );
}

/** What's come in and gone out, the newest first. */
export function TransactionsWidget({ size, facts, linc, onChooseLinc }: WidgetProps) {
  const { answer, failed } = useLinc(facts, linc, readLincTransactions);
  const covered = useCovered(facts.userId);
  const transactions = answer?.said?.transactions ?? [];
  const nothing = "No transactions in Ask Linc yet";
  const now = today();
  const { old = null, missing = false } = answer?.said ?? {};
  const cached = cachedNote(answer?.cachedAt);
  const about = [missing && transactions.length > 0 && "Some may be missing", old && asOf(old)].filter(Boolean);
  // There's room for one of those beside the heading.
  const note = !cached && about.length === 1 ? about[0] || null : null;
  const status = note ? null : [cached, ...about].filter(Boolean).join(" · ") || null;
  return (
    <MoneyList
      size={size} userId={facts.userId} name="Transactions" called={calledOf(facts, linc, answer)}
      note={note}
      status={status}
      other={instead(answer, failed, nothing, onChooseLinc) ?? (transactions.length === 0 ? <p>{missing ? CANT : nothing}</p> : null)}
    >
      {transactions.slice(0, rows(size, status)).map((each, index) => {
        const away = daysBetween(now, each.day);
        return (
          <MoneyRow
            key={each.id || index}
            name={each.name ?? "Transaction"}
            about={[away === 0 || away === -1 ? dayName(each.day, now) : monthDay(new Date(`${each.day}T12:00:00`)), each.category].filter(Boolean).join(" · ")}
          >
            <Amount amount={each.amount} currency={each.currency} covered={covered} cents signed />
          </MoneyRow>
        );
      })}
    </MoneyList>
  );
}
