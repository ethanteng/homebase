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

// "Buy now" goes to /buy, which hands the visitor to Stripe Checkout; whether they paid never comes
// back to this page. A click on any of the page's buy buttons is the cta_click, once per page view.
const buyLinks = [...document.querySelectorAll("[data-buy]")];
let buyClicked = false;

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

// The homepage tour: five tabs, one laptop-and-phone picture each. Without this script all five
// pictures show, one after another, and the tabs stay hidden. With it, the tabs take turns every six
// seconds until someone picks one, or for anyone who asks for reduced motion, not at all.
const tour = document.querySelector(".tour");

if (tour) {
  const tabs = [...tour.querySelectorAll('[role="tab"]')];
  const panels = tabs.map((tab) => document.getElementById(tab.getAttribute("aria-controls")));
  let picked = false;
  const show = (index, focus = false) => {
    tabs.forEach((tab, n) => {
      const on = n === index;
      tab.setAttribute("aria-selected", String(on));
      tab.tabIndex = on ? 0 : -1;
      panels[n].hidden = !on;
    });
    if (focus) tabs[index].focus();
  };
  tabs.forEach((tab, n) => {
    tab.addEventListener("click", () => { picked = true; show(n); });
    tab.addEventListener("keydown", (event) => {
      const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
      if (!step) return;
      event.preventDefault();
      picked = true;
      show((n + step + tabs.length) % tabs.length, true);
    });
  });
  tour.classList.add("is-ready");
  show(0);
  if (!reducedMotion.matches) {
    window.setInterval(() => {
      if (picked || document.hidden) return;
      show((tabs.findIndex((tab) => tab.getAttribute("aria-selected") === "true") + 1) % tabs.length);
    }, 6000);
  }
}
