import { readFileSync, writeFileSync } from "node:fs";

const homepage = new URL("../docs/index.html", import.meta.url);
const manifest = new URL("../docs/homepage/update.json", import.meta.url);
const release = JSON.parse(readFileSync(manifest, "utf8"));
const version = release?.tag_name;

if (typeof version !== "string" ||
    !/^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$/.test(version) ||
    release.draft || release.prerelease || typeof release.body !== "string" || !release.body.trim()) {
  throw new Error("官网版本清单须包含正式版本号和更新说明。");
}

function escapeHtml(value) {
  return value.replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
}

const notes = [];
let inList = false;
for (const line of release.body.split(/\r?\n/).map(line => line.trim()).filter(Boolean)) {
  const item = /^[-*]\s+(.+)$/.exec(line);
  if (item) {
    if (!inList) notes.push("          <ul>");
    notes.push(`            <li>${escapeHtml(item[1])}</li>`);
  } else {
    if (inList) notes.push("          </ul>");
    notes.push(`          <p>${escapeHtml(line.replace(/^#{1,6}\s+/, ""))}</p>`);
  }
  inList = Boolean(item);
}
if (inList) notes.push("          </ul>");

const html = readFileSync(homepage, "utf8");
const block = /<!-- release-notes:start -->[\s\S]*?<!-- release-notes:end -->/g;
if ([...html.matchAll(/<!-- release-notes:start -->/g)].length !== 1 ||
    [...html.matchAll(/<!-- release-notes:end -->/g)].length !== 1 ||
    !block.test(html)) throw new Error("官网更新说明须有一组顺序正确的生成标记。");

const setup = `TimeTrace-${version.replace(/^v/, "")}-win-x64-Setup.exe`;
if (release.direct_download === true &&
    !release.assets?.some(asset => asset.name === setup && asset.state === "uploaded")) {
  throw new Error("启用官网直链前须确认正式安装包。");
}
const target = release.direct_download === true
  ? `https://sync.puearill.top/downloads/${setup}`
  : "https://github.com/nixaveq141-ai/TimeTrace/releases/latest";

const updated = html.replace(block, () => [
  "<!-- release-notes:start -->",
  `        <p class="release-version">最新版本 ${version}</p>`,
  '        <div class="release-notes">',
  ...notes,
  "        </div>",
  "        <!-- release-notes:end -->",
].join(html.includes("\r\n") ? "\r\n" : "\n"))
  .replace(/(data-release-download href=")[^"]+(")/g, (_, start, end) => start + target + end);

if (updated !== html) {
  if (process.argv.includes("--check")) throw new Error("官网更新说明尚未同步。");
  writeFileSync(homepage, updated);
}
