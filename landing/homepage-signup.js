// The postcard and the corner card ask for the same thing, so they act as one: signing up in either
// thanks people in both, and the card stays away from anyone who has signed up, closed it in the last
// month, or already reached the postcard.
const SAVED = "uncloud-signup";
const CLOSED = "uncloud-signup-closed";
const MONTH_MS = 30 * 24 * 60 * 60 * 1000;
const RETRY = "That didn’t go through. Please try again.";

const card = document.querySelector(".signup-card");
const postcard = document.querySelector(".postcard");
let reached;

function remember(key, value) {
  try {
    localStorage.setItem(key, value);
  } catch {
    // Storage can be off. The boxes still work; they just won't remember.
  }
}

function recall(key) {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function thank() {
  for (const box of [card, postcard]) {
    box.querySelector("[data-signup-offer]").hidden = true;
    box.querySelector("[data-signup-saved]").hidden = false;
  }
}

for (const form of document.querySelectorAll(".signup-form")) {
  const button = form.querySelector("button");
  const error = form.querySelector(".signup-error");
  form.addEventListener("input", () => { error.textContent = ""; });

  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (button.disabled) return;
    button.disabled = true;
    error.textContent = "";
    let problem = RETRY;
    try {
      const response = await fetch("/api/signup", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ email: form.elements.email.value.trim(), website: form.elements.website.value }),
        signal: AbortSignal.timeout(15000)
      });
      const result = await response.json();
      problem = response.ok && result.ok ? "" : result.error || RETRY;
    } catch {
      // Offline, too slow, or not our own answer: ask them to try again.
    }
    button.disabled = false;
    if (problem) {
      error.textContent = problem;
      form.elements.email.focus();
      return;
    }

    remember(SAVED, "yes");
    window.dataLayer = window.dataLayer || [];
    window.dataLayer.push({ event: "generate_lead" });
    const box = form.closest(".signup-card, .postcard");
    form.reset();
    thank();
    box.querySelector("[data-signup-saved] h2").focus();
    // Look again, now that the card isn't being filled in.
    reached?.unobserve(postcard);
    reached?.observe(postcard);
  });
}

const closedLately = Date.now() - Number(recall(CLOSED)) < MONTH_MS;

if (recall(SAVED)) {
  thank();
} else if (!closedLately && "IntersectionObserver" in window) {
  const hero = document.querySelector(".home-hero");
  const HEADER = 80;
  let finished = false;
  let quietUntil = 0;

  // The card comes in as soon as the hero has scrolled away, for people who still have the postcard ahead.
  const offer = () => {
    if (finished || Date.now() < quietUntil || recall(SAVED)) return;
    if (hero.getBoundingClientRect().bottom > HEADER || postcard.getBoundingClientRect().top < innerHeight) return;
    finished = true;
    passed.disconnect();
    card.hidden = false;
  };
  const passed = new IntersectionObserver(offer, { rootMargin: `-${HEADER}px 0px 0px` });
  passed.observe(hero);

  // A link to further down the page, such as the price, glides past the hero: wait and see where it ends.
  document.addEventListener("click", (event) => {
    if (finished || !event.target.closest?.("a[href*='#']")) return;
    quietUntil = Date.now() + 1500;
    setTimeout(offer, 1550);
  });

  // Once the postcard is in view the card would only repeat it, unless it's being filled in.
  reached = new IntersectionObserver((entries) => {
    if (!entries.at(-1).isIntersecting) return;
    finished = true;
    passed.disconnect();
    const field = card.querySelector("input[type=email]");
    if (field === document.activeElement || field.value) return;
    reached.disconnect();
    const held = card.contains(document.activeElement);
    card.hidden = true;
    if (held) postcard.querySelector("[data-signup-saved] h2").focus();
  });
  reached.observe(postcard);
}

function close() {
  card.hidden = true;
  remember(CLOSED, String(Date.now()));
}
card.querySelector(".signup-close").addEventListener("click", close);
card.addEventListener("keydown", (event) => {
  if (event.key === "Escape") close();
});
