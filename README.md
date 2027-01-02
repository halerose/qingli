<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge — Declutter your Windows PC safely. Native WinUI 3 multi-drive cache, developer artifact, and leftover cleaner.">
</p>

<p align="center">
  <strong>English</strong> · <a href="./README.fr.md">Français</a> · <a href="./README.zh-CN.md">简体中文</a> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ Download from GitHub Releases</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64%2C%20ARM64%2C%20x86)-6B4DE6?style=flat-square" alt="Platform: Windows 10/11">
  <img src="https://img.shields.io/badge/UI-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="UI: WinUI 3 .NET 10">
  <img src="https://img.shields.io/badge/Safety-Recycle%20Bin%20First-1F7A35?style=flat-square" alt="Safety: Recycle Bin First">
  <img src="https://img.shields.io/badge/Privacy-No%20Telemetry-2E2D2B?style=flat-square" alt="Privacy: No telemetry">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-MIT-ECEAE6?style=flat-square" alt="License: MIT"></a>
</p>

---

## Check disk usage

1. Choose a drive on the **Clean** page. The meter shows used and free space. In the default Careful mode, **Will clean** shows the estimated total size of files eligible for safe cleanup. Files moved to the Recycle Bin still take up disk space.

2. In the sidebar, select **Disk Map**. Select a folder tile to see what takes up space inside it.

3. Select **Other items** when it appears to see the files and folders that are too small to show individually. Hover over the tile for a preview.

---

## What is Purge?

**Purge** is a fast, open-source, native **WinUI 3** disk space analyzer, system cache cleaner, and developer artifact cleaner for **Windows 11 and Windows 10**. It inspects local and removable drives (`C:`, `D:`, `E:`, or all combined), summarizes reclaimable space on the **Clean** page across app caches, developer tools, large files, OneDrive, and installed apps and leftovers, and provides a separate read-only **Disk Map** for browsing folder sizes. Optimization, startup and system maintenance live under **Optimization & Startup** in the sidebar. Every item explains what it is and what cleaning does.

Cleaned files go to the Windows Recycle Bin by default (Careful mode). The cleanup-mode switch in the page header or overview cleanup card (or the **Delete method** dropdown on cleanup subpages) enables **Safe mode** for this session only: after a separate default-cancel irreversible confirmation, only the compiled positive allowlist of safe caches is permanently deleted, bypassing the Recycle Bin; Careful mode never invokes permanent deletion. In both modes, large files, OneDrive’s move-to-Recycle-Bin action, uninstaller leftover cleanup, tray quick clean, onboarding quick clean and scheduled clean only move files to the Recycle Bin. Not Recycle Bin moves: the uninstaller launching each app’s own registered Windows uninstaller, and OneDrive’s free-up-space action making selected local files online-only without deleting them from OneDrive. Moving files to the Recycle Bin does not immediately free disk space; emptying it is always a separate manual action. A Careful Recycle Bin cleanup result (not maintenance or a mixed uninstall) shows its restore hint when it confirmed moving at least one item or may have partially moved items; the **Empty Recycle Bin to free space** button appears only when the result also recorded at least one available, verified target volume root (without a verified root, only the restore hint is shown and the button stays hidden) and stays bound to those recorded volume roots. Results and history report estimated logical size separately from measured free-space change on target drives (affected by concurrent writes, compression and delayed release). Full rules: [docs/DISKS-AND-RECYCLE-BIN.md](./docs/DISKS-AND-RECYCLE-BIN.md).

---

## Why Purge is Different

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 3-stage safety architecture: Multi-Drive Scoped Scan, Allowlist and Safety Guard, and Careful / Safe modes with the Recycle Bin">
</p>

