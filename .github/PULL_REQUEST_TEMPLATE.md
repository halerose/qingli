## 背景与目标 / Why & Scope

<!-- 说明要解决的问题、关联 Issue 与本次范围。 -->

Closes #

## 主要改动 / What Changed

<!-- 按条目概括主要改动。 -->

-

## UI 变更对比 / UI Before & After

<!--
涉及界面时附上浅色 / 深色 / 高对比度截图，或说明使用的 UI 探针与验证方式。
未涉及界面请填写 N/A。
-->

N/A

## 测试与验证 / Verification

<!-- 列出实际执行过的单测、构建、脚本或探针及其结果。 -->

-

## 自检清单 / Checklist

- [ ] 目标分支正确：日常改动提交到 `beta`，仅正式发版提交到 `main` / Target branch is correct (`beta` for regular changes, `main` only for releases)
- [ ] PR 标题符合 Conventional Commits，例如 `feat(scope): ...`、`fix: ...`、`docs: ...`、`refactor: ...`、`perf: ...`、`test: ...`、`ci: ...`、`chore: ...` / PR title follows Conventional Commits
- [ ] 已同步更新对应文档，用户可感知的改动已补充 `docs/releases/next.md` 等 / Relevant docs are updated (user-visible changes added to `docs/releases/next.md`, etc.)
- [ ] 未擅自改动正式版本号 / No unsolicited version bump
- [ ] 未包含任何本地 AI 规则文件（`AGENTS.md`、`CLAUDE.md`、`.commandcode/` 等） / No local AI rule files are committed (`AGENTS.md`, `CLAUDE.md`, `.commandcode/`, etc.)
- [ ] 清理或回收站相关改动默认移入回收站，任何不可逆删除（永久清空、跳过回收站）都需要用户明确确认 / Cleanup and recycle-bin changes default to the recycle bin, and any irreversible deletion (permanent clearing, bypassing the recycle bin) requires explicit user confirmation
- [ ] 清理范围严格限定在允许列表与保护路径内，不会删除受保护的应用数据、已注册的 Git worktrees 或用户配置 / Cleanup scope stays strictly within allowlists and protected paths, without deleting protected app data, registered Git worktrees, or user configuration
- [ ] 磁盘选择范围不会越界：断连磁盘不会隐式回退为“所有磁盘”，晚到的扫描结果不会覆盖当前范围或选择（参见 `docs/DISKS-AND-RECYCLE-BIN.md`） / Disk selection stays in bounds: disconnected disks never implicitly fall back to “all disks”, and late scan results never overwrite the current scope or selection (see `docs/DISKS-AND-RECYCLE-BIN.md`)
- [ ] 涉及 UI 或清理状态时，颜色与状态文字严格保持 1:1 对应 / UI and cleanup states keep a strict 1:1 mapping between color and status text
