// The operator's page: install codes for the Mac app, with every one made and whether it has been
// redeemed, and, on a tab of their own, invites to Uncloud Backup. It talks only
// to this service, with the operator token typed into it, which it keeps in this page while it's
// open and nowhere else: not in storage, not in the address. Everything it shows is set as text,
// never as markup.

const $ = (id) => document.getElementById(id);
const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
// For the message another household gets, who may not share the operator's day: an hour and a zone.
const expiry = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });
// The Mac app, as the purchase email links it (api/stripe-webhook.js in the landing project).
const DOWNLOADS = {
  arm64: "https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-arm64.dmg",
  x64: "https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-x64.dmg",
};

let token = null;
// A slower list answer must not paint over a newer one, or sign the operator out after they've moved on.
let listEpoch = 0;
let installEpoch = 0;
// Everything that signs the operator out when the token is refused. Each is held while a code is on
// its way to the page, so a refusal elsewhere can't clear it before it's shown. Revoke and Restore
// are made per row; holdSignOuts covers those too, and codeArriving is how one already in flight
// knows not to sign out.
const SIGNS_OUT = ["sign-out", "refresh", "refresh-install", "make", "make-install"];
let codeArriving = false;

class Refused extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

async function call(path, { method = "GET", body } = {}) {
  let response;
  try {
    response = await fetch(path, {
      method,
      cache: "no-store",
      headers: { authorization: `Bearer ${token}`, ...(body ? { "content-type": "application/json" } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
  } catch {
    throw new Refused(0, "Couldn’t reach Uncloud Backup. Check your connection, then try again.");
  }
  const answer = await response.json().catch(() => null);
  if (!response.ok) throw new Refused(response.status, answer?.error?.message ?? `Uncloud Backup answered ${response.status}.`);
  return answer;
}

function say(element, text) {
  element.textContent = text;
  element.hidden = !text;
}

function signIn() {
  $("sign-in").hidden = true;
  $("signed-in").hidden = false;
  $("install-note").focus();
}

/** Back to asking for the token, saying why when there's a reason. */
function signOut(reason = "") {
  token = null;
  listEpoch += 1;
  installEpoch += 1;
  $("token").value = "";
  $("note").value = "";
  $("made").hidden = true;
  $("code").textContent = "";
  $("made-for").textContent = "";
  $("message").value = "";
  $("install-note").value = "";
  $("install-made").hidden = true;
  $("install-code").textContent = "";
  $("install-made-for").textContent = "";
  $("install-message").value = "";
  say($("install-error"), "");
  $("install-codes").querySelector("tbody").replaceChildren();
  $("install-codes").hidden = true;
  $("install-none").hidden = true;
  say($("install-summary"), "");
  selectTab($("tab-install"));
  say($("install-list-error"), "");
  $("invites").querySelector("tbody").replaceChildren();
  $("invites").hidden = true;
  $("none").hidden = true;
  say($("invite-error"), "");
  say($("list-error"), "");
  $("signed-in").hidden = true;
  $("sign-in").hidden = false;
  say($("token-error"), reason);
  $("token").focus();
}

function refusedBecauseOfToken(error) {
  if (error.status !== 401) return false;
  signOut("That operator token doesn’t work any more. Enter the current one.");
  return true;
}

function status(invite) {
  if (invite.state === "used") return `Used ${date.format(new Date(invite.redeemedAt))}`;
  if (invite.state === "expired") return `Expired ${date.format(new Date(invite.expiresAt))}`;
  return `Open until ${date.format(new Date(invite.expiresAt))}`;
}

function render({ invites }) {
  const rows = $("invites").querySelector("tbody");
  rows.replaceChildren(...invites.map((invite) => {
    const row = document.createElement("tr");
    const who = document.createElement("td");
    who.textContent = invite.note || "—";
    if (!invite.note) who.className = "muted";
    const made = document.createElement("td");
    made.textContent = date.format(new Date(invite.createdAt));
    const state = document.createElement("td");
    const badge = document.createElement("span");
    badge.className = `state ${invite.state}`;
    badge.textContent = status(invite);
    state.append(badge);
    row.append(who, made, state);
    return row;
  }));
  $("invites").hidden = invites.length === 0;
  $("none").hidden = invites.length > 0;
}

/** Fetches the list and paints it, unless a newer fetch or a sign-out has since taken over. */
async function listed() {
  const epoch = ++listEpoch;
  try {
    const answer = await call("/api/operator/invites");
    if (epoch !== listEpoch) return false;
    render(answer);
    return true;
  } catch (error) {
    if (epoch !== listEpoch) return false;
    throw error;
  }
}

async function refresh({ keepCode = false } = {}) {
  say($("list-error"), "");
  try {
    await listed();
  } catch (error) {
    // The code is shown only once. Signing out here would hide the one this page just made.
    if (keepCode && error.status === 401) {
      say($("list-error"), "That operator token doesn’t work any more. Copy the code, then enter it again.");
      return;
    }
    if (!refusedBecauseOfToken(error)) say($("list-error"), error.message);
  }
}

const FROM = { purchase: "Purchase", manual: "Made here", unknown: "Not recorded" };
const FROM_DETAIL = {
  purchase: "Emailed with a purchase",
  manual: "Made on this page",
  unknown: "First heard of when the Mac app accepted it: emailed before codes were recorded, or while this service couldn’t be reached",
};

function cell(text, className = "") {
  const td = document.createElement("td");
  td.textContent = text;
  if (className) td.className = className;
  return td;
}

/** A line under a cell's main text: smaller and quieter. */
function under(td, text) {
  const line = document.createElement("span");
  line.className = "under";
  line.textContent = text;
  td.append(line);
}

/** When a code was first redeemed, and how many times, or that it hasn't been. */
function redeemed(made) {
  if (!made.firstUsedAt) return cell("Not yet", "redeemed no");
  const td = cell(date.format(new Date(made.firstUsedAt)), "redeemed yes");
  if (made.uses > 1) under(td, `${made.uses} times, last ${date.format(new Date(made.lastUsedAt))}`);
  return td;
}

function renderInstallCodes({ installCodes }) {
  const rows = $("install-codes").querySelector("tbody");
  rows.replaceChildren(...installCodes.map((made) => {
    const row = document.createElement("tr");
    const code = document.createElement("td");
    const text = document.createElement("code");
    text.className = "listed-code";
    text.textContent = made.code;
    code.append(text);
    // Who it's for: the operator's note, or the buyer's email.
    const who = made.note || made.email;
    const forWhom = cell(who || "—", who ? "" : "muted");
    if (made.session) forWhom.title = `Stripe Checkout Session ${made.session}`;
    // Where it came from, and when.
    const from = document.createElement("td");
    const badge = document.createElement("span");
    badge.className = `source ${made.source}`;
    badge.textContent = FROM[made.source] ?? made.source;
    badge.title = FROM_DETAIL[made.source] ?? "";
    from.append(badge);
    under(from, date.format(new Date(made.createdAt)));
    const status = redeemed(made);
    if (made.revokedAt) {
      row.className = "revoked";
      under(status, `Revoked ${date.format(new Date(made.revokedAt))}`);
      status.lastChild.classList.add("revoked-note");
    }
    const action = document.createElement("td");
    action.className = "row-actions";
    const button = document.createElement("button");
    button.type = "button";
    button.className = "secondary small";
    button.textContent = "Copy";
    button.setAttribute("aria-label", `Copy the code for ${who || "this row"}`);
    button.addEventListener("click", () => copy(button, made.code, () => getSelection().selectAllChildren(text)));
    action.append(button, revokeButton(made, who));
    row.append(code, forWhom, from, status, action);
    return row;
  }));
  const used = installCodes.filter((made) => made.firstUsedAt).length;
  const revoked = installCodes.filter((made) => made.revokedAt).length;
  say($("install-summary"), installCodes.length
    ? `${installCodes.length} ${installCodes.length === 1 ? "code" : "codes"} · ${used} redeemed${revoked ? ` · ${revoked} revoked` : ""}`
    : "");
  $("install-codes").hidden = installCodes.length === 0;
  $("install-none").hidden = installCodes.length > 0;
}

/**
 * Revokes a code, after asking, so the Mac app turns it down from then on; or restores one. Macs
 * already set up with it carry on either way: the code is only asked for at setup.
 */
function revokeButton(made, who) {
  const button = document.createElement("button");
  button.type = "button";
  const revoking = !made.revokedAt;
  button.className = revoking ? "link danger small-text" : "link small-text";
  button.textContent = revoking ? "Revoke" : "Restore";
  button.setAttribute("aria-label", `${button.textContent} the code for ${who || made.code}`);
  // Painted by the refresh that follows making a code, which is still the only copy on screen.
  if (codeArriving) button.disabled = true;
  button.addEventListener("click", async () => {
    if (revoking && !confirm(`Revoke ${made.code}${who ? ` (${who})` : ""}?\n\nThe Mac app will turn it down from now on. Macs already set up with it keep working. You can restore it later.`)) return;
    button.disabled = true;
    button.dataset.busy = "true";
    say($("install-list-error"), "");
    try {
      await call("/api/operator/install-codes", { method: "PATCH", body: { id: made.id, revoked: revoking } });
      await refreshInstallCodes({ keepCode: codeArriving });
    } catch (error) {
      // An invite's code is shown once. Signing out here would hide it before it's copied.
      if (codeArriving && error.status === 401) {
        say($("install-list-error"), "That operator token doesn’t work any more. Copy the code, then enter it again.");
        return;
      }
      if (!refusedBecauseOfToken(error)) say($("install-list-error"), error.message);
    } finally {
      delete button.dataset.busy;
      if (button.isConnected) button.disabled = codeArriving;
    }
  });
  return button;
}

/** Shows one tab's panel and hides the other's. */
function selectTab(tab, { focus = false } = {}) {
  for (const each of document.querySelectorAll('[role="tab"]')) {
    const selected = each === tab;
    each.setAttribute("aria-selected", String(selected));
    each.tabIndex = selected ? 0 : -1;
    $(each.getAttribute("aria-controls")).hidden = !selected;
  }
  if (focus) tab.focus();
}

/** Fetches the install codes and paints them, unless a newer fetch or a sign-out has since taken over. */
async function refreshInstallCodes({ keepCode = false } = {}) {
  const epoch = ++installEpoch;
  say($("install-list-error"), "");
  try {
    const answer = await call("/api/operator/install-codes");
    if (epoch === installEpoch) renderInstallCodes(answer);
  } catch (error) {
    if (epoch !== installEpoch) return;
    // keepCode: this refresh follows making a code. codeArriving: one is on its way, and this refresh
    // belongs to a revoke that must not clear it.
    if ((keepCode || codeArriving) && error.status === 401) {
      say($("install-list-error"), "That operator token doesn’t work any more. Copy the code, then enter it again.");
      return;
    }
    if (!refusedBecauseOfToken(error)) say($("install-list-error"), error.message);
  }
}

/**
 * Holds, or lets go of, everything that could sign the operator out or cover a code before it is
 * on screen. The tabs can cover it too: an invite code is shown only once.
 */
function holdSignOuts(held) {
  codeArriving = held;
  for (const id of SIGNS_OUT) $(id).disabled = held;
  for (const tab of document.querySelectorAll('[role="tab"]')) tab.disabled = held;
  for (const button of document.querySelectorAll("#install-codes button.link")) {
    button.disabled = held || button.dataset.busy === "true";
  }
}

/** What to send whoever the invite is for, in words they can act on. */
function message(invite) {
  return [
    "You’re invited to try Uncloud Backup: an encrypted copy of everyone’s files on your Uncloud, kept somewhere else and updated every night.",
    "",
    `Your invite code: ${invite.code}`,
    "",
    `On your Uncloud, go to Settings → Offsite backup, enter the code and click Join. The code works once, until ${expiry.format(new Date(invite.expiresAt))} UTC.`,
    "",
    "More in the guide: https://uncloud.life/help#offsite-backup",
  ].join("\n");
}

/** What to send whoever an install code is for: where to get the app, and where the code goes. */
function installMessage(code) {
  return [
    `Here’s your install code for Uncloud: ${code}`,
    "",
    "Download Uncloud for your Mac:",
    `Apple silicon (M1 and later): ${DOWNLOADS.arm64}`,
    `Intel Macs: ${DOWNLOADS.x64}`,
    "",
    "Open the download, drag Uncloud onto the Applications folder, then open it from there. Choose Store everyone’s files here, and enter the code when Uncloud asks for it. The setup guide walks you through the rest: https://www.uncloud.life/help#set-up",
    "",
    "Keep this message. The code works again if you set Uncloud up again.",
  ].join("\n");
}

function showInstallMade(code, note) {
  // The other tab may have been opened while this was being made.
  selectTab($("tab-install"));
  $("install-code").textContent = code;
  $("install-made-for").textContent = note ? `for ${note}` : "";
  $("install-message").value = installMessage(code);
  $("install-made").hidden = false;
  $("copy-install-code").focus();
}

function showMade(invite) {
  // Shown only this once, so it has to be the tab on screen.
  selectTab($("tab-invites"));
  $("code").textContent = invite.code;
  $("made-for").textContent = invite.note ? `for ${invite.note}` : "";
  $("message").value = message(invite);
  $("made").hidden = false;
  $("copy-code").focus();
}

/** Copies, and says so on the button; where the browser won't let the page copy, selects the text to copy by hand. */
async function copy(button, text, select) {
  // Remember the resting label. A second click while it says "Copied" would otherwise
  // restore that word and leave the button stuck.
  const label = button.dataset.label ?? button.textContent;
  button.dataset.label = label;
  const ticket = String(Number(button.dataset.ticket ?? 0) + 1);
  button.dataset.ticket = ticket;
  try {
    await navigator.clipboard.writeText(text);
    button.textContent = "Copied";
    setTimeout(() => {
      if (button.dataset.ticket === ticket) button.textContent = label;
    }, 2000);
  } catch {
    if (button.dataset.ticket === ticket) button.textContent = label;
    select();
  }
}

$("token-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = event.submitter;
  button.disabled = true;
  say($("token-error"), "");
  token = $("token").value.trim();
  try {
    if (!(await listed())) {
      token = null;
      return;
    }
    signIn();
    void refreshInstallCodes();
  } catch (error) {
    token = null;
    say($("token-error"), error.status === 401 ? "That isn’t the operator token." : error.message);
  } finally {
    button.disabled = false;
  }
});

$("invite-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  // Forget is disabled until the code is on screen. Otherwise it can land during this request
  // and clear the only copy of a code the service has already given out. So is anything else that
  // signs out when it is refused, which would clear it the same way.
  holdSignOuts(true);
  say($("invite-error"), "");
  try {
    const invite = await call("/api/operator/invites", {
      method: "POST",
      body: { note: $("note").value.trim() || null, days: Number($("days").value) },
    });
    showMade(invite);
    $("note").value = "";
    await refresh({ keepCode: true });
  } catch (error) {
    if (!refusedBecauseOfToken(error)) say($("invite-error"), error.message);
  } finally {
    holdSignOuts(false);
  }
});

$("install-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  // As with invites: nothing may clear the page while a new code is on its way to it.
  holdSignOuts(true);
  say($("install-error"), "");
  const note = $("install-note").value.trim();
  try {
    const made = await call("/api/operator/install-codes", { method: "POST", body: { note: note || null } });
    showInstallMade(made.code, made.note);
    $("install-note").value = "";
    await refreshInstallCodes({ keepCode: true });
  } catch (error) {
    if (!refusedBecauseOfToken(error)) say($("install-error"), error.message);
  } finally {
    holdSignOuts(false);
  }
});

$("copy-install-code").addEventListener("click", (event) =>
  copy(event.currentTarget, $("install-code").textContent, () => getSelection().selectAllChildren($("install-code"))));
$("copy-install-message").addEventListener("click", (event) =>
  copy(event.currentTarget, $("install-message").value, () => $("install-message").select()));
$("copy-code").addEventListener("click", (event) =>
  copy(event.currentTarget, $("code").textContent, () => getSelection().selectAllChildren($("code"))));
$("copy-message").addEventListener("click", (event) =>
  copy(event.currentTarget, $("message").value, () => $("message").select()));
$("refresh").addEventListener("click", () => void refresh());
$("refresh-install").addEventListener("click", () => void refreshInstallCodes());
for (const tab of document.querySelectorAll('[role="tab"]')) {
  tab.addEventListener("click", () => selectTab(tab));
  // Left and right move between the tabs, as a tab list's keys do.
  tab.addEventListener("keydown", (event) => {
    if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
    event.preventDefault();
    const tabs = [...document.querySelectorAll('[role="tab"]')];
    const next = tabs[(tabs.indexOf(tab) + (event.key === "ArrowRight" ? 1 : -1) + tabs.length) % tabs.length];
    selectTab(next, { focus: true });
  });
}
$("sign-out").addEventListener("click", () => signOut());
