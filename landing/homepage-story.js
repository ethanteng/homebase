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

  reducedMotion.addEventListener("change", () => {
    if (!reducedMotion.matches) return;
    handoff.disconnect();
    sweep.disconnect();
    price.dataset.priceMotion = "static";
    for (const story of document.querySelectorAll("[data-story-motion]")) story.dataset.storyMotion = "static";
  });
}
