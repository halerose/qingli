# 模块与代码索引

主要模块到代码位置的快速索引。完整清单可用 `git ls-files` 查看；规则见 [DISKS-AND-RECYCLE-BIN.md](./DISKS-AND-RECYCLE-BIN.md) 与 [UPDATES.md](./UPDATES.md)。

## 入口、主窗口与页面

- 进程入口、命令行参数、单实例与退出协调：`Program.cs`、`App.xaml`、`App.xaml.cs`、`Services/AppExitCoordinator.cs`
- 主窗口、侧栏 / 更多菜单、模式开关与快捷键：`Views/MainWindow.xaml`、`Views/MainWindow.xaml.cs`、`Views/MainWindow+Animation.cs`、`Views/MainWindow+SelfTest.cs`、`Views/MainWindow+Update.cs`、`Views/MainWindow+RecycleBin.cs`
- 清理首页（Clean）与磁盘范围：`Views/OverviewView.xaml`、`Views/OverviewView.xaml.cs`、`Views/OverviewView+Drives.cs`、`Controls/DriveScopeBar.xaml`、`Controls/DriveScopeBar.xaml.cs`
- 应用缓存：`Views/AppCachesView.xaml`、`Views/AppCachesView.xaml.cs`
- 开发工具：`Views/DevToolsView.xaml`、`Views/DevToolsView.xaml.cs`
- 大文件：`Views/LargeFilesView.xaml`、`Views/LargeFilesView.xaml.cs`
- OneDrive：`Views/OneDriveView.xaml`、`Views/OneDriveView.xaml.cs`
- 应用卸载：`Views/UninstallerView.xaml`、`Views/UninstallerView.xaml.cs`、`Views/UninstallReviewDialog.cs`
- 磁盘地图：`Views/EverythingElseView.xaml`、`Views/EverythingElseView.xaml.cs`、`Views/EverythingElseView+Map.cs`、`Views/EverythingElseView+Navigation.cs`
- 优化与启动：`Views/OptimizationView.xaml`、`Views/OptimizationView.xaml.cs`
- 设置、关于与首次引导：`Views/SettingsView.xaml`、`Views/SettingsView.xaml.cs`、`Views/SettingsView+Actions.cs`、`Views/AboutView.xaml`、`Views/AboutView.xaml.cs`、`Views/OnboardingOverlay.xaml`、`Views/OnboardingOverlay.xaml.cs`、`Views/UpdatePresentation.cs`
- 进度、确认与结果界面：`Controls/CleanProgressFlyout.xaml`、`Controls/CleanProgressFlyout.xaml.cs`、`Views/DeletionConfirmDialog.cs`、`Views/CelebrationOverlay.xaml`、`Views/CelebrationOverlay.xaml.cs`、`Views/UncleanedItemsDialog.cs`、`Views/ConfirmationGuard.cs`、`Views/ConfirmationGuard+Store.cs`
- 应用状态：`ViewModels/PurgeStore.cs`、`ViewModels/PurgeStore+Cleaning.cs`、`ViewModels/PurgeStore+SafeClean.cs`、`ViewModels/PurgeStore+Modes.cs`、`ViewModels/PurgeStore+Drives.cs`、`ViewModels/PurgeStore+Filter.cs`、`ViewModels/PurgeStore+CleanState.cs`、`ViewModels/PurgeStore+ScopeCache.cs`、`ViewModels/PurgeStore+ScanBatch.cs`、`ViewModels/PurgeStore+Admission.cs`、`ViewModels/PurgeStore+OperationGate.cs`、`ViewModels/PurgeStore+Duplicates.cs`、`ViewModels/PurgeStore+OneDrive.cs`、`ViewModels/PurgeStore+Optimization.cs`、`ViewModels/PurgeStore+RecycleBin.cs`、`ViewModels/PurgeStore+ResultTrash.cs`、`ViewModels/PurgeStore+Uninstall.cs`

## 扫描、规则与数据模型

