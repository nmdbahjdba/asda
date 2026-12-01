// VIctory NVIDIA launcher page. Talks to the launcher through WebView2's messages; opened in a plain
// browser (no launcher), it shows made-up numbers so the page can be looked at.
"use strict";
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const host = window.chrome && window.chrome.webview;
const demo = !host;

const state = { catalog: null, values: {}, prefs: {}, build: {}, pc: {}, running: false, busy: false, live: null, last: null, section: "picture", query: "", upd: null };

function send(cmd, extra = {}) {
  const m = { cmd, ...extra };
  if (host) host.postMessage(m); else demoAnswer(m);
}

// ---------- the catalog: F1's choices ----------
async function loadCatalog() {
  try { state.catalog = await (await fetch("settings.json")).json(); }
  catch { state.catalog = { sections: [] }; }
}
const items = () => state.catalog.sections.flatMap(s => s.items.map(i => ({ ...i, section: s.id })));
const item = key => items().find(i => i.key === key);
// The saved value, else the first one (what the game starts with).
function value(key) {
  const it = item(key);
  const v = state.values[key];
  if (v !== undefined && it && it.values.some(([x]) => x === v)) return v;
  return it ? it.values[0][0] : (v ?? "");
}
const S_SIZES = { "1080": "dlaa", "720": "quality", "626": "balanced", "540": "performance" };
const seriesS = () => value("VICTORY_MENU_CONSOLE") === "series-s";
// As F1 keeps them: on Series S with DLSS on, its picture size is DLSS's mode.
function set(key, v) {
  const also = {};
  if (seriesS() && key === "VICTORY_MENU_S_RES" && value("VICTORY_MENU_DLSS") !== "off") also.VICTORY_MENU_DLSS = S_SIZES[v];
  if (seriesS() && key === "VICTORY_MENU_DLSS" && v !== "off") {
    const size = Object.keys(S_SIZES).find(s => S_SIZES[s] === v);
    if (size) also.VICTORY_MENU_S_RES = size;
  }
  if (key === "VICTORY_MENU_CONSOLE" && v === "series-s" && value("VICTORY_MENU_DLSS") !== "off") {
    const size = Object.keys(S_SIZES).find(s => S_SIZES[s] === value("VICTORY_MENU_DLSS"));
    if (size) also.VICTORY_MENU_S_RES = size;
  }
  state.values[key] = v;
  Object.assign(state.values, also);
  render();
  send("set", { key, value: v, also });
}
function visible(it) {
  if (!it.when) return true;
  return Object.entries(it.when).every(([k, vs]) => vs.includes(value(k)) || (vs.includes("") && state.values[k] === undefined));
}

// ---------- home ----------
const QUICK = [
  ["VICTORY_MENU_CONSOLE", "Console"],
  ["VICTORY_MENU_RES", "Resolution"],
  ["VICTORY_MENU_S_RES", "Resolution"],
  ["VICTORY_MENU_DLSS", "DLSS"],
  ["VICTORY_MENU_FRAMEGEN", "Frame generation"],
  ["VICTORY_MENU_FPS", "FPS limit"],
];
// Which emulator a pick plays with: trustno1's builds ("official"), Foxhound, this launcher's own
// builds ("launcher"), or the player's own victory.exe ("custom"). "" picks the recommended one.
const sourceOf = (pick, rec) => {
  const id = pick || rec || "";
  return pick === "custom" ? "custom" : pick === "newest" || id.startsWith("launcher-") ? "launcher"
    : id.startsWith("foxhound-") ? "foxhound" : "official";
};
const SOURCES = [
  ["official", "VIctory-NVIDIA (trustno1)"],
  ["foxhound", "Foxhound"],
  ["launcher", "This launcher's builds"],
];
// The version a newly chosen emulator starts with: trustno1 → the recommended build (or its newest),
// Foxhound → its newest release, this launcher → its newest build (updates itself).
function pickForSource(src) {
  const rec = state.build.recommended || "", list = (state.versions && state.versions.list) || [];
  if (src === "launcher") return "newest";
  if (src === "official" && rec.startsWith("trustno1-")) return "";
  const first = list.find(v => v.source === src);
  return first ? first.tag : null;
}
function emulatorBox() {
  if (!state.versions && !state.versionsAsked) { state.versionsAsked = true; send("versions"); }
  const src = sourceOf(state.build.pick || "", state.build.recommended || "");
  const q = document.createElement("div");
  q.className = "qbox emu";
  const sel = document.createElement("select");
  sel.id = "q-emulator";
  for (const [v, t] of SOURCES) sel.add(new Option(t, v, false, v === src));
  if (src === "custom") sel.add(new Option("Your own victory.exe", "custom", false, true));
  sel.disabled = state.busy;
  sel.title = "The emulator the game starts with. Settings › Launcher › victory.exe version picks which of its versions.";
  sel.onchange = () => {
    const pick = pickForSource(sel.value);
    if (pick === null) { toast("The list of versions is not here yet (offline?). Try again in a moment.", "bad"); sel.value = src; return; }
    sel.disabled = true;
    send("pickVersion", { pick });
  };
  const lab = document.createElement("label");
  lab.htmlFor = sel.id; lab.textContent = "Emulator";
  q.append(lab, sel);
  return q;
}

// The quick settings on Home, with the emulator and "Detect best settings".
function renderQuick() {
  const box = $("#quick");
  box.innerHTML = "";
  box.append(emulatorBox());
  const foxhound = sourceOf(state.build.pick || "", state.build.recommended || "") === "foxhound";
  for (const [key, label] of QUICK) {
    const it = item(key);
    if (!it || !visible(it)) continue;
    // Foxhound has no FPS limit and no Series S size of its own (its Series S is the 1080p class).
    if (foxhound && (key === "VICTORY_MENU_FPS" || key === "VICTORY_MENU_S_RES")) continue;
    const q = document.createElement("div");
    q.className = "qbox";
    const sel = document.createElement("select");
    sel.id = "q-" + key;
    for (const [v, t] of it.values) sel.add(new Option(t, v, false, v === value(key)));
    sel.onchange = () => set(key, sel.value);
    const lab = document.createElement("label");
    lab.htmlFor = sel.id; lab.textContent = label;
    q.append(lab, sel);
    box.append(q);
  }
  const d = document.createElement("button");
  d.className = "qdetect";
  d.textContent = "Detect best settings";
  d.title = "Reads your card, processor and memory and suggests console, resolution, DLSS and frame generation. You see the changes before they apply.";
  d.onclick = openDetect;
  box.append(d);
}

// A victory.exe version id as people read it: "trustno1 v2026.11.28.03", "launcher 1.2.4", "Foxhound v0.8.2".
const versionName = id => !id ? "" : id.startsWith("trustno1-") ? "trustno1 " + id.slice(9) : id.startsWith("launcher-v") ? "launcher " + id.slice(10)
  : id.startsWith("foxhound-") ? "Foxhound " + id.slice(9) : id;
function fmt(n, d = 0) { return n == null || isNaN(n) ? "–" : Number(n).toLocaleString("en-US", { maximumFractionDigits: d, minimumFractionDigits: d }); }
const consoleName = c => c === "series-s" ? "Series S" : "Series X";
const dlssName = d => ({ quality: "DLSS Quality", balanced: "DLSS Balanced", performance: "DLSS Performance", dlaa: "DLAA", off: "no DLSS" }[d] || (d ? "DLSS " + d : "no DLSS"));

// ---------- what the game is doing, read from what victory.exe prints ----------
// [label, short line, explanation] for the status on Home; the explanation shows on hover.
const PHASES = {
  idle: ["READY TO PLAY", "Nothing is running.",
    "Play starts the game. A preload first builds the shaders, so the game does not stop to make them while you play."],
  starting: ["STARTING", "victory.exe is starting.",
    "It checks NVIDIA's files, reads your settings and opens the game's window. Usually a few seconds."],
  shaders: ["PRELOAD · TRANSLATING SHADERS", "The console's shaders become PC shaders.",
    "Each of the game's ~26,000 Xbox shaders is translated once and kept in the cache. Heavy on the processor, a few minutes. Done again only when victory.exe changes."],
  pipelines: ["PRELOAD · BUILDING PIPELINES", "Your NVIDIA driver compiles the shaders for your card.",
    "Every pipeline earlier runs used is built ahead of time. This is the long part (up to an hour after an update): the first thousands are slow, then it speeds up. Stopped, the next preload goes on from there."],
  library: ["PRELOAD · STORING LOADING PIPELINES", "Those needed while loading go where the game reads them at start.",
    "So the loading screens do not stop to make them. A minute or two; the game starts right after."],
  loading: ["LOADING", "The game is open, on the title or a loading screen.",
    "Press A or Enter at the title screen. The live numbers start once you are in the world."],
  playing: ["IN THE WORLD", "You are playing.",
    "The live frame rate is below. Short stutters while it says “pipelines compiling” are the game meeting something new for the first time; they go away."],
  warmup: ["WARM-UP RUN", "First start of a new victory.exe.",
    "Once you are in the world the game plays for 10 seconds, then restarts by itself, once. A new version's first run otherwise stays at about 14 fps. Nothing is wrong."],
  stale: ["PRELOAD NEEDED", "Your shader cache does not match this victory.exe.",
    "The last run had to build shaders and pipelines while you played: that is what makes stutters, objects missing for a while and crashes in heavy scenes. A Full preload builds them all once (up to an hour); after it, this goes back to Ready."],
};
const PRELOAD = ["shaders", "pipelines", "library"];
const prog = { phase: null, n: 0, total: 0, samples: [], warmup: false, began: 0 };
const store = {
  get(k) { try { return localStorage.getItem(k); } catch { return null; } },
  set(k, v) { try { localStorage.setItem(k, v); } catch { } },
};

