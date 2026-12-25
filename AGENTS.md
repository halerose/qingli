# Qingli 项目规则

## 沟通与改动范围

- 默认用通俗中文沟通；用户需要时再补充技术细节。
- 聚焦当前任务，不回退无关改动。
- 不手改生成物；更新源头后再重新生成。

## 操作边界

- 真实清理、破坏性测试，以及外部发布或评论，执行前须先获得用户授权。
- 未获授权时，使用隔离夹具、模拟或只读验证。

## 版本与发行

- 除非用户明确要求正式发版，否则日常开发与 Bug 修复禁止修改 `PurgeWin.csproj` / `installer/PurgeSetup.iss` 版本号或新增/改写发行说明；正式发版时按 `docs/UPDATES.md` 执行。

## 交付中的界面路径

- 交付说明和试用指南中的点击路径，使用交付版本在目标语言下实际显示的页面、菜单和按钮名称。
- 能运行交付版本时，从用户入口逐步操作验证。
- 只能查源码时，逐项核对导航绑定、本地化文案、控件可见与启用条件，并注明核对范围。

## 本地验证入口

- 本地入口：`dotnet run --project Tests/UpdateTests.csproj -v quiet`、`.\scripts\Test-RepoConsistency.ps1`、`.\scripts\Test-SignInstaller.ps1`；全量检查以 `.github/workflows/verify.yml` 为准。

## 按需查阅

- 仅改动磁盘或回收站模块时，查阅 `docs/DISKS-AND-RECYCLE-BIN.md`。
- 仅改动更新、签名或发版时，查阅 `docs/UPDATES.md`。