- 缓存目录与扫描：`Resources/windows-cache-catalog.json`、`Services/CacheCatalog.cs`、`Services/CacheScanner.cs`、`Models/CacheItem.cs`、`Models/Safety.cs`
- 开发工具：`Services/DevCatalogRules.cs`、`Services/DevScanner.cs`、`Services/GitWorktreeInspector.cs`、`Models/DevModels.cs`、`Models/DevGroups.cs`、`Models/DevSelection.cs`
- 大文件、AI 模型与重复文件：`Services/LargeFileScanner.cs`、`Services/DuplicateAndAiScanner.cs`、`Services/DuplicateCheck.cs`、`Services/DuplicateFileVerifier.cs`、`Models/LargeFileModels.cs`、`Models/LargeFileCategory.cs`、`Models/LargeFileDisplay.cs`
- OneDrive：`Services/OneDriveScanner.cs`、`Models/OneDriveModels.cs`
- 应用卸载与残留：`Services/UninstallScanner.cs`、`Services/UninstallScanner.Registry.cs`、`Services/UninstallCommand.cs`、`Models/UninstallModels.cs`、`Models/UninstallLeftoverRules.cs`
- 磁盘地图数据：`Services/EverythingElseScanner.cs`、`Services/FolderExplorer.cs`、`Models/FolderEntry.cs`、`Models/TreemapModels.cs`
- 跨会话写入互斥、卷读租与退出排空：`Services/VolumeIoGate.cs`、`Services/SystemIntegration.cs`、`Services/AppExitCoordinator.cs`、`Views/MainWindow.xaml.cs`。其中 `VolumeReadSet` 保存冻结卷身份，`ReadPathPins` 负责 Git 与图标的逐级句柄核验。按卷补扫及快照恢复见 `ViewModels/PurgeStore+ScanBatch.cs` 和 `ViewModels/PurgeStore+ScopeCache.cs`，隔离验证见 `Tests/VolumeGateProbe.cs`。
- 通用路径、大小与保护：`Services/PathScope.cs`、`Services/PathExpander.cs`、`Services/FolderSizing.cs`、`Services/DeletionSafetyPolicy.cs`、`Services/RunningAppDetector.cs`、`Services/VolumeIoGate.cs`

## 清理执行、安全模式与分账

- 谨慎模式回收与适配器：`Services/FileDeleter.cs`、`Services/FileDeleter+Temporary.cs`、`Services/CarefulRecycleAdapter.cs`、`Services/RecycleBin.cs`、`Services/RecycleBin+Actions.cs`、`Services/RecycleBin+RestoreTargets.cs`、`Services/RecycleErrorText.cs`、`Services/CleanTargetIdentity.cs`
- 会话模式与入口策略：`Models/CleanupMode.cs`、`Services/CleanupModeState.cs`、`Services/CleanupModeText.cs`、`Services/CleanupEntryPointPolicy.cs`、`Services/AutomaticCleanupPolicy.cs`
- 安全模式永久删除：`Services/PermanentPolicy.cs`、`Services/PermanentCleanPlanner.cs`、`Services/PermanentDeleter.cs`、`Services/NtfsTree.cs`
- 结果、历史与卷实测：`Models/CleanOutcome.cs`、`Services/CleanAccounting.cs`、`Services/CleanResultCta.cs`、`Services/CleanResultText.cs`、`Services/CleanProgress.cs`、`Services/VolumeSpaceSampler.cs`、`Services/CleanScanState.cs`、`Services/ScopeSession.cs`、`Services/ScopeSnapshotCache.cs`、`Services/CleanupEstimate.cs`、`Services/AppData.cs`、`Services/SettingsModels.cs`、`Services/SettingsDisplay.cs`

## 优化、更新与系统集成