function progStep(phase, total) {
  prog.phase = phase; prog.n = 0; prog.total = total || 0; prog.samples = []; prog.began = Date.now();
}
// One line of victory.exe's output.
function readLine(raw) {
  const t = raw.trim();
  let m;
  if (t.startsWith("> victory play")) { progStep("starting"); prog.warmup = false; }
  else if (t.startsWith("First start of this version of victory.exe")) prog.warmup = true;
  else if (t.startsWith("Preloading shaders:")) progStep("shaders", +store.get("victory.shaderTotal") || 0);
  else if ((m = t.match(/^(\d+) shaders in the cache, (\d+) do not translate, (\d+) s$/))) {
    store.set("victory.shaderTotal", m[1]); prog.n = prog.total = +m[1];
  }
  else if ((m = t.match(/^(\d+) shaders in the cache, (\d+) s$/))) { if (prog.phase !== "shaders") progStep("shaders", +store.get("victory.shaderTotal") || 0); sample(+m[1], +m[2]); }
  else if ((m = t.match(/^(\d+) pipelines known, .*?; (\d+) to make/))) progStep("pipelines", +m[2]);
  else if ((m = t.match(/^(\d+) of (\d+), (\d+) s$/))) { if (prog.phase !== "pipelines") progStep("pipelines", +m[2]); prog.total = +m[2]; sample(+m[1], +m[3]); }
  else if ((m = t.match(/^into the pipeline library: (\d+) pipelines/))) progStep("library", +m[1]);
  else if ((m = t.match(/^(\d+) of (\d+) in the library, (\d+) s$/))) { if (prog.phase !== "library") progStep("library", +m[2]); prog.total = +m[2]; sample(+m[1], +m[3]); }
  else if (/^(Shaders preloaded in|The preload stopped|The preload did not start)/.test(t)) progStep("starting");
}
function sample(n, secs) {
  prog.n = n;
  prog.samples.push([secs, n]);
  if (prog.samples.length > 200) prog.samples.shift();
}
// Pieces per second over the last two minutes of the tool's own clock: the rate changes a lot
// (the first pipelines are the slow ones), so not the average since the start.
function rate() {
  const s = prog.samples;
  if (s.length < 2) return 0;
  const last = s[s.length - 1];
  let i = s.length - 2;
  while (i > 0 && last[0] - s[i - 1][0] <= 120) i--;
  const [t0, n0] = s[i];
  return last[0] > t0 ? (last[1] - n0) / (last[0] - t0) : 0;
}
function minutesText(secs) {
  if (secs < 60) return "less than a minute";
  const m = Math.round(secs / 60);
  return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, "0")} min`;
}
function phase() {
  if (!state.busy) return state.cache && state.cache.state === "cold" ? "stale" : "idle";
  if (PRELOAD.includes(prog.phase)) return prog.phase;
  if (state.running) {
    if (prog.warmup) return "warmup";
    const n = state.live && state.live.now;
    return n && n.draws >= 3000 ? "playing" : "loading";
  }
  return "starting";
}
function renderStatus() {
  const ph = phase();
  const [label, title, body] = PHASES[ph];
  $("#heroEye").textContent = label;
  $("#heroTipT").textContent = title;
  $("#heroTipB").textContent = body;
  const st = $("#heroStatus");
  st.classList.toggle("work", ["starting", "loading", ...PRELOAD].includes(ph));
  st.classList.toggle("warm", ph === "warmup");
  st.classList.toggle("stale", ph === "stale");
  $("span", $("#playBtn")).textContent = PRELOAD.includes(ph) ? "Preloading…" : state.running ? "Playing" : state.busy ? "Starting…" : "Play";

  const box = $("#heroProg");
  box.hidden = !PRELOAD.includes(ph);
  if (box.hidden) return;
  const what = { shaders: "Translating shaders", pipelines: "Building pipelines", library: "Storing loading pipelines" }[ph];
  const known = prog.total > 0;
  const pct = known ? Math.min(100, prog.n / prog.total * 100) : 0;
  box.classList.toggle("indef", !known);
  $("#progBar").style.width = pct.toFixed(1) + "%";
  $("#progWhat").textContent = known ? `${what} · ${fmt(prog.n)} of ${fmt(prog.total)} · ${pct.toFixed(0)}%` : `${what} · ${fmt(prog.n)}`;
  const r = rate();
  $("#progEta").textContent = !known || prog.n >= prog.total ? "" : r > 0 ? "about " + minutesText((prog.total - prog.n) / r) + " left" : "estimating…";
  const last = prog.samples.length ? prog.samples[prog.samples.length - 1][0] : 0;
  $("#progSub").textContent = [r > 0 ? `${fmt(r * 60)} per minute now` : "", last ? `${minutesText(last)} so far in this step` : "",
    ph === "pipelines" ? "speeds up after the first few thousand" : ""].filter(Boolean).join(" · ");
}

// ---------- detect the settings for this PC ----------
const optText = (key, v) => { const it = item(key); const o = it && it.values.find(([x]) => x === v); return o ? o[1] : (v === "" ? "Off" : v); };
// The card: NVIDIA or not, RTX or not, and its series (40 for an RTX 4070).
function card(pc) {
  const g = (pc.gpu || "").toUpperCase();
  const m = g.match(/RTX\s*(\d)0\d0/);
  return { nvidia: /NVIDIA|GEFORCE|RTX|GTX/.test(g), rtx: /RTX/.test(g), gen: m ? +m[1] * 10 : 0 };
}
// What this PC should know before it plays: [kind, text, actions] (actions: [label, fn]).
function pcWarnings(pc) {
  const out = [];
  if (!pc || !pc.gpu) return out;
  const c = card(pc), ram = pc.ramGb || 0;
  if (!c.nvidia)
    out.push(["bad", `${pc.gpu}: this emulator is made and tested for NVIDIA RTX cards. On other cards DLSS and frame generation do not run and crashes (like at the first cutscene) are likely. The original VIctory project supports AMD cards better.`, []]);
  else if (!c.rtx)
    out.push(["warn", `${pc.gpu.replace("NVIDIA GeForce ", "")} is not an RTX card: no DLSS and no DLSS frame generation, so expect a low frame rate. Series S is the lighter choice.`, []]);
  if (ram && ram <= 16)
    out.push(["warn", `${ram} GB of RAM is tight: Windows can run out of memory a few minutes into the world, then the frame rate falls to 1-4 and the game stops. Play on Series S, close the browser and other apps, and raise the page file (virtual memory) to 32 GB.`,
      [...(value("VICTORY_MENU_CONSOLE") !== "series-s" ? [["Use Series S", () => set("VICTORY_MENU_CONSOLE", "series-s")]] : []),
       ["Page file settings", () => send("open", { what: "pagefile" })]]]);
  return out;
}
function recommend(pc) {
  const vram = pc.vramGb || 0, ram = pc.ramGb || 0, threads = pc.threads || 0;
  const { rtx, gen } = card(pc);
  const strong = vram >= 10 && ram >= 24 && threads >= 8;
  const con = strong ? "series-x" : "series-s";
  const rec = [["VICTORY_MENU_CONSOLE", con, strong
    ? `${vram} GB of video memory and ${ram} GB of RAM run the full Series X detail.`
    : `Series S is much lighter, a better fit for ${vram} GB of video memory${ram < 24 ? ` and ${ram} GB of RAM` : ""}.`]];
  if (con === "series-x") rec.push(["VICTORY_MENU_RES", vram >= 10 ? "1440" : "1080to1440", vram >= 10
    ? "1440p. 4K costs far more for little gain while the processor holds the game back."
    : "Drawn at 1080p and shown at 1440p: easier on video memory."]);
  rec.push(["VICTORY_MENU_DLSS", rtx ? (con === "series-x" ? "performance" : "quality") : "off", rtx
    ? (con === "series-x" ? "The processor is what holds the game back: DLSS Performance frees the card for little cost to the picture." : "DLSS Quality keeps Series S's small picture sharp.")
    : "No RTX card: the game's own upscaler is used."]);
  const fg = rtx && gen >= 40 ? "2" : "0";
  rec.push(["VICTORY_MENU_FRAMEGEN", fg, fg === "2"
    ? `RTX ${gen} series: DLSS frame generation 2× doubles what you see. More than 2× adds input lag at this frame rate.`
    : rtx ? "DLSS frame generation needs an RTX 40 or later." : "Off on this card."]);
  rec.push(["VICTORY_MENU_FPS", "1000", "No limit: the game stays under 60 anyway, and a cap only adds waiting."]);
  rec.push(["VICTORY_BVH_BUILDER", "", "Ray tracing off: on this build it costs more than half the frame rate."]);
  return rec.filter(([k]) => item(k));
}
let detected = null;
function openDetect() {
  const pc = state.pc;
  if (!pc || !pc.gpu) { toast("Still reading your PC; try again in a moment.", null); return; }
  detected = recommend(pc);
  $("#detectPc").textContent = `${pc.gpu} · ${pc.vramGb || "?"} GB · ${(pc.cpu || "").replace(/\s+\d+-Core Processor/i, "")} (${pc.threads} threads) · ${pc.ramGb} GB RAM`;
  fillNotes($("#detectWarn"), pcWarnings(pc).map(([k, t]) => [k, t, []]));
  const list = $("#detectList");
  list.innerHTML = "";
  for (const [key, v, why] of detected) {
    const now = value(key), same = now === v;
    const row = document.createElement("div");
    row.className = "drow" + (same ? " same" : "");
    row.innerHTML = `<div class="dk"></div><div class="dv"></div><div class="dw"></div>`;
    $(".dk", row).textContent = (item(key).label || key).replace(/^Resolution.*/, "Resolution");
    $(".dv", row).innerHTML = same ? "" : `<s></s>`;
    if (!same) $(".dv s", row).textContent = optText(key, now);
    $(".dv", row).append(document.createTextNode((same ? "Already " : "→ ") + optText(key, v)));
    $(".dw", row).textContent = why;
    list.append(row);
  }
  $("#detectApply").disabled = detected.every(([k, v]) => value(k) === v);
  $("#detectModal").hidden = false;
  $("#detectApply").focus();
}
$("#detectCancel").onclick = () => { $("#detectModal").hidden = true; };
$("#detectModal").onclick = e => { if (e.target.id === "detectModal") $("#detectModal").hidden = true; };
document.addEventListener("keydown", e => { if (e.key === "Escape") $("#detectModal").hidden = true; });
$("#detectApply").onclick = () => {
  for (const [key, v] of detected || []) if (value(key) !== v) set(key, v);
  $("#detectModal").hidden = true;
  toast("Settings for your PC applied. They take effect the next time the game starts.", "good");
};

// ---------- recent runs ----------
const END = {
  running: ["RUNNING", "This run is going on now."],
  closed: ["CLOSED", "The game was closed normally."],
  warmup: ["WARM-UP RESTART", "First start of a new victory.exe: it played a little and restarted itself, as planned."],
  restarted: ["RESTARTED", "Restarted from the F1 menu to apply a setting."],
  crashed: ["CRASHED", "victory.exe stopped with an error: the log's end says why."],
  stopped: ["STOPPED", "The log ends without the game closing: it was ended from outside or stopped suddenly."],
};
function renderRecent() {
  const runs = state.recent;
  if (!runs) return;
  $("#recentCount").textContent = runs.length;
  const list = $("#runList");
  list.innerHTML = "";
  if (!runs.length) { list.innerHTML = `<div class="saveempty">Your runs show up here after you play.</div>`; return; }
  for (const r of runs) {
    const row = document.createElement("div");
    row.className = "run";
    row.innerHTML = `<div class="rfps"><b></b><span>FPS</span></div><div class="rbody"><div class="rt"><span class="rw"></span></div><div class="rm"></div></div>
      <div class="acts sm"><button class="ghost sm" data-a="open" title="Open the whole log in Notepad">Open log</button><button class="ghost sm" data-a="folder" title="Show the file in its folder">Show</button></div>`;
    $(".rfps b", row).textContent = r.median != null ? fmt(r.median, 1) : "–";
    $(".rw", row).textContent = r.started || r.file;
    const [tag, tip] = END[r.end] || END.stopped;
    $(".rt", row).insertAdjacentHTML("beforeend", `<span class="tag end-${r.end || "stopped"}"></span>`);
    $(".rt .tag", row).textContent = tag;
    $(".rt .tag", row).title = tip;
    $(".rm", row).textContent = [
      r.minutes != null ? (r.minutes < 1 ? "under a minute" : minutesText(r.minutes * 60)) : "",
      r.console ? consoleName(r.console) : "", r.dlss ? dlssName(r.dlss) : "",
      r.framegen && r.framegen !== "0" ? `frame gen ${r.framegen}×` : "",
      r.median != null ? `worst 10% ${fmt(r.low, 1)} · ${fmt(r.draws)} draws` : "did not reach the world",
      sizeText(r.bytes),
    ].filter(Boolean).join(" · ");
    $("[data-a=open]", row).onclick = () => send("openLog", { name: r.file, how: "open" });
    $("[data-a=folder]", row).onclick = () => send("openLog", { name: r.file, how: "folder" });
    list.append(row);
  }
}

// Before Play: what in the settings, the PC or the cache will make the run worse than it can be.
// The F1 menu writes the same settings: a choice made in the game shows (and is fixed) here.
function notices() {
  const out = [];
  const ch = state.cache;
  if (ch && ch.state === "cold") {
    const why = ch.world > 0 ? `about ${fmt(ch.making)} pipelines a frame were still being built in the world`
      : `${fmt(ch.misses)} shaders had to be translated (${fmt(ch.hits)} were ready)`;
    out.push(["warn", `Preload needed: in your last run ${why}. That is what causes stutters, objects missing for a while and crashes in heavy scenes. A Full preload builds them all once (up to an hour).`,
      [["Full preload", () => send("play", { preload: true })]]]);
  } else if (ch && ch.state === "unknown" && ch.newExe) {
    out.push(["info", "New victory.exe since your last preload. If the first run stutters a lot, this page will say whether a preload is needed.", []]);
  }
  out.push(...pcWarnings(state.pc));
  if (value("VICTORY_MENU_FPS") === "30")
    out.push(["warn", "FPS limit is 30: the game never goes above it, even with frame generation.", [["Remove the limit", () => set("VICTORY_MENU_FPS", "1000")]]]);
  const c = card(state.pc);
  if (state.pc.gpu && c.gen >= 40 && value("VICTORY_MENU_FRAMEGEN") === "0" && value("VICTORY_MENU_DLSS") !== "off" && item("VICTORY_MENU_FRAMEGEN"))
    out.push(["info", `Frame generation is off. On your RTX ${c.gen} series, 2× about doubles the frame rate you see.`, [["Turn on 2×", () => set("VICTORY_MENU_FRAMEGEN", "2")]]]);
  return out;
}
function fillNotes(box, list) {
  box.innerHTML = "";
  box.hidden = !list.length;
  for (const [kind, text, actions] of list) {
    const n = document.createElement("div");
    n.className = "note " + kind;
    n.innerHTML = `<i></i><span></span>`;
    $("span", n).textContent = text;
    for (const [label, fn] of actions || []) {
      const b = document.createElement("button");
      b.className = "ghost sm";
      b.textContent = label;
      b.onclick = fn;
      n.append(b);
    }
    box.append(n);
  }
}

function renderHome() {
  renderQuick();
  const play = $("#playBtn"), stop = $("#stopBtn"), pre = $("#preloadBtn");
  const note = $("#heroNote");
  const gameOk = state.prefs.gameFound;
  play.disabled = state.busy || !gameOk || !state.build.release && !state.build.pickId && state.prefs.build !== "diag";
  pre.disabled = play.disabled;
  $("#quickBtn").disabled = play.disabled;
  renderUpdPill();
  stop.hidden = !state.busy;
  renderStatus();
  note.textContent = !gameOk ? "Pick game_scarlett_master.exe in Settings › Launcher."
    : !state.build.release ? "victory.exe not found: put it beside the launcher or the game."
    : !state.build.dlss && value("VICTORY_MENU_DLSS") !== "off" ? "No DLSS files: the game starts with its own upscaler." : "";
  $("#heroSub").textContent = `${consoleName(value("VICTORY_MENU_CONSOLE"))} · ${dlssName(value("VICTORY_MENU_DLSS"))} · ` +
    (value("VICTORY_MENU_FRAMEGEN") === "0" ? "no frame generation" : `frame gen ${value("VICTORY_MENU_FRAMEGEN")}×`);
  fillNotes($("#notes"), state.busy ? [] : notices());

  // live
  const live = state.running && state.live && state.live.now;
  $("#live").hidden = !live;
  if (live) {
    const n = state.live.now;
    $("#lFps").textContent = fmt(n.fps, 1);
    const ratio = state.live.fgRatio;
    $("#lShown").textContent = ratio && ratio > 1 ? `≈ ${fmt(n.fps * ratio, 0)} shown with frame gen` : "";
    $("#lMs").textContent = fmt(n.ms, 0);
    $("#lDraws").textContent = fmt(n.draws);
    $("#lCard").textContent = state.live.card != null ? fmt(state.live.card) + "%" : "–";
    $("#lDrop").textContent = fmt(n.dropped);
    $("#lMaking").textContent = n.making > 0 ? `${fmt(n.making)} pipelines compiling` : "";
    $("#liveWhat").textContent = `· ${consoleName(state.live.console)} · ${dlssName(state.live.dlss)}`;
    chart($("#liveChart"), state.live.points || []);
  }

  // cards
  const l = state.last;
  if (l && l.median != null) {
    $("#cLast").textContent = `${fmt(l.median, 1)} fps`;
    $("#cLastS").textContent = `${consoleName(l.console)} · ${dlssName(l.dlss)} · ${fmt(l.draws)} draws · ${l.when || ""}`;
  } else if (l) {
    $("#cLast").textContent = "–";
    $("#cLastS").textContent = "The last session did not reach the open world.";
  }
  const b = state.build;
  const cold = state.cache && state.cache.state === "cold";
  $("#cBuild").textContent = !b.release ? "Missing" : cold ? "Preload needed" : "Ready";
  $("#cBuild").closest(".card").classList.toggle("warn", !!cold);
  const cacheText = !state.cache ? "" : cold ? " · shader cache out of date"
    : state.cache.state === "warm" ? " · shader cache ok" : "";
  const picked = b.pick === "custom" ? "your own victory.exe" : b.pick === "newest" ? "" : b.pickId
    ? `victory.exe ${versionName(b.pickId)}${b.pick ? " (picked)" : " (recommended)"}${b.pickReady ? "" : ", downloads at Play"}` : "";
  $("#cBuildS").textContent = (b.release ? picked || `victory.exe from ${b.release}` : "victory.exe not found") + (b.dlss ? " · DLSS ok" : " · no DLSS") + cacheText;
  $("#buildPill").textContent = b.release ? `build ${b.release.slice(5, 10)}` : "no build";
  const pc = state.pc;
  if (pc.gpu) {
    $("#cPc").textContent = pc.gpu.replace("NVIDIA GeForce ", "");
    $("#cPcS").textContent = `${pc.vramGb ? pc.vramGb + " GB · " : ""}${(pc.cpu || "").replace(/\s+\d+-Core Processor/i, "")} · ${pc.ramGb} GB RAM`;
  }
  $("#cSound").textContent = pc.audio || "–";
  renderRecent();
}

// ---------- charts ----------
function chart(canvas, points) {
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight || +canvas.getAttribute("height");
  if (!w) return;
  canvas.width = w * dpr; canvas.height = h * dpr;
  const g = canvas.getContext("2d");
  g.scale(dpr, dpr);
  g.clearRect(0, 0, w, h);
  if (points.length < 2) { g.fillStyle = "#5A6378"; g.font = "12px Segoe UI"; g.fillText("No frame numbers yet.", 8, h / 2); return; }
  const fps = points.map(p => p[1]), draws = points.map(p => p[2]);
  const top = Math.max(15, Math.ceil(Math.max(...fps) / 5) * 5), dmax = Math.max(...draws, 1);
  const pad = { l: 28, r: 6, t: 8, b: 16 };
  const X = i => pad.l + (w - pad.l - pad.r) * i / (points.length - 1);
  const Y = v => pad.t + (h - pad.t - pad.b) * (1 - v / top);
  g.strokeStyle = "rgba(255,255,255,.06)"; g.fillStyle = "#5A6378"; g.font = "10px Segoe UI"; g.lineWidth = 1;
  for (let v = 0; v <= top; v += top / 3) { g.beginPath(); g.moveTo(pad.l, Y(v)); g.lineTo(w - pad.r, Y(v)); g.stroke(); g.fillText(Math.round(v), 4, Y(v) + 3); }
  // draws as faint bars behind
  const bw = Math.max(1, (w - pad.l - pad.r) / points.length - 1);
  g.fillStyle = "rgba(127,184,255,.13)";
  draws.forEach((d, i) => { const bh = (h - pad.t - pad.b) * d / dmax * .8; g.fillRect(X(i) - bw / 2, h - pad.b - bh, bw, bh); });
  // fps
  const grad = g.createLinearGradient(0, pad.t, 0, h - pad.b);
  grad.addColorStop(0, "rgba(255,122,182,.35)"); grad.addColorStop(1, "rgba(255,122,182,0)");
  g.beginPath(); fps.forEach((f, i) => i ? g.lineTo(X(i), Y(f)) : g.moveTo(X(i), Y(f)));
  g.lineTo(X(fps.length - 1), h - pad.b); g.lineTo(X(0), h - pad.b); g.closePath(); g.fillStyle = grad; g.fill();
  g.beginPath(); fps.forEach((f, i) => i ? g.lineTo(X(i), Y(f)) : g.moveTo(X(i), Y(f)));
  g.strokeStyle = "#FF7AB6"; g.lineWidth = 2; g.lineJoin = "round"; g.stroke();
  g.fillStyle = "#8C95A8"; g.fillText(points[0][0], pad.l, h - 3); const t = points[points.length - 1][0]; g.fillText(t, w - pad.r - g.measureText(t).width, h - 3);
}

function renderSessions() {
  const l = state.last;
  if (!l) return;
  $("#sTitle").textContent = `Last session · ${consoleName(l.console)} · ${dlssName(l.dlss)}${l.framegen && l.framegen !== "0" ? ` · frame gen ${l.framegen}×` : ""} · ${l.when || ""}`;
  chart($("#lastChart"), l.points || []);
  const row = $("#sStats");
  const stat = (k, v) => `<div>${k}<b>${v}</b></div>`;
  row.innerHTML = l.median != null
    ? stat("Median", fmt(l.median, 1) + " fps") + stat("Worst 10%", fmt(l.low, 1) + " fps") + stat("Best 10%", fmt(l.high, 1) + " fps") + stat("Draws", fmt(l.draws)) +
      (l.fgRatio ? stat("Shown (frame gen)", "≈ " + fmt(l.median * l.fgRatio, 0) + " fps") : "") + (l.card != null ? stat("Card busy", fmt(l.card) + "%") : "")
    : stat("Open world", "not reached");
}

// ---------- all runs: table, filters, comparison ----------
// Every run the logs folder keeps, one row each: which build and settings it played with and the
// frame rate it had in the world. Headers sort, the selects filter, 2 to 4 ticked runs compare.
const RUN_COLS = [
  ["pick", ""], ["started", "Started"], ["build", "Build"], ["setup", "Console · size"], ["dlss", "DLSS"], ["framegen", "Frame gen"],
  ["minutes", "Length"], ["median", "Median FPS"], ["low", "Worst 10%"], ["high", "Best 10%"], ["draws", "Draws"], ["vramMb", "VRAM peak"], ["end", "Ended"],
];
const buildName = b => !b || b === "other" ? "this launcher's / own" : versionName(b);
const resName = r => r.size ? r.size.replace("x", "×") : r.res === "1440" ? "1440p" : r.res === "1080to1440" ? "1080p → 1440p" : r.console === "series-s" ? "Series S size" : "";
const fgName = f => !f || f === "0" ? "off" : `${f}×`;
const WHY = { gpu: "GPU stopped (device removed: often video memory full)", game: "the game's own crash report" };
const runFilter = { build: "", console: "", dlss: "", framegen: "", world: false };
let runSort = { key: "started", dir: -1 };
const picked = new Set();

function runValue(r, key) {
  switch (key) {
    case "setup": return `${consoleName(r.console)} ${resName(r)}`;
    case "build": return buildName(r.build);
    case "end": return r.end || "";
    default: return r[key];
  }
}
function renderRuns() {
  const runs = state.runs;
  if (!runs) return;
  // Filters: the values the runs have.
  const box = $("#runFilters");
  box.innerHTML = "";
  const filt = (key, label, name) => {
    const vals = [...new Set(runs.map(r => r[key] || ""))].sort();
    const sel = document.createElement("select");
    sel.add(new Option(`${label}: all`, ""));
    for (const v of vals) sel.add(new Option(`${label}: ${name(v)}`, v, false, runFilter[key] === v));
    sel.value = runFilter[key];
    sel.onchange = () => { runFilter[key] = sel.value; renderRuns(); };
    box.append(sel);
  };
  filt("build", "Build", buildName);
  filt("console", "Console", v => consoleName(v) || "?");
  filt("dlss", "DLSS", v => dlssName(v) || "off");
  filt("framegen", "Frame gen", fgName);
  const lab = document.createElement("label"); lab.className = "chk";
  lab.innerHTML = `<input type="checkbox"> Reached the world only`;
  $("input", lab).checked = runFilter.world;
  $("input", lab).onchange = e => { runFilter.world = e.target.checked; renderRuns(); };
  box.append(lab);

  let rows = runs.filter(r => (!runFilter.build || (r.build || "") === runFilter.build) && (!runFilter.console || (r.console || "") === runFilter.console)
    && (!runFilter.dlss || (r.dlss || "") === runFilter.dlss) && (!runFilter.framegen || (r.framegen || "") === runFilter.framegen)
    && (!runFilter.world || r.median != null));
  const { key, dir } = runSort;
  rows = rows.slice().sort((a, b) => {
    const x = runValue(a, key), y = runValue(b, key);
    if (x == null || x === "") return 1;
    if (y == null || y === "") return -1;
    return (typeof x === "number" && typeof y === "number" ? x - y : String(x).localeCompare(String(y))) * dir;
  });
  const best = Math.max(...rows.filter(r => r.median != null).map(r => r.median));
  $("#runsCount").textContent = rows.length === runs.length ? runs.length : `${rows.length} of ${runs.length}`;

  const head = $("#runTable thead");
  head.innerHTML = "";
  const tr = document.createElement("tr");
  for (const [k, label] of RUN_COLS) {
    const th = document.createElement("th");
    th.textContent = label + (k === key ? (dir < 0 ? " ▾" : " ▴") : "");
    if (k !== "pick") {
      th.className = "sort" + (k === key ? " on" : "");
      th.title = "Sort by " + label.toLowerCase();
      th.onclick = () => { runSort = { key: k, dir: runSort.key === k ? -runSort.dir : (["started", "median", "low", "high", "draws", "minutes"].includes(k) ? -1 : 1) }; renderRuns(); };
    }
    tr.append(th);
  }
  head.append(tr);

  const body = $("#runTable tbody");
  body.innerHTML = "";
  for (const r of rows) {
    const row = document.createElement("tr");
    if (r.median != null && r.median === best && rows.length > 1) row.className = "best";
    const [tag, tip] = END[r.end] || END.stopped;
    const cells = {
      pick: `<input type="checkbox" ${picked.has(r.file) ? "checked" : ""}>`,
      started: r.started || r.file,
      build: buildName(r.build),
      setup: `${consoleName(r.console) || "?"} · ${resName(r) || "–"}`,
      dlss: dlssName(r.dlss) || "off",
      framegen: fgName(r.framegen),
      minutes: r.minutes != null ? (r.minutes < 1 ? "< 1 min" : minutesText(r.minutes * 60)) : "–",
      median: r.median != null ? `<b>${fmt(r.median, 1)}</b>${r.median === best && rows.length > 1 ? ' <span class="tag live">BEST</span>' : ""}` : '<span class="dim">no world</span>',
      low: r.low != null ? fmt(r.low, 1) : "–",
      high: r.high != null ? fmt(r.high, 1) : "–",
      draws: r.draws != null ? fmt(r.draws) : "–",
      vramMb: r.vramMb ? fmt(r.vramMb / 1024, 1) + " GB" : "–",
      end: `<span class="tag end-${r.end || "stopped"}"></span>${r.why ? ` <span class="why">${r.why === "gpu" ? "GPU lost" : "game crash"}</span>` : ""}`,
    };
    for (const [k] of RUN_COLS) {
      const td = document.createElement("td");
      td.innerHTML = cells[k];
      if (k === "end") { $(".tag", td).textContent = tag; td.title = r.why ? `${tip} Why: ${WHY[r.why]}.` : tip; }
      if (k === "build") td.title = r.build || "";
      row.append(td);
    }
    const box_ = $("input", row);
    box_.onclick = e => e.stopPropagation();
    box_.onchange = () => { box_.checked ? picked.add(r.file) : picked.delete(r.file); updCompareBtn(); };
    row.onclick = () => { box_.checked = !box_.checked; box_.onchange(); };
    row.ondblclick = () => send("openLog", { name: r.file, how: "open" });
    row.title = "Click to tick for a comparison · double-click opens the log";
    body.append(row);
  }
  $("#runsNote").textContent = rows.length ? "FPS in the world only (title and loading screens left out). The logs folder keeps the last runs; older ones are gone." : "No run matches these filters.";
  updCompareBtn();
}
function updCompareBtn() {
  const n = [...picked].filter(f => (state.runs || []).some(r => r.file === f)).length;
  const b = $("#cmpBtn");
  b.disabled = n < 2 || n > 4;
  b.textContent = n ? `Compare (${n})` : "Compare";
  b.title = n > 4 ? "Up to 4 runs at once" : "Tick 2 to 4 runs in the table";
}

const CMP_COLORS = ["#FF7AB6", "#2DE1C2", "#FF9F43", "#A57BFF"];
// Seconds since the run's first frame line, for each point ("HH:MM:SS", past midnight too).
function runTimes(points) {
  let base = null, last = 0, add = 0;
  return points.map(p => {
    const [h, m, s] = p[0].split(":").map(Number);
    let t = h * 3600 + m * 60 + s + add;
    if (base !== null && t < last) { add += 86400; t += 86400; }
    if (base === null) base = t;
    last = t;
    return [(t - base) / 60, p[1], p[2]];
  });
}
function chartMulti(canvas, series) {
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight || +canvas.getAttribute("height");
  if (!w) return;
  canvas.width = w * dpr; canvas.height = h * dpr;
  const g = canvas.getContext("2d");
  g.scale(dpr, dpr);
  g.clearRect(0, 0, w, h);
  // The world only (3,000 draws or more, as the medians): menus and loading screens run at hundreds of fps.
  const world = p => p[2] >= 3000;
  const all = series.flatMap(s => s.points.filter(world));
  if (all.length < 2) { g.fillStyle = "#5A6378"; g.font = "12px Segoe UI"; g.fillText("None of these runs reached the open world.", 8, h / 2); return; }
  const top = Math.max(15, Math.ceil(Math.max(...all.map(p => p[1])) / 5) * 5), right = Math.max(1, ...series.flatMap(s => s.points.map(p => p[0])));
  const pad = { l: 28, r: 8, t: 8, b: 18 };
  const X = m => pad.l + (w - pad.l - pad.r) * m / right;
  const Y = v => pad.t + (h - pad.t - pad.b) * (1 - v / top);
  g.strokeStyle = "rgba(255,255,255,.06)"; g.fillStyle = "#5A6378"; g.font = "10px Segoe UI"; g.lineWidth = 1;
  for (let v = 0; v <= top; v += top / 3) { g.beginPath(); g.moveTo(pad.l, Y(v)); g.lineTo(w - pad.r, Y(v)); g.stroke(); g.fillText(Math.round(v), 4, Y(v) + 3); }
  const step = right > 60 ? 15 : right > 20 ? 5 : right > 5 ? 1 : .5;
  for (let m = 0; m <= right; m += step) g.fillText(`${m} min`, Math.min(X(m), w - pad.r - 34), h - 4);
  series.forEach((s, i) => {
    // A gap where the run was out of the world (a menu, a loading screen).
    g.beginPath();
    let on = false;
    for (const p of s.points) {
      if (!world(p)) { on = false; continue; }
      on ? g.lineTo(X(p[0]), Y(p[1])) : g.moveTo(X(p[0]), Y(p[1]));
      on = true;
    }
    g.strokeStyle = CMP_COLORS[i]; g.lineWidth = 2; g.lineJoin = "round"; g.stroke();
  });
}
function renderCompare(runs) {
  const card = $("#cmpCard");
  card.hidden = false;
  chartMulti($("#cmpChart"), runs.map(r => ({ points: runTimes(r.points || []) })));
  // (colours by class: the page's content policy drops inline styles)
  $("#cmpLegend").innerHTML = runs.map((r, i) => `<span><i class="c${i}"></i>${r.started || r.file} · ${buildName(r.build)}</span>`).join("");
  const length = r => { const t = runTimes(r.points || []); return t.length ? t[t.length - 1][0] : null; };
  // Settings rows: cells that differ between the runs stand out; number rows: the best one does.
  const rows = [
    ["Build", r => buildName(r.build), "same"],
    ["Console", r => consoleName(r.console) || "?", "same"],
    ["Size", r => resName(r) || "–", "same"],
    ["DLSS", r => dlssName(r.dlss) || "off", "same"],
    ["Frame gen", r => fgName(r.framegen), "same"],
    ["FPS limit", r => r.fpsCap ? (r.fpsCap === "1000" ? "none" : r.fpsCap) : "–", "same"],
    ["Length (frame lines)", r => length(r) != null ? minutesText(length(r) * 60) : "–", null],
    ["Median FPS", r => r.median, "max", 1],
    ["Worst 10% FPS", r => r.low, "max", 1],
    ["Best 10% FPS", r => r.high, "max", 1],
    ["Shown with frame gen", r => r.fgRatio && r.median ? r.median * r.fgRatio : null, "max", 0],
    ["Draws per frame", r => r.draws, null, 0],
    ["VRAM peak (GB)", r => r.vramMb ? r.vramMb / 1024 : null, "min", 1],
    ["Memory committed peak (GB)", r => r.commitMb ? r.commitMb / 1024 : null, "min", 1],
    ["Card busy (last)", r => r.card != null ? r.card : null, null, 0],
  ];
  const t = $("#cmpTable");
  t.innerHTML = `<thead><tr><th></th>${runs.map((r, i) => `<th><i class="dot c${i}"></i>${r.started || r.file}</th>`).join("")}</tr></thead>`;
  const body = document.createElement("tbody");
  for (const [label, get, mode, digits] of rows) {
    const vals = runs.map(get);
    const nums = vals.filter(v => typeof v === "number");
    const target = mode === "max" ? Math.max(...nums) : mode === "min" ? Math.min(...nums) : null;
    const differ = mode === "same" && new Set(vals.map(String)).size > 1;
    const tr = document.createElement("tr");
    tr.innerHTML = `<th>${label}</th>` + vals.map(v => {
      const shown = v == null ? "–" : typeof v === "number" ? fmt(v, digits ?? 0) : v;
      const cls = differ ? "diff" : typeof v === "number" && nums.length > 1 && v === target ? "win" : "";
      return `<td class="${cls}">${shown}</td>`;
    }).join("");
    body.append(tr);
  }
  t.append(body);
  card.scrollIntoView({ behavior: "smooth", block: "start" });
}

// ---------- settings ----------
const ICONS = {
  monitor: '<svg viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/></svg>',
  layers: '<svg viewBox="0 0 24 24"><path d="M12 3l9 5-9 5-9-5z"/><path d="M3 13l9 5 9-5"/></svg>',
  sun: '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.5 17.5L19 19M5 19l1.5-1.5M17.5 6.5L19 5"/></svg>',
  gamepad: '<svg viewBox="0 0 24 24"><rect x="2" y="7" width="20" height="11" rx="5"/><path d="M7 10v5M4.5 12.5h5"/><circle cx="16" cy="11" r="1"/><circle cx="18.5" cy="13.5" r="1"/></svg>',
  cpu: '<svg viewBox="0 0 24 24"><rect x="6" y="6" width="12" height="12" rx="2"/><path d="M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4"/></svg>',
  rocket: '<svg viewBox="0 0 24 24"><path d="M5 15c-1 1-2 4-2 6 2 0 5-1 6-2M14 4c3-1 6-1 6-1s0 3-1 6l-7 7-5-5z"/><circle cx="15" cy="9" r="1.5"/></svg>',
};
function renderSetNav() {
  const nav = $("#setNav");
  nav.innerHTML = "";
  const secs = [...state.catalog.sections, { id: "launcher", title: "Launcher", icon: "rocket" }];
  for (const s of secs) {
    const b = document.createElement("button");
    b.className = "sn" + (s.id === state.section && !state.query ? " on" : "");
    b.innerHTML = (ICONS[s.icon] || "") + `<span>${s.title}</span>`;
    b.onclick = () => { state.section = s.id; state.query = ""; $("#search").value = ""; renderSettings(); };
    nav.append(b);
  }
  const r = document.createElement("button");
  r.className = "sn reset"; r.textContent = "Restore defaults";
  r.onclick = () => { if (confirm("Put every F1 choice back to the VIctory-NVIDIA default?")) send("reset"); };
  nav.append(r);
}

function settingRow(it) {
  const row = document.createElement("div");
  const cur = value(it.key);
  row.className = "srow" + (state.values[it.key] !== undefined && cur !== it.values[0][0] ? " changed" : "");
  const txt = document.createElement("div");
  txt.className = "txt";
  const def = it.values[0][1];
  txt.innerHTML = `<div class="lab">${it.label}${it.live ? '<span class="tag live" title="Changes at once, with the game open">LIVE</span>' : ""}${cur === it.values[0][0] ? '<span class="tag def">DEFAULT</span>' : ""}</div><div class="desc">${it.desc || ""} <span class="dim">Default: ${def}.</span></div>`;
  row.append(txt);
  const short = it.values.length <= 4 && it.values.every(([, t]) => t.length <= 18);
  if (short) {
    const seg = document.createElement("div");
    seg.className = "seg";
    for (const [v, t] of it.values) {
      const b = document.createElement("button");
      b.textContent = t; b.className = v === cur ? "on" : "";
      b.onclick = () => set(it.key, v);
      seg.append(b);
    }
    row.append(seg);
  } else {
    const sel = document.createElement("select");
    sel.className = "pick";
    for (const [v, t] of it.values) sel.add(new Option(t, v, false, v === cur));
    sel.onchange = () => set(it.key, sel.value);
    row.append(sel);
  }
  return row;
}

// ---------- updates ----------
function updText(u) {
  if (!u) return "";
  const l = u.launcher || {}, v = u.victory || {};
  const parts = [];
  if (v.available) parts.push(`victory.exe ${v.latest}`);
  if (l.available) parts.push(`launcher ${l.latest}`);
  return parts.join(" + ");
}
function renderUpdPill() {
  const pill = $("#updPill"), u = state.upd;
  const what = updText(u);
  pill.hidden = !u || (!what && u.state !== "installing");
  if (pill.hidden) return;
  pill.textContent = u.state === "installing" ? (u.note || "Updating…") : `Update: ${what}`;
  pill.title = u.auto ? "Installs by itself as soon as the game is closed." : "Click to see the update in Settings › Launcher.";
}
function updateRow(row, btn, field) {
  const u = state.upd || { launcher: {}, victory: {} };
  const l = u.launcher || {}, v = u.victory || {};
  const lines = document.createElement("div"); lines.className = "updlines";
  const line = (html) => { const d = document.createElement("div"); d.innerHTML = html; lines.append(d); };
  line(`Launcher <b>${l.current || "?"}</b>` + (l.available ? ` → <b class="ok">${l.latest}</b>` : l.latest ? " (up to date)" : "") +
    (l.updatable ? "" : ' <span class="dim">· runs from the source, update it by building</span>'));
  line(`victory.exe <b>${v.current || "unknown"}</b>` + (v.available ? ` → <b class="ok">${v.latest}</b>` : v.latest ? ` (latest: ${v.latest})` : "") +
    (v.updatable ? "" : ' <span class="dim">· built from the source, update it by building</span>'));
  line(`<span class="dim">${u.state === "checking" ? "Checking…" : u.state === "installing" ? (u.note || "Installing…") : u.checked ? "Checked at " + u.checked : "Not checked yet"}${u.error ? ' · <span class="warn">' + u.error + "</span>" : ""}</span>`);
  const tg = document.createElement("button"); tg.className = "toggle" + (u.auto ? " on" : ""); tg.title = "Update automatically";
  tg.onclick = () => send("prefs", { autoUpdate: !u.auto });
  const any = l.available || v.available;
  row("Updates", "The launcher looks for new releases at start and every 6 hours: victory.exe and the launcher both from this fork's releases (victory.exe built on trustno1-coder's VIctory-NVIDIA, with this fork's F1 menu, stats panel and full screen). Downloads are checked against their SHA-256, and nothing is replaced while the game runs. The switch installs them by itself.",
    field(lines, btn("Check now", () => send("updCheck")), any ? btn("Update now", () => send("updApply"), "ghost sm primary") : btn("Releases", () => send("open", { what: "releases" })), tg));
}

function launcherRows() {
  const out = [];
  const row = (label, desc, control) => {
    const r = document.createElement("div"); r.className = "srow";
    const t = document.createElement("div"); t.className = "txt";
    t.innerHTML = `<div class="lab">${label}</div><div class="desc">${desc}</div>`;
    r.append(t, control); out.push(r);
  };
  const btn = (text, fn, cls = "ghost sm") => { const b = document.createElement("button"); b.className = cls; b.textContent = text; b.onclick = fn; return b; };
  const field = (...kids) => { const f = document.createElement("div"); f.className = "field"; f.append(...kids); return f; };

  const path = document.createElement("span"); path.className = "path"; path.textContent = state.prefs.gameExe || "not picked";
  row("Game", state.prefs.gameFound ? "The game_scarlett_master.exe of your dump (v1.0.2.1)." : "<span class=\"warn\">Pick the game_scarlett_master.exe of your dump.</span>",
    field(path, btn("Browse…", () => send("pickGame"))));

  const seg = document.createElement("div"); seg.className = "seg";
  for (const [v, t] of [["release", "Normal"], ["diag", "Diagnostics"]]) {
    const b = btn(t, () => send("prefs", { build: v }), v === state.prefs.build ? "on" : "");
    if (v === "diag" && !state.build.diag) b.title = "Not built yet (cargo build --profile diag -p victory --features diagnostics)";
    seg.append(b);
  }
  row("Build", `Normal: victory.exe (${state.build.release || "not found"}). Diagnostics: slower, but the log says why each draw went missing; it needs the source (${state.build.diag || "not built"}).`, seg);

  // The emulator, as on Home (players looked for trustno1's builds in the version list while this
  // launcher's builds were picked): the version list below follows it.
  {
    const src = sourceOf(state.build.pick || "", state.build.recommended || "");
    const eseg = document.createElement("div"); eseg.className = "seg";
    for (const [v, t] of SOURCES) {
      const b = document.createElement("button");
      b.textContent = t; b.className = v === src ? "on" : "";
      b.disabled = state.busy;
      b.onclick = () => {
        if (v === src) return;
        const pick = pickForSource(v);
        if (pick === null) { toast("The list of versions is not here yet (offline?). Try again in a moment.", "bad"); return; }
        send("pickVersion", { pick });
      };
      eseg.append(b);
    }
    row("Emulator", src === "custom" ? "You play with your own victory.exe (below). Pick an emulator to go back to its releases."
      : "Which emulator the game starts with (the same choice as on Home). The version list below shows its releases.", eseg);
  }

  // Which version of the emulator picked on Home: trustno1's builds (the recommended one first),
  // Foxhound's releases, or this launcher's builds (its newest first); the player's own always.
  if (!state.versions && !state.versionsAsked) { state.versionsAsked = true; send("versions"); }
  const vsel = document.createElement("select"); vsel.className = "pick";
  const pick = state.build.pick || "", rec = state.build.recommended || "";
  const list = (state.versions && state.versions.list) || [];
  const src = sourceOf(pick, rec);
  const shows = s => src === "custom" || src === s;
  const recV = list.find(v => v.tag === rec);
  if (shows(sourceOf("", rec)))
    vsel.add(new Option(`Recommended · ${versionName(rec)}${recV && !recV.kept ? ` · download ${recV.mb} MB` : ""}`, "", false, pick === ""));
  if (shows("launcher")) vsel.add(new Option("This launcher's newest (updates itself)", "newest", false, pick === "newest"));
  const group = (label, items) => {
    if (!items.length) return;
    const g = document.createElement("optgroup"); g.label = label;
    for (const v of items)
      g.append(new Option(`${versionName(v.tag)} · ${v.date}${v.source !== "launcher" ? ` · ${fmt(v.downloads)} downloads` : ""}${v.kept ? "" : ` · download ${v.mb} MB`}`, v.tag, false, pick === v.tag));
    vsel.append(g);
  };
  if (shows("official")) group("trustno1's official builds", list.filter(v => v.source === "official"));
  if (shows("foxhound")) group("Foxhound releases", list.filter(v => v.source === "foxhound"));
  if (shows("launcher")) group("This launcher's builds", list.filter(v => v.source === "launcher"));
  if (pick && !["newest", "custom"].includes(pick) && ![...vsel.options].some(o => o.value === pick)) vsel.add(new Option(versionName(pick), pick, false, true));
  vsel.add(new Option(pick === "custom" ? "My own victory.exe (picked)" : "My own victory.exe…", "custom", false, pick === "custom"));
  vsel.onchange = () => { vsel.disabled = true; send("pickVersion", { pick: vsel.value }); };
  vsel.disabled = state.busy;
  const vdesc = (pick === "custom" ? `Your own: <span class="path">${(state.prefs.victoryCustom || "").replace(/&/g, "&amp;").replace(/</g, "&lt;")}</span>. `
      : pick === "newest" ? "This launcher's newest victory.exe, which updates itself. "
      : pick && pick.startsWith("foxhound-") ? `${versionName(pick)}: readmet3xt-lab's fork, started the way its own launcher does (shaders, pipelines, then the game). Console, size, DLSS, frame generation, full screen and dark areas come from these settings; F1 and the stats panel are not in it, so change settings here between runs. Its frame generation shows in full screen only. `
      : pick ? `${versionName(pick)}, kept in your data folder (updates do not touch it). `
      : `The recommended build: ${versionName(rec)}, the most played and the last before the changes players found worse (VRAM and RAM filling up, green and purple pictures). `)
    + "The emulator is picked above (or on Home); here, which of its versions. Pick another if one plays worse on your PC, or a victory.exe you built. Another version has its own shader cache: Home says when a preload is needed."
    + (state.versions && state.versions.error ? ` <span class="warn">Could not list the releases: ${state.versions.error}</span>` : "");
  row("victory.exe version", vdesc, vsel);

  const tg = document.createElement("button"); tg.className = "toggle" + (state.prefs.closeOnPlay ? " on" : "");
  tg.onclick = () => send("prefs", { closeOnPlay: !state.prefs.closeOnPlay });
  row("Minimize on play", "Hides the launcher when the game starts.", tg);

  const ov = document.createElement("button"); ov.className = "toggle" + (state.prefs.overlay !== false ? " on" : "");
  ov.onclick = () => send("prefs", { overlay: state.prefs.overlay === false });
  row("Stats overlay (F3)", "The launcher's own panel over the game: real FPS and the last minute of it, frame generation, draws and draws dropped, video memory, how busy the card is and RAM. It reads the game window, Windows and the log, nothing inside the emulator, so it works with every build (trustno1's, Foxhound, this launcher's). F3 in the game shows or hides it. If a build's own panel also shows, turn that one off in Settings.", ov);

  const ta = document.createElement("textarea"); ta.className = "extra"; ta.spellcheck = false;
  ta.placeholder = "VICTORY_NAME=value\n(one per line)"; ta.value = state.prefs.extra || "";
  ta.onchange = () => send("prefs", { extra: ta.value });
  row("Extra options", "Emulator settings that are not in the lists, passed as <code>--set</code> to <code>victory play</code>. For people who know what they are changing.", ta);

  updateRow(row, btn, field);

  row("DLSS files", state.build.dlss ? `Found in ${state.build.dlss}.` : "Not found. The button downloads them from NVIDIA (official GitHub, ~70 MB).",
    field(btn(state.build.dlss ? "Download again" : "Download DLSS", () => send("tool", { what: "get-dlss" }))));
  row("Keys (mouse and keyboard)", "The keys and the sensitivity live in bindings.ini (also editable in F1 › KEY BINDINGS).", field(btn("Open bindings.ini", () => send("open", { what: "bindings" }))));
  row("Folders", "Saves, logs and the settings file F1 and this launcher share.",
    field(btn("Saves", () => send("open", { what: "saves" })), btn("Logs", () => send("open", { what: "logs" })), btn("Settings (txt)", () => send("open", { what: "settings" }))));
  return out;
}

