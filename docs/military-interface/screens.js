// Draws the design pictures of the military interface. Not part of the game.
const q = new URLSearchParams(location.search), DE = q.get("lang") === "de";
const L = s => { const [en, de] = s.split("|"); return DE && de !== undefined ? de : en; };
const NUM = n => String(n).replace(/\B(?=(\d{3})+$)/g, DE ? "." : ",");
const el = document.getElementById("screen");

// ---------- marks ----------
const GLYPH = {
  ready: '<circle cx="8" cy="8" r="5.5" fill="var(--ready)"/>',
  active: '<path d="M4 2.5 13 8 4 13.5Z" fill="currentColor"/>',
  waiting: '<circle cx="8" cy="8" r="6" fill="none" stroke="var(--caution)" stroke-width="2"/><path d="M8 4.5V8l2.6 1.8" fill="none" stroke="var(--caution)" stroke-width="2"/>',
  blocked: '<circle cx="8" cy="8" r="6" fill="none" stroke="currentColor" stroke-width="2"/><path d="M4 12 12 4" stroke="currentColor" stroke-width="2"/>',
  failed: '<path d="m3 3 10 10M13 3 3 13" stroke="var(--warning)" stroke-width="3"/>',
  warning: '<rect x="1" y="1" width="14" height="14" fill="var(--warning)"/><path d="M8 3.5v6M8 11v2" stroke="var(--glass)" stroke-width="2.4"/>',
  caution: '<path d="M8 1 15.5 15H.5Z" fill="var(--caution)"/><path d="M8 6v4.5M8 11.7v1.8" stroke="var(--glass)" stroke-width="2"/>',
  advice: '<circle cx="8" cy="8" r="6.5" fill="none" stroke="var(--text)" stroke-width="1.6"/><path d="M8 7v5M8 3.8v1.8" stroke="var(--text)" stroke-width="2"/>'
};
const glyph = (name, size = 16) => `<svg class="glyph" width="${size}" height="${size}" viewBox="0 0 16 16">${GLYPH[name]}</svg>`;

// Map symbols: 48 x 36 field, frame by side, sign inside by kind.
const FRAME = {
  own: "M4 5H44V31H4Z", enemy: "M24 0 43 18 24 36 5 18Z", neutral: "M10 4H38V32H10Z",
  unknown: "M15 10C15 -1 33 -1 33 10 46 10 46 26 33 26 33 37 15 37 15 26 2 26 2 10 15 10Z"
};
const SIGN = {
  infantry: '<path d="M14 10 34 26M34 10 14 26"/>',
  tank: '<rect x="14" y="12" width="20" height="12" rx="6"/>',
  artillery: '<circle cx="24" cy="18" r="4.5" fill="var(--glass)"/>',
  engineer: '<path d="M14 24V13H34V24M24 13V20"/>',
  supply: '<path d="M12 24H36"/><path d="M19 13H29V20H19Z"/>',
  recon: '<path d="M13 26 35 10"/>',
  airdefence: '<path d="M13 26C15 10 33 10 35 26"/>',
  command: '<path d="M17 27V10H33V18H17"/>',
  factory: '<path d="M14 25V15L20 19V15L26 19V11H34V25Z"/>',
  power: '<path d="M26 9 19 19H28L22 27"/>',
  radar: '<path d="M16 12C17 22 24 26 33 25M21 20 31 11"/>'
};
function sym(kind, side, x, y, o = {}) {
  const w = o.size || 36, h = w * .75;
  const dash = o.old ? 'stroke-dasharray="5 3.5"' : "";
  const fill = o.old ? "var(--panel)" : `var(--${side})`, ink = o.old ? `var(--${side})` : "var(--glass)";
  const tag = o.tag ? `<span class="tag">${o.tag}</span>` : "", bar = o.bar !== undefined ? `<i class="str"><b style="width:${o.bar}%"></b></i>` : "";
  const size = o.group ? `<span class="group">${o.group}</span>` : "";
  return `<div class="sym" style="left:${x - w / 2}px;top:${y - h / 2}px;width:${w}px">${size}<svg width="${w}" height="${h}" viewBox="-1 -1 50 38">
    <path d="${FRAME[side]}" fill="${fill}" stroke="var(--glass)" stroke-width="5"/><path d="${FRAME[side]}" fill="${fill}" stroke="${o.old ? `var(--${side})` : "var(--glass)"}" stroke-width="2.2" ${dash}/>
    <g fill="none" stroke="${ink}" stroke-width="2.6">${(SIGN[kind] || "").replace("var(--glass)", ink)}</g></svg>${bar}${tag}</div>`;
}
const inline = (kind, side, size = 32, o = {}) => `<span class="inl" style="width:${size}px;height:${size * .75}px">${sym(kind, side, size / 2, size * .375, { size, ...o })}</span>`;

