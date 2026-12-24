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