function renderSettings() {
  renderSetNav();
  const list = $("#setList");
  list.innerHTML = "";
  const q = state.query.trim().toLowerCase();
  if (q) {
    $("#secTitle").textContent = "Results";
    $("#secNote").textContent = `Settings matching “${state.query}”.`;
    for (const s of state.catalog.sections) {
      const found = s.items.filter(it => visible(it) && (it.label + " " + (it.desc || "") + " " + it.key).toLowerCase().includes(q));
      if (!found.length) continue;
      const h = document.createElement("div"); h.className = "sgroup"; h.textContent = s.title; list.append(h);
      found.forEach(it => list.append(settingRow(it)));
    }
    if (!list.children.length) list.innerHTML = '<div class="sub">Nothing found.</div>';
    return;
  }
  if (state.section === "launcher") {
    $("#secTitle").textContent = "Launcher";
    $("#secNote").textContent = "Where the game is, which build to use, and shortcuts to the folders.";
    launcherRows().forEach(r => list.append(r));
    return;
  }
  const s = state.catalog.sections.find(x => x.id === state.section) || state.catalog.sections[0];
  if (!s) return;
  $("#secTitle").textContent = s.title;
  $("#secNote").textContent = s.note || "The same options as the F1 menu, in the same file: what you change here shows in F1, and the other way round. They apply the next time the game starts (those marked LIVE, at once).";
  s.items.filter(visible).forEach(it => list.append(settingRow(it)));
}

