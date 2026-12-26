<p align="center">
  <img src="./Assets/readme/hero.svg" width="100%" alt="Purge：安全整理 Windows 电脑的磁盘空间">
</p>

<p align="center">
  <a href="./README.md">English</a> · <a href="./README.fr.md">Français</a> · <strong>简体中文</strong> · <a href="https://github.com/halerose/qingli/releases"><strong>⬇ 从 GitHub Releases 下载</strong></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64%2C%20ARM64%2C%20x86)-6B4DE6?style=flat-square" alt="平台：Windows 10/11">
  <img src="https://img.shields.io/badge/UI-WinUI%203%20%C2%B7%20.NET%2010-2E2D2B?style=flat-square" alt="界面：WinUI 3 和 .NET 10">
  <img src="https://img.shields.io/badge/Safety-Recycle%20Bin%20First-1F7A35?style=flat-square" alt="安全：默认移入回收站">
  <img src="https://img.shields.io/badge/Privacy-No%20Telemetry-2E2D2B?style=flat-square" alt="隐私：无遥测">
  <a href="./LICENSE"><img src="https://img.shields.io/badge/License-MIT-ECEAE6?style=flat-square" alt="许可证：MIT"></a>
</p>

---

## 查看磁盘占用

截图使用示例数据。

1. 在 **总览** 中选择磁盘。刻度条显示已用空间和可用空间。默认设置下，**预计可安全清理** 显示符合安全清理规则的文件总大小。文件移入回收站后仍会占用磁盘空间。

   ![Purge 总览中的磁盘选择和已用、可用空间](./Assets/readme/screenshot-overview-zh.png)

2. 在侧栏的 **审阅** 分组中选择 **磁盘地图**。选择文件夹图块，查看该文件夹内的空间分布。

   ![审阅分组中选中的磁盘地图，地图上方有搜索框和分类筛选](./Assets/readme/screenshot-treemap-zh.png)

3. 如果地图中出现 **其他项目**，选择该图块可查看合并的小文件和文件夹。把鼠标放在图块上可预览。

---

## Purge 是什么？

**Purge** 是一款开源的 Windows 10/11 磁盘空间分析和清理工具，使用原生 **WinUI 3** 界面。它可以检查所有本地磁盘和可移动磁盘（`C:`、`D:`、`E:` 或全部磁盘），在总览中汇总应用缓存、开发工具、大文件、OneDrive、已安装应用及残留、启动项和维护等情况，并提供独立的磁盘地图来浏览所选磁盘的文件夹大小分布。

每个项目都有说明，帮助你了解它是什么以及清理后的影响。**默认情况下（谨慎模式），清理的文件会移入 Windows 回收站。** 主内容区顶部的分段开关可按本次会话启用**安全模式**：仅在单独确认不可逆删除后，才直接永久删除编译期正面白名单内的安全缓存，不进入回收站；谨慎模式绝不调用永久删除。大文件、OneDrive、应用卸载、托盘快速清理、首次引导和定时清理在两档下都只走回收站。移入回收站不会立即释放磁盘空间。清空回收站始终是单独的手动操作；谨慎模式清理结果页中的**清空回收站释放空间**仅在本次结果确实移入项目时出现，并且只绑定该结果记录的目标卷根。结果和清理历史会分别显示估算的逻辑大小与目标盘可用空间的实测变化（受并发写入、压缩和延迟释放影响）。

---

## Purge 的特点

<p align="center">
  <img src="./Assets/readme/architecture.svg" width="100%" alt="Purge 安全流程：多磁盘扫描、允许列表和回收站">
</p>

