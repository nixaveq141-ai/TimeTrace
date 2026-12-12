const versionLabel = document.querySelector("#published-version");
const notes = document.querySelector("#release-notes");
const check = document.querySelector("#check-release");
const releasePage = document.querySelector("#release-page");
const latestPage = releasePage.href;
const manifest = new URL("update.json", document.currentScript.src);

async function showRelease() {
  check.disabled = true;
  versionLabel.textContent = "正在检查发布版本…";
  try {
    const response = await fetch(manifest, { cache: "no-cache", signal: AbortSignal.timeout(5000) });
    if (!response.ok) throw new Error("版本信息不可用");
    const release = await response.json();
    if (!/^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$/.test(release.tag_name) ||
        release.draft || release.prerelease) {
      throw new Error("版本信息无效");
    }
    versionLabel.textContent = `当前发布版本 ${release.tag_name}`;
    notes.textContent = typeof release.body === "string" && release.body.trim() ?
      release.body.trim() : "此版本尚未填写更新说明。";
    notes.hidden = false;
    releasePage.href = new URL(`tag/${release.tag_name}`, latestPage);
  } catch {
    versionLabel.textContent = "暂时无法读取版本信息。你可以重试，或前往发布页查看。";
    notes.hidden = true;
    releasePage.href = latestPage;
  } finally {
    check.disabled = false;
  }
}

check.hidden = false;
check.addEventListener("click", showRelease);
showRelease();
