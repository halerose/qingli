# 清理进度实施与验收清单

实施范围和设计依据见[调研与路线](plan.md)。

- [x] **按项计数**。控制台回归验证 2+3 项合批、重复标题和中途退出。WinUI 测试通过实际 FileDeleter 分支处理包含 300 个被排除子项的缓存目录、消失的路径和无效路径，分别核对处理数和移动数。[计数回归](../Tests/Program.cs) · [集成测试](../Tests/CleanProgressProbe.cs)
- [x] **底部悬浮及动画**。验证卡片在内容区底部出现，页面尺寸保持稳定。切换四个页面或更新同名项的计数时，弹入与淡入均不重播。验证任务阶段切换和结束后的状态复位。[界面实现](../Controls/CleanProgressFlyout.xaml.cs) · [集成测试](../Tests/CleanProgressProbe.cs)
- [x] **回归和构建**。控制台回归与 Windows x64 Release 构建通过。WinUI 探针可用 `-p:UxTest=true` 构建并以 `--selftest --clean-progress-probe` 运行，用 `PURGE_TEST_DATA_ROOT` 指向专用数据目录。
- [ ] **实际环境体验复核**。尚未测量真实慢盘上最长的可见反馈间隔，也未在用户回收站执行永久清空。系统实际清空所需时间及读屏软件的播报体验仍需在相应环境评估。
