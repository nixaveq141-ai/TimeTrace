const versionLabel = document.querySelector("#published-version");
const notes = document.querySelector("#release-notes");
const releasePage = document.querySelector("#release-page");
const latestPage = releasePage.href;
const manifest = new URL("update.json", document.currentScript.src);

async function showRelease() {
  try {
    const response = await fetch(manifest, { cache: "no-cache", signal: AbortSignal.timeout(5000) });
    if (!response.ok) throw new Error("版本信息不可用");
    const release = await response.json();
    if (!/^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$/.test(release.tag_name) ||
        release.draft || release.prerelease) {
      throw new Error("版本信息无效");
    }
    versionLabel.textContent = `最新版本 ${release.tag_name}`;
    const body = typeof release.body === "string" ? release.body.trim() : "";
    const lines = body.split(/\r?\n/).filter(line => line.trim());
    let list;
    for (const line of lines) {
      if (/^\s*[-*]\s+/.test(line)) {
        if (!list) {
          list = document.createElement("ul");
          notes.append(list);
        }
        const item = document.createElement("li");
        item.textContent = line.replace(/^\s*[-*]\s+/, "");
        list.append(item);
      } else {
        list = null;
        const paragraph = document.createElement("p");
        paragraph.textContent = line.replace(/^#{1,6}\s+/, "");
        notes.append(paragraph);
      }
    }
    if (!lines.length) notes.textContent = "此版本尚未填写更新说明。";
    notes.hidden = false;
    releasePage.href = new URL(`tag/${release.tag_name}`, latestPage);
  } catch {
    versionLabel.textContent = "暂时无法读取版本信息，可前往发布页查看。";
    notes.hidden = true;
    releasePage.href = latestPage;
  }
}

showRelease();
