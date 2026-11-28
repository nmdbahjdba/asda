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
function renderQuick() {
  const box = $("#quick");
  box.innerHTML = "";
  for (const [key, label] of QUICK) {
    const it = item(key);
    if (!it || !visible(it)) continue;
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
}

function fmt(n, d = 0) { return n == null || isNaN(n) ? "–" : Number(n).toLocaleString("en-US", { maximumFractionDigits: d, minimumFractionDigits: d }); }
const consoleName = c => c === "series-s" ? "Series S" : "Series X";
const dlssName = d => ({ quality: "DLSS Quality", balanced: "DLSS Balanced", performance: "DLSS Performance", dlaa: "DLAA", off: "no DLSS" }[d] || (d ? "DLSS " + d : "no DLSS"));

function renderHome() {
  renderQuick();
  const play = $("#playBtn"), stop = $("#stopBtn"), pre = $("#preloadBtn");
  const eye = $("#heroEye"), note = $("#heroNote");
  const gameOk = state.prefs.gameFound;
  play.disabled = state.busy || !gameOk || !state.build.release && state.prefs.build !== "diag";
  pre.disabled = play.disabled;
  $("#quickBtn").disabled = play.disabled;
  renderUpdPill();
  stop.hidden = !state.busy;
  eye.classList.toggle("busy", state.busy);
  eye.textContent = state.running ? "GAME RUNNING" : state.busy ? "STARTING…" : "READY TO PLAY";
  $("span", play).textContent = state.running ? "Playing" : state.busy ? "Starting…" : "Play";
  note.textContent = !gameOk ? "Pick game_scarlett_master.exe in Settings › Launcher."
    : !state.build.release ? "victory.exe not found: put it beside the launcher or the game."
    : !state.build.dlss && value("VICTORY_MENU_DLSS") !== "off" ? "No DLSS files: the game starts with its own upscaler." : "";
  $("#heroSub").textContent = `${consoleName(value("VICTORY_MENU_CONSOLE"))} · ${dlssName(value("VICTORY_MENU_DLSS"))} · ` +
    (value("VICTORY_MENU_FRAMEGEN") === "0" ? "no frame generation" : `frame gen ${value("VICTORY_MENU_FRAMEGEN")}×`);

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
  $("#cBuild").textContent = b.release ? "Ready" : "Missing";
  $("#cBuildS").textContent = (b.release ? `victory.exe from ${b.release}` : "victory.exe not found") + (b.dlss ? " · DLSS ok" : " · no DLSS");
  $("#buildPill").textContent = b.release ? `build ${b.release.slice(5, 10)}` : "no build";
  const pc = state.pc;
  if (pc.gpu) {
    $("#cPc").textContent = pc.gpu.replace("NVIDIA GeForce ", "");
    $("#cPcS").textContent = `${pc.vramGb ? pc.vramGb + " GB · " : ""}${(pc.cpu || "").replace(/\s+\d+-Core Processor/i, "")} · ${pc.ramGb} GB RAM`;
  }
  $("#cSound").textContent = pc.audio || "–";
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
  grad.addColorStop(0, "rgba(155,232,54,.35)"); grad.addColorStop(1, "rgba(155,232,54,0)");
  g.beginPath(); fps.forEach((f, i) => i ? g.lineTo(X(i), Y(f)) : g.moveTo(X(i), Y(f)));
  g.lineTo(X(fps.length - 1), h - pad.b); g.lineTo(X(0), h - pad.b); g.closePath(); g.fillStyle = grad; g.fill();
  g.beginPath(); fps.forEach((f, i) => i ? g.lineTo(X(i), Y(f)) : g.moveTo(X(i), Y(f)));
  g.strokeStyle = "#9BE836"; g.lineWidth = 2; g.lineJoin = "round"; g.stroke();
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

  const tg = document.createElement("button"); tg.className = "toggle" + (state.prefs.closeOnPlay ? " on" : "");
  tg.onclick = () => send("prefs", { closeOnPlay: !state.prefs.closeOnPlay });
  row("Minimize on play", "Hides the launcher when the game starts.", tg);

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
    const s = document.createElement("span");
    if (l.kind) s.className = l.kind;
    s.textContent = l.text;
    out.append(s);
  }
  while (out.childNodes.length > 3000) out.firstChild.remove();
  if (atEnd) out.scrollTop = out.scrollHeight;
  if (!$("#v-console").classList.contains("on")) $("#outDot").hidden = false;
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
function renderSaves() {
  const sv = state.saves;
  if (!sv) return;
  const live = sv.live || {};
  $("#liveSave").textContent = live.exists ? "Changed " + (live.changed || "?") : "No save yet";
  $("#liveSaveS").textContent = live.exists ? `${live.files} files · ${sizeText(live.bytes)}` : "Play once and save in the game.";
  const list = $("#saveList");
  list.innerHTML = "";
  if (!sv.kept.length) {
    const e = document.createElement("div");
    e.className = "saveempty";
    e.textContent = "No kept saves yet. Back up the game's save, or import a zip someone shared.";
    list.append(e);
    return;
  }
  for (const k of sv.kept) {
    const row = document.createElement("div");
    row.className = "saveitem";
    row.innerHTML = `<div class="ico"><svg viewBox="0 0 24 24"><path d="M5 3h11l3 3v14a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1z"/><path d="M8 3v5h7V3M8 21v-7h8v7"/></svg></div>
      <div class="body"><div class="nm"></div><div class="meta"></div></div>
      <div class="acts"><button class="ghost sm primary" data-a="load">Load</button><button class="ghost sm" data-a="rename">Rename</button><button class="ghost sm" data-a="export">Export</button><button class="ghost sm danger" data-a="delete">Delete</button></div>`;
    $(".nm", row).textContent = k.name;
    $(".meta", row).textContent = [k.made, sizeText(k.bytes), k.note].filter(Boolean).join(" · ");
    $("[data-a=load]", row).onclick = () => {
      if (state.running || state.busy) { toast("Close the game first: it writes its save while it runs.", "bad"); return; }
      if (confirm(`Load "${k.name}"? The game's current save is kept as a copy first.`)) send("saveLoad", { id: k.id });
    };
    $("[data-a=rename]", row).onclick = () => {
      const nm = $(".nm", row);
      const input = document.createElement("input");
      input.value = k.name; input.maxLength = 60;
      nm.replaceChildren(input); input.focus(); input.select();
      const done = ok => { if (ok && input.value.trim() && input.value.trim() !== k.name) send("saveRename", { id: k.id, name: input.value.trim() }); else nm.textContent = k.name; };
      input.onkeydown = e => { if (e.key === "Enter") done(true); if (e.key === "Escape") done(false); };
      input.onblur = () => done(true);
    };
    $("[data-a=export]", row).onclick = () => send("saveExport", { id: k.id, name: k.name });
    $("[data-a=delete]", row).onclick = () => { if (confirm(`Delete "${k.name}"? It goes to the Recycle Bin.`)) send("saveDelete", { id: k.id }); };
    list.append(row);
  }
}
$("#backupForm").onsubmit = e => {
  e.preventDefault();
  send("saveBackup", { name: $("#backupName").value });
  $("#backupName").value = "";
};
$("#saveImport").onclick = () => send("saveImport");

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
      if (!state.busy) closeAsked = 0;
      $("#stopBtn").textContent = closeAsked && Date.now() - closeAsked > 8000 ? "Force close" : "Close the game";
      renderHome();
      break;
    case "started": toast(m.preload ? (m.quick ? "Quick preload; the game starts right after." : "Full preload; the game starts right after.") : "Starting the game…", "good"); break;
    case "ended": if (m.code && m.code !== 0) toast(`victory.exe exited with code ${m.code}. See the Output tab.`, "bad"); break;
    case "out": appendOut(m.lines || []); break;
    case "toast": toast(m.text, m.kind); break;
    case "saves": state.saves = m; renderSaves(); break;
  }
}

