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
- [ ] 涉及 UI 或清理逻辑时，颜色与状态保持 1:1 对应并遵守安全红线 / UI and cleanup changes keep a 1:1 color-to-state mapping and follow the safety red lines