function render() {
  renderHome();
  if ($("#v-settings").classList.contains("on")) renderSettings();
  if ($("#v-sessions").classList.contains("on")) renderSessions();
}

// ---------- console ----------
function appendOut(lines) {
  const out = $("#out");
  const atEnd = out.scrollTop + out.clientHeight >= out.scrollHeight - 20;
  for (const l of lines) {
    for (const part of (l.text || "").split("\n")) if (part) readLine(part);
    const s = document.createElement("span");
    if (l.kind) s.className = l.kind;
    s.textContent = l.text;
    out.append(s);
  }
  while (out.childNodes.length > 3000) out.firstChild.remove();
  if (atEnd) out.scrollTop = out.scrollHeight;
  if (!$("#v-console").classList.contains("on")) $("#outDot").hidden = false;
  renderStatus();
}

function toast(text, kind) {
  const t = document.createElement("div");
  t.className = "toast" + (kind ? " " + kind : "");
  t.textContent = text;
  $("#toasts").append(t);
  setTimeout(() => t.remove(), 5200);
}

// ---------- saves ----------
const sizeText = b => b >= 1 << 20 ? (b / (1 << 20)).toFixed(1) + " MB" : Math.max(1, Math.round(b / 1024)) + " KB";
const saveUi = { open: new Set(), query: "" };
const gameBusy = () => state.running || state.busy;
const slotLabel = s => s.auto ? "Autosave" : `Slot ${s.number + 1}`;
// An autosave's title starts with the game's own "(Autosave)" in its language: the label says it.
const slotTitle = s => (s.auto ? (s.title || "").replace(/^\(.*?\)\s*/, "") : s.title) || "(no title)";
const madeByLauncher = k => /^(Before loading|Before restoring) /.test(k.name);