| 特点 | 说明 |
| :--- | :--- |
| **默认移入回收站** | 普通文件清理默认移入 Windows 回收站。旧的 **清理后清空回收站** 设置已退役；清空回收站始终需要单独手动操作。托盘快速清理、首次引导和定时清理只会移入回收站，绝不会永久删除或清空回收站。 |
| **可选的本次会话安全模式** | 顶部双段开关可按本次会话启用安全模式。仅在明确确认不可逆删除（弹窗默认取消）后，才永久删除编译期正面白名单内的安全缓存；确认前会列出白名单项目和被策略跳过的项目。谨慎模式绝不引用永久删除引擎，大文件、OneDrive、应用卸载、托盘、首次引导和计划任务在两档下都只走回收站。 |
| **严格的允许列表** | 一键安全清理只处理 [`windows-cache-catalog.json`](./Resources/windows-cache-catalog.json) 中标记为「可安全清理」的条目（不含仅手动清理的显卡和 DirectX 着色器缓存）以及标记为安全的全局开发缓存；清理其他受支持的项目时，请先核对再确认。缓存目录只包含缓存路径，Purge 还会保护已知的凭据存储位置和 SSH/GPG 密钥目录。 |
| **多磁盘扫描** | 可同时扫描全部固定和可移动磁盘，也可在 **总览** 或 **磁盘地图** 等扫描页面切换到单个磁盘。所选范围用于扫描结果、清理和 Purge 内的回收站操作。 |
| **开发者工具** | 查找 `npm`、`pnpm`、Yarn、Bun、NuGet、Cargo、pip、uv、Gradle、Go、Composer、Playwright、JetBrains、VS Code 和 Cursor 等全局缓存，以及 `node_modules`、`target`、`.next`、`.nuxt`、`.svelte-kit`、`.astro`、`.turbo`、`.venv`、`.gradle`、`.pytest_cache` 等项目产物，还有 Android AVD 和 AI 工作树。已注册、已修改或无法核实的 Git 工作树会受到保护。 |
| **应用卸载** | 从注册表、安装目录、开始菜单快捷方式及 83 个品牌图标的回退目录中提取应用图标，提供网格和列表视图、排序、搜索、单个或批量卸载，并在确认页面调用应用登记的 Windows 卸载程序，可按需清理精确匹配的残留。 |
| **通知区域** | 关闭主窗口后 Purge 会继续驻留在 Windows 通知区域，可快速打开、扫描、清理安全项目、处理回收站或进入主要页面；快速安全清理只会移入回收站，没有有效扫描结果时会打开主窗口等待扫描。需要在托盘菜单中选择「退出 Purge」。 |
| **云文件和重解析点** | 计算大小时不遍历 NTFS 联接点和符号链接；识别 OneDrive 仅联机文件，并可释放文件的本地副本。 |
| **隐私和语言** | 清理在本地进行，不发送遥测。Purge 通过 GitHub 检查和下载更新。界面支持 English、Français 和简体中文，以及跟随系统、浅色和深色主题。 |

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

