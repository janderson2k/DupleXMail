"use strict";
/** The details drawer: attached below the page, or to its right. */
const drawer = (() => {
  const body = document.body, frameEl = $("frame"), scroller = $("scroller"), inner = $("inner"), feed = $("feed");
  let on = false, at = "", busy = null, answer = null, only = false, last = "", built = "", pending = [], lines = [], problems = [], timer = 0;
  let side = "below"; try { if (localStorage.getItem("side") === "right") side = "right"; } catch { /* fine without it */ }
  body.dataset.drawer = "none";
  const shift = () => at === "right" ? "translateX(24px)" : "translateY(24px)";

  function labels() {
    $("drawer").hidden = !on; $("toggle").textContent = at ? "Hide details" : "More details"; $("toggle").setAttribute("aria-expanded", String(!!at));
    $("side").hidden = !at; $("side").textContent = at === "right" ? "Move below" : "Move to right";
    body.dataset.drawer = on ? at || "closed" : "none";
    $("lastline").textContent = at ? "" : last;
  }
  // The window changes size in one step while the page is held still, and only the drawer's contents move.
  async function move(to) {
    if (at) await play(inner, [{ opacity: 1, transform: "none" }, { opacity: 0, transform: shift() }], 150);
    inner.style.opacity = 0;
    const w = scroller.offsetWidth, h = scroller.offsetHeight;
    frameEl.style.gridTemplate = `${h}px auto / ${w}px auto`;
    let got = await new Promise((ok) => { answer = ok; send("dock", { to }); setTimeout(() => ok(to), 1500); });
    answer = null;
    const refused = got === "refused"; if (refused) got = at || "below";
    await frame(); await frame();
    at = got; labels();
    frameEl.style.gridTemplate = "";
    const w2 = scroller.offsetWidth, h2 = scroller.offsetHeight;
    const low = at === "right" ? "0px" : "auto";   // on the right, the drawer must not stretch the row beneath the page
    // No room to grow, such as a maximized window: let the page glide to its new size instead of jumping.
    if (Math.abs(w - w2) > 4 || Math.abs(h - h2) > 4) play(frameEl, [{ gridTemplate: `${h}px ${low} / ${w}px auto` }, { gridTemplate: `${h2}px ${low} / ${w2}px auto` }], 240);
    inner.style.opacity = "";
    if (at) { feed.scrollTop = feed.scrollHeight; await play(inner, [{ opacity: 0, transform: shift() }, { opacity: 1, transform: "none" }], 240); }
    if (refused) $("lastline").textContent = "There isn't enough room on this screen to put it on the right.";
    return !refused;
  }
  const dock = async (to) => { while (busy) await busy; if (to === at) return true; busy = move(to); try { return await busy; } finally { busy = null; } };

  const names = { get: "get", copy: "copy", list: "list", build: "build", warn: "wait", bad: "fail", good: "done", info: "info" };
  const clock = new Intl.DateTimeFormat("en-US", { hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
  const row = (l) => el("li", { className: l.kind }, el("time", {}, clock.format(new Date(l.at))), el("b", {}, names[l.kind] || l.kind), el("span", { title: l.text }, l.text), el("i", {}, l.end));
  const bad = (l) => l.kind === "warn" || l.kind === "bad";
  function add(some) {
    const follow = feed.scrollHeight - feed.scrollTop - feed.clientHeight < 30;
    feed.append(...some.filter((l) => !only || bad(l)).map(row));
    while (feed.childElementCount > 400) feed.firstElementChild.remove();
    if (follow) feed.scrollTop = feed.scrollHeight;   // stay put if the person has scrolled up to read
  }
  // Lines arrive in bunches twice a second. Letting them out a few at a time reads as a steady flow.
  function drip() {
    if (!pending.length) { clearInterval(timer); timer = 0; return; }
    const some = pending.splice(0, calm() ? pending.length : Math.max(1, Math.ceil(pending.length / 6)));
    add(some); const l = some[some.length - 1]; last = `${names[l.kind] || l.kind}  ${l.text}`; if (!at) $("lastline").textContent = last;
  }
  function redraw() { feed.replaceChildren(...(only ? problems : lines).map(row)); feed.scrollTop = feed.scrollHeight; }

  function folders(v) {
    const some = v.folders.map((f, i) => ({ f, i })).filter(({ f }) => f.expected || f.listed), hidden = v.folders.length - some.length;
    const key = some.map(({ f }) => f.path).join("|");
    if (key !== built) {
      built = key;
      $("folders").replaceChildren(...some.map(({ f, i }) => el("div", { className: "fold" }, el("span", { title: f.path }, f.path.split("/").join(" / ")), el("span", { className: "num", id: "n-" + i }), bar("f-" + i, f.path, "thinbar"))),
        hidden ? p(hidden === 1 ? "1 empty folder hidden" : n(hidden) + " empty folders hidden") : "");
    }
    for (const { f, i } of some) {
      const all = f.listingDone ? f.listed : Math.max(f.expected, f.listed);
      put("n-" + i, `${n(f.done)} of ${n(all)}` + (f.failed ? `, ${n(f.failed)} failed` : "")); fill("f-" + i, all ? (f.done + f.failed) / all : 1);
    }
  }

  $("toggle").onclick = () => dock(at ? "" : side);
  $("side").onclick = async () => { const to = at === "right" ? "below" : "right"; if (await dock(to)) { side = to; try { localStorage.setItem("side", to); } catch { /* fine without it */ } } $("side").focus(); };
  $("problems").onclick = () => { only = !only; $("problems").setAttribute("aria-pressed", String(only)); redraw(); };
  $("copylog").onclick = () => send("copyLog");

  return {
    show() { if (!on) { on = true; labels(); play($("drawer"), [{ opacity: 0, transform: "translateY(16px)" }, { opacity: 1, transform: "none" }], 220); } },
    async hide() { if (!on) return; await dock(""); on = false; labels(); },
    reset() { lines = []; problems = []; pending = []; last = ""; built = ""; feed.replaceChildren(); $("folders").replaceChildren(); $("lastline").textContent = ""; },
    update(v, some) {
      folders(v);
      if (!some.length) return;
      lines = lines.concat(some).slice(-400); problems = problems.concat(some.filter(bad)).slice(-400); pending.push(...some);
      if (!timer) { drip(); timer = setInterval(drip, 75); }
    },
    docked(to) { answer?.(to); },
    copied() { put("copylog", "Copied"); setTimeout(() => put("copylog", "Copy log"), 1600); },
    state: () => ({ on, at, moving: !!busy, lines: feed.childElementCount }),
  };
})();
