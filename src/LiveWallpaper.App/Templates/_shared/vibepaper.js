// Shared by all templates. The app copies it into every wallpaper it makes, so a saved wallpaper needs nothing else.
//
//   vibepaper.start({
//     update(p, changed)      settings were loaded or changed. "changed" is a Set with the ids that did.
//     resize(width, height)   the size to draw at, in pixels of a monitor at 100% scaling
//     draw(ctx, dt, time)     draw one frame. dt and time are in seconds.
//   });
//
// All three are optional, and are called in this order at the start. Also here: vibepaper.mouse ({x, y}, or null
// when there is no mouse over the page), vibepaper.width and vibepaper.height, vibepaper.props, and vibepaper.scale
// (how many real pixels one of those pixels is).
//
// A setting with the id "fpsLimit" limits how often draw is called.
window.vibepaper = (() => {
  "use strict";

  const canvas = document.createElement("canvas");
  const ctx = canvas.getContext("2d", { alpha: false });
  const api = { canvas, ctx, props: {}, mouse: null, width: 1, height: 1, scale: 1, start };
  let handlers = {};
  let last = 0, time = 0;
  let started = false;
  const early = {}; // changes that arrived before the page was ready for them

  // The small preview in the app pretends to be as wide as the real monitor, so everything keeps its
  // proportions. It does that by adding "?viewWidth=2560" to the address.
  let viewWidth = Number(new URLSearchParams(location.search).get("viewWidth")) || 0;

  // Changes made in the app while the preview is open. A saved wallpaper never gets any.
  window.chrome?.webview?.addEventListener("message", event => {
    if (event.data?.viewWidth) { viewWidth = event.data.viewWidth; if (started) resize(); }
    if (event.data?.properties) { if (started) change(event.data.properties); else Object.assign(early, event.data.properties); }
  });

  async function start(templateHandlers) {
    handlers = templateHandlers;
    document.documentElement.style.cssText = document.body.style.cssText =
      "margin:0;width:100%;height:100%;overflow:hidden;background:#000";
    canvas.style.cssText = "display:block;width:100vw;height:100vh";
    document.body.append(canvas);

    // Defaults from the template first, then what was saved for this wallpaper.
    const template = await loadJson("template.json");
    const wallpaper = await loadJson("wallpaper.json");
    const initial = {};
    for (const property of template?.properties ?? []) initial[property.id] = property.default;
    Object.assign(initial, wallpaper?.properties, early);
    started = true;

    addEventListener("resize", resize);
    addEventListener("mousemove", e => {
      const scale = api.width / innerWidth;
      api.mouse = { x: e.clientX * scale, y: e.clientY * scale };
    });
    document.documentElement.addEventListener("mouseleave", () => api.mouse = null);

    change(initial);
    resize();
    requestAnimationFrame(frame);
  }

  async function loadJson(name) {
    try {
      const response = await fetch(name, { cache: "no-store" });
      return response.ok ? await response.json() : null;
    } catch {
      return null;
    }
  }

  function change(values) {
    const changed = new Set(Object.keys(values).filter(id => api.props[id] !== values[id]));
    if (changed.size === 0) return;
    Object.assign(api.props, values);
    handlers.update?.(api.props, changed);
  }

  function resize() {
    if (innerWidth === 0 || innerHeight === 0) return; // not visible yet
    canvas.width = Math.max(1, Math.round(innerWidth * devicePixelRatio)); // sharp at any display scaling
    canvas.height = Math.max(1, Math.round(innerHeight * devicePixelRatio));
    api.width = viewWidth || innerWidth;
    api.height = api.width * innerHeight / innerWidth;
    api.scale = canvas.width / api.width;
    handlers.resize?.(api.width, api.height);
  }

  function frame(now) {
    const interval = 1000 / (api.props.fpsLimit || 30);
    const passed = now - last;
    if (passed < interval - 1.5) { // a little early is fine, the screen only refreshes at fixed moments
      requestAnimationFrame(frame);
      return;
    }
    // Keep to the rhythm of the limit, unless far behind (hidden, or the computer was asleep).
    last = passed > interval * 3 ? now : last + interval;

    const dt = Math.min(passed / 1000, 0.1); // no big jump after a pause
    time += dt;
    ctx.setTransform(api.scale, 0, 0, api.scale, 0, 0);
    handlers.draw?.(ctx, dt, time);

    // Sleep through most of the wait instead of being woken for every screen refresh.
    // requestAnimationFrame does not run while the page is hidden, so a paused wallpaper does nothing at all.
    const wait = last + interval - performance.now() - 8;
    if (wait > 4) setTimeout(() => requestAnimationFrame(frame), wait);
    else requestAnimationFrame(frame);
  }

  return api;
})();
