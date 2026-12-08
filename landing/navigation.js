// Progressive enhancement: all links remain available without JavaScript.
const nav = document.querySelector(".site-nav");
if (nav) {
  const toggle = nav.querySelector(".site-nav-toggle");
  const links = nav.querySelector(".site-nav-items");
  if (toggle && links) {
    const compact = window.matchMedia("(max-width: 950px)");
    const details = [...links.querySelectorAll(".site-menu")];
    const setOpen = open => {
      nav.classList.toggle("is-open", open);
      toggle.setAttribute("aria-expanded", String(open));
      if (!open) details.forEach(menu => { menu.open = false; });
    };
    const sync = () => {
      toggle.hidden = !compact.matches;
      setOpen(false);
    };
    nav.classList.add("is-nav-ready");
    sync();
    compact.addEventListener("change", sync);
    toggle.addEventListener("click", () => setOpen(!nav.classList.contains("is-open")));
    for (const menu of details) menu.addEventListener("toggle", () => {
      if (menu.open && !compact.matches) for (const other of details) if (other !== menu) other.open = false;
    });
    nav.addEventListener("keydown", event => {
      if (event.key !== "Escape") return;
      const opened = details.find(menu => menu.open && menu.contains(document.activeElement));
      if (opened) { opened.open = false; opened.querySelector("summary").focus(); }
      else if (compact.matches && nav.classList.contains("is-open")) { setOpen(false); toggle.focus(); }
    });
    document.addEventListener("pointerdown", event => {
      if (!nav.contains(event.target)) setOpen(false);
    });
    links.addEventListener("click", event => {
      if (event.target.closest("a") && compact.matches) setOpen(false);
    });
  }
}