1. **总览和磁盘地图** — **总览** 汇总磁盘占用和各类别的估算大小。**磁盘地图** 用只读矩形图展示已扫描的文件和文件夹，支持搜索和分类筛选。
2. **应用缓存** — 检查浏览器（Chrome、Edge、Brave、Opera、Vivaldi、Arc、Zen、Firefox）、DirectX 与显卡驱动着色器（仅手动清理）、Windows 临时文件、Windows 更新下载缓存、Internet 缓存、崩溃转储与错误报告，以及 Discord、Slack、Teams、Figma、Notion、Spotify、Steam、Adobe Media Cache、Zoom、CapCut、DaVinci Resolve、Canva、Telegram、Postman、Insomnia 和待处理的 Electron 更新程序等缓存。可按 **全部**、**可安全清理**、**请先核对** 和 **仅手动清理** 筛选。
3. **开发工具** — 检查全局工具链缓存（npm、pnpm、Yarn、Bun、NuGet、pip、uv、Cargo、Gradle、Go、Composer、Playwright、JetBrains、VS Code、Cursor），项目构建产物（例如 `node_modules`、`target`、`.next`、`.nuxt`、`.svelte-kit`、`.astro`、`.turbo`、`.venv`、`.gradle`、`.pytest_cache`），Android Studio AVD，以及 AI 代理工作树目录（`.cursor/worktrees`、`.codex/worktrees`、`.claude/worktrees`）。Git 报告为已注册、有修改或无法核实的工作树会受到保护。项目产物的最小存放时间可在 **设置 → 项目构建产物的存放时间** 中选择（**所有项目**、**超过 30 天**、**超过 90 天**、**超过 180 天**）。页面可按 **全部**、**全局缓存**、**开发项目**、**Android 模拟器** 和 **AI 工作树** 筛选。
4. **大文件、AI 模型和重复文件** — 后台扫描常见用户文件夹和非系统磁盘上的文件夹（默认至少 5 MB，大小阈值可选 `> 5 MB`、`> 50 MB`、`> 250 MB`、`> 1 GB`，时间筛选可选 **不限时间**、**超过 30 天**、**超过 90 天**、**超过 1 年**）。类别包括视频、音频、图片、文档、压缩包、磁盘映像、虚拟机、AI 模型（Ollama、LM Studio、Hugging Face、GPT4All、Jan）、OneDrive 和重复文件。重复文件先按大小分组，再比对部分指纹，最后校验完整 SHA-256；可使用 **每组保留一份**，移入回收站前还会与保留副本再次核对。
5. **应用卸载、残留和命令行工具** — 查看已安装应用及其图标，提供网格和列表视图、排序、搜索以及单个或批量卸载；检查 `%LOCALAPPDATA%` 和 `%APPDATA%` 中可能孤立的残留文件夹；列出通过 **Scoop**（`~\scoop\apps`）、**npm 全局**（`%APPDATA%\npm\node_modules`）、**pipx**（`~\.local\pipx\venvs`）和 **uv**（`%APPDATA%\uv\tools`）安装的工具，并在调用登记的卸载程序或把所选残留和工具移入回收站前显示确认页面。
6. **优化：启动应用与系统维护** — **优化** 页面包含两个标签页。**启动应用** 检查用户和系统启动项、启动文件夹快捷方式和打包应用的启动任务；受支持的项目可原地切换，系统范围的更改会由 Windows 请求管理员权限。扫描会跳过 UNC 路径或映射网络驱动器上的启动文件夹；指向网络目标的注册表项仍会显示通用图标，但不会读取目标。**系统维护** 提供安全的维护任务：**清空 Windows DNS 缓存**、**刷新文件资源管理器缩略图缓存**、**清理 Microsoft Store 本地缓存** 和 **清理过期的应用更新包**。
7. **OneDrive** — 检测到 OneDrive 文件夹时，侧栏会显示 **OneDrive** 页面。它列出至少 1 MB 的 OneDrive 文件，并分为 **本机**、**仅联机** 和 **始终保留** 状态，显示本机、始终保留和仅联机的空间占比；可将所选本机文件设为仅联机（`attrib +U -P`）以释放空间而不从 OneDrive 删除，也可将所选文件移入回收站。

### 设置与自动化

- **外观与语言** — 跟随系统、浅色或深色主题；English、Français 或简体中文。侧栏还提供快速切换主题和语言的按钮。侧栏、磁盘选择、子页签和开关采用液态玻璃效果。切换、按压和菜单展开动效跟随 Windows 动画设置。
- **自动化与项目** — 随 Windows 启动、定时安全清理（关闭、每周、每月或每季度；通过任务计划程序 `PurgeSafeCleanup` 运行 `--scheduled-clean`）、项目构建产物的存放时间（**所有项目**、**超过 30 天**、**超过 90 天**、**超过 180 天**）、启动时检查更新，以及由开发工具扫描的自定义项目文件夹。
- **回收站** — 清理默认（谨慎模式）将项目移入回收站。安全模式仅在本次会话中可选启用，只会在单独确认后永久删除白名单内的安全缓存；扫描或清理期间禁止切档，切档会清空过滤与选择状态。**回收站管理** 菜单可打开 Windows 回收站、恢复项目，或在确认后手动清空所选范围。安全模式下应用缓存页禁用「清理前确认」页签并排除非白名单行，开发工具页仅允许白名单内的全局缓存；大文件、OneDrive 和应用卸载页仍保持回收站或官方卸载语义。旧的 **清理后清空回收站** 选项已退役；升级后旧设置文件中的该已退役键会被忽略，其他设置项保持不变，绝不会触发自动清空或永久删除。
- **清理历史** — 保留最近 100 次清理记录，并分别记录估算的逻辑大小和目标盘可用空间的实测变化（若可测量），还可按原因重新打开仍留在原处、跳过或失败的项目明细。每份明细列表最多保留 50 条，例如已移动、跳过或失败的项目。
- **排除的文件夹与维护** — 管理已排除的路径。**卸载 Purge…** 会移除启动项和计划任务，并将 Purge 的本地数据移入回收站。如需移除已安装的程序，请使用 Windows 的应用卸载功能。

