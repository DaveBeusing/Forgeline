// Renders the design pictures: node render.js <font directory> <output directory> <battlefield picture> [screens]
// Needs Playwright with Chromium and the four B612 files named in fonts.css.
const { chromium } = require("playwright");
const fs = require("fs"), http = require("http"), path = require("path");
const [fonts, out, battlefield, only] = process.argv.slice(2);
const SCREENS = ["battlefield", "vehicle", "building", "sight", "map", "menu", "newgame", "debrief"];
const COVERAGE_LIMIT = 22, SMALLEST_TEXT = 14;
const files = { "/shot": battlefield, "/menu": path.join(__dirname, "../../assets/source/branding/forgeline/menu/directorate.png"), "/brand": path.join(__dirname, "../../assets/source/branding/forgeline/menu/wordmark.svg") };
const server = http.createServer((request, response) => {
  const name = new URL(request.url, "http://localhost").pathname;
  const file = files[name] || (name.endsWith(".ttf") ? path.join(fonts, path.basename(name)) : path.join(__dirname, path.basename(name)));
  if (!fs.existsSync(file)) { response.writeHead(404).end(); return; }
  response.setHeader("Content-Type", { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".json": "application/json", ".svg": "image/svg+xml" }[path.extname(file)] || "application/octet-stream");
  response.end(fs.readFileSync(file));
});
async function draw(browser, port, screen, lang, scale) {
  const page = await browser.newPage({ viewport: { width: 1920, height: 1080 }, deviceScaleFactor: scale });
  page.on("pageerror", error => { throw error; });
  await page.goto(`http://localhost:${port}/index.html?screen=${screen}&lang=${lang}&shot=${screen === "menu" ? "menu" : "shot"}&brand=brand`);
  await page.waitForSelector("body[data-ready]");
  const problems = await page.evaluate(({ limit, smallest, hud }) => {
    const found = [], texts = document.createTreeWalker(document.getElementById("screen"), NodeFilter.SHOW_TEXT);
    while (texts.nextNode()) {
      const text = texts.currentNode, box = text.parentElement, size = parseFloat(getComputedStyle(box).fontSize);
      if (!text.data.trim()) continue;
      const range = document.createRange(); range.selectNode(text);
      const r = range.getBoundingClientRect(), holder = box.closest(".key,.read,.cell,.alert,.job,.panel header,.grp,.aim,.panel"), h = holder && holder.getBoundingClientRect();
      if (size < smallest && !box.matches(".group")) found.push(`"${text.data}" is only ${size} px`);
      if (h && !box.matches("text") && !box.closest(".sym") && (r.right > h.right + 1 || r.left < h.left - 1 || r.bottom > h.bottom + 1)) found.push(`"${text.data}" leaves its field`);
    }
    for (const part of document.querySelectorAll(".crew .read, .crew .job, .crew svg, .mm .map")) {
      const box = part.closest(".crew, .panel").getBoundingClientRect(), r = part.getBoundingClientRect();
      if (r.bottom > box.bottom + 1 || r.right > box.right + 1) found.push(`${part.className.baseVal ?? part.className} does not fit`);
    }
    if (hud) {
      const areas = [...document.querySelectorAll(".hud")].map(e => e.getBoundingClientRect());
      let covered = 0;
      for (let y = 2; y < 1080; y += 4) for (let x = 2; x < 1920; x += 4) covered += areas.some(a => x >= a.left && x < a.right && y >= a.top && y < a.bottom);
      const share = covered * 16 / (1920 * 1080) * 100;
      found.push(`${share > limit ? "TOO MUCH: " : "info: "}covers ${share.toFixed(1)} % of the picture`);
    }
    return found;
  }, { limit: COVERAGE_LIMIT, smallest: SMALLEST_TEXT, hud: ["battlefield", "vehicle", "building", "sight"].includes(screen) });
  await page.screenshot({ path: path.join(out, `${screen}-${lang}${scale === 1 ? "" : "-4k"}.jpg`), type: "jpeg", quality: 88 });
  await page.close();
  problems.forEach(problem => console.log(`${screen}-${lang}: ${problem}`));
  return problems.some(problem => !problem.startsWith("info"));
}
server.listen(0, async () => {
  const browser = await chromium.launch(), port = server.address().port, jobs = [];
  for (const screen of only ? only.split(",") : SCREENS) for (const lang of ["en", "de"]) jobs.push([screen, lang, 1]);
  if (!only) jobs.push(["vehicle", "en", 2]);
  const failed = await Promise.all(jobs.map(job => draw(browser, port, ...job)));
  await browser.close(); server.close();
  process.exitCode = failed.some(Boolean) ? 1 : 0;
});