// ---------- panels ----------
function panel(x, y, w, h, id, title, body, o = {}) {
  const c = 14, page = o.page ? `<span class="page">${o.page}</span>` : "";
  const outline = `M.5 .5H${w - c}L${w - .5} ${c}V${h - .5}H${c}L.5 ${h - c}Z`;
  return `<section class="panel ${o.cls || ""}" style="left:${x}px;top:${y}px;width:${w}px;height:${h}px">
    <svg class="frame" width="${w}" height="${h}"><path d="${outline}" fill="var(--panel)" fill-opacity="${o.opacity || .93}" stroke="var(--line)"/>
    <path d="M.5 22V.5H22M${w - 22} ${h - .5}H${w - .5}V${h - 22}" fill="none" stroke="var(--edge)" stroke-width="2"/></svg>
    ${title ? `<header><em>${id}</em><h2>${title}</h2>${page}</header>` : ""}<div class="body">${body}</div></section>`;
}
const key = (label, hot = "", state = "", o = {}) => `<div class="key ${state} ${o.side || "left"}" style="${o.style || ""}"><i class="tick"></i>${state && state !== "ready" ? glyph(state, 14) : ""}<span>${label}</span>${hot ? `<kbd>${hot}</kbd>` : ""}</div>`;
const read = (label, value, unit = "", o = {}) => `<div class="read ${o.cls || ""}"><label>${label}</label><div><b>${value}</b><small>${unit}</small>${o.after || ""}</div></div>`;
function gauge(value, o = {}) {
  const ticks = Array.from({ length: 11 }, (_, i) => `<path d="M${i * 10} ${i % 5 ? 8 : 5}V11" stroke="var(--edge)" vector-effect="non-scaling-stroke"/>`).join("");
  const limit = o.limit ? `<path d="M${o.limit} 0V11" stroke="var(--caution)" stroke-width="2" vector-effect="non-scaling-stroke"/>` : "";
  return `<svg class="gauge" viewBox="0 0 100 12" preserveAspectRatio="none"><rect width="${value}" height="6" fill="var(--${o.color || "text"})"/><rect width="100" height="6" fill="none" stroke="var(--edge)" vector-effect="non-scaling-stroke"/>${ticks}${limit}</svg>`;
}
const trend = d => `<svg class="trend" width="12" height="12" viewBox="0 0 12 12"><path d="${{ up: "M6 1 11 10H1Z", down: "M6 11 1 2H11Z", flat: "M1 5H11V7H1Z" }[d]}" fill="var(--textSecondary)"/></svg>`;

// ---------- map sheet ----------
// One invented landscape for all pictures: ridge, river with two bridges, towns, forests, roads.
const noise = (() => {
  const v = (x, y) => { const s = Math.sin(x * 127.1 + y * 311.7) * 43758.5453; return s - Math.floor(s); };
  const s = t => t * t * (3 - 2 * t);
  return (x, y) => { const i = Math.floor(x), j = Math.floor(y), u = s(x - i), w = s(y - j);
    return (v(i, j) * (1 - u) + v(i + 1, j) * u) * (1 - w) + (v(i, j + 1) * (1 - u) + v(i + 1, j + 1) * u) * w; };
})();
const height = (x, y) => {
  const river = Math.abs(x - riverX(y));
  return (.55 * noise(x * 4 + 3, y * 4 + 9) + .3 * noise(x * 9, y * 9) + .1 * noise(x * 19, y * 19)) * Math.min(1, .25 + river * 3.2) + .25 * Math.exp(-(((x - .28) / .09) ** 2) - ((y - .42) / .3) ** 2);
};
const riverX = y => .54 + .07 * Math.sin(y * 5.2 + .4) + .02 * Math.sin(y * 13);
const ROADS = [[[0, .74], [.2, .7], [.38, .73], [.545, .74], [.75, .72], [1, .78]], [[0, .22], [.2, .2], [.4, .25], [.6, .24], [.8, .3], [1, .27]],
  [[.2, .2], [.14, .45], [.2, .7], [.24, 1]], [[.8, .3], [.86, .5], [.75, .72], [.78, 1]], [[.4, .25], [.42, .5], [.38, .73]]];