| Principle | How Purge Enforces It |
| :--- | :--- |
| **Recycle Bin by Default** | Uses the Windows Recycle Bin by default. The former **Empty Recycle Bin after cleaning** setting is retired; emptying the Recycle Bin is always a separate manual action. Tray quick clean, onboarding quick clean and scheduled clean never permanently delete or empty the Recycle Bin. |
| **Optional Safe Mode for This Session** | The cleanup-mode switch (or the **Delete method** dropdown on cleanup subpages) enables Safe mode for the current session only; only the compiled positive allowlist is permanently deleted, after an explicit default-cancel irreversible confirmation listing allowlisted items and items skipped by policy. Careful mode never references the permanent deleter. Large files, OneDrive’s move-to-Recycle-Bin action, uninstaller leftover cleanup, tray quick clean, onboarding quick clean and scheduled clean stay Recycle-Bin-only. |
| **Strict Allowlist Policy** | One-click safe cleaning only takes catalog entries marked `Safe` (never manual-only GPU/DirectX caches) plus Safe global developer caches. Review other supported cleanup targets before confirming. The cache catalog targets cache paths, and Purge blocks known credential vaults and SSH/GPG key folders. |
| **Multi-Drive Scanning & Scope** | Scan all fixed and removable volumes (**All drives**) at once or switch to an individual drive (`C:`, `D:`, `E:`) on the **Clean** page or with the disk selector on scan pages such as **Disk Map**. The selected scope applies to results, cleanup, and Purge's Recycle Bin actions. |
| **Developer-First Intelligence** | Finds global package caches (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `Composer`, `Playwright`, `JetBrains`, `VS Code`, `Cursor`) and project build artifacts (`node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`/`venv`, `.gradle`, `.pytest_cache`), plus Android AVDs and AI worktree folders for review. Registered, modified, or unverifiable Git worktrees are protected. |
| **App Uninstaller with Icons** | Native icon extraction from the Windows Registry, install folder, and Start Menu shortcuts, with a catalog of fallback brand icons. Grid or list view, search, and sorting by **Size (largest first)**, **Size (smallest first)**, or **Name (A to Z)**. A review sheet precedes single or batch uninstall and can optionally clean eligible exact-match leftover data. |
| **Background System Tray** | Closing the window keeps Purge in the Windows notification area (`Shell_NotifyIconW`) with quick access to scans, safe cleanup, Recycle Bin actions, and the main pages. Quick Safe Clean only moves items to the Recycle Bin; when no current scan result is available, it opens the main window and starts a scan instead of cleaning. Choose **Quit Purge** from the tray menu to exit. |
| **Cloud & Reparse-Point Safe** | Never traverses NTFS junctions/symlinks during sizing and detects OneDrive cloud-only files (`FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS`) with one-click local cache eviction (`attrib +U -P`). |
| **Privacy & Language** | Cleanup runs locally with no telemetry. Update checks and downloads use GitHub. Choose **English / Français / 简体中文** in Settings, plus **System / Light / Dark** themes. |

---

## How Purge Compares to Traditional Windows Cleaners

| Capability | **Purge** | CCleaner | BleachBit | WinDirStat / WizTree | `npkill` |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Moves to Recycle Bin by default** | **Yes** | No | No | Manual | No (`rm -rf`) |
| **Developer Caches & `node_modules` / `target` / `NuGet`** | **Yes** | No | Partial | Manual | `node_modules` only |
| **Local AI Models (`Ollama`, `LM Studio`, `Hugging Face` `.gguf`)** | **Yes** | No | No | Manual | No |
| **Squarified Treemap Disk Visualizer** | **Yes** | No | No | Yes | No |
| **SHA-256 Duplicate File Finder** | **Yes** | Paid | No | No | No |
| **Orphaned `%APPDATA%` Leftover Detector** | **Yes** | No | No | No | No |
| **Native App Icon Extraction & Review Sheet** | **Yes** | No | No | No | No |
| **Multi-Drive Pill Bar Selector** | **Yes** | Partial | No | Yes | No |
| **Background System Tray Monitor** | **Yes** | Yes (Adware) | No | No | No |
| **100% Open Source, No Ads, Zero Telemetry** | **Yes (MIT)** | No | Yes | Yes / No | Yes |

---

## Modules and Disk Map

Module-to-source-file locations: [docs/CODE-MAP.md](./docs/CODE-MAP.md).

### Navigation

