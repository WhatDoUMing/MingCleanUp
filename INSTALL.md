# 把 MingCleanUp 交给助手安装

把从 GitHub 下载的原始源码 ZIP 交给能操作这台 Windows 电脑的助手，附上这句话。安装后的目录、扫描日志和密钥都不需要发给助手。

> 解压 MingCleanUp，阅读 INSTALL.md，用你自己的类型帮我配置并检查能否启动。没有后台连接就用对话分析。不要索取密钥，不要替我授权，不要扫描或处理我的文件。

普通网页或手机聊天只能阅读附件，无法直接在你的电脑上安装。可以在电脑上解压 ZIP，双击 **setup.cmd**，完成后双击 **启动MingCleanUp.cmd**。请保留整个解压目录。

## 在本机执行

1. 确认 ZIP 来自 [MingCleanUp 仓库](https://github.com/WhatDoUMing/MingCleanUp)。解压到当前用户可写的普通目录。不要覆盖已有项目改动，不要把安装目录放进待清理的缓存文件夹。
2. 在含 `setup.cmd` 的目录打开 PowerShell。按实际助手类型选下面一条命令，不要逐条执行。

| 当前助手 | 运行命令 | 后台不可用时 |
| --- | --- | --- |
| 本机 Codex | `.\setup.cmd codex` | Codex 对话 |
| 豆包 | `.\setup.cmd doubao` | 豆包对话 |
| DeepSeek Harness | `.\setup.cmd dsh` | DSH 对话 |
| 其他能执行命令的助手 | `.\setup.cmd chat` | 通过对话接手 |
| 用户希望自动选择 | `.\setup.cmd auto` | 保留现有选择。首次安装优先检测 DSH 会话或 Codex，条件不满足时选对话 |
| 用户只想本机盘点 | `.\setup.cmd local` | 无需助手 |

3. 执行 `.\mingcleanup.cmd agent status`，核对 `current.name`、`mode`、`available`、`needsConsent`、`autoAnalyze`。告诉用户选择结果、程序目录和启动方式。安装到此结束。安装检查只核对本机条件，实际服务权限和额度会在分析时验证。
4. 用户双击 **启动MingCleanUp.cmd** 后选择扫描范围。若首次选择后台分析，用户在应用中同意后，每次扫描都会自动分析整份清单。可在右上角切换助手。安装时不默认同意共享，不需要从其他应用提取登录数据。

## 依赖与故障排查

- 需要 Windows 和 .NET 10 SDK。已安装时直接复用。缺少 SDK 时，脚本从微软下载对应架构的 SDK 到本目录，核对 SHA-512 和微软签名，验证通过才启用 `.tools\dotnet`。不会修改系统 PATH、注册表、服务或计划任务。脚本不安装第三方 AI 客户端。
- 检查构建与连接且不保存偏好可用 `.\setup.cmd codex -VerifyOnly`。此模式仍可下载 SDK 和编译源码。加 `-Offline` 禁止下载 SDK。完全离线检查可用 `.\setup.cmd local -Offline -VerifyOnly`。
- 如果网络、签名验证或组织策略阻止安装，保留错误提示，按[微软官方说明](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows)准备 Windows .NET 10 SDK。已有 SDK 时可直接运行 `.\mingcleanup.cmd install --agent chat` 设置对话模式。不要降低系统安全设置。
- Codex 使用本机已登录的 CLI。豆包后台使用火山方舟，DSH 后台使用匹配的组件。缺少这些条件也能用对话模式。不要将 API Key 放进 ZIP、命令行、日志或聊天。
- 重新运行相同助手的安装命令会保留已保存的选择。已保存为对话模式，后来准备好对应后台时，在右上角切换到该助手即可。

## 对话模式

扫描后点 **交给对话**。本机助手收到 **复制本机请求** 的文字后，在此目录按请求调用 `handoff`，直接交回建议。网页或手机助手使用 **复制脱敏清单**，将完整 JSON 回复复制回应用，点 **粘贴并核对建议**。请求限本次扫描，30 分钟内有效，可随时撤销。已粘贴给外部助手的内容无法撤回。

[查看切换、隐私和 CLI 说明](docs/agent-analysis.md)
