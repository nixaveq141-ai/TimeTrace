<div align="center">
  <img src="docs/homepage/icon.png" width="112" height="112" alt="TimeTrace icon">
  <h1>TimeTrace</h1>
  <p><strong>See where your time goes.</strong></p>
  <p>Review your daily activity, see how you spend your time, and turn your records into editable daily, weekly, or monthly reports.</p>
  <p>
    <a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest"><img src="https://img.shields.io/github/v/release/nixaveq141-ai/TimeTrace?label=Release&amp;color=0d655d" alt="Latest release"></a>
    <a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest"><img src="https://img.shields.io/badge/Windows-11%20x64-0d655d" alt="Windows 11 x64"></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MITNC--1.1-0d655d" alt="MITNC-1.1 license"></a>
  </p>
  <p>English · <a href="README.md">简体中文</a></p>
  <p>
    <strong><a href="https://github.com/nixaveq141-ai/TimeTrace/releases/latest">Download for Windows</a></strong>
    · <a href="https://timetrace.puearill.top/">Website</a>
    · <a href="docs/quick-start.md">Quick start (Chinese)</a>
    · <a href="docs/privacy.md">Privacy (Chinese)</a>
  </p>
  <img src="docs/images/timetrace-overview.png" width="900" alt="TimeTrace overview showing recording status, category durations, and activity counts">
  <p>Today's overview with sample data</p>
</div>

## What TimeTrace does

- **Review and organize activity.** Browse the timeline by date, add missing activities, correct categories, and update selected records in bulk.
- **Understand your time.** See estimated time spent on work, study, leisure, and other activities, with unobserved time shown separately.
- **Turn activity into reports.** Choose a date range and a built-in or custom template. Review the supporting records, edit the report, and export it to Markdown or TXT. Daily, weekly, and monthly reports can also run on a schedule.
- **Control what gets captured.** Pick displays, weekdays, and hours. Exclude apps or websites. Back up and restore your activity and report history locally.

## Install

Download `TimeTrace-<version>-win-x64-Setup.exe` from **Assets** on the latest release page. The installer requires Windows administrator approval. Once installed, open TimeTrace from the Start menu. [Latest release](https://github.com/nixaveq141-ai/TimeTrace/releases/latest)

## Get started

1. **Register or sign in.** When you first open TimeTrace, register or sign in with your email. If a valid saved session is available, TimeTrace restores it automatically. Signing in alone does not enable cloud backup or authorize uploading activity and reports. Automatic cloud backup is off by default and can be enabled in Settings under Account and Cloud Backup.
2. **Configure your models.** In Settings, configure screenshot recognition and report generation separately. Screenshot recognition requires a vision-capable model. You can use local Ollama or a custom cloud endpoint. Local setup reuses compatible installed models and tries mirrors when the official download is slow.
3. **Start recording.** TimeTrace initially selects the displays it can detect. Start from Today's Overview and adjust the display selection or capture schedule in Settings.
4. **Review the timeline.** Check activity categories and records awaiting confirmation. Add offline activities manually if you want them included.
5. **Generate and export.** Select a date range, review the activities used as sources, and generate the report. Use Report History to edit or export it.

You can also skip model setup, add activities manually, and generate a local factual summary.

## Capture and privacy

- TimeTrace starts automatic capture after you start recording. Closing the main window leaves it in the system tray, where you can pause or exit.
- Automatic capture checks the selected display containing the foreground window. Lock, sleep, idle, and exclusion rules can block a capture. When website exclusions are enabled, TimeTrace checks supported Chrome and Edge pages and skips captures when it cannot verify a known browser's domain. [Website exclusions (Chinese)](docs/p44-website-exclusions.md)
- Screenshots are processed in memory. Activity and reports are stored locally by default. Cloud backup uploads the full activity history and reports of the current Windows user, without original screenshots. TimeTrace accounts under the same Windows profile share the local history. Cloud backup, cloud screenshot recognition, and cloud report generation require separate consent. [Privacy details (Chinese)](docs/privacy.md)

## Update or uninstall

TimeTrace checks for new releases at startup and from Settings. When an update is available, it shows release notes and a link to the release page. Exit TimeTrace from the tray before running a new installer.

Uninstall TimeTrace from Windows **Installed apps**. Uninstalling keeps history, settings, and saved Windows credentials. If you moved the history database, check both the current and original locations. [Deleting local data (Chinese)](docs/privacy.md#卸载与数据删除)

## Feedback and license

When reporting a problem, include your TimeTrace version, Windows version, and steps to reproduce it. Remove private information from screenshots. [GitHub Issues](https://github.com/nixaveq141-ai/TimeTrace/issues)

This version of TimeTrace is available under the [MIT + No Capture License (MITNC-1.1)](LICENSE). Commercial use is permitted subject to the license terms, including the exclusions in Section 2.
Settings includes local storage management and optional [cloud backup](docs/cloud-storage.md). Automatic upload is off by default. The server can decrypt snapshots. Restore replaces local history.