const TOWNS = [[.4, .25, .055], [.75, .72, .07], [.2, .7, .045], [.82, .3, .04], [.41, .52, .03]];
function mapSheet(canvas, o = {}) {
  const W = canvas.width, H = canvas.height, c = canvas.getContext("2d"), k = o.k || 1;
  const N = 200, M = Math.round(N * H / W), f = [];
  for (let j = 0; j <= M; j++) for (let i = 0; i <= N; i++) f.push(height(i / N, j / M));
  const img = c.createImageData(W, H);
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) {
    const u = x / W * N, v = y / H * M, i = Math.min(N - 1, u | 0), j = Math.min(M - 1, v | 0), a = u - i, b = v - j, at = (p, r) => f[r * (N + 1) + p];
    const h = (at(i, j) * (1 - a) + at(i + 1, j) * a) * (1 - b) + (at(i, j + 1) * (1 - a) + at(i + 1, j + 1) * a) * b;
    const slope = (at(i + 1, j) - at(i, j) + at(i, j + 1) - at(i, j)) * 9, s = Math.max(.6, Math.min(1.5, 1 - slope)) * (.75 + h * .7);
    const wood = noise(x / W * 11 + 40, y / H * 11 + 7) > .66, p = (y * W + x) * 4;
    img.data[p] = (wood ? 24 : 38) * s; img.data[p + 1] = (wood ? 42 : 48) * s; img.data[p + 2] = (wood ? 34 : 46) * s; img.data[p + 3] = 255;
  }
  c.putImageData(img, 0, 0);
  for (let level = 1; level < 16; level++) {                         // contour lines by marching squares
    const z = level * .055; c.beginPath(); c.strokeStyle = level % 5 ? "rgba(150,165,150,.22)" : "rgba(170,185,165,.45)"; c.lineWidth = k;
    for (let j = 0; j < M; j++) for (let i = 0; i < N; i++) {
      const p = [f[j * (N + 1) + i], f[j * (N + 1) + i + 1], f[(j + 1) * (N + 1) + i + 1], f[(j + 1) * (N + 1) + i]], cut = [];
      [[0, 1, i, j, 1, 0], [1, 2, i + 1, j, 0, 1], [3, 2, i, j + 1, 1, 0], [0, 3, i, j, 0, 1]].forEach(([a, b, x, y, dx, dy]) => {
        if ((p[a] < z) !== (p[b] < z)) { const t = (z - p[a]) / (p[b] - p[a]); cut.push([(x + dx * t) / N * W, (y + dy * t) / M * H]); } });
      for (let n = 0; n + 1 < cut.length; n += 2) { c.moveTo(...cut[n]); c.lineTo(...cut[n + 1]); }
    }
    c.stroke();
  }
  const line = (pts, width, style) => { c.beginPath(); c.lineJoin = "round"; pts.forEach(([x, y], n) => c[n ? "lineTo" : "moveTo"](x * W, y * H)); c.lineWidth = width * k; c.strokeStyle = style; c.stroke(); };
  line(Array.from({ length: 60 }, (_, i) => [riverX(i / 59), i / 59]), o.river || 20, "#27495C");
  ROADS.forEach(r => { line(r, 5, "#0A0E10"); line(r, 2.6, "#B4B9AE"); });
  TOWNS.forEach(([x, y, r], t) => { for (let n = 0; n < 60; n++) { const a = noise(n * 3.1, t * 7.7) * 6.28, d = Math.sqrt(noise(n * 5.3, t * 3.3)) * r, s = (.004 + .006 * noise(n, t)) * W;
    c.fillStyle = "#7D8580"; c.fillRect((x + Math.cos(a) * d) * W, (y + Math.sin(a) * d) * H, s, s * .8); } });
}
const LETTERS = "ABCDEFGHJKLM";
function grid(w, h, cols, rows, o = {}) {
  let s = "";
  for (let i = 1; i < cols; i++) s += `<path d="M${i * w / cols} 0V${h}"/>`;
  for (let j = 1; j < rows; j++) s += `<path d="M0 ${j * h / rows}H${w}"/>`;
  let t = "";
  if (!o.bare) { for (let i = 0; i < cols; i++) t += `<text x="${(i + .5) * w / cols}" y="16">${LETTERS[i]}</text>`; for (let j = 0; j < rows; j++) t += `<text x="10" y="${(j + .5) * h / rows + 5}">${j + 1}</text>`; }
  return `<svg class="grid" width="${w}" height="${h}"><g stroke="var(--edge)" stroke-opacity=".38">${s}</g><g>${t}</g></svg>`;
}
const map = (w, h, extra, o = {}) => `<div class="map" style="width:${w}px;height:${h}px"><canvas data-k="${o.k || 1}" data-river="${o.river || 20}" width="${w * 2}" height="${h * 2}"></canvas>${grid(w, h, o.cols || 8, o.rows || 8, o)}${extra}</div>`;
const front = (w, h) => { const p = [[.47, 0], [.5, .14], [.46, .3], [.52, .46], [.6, .55], [.57, .7], [.63, .86], [.6, 1]].map(([x, y]) => [x * w, y * h]);
  let teeth = ""; for (let i = 0; i + 1 < p.length; i++) for (let t = .15; t < 1; t += .3) { const [a, b] = [p[i], p[i + 1]], x = a[0] + (b[0] - a[0]) * t, y = a[1] + (b[1] - a[1]) * t; teeth += `M${x - 5} ${y - 5}L${x + 7} ${y}L${x - 5} ${y + 5}Z`; }
  return `<svg class="over" width="${w}" height="${h}"><path d="M${p.join("L")}" fill="none" stroke="var(--glass)" stroke-width="6"/><path d="M${p.join("L")}" fill="none" stroke="var(--enemy)" stroke-width="2.5"/><path d="${teeth}" fill="var(--enemy)"/></svg>`; };