// One slot as a tile; `restore` (a kept copy's id) adds its button.
function slotTile(s, newest, restore) {
  const t = document.createElement("div");
  t.className = "slot" + (newest ? " newest" : "");
  t.innerHTML = `<div class="lbl"><span class="sl"></span></div><div class="tt"></div><div class="dt"></div>`;
  $(".sl", t).textContent = slotLabel(s);
  if (newest) $(".lbl", t).insertAdjacentHTML("beforeend", `<span class="tag new">LATEST</span>`);
  $(".tt", t).textContent = slotTitle(s);
  $(".tt", t).title = s.title || "";
  $(".dt", t).textContent = `${s.saved} · ${sizeText(s.bytes)}`;
  if (restore) {
    const b = document.createElement("button");
    b.className = "ghost sm restore";
    b.textContent = "Restore this slot";
    b.title = "Puts only this slot into the game's save, as it was in this copy. Your other slots stay; the game's save is kept as a copy first.";
    b.onclick = () => {
      if (gameBusy()) { toast("Close the game first: it writes its save while it runs.", "bad"); return; }
      if (confirm(`Restore "${s.title}" (${slotLabel(s)}) into the game's save?\n\nOnly this slot changes. The game's current save is kept as a copy first.`))
        send("saveSlot", { id: restore, container: s.container });
    };
    t.append(b);
  }
  return t;
}

