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

The screenshots use sample data.

1. Choose a drive in **Overview**. The meter shows used and free space. By default, **Estimated safe cleanup** shows the total size of files eligible for safe cleanup. Files moved to the Recycle Bin still take up disk space.

   ![Purge Overview showing the selected disk and its used and free space](./Assets/readme/screenshot-overview-dark.png)

2. In the **Review** group in the sidebar, select **Disk Map**. Select a folder tile to see what takes up space inside it.

   ![Purge Disk Map selected under Review, with the search field and category filter above the map](./Assets/readme/screenshot-treemap-dark.png)

3. Select **Other items** when it appears to see the files and folders that are too small to show individually. Hover over the tile for a preview.

---

## What is Purge?

**Purge** is a fast, open-source, native **WinUI 3** disk space analyzer, system cache cleaner, and developer artifact cleaner for **Windows 11 and Windows 10**. It inspects all your local and removable drives (`C:`, `D:`, `E:`, or all drives combined), summarizes reclaimable space across app caches, developer tools, large files, OneDrive, installed apps and leftovers, and startup and maintenance items, and provides a separate interactive squarified **Disk Map** for browsing folder sizes across the selected drives.

Every item displays a plain-language explanation of what it is and what happens after you clean it. **Cleaned files are sent to the Windows Recycle Bin by default (Careful mode).** A segmented switch at the top of the main content area can enable **Safe mode** for the current session only: after a separate irreversible confirmation, only the compiled positive allowlist of safe caches is permanently deleted directly, bypassing the Recycle Bin, and Careful mode never invokes permanent deletion. Large files, OneDrive, the uninstaller, tray quick clean, onboarding quick clean and scheduled clean always stay Recycle Bin-only in both modes. Moving files to the Recycle Bin does not immediately free disk space. Emptying the Recycle Bin is always a separate manual action; from a Careful cleanup result, **Empty Recycle Bin to free space** is available only when that result moved items and is bound strictly to the target volume roots recorded on that result. Results and history report estimated logical size separately from the measured free-space change on target drives (affected by concurrent writes, compression and delayed release).

---

## Why Purge is Different

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 3-stage safety architecture: Multi-Drive Scoped Scan, Allowlist and Safety Guard, and Recycle Bin Shell API">
</p>

| Principle | How Purge Enforces It |
| :--- | :--- |
| **Recycle Bin by Default** | Uses the Windows Recycle Bin by default. The former **Empty Recycle Bin after cleaning** setting is retired; emptying the Recycle Bin is always a separate manual action. Tray quick clean, onboarding quick clean and scheduled clean never permanently delete or empty the Recycle Bin. |
| **Optional Safe Mode for This Session** | The top mode switch enables Safe mode for the current session only. Only the compiled positive allowlist is permanently deleted, after an explicit default-cancel irreversible confirmation; the white-listed items and any skipped items are listed before confirmation. Careful mode never references the permanent deleter, and large files, OneDrive, uninstaller, tray, onboarding and scheduled clean always remain Recycle Bin-only. |
| **Strict Allowlist Policy** | One-click safe cleaning only takes catalog entries marked `Safe` (never manual-only GPU/DirectX caches) plus Safe global developer caches. Review other supported cleanup targets before confirming. The cache catalog targets cache paths, and Purge blocks known credential vaults and SSH/GPG key folders. |
| **Multi-Drive Scanning & Scope** | Scan all fixed and removable volumes (**All drives**) at once or switch to an individual drive (`C:`, `D:`, `E:`) in **Overview** or with the disk selector on scan pages such as **Disk Map**. The selected scope applies to scan results, cleanup, and Purge's Recycle Bin actions. |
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

