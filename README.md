<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge — Declutter your Windows PC safely. Native WinUI 3 multi-drive cache, developer artifact, and leftover cleaner.">
</p>

<p align="center">
  <strong>English</strong> · <a href="./README.fr.md">Français</a> · <a href="./README.zh-CN.md">简体中文</a> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ Download from GitHub Releases</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64%20%26%20ARM64)-6B4DE6?style=flat-square" alt="Platform: Windows 10/11">
  <img src="https://img.shields.io/badge/UI-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="UI: WinUI 3 .NET 10">
  <img src="https://img.shields.io/badge/Safety-Recycle%20Bin%20First-1F7A35?style=flat-square" alt="Safety: Recycle Bin First">
  <img src="https://img.shields.io/badge/Privacy-No%20Telemetry-2E2D2B?style=flat-square" alt="Privacy: No telemetry">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-MIT-ECEAE6?style=flat-square" alt="License: MIT"></a>
</p>

---

## Real Interface Preview

<p align="center">
  <img src="./Assets/readme/screenshot-overview-dark.png" width="100%" alt="Purge Overview in Dark Mode showing multi-drive storage breakdown and safe cleanup actions">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-overview-light.png" width="49%" alt="Purge Overview in Light Mode">
  <img src="./Assets/readme/screenshot-devtools-dark.png" width="49%" alt="Purge Dev Tools View showing npm, NuGet, and VS Code caches">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-uninstaller-grid-dark.png" width="49%" alt="Purge Uninstaller in Grid View with native app icons and sorting">
  <img src="./Assets/readme/screenshot-uninstaller-list-dark.png" width="49%" alt="Purge Uninstaller in List View with data size and action buttons">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-treemap-dark.png" width="49%" alt="Purge Everything Else squarified treemap disk map">
  <img src="./Assets/readme/screenshot-settings-dark.png" width="49%" alt="Purge Settings View with System, Light, Dark themes and bilingual switcher">
</p>

---

## What is Purge?

**Purge** is a fast, open-source, native **WinUI 3** disk space analyzer, system cache cleaner, and developer artifact cleaner for **Windows 11 and Windows 10**. It inspects all your local drives (`C:`, `D:`, `E:`, or all drives combined) and breaks down candidate files into five categories—paired with an interactive squarified treemap of everything else on your PC.

Every item displays a plain-language explanation of what it is and what happens after you clean it. **Cleaned files are sent to the Windows Recycle Bin by default.** Moving files to the Recycle Bin does not immediately free disk space. Optional permanent emptying requires explicit activation and also removes older Recycle Bin contents within the selected disk scope.

---

## Why Purge is Different

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 3-stage safety architecture: Multi-Drive Parallel Scan, Allowlist and Safety Guard, and Recycle Bin Shell API">
</p>

| Principle | How Purge Enforces It |
| :--- | :--- |
| **Recycle Bin by Default** | Uses native Windows Shell `SHFileOperationW` (`FOF_ALLOWUNDO`) so cleaned caches, build folders, and leftovers can be restored at any time. |
| **Strict Allowlist Policy** | Only verified cache locations in [`windows-cache-catalog.json`](./Resources/windows-cache-catalog.json) are eligible for one-click safe cleaning. Browser passwords, cookies, sessions, and SSH/GPG keys are never touched. |
| **Multi-Drive Scanning & Bar** | Scan all fixed and removable volumes (`All drives`) at once or switch with single-click pills between individual drives (`C:`, `D:`, `E:`). |
| **Developer-First Intelligence** | Finds global package caches (`npm`, `pnpm`, `Yarn`, `Bun`, `NuGet`, `Cargo`, `pip`, `uv`, `Gradle`, `Go`, `JetBrains`, `VS Code`, `Cursor`) and project build artifacts (`node_modules`, `target`, `.next`, `.nuxt`, `.venv`, Android AVDs, and AI worktree folders for review). Registered, modified, or unverifiable Git worktrees are protected. |
| **App Uninstaller with Icons** | Native high-res app icon extraction (83+ branded apps catalogue + Windows Registry + Start Menu shims), Grid (`[ ⊞ ]`) and List (`[ ≡ ]`) view switcher, dynamic sorting (`Largest`, `Smallest`, `Name A-Z`), and a review sheet that launches the registered Windows uninstaller. |
| **Background System Tray** | Minimizes smoothly to the Windows taskbar system notification tray (`Shell_NotifyIconW`) for quick access and background cleanup monitoring. |
| **Cloud & Reparse-Point Safe** | Never traverses NTFS junctions/symlinks during sizing and detects OneDrive cloud-only files (`FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS`) with one-click local cache eviction (`attrib +U -P`). |
| **Privacy & Language** | Local cleanup and no telemetry. Choose **English / Français / 简体中文** in Settings. Adaptive **Dark / Light / System** themes. |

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

