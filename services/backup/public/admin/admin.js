// The operator's page: install codes for the Mac app, and invites to Uncloud Backup. It talks only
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
  $("install-code").textContent = code;
  $("install-made-for").textContent = note ? `for ${note}` : "";
  $("install-message").value = installMessage(code);
  $("install-made").hidden = false;
  $("copy-install-code").focus();
}

function showMade(invite) {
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
  } catch (error) {
    token = null;
    say($("token-error"), error.status === 401 ? "That isn’t the operator token." : error.message);
  } finally {
    button.disabled = false;
  }
});

$("invite-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = $("make");
  button.disabled = true;
  // Forget is disabled until the code is on screen. Otherwise it can land during this request
  // and clear the only copy of a code the service has already given out. So is anything else that
  // signs out when it is refused, which would clear it the same way.
  $("sign-out").disabled = true;
  $("refresh").disabled = true;
  $("make-install").disabled = true;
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
    button.disabled = false;
    $("sign-out").disabled = false;
    $("refresh").disabled = false;
    $("make-install").disabled = false;
  }
});

$("install-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const button = $("make-install");
  button.disabled = true;
  // As with invites: nothing may clear the page while the only copy of a code is on its way to it.
  $("sign-out").disabled = true;
  $("refresh").disabled = true;
  $("make").disabled = true;
  say($("install-error"), "");
  const note = $("install-note").value.trim();
  try {
    const { code } = await call("/api/operator/install-codes", { method: "POST", body: {} });
    showInstallMade(code, note);
    $("install-note").value = "";
  } catch (error) {
    if (!refusedBecauseOfToken(error)) say($("install-error"), error.message);
  } finally {
    button.disabled = false;
    $("sign-out").disabled = false;
    $("refresh").disabled = false;
    $("make").disabled = false;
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
$("sign-out").addEventListener("click", () => signOut());
