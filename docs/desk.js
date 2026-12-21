// The page works like a desktop with CleanDock: a clock in the menu bar and a dock at the bottom that takes you around.
(() => {
  const clock = document.querySelector(".clock");
  if (clock) {
    const lang = document.documentElement.lang === "es" ? "es-ES" : "en-GB";
    const tick = () => {
      const now = new Date();
      clock.textContent = now.toLocaleDateString(lang, { weekday: "short", day: "numeric", month: "short" }).replace(",", "") + "  " +
        now.toLocaleTimeString(lang, { hour: "2-digit", minute: "2-digit" });
    };
    tick();
    setInterval(tick, 5000);
  }

  const dock = document.querySelector(".dock");
  if (!dock) return;
  const icons = [...dock.querySelectorAll("a")];
  const links = icons.filter(a => a.hash);
  const targets = links.map(a => document.querySelector(a.hash));

  // The dot goes under the section you are reading
  const mark = () => {
    let current = 0;
    targets.forEach((t, i) => { if (t.getBoundingClientRect().top < innerHeight * 0.45) current = i; });
    if (scrollY + innerHeight > document.documentElement.scrollHeight - 80) current = targets.length - 1;
    links.forEach((a, i) => i === current ? a.setAttribute("aria-current", "true") : a.removeAttribute("aria-current"));
  };
  addEventListener("scroll", mark, { passive: true });
  mark();

  if (!matchMedia("(hover: hover)").matches || matchMedia("(prefers-reduced-motion: reduce)").matches) return;

  // Distances come from the resting positions: measuring moving icons would make them chase each other
  let centers = [];
  dock.addEventListener("pointerenter", () => {
    centers = icons.map(a => { const r = a.getBoundingClientRect(); return r.left + r.width / 2; });
  });
  dock.addEventListener("pointermove", e => icons.forEach((a, i) => {
    const d = Math.min(Math.abs(e.clientX - centers[i]) / 120, 1);
    a.style.setProperty("--zoom", 1 + 0.5 * (1 + Math.cos(Math.PI * d)) / 2);
  }));
  dock.addEventListener("pointerleave", () => icons.forEach(a => a.style.removeProperty("--zoom")));
})();
