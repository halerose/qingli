<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge：安全整理 Windows 电脑的磁盘空间">
</p>

<p align="center">
  <a href="./README.md">English</a> · <a href="./README.fr.md">Français</a> · <strong>简体中文</strong> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ 从 GitHub Releases 下载</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64%20%26%20ARM64)-6B4DE6?style=flat-square" alt="平台：Windows 10/11">
  <img src="https://img.shields.io/badge/UI-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="界面：WinUI 3 和 .NET 10">
  <img src="https://img.shields.io/badge/Safety-Recycle%20Bin%20First-1F7A35?style=flat-square" alt="安全：默认移入回收站">
  <img src="https://img.shields.io/badge/Privacy-No%20Telemetry-2E2D2B?style=flat-square" alt="隐私：无遥测">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-MIT-ECEAE6?style=flat-square" alt="许可证：MIT"></a>
</p>

---

## 界面预览

以下截图展示英文界面；Purge 也支持简体中文。

<p align="center">
  <img src="./Assets/readme/screenshot-overview-dark.png" width="100%" alt="深色模式下的 Purge 总览，显示多磁盘存储情况">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-overview-light.png" width="49%" alt="浅色模式下的 Purge 总览">
  <img src="./Assets/readme/screenshot-devtools-dark.png" width="49%" alt="Purge 开发工具页面">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-uninstaller-grid-dark.png" width="49%" alt="应用卸载页面的网格视图">
  <img src="./Assets/readme/screenshot-uninstaller-list-dark.png" width="49%" alt="应用卸载页面的列表视图">
</p>

<p align="center">
  <img src="./Assets/readme/screenshot-treemap-dark.png" width="49%" alt="Purge 磁盘空间地图">
  <img src="./Assets/readme/screenshot-settings-dark.png" width="49%" alt="Purge 设置页面">
</p>

---

## Purge 是什么？

**Purge** 是一款开源的 Windows 10/11 磁盘空间分析和清理工具，使用原生 **WinUI 3** 界面。它可以检查本地磁盘上的应用缓存、开发产物和其他文件，并用磁盘地图展示空间分布。

每个项目都有说明，帮助你了解它是什么以及清理后的影响。**默认情况下，清理的文件会移入 Windows 回收站。**移入回收站不会立即释放磁盘空间。永久清空回收站需要明确开启，也会删除所选磁盘回收站中原有的项目。

---

## Purge 的特点

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 安全流程：多磁盘扫描、允许列表和回收站">
</p>

| 特点 | 说明 |
| :--- | :--- |
| **默认移入回收站** | 使用 Windows Shell 的 `SHFileOperationW`（`FOF_ALLOWUNDO`）移动清理项目，方便在回收站中恢复。 |
| **严格的允许列表** | 只有 [`windows-cache-catalog.json`](./Resources/windows-cache-catalog.json) 中经过核实的缓存位置才符合一键安全清理条件。浏览器密码、Cookie、会话和 SSH/GPG 密钥不属于清理目标。 |
| **多磁盘扫描** | 可同时扫描固定和可移动磁盘，或选择单个磁盘，如 `C:`、`D:`、`E:`。 |
| **开发者工具** | 查找 `npm`、`pnpm`、Yarn、Bun、NuGet、Cargo、pip、uv、Gradle、Go、JetBrains、VS Code 和 Cursor 等缓存，以及 `node_modules`、`target`、`.next`、`.nuxt`、`.venv`、Android AVD 和 AI 工作树等需检查的项目。已注册、已修改或无法核实的 Git 工作树会受到保护。 |
| **应用卸载** | 提取应用图标，提供网格和列表视图、排序与确认页面，并调用 Windows 中登记的卸载程序。 |
| **通知区域** | 可最小化到 Windows 通知区域，方便重新打开或在后台查看清理情况。 |
| **云文件和重解析点** | 计算大小时不遍历 NTFS 联接点和符号链接；识别 OneDrive 仅联机文件，并可释放文件的本地副本。 |
| **隐私和语言** | 清理在本地进行，无遥测；界面支持 English、Français 和简体中文，以及深色、浅色和跟随系统的主题。 |

---

## 与其他 Windows 清理工具比较

| 功能 | **Purge** | CCleaner | BleachBit | WinDirStat / WizTree | `npkill` |
| :--- | :---: | :---: | :---: | :---: | :---: |
| 默认移入回收站 | **是** | 否 | 否 | 手动 | 否（`rm -rf`） |
| 开发缓存及 `node_modules` / `target` / `NuGet` | **是** | 否 | 部分支持 | 手动 | 仅 `node_modules` |
| 本地 AI 模型（Ollama、LM Studio、Hugging Face `.gguf`） | **是** | 否 | 否 | 手动 | 否 |
| 矩形树图磁盘可视化 | **是** | 否 | 否 | 是 | 否 |
| SHA-256 重复文件查找 | **是** | 付费 | 否 | 否 | 否 |
| 孤立的 `%APPDATA%` 残留检测 | **是** | 否 | 否 | 否 | 否 |
| 应用图标提取和确认页面 | **是** | 否 | 否 | 否 | 否 |
| 多磁盘选择 | **是** | 部分支持 | 否 | 是 | 否 |
| 通知区域后台运行 | **是** | 是（广告软件） | 否 | 否 | 否 |
| 开源、无广告、无遥测 | **是（MIT）** | 否 | 是 | 是 / 否 | 是 |

---

## 功能模块和磁盘地图