// ---------- shared HUD ----------
const strip = () => {
  const r = [["Iron ore|Eisenerz", 17840, "up"], ["Volatiles|Gase", 900, "flat"], ["Silicates|Silikate", 450, "down"], ["Steel|Stahl", 12, "down", "caution"], ["Fuel|Treibstoff", 896, "up"], ["Electronics|Elektronik", 320, "flat"], ["Ammunition|Munition", 399, "up"]];
  const cells = r.map(([n, v, t, s]) => `<div class="cell ${s || ""}"><label>${s ? glyph(s, 14) : ""}${L(n)}</label><div><b>${NUM(v)}</b>${trend(t)}</div></div>`).join("");
  return `<div class="strip hud"><div class="cell brand"><label>${L("Operation time|Einsatzzeit")}</label><div><b>00:42:17</b></div></div>${cells}
    <div class="cell wide"><label>${L("Energy|Energie")}</label><div><b>300 / 500</b><small>kW</small>${gauge(60, { limit: 90 })}</div></div>
    <div class="cell wide"><label>${L("Goal: enemy command core|Ziel: feindliche Zentrale")}</label><div><b>62</b><small>%</small>${gauge(62, { color: "enemy" })}</div></div></div>`;
};
const alerts = rows => panel(1524, 64, 380, 32 + rows.length * 44 + 8, "WCA", L("Warnings|Meldungen"), rows.map(([level, text, sub]) => `<div class="alert ${level}">${glyph(level, 20)}<div><b>${L(text)}</b><small>${L(sub)}</small></div><kbd>${level === "warning" ? "F9" : ""}</kbd></div>`).join(""), { cls: "hud", page: `${rows.length}` });
const ALERTS = [["warning", "Tank group without ammunition|Panzergruppe ohne Munition", "Grid D5, 3 tanks|Feld D5, 3 Panzer"], ["caution", "Vehicle factory: steel missing|Fahrzeugfabrik: Stahl fehlt", "Grid B6, 12 of 210 t|Feld B6, 12 von 210 t"], ["advice", "Storage depot finished|Lager fertiggestellt", "Grid B7|Feld B7"]];
const minimap = () => { const w = 256, S = [["command", "own", .16, .8], ["factory", "own", .2, .68], ["tank", "own", .48, .56], ["infantry", "own", .42, .44], ["supply", "own", .33, .72], ["tank", "enemy", .7, .5], ["artillery", "enemy", .84, .33, { old: 1 }], ["", "unknown", .62, .2]];
  return panel(1624, 736, 280, 328, "MAP", L("Situation|Lage"), `<div class="mm">${map(w, w, front(w, w) + S.map(([k, s, x, y, o]) => sym(k, s, x * w, y * w, { size: 26, ...o })).join("") + `<svg class="over" width="${w}" height="${w}"><path d="M91 130H173L189 183H76Z" fill="none" stroke="var(--text)" stroke-width="1.6"/></svg>`, { river: 26, k: 1.6 })}</div>`, { cls: "hud", page: "F11" }); };
const rail = active => `<div class="rail hud">${[["Production|Produktion", "F1"], ["Supply|Nachschub", "F2"], ["Facilities|Anlagen", "F3"], ["Reports|Berichte", "F4"]].map(([n, k], i) => key(L(n), k, i === active ? "active" : "", { side: "left" })).join("")}</div>`;
const groups = () => `<div class="groups hud">${[["1", "tank", 82, 6], ["2", "infantry", 95, 8], ["3", "artillery", 100, 3], ["4", "supply", 64, 5]].map(([n, k, b, c]) => `<div class="grp"><kbd>${n}</kbd>${inline(k, "own", 34)}<div><b>${c}</b>${gauge(b, { color: b < 70 ? "caution" : "text" })}</div></div>`).join("")}</div>`;
const field = extra => `<img class="shot" src="${q.get("shot") || ""}">${extra}`;
const bracket = (x, y, w, h, color, label = "") => `<svg class="over" style="left:${x}px;top:${y}px" width="${w}" height="${h}"><g fill="none" stroke-width="5" stroke="var(--glass)"><path d="${corner(w, h)}"/></g><path fill="none" stroke-width="2.4" stroke="var(--${color})" d="${corner(w, h)}"/></svg>${label ? `<div class="mark" style="left:${x + w + 8}px;top:${y}px">${label}</div>` : ""}`;
const corner = (w, h, k = 16) => `M3 ${k}V3H${k}M${w - k} 3H${w - 3}V${k}M${w - 3} ${h - k}V${h - 3}H${w - k}M${k} ${h - 3}H3V${h - k}`;

function tankDrawing() {
  const side = (d, w, v, x, y) => `<path d="${d}" stroke="var(--text)" stroke-width="${w}" fill="none"/><text x="${x}" y="${y}">${v}</text>`;
  return `<svg width="230" height="178" viewBox="0 14 230 152" class="veh"><g fill="var(--raised)" stroke="var(--edge)" stroke-width="1.5"><path d="M50 48H172V62H50ZM50 118H172V132H50Z"/><path d="M46 62H166L180 74V106L166 118H46Z"/><path d="M62 70V110M70 70V110M78 70V110" fill="none"/>
    <g transform="rotate(-24 108 90)" stroke="var(--text)"><path d="M84 72H122L136 82V98L122 108H84L78 98V82Z"/><path d="M136 87H204V93H136Z"/><circle cx="100" cy="82" r="6"/></g></g>
    ${side("M188 66V114", 9, 90, 200, 96)}${side("M52 40H168", 5, 55, 100, 32)}${side("M52 140H168", 5, 55, 100, 160)}${side("M38 66V114", 2.5, 30, 6, 96)}</svg>`;
}
const soldiers = "";
const crew = (id, kind, name, order, state, body, keys) => panel(570, 886, 880, 178, id, `${inline(kind, "own", 30)}${name}`, `<div class="crew">${body}</div><div class="row keys">${keys}</div>`, { cls: "hud", page: `${glyph(state[0], 14)} ${L(state[1])} · ${L(order)}` });

