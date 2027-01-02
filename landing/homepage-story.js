// Content stays visible without script, on deep links, and with reduced motion.
if (!location.hash && "IntersectionObserver" in window &&
    !matchMedia("(prefers-reduced-motion: reduce)").matches) {
  const observer = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      entry.target.dataset.reveal = "";
      observer.unobserve(entry.target);
    }
  });

  for (const section of document.querySelectorAll("[data-reveal]")) {
    if (section.getBoundingClientRect().top < window.innerHeight) continue;
    section.dataset.reveal = "pending";
    observer.observe(section);
  }
}

// Play each story's worry-to-answer handoff once, when the answer comes into view.
const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");
const dock = document.querySelector(".hero-dock");
if ("IntersectionObserver" in window && !reducedMotion.matches) {
  const handoff = new IntersectionObserver(entries => {
    for (const { isIntersecting, target } of entries) {
      if (!isIntersecting) continue;
      target.closest("[data-story-motion]").dataset.storyMotion = "playing";
      handoff.unobserve(target);
    }
  }, { threshold: 0.6, rootMargin: "0px 0px -12% 0px" });

  for (const label of document.querySelectorAll("[data-solution-label]")) {
    const story = label.closest("[data-story-motion]");
    story.dataset.storyMotion = "waiting";
    handoff.observe(label);
    // Reached from below, after a jump past the label, the picture comes into view first.
    handoff.observe(story.querySelector(".story-solution .story-screen"));
  }

  // Sweep the highlight across the price once, when its badge is in view.
  const price = document.querySelector("[data-price-motion]");
  const sweep = new IntersectionObserver(([{ isIntersecting }]) => {
    if (!isIntersecting) return;
    price.dataset.priceMotion = "playing";
    sweep.disconnect();
  }, { threshold: 0.6 });
  price.dataset.priceMotion = "waiting";
  sweep.observe(price);

  // Ripple a hop along the dock once, when it comes into view.
  const ripple = new IntersectionObserver(([{ isIntersecting }]) => {
    if (!isIntersecting) return;
    dock.dataset.dockMotion = "playing";
    ripple.disconnect();
  }, { threshold: 0.3 });
  ripple.observe(dock);

  reducedMotion.addEventListener("change", () => {
    if (!reducedMotion.matches) return;
    handoff.disconnect();
    sweep.disconnect();
    ripple.disconnect();
    price.dataset.priceMotion = "static";
    for (const story of document.querySelectorAll("[data-story-motion]")) story.dataset.storyMotion = "static";
  });
}

// The hero's dock grows its icons by how near a mouse is, like the Mac's. Its links work without this.
const DOCK_REACH = 250;
const dockLinks = [...dock.querySelectorAll("a")];
function restDock() {
  dock.classList.remove("is-tracking");
  for (const link of dockLinks) link.style.removeProperty("--near");
}
dock.addEventListener("pointermove", event => {
  // Stacked in rows on a narrow window, nearness along one line would grow whole columns.
  const oneRow = dockLinks[0].offsetTop === dockLinks.at(-1).offsetTop;
  if (event.pointerType !== "mouse" || reducedMotion.matches || !oneRow) return restDock();
  dock.classList.add("is-tracking");
  const centers = dockLinks.map(link => {
    const { left, width } = link.getBoundingClientRect();
    return left + width / 2;
  });
  dockLinks.forEach((link, index) => {
    const distance = Math.min(Math.abs(event.clientX - centers[index]) / DOCK_REACH, 1);
    link.style.setProperty("--near", (Math.cos(distance * Math.PI / 2) ** 2).toFixed(3));
  });
});
dock.addEventListener("pointerleave", restDock);

// A chosen icon hops as the page glides to its section.
dock.addEventListener("click", event => {
  const icon = event.target.closest("a")?.querySelector("img");
  if (!icon || reducedMotion.matches) return;
  icon.animate([
    { transform: "translateY(0)" },
    { transform: "translateY(-1.25rem)", offset: 0.24 },
    { transform: "translateY(0)", offset: 0.48 },
    { transform: "translateY(-0.5rem)", offset: 0.68 },
    { transform: "translateY(0)" },
  ], { duration: 820, easing: "cubic-bezier(0.35, 0, 0.35, 1)" });
});