// ---------- wiring ----------
function show(view) {
  $$(".nav").forEach(b => b.classList.toggle("on", b.dataset.view === view));
  $$(".view").forEach(v => v.classList.toggle("on", v.id === "v-" + view));
  if (view === "console") $("#outDot").hidden = true;
  if (view === "saves") send("saves");
  render();
}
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
      onMessage({ type: "out", lines: [{ text: "> victory play \"C:\\...\\game_scarlett_master.exe\"\n", kind: "cmd" }, { text: "Log: %LOCALAPPDATA%\\victory\\logs\\victory-nvidia-play-20261128.log\n" }] });
    });
  } else if (m.cmd === "set") { /* kept in state already */ }
  else if (m.cmd === "prefs") { Object.assign(state.prefs, m); render(); }
  else if (m.cmd === "saves") at(() => onMessage({ type: "saves", live: { exists: true, files: 28, bytes: 1250000, changed: "2026-11-28 16:40" }, kept: [
    { id: "a", name: "Mandy Save", note: "Imported from Mandy Save.zip", made: "2026-11-28 16:02", bytes: 1180000, files: 26 },
    { id: "b", name: "Before the heist", note: "", made: "2026-11-27 22:15", bytes: 1100000, files: 24 } ] }));
  else toast(`(demo) ${m.cmd}`, null);
}

(async () => {
  await loadCatalog();
  render();
  send("init");
})();