function fillSlots(grid, slots, restore) {
  grid.innerHTML = "";
  if (!slots || !slots.length) { grid.innerHTML = `<div class="slotempty">No slots found in this save.</div>`; return; }
  slots.forEach((s, i) => grid.append(slotTile(s, i === 0, restore)));
}

function renderSaves() {
  const sv = state.saves;
  if (!sv) return;
  const live = sv.live || {};
  const slots = live.slots || [];
  $("#liveSave").textContent = !live.exists ? "No save yet" : slots.length ? slotTitle(slots[0]) : "Changed " + (live.changed || "?");
  $("#liveSaveS").textContent = live.exists
    ? [slots.length ? "Last saved " + slots[0].saved : "Changed " + (live.changed || "?"), `${slots.length} slot${slots.length === 1 ? "" : "s"}`, sizeText(live.bytes)].join(" · ")
    : "Play once and save in the game.";
  fillSlots($("#liveSlots"), live.exists ? slots : [], null);
  $("#liveSlots").hidden = !live.exists;

  const kept = sv.kept || [];
  $("#keptCount").textContent = kept.length;
  const q = saveUi.query.trim().toLowerCase();
  const shown = q ? kept.filter(k => [k.name, k.note, ...(k.slots || []).map(s => s.title)].join(" ").toLowerCase().includes(q)) : kept;
  const list = $("#saveList");
  list.innerHTML = "";
  if (!kept.length || !shown.length) {
    const e = document.createElement("div");
    e.className = "saveempty";
    e.textContent = kept.length ? "No kept copy matches." : "No kept copies yet. Back up the game's save above, or import a zip someone shared.";
    list.append(e);
    return;
  }
  for (const k of shown) {
    const open = saveUi.open.has(k.id);
    const item = document.createElement("div");
    item.className = "saveitem" + (open ? " open" : "") + (madeByLauncher(k) ? " mine" : "");
    item.innerHTML = `<div class="row"><div class="ico"><svg viewBox="0 0 24 24"><path d="M5 3h11l3 3v14a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1z"/><path d="M8 3v5h7V3M8 21v-7h8v7"/></svg></div>
      <div class="body"><div class="nm"><span class="t"></span></div><div class="meta"></div></div>
      <div class="acts"><button class="ghost sm primary" data-a="load" title="Make this whole copy the game's save">Load</button><button class="ghost sm" data-a="rename">Rename</button><button class="ghost sm" data-a="export" title="Save as a zip to share">Export</button><button class="ghost sm danger" data-a="delete">Delete</button>
      <button class="chev" data-a="slots" title="Slots in this copy"><svg viewBox="0 0 24 24"><path d="M6 9l6 6 6-6"/></svg></button></div></div>`;
    $(".nm .t", item).textContent = k.name;
    if (madeByLauncher(k)) $(".nm", item).insertAdjacentHTML("beforeend", `<span class="tag def">AUTO COPY</span>`);
    const ks = k.slots || [];
    $(".meta", item).textContent = [k.made, ks.length ? `${ks.length} slot${ks.length === 1 ? "" : "s"}` : "", ks.length ? "latest: " + slotTitle(ks[0]) : "", sizeText(k.bytes), k.note].filter(Boolean).join(" · ");
    $("[data-a=load]", item).onclick = () => {
      if (gameBusy()) { toast("Close the game first: it writes its save while it runs.", "bad"); return; }
      if (confirm(`Load "${k.name}"? Every slot of the game's save is replaced by this copy's. The game's current save is kept as a copy first.`)) send("saveLoad", { id: k.id });
    };
    $("[data-a=rename]", item).onclick = () => {
      const nm = $(".nm .t", item);
      const input = document.createElement("input");
      input.value = k.name; input.maxLength = 60;
      nm.replaceChildren(input); input.focus(); input.select();
      const done = ok => { if (ok && input.value.trim() && input.value.trim() !== k.name) send("saveRename", { id: k.id, name: input.value.trim() }); else nm.textContent = k.name; };
      input.onkeydown = e => { if (e.key === "Enter") done(true); if (e.key === "Escape") done(false); };
      input.onblur = () => done(true);
    };
    $("[data-a=export]", item).onclick = () => send("saveExport", { id: k.id, name: k.name });
    $("[data-a=delete]", item).onclick = () => { if (confirm(`Delete "${k.name}"? It goes to the Recycle Bin.`)) send("saveDelete", { id: k.id }); };
    $("[data-a=slots]", item).onclick = () => { open ? saveUi.open.delete(k.id) : saveUi.open.add(k.id); renderSaves(); };
    if (open) {
      const more = document.createElement("div");
      more.className = "more";
      more.innerHTML = `<div class="slotgrid"></div><div class="hint">Restore one slot to bring back a single mission without touching your other slots.</div>`;
      fillSlots($(".slotgrid", more), ks, k.id);
      item.append(more);
    }
    list.append(item);
  }
}
$("#backupForm").onsubmit = e => {
  e.preventDefault();
  send("saveBackup", { name: $("#backupName").value });
  $("#backupName").value = "";
};
$("#saveImport").onclick = () => send("saveImport");
$("#saveSearch").oninput = e => { saveUi.query = e.target.value; renderSaves(); };

