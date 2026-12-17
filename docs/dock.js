// The dock in the hero magnifies under the pointer, like CleanDock's own.
// Distances are measured from where the icons sit unmagnified, so it never wobbles.
(function () {
  const dock = document.querySelector(".dock");
  if (!dock || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
  const apps = [...dock.querySelectorAll(".app")];
  let centers = null;

  function measure() {
    apps.forEach(a => { a.style.transform = ""; a.style.margin = ""; });
    centers = apps.map(a => { const r = a.getBoundingClientRect(); return { x: r.left + r.width / 2, size: r.width }; });
  }

  dock.addEventListener("mouseenter", measure);
  dock.addEventListener("mousemove", e => {
    if (!centers) measure();
    apps.forEach((a, i) => {
      const { x, size } = centers[i];
      const near = Math.max(0, 1 - Math.abs(e.clientX - x) / (size * 2.4));
      const scale = 1 + 0.55 * Math.sin(near * Math.PI / 2);
      a.style.transform = `scale(${scale})`;
      a.style.margin = `0 ${((scale - 1) * size) / 2}px`;
    });
  });
  dock.addEventListener("mouseleave", () => {
    centers = null;
    apps.forEach(a => { a.style.transform = ""; a.style.margin = ""; });
  });
})();
