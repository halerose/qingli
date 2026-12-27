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

1. Choose a drive on the **Clean** page. The meter shows used and free space. In the default Careful mode, **Estimated safe cleanup** shows the total size of files eligible for safe cleanup. Files moved to the Recycle Bin still take up disk space.

2. In the sidebar, select **Disk Map**. Select a folder tile to see what takes up space inside it.

3. Select **Other items** when it appears to see the files and folders that are too small to show individually. Hover over the tile for a preview.

---

## What is Purge?

**Purge** is a fast, open-source, native **WinUI 3** disk space analyzer, system cache cleaner, and developer artifact cleaner for **Windows 11 and Windows 10**. It inspects all your local and removable drives (`C:`, `D:`, `E:`, or all drives combined), summarizes reclaimable space on the **Clean** page across app caches, developer tools, large files, OneDrive, and installed apps and leftovers, and provides a separate interactive squarified **Disk Map** for browsing folder sizes across the selected drives. Optimization, startup items and system maintenance now live in the **Optimization & Startup** entry of the **More** menu at the bottom of the sidebar.

Every item displays a plain-language explanation of what it is and what happens after you clean it. **Cleaned files are sent to the Windows Recycle Bin by default (Careful mode).** A segmented switch at the top of the main content area can enable **Safe mode** for the current session only: after a separate irreversible confirmation, only the compiled positive allowlist of safe caches is permanently deleted directly, bypassing the Recycle Bin, and Careful mode never invokes permanent deletion. In both modes, large files, OneDrive’s move-to-Recycle-Bin action, uninstaller leftover cleanup, tray quick clean, onboarding quick clean and scheduled clean only move files to the Recycle Bin and never permanently delete them. Two separate actions are not Recycle Bin moves: the uninstaller launches each app’s own registered Windows uninstaller, and OneDrive’s free-up-space action makes selected local files online-only without deleting them from OneDrive. Moving files to the Recycle Bin does not immediately free disk space. Emptying the Recycle Bin is always a separate manual action; from a Careful cleanup result, the restore hint and **Empty Recycle Bin to free space** appear only when that Recycle Bin cleanup (not maintenance or a mixed uninstall) either moved confirmed items or may have partially moved items, and the button additionally requires at least one verified target volume recorded on that result; it stays bound strictly to those recorded volume roots. Results and history report estimated logical size separately from the measured free-space change on target drives (affected by concurrent writes, compression and delayed release).

---

## Why Purge is Different

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 3-stage safety architecture: Multi-Drive Scoped Scan, Allowlist and Safety Guard, and Careful / Safe modes with the Recycle Bin">
</p>

| Principle | How Purge Enforces It |
| :--- | :--- |
| **Recycle Bin by Default** | Uses the Windows Recycle Bin by default. The former **Empty Recycle Bin after cleaning** setting is retired; emptying the Recycle Bin is always a separate manual action. Tray quick clean, onboarding quick clean and scheduled clean never permanently delete or empty the Recycle Bin. |
| **Optional Safe Mode for This Session** | The top mode switch enables Safe mode for the current session only. Only the compiled positive allowlist is permanently deleted, after an explicit default-cancel irreversible confirmation; the white-listed items and any skipped items are listed before confirmation. Careful mode never references the permanent deleter. In both modes, large files, OneDrive’s move-to-Recycle-Bin action, uninstaller leftover cleanup, tray quick clean, onboarding quick clean and scheduled clean only move files to the Recycle Bin; the uninstaller’s launch of each app’s own registered Windows uninstaller and OneDrive’s free-up-space action (make selected local files online-only) are not Recycle Bin moves. |
| **Strict Allowlist Policy** | One-click safe cleaning only takes catalog entries marked `Safe` (never manual-only GPU/DirectX caches) plus Safe global developer caches. Review other supported cleanup targets before confirming. The cache catalog targets cache paths, and Purge blocks known credential vaults and SSH/GPG key folders. |
| **Multi-Drive Scanning & Scope** | Scan all fixed and removable volumes (**All drives**) at once or switch to an individual drive (`C:`, `D:`, `E:`) on the **Clean** page or with the disk selector on scan pages such as **Disk Map**. The selected scope applies to scan results, cleanup, and Purge's Recycle Bin actions. |
| **Developer-First Intelligence** | Finds global package caches (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `Composer`, `Playwright`, `JetBrains`, `VS Code`, `Cursor`) and project build artifacts (`node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle`, `.pytest_cache`), plus Android AVDs and AI worktree folders for review. Registered, modified, or unverifiable Git worktrees are protected. |
| **App Uninstaller with Icons** | Native icon extraction from the Windows Registry, install folder, and Start Menu shortcuts, with a catalog of fallback brand icons. Choose a grid or list view, search installed apps, or sort by **Size (largest first)**, **Size (smallest first)**, or **Name (A to Z)**. A review sheet precedes single or batch uninstall. |
| **Background System Tray** | Closing the window keeps Purge running in the Windows notification area (`Shell_NotifyIconW`) with quick access to scans, safe cleanup, Recycle Bin actions, and the main pages. Quick Safe Clean only moves items to the Recycle Bin; when no current scan result is available, it opens the main window and waits for a scan. Choose **Quit Purge** from the tray menu to exit. |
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