// ---------- messages ----------
let closeAsked = 0;
function onMessage(m) {
  switch (m.type) {
    case "app": $("#winBtns").hidden = !m.frame; break;
    case "settings": state.values = m.values || {}; render(); break;
    case "prefs": state.prefs = m.prefs || {}; render(); break;
    case "build": state.build = m; render(); break;
    case "pc": state.pc = m.pc || {}; render(); break;
    case "last": state.last = m.session; render(); break;
    case "update": state.upd = m; renderUpdPill(); if ($("#v-settings").classList.contains("on") && state.section === "launcher" && !state.query) renderSettings(); break;
    case "state":
      state.running = m.running; state.busy = m.busy; state.live = m.live || null;
      $("#skipBtn").hidden = m.phase !== "warm";
      if (!state.busy) closeAsked = 0;
      $("#stopBtn").textContent = closeAsked && Date.now() - closeAsked > 8000 ? "Force close" : "Close the game";
      renderHome();
      break;
    case "started": toast(m.preload ? (m.quick ? "Quick preload; the game starts right after." : "Full preload; the game starts right after.") : "Starting the game…", "good"); break;
    case "recent": state.recent = m.runs || []; renderRecent(); if (state.runs && !state.running) send("runs"); break;
    case "runs": state.runs = m.runs || []; renderRuns(); break;
    case "compare": updCompareBtn(); renderCompare(m.runs || []); break;
    case "ended": prog.warmup = false; prog.phase = null; renderStatus(); if (m.code && m.code !== 0) toast(`victory.exe exited with code ${m.code}. See the Output tab.`, "bad"); break;
    case "out": appendOut(m.lines || []); break;
    case "toast": toast(m.text, m.kind); break;
    case "saves": state.saves = m; renderSaves(); break;
    case "cache": state.cache = m; renderHome(); break;
    case "versions": state.versions = m; if ($("#v-settings").classList.contains("on") && state.section === "launcher" && !state.query) renderSettings(); if ($("#v-home").classList.contains("on")) renderQuick(); break;
    case "reportFiles":
      for (const f of m.files || []) if (!rep.files.some(x => x.path === f.path)) rep.files.push(f);
      renderReport();
      break;
    case "reportSent":
      $("#repSend").disabled = false;
      if (m.error) {
        $("#repNote").textContent = `Not sent: ${m.error}. You can try again, or save it as a .zip and post it in the channel.`;
        toast("The report was not sent.", "bad");
        break;
      }
      $("#repNote").textContent = "Sent. Thank you! The author got your report with the pictures, the log and your specs.";
      toast("Report sent. Thank you!", "good");
      // a fresh form for the next one
      rep.files = []; $("#repTitle").value = ""; $("#repText").value = ""; $("#repSteps").value = "";
      renderReport();
      break;
    case "reportSaved":
      $("#repSave").disabled = false;
      if (m.error) { toast("Could not save the report: " + m.error, "bad"); break; }
      $("#repNote").textContent = `Saved: ${m.path} (${fmt(m.mb, 1)} MB).` + (m.mb > 25 ? " Over 25 MB: the channel may refuse it; leave out a long video, or post the video as a link." : " Post it in the channel with the copied text, or drag it into the GitHub issue.");
      toast("Report saved on your desktop.", "good");
      break;
  }
}