### 清理前后能看到什么

手动清理个人临时文件（`%TEMP%`）时，确认窗口会逐个检查文件，显示扫描到的大小、预计移入回收站的数量和大小，以及预计保留的内容。安全模式则显示单独的不可逆确认弹窗，默认取消，以克制的琥珀警告（绝不使用绿色）并列出白名单项目及被策略跳过的项目。清理面板会显示进行中的阶段和已处理的目标数，区分移入回收站与永久删除。结果窗口分别报告已移入或已永久删除、跳过和未清理的项目，并分别显示估算逻辑大小或已删除逻辑大小与目标盘可用空间的实测变化（受并发写入、压缩和延迟释放影响）；谨慎模式结果在确认移入或存在部分不确定时，还会紧邻展示诚实恢复提示与**清空回收站释放空间**按钮，仅绑定本次结果记录的目标卷根，确认前冻结卷身份并在执行前逐卷复核。安全模式结果不显示该清空回收站按钮。**查看未清理项** 会按原因归类保留的项目，清理历史保留最近 100 次记录。

---

## 下载或从源码构建

### 方式一：Windows 安装程序（`Setup.exe`）

从 [最新正式版](https://github.com/halerose/qingli/releases/latest) 下载适合设备架构的安装程序，并使用随附的 `SHA256SUMS.txt` 核对文件。各版本的改动见 [发行说明](./docs/releases/)。

| 架构 | 安装程序文件名 | 适用设备 |
| :--- | :--- | :--- |
| **x64（64 位）** | `Purge-<版本号>-win-x64-Setup.exe` | Intel 和 AMD 64 位 Windows 10/11 电脑 |
| **ARM64** | `Purge-<版本号>-win-arm64-Setup.exe` | Windows on ARM 设备，如 Snapdragon X Elite / Plus 和 Surface Pro |
| **x86（32 位）** | `Purge-<版本号>-win-x86-Setup.exe` | 32 位 Windows 10 电脑和虚拟机 |

如果旧版提示需要 GitHub 令牌，可以手动安装最新正式版。退出正在运行的 Purge 后，运行相同架构和安装范围（当前用户或所有用户）的安装程序。安装程序会沿用原安装目录。设置和清理历史保存在 `%LOCALAPPDATA%\Purge`。

从 v2.0.1 起，Purge 可以直接检查和下载公开仓库的更新，无需 GitHub 令牌。应用默认在启动时检查最新正式版。何时下载和重启安装由你决定。

### 方式二：从源码构建

- **Windows 10**（版本 19041 或更高）或 **Windows 11**（x64 或 ARM64）
- **.NET 10 SDK**（`10.0.100` 或更高）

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
| `--scheduled-clean` | 计划任务使用的无界面模式。按所选磁盘和排除项清理符合条件的安全缓存，其中可能包括 `%TEMP%` 个人临时文件和全局开发缓存。文件始终只会移入回收站，绝不会自动清空回收站。 |
| `--selftest` | 运行自动冒烟检查：扫描应用缓存、开发工具、应用卸载和磁盘地图，依次切换到每个页面，切换浅色和深色主题、英语和法语，然后以退出码 `0` 关闭。 |

---

## 键盘快捷键

| 快捷键 | 操作 |
| :--- | :--- |
| <kbd>Ctrl</kbd>+<kbd>R</kbd> | 扫描当前页面：应用缓存、开发工具、大文件和应用卸载会重新扫描对应类别；磁盘地图会刷新当前文件夹；其他页面会扫描全部类别。 |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> | 扫描当前磁盘范围内的全部类别。 |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> 至 <kbd>Ctrl</kbd>+<kbd>5</kbd> | 依次切换到总览、应用缓存、开发工具、大文件和应用卸载。 |

---

## 许可证

基于 [MIT 许可证](./LICENSE)发布。