## Modules and Squarified Treemap

1. **Overview & disk map** — High-contrast Okabe-Ito 7-segment storage bar across your drives. **Explore disk space** opens a read-only squarified treemap with the categories *Managed in apps*, *Your files*, *App profiles and data*, and *Managed by Windows*.
2. **App Caches** — Browser caches (Chrome, Edge, Brave, Opera, Firefox), DirectX & GPU shader caches (NVIDIA, AMD, Intel), Windows Temp & WER reports, Discord, Slack, Teams, Figma, Notion, Spotify, Steam, Adobe Media Cache, and staged Electron updaters.
3. **Dev Tools** — Global toolchain caches, stale project build artifacts filterable by age (`All`, `> 30d`, `> 90d`, `> 180d`), Android Studio AVDs, and AI agent worktree folders (`.claude/worktrees`, `.cursor/worktrees`, `.codex/worktrees`) with Git registration and dirty-status protection.
4. **Large Files, AI Models & Duplicates** — Multi-threaded scanner (`>= 5 MB`) with category filters (*Videos*, *Archives*, *Disk Images*, *Virtual Machines*, *AI Models* like Ollama/LM Studio/Hugging Face `.gguf`/`.safetensors`, *OneDrive*, and two-stage partial+SHA-256 *Duplicates* with **Keep One of Each**).
5. **Uninstaller, Orphaned Leftovers & CLI Tools** — Inspects installed desktop apps with native icon extraction, offers Grid (`AppTile`) and List (`AppListRow`) view switching, dynamic sorting, detects orphaned `%APPDATA%` / `%LOCALAPPDATA%` folders, lists standalone CLI binaries in `.cargo\bin`, `go\bin`, `.dotnet\tools`, and `scoop\shims`, and features an interactive safety review sheet sending leftovers to the Recycle Bin.
6. **Startup Apps & System Maintenance** — Inspect user and system startup entries, Startup-folder shortcuts, and packaged startup tasks. Toggle supported entries in place. Windows requests administrator permission for system-wide changes when needed. The scan skips Startup folders on UNC paths or mapped network drives. Registry entries that point to network targets stay listed with a generic icon, and the scanner skips reading those targets.

### Cleanup review and results

When you select personal temporary files (`%TEMP%`) for manual cleanup, the confirmation dialog checks files individually. It shows the scanned size, the estimated count and size of files to move to the Recycle Bin, and what is expected to stay. The progress panel shows the current stage and the number of targets processed. Cleanup results and history let you see why items were kept or skipped.

---

## Download or Build from Source

### Option 1 — Windows Installers (`Setup.exe`)

Sign in to GitHub with an account that has access to [this repository's Releases](https://github.com/halerose/qingli/releases). Open the latest release and choose the installer for your device under **Assets**.

If you are on v1.0.15, manually install [v1.1.0](https://github.com/halerose/qingli/releases/tag/v1.1.0) to restore in-app updates. Then open **About → GitHub access** and save a fine-grained GitHub token restricted to `halerose/qingli` with **Contents: Read-only**. With access configured, the app checks the repository's latest stable release at startup by default. You choose when to download and restart to install.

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
| `--scheduled-clean` | Background mode registered by Windows Task Scheduler (`PurgeSafeCleanup`). Respects the selected drives and exclusions. Eligible targets may include personal temporary files (`%TEMP%`) and global developer caches. Files go to the Recycle Bin by default. If automatic emptying is enabled and items were moved, it permanently empties the Recycle Bin in the selected scope, including older items. |
| `--selftest` | Runs an automated end-to-end verification pass across all scanners, tabs, themes, and languages, then exits with code `0`. |

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + R` | Scan current category |
| `Ctrl + Shift + R` | Scan all categories across active drives |
| `Ctrl + 1` … `Ctrl + 5` | Jump between *Overview*, *App Caches*, *Dev Tools*, *Large Files*, and *Uninstaller* |

---

## License

Released under the [MIT License](./LICENSE).