1. **Overview and Disk Map** — **Overview** summarizes disk usage and estimates for each category. **Disk Map** shows scanned folders and files in a read-only map, with search and a category filter.
2. **App Caches** — Browser caches (Chrome, Edge, Brave, Opera, Vivaldi, Arc, Zen, Firefox), DirectX and GPU driver shader caches (manual cleanup only), Windows Temp, Windows Update download cache, Internet cache, crash dumps and WER reports, plus caches for Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, Zoom, CapCut, DaVinci Resolve, Canva, Telegram, Postman, Insomnia, and staged Electron updaters. Filter by *All*, *Safe to clean*, *Check first*, or *Manual cleanup*.
3. **Dev Tools** — Global toolchain caches (npm, pnpm, Yarn, Bun, NuGet, pip, uv, Cargo, Gradle, Go, Composer, Playwright, JetBrains, VS Code, Cursor), project build artifacts such as `node_modules`, `target`, `.next`, `.nuxt`, `.svelte-kit`, `.astro`, `.turbo`, `.venv`, `.gradle`, and `.pytest_cache`, Android Studio AVDs, and AI agent worktree folders (`.cursor/worktrees`, `.codex/worktrees`, `.claude/worktrees`) protected when Git reports them registered, dirty, or unverifiable. The minimum age for project artifacts is set in **Settings → Project Build Artifact Age** (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*). Page filters: *All*, *Global Caches*, *Dev Projects*, *Android Emulators*, and *AI Worktrees*.
4. **Large Files, AI Models & Duplicates** — Background scanner over common user folders and non-system drive folders (`>= 5 MB`, with `> 5 MB`, `> 50 MB`, `> 250 MB`, and `> 1 GB` thresholds plus *Any age*, *> 30 days*, *> 90 days*, and *> 1 year* age filters). Categories include *Videos*, *Audio*, *Images*, *Documents*, *Archives*, *Disk Images*, *Virtual Machines*, *AI Models* (Ollama, LM Studio, Hugging Face, GPT4All, Jan), *OneDrive*, and *Duplicates*. Duplicate detection groups by size, compares a partial fingerprint, then verifies full SHA-256; use **Keep One of Each**, and selected duplicates are rechecked against the keeper before moving.
5. **Uninstaller, Orphaned Leftovers & CLI Tools** — Inspects installed desktop apps with native icon extraction, Grid and List views, sorting by **Size (largest first)**, **Size (smallest first)**, or **Name (A to Z)**, search, and single or batch uninstall. It detects possible orphaned `%LOCALAPPDATA%` / `%APPDATA%` folders, lists tools installed by **Scoop** (`~\scoop\apps`), **npm global** (`%APPDATA%\npm\node_modules`), **pipx** (`~\.local\pipx\venvs`), and **uv** (`%APPDATA%\uv\tools`), and uses a review sheet before launching registered uninstallers or moving selected leftovers and tools to the Recycle Bin.
6. **Optimization: Startup Apps & System Maintenance** — The **Optimization** page has two tabs. *Startup Apps* inspects user and system startup entries, Startup-folder shortcuts, and packaged startup tasks; supported entries can be toggled in place, and Windows requests administrator permission for system-wide changes when needed. The scan skips Startup folders on UNC paths or mapped network drives; registry entries that point to network targets stay listed with a generic icon, and the scanner skips reading those targets. *System Maintenance* provides safe tasks: **Flush Windows DNS Cache**, **Refresh Explorer Thumbnail Cache**, **Clean Microsoft Store Local Cache**, and **Purge Stale App Update Packages**.
7. **OneDrive** — Shown in the sidebar when a OneDrive folder is present. It lists OneDrive files of at least 1 MB as *On this PC*, *Online-only*, or *Pinned*, shows a local/pinned/cloud storage bar, makes selected local files online-only (`attrib +U -P`) to free disk space without deleting them from OneDrive, and can move selected files to the Recycle Bin.

### Settings and automation

- **Appearance & Language** — System, Light, or Dark theme; English, Français, or 简体中文. The sidebar also has quick theme and language toggle buttons. The sidebar, drive selector, tabs and switches use liquid glass. Selection changes, button presses and menu animations follow the Windows animation setting.
- **Automation & Projects** — Launch at Windows Startup, Scheduled Safe Cleaning (Off, Weekly, Monthly, or Quarterly; runs `--scheduled-clean` through the `PurgeSafeCleanup` scheduled task), Project Build Artifact Age (*All projects*, *> 30 days*, *> 90 days*, *> 180 days*), Check for updates on startup, and Custom Project Folders scanned by Dev Tools.
- **Recycle Bin** — Cleaning moves items to the Recycle Bin by default (Careful mode). Safe mode is opt-in for the current session and only permanently deletes allowlisted safe caches after a separate confirmation; switching modes is blocked while scanning or cleaning and resets filters and selections. The **Manage Recycle Bin** menu lets you open it in Windows, restore items, or manually empty the selected scope after confirmation. In Safe mode the App Caches page disables the **Check first** tab and excludes non-allowlisted rows, and Dev Tools only allows allowlisted global caches; large files, OneDrive and the uninstaller keep their Recycle Bin or official uninstaller semantics. The former **Empty Recycle Bin after cleaning** option has been retired; the retired key in older settings files is ignored after upgrading while all other settings remain unchanged, and it never triggers automatic emptying or permanent deletion.
- **Cleaning History** — Keeps the latest 100 cleanups with estimated logical size and measured target-drive free-space change (when available), and lets you reopen details for items that were left in place, skipped, or failed (up to 50 entries per detail list, such as moved, skipped, and failed items).
- **Excluded Folders & Maintenance** — Manage excluded paths. **Uninstall Purge...** removes Purge’s startup entry and scheduled task and moves its local app data to the Recycle Bin. To remove the installed application, use Windows’ app uninstall feature.

### Cleanup review and results

When you select personal temporary files (`%TEMP%`) for manual cleanup, the confirmation dialog checks files individually. It shows the scanned size, the estimated count and size of files to move to the Recycle Bin, and what is expected to stay. Safe mode instead shows a separate irreversible confirmation that defaults to Cancel, warns in amber (never green), and lists the allowlisted targets plus anything skipped by policy. The progress panel shows the current stage and the number of targets processed, distinguishing Recycle Bin moves from permanent deletion. The result dialog reports moved or permanently deleted, skipped, and failed items separately, along with estimated logical size or deleted logical size and the measured free-space change on target drives (affected by concurrent writes, compression and delayed release); for Careful results that moved items it also shows an honest restore hint and **Empty Recycle Bin to free space**, bound only to that result's target volume roots and rechecking frozen volume identities after confirmation. Safe-mode results never show that Recycle Bin button. **View items not cleaned** groups retained items by reason, and history keeps the latest 100 cleanups.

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

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | Scan the current page: App Caches, Dev Tools, Large Files, and Uninstaller rescan their category; Disk Map refreshes the current folder; other pages scan everything. |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> | Scan all categories across active drives |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> through <kbd>Ctrl</kbd>+<kbd>5</kbd> | Jump between *Overview*, *App Caches*, *Dev Tools*, *Large Files*, and *Uninstaller* |

---

## License

Released under the [MIT License](./LICENSE).
