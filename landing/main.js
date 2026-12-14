const names = [...document.querySelectorAll(".service-name")];
const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");

if (names.length > 1) {
  let active = 0;
  let timer;

  function stop() {
    window.clearInterval(timer);
  }

  function update() {
    stop();
    if (!reducedMotion.matches && !document.hidden) {
      timer = window.setInterval(() => {
        names[active].classList.remove("is-active");
        active = (active + 1) % names.length;
        names[active].classList.add("is-active");
      }, 3000);
    }
  }

  reducedMotion.addEventListener("change", update);
  document.addEventListener("visibilitychange", update);
  window.addEventListener("pagehide", stop);
  window.addEventListener("pageshow", update);
  update();
}

// A buy click is counted once per page view. The Stripe webhook reports confirmed purchases.
const buyLinks = [...document.querySelectorAll("[data-buy]")];
let buyClicked = false;

// The Google tag's active session can be linked to a paid order without adding ids to a buy URL.
// This cookie is sent only to /buy and expires when a typical GA session would go idle.
const analyticsId = "G-233MB44VRQ";
if (buyLinks.length && window.location.hostname === "www.uncloud.life" && window.gtag &&
    !window[`ga-disable-${analyticsId}`]) {
  const getAnalyticsField = (field) => new Promise((resolve) => window.gtag("get", analyticsId, field, resolve));
  Promise.all([getAnalyticsField("client_id"), getAnalyticsField("session_id")]).then(([client, session]) => {
    if (!/^\d{1,20}\.\d{1,20}$/.test(String(client)) || !/^\d{1,12}$/.test(String(session))) return;
    document.cookie = `__Secure-uncloud-measurement=${client}|${session}; Path=/buy; Max-Age=1800; Secure; SameSite=Lax`;
  });
}

// The campaign a visitor arrived with (utm_* and a ?ref= code) goes on to /buy, which keeps it on
// the Stripe session, so a sale can be tied to the post or email that brought it. It's remembered
// for the visit, so it survives a click through to another page before buying. If storage is
// blocked, this page's links still carry the campaign; a later page won't remember it.
const CAMPAIGN_FIELDS = ["utm_source", "utm_medium", "utm_campaign", "utm_content", "utm_term", "ref"];
let campaign = "";
try {
  const arrived = new URLSearchParams(window.location.search);
  const kept = new URLSearchParams();
  for (const name of CAMPAIGN_FIELDS) {
    const value = arrived.get(name);
    if (value) kept.set(name, value.slice(0, 100));
  }
  if ([...kept].length > 0) {
    campaign = kept.toString();
    try {
      window.sessionStorage.setItem("uncloud-campaign", campaign);
    } catch {
      // Storage can be off. This page's buy links still carry the campaign.
    }
  } else {
    campaign = window.sessionStorage.getItem("uncloud-campaign") || "";
  }
} catch {
  // The address can't be read; the links stay plain /buy.
}
if (campaign) {
  for (const link of buyLinks) {
    const url = new URL(link.getAttribute("href"), window.location.href);
    if (url.pathname === "/buy" && !url.search) link.setAttribute("href", `/buy?${campaign}`);
  }
}

for (const link of buyLinks) {
  link.addEventListener("click", () => {
    if (buyClicked) return;
    buyClicked = true;
    window.dataLayer = window.dataLayer || [];
    window.dataLayer.push({ event: "cta_click" });
  });
}

// The teaser starts by itself, muted, the first time half of it is on screen, so nobody scrolls
// down to find it already halfway through. The page loads the plain player; this swaps in
// /video/embed?autoplay=1 then, and api/video.js makes that a muted autoplay, since no browser lets
// a page start sound on its own. Skipped for anyone who asks for reduced motion or to save data,
// and without JavaScript the player simply waits for Play.
const teaser = document.querySelector(".video-card__player iframe");

if (teaser && window.IntersectionObserver && !reducedMotion.matches && !window.navigator?.connection?.saveData) {
  const watcher = new window.IntersectionObserver((entries) => {
    if (!entries.some((entry) => entry.isIntersecting)) return;
    watcher.disconnect();
    teaser.src = "/video/embed?autoplay=1";
  }, { threshold: 0.5 });
  watcher.observe(teaser);
}

// The homepage headline turns through files, notes, passwords, emails and chats. The last line repeats
// the first, so the turn never runs backwards: once it's showing, the track jumps back to the first
// without moving. The word under it and the matching column of the hero's picture light up with it;
// notes light the Files column, with only Evernote and Notion in it.
// It stays on files for anyone who asks for reduced motion, and the heading itself always says all five.
const words = document.querySelector(".hero-words-track");

if (words && !reducedMotion.matches) {
  const labels = [...document.querySelectorAll(".hero-words-list span")];
  const columns = [...document.querySelectorAll(".household [data-col]")];
  const fileSources = document.querySelector('.source-logos[data-col="0"]');
  const COLUMN = [0, 0, 1, 2, 3];
  let turn = 0;
  const light = (index) => {
    labels.forEach((label, n) => label.classList.toggle("is-on", n === index));
    columns.forEach((column) => column.classList.toggle("is-lit", Number(column.dataset.col) === COLUMN[index]));
    fileSources?.classList.toggle("is-notes", index === 1);
  };
  light(0);
  window.setInterval(() => {
    if (document.hidden) return;
    turn += 1;
    words.style.transition = "";
    words.style.transform = `translateY(${-1.12 * turn}em)`;
    light(turn % COLUMN.length);
    if (turn === COLUMN.length) {
      window.setTimeout(() => {
        words.style.transition = "none";
        words.style.transform = "translateY(0)";
        turn = 0;
      }, 700);
    }
  }, 2400);
}

// Product tour: visitors choose a tab; no automatic rotation while reading.
const tour = document.querySelector(".tour");

if (tour) {
  const tabs = [...tour.querySelectorAll('[role="tab"]')];
  const panels = tabs.map((tab) => document.getElementById(tab.getAttribute("aria-controls")));
  const description = tour.querySelector("#tour-description");
  const show = (index, focus = false) => {
    tabs.forEach((tab, n) => {
      const on = n === index;
      tab.setAttribute("aria-selected", String(on));
      tab.tabIndex = on ? 0 : -1;
      panels[n].hidden = !on;
    });
    if (description) {
      const copy = panels[index]?.querySelector(".tour-panel-description")?.textContent.trim();
      if (copy && description.textContent !== copy) description.textContent = copy;
    }
    if (focus) tabs[index].focus();
  };
  tabs.forEach((tab, n) => {
    tab.addEventListener("click", () => { show(n); });
    tab.addEventListener("keydown", (event) => {
      const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
      if (!step) return;
      event.preventDefault();
      show((n + step + tabs.length) % tabs.length, true);
    });
  });
  tour.classList.add("is-ready");
  show(0);
}
