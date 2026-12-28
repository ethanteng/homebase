// After paying for a backup: the code that turns it on, or whatever else there is to say. Somebody
// who paid from their own Uncloud comes back without a session, since backup turns itself on there.
const session = new URLSearchParams(location.search).get("session");
const by = (id) => document.getElementById(id);
const TRIES = 5;
const WAIT = 3_000;

function say(first, then, words, { back = false } = {}) {
  const [one, two] = by("ready-heading").children;
  one.textContent = first;
  two.textContent = then;
  by("ready-said").textContent = words;
  by("ready-back").hidden = !back;
  by("ready-steps").hidden = true;
}

async function look() {
  const response = await fetch("/backup-code", {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ session }),
  });
  // A session the service has never heard of won't be heard of later.
  if (response.status === 400 || response.status === 404) return { state: "unknown" };
  if (!response.ok) throw new Error(`The service answered ${response.status}`);
  return response.json();
}

async function start() {
  if (!session) return say("You’re paid up.", "Go back to Uncloud.", "Backup turns on there by itself.");
  by("ready-code").textContent = "One moment…";
  let found = null;
  for (let tried = 0; tried < TRIES; tried += 1) {
    if (tried) await new Promise((done) => setTimeout(done, WAIT));
    found = await look().catch(() => null);
    // Stripe can bring somebody back a moment before it says they've paid.
    if (found && found.state !== "open") break;
  }
  switch (found?.state) {
    case "paid":
      by("ready-code").textContent = found.code;
      by("ready-copy").hidden = !navigator.clipboard;
      return;
    case "used":
      return say("You’re all set.", "Your backup is on.", "This code has been used, so there’s nothing left to do here.");
    case "processing":
      return say("Your payment", "is on its way.", "We’ll email your code when it arrives. A bank payment can take a few days.");
    case "failed":
      return say("Your payment", "didn’t go through.", "You can go back and try again.", { back: true });
    case "open":
    case "expired":
    case "unknown":
      return say("This checkout", "wasn’t finished.", "If you did pay, your code is in your email.", { back: true });
    default:
      by("ready-code").textContent = "In your email";
      by("ready-said").textContent = "We’ve emailed you your code.";
  }
}

by("ready-copy").addEventListener("click", async () => {
  await navigator.clipboard.writeText(by("ready-code").textContent);
  by("ready-copy").textContent = "Copied";
});
start();