// ---------- bug report ----------
// What the player writes, the media they add and what the launcher adds (the run's log, settings,
// PC), saved as one .zip on the desktop; the launcher sends nothing anywhere.
const REP_KINDS = [["crash", "Crash or freeze"], ["graphics", "Graphics"], ["performance", "Performance"], ["launcher", "Launcher"], ["other", "Other"]];
const rep = { kind: "crash", files: [] };
function renderReport() {
  const seg = $("#repKind");
  seg.innerHTML = "";
  for (const [v, t] of REP_KINDS) {
    const b = document.createElement("button");
    b.textContent = t; b.className = v === rep.kind ? "on" : "";
    b.onclick = () => { rep.kind = v; renderReport(); };
    seg.append(b);
  }
  const box = $("#repFiles");
  box.innerHTML = "";
  $("#repCount").textContent = rep.files.length || "";
  if (!rep.files.length) box.innerHTML = `<div class="saveempty">No screenshots or videos yet. A picture of the bug helps the most: "Capture the game window" takes one while the game is open.</div>`;
  for (const f of rep.files) {
    const it = document.createElement("div");
    it.className = "repfile";
    it.innerHTML = (f.thumb ? `<img alt="">` : `<div class="repicon"></div>`) + `<div class="repname"></div><div class="dim repmb"></div><button class="ghost sm" title="Take it out of the report">Remove</button>`;
    if (f.thumb) $("img", it).src = f.thumb;
    else $(".repicon", it).textContent = f.kind === "video" ? "VIDEO" : f.kind === "image" ? "IMAGE" : "FILE";
    $(".repname", it).textContent = f.name;
    $(".repmb", it).textContent = fmt(f.mb, 1) + " MB";
    $("button", it).onclick = () => { rep.files = rep.files.filter(x => x !== f); renderReport(); };
    box.append(it);
  }
  // The run it happened in: the newest by default.
  const sel = $("#repRun"), was = sel.value;
  sel.innerHTML = "";
  for (const r of state.recent || [])
    sel.add(new Option(`${r.started || r.file}${r.median != null ? ` · ${fmt(r.median, 1)} fps` : ""} · ${(END[r.end] || END.stopped)[0].toLowerCase()}`, r.file));
  if (!sel.options.length) sel.add(new Option("no run yet", ""));
  if (was && [...sel.options].some(o => o.value === was)) sel.value = was;
}
function repPayload() {
  return {
    title: $("#repTitle").value, kind: (REP_KINDS.find(k => k[0] === rep.kind) || REP_KINDS[4])[1], text: $("#repText").value, steps: $("#repSteps").value,
    files: rep.files.map(f => f.path), log: $("#repLog").checked ? $("#repRun").value : "",
    settings: $("#repSettings").checked, pc: $("#repPc").checked, contact: $("#repContact").value,
  };
}
function repReady() {
  if ($("#repText").value.trim() || rep.files.length) return true;
  toast("Say what happened or add a picture first.", "bad"); $("#repText").focus();
  return false;
}
$("#repAdd").onclick = () => send("reportAdd");
$("#repCapture").onclick = () => send("reportCapture");
$("#repSend").onclick = () => {
  if (!repReady()) return;
  const mb = rep.files.reduce((s, f) => s + (f.mb || 0), 0);
  $("#repSend").disabled = true;
  $("#repNote").textContent = mb > 20 ? `Sending (${fmt(mb, 0)} MB of pictures and videos: this can take a minute)…` : "Sending…";
  send("reportSend", repPayload());
};
$("#repSave").onclick = () => {
  if (!repReady()) return;
  $("#repSave").disabled = true; $("#repNote").textContent = "Putting the report together…";
  send("reportSave", repPayload());
};

// ---------- wiring ----------
function show(view) {
  $$(".nav").forEach(b => b.classList.toggle("on", b.dataset.view === view));
  $$(".view").forEach(v => v.classList.toggle("on", v.id === "v-" + view));
  if (view === "console") $("#outDot").hidden = true;
  if (view === "saves") send("saves");
  if (view === "report") renderReport();
  if (view === "sessions") send("runs");
  render();
}
$("#toRuns").onclick = () => { show("sessions"); setTimeout(() => $("#runsCard").scrollIntoView({ behavior: "smooth", block: "start" }), 50); };
$("#runsReload").onclick = () => send("runs");
$("#skipBtn").onclick = () => { $("#skipBtn").hidden = true; send("skipWarm"); };
$("#cmpBtn").onclick = () => {
  const names = [...picked].filter(f => (state.runs || []).some(r => r.file === f));
  if (names.length < 2) return;
  $("#cmpBtn").disabled = true; $("#cmpBtn").textContent = "Reading the logs…";
  send("compare", { names });
};
$("#cmpClose").onclick = () => { $("#cmpCard").hidden = true; };
$$(".nav").forEach(b => b.onclick = () => show(b.dataset.view));
$$("[data-win]").forEach(b => b.onclick = () => send("win", { do: b.dataset.win }));
document.addEventListener("click", e => { const o = e.target.closest("[data-open]"); if (o) send("open", { what: o.dataset.open }); });
$("#playBtn").onclick = () => send("play", { preload: false });
$("#preloadBtn").onclick = () => send("play", { preload: true });
$("#quickBtn").onclick = () => send("play", { preload: true, quick: true });
$("#updPill").onclick = () => { state.section = "launcher"; state.query = ""; show("settings"); };
$("#stopBtn").onclick = () => {
  const force = closeAsked && Date.now() - closeAsked > 8000;
  if (force && !confirm("Force it closed? Anything not saved in the game is lost.")) return;
  if (!closeAsked) closeAsked = Date.now();
  send("close", { force: !!force });
};
$("#search").oninput = e => { state.query = e.target.value; renderSettings(); };
$("#clearOut").onclick = () => { $("#out").innerHTML = ""; };
window.addEventListener("resize", () => render());
if (host) host.addEventListener("message", e => onMessage(e.data));

// ---------- demo (opened in a browser, without the launcher) ----------
function demoAnswer(m) {
  const at = t => setTimeout(t, 30);
  if (m.cmd === "init") {
    const pts = []; for (let i = 0; i < 120; i++) { const t = `13:${String(10 + Math.floor(i / 12)).padStart(2, "0")}:${String((i * 5) % 60).padStart(2, "0")}`; pts.push([t, 9 + 3 * Math.sin(i / 9) + Math.random() * 1.5, 6000 + 3500 * Math.abs(Math.sin(i / 14))]); }
    at(() => {
      onMessage({ type: "app", frame: false });
      onMessage({ type: "settings", values: { VICTORY_MENU_DLSS: "balanced", VICTORY_MENU_FRAMEGEN: "3", VICTORY_MENU_FPS: "120", VICTORY_MENU_FG_TYPE: "dlss", VICTORY_MENU_CONSOLE: "series-x" } });
      onMessage({ type: "prefs", prefs: { gameExe: "D:\\Games\\GTA VI\\game_scarlett_master.exe", gameFound: true, build: "release", extra: "", closeOnPlay: false } });
      onMessage({ type: "build", release: "2026-11-28 12:47", diag: null, dlss: "C:\\VIctory-NVIDIA\\nvidia-sdk\\Streamline\\bin\\x64", repo: "C:\\VIctory-NVIDIA" });
      onMessage({ type: "update", state: "idle", auto: true, checked: "14:02", launcher: { current: "1.1.0", latest: "1.1.0", available: false, updatable: true }, victory: { current: "v2026.11.28.03", latest: "v2026.11.28.03", available: false, updatable: true } });
      onMessage({ type: "pc", pc: { gpu: "NVIDIA GeForce RTX 5070", vramGb: 12, cpu: "AMD Ryzen 5 5600 6-Core Processor", threads: 12, ramGb: 40, audio: "Speakers (Realtek)" } });
      onMessage({ type: "last", session: { console: "series-x", dlss: "performance", framegen: "3", median: 11.2, low: 7.6, high: 13.4, draws: 8400, fgRatio: 3, card: 47, when: "Nov 28, 13:40", points: pts } });
      onMessage({ type: "state", running: true, busy: true, live: { console: "series-x", dlss: "balanced", fgRatio: 3, card: 52, now: { fps: 11.8, ms: 84, draws: 8120, dropped: 190, making: 0 }, points: pts.slice(-60) } });
      onMessage({ type: "recent", runs: [
        { file: "victory-nvidia-play-20261129-020514-30076.log", started: "2026-11-29 02:05", minutes: 18.5, bytes: 20297871, console: "series-x", dlss: "balanced", framegen: "2", median: 12.7, low: 9.1, draws: 7077, end: "closed" },
        { file: "victory-nvidia-play-20261129-003146-13760.log", started: "2026-11-29 00:31", minutes: 93.4, bytes: 11101944, console: "series-x", dlss: "balanced", framegen: "2", median: null, end: "warmup" },
        { file: "victory-nvidia-play-20261128-210552-12076.log", started: "2026-11-28 21:05", minutes: 186.2, bytes: 134702766, console: "series-s", dlss: "quality", framegen: "2", median: 14.2, low: 10.4, draws: 6120, end: "closed" },
        { file: "victory-nvidia-play-20261128-191503-29792.log", started: "2026-11-28 19:15", minutes: 0.6, bytes: 840000, console: "series-x", dlss: "balanced", framegen: "3", median: null, end: "crashed" } ] });
      onMessage({ type: "out", lines: [{ text: "> victory play \"C:\\...\\game_scarlett_master.exe\"\n", kind: "cmd" }, { text: "Log: %LOCALAPPDATA%\\victory\\logs\\victory-nvidia-play-20261128.log\n" }] });
    });
  } else if (m.cmd === "set") { /* kept in state already */ }
  else if (m.cmd === "prefs") { Object.assign(state.prefs, m); render(); }
  else if (m.cmd === "saves") {
    const sl = (n, title, saved, auto) => ({ container: "SARC" + String(n).padStart(4, "0"), number: n, title, saved, auto: !!auto, bytes: 280000 + n * 3000 });
    const now = [sl(15, "(Autosave) Nervous? Go Fishing", "2026-11-28 20:10", 1), sl(4, "Nervous? Go Fishing", "2026-11-28 16:44"), sl(2, "Unwanted Attention", "2026-11-25 17:48"), sl(1, "Gone Fishing", "2026-11-25 07:40"), sl(0, "Gone Fishing", "2026-11-25 05:31")];
    at(() => onMessage({ type: "saves", live: { exists: true, files: 21, bytes: 1440000, changed: "2026-11-28 20:56", slots: now }, kept: [
      { id: "c", name: "Before restoring Unwanted Attention", note: "Made by the launcher when one slot of another save was restored.", made: "2026-11-28 21:05", bytes: 1440000, files: 21, slots: now },
      { id: "a", name: "Mandy Save", note: "Imported from Mandy Save.zip", made: "2026-11-28 16:02", bytes: 1180000, files: 18, slots: [sl(3, "Highway Robbery", "2026-11-27 23:12"), sl(15, "(Autosave) Highway Robbery", "2026-11-27 23:40", 1)] },
      { id: "b", name: "Before the heist", note: "", made: "2026-11-27 22:15", bytes: 1100000, files: 15, slots: [sl(2, "Unwanted Attention", "2026-11-25 17:48"), sl(1, "Gone Fishing", "2026-11-25 07:40")] } ] }));
  }
  else toast(`(demo) ${m.cmd}`, null);
}

(async () => {
  await loadCatalog();
  render();
  send("init");
})();