- 启动项与系统维护：`Services/StartupManagerService.cs`、`Services/StartupApproval.cs`、`Services/StartupScanPath.cs`、`Services/StartupShortcut.cs`、`Services/PackagedStartupTasks.cs`、`Services/PackagedStartupTaskService.cs`、`Services/MaintenanceRunner.cs`、`Services/MaintenanceRunner.Tasks.cs`、`Models/OptimizationModels.cs`、`Models/OptimizationGrouping.cs`
- 应用内更新：`Services/UpdateService.cs`、`Services/UpdateCoordinator.cs`、`Services/UpdateDownloader.cs`、`Services/UpdateGitHub.cs`、`Services/UpdateRelease.cs`、`Services/UpdateInstaller.cs`、`Services/UpdateModels.cs`、`Services/UpdateRollbackCache.cs`、`Services/UpdateDirectory.cs`、`Services/UpdateFilePolicy.cs`、`Utilities/ReleaseChannel.cs`
- 启动恢复：`Services/StartupRecovery.cs`、`Services/NativeRecovery.cs`、`Program.cs`、`App.xaml.cs`
- 托盘、启动注册与自卸载：`Services/TrayIconService.cs`、`Services/SystemIntegration.cs`、`Services/FatalError.cs`
- 图标、语言与工具：`Services/AppIconService.cs`、`Services/BrandIconResolver.cs`、`Assets/BrandIcons/`、`Utilities/Loc.cs`、`Utilities/Strings.zh-Hans.json`、`Utilities/ByteFormatter.cs`、`Utilities/RelativeDate.cs`、`Utilities/SizeComparisonCatalog.cs`、`Utilities/ExplorerReveal.cs`、`Utilities/ScreenshotCapturer.cs`、`Utilities/BulkObservableCollection.cs`
- 控件与主题：`Controls/PurgeButton.cs`、`Controls/ComboBoxCoordinator.cs`、`Controls/ComboBoxText.cs`、`Controls/LiquidSelection.xaml`、`Controls/LiquidSelection.xaml.cs`、`Controls/LiquidSelection.Hover.cs`、`Controls/LiquidMenu.cs`、`Controls/LiquidMotion.cs`、`Controls/LiquidEasing.cs`、`Controls/UpdateDownloadStatus.xaml`、`Controls/UpdateDownloadStatus.xaml.cs`、`Controls/UpdatePackageIcon.xaml`、`Controls/UpdatePackageIcon.xaml.cs`、`Theme/Colors.xaml`、`Theme/Styles.xaml`、`Theme/ButtonHover.xaml`、`Theme/ThemeBrushes.cs`

## 构建、CI、脚本与测试

- 项目与安装器：`PurgeWin.csproj`、`Directory.Build.props`、`app.manifest`、`installer/PurgeSetup.iss`、`installer/UpdateHandoff.iss`、`installer/UpgradeFiles.iss`、`installer/IconCache.iss`
- 工作流与 PR 策略：`.github/workflows/verify.yml`、`.github/workflows/release.yml`、`.github/workflows/beta-release.yml`、`.github/PULL_REQUEST_TEMPLATE.md`、`scripts/Test-RepoConsistency.ps1`、`scripts/Test-PrPolicy.ps1`、`scripts/Test-PrPolicyTests.ps1`
- 发布、签名与回滚：`scripts/Publish-Release.ps1`、`scripts/Sign-Installer.ps1`、`scripts/Rollback-Release.ps1`
- 安装与验证脚本：`scripts/Test-Installer.ps1`、`scripts/Test-UpdateHandoff.ps1`、`scripts/Test-SignInstaller.ps1`、`scripts/Test-PublishRelease.ps1`、`scripts/Test-RollbackRelease.ps1`、`scripts/Test-Startup.ps1`、`scripts/Test-DiskMap.ps1`、`scripts/IsolatedProbeLauncher.cs.txt`、`scripts/Fixtures/FakeSignTool/FakeSignTool.csproj`
- 回归测试：`Tests/UpdateTests.csproj`、`Tests/Program.cs`（入口）、`Tests/ModeAndOutcomeTests.cs`、`Tests/SafeModeTests.cs`、`Tests/PermanentPolicyTests.cs`、`Tests/PermanentDeleterTests.cs`、`Tests/CleanStateTests.cs`、`Tests/CleanupEstimateTests.cs`、`Tests/ScopeTests.cs`、`Tests/OptimizationAndUninstallTests.cs`、`Tests/DevLargeFilesTests.cs`、`Tests/DuplicateCheckTests.cs`、`Tests/MaintenanceTests.cs`、`Tests/FolderAndTrashTests.cs`、`Tests/StartupRecoveryTests.cs`、`Tests/VolumeIoGateTests.cs`、`Tests/ConfirmationVectorTests.cs`、`Tests/UpdateScenarios.cs` 等 `Tests/*.cs`
- UI 探针（`-p:UxTest=true`）：`Tests/CleanProgressProbe.cs`、`Tests/CleanPerformanceProbe.cs`、`Tests/RefreshPerformanceProbe.cs`、`Tests/DiskMapProbe.cs`、`Tests/ScopeIntegrationProbe.cs`、`Tests/VolumeGateProbe.cs`、`Tests/ComboBoxProbe.cs`
- 性能与更新交接：`Tests/Performance/Performance.csproj`、`Tests/Performance/Program.cs`、`Tests/Performance/NativeGuest.cs`、`Tests/Performance/Compare.ps1`、`Tests/RefreshPerformance.ps1`、`Tests/UpdateHandoff.Test.iss`