### Navigation

The sidebar keeps three permanent entries: **Clean**, **Disk Map**, and **Settings**. The **More** menu at the bottom contains **Optimization & Startup**, **About**, and **Manage Recycle Bin** (open the Recycle Bin in Windows, restore items…, or empty the selected scope after confirmation). App Caches, Dev Tools, Large Files, OneDrive, and the Uninstaller open from the **Clean** page as subpages with a **Back to Clean** bar and breadcrumb. Theme and language controls are in Settings; the sidebar has no quick toggles.

1. **Clean and Disk Map** — **Clean** summarizes disk usage and estimates for each category; the OneDrive row appears when a OneDrive folder is present. **Disk Map** shows scanned folders and files in a read-only map, with search and a category filter.
2. **App Caches** — Browser caches (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), DirectX and GPU driver shader caches (manual cleanup only), Windows Temp, Windows Update download cache, Internet cache, crash dumps and WER reports, plus caches for Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia, and staged Electron updaters. Filter tabs: *Safe to clean*, *Check first*, and *Manual cleanup*.
3. **Dev Tools** — Global toolchain caches (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor), project build artifacts such as `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle`, and `.pytest_cache`, Android Studio AVDs, and AI agent worktree folders (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protected when Git reports them registered, dirty, or unverifiable. The minimum age for project artifacts is set in **Settings → Project Build Artifact Age** (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*). Page tabs: *Global Caches*, *Project build artifacts*, and *Emulators & AI workspaces*.
4. **Large Files, AI Models & Duplicates** — Background scanner over common user folders and non-system drive folders (`>= 5 MB`, with `> 5 MB`, `> 50 MB`, `> 250 MB`, and `> 1 GB` thresholds plus *Any age*, *> 30 days*, *> 90 days*, and *> 1 year* age filters). The filter chips, each showing its count, are *All*, *Videos & recordings*, *Music & recordings*, *Photos & images*, *Documents & PDFs*, *Archives*, *System install images*, *Virtual machine disks*, *AI model files* (Ollama, Hugging Face Hub, LM Studio, GPT4All, Jan), *Duplicates*, *OneDrive local files*, and *Other large files*. Duplicate detection runs on demand from **Find duplicates** in the *Duplicates* category (never automatically during a scan); it groups by size, compares a partial fingerprint, then verifies full SHA-256, and **Keep One of Each** selects the extra copies. Selected duplicates are rechecked against the keeper before moving.
5. **Uninstaller, Orphaned Leftovers & CLI Tools** — Inspects installed desktop apps with native icon extraction, Grid and List views, sorting by **Size (largest first)**, **Size (smallest first)**, or **Name (A to Z)**, search, and single or batch uninstall. It detects possible orphaned `%LOCALAPPDATA%` / `%APPDATA%` folders, lists tools installed by **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`), and **uv** (`%APPDATA%\uv\tools`), and uses a review sheet before launching registered uninstallers or moving selected leftovers and tools to the Recycle Bin.
6. **Optimization: Startup Apps & System Maintenance** — The **Optimization** page (under **More**) has two tabs. *Startup Apps* groups entries by source — **Current user**, **System / all users**, and **Store / packaged apps** — and notes on the system group that administrator rights may be required. It inspects user and system startup entries, Startup-folder shortcuts, and packaged startup tasks; supported entries can be toggled in place, and Windows requests administrator permission for system-wide changes when needed. The scan skips Startup folders on UNC paths or mapped network drives; registry entries that point to network targets stay listed with a generic icon, and the scanner skips reading those targets. *System Maintenance* provides safe tasks: **Flush Windows DNS Cache**, **Refresh Explorer Thumbnail Cache**, **Clean Microsoft Store Local Cache**, and **Purge Stale App Update Packages**.
7. **OneDrive** — Appears as a row on the **Clean** page when a OneDrive folder is present. It lists OneDrive files of at least 1 MB as *On this PC*, *Online-only*, or *Pinned*, shows a local/pinned/cloud storage bar, makes selected local files online-only (`attrib +U -P`) to free disk space without deleting them from OneDrive, and can move selected files to the Recycle Bin.

### Settings and automation

- **Appearance & Language** — System, Light, or Dark theme; English, Français, or 简体中文 — all controlled from this Settings page (the sidebar has no quick theme or language buttons). The sidebar, drive selector, tabs and switches use liquid glass. Selection changes, button presses and menu animations follow the Windows animation setting.
- **Automation & Projects** — Launch at Windows Startup, Scheduled Safe Cleaning (Off, Weekly, Monthly, or Quarterly; runs `--scheduled-clean` through the `PurgeSafeCleanup` scheduled task), Project Build Artifact Age (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*), Check for updates on startup, and Custom Project Folders scanned by Dev Tools.
- **Recycle Bin** — Cleaning moves items to the Recycle Bin by default (Careful mode). Safe mode is opt-in for the current session and only permanently deletes allowlisted safe caches after a separate confirmation; switching modes is blocked while scanning or cleaning and resets filters and selections. The **More → Manage Recycle Bin** menu lets you open it in Windows, restore items, or manually empty the selected scope after confirmation. In Safe mode the App Caches page disables the **Check first** tab; non-allowlisted rows that match the current filter stay in the list, cannot be checked, and show a hint explaining why. Dev Tools only allows allowlisted safe global caches to be selected; large files, OneDrive and the uninstaller keep their Recycle Bin, online-only or official uninstaller behavior. The former **Empty Recycle Bin after cleaning** option has been retired; the retired key in older settings files is ignored after upgrading while all other settings remain unchanged, and it never triggers automatic emptying or permanent deletion.
- **Cleaning History** — Keeps the latest 100 cleanups with estimated logical size and measured target-drive free-space change (when available), and lets you reopen details for items that were left in place, skipped, or failed (up to 50 entries per detail list, such as moved, skipped, and failed items).
- **Excluded Folders & Maintenance** — Manage excluded paths. **Uninstall Purge...** removes Purge’s startup entry and scheduled task and moves its local app data to the Recycle Bin. To remove the installed application, use Windows’ app uninstall feature.

### Cleanup review and results

When you select personal temporary files (`%TEMP%`) for manual cleanup, the confirmation dialog checks files individually. It shows the scanned size, the estimated count and size of files to move to the Recycle Bin, and what is expected to stay. Safe mode instead shows a separate irreversible confirmation that defaults to Cancel, warns in amber (never green), and lists the allowlisted targets plus anything skipped by policy. The progress panel shows the current stage and the number of targets processed, distinguishing Recycle Bin moves from permanent deletion. The result dialog reports moved or permanently deleted, skipped, and failed items separately, along with estimated logical size or deleted logical size and the measured free-space change on target drives (affected by concurrent writes, compression and delayed release). In Careful mode, a Recycle Bin cleanup result (not maintenance or a mixed uninstaller result) shows an honest restore hint and **Empty Recycle Bin to free space** when the result either confirmed moving at least one item or may have partially moved items; the button itself also requires at least one verified target volume recorded on that result. It refreshes the drives and rechecks the frozen volume identities before emptying after a default-cancel confirmation, and it never falls back to all drives. Safe-mode results never show that Recycle Bin button. **View items not cleaned** groups retained items by reason, and history keeps the latest 100 cleanups.

---

## Download or Build from Source

### Option 1 — Windows Installers (`Setup.exe`)

Download the installer for your device from the [latest stable release](https://github.com/halerose/qingli/releases/latest). Use the accompanying `SHA256SUMS.txt` to verify the download. See the [release notes](./docs/releases/) for changes by version.

Purge v2.0.1 and later check and download updates from the public `halerose/qingli` repository without a GitHub token. By default, Purge checks for the latest stable release at startup. You choose when to download and restart to install. If your current version asks for a GitHub token, you can install the latest release manually to start using token-free updates.

| Architecture | Installer filename | Target Systems |
| :--- | :--- | :--- |
| **x64 (64-bit)** | `Purge-<version>-win-x64-Setup.exe` | Standard Intel & AMD 64-bit Windows 10/11 PCs |
| **ARM64** | `Purge-<version>-win-arm64-Setup.exe` | Snapdragon X Elite / Plus, Surface Pro, Windows on ARM |
| **x86 (32-bit)** | `Purge-<version>-win-x86-Setup.exe` | Legacy 32-bit Windows 10 systems & VMs |

To upgrade an existing installation, right-click the Purge icon in the Windows notification area and select **Quit Purge**. Run the installer for the same architecture and installation scope (current user or all users). Setup reuses the existing installation directory. Settings and cleanup history stay in `%LOCALAPPDATA%\Purge`.

### Beta channel (pre-release)

Purge has two release channels. `main` is the stable channel, and in-app updates only check the latest stable GitHub release. `beta` is the test channel: changes merged into `beta` are automatically built and published to the fixed [Beta pre-release](https://github.com/halerose/qingli/releases/tag/beta); beta updates are downloaded and installed manually from that page.

Both channels are the same app and overwrite an existing installation; install with the same architecture and installation scope. Beta builds are produced by automation and do not go through the stable signed release process. Beta installer names include `beta`, and the product version includes a build number and short commit hash; the app display and update comparison still use the plain numeric base version, so a stable release of the same version will not automatically replace a beta. To return to stable, manually download and install the stable installer for the same architecture. Beta builds display a BETA badge above the title in the top-left corner; stable builds hide it.

### Option 2 — Build from Source

- **Windows 10** (build 19041+) or **Windows 11** (x64 or ARM64)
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
| `--scheduled-clean` | Background mode registered by Windows Task Scheduler (`PurgeSafeCleanup`). Respects the selected drives and exclusions. Eligible targets may include personal temporary files (`%TEMP%`) and global developer caches. Files always go to the Recycle Bin only; the Recycle Bin is never emptied automatically. |
| `--selftest` | Runs an automated smoke pass over the App Caches, Dev Tools, Uninstaller, and Disk Map scanners, visits every page, toggles light and dark themes, switches between English and French, then closes with exit code `0`. |
| `--recover` | Opens the native recovery window (same as the **Repair Purge** Start Menu shortcut). |

---

## Startup Recovery

On each startup attempt, Purge keeps only unstable startup attempts recorded within the last 60 seconds; if two such attempts are already recorded, this third startup attempt opens the native recovery window automatically (attempts older than 60 seconds before the current launch are discarded and do not count toward the threshold); you can also open it from the Start Menu shortcut **Repair Purge**. A startup counts as stable once the main window stays open for 10 seconds; a stable startup or a normal close of the main window clears the recorded attempt count. From the recovery window you can:

- reset settings — Purge backs up `settings.json` and starts in startup recovery mode (`--safe-mode`) without onboarding, automatic scanning or startup update checks; cleanup history is kept;
- reinstall the previous working version — when a verified previous installer is cached offline, otherwise Purge offers to open the latest stable download page;
- open the latest stable download page.

Startup recovery mode (`--safe-mode`) only skips onboarding, automatic scanning and startup update checks; it is separate from the top **Safe mode** cleanup-level switch and does not change the cleanup mode. Automatic updates try to keep the last verified installer for offline fallback and verify its SHA-256 again before launching it.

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