1. **总览和磁盘地图** — 使用七段存储条显示磁盘空间。在侧栏选择 **总览**，滚动到页面底部并点击 **浏览磁盘空间**，即可打开只读矩形树图。地图展示磁盘空间分布，包括由应用管理、个人文件、应用配置与数据和由 Windows 管理的部分。
2. **应用缓存** — 检查浏览器、DirectX 和 GPU 着色器、Windows 临时文件与错误报告，以及 Discord、Slack、Teams、Figma、Notion、Spotify、Steam、Adobe Media Cache 和待处理的 Electron 更新程序等缓存。
3. **开发工具** — 检查全局工具链缓存和过期构建产物，可按时间筛选；也检查 Android Studio AVD 和 AI 代理工作树目录（`.claude/worktrees`、`.cursor/worktrees`、`.codex/worktrees`），并保护已注册、已修改或无法核实的 Git 工作树。
4. **大文件、AI 模型和重复文件** — 多线程扫描至少 5 MB 的文件，可按视频、压缩包、磁盘映像、虚拟机、AI 模型和 OneDrive 等类别筛选；重复文件通过部分内容和 SHA-256 两阶段检查，可选择每组保留一份。
5. **应用卸载、残留和命令行工具** — 查看已安装应用及其图标，检查 `%APPDATA%` 和 `%LOCALAPPDATA%` 中孤立的残留文件夹，并列出 `.cargo\bin`、`go\bin`、`.dotnet\tools` 和 `scoop\shims` 中的独立命令行工具。清理残留前可先检查确认。
6. **启动项和系统维护** — 查看用户及系统启动项、启动文件夹快捷方式和打包应用的启动任务，并切换受支持的项目。需要时 Windows 会为系统范围的更改请求管理员权限。扫描会跳过 UNC 路径或映射网络驱动器上的启动文件夹；指向网络目标的注册表项仍会显示通用图标，但不会读取目标。

### 清理前后能看到什么

手动清理个人临时文件（`%TEMP%`）时，确认窗口会逐个检查文件，显示扫描到的大小、预计移入回收站的数量和大小，以及预计保留的内容。清理面板会显示进行中的阶段和已处理的目标数。清理结果和清理历史都可以按原因查看未清理项。

---

## 下载或从源码构建

### 方式一：Windows 安装程序（`Setup.exe`）

此仓库为私有仓库。请使用有权访问仓库的 GitHub 账号登录，从 [最新正式版](https://github.com/halerose/qingli/releases/latest) 下载适合设备架构的安装程序，并使用随附的 `SHA256SUMS.txt` 核对文件。

| 架构 | 安装程序文件名 | 适用设备 |
| :--- | :--- | :--- |
| **x64（64 位）** | `Purge-<版本号>-win-x64-Setup.exe` | Intel 和 AMD 64 位 Windows 10/11 电脑 |
| **ARM64** | `Purge-<版本号>-win-arm64-Setup.exe` | Windows on ARM 设备，如 Snapdragon X Elite / Plus 和 Surface Pro |
| **x86（32 位）** | `Purge-<版本号>-win-x86-Setup.exe` | 32 位 Windows 10 电脑和虚拟机 |

从 v1.0.15 升级时，需要先手动下载并安装一次 [v1.1.0](https://github.com/halerose/qingli/releases/tag/v1.1.0)。升级已有安装时，在 Windows 通知区域右键单击 Purge 图标，选择 **退出 Purge**，然后运行相同架构和安装范围（当前用户或所有用户）的安装程序。安装程序会沿用原安装目录。设置和清理历史保存在 `%LOCALAPPDATA%\Purge`。

要使用应用内更新，在 Purge 中打开 **关于 → GitHub 访问**，保存一个仅限 `halerose/qingli` 仓库、具有 **Contents: Read-only** 权限的 GitHub 细粒度令牌。配置访问权限后，应用默认在启动时检查仓库的最新稳定版；何时下载和重启安装由你决定。

### 方式二：从源码构建

- **Windows 10**（版本 19041 或更高）或 **Windows 11**（x64 或 ARM64）
- **.NET 10 SDK**（`10.0.100` 或更高）
- 有权访问此私有仓库的 GitHub 账号

```powershell
# 克隆仓库
git clone https://github.com/halerose/qingli.git
cd qingli

# 还原依赖并构建（x64）
dotnet build PurgeWin.csproj -p:Platform=x64

# 启动 Purge
dotnet run --project PurgeWin.csproj -p:Platform=x64
```

### 命令行参数

| 参数 | 说明 |
| :--- | :--- |
| 不带参数 | 启动 WinUI 3 桌面界面。 |
| `--scheduled-clean` | 计划任务使用的无界面模式。按所选磁盘和排除项清理符合条件的安全缓存，其中可能包括 `%TEMP%` 个人临时文件和全局开发缓存。默认移入回收站。若已开启清理后清空回收站，移入项目后会永久清空所选范围的回收站，包括原有项目。 |
| `--selftest` | 运行自动自检，扫描部分模块并切换页面、主题和语言，然后关闭。 |

---

## 键盘快捷键

| 快捷键 | 操作 |
| :--- | :--- |
| `Ctrl + R` | 扫描当前页面；在部分页面会扫描全部类别。 |
| `Ctrl + Shift + R` | 扫描当前磁盘范围内的全部类别。 |
| `Ctrl + 1` … `Ctrl + 5` | 依次切换到总览、应用缓存、开发工具、大文件和应用卸载。 |

---

## 许可证

基于 [MIT 许可证](./LICENSE)发布。