// ---------- screens ----------
const VIEW = {
  battlefield: () => field(strip() + alerts(ALERTS) + rail(-1) + groups() + minimap()),
  vehicle: () => field(sym("tank", "own", 960, 330, { size: 44, bar: 74, tag: "2" }) + bracket(880, 365, 170, 130, "own") + strip() + alerts(ALERTS.slice(1)) + rail(-1) + groups() + minimap() +
    crew("VEH", "tank", L("Main battle tank|Kampfpanzer"), "Attack-move to E5|Angriff nach E5", ["waiting", "Loading 2.4 s|Lädt 2,4 s"],
      `<div class="dia">${tankDrawing()}</div>
       <div class="cols">${read(L("Gun, reaches 240 m|Kanone, reicht 240 m"), "120", "mm")}${read(L("Rounds|Schuss"), "18 / 40", "", { after: gauge(45, { limit: 25 }) })}${read(L("Hull|Zustand"), "74", "%", { after: gauge(74, { limit: 30 }) })}
       ${read(L("Cover|Deckung"), L("Hull down|Teilgedeckt"))}${read(L("Fuel|Treibstoff"), "108", "l", { after: gauge(60, { limit: 20 }) })}${read(L("Experience|Erfahrung"), L("Veteran|Veteran"))}</div>`,
      [["Move|Bewegen", "M"], ["Attack|Angriff", "A", "active"], ["Hold|Halten", "H"], ["Smoke|Nebel", "N"], ["Resupply|Versorgen", "Y"], ["Repair|Reparatur", "R", "blocked"]].map(([n, k, s]) => key(L(n), k, s, { side: "bottom" })).join(""))),
  building: () => field(bracket(780, 300, 330, 250, "own") + strip() + alerts(ALERTS.slice(1)) + rail(0) + groups() + minimap() +
    crew("FAC", "factory", L("Vehicle factory|Fahrzeugfabrik"), "Grid B6|Feld B6", ["waiting", "Waiting for steel|Wartet auf Stahl"],
      `<div class="queue">${[["tank", "Main battle tank|Kampfpanzer", 38, "waiting", "Steel 12 / 210 t|Stahl 12 / 210 t"], ["recon", "Scout vehicle|Spähwagen", 0, "ready", "Next|Danach"]].map(([k, n, p, s, r]) => `<div class="job">${inline(k, "own", 34)}<div><b>${L(n)}</b>${gauge(p)}</div><span>${glyph(s, 14)} ${L(r)}</span></div>`).join("")}</div>
       <div class="cols two">${read(L("Energy|Energie"), "120 / 120", "kW", { after: gauge(100) })}${read(L("Steel|Stahl"), "12 / 200", "t", { after: gauge(6, { limit: 25, color: "caution" }) })}${read(L("Damage|Schaden"), "0", "%")}${read(L("Output today|Gebaut"), "14", L("vehicles|Fahrzeuge"))}</div>`,
      [["Order|Bestellen", "U"], ["Priority|Vorrang", "P", "active"], ["Rally point|Sammelpunkt", "T"], ["Pause|Pause", "O"], ["Repair|Reparatur", "R"], ["Demolish|Abreißen", "Del|Entf"]].map(([n, k, s]) => key(L(n), L(k), s, { side: "bottom" })).join(""))),
  sight: () => {
    const poly = "1010,640 760,520 800,330 930,250 1010,225 1120,215 1250,250 1330,330 1370,450 1240,540";
    return field(`<svg class="over" width="1920" height="1080"><path d="M${poly.split(" ").join("L")}Z" fill="var(--own)" fill-opacity=".13" stroke="var(--own)" stroke-width="2"/><path d="M1010 640 1120 215 1250 250Z" fill="var(--glass)" fill-opacity=".5" stroke="var(--text)" stroke-dasharray="4 5"/><path d="M1010 640 1262 392" stroke="var(--glass)" stroke-width="6"/><path d="M1010 640 1262 392" stroke="var(--text)" stroke-width="2.4" stroke-dasharray="12 6"/></svg>`
      + sym("tank", "own", 1010, 652, { size: 44, bar: 74 }) + sym("tank", "enemy", 1290, 345, { size: 44 }) + sym("infantry", "enemy", 1160, 262, { size: 40, old: 1, tag: L("2 min ago|vor 2 min") }) + bracket(1235, 365, 110, 80, "enemy")
      + `<div class="aim" style="left:1360px;top:360px"><b>${L("Main battle tank|Kampfpanzer")}</b><table><tr><td>${L("Distance|Entfernung")}</td><th>0212 m</th></tr><tr><td>${L("Line of fire|Schusslinie")}</td><th>${glyph("ready", 14)} ${L("Clear|Frei")}</th></tr><tr><td>${L("Hits|Trifft")}</td><th>${L("Side 55 mm|Seite 55 mm")}</th></tr><tr><td>${L("Effect|Wirkung")}</td><th class="pips"><i></i><i></i><i class="off"></i> ${L("Strong|Stark")}</th></tr></table></div>`
      + `<div class="mark" style="left:1090px;top:300px">${L("No sight|Keine Sicht")}</div>` + strip() + alerts(ALERTS.slice(1)) + rail(-1) + groups() + minimap()
      + panel(520, 980, 1000, 84, "SGT", L("Sight and fire|Sicht und Feuer"), `<div class="row keys">${[["Sight area|Sichtfeld", "V", "active"], ["Range rings|Reichweite", "G"], ["Fire|Feuern", "LMB|LMT"], ["Area fire|Flächenfeuer", "F"], ["Next target|Nächstes Ziel", "Tab"], ["Cancel|Abbrechen", "Esc"]].map(([n, k, s]) => key(L(n), L(k), s, { side: "bottom" })).join("")}</div>`, { cls: "hud", page: L("Grid D5, height 118 m|Feld D5, Höhe 118 m") }));
  },
  map: () => {
    const w = 1240, h = 880, S = [["command", "own", .12, .8], ["factory", "own", .17, .67], ["power", "own", .1, .62], ["supply", "own", .3, .725], ["tank", "own", .475, .6, { group: "•••", tag: "6" }], ["infantry", "own", .42, .4, { group: "••", tag: "8" }], ["artillery", "own", .33, .5, { tag: "3" }], ["recon", "own", .5, .22], ["engineer", "own", .5, .76],
      ["tank", "enemy", .69, .47, { group: "••", tag: "4" }], ["infantry", "enemy", .64, .28], ["artillery", "enemy", .83, .36, { old: 1, tag: L("4 min ago|vor 4 min") }], ["command", "enemy", .9, .18, { old: 1 }], ["", "unknown", .74, .84], ["", "neutral", .81, .6]];
    const orders = `<svg class="over" width="${w}" height="${h}"><g fill="none" stroke="var(--glass)" stroke-width="8"><path id="a" d="M600 505C660 470 700 440 800 428"/><path d="M212 590C280 640 330 640 372 638"/></g><path d="M600 505C660 470 700 440 800 428" fill="none" stroke="var(--own)" stroke-width="4"/><path d="M798 412 830 424 802 446Z" fill="var(--own)"/><path d="M212 590C280 640 330 640 372 638" fill="none" stroke="var(--own)" stroke-width="3" stroke-dasharray="10 6"/>
      <ellipse cx="1000" cy="250" rx="70" ry="46" fill="var(--enemy)" fill-opacity=".12" stroke="var(--enemy)" stroke-width="2" stroke-dasharray="3 5"/></svg><div class="mark" style="left:640px;top:432px">${L("Attack, 03:20|Angriff, 03:20")}</div><div class="mark" style="left:250px;top:655px">${L("Supply, 01:45|Nachschub, 01:45")}</div>`;
    const layers = [["Units|Kräfte", "1", "active"], ["Supply|Nachschub", "2", "active"], ["Energy|Energie", "3"], ["Sight|Sicht", "4"], ["Movement|Gelände", "5"], ["Front|Front", "6", "active"], ["Fire areas|Feuerzonen", "7", "active"], ["Mines|Minen", "8", "blocked"], ["Objectives|Ziele", "9"]];
    const rep = [["enemy", "tank", "Contact in F4: 4 tanks|Feind in F4: 4 Panzer", "00:12", ""], ["enemy", "infantry", "Contact in F3: squad|Feind in F3: Trupp", "00:48", ""], ["unknown", "", "Movement in F7|Bewegung in F7", "01:30", ""], ["enemy", "artillery", "Artillery last seen in G3|Artillerie zuletzt in G3", "04:05", 1], ["enemy", "command", "Command core reported in H2|Zentrale gemeldet in H2", "11:40", 1]];
    return strip() + `<div class="full"></div>` + panel(16, 80, 220, 984, "LAY", L("Layers|Ebenen"), `<div class="col">${layers.map(([n, k, s]) => key(L(n), k, s)).join("")}</div><div class="legend"><label>${L("Symbols|Zeichen")}</label>${[["own", "Own|Eigene"], ["enemy", "Enemy|Feind"], ["neutral", "Neutral|Neutral"], ["unknown", "Unknown|Unbekannt"]].map(([s, n]) => `<div>${inline("", s, 32)} ${L(n)}</div>`).join("")}<div>${inline("tank", "enemy", 32, { old: 1 })} ${L("Old report|Alte Meldung")}</div></div>`)
      + panel(248, 80, w + 24, 984, "SIT", L("Situation map|Lagekarte"), `<div class="pad">${map(w, h, front(w, h) + orders + S.map(([k, s, x, y, o]) => sym(k, s, x * w, y * h, { size: 40, ...o })).join(""), { k: 2, river: 26 })}</div><div class="row foot"><span>${L("Grid 384 m|Raster 384 m")}</span><span>${L("Contour 10 m|Höhenlinien 10 m")}</span><span>${L("Pointer E5, height 118 m|Zeiger E5, Höhe 118 m")}</span></div>`, { page: L("Central Divide|Central Divide") })
      + panel(1524, 80, 380, 984, "REP", L("Reports|Berichte"), `<div class="reports">${rep.map(([s, k, t, a, o]) => `<div class="${o ? "old" : ""}">${inline(k, s, 34, { old: o })}<b>${L(t)}</b><small>${L("Age|Alter")} ${a}</small></div>`).join("")}</div><div class="balance"><label>${L("Balance of forces|Kräfteverhältnis")}</label>${[["Tanks|Panzer", 6, 4], ["Infantry|Infanterie", 8, 5], ["Artillery|Artillerie", 3, 2]].map(([n, a, b]) => `<div><span>${L(n)}</span><b>${String(a).padStart(2, "0")}</b><i><u style="flex:${a}"></u><s style="flex:${b}"></s></i><b>${String(b).padStart(2, "0")}</b></div>`).join("")}<small>${L("Enemy numbers count known units only.|Beim Feind zählen nur bekannte Einheiten.")}</small></div><div class="col end">${key(L("Jump to report|Zur Meldung"), "Enter")}${key(L("Close map|Karte schließen"), "F10")}</div>`, { page: "5" });
  },
  menu: () => field(`<div class="shade"></div><div class="brandmark"><img src="${q.get("brand") || ""}"><strong>FORGELINE</strong><p>BUILD. SUPPLY. CONQUER.</p></div>`
    + panel(96, 300, 520, 560, "CMD", L("Command|Kommando"), `<div class="col big">${[["Continue|Fortsetzen", ""], ["New game|Neues Spiel", "Enter", "active"], ["Load game|Spiel laden", ""], ["Controls|Steuerung", ""], ["Settings|Einstellungen", ""], ["Credits|Mitwirkende", ""], ["Exit|Beenden", ""]].map(([n, k, s]) => key(L(n), k, s)).join("")}</div>`)
    + panel(1344, 660, 480, 200, "LST", L("Last operation|Letzter Einsatz"), `<div class="last">${map(130, 130, "", { bare: 1, cols: 4, rows: 4, river: 34, k: 2 })}<div>${read(L("Place|Ort"), "Central Divide")}${read(L("Time|Zeit"), "00:42:17")}${read(L("Situation|Lage"), L("Advancing|Im Vormarsch"))}</div></div>`)
    + `<div class="base"><span>${L("Up/Down select, Enter open|Auf/Ab wählen, Enter öffnen")}</span><span>FORGELINE 0.1</span></div>`),
  newgame: () => {
    const w = 700, rows = (id, title, list, y, h) => panel(48, y, 640, h, id, title, `<div class="form">${list.map(([n, v, s]) => `<div class="${s || ""}"><label>${L(n)}</label><b>${L(v)}</b>${s === "fixed" ? "" : "<kbd>−</kbd><kbd>+</kbd>"}</div>`).join("")}</div>`);
    return `<div class="full"></div><div class="order"><em>OPO</em><h1>${L("Operation order|Einsatzbefehl")}</h1></div>`
      + rows("1", L("Place|Ort"), [["Map|Karte", "Central Divide", "focus"], ["Seed|Kennzahl", "17"], ["Climate|Klima", "Temperate|Gemäßigt"], ["Time of day|Tageszeit", "Clear day|Klarer Tag"]], 104, 250)
      + rows("2", L("Forces|Kräfte"), [["Own side|Eigene Seite", "Directorate|Direktorat", "fixed"], ["Opponent|Gegner", "Regular|Regulär"], ["Commander|Befehlshaber", "Balanced|Ausgewogen"]], 366, 202)
      + rows("3", L("Goal|Ziel"), [["Match type|Spielart", "Destroy the command core|Zentrale zerstören"], ["Time limit|Zeitlimit", "None|Keines"]], 580, 154)
      + panel(48, 746, 640, 218, "4", L("Conditions|Bedingungen"), `<ul>${["Two bridges cross the river. Without them supply stops.|Zwei Brücken queren den Fluss. Ohne sie stockt der Nachschub.", "The ridge in the west gives sight over the crossings.|Vom Höhenzug im Westen sind die Übergänge einsehbar.", "Steel is scarce. The second deposit lies in E3.|Stahl ist knapp. Das zweite Vorkommen liegt in E3."].map(t => `<li>${L(t)}</li>`).join("")}</ul>`)
      + panel(704, 104, 748, 860, "MAP", L("Map sheet|Kartenblatt"), `<div class="pad">${map(w, w, [["command", "own", .12, .8], ["command", "enemy", .9, .18], ["", "neutral", .75, .72], ["", "neutral", .4, .25]].map(([k, s, x, y]) => sym(k, s, x * w, y * w, { size: 40 })).join(""), { k: 2, river: 26 })}</div><div class="row foot"><span>${DE ? "3,07 × 3,07 km" : "3.07 × 3.07 km"}</span><span>${L("Contour 10 m|Höhenlinien 10 m")}</span><span>${L("Grid 384 m|Raster 384 m")}</span></div>`)
      + panel(1468, 104, 404, 860, "SIT", L("Situation|Lage"), `<p>${L("Two industrial areas face each other across a river. Whoever holds both bridges controls the supply of the other side.|Zwei Industriegebiete liegen sich an einem Fluss gegenüber. Wer beide Brücken hält, beherrscht den Nachschub der anderen Seite.")}</p><div class="cols one">${read(L("Size|Größe"), DE ? "3,07" : "3.07", "km")}${read(L("Crossings|Übergänge"), "2")}${read(L("Towns|Orte"), "5")}${read(L("Expected time|Erwartete Dauer"), "45–60", "min")}</div><div class="check"><label>${L("Check|Prüfung")}</label>${[["ready", "Map ready|Karte bereit"], ["ready", "Sides balanced|Seiten ausgeglichen"], ["advice", "First start takes longer|Erster Start dauert länger"]].map(([g, t]) => `<div>${glyph(g)} ${L(t)}</div>`).join("")}</div>`)
      + `<div class="base two">${key(L("Back|Zurück"), "Esc")}${key(L("Start operation|Einsatz beginnen"), "Enter", "active", { side: "right" })}</div>`;
  },
  debrief: () => {
    const plot = (() => { const w = 780, h = 250, a = [8, 12, 15, 22, 21, 30, 28, 36, 45, 58, 66, 78], b = [8, 13, 18, 24, 29, 31, 34, 30, 27, 22, 14, 4], pts = s => s.map((v, i) => [i * w / 11, h - v / 80 * h]).join("L");
      return `<svg width="${w + 50}" height="${h + 34}" viewBox="-36 -8 ${w + 50} ${h + 34}" class="plot">${[0, 20, 40, 60, 80].map(v => `<path d="M0 ${h - v / 80 * h}H${w}" stroke="var(--line)"/><text x="-10" y="${h - v / 80 * h + 5}" text-anchor="end">${v}</text>`).join("")}${[0, 15, 30, 45, 60].map((m, i) => `<text x="${i * w / 4}" y="${h + 22}" text-anchor="middle">${m}</text>`).join("")}<path d="M${pts(a)}" fill="none" stroke="var(--own)" stroke-width="3"/><path d="M${pts(b)}" fill="none" stroke="var(--enemy)" stroke-width="3" stroke-dasharray="9 5"/>${[[6, 1], [9, 2]].map(([i, n]) => `<g transform="translate(${i * w / 11} ${h - a[i] / 80 * h})"><circle r="11" fill="var(--text)"/><text y="5" text-anchor="middle" class="inv">${n}</text></g>`).join("")}</svg>`; })();
    const loss = [["tank", "Tanks|Panzer", 9, 17], ["infantry", "Infantry|Infanterie", 14, 21], ["artillery", "Artillery|Artillerie", 1, 5], ["supply", "Trucks|Lastwagen", 6, 11], ["factory", "Buildings|Gebäude", 3, 12]];
    return `<div class="full"></div><div class="order"><em>AAR</em><h1>${L("After-action report|Einsatzbericht")}</h1><span class="result">${glyph("ready", 20)} ${L("Goal reached in 01:02:44|Ziel erreicht in 01:02:44")}</span></div>`
      + panel(48, 104, 620, 660, "MAP", L("Course|Verlauf"), `<div class="pad">${map(572, 572, front(572, 572) + `<svg class="over" width="572" height="572"><path d="M80 450C180 420 230 420 300 420S420 260 500 120" fill="none" stroke="var(--glass)" stroke-width="8"/><path d="M80 450C180 420 230 420 300 420S420 260 500 120" fill="none" stroke="var(--own)" stroke-width="4"/>${[[300, 420, 1], [424, 260, 2], [500, 120, 3]].map(([x, y, n]) => `<g transform="translate(${x} ${y})"><circle r="13" fill="var(--text)" stroke="var(--glass)" stroke-width="3"/><text y="5" text-anchor="middle" class="inv">${n}</text></g>`).join("")}</svg>` + sym("command", "own", 72, 458, { size: 38 }) + sym("command", "enemy", 515, 96, { size: 38 }), { k: 2, river: 26 })}</div>`)
      + panel(684, 104, 868, 356, "STR", L("Combat strength over time|Kampfkraft im Verlauf"), `<div class="legend row"><span><i style="border-top:3px solid var(--own)"></i>${L("Own|Eigene")}</span><span><i style="border-top:3px dashed var(--enemy)"></i>${L("Enemy|Feind")}</span><span class="axis">${L("Minutes|Minuten")}</span></div>${plot}`)
      + panel(684, 476, 868, 288, "LOS", L("Losses|Verluste"), `<table class="tab"><tr><th></th><th>${L("Own|Eigene")}</th><th></th><th>${L("Enemy|Feind")}</th></tr>${loss.map(([k, n, a, b]) => `<tr><td>${inline(k, "own", 30)} ${L(n)}</td><td class="n">${String(a).padStart(2, "0")}</td><td class="bar"><i><u style="width:${a * 4}%"></u></i><i><s style="width:${b * 4}%"></s></i></td><td class="n">${b.toString().padStart(2, "0")}</td></tr>`).join("")}</table>`)
      + panel(1568, 104, 304, 660, "ECO", L("Economy|Wirtschaft"), `<div class="cols one">${read(L("Steel produced|Stahl erzeugt"), NUM(18420), "t")}${read(L("Vehicles built|Fahrzeuge gebaut"), "47")}${read(L("Squads trained|Trupps ausgebildet"), "32")}${read(L("Supply delivered|Nachschub geliefert"), "91", "%", { after: gauge(91, { limit: 60 }) })}${read(L("Energy shortage|Energiemangel"), "6:10", "min")}${read(L("Idle factories|Fabriken ohne Arbeit"), "12", "%", { after: gauge(12) })}</div>`)
      + panel(48, 780, 1824, 184, "WHY", L("Why this result|Warum dieses Ergebnis"), `<div class="why">${[["1", "The south bridge fell at 00:34. After that the enemy received 40 % less ammunition.|Die Südbrücke fiel um 00:34. Danach bekam der Feind 40 % weniger Munition."], ["2", "Artillery with sight from the ridge destroyed five enemy tanks before the attack.|Artillerie mit Sicht vom Höhenzug zerstörte vor dem Angriff fünf feindliche Panzer."], ["3", "Your steel ran out twice. A third smelter would have saved about eight minutes.|Der Stahl ging zweimal aus. Eine dritte Schmelze hätte etwa acht Minuten gespart."]].map(([n, t]) => `<div><em>${n}</em><p>${L(t)}</p></div>`).join("")}</div>`)
      + `<div class="base two">${key(L("Main menu|Hauptmenü"), "Esc")}${key(L("Save replay|Wiederholung sichern"), "S")}${key(L("Play again|Noch einmal"), "Enter", "active", { side: "right" })}</div>`;
  }
};
fetch("tokens.json").then(r => r.json()).then(async tokens => {
  for (const [name, value] of Object.entries(tokens.colors)) document.documentElement.style.setProperty("--" + name, value);
  document.documentElement.lang = DE ? "de" : "en";
  el.innerHTML = VIEW[q.get("screen")]();
  document.querySelectorAll("canvas").forEach(c => mapSheet(c, { k: +c.dataset.k, river: +c.dataset.river / +c.dataset.k * 1.2 }));
  await document.fonts.ready;
  document.body.dataset.ready = "1";
});