The sidebar has two direct sections: above the divider are **Clean**, **Disk Map**, and **Optimization & Startup**; below it are **Recycle Bin**, **Settings**, and **About**. **Recycle Bin** opens a flat menu directly (open the Recycle Bin in Windows, restore items…, and the destructive Empty Recycle Bin… action last), and the update badge lives on **About**. App Caches, Dev Tools, Large Files, OneDrive, and the Uninstaller open from **Clean** as subpages with a **Back to Clean** button, page title and summary, plus their own scan and **Delete method** controls. Theme and language controls are in Settings; the sidebar has no quick toggles.

1. **Clean and Disk Map** — **Clean** summarizes disk usage and shows per-category **Cleanable** and **Total** amounts; the OneDrive row appears when a OneDrive folder is present. **Disk Map** shows scanned folders and files in a read-only map with search and a category filter.
2. **App Caches** — Browser caches (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), DirectX/GPU shader caches (manual cleanup only), Windows Temp, Windows Update downloads, Internet cache, crash dumps and WER reports, plus Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia, and staged Electron updaters. Tabs: *Safe to clean*, *Check first*, *Manual cleanup*.
3. **Dev Tools** — Global toolchain caches (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor); project build artifacts such as `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`/`venv`, `.gradle`, and `.pytest_cache`; Android Studio AVDs; AI agent worktree folders (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protected when Git reports them registered, dirty, or unverifiable. Project artifact age: **Settings → Project artifacts last modified** (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*). Tabs: *Global Caches*, *Project build artifacts*, *Emulators & AI workspaces*.
4. **Large Files, AI Models & Duplicates** — Background scanner over common user folders and non-system drive folders (`>= 5 MB`, thresholds `> 5 MB`, `> 50 MB`, `> 250 MB`, `> 1 GB`; age filters *Any age*, *> 30 days*, *> 90 days*, *> 1 year*). Filter chips with counts: *All*, *Videos & recordings*, *Music & recordings*, *Photos & images*, *Documents & PDFs*, *Archives*, *System install images*, *Virtual machine disks*, *AI model files* (Ollama, Hugging Face Hub, LM Studio, GPT4All, Jan), *Duplicates*, *OneDrive local files*, *Other large files*. Extra chips move into a **More** menu on narrow widths. Duplicate detection runs on demand from **Find duplicates** in the *Duplicates* category (never automatically during a scan); it groups by size, compares a partial fingerprint, then verifies full SHA-256, and **Keep One of Each** selects the extra copies and leaves the keeper. Selected duplicates are rechecked against the keeper before moving.
5. **Uninstaller, Orphaned Leftovers & CLI Tools** — Installed desktop apps with native icon extraction, Grid/List views, sorting by **Size (largest first)**, **Size (smallest first)**, or **Name (A to Z)**, search, and single or batch uninstall (review sheet with optional cleanup of eligible exact-match leftovers). Detects possible orphaned `%LOCALAPPDATA%` / `%APPDATA%` folders; lists **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`), and **uv** (`%APPDATA%\uv\tools`) tools; a confirmation dialog precedes moving selected leftovers and tools to the Recycle Bin.
6. **Optimization: Startup Apps & System Maintenance** — In the sidebar **Optimization & Startup** page, with two tabs. *Startup Apps* groups entries by source — **Current user**, **System / all users**, **Store / packaged apps** — noting on the system group that administrator rights may be required. It inspects user/system startup entries, Startup-folder shortcuts, and packaged startup tasks; supported entries toggle in place and Windows requests administrator permission for system-wide changes when needed. The scan skips Startup folders on UNC paths or mapped network drives; registry entries pointing to network targets stay listed with a generic icon and are not read. *System Maintenance*: **Flush Windows DNS Cache**, **Refresh Explorer Thumbnail Cache**, **Clean Microsoft Store Local Cache**, **Purge Stale App Update Packages**.
7. **OneDrive** — A row on **Clean** when a OneDrive folder is present. Lists OneDrive files of at least 1 MB as *On this PC*, *Online-only*, or *Pinned*, shows a local/pinned/cloud bar, makes selected local files online-only (`attrib +U -P`) without deleting them from OneDrive, and can move selected files to the Recycle Bin.

### Settings and automation

- **Appearance & Language** — System, Light, or Dark; English, Français, or 简体中文 — all on this Settings page (no sidebar quick toggles). Sidebar, drive selector, tabs and switches use liquid glass; selection, press and menu animations follow Windows settings.
- **Automation & Projects** — Launch at Windows Startup; Scheduled Safe Cleaning (Off, Weekly, Monthly, Quarterly; runs `--scheduled-clean` via the `PurgeSafeCleanup` task); Project artifacts last modified (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*); Check for updates on startup; Custom Project Folders scanned by Dev Tools.
- **Recycle Bin** — Cleaning defaults to the Recycle Bin (Careful mode). Session-only Safe mode permanently deletes only allowlisted safe caches after a separate confirmation; mode switching is blocked during scanning or cleaning and resets filters and selections. **Recycle Bin** in the sidebar opens, restores, or empties the selected scope after confirmation. Each cleanup subpage mirrors the current session mode through its **Delete method** dropdown. In Safe mode the App Caches **Check first** tab is disabled, and non-allowlisted rows matching the current filter stay listed but cannot be checked and show a reason; Dev Tools allows only allowlisted safe global caches; large files, OneDrive and the uninstaller keep their Recycle Bin, online-only, or official uninstaller behavior. The retired **Empty Recycle Bin after cleaning** key in older settings is ignored, never triggers emptying or permanent deletion, and leaves other settings unchanged. See [docs/DISKS-AND-RECYCLE-BIN.md](./docs/DISKS-AND-RECYCLE-BIN.md).
- **Cleaning History** — Keeps the latest 100 cleanups with estimated logical size and measured target-drive free-space change (when available), and reopens details for items left in place, skipped, or failed (up to 50 entries per detail list).
- **Excluded Folders & Maintenance** — Manage excluded paths. **Uninstall Purge...** removes its startup entry and scheduled task and moves local app data to the Recycle Bin; remove the installed app with Windows’ app uninstaller.

### Cleanup review and results

For manual cleanup of personal temporary files (`%TEMP%`), the confirmation dialog checks files individually: scanned size, estimated count/size to move to the Recycle Bin, and what is expected to stay. Safe mode instead shows a separate default-cancel irreversible confirmation in amber (never green), listing allowlisted targets and anything skipped by policy. The progress panel shows the current stage and processed target count, distinguishing Recycle Bin moves from permanent deletion. The result dialog separates moved or permanently deleted, skipped, and failed items, plus estimated/deleted logical size and measured target-drive free-space change (affected by concurrent writes, compression and delayed release). In Careful mode, a Recycle Bin cleanup result (not maintenance or mixed uninstall) shows the restore hint when it confirmed moving at least one item or may have partially moved items, and shows **Empty Recycle Bin to free space** only when the result also recorded at least one available, verified target volume root (without a verified root, only the restore hint is shown and the button stays hidden); clicking the button refreshes drives, rechecks the frozen volume identities after a default-cancel confirmation, and never falls back to all drives. Safe-mode results never show that button. **View items not cleaned** groups retained items by reason; history keeps the latest 100 cleanups.

---

## Download or Build from Source

### Option 1 — Windows Installers (`Setup.exe`)

Download the installer for your device from the [latest stable release](https://github.com/halerose/qingli/releases/latest); verify it with the accompanying `SHA256SUMS.txt`. Changes by version are in the [release notes](./docs/releases/).

Purge v2.0.1 and later check and download updates from the public `halerose/qingli` repository without a GitHub token. By default Purge checks the latest stable release at startup; you choose when to download and restart. If your current version asks for a GitHub token, install the latest release manually once.

| Architecture | Installer filename | Target Systems |
| :--- | :--- | :--- |
| **x64 (64-bit)** | `Purge-<version>-win-x64-Setup.exe` | Intel & AMD 64-bit Windows 10/11 PCs |
| **ARM64** | `Purge-<version>-win-arm64-Setup.exe` | Snapdragon X Elite / Plus, Surface Pro, Windows on ARM |
| **x86 (32-bit)** | `Purge-<version>-win-x86-Setup.exe` | Legacy 32-bit Windows 10 systems & VMs |

To upgrade, right-click the Purge tray icon and select **Quit Purge**, then run the installer with the same architecture and installation scope (current user or all users). Setup reuses the existing directory; settings and cleanup history stay in `%LOCALAPPDATA%\Purge`.

### Beta channel (pre-release)

`main` is the stable channel; in-app updates only check the latest stable GitHub release. `beta` is the test channel: changes merged into `beta` are automatically built and published to the fixed [Beta pre-release](https://github.com/halerose/qingli/releases/tag/beta), where beta updates are downloaded and installed manually.

Both channels are the same app and overwrite the installation; use the same architecture and scope. Beta builds skip the stable signed release process; their installer names include `beta` and their product version adds a build number and short commit hash, while display and update comparison still use the numeric base version, so a stable release of the same version will not automatically replace a beta. To return to stable, manually install the stable installer for the same architecture. Beta builds show a BETA badge above the title at top-left; stable builds hide it. Maintainer process: [docs/UPDATES.md](./docs/UPDATES.md).

### Option 2 — Build from Source

- **Operating system**: Windows 10 (build 19041+) or Windows 11; supported **app build targets**: **x64**, **ARM64**, **x86**
- **.NET 10 SDK** (`10.0.100` or later)

```powershell
# Clone the repository
git clone https://github.com/halerose/qingli.git
cd qingli

# Restore dependencies and build (x64)
dotnet build PurgeWin.csproj -p:Platform=x64

# Launch Purge
dotnet run --project PurgeWin.csproj -p:Platform=x64
```

### Command-Line Flags

| Flag | Description |
| :--- | :--- |
| *(none)* | Launches the full WinUI 3 desktop interface. |
| `--scheduled-clean` | Background mode registered by Windows Task Scheduler (`PurgeSafeCleanup`). Respects selected drives and exclusions; eligible targets may include personal temporary files (`%TEMP%`) and global developer caches. Files always go to the Recycle Bin only; the Recycle Bin is never emptied automatically. |
| `--selftest` | Runs an automated smoke pass over the App Caches, Dev Tools, Uninstaller, and Disk Map scanners, visits every page, toggles light and dark themes, switches between English and French, then closes with exit code `0`. |
| `--recover` | Opens the native recovery window (same as the **Repair Purge** Start Menu shortcut). |

---

## Startup Recovery

On each startup attempt, Purge keeps only unstable startup attempts recorded within the last 60 seconds; if two such attempts are already recorded, this third attempt opens the native recovery window automatically (attempts older than 60 seconds are discarded and do not count). You can also open it from the Start Menu shortcut **Repair Purge**. A startup counts as stable once the main window stays open for 10 seconds; a stable startup or a normal close of the main window clears the recorded count. From the recovery window you can:

- reset settings — Purge backs up `settings.json` and starts in startup recovery mode (`--safe-mode`) without onboarding, automatic scanning or startup update checks; cleanup history is kept;
- reinstall the previous working version — when a verified previous installer is cached offline, otherwise Purge offers to open the latest stable download page;
- open the latest stable download page.

Startup recovery mode (`--safe-mode`) only skips onboarding, automatic scanning and startup update checks; it is separate from the **Permanent deletion (this session)** cleanup-mode switch and does not change the cleanup mode. Automatic updates try to keep the last verified installer for offline fallback and verify its SHA-256 again before launching it.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | Scan the current page: App Caches, Dev Tools, Large Files, and Uninstaller rescan their category; Disk Map refreshes the current folder; other pages scan everything. |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> | Scan all categories across active drives |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> through <kbd>Ctrl</kbd>+<kbd>5</kbd> | Jump between *Clean*, *App Caches*, *Dev Tools*, *Large Files*, and *Uninstaller* |

---

## License

Released under the [MIT License](./LICENSE).
