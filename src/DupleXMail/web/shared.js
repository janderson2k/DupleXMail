"use strict";
const $ = (id) => document.getElementById(id);
const send = (cmd, more) => window.chrome.webview.postMessage({ cmd, ...more });
const nf = new Intl.NumberFormat("en-US"), n = (x) => nf.format(x), msgs = (x) => n(x) + (x === 1 ? " message" : " messages");
const size = (b) => b >= 1e9 ? (b / 1e9).toFixed(1) + " GB" : Math.max(1, Math.round(b / 1e6)) + " MB";

// Everything shown is added as text, never as markup, because subjects and folder names come from other people.
function el(tag, props = {}, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) { if (v == null || v === false) continue; if (k.startsWith("on")) e.addEventListener(k.slice(2), v); else if (k in e && k !== "list") e[k] = v; else e.setAttribute(k, v); }
  e.append(...kids.flat().filter((x) => x != null && x !== false));
  return e;
}
const p = (t, c) => el("p", { className: c || "" }, t);
const put = (id, t) => { const e = $(id); if (e && e.textContent !== t) e.textContent = t; };
const fill = (id, part) => { const e = $(id); if (e) { e.style.width = Math.min(100, part * 100) + "%"; e.parentElement.setAttribute("aria-valuenow", Math.floor(part * 100)); } };
const bar = (id, label, c) => el("div", { className: "bar " + (c || ""), role: "progressbar", "aria-label": label, "aria-valuemin": 0, "aria-valuemax": 100 }, el("i", { id }));
const dur = (t) => { const h = Math.floor(t / 3600), m = Math.floor(t % 3600 / 60); return h ? `${n(h)} h ${m} min` : m ? `${m} min` + (m < 5 ? ` ${t % 60} s` : "") : `${t} s`; };
const small = (b) => b >= 1e6 ? size(b) : Math.round(b / 1e3) + " KB";
const STEP = { list: "Find messages", download: "Download from Outlook", copy: "Copy to the new account", verify: "Check the new account", csv: "Create CSV" };
const stepName = (k) => STEP[k] || "Create and check " + k.toUpperCase();
const online = (v) => ["list", "download", "copy", "verify"].includes(v.stage);

let fromFile = false;   // importing a PST, so nothing comes from Microsoft
/** One plain sentence about what is happening, so slow never looks the same as stuck. */
function saying(v) {
  if (v.waitingFor > 0) return v.waitingOn === "account" ? `The new account has reached its upload limit for now. DupleXMail tries again in ${dur(v.waitingFor)}. Leave it open, or close it and continue later.`
    : `Microsoft asked DupleXMail to slow down, which is normal for a big mailbox. It carries on in ${dur(v.waitingFor)}.`;
  if (online(v) && v.quietFor >= 30) return `Nothing has arrived for ${dur(v.quietFor)}. DupleXMail is still trying. If this goes on, check your internet connection.`;
  const list = v.steps.find((x) => x.key === "list"), f = v.folders.find((x) => x.path === list?.detail);
  if (list?.state === "working") return f ? `Finding messages in ${f.path}: ${n(f.listed)} of about ${n(Math.max(f.expected, f.listed))}. ` + (v.stage === "download" ? "Downloads have already started." : "Large folders can take a while.") : fromFile ? "Reading the list of messages." : "Asking Microsoft for the list of messages.";
  if (v.stage === "download" || v.stage === "copy") return (v.stage === "copy" ? "Copying " : "Downloading ") + (v.detail || "messages") + ".";
  if (v.stage === "verify") return "Looking in the new account to make sure everything arrived.";
  return v.detail === "Checking" ? "Counting every message in the finished file. Large files take a few minutes." : "Building your files on this PC. Everything is downloaded, so this part doesn't need the internet.";
}
const facts = [["time", "Time so far"], ["left", "Time left in this step"], ["speed", "Speed"], ["got", "Received"]];
const factRow = () => el("dl", { className: "facts" }, facts.map(([k, t]) => el("div", {}, el("dt", {}, t), el("dd", { id: "x-" + k }, "\u2013"))));
function putFacts(v, stopped) {
  put("x-time", dur(v.elapsed)); put("x-got", small(v.bytes));
  put("x-left", stopped ? "\u2013" : v.secondsLeft != null ? "About " + dur(v.secondsLeft > 300 ? Math.round(v.secondsLeft / 60) * 60 : v.secondsLeft) : v.stage === "list" || v.total > v.done ? "Working it out" : "\u2013");
  put("x-speed", stopped ? "\u2013" : v.perSecond > 0 ? `${v.perSecond >= 10 ? n(Math.round(v.perSecond)) : v.perSecond.toFixed(1)} msg/s` + (online(v) && v.bytesPerSecond > 0 ? `, ${small(v.bytesPerSecond)}/s` : "") : "Working it out");
}

const calm = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
/** Plays a short movement and waits for it. Never holds anything up for long, even if the window is hidden. */
function play(e, frames, ms) {
  if (calm() || !e.isConnected) return Promise.resolve();
  const a = e.animate(frames, { duration: ms, easing: "cubic-bezier(.2,.7,.3,1)" });
  return Promise.race([a.finished.catch(() => {}), new Promise((ok) => setTimeout(ok, ms + 80))]);
}
const frame = () => new Promise((ok) => { requestAnimationFrame(() => ok()); setTimeout(ok, 60); });
