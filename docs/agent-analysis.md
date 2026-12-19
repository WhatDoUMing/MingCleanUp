# 安装和切换分析助手

## 让自己的 Agent 安装

把[仓库 ZIP](https://github.com/WhatDoUMing/MingCleanUp/archive/refs/heads/main.zip)和[安装说明](../INSTALL.md)交给能操作本机的助手。以下以 Codex 为例。

```powershell
.\setup.cmd codex
.\mingcleanup.cmd agent status
```

`setup.cmd` 可在当前目录准备缺失的 Windows .NET 10 SDK，再调用 `mingcleanup.cmd install --agent codex` 构建桌面程序与 CLI，保存当前 Windows 用户的选择。已有 SDK 时可直接使用 `install`。`setup.cmd auto` 保留已保存的默认设置。首次自动配置时检测 DSH 会话标记，否则检查 Codex。明确知道助手类型时请用对应名称。

安装不会自动授权。未配置后台条件的助手会切到对应的对话模式。已可用的后台助手在第一次扫描时请求用户同意。若已明确获得后续自动分析的授权，安装助手可运行 `.\mingcleanup.cmd install --agent codex --allow-analysis`。显式授权时若目标不可用，命令会失败并保留原设置。使用 `--dry-run` 只检查安装结果，不保存偏好。

![首次设置分析助手与可选的文件名共享](ai-confirm.png)

## 切换助手需要什么

在窗口右上角点击当前助手，或在 **扫描设置** 中点击 **切换分析助手**。选择目标，按需填写模型，点击 **检查配置**。检查只验证本机条件，网络、额度、模型支持与服务端权限在实际调用时验证。

| 选项 | 需要准备 | 模型设置 |
| --- | --- | --- |
| Codex | 能在本机运行并已登录的 Codex CLI。支持识别 Codex 桌面版内置程序 | 可留空。需要支持只读执行、临时会话、MCP 和结构化输出 |
| 豆包（火山方舟） | 在启动应用的环境里设置 `ARK_API_KEY`，开通支持工具调用的方舟模型。普通豆包客户端登录不能替代方舟凭据 | 模型 ID 或推理接入点 ID。留空时使用 `ARK_MODEL_ID` |
| DSH | Node.js、可识别的 DSH 后台组件、环境变量 `DEEPSEEK_API_KEY`。后台使用隔离的临时目录，不复用桌面保存的登录 | 可留空。当前适配 `@deepseek-ai/dsh 0.2.1-rc.2`，会校验工具配置。找不到匹配版本或校验失败时停止 |
| 对话分析 | 能接收和返回文本的助手。可运行本机命令时可直接交回建议 | 无需 API Key 或模型 ID |
| 仅本地扫描 | 不需要模型或账号 | 不需要填写 |

点击 **同意并启用** 会保存设置。如果有现成清单，立即用新助手重新分析。当前搜索、勾选和保留件继续有效。切换或停止时会取消旧任务，迟到的建议不再显示。已发送给服务商的特征无法撤回。助手不可用时保留本地扫描结果，不会自动把清单转交给另一家服务。

也能在命令行切换。以下是独立示例，任选一条。`--allow-analysis` 表示已获用户授权，`--include-names` 另行开启持续的文件名共享，必须与授权选项同用。切换时省略文件名选项即关闭共享。环境变量变更后重新打开应用。

```powershell
.\mingcleanup.cmd agent use codex --allow-analysis
.\mingcleanup.cmd agent use doubao --model "实际的模型或接入点ID" --allow-analysis
.\mingcleanup.cmd agent use dsh --allow-analysis
.\mingcleanup.cmd agent use chat
.\mingcleanup.cmd agent use local
```

只使用普通豆包聊天时，选择 **对话分析** 即可。要在后台自动调用豆包，需有可访问的火山方舟模型或接入点和相应凭据。应用只保存提供方、模型 ID 和授权偏好。不要在模型框粘贴密钥。运行中的桌面程序在下一次扫描前读取命令行更新的选择，正在分析时请用窗口内的切换按钮。

参考 [Codex 非交互模式](https://developers.openai.com/codex/noninteractive/)、[Codex MCP](https://developers.openai.com/codex/mcp/) 和 [方舟工具调用](https://console.volcengine.com/ark/region:cn-beijing/docs/function-calling)。

## 通过现有对话接手

扫描后点击 **交给对话**。打开对话框不会读取剪贴板，也不会把清单发给任何服务。只有主动复制后才会生成请求。后台分析失败或停止时，也能临时使用这个入口。

![本机助手和网页助手两种交回方式](chat-handoff.png)

- **能执行本机命令的助手**。点击 **复制本机请求**，粘贴到本机助手，保持应用打开。助手在安装目录运行 `.\mingcleanup.cmd handoff <请求码> request`，可将末尾的 `request` 换为 `inspect`，通过 UTF-8 标准输入传入查询参数。最后用 `submit` 从 UTF-8 标准输入接收一个建议 JSON 对象。应核对 `accepted` 为真且 `covered` 和 `total` 相等。通道仅接受同一 Windows 用户的本机请求，不能重新指定目录或执行文件操作。
- **网页或手机助手**。点击 **复制脱敏清单**，粘贴到对话。助手只需按清单中的格式返回 JSON。复制完整回复后回到原窗口，点击 **粘贴并核对建议**。小清单提供每项明细，大清单提供所有组的完整统计和每组一条例子。建议必须覆盖所有项目或分组。
- **有效期与隐私**。两种方式都不会附带原始文件名、路径或内容。请求在 30 分钟后、撤销、重新扫描、更换方式、切换助手或退出应用时失效，只接受一次完整建议。编号不符、漏项、修改计数、越过保留限制都会被拒绝。已发给外部助手的数据无法撤回。

## 如何核对全量分析

1. 在指定磁盘或文件夹下建立临时 SQLite 清单。普通文件即使未命中清理规则或被分类展示上限截掉，仍然入库。达到条件的工程目录、已识别的软件和游戏目录另计。软件目录及程序本体只能给出保留建议，缓存和残留按各自的规则判断。完整清单与分类页的候选数量通常不同。
2. 只读工具 `inventory` 汇总全部条目，按文件用途、类型、本地保护限制等分组。组间不重叠。助手通过 `inspect` 继续查询明细、同工程项目或同组版本。整个扫描交给同一会话，工具查询可有多次。搜索、筛选和翻页只影响本机显示。
3. 最多 32 项时要求查阅每项明细并逐项返回建议。超过 32 项时要求覆盖每个特征组并逐一核对数量，允许对已查阅的文件单独给建议。单项建议优先，不重复计数。组内格式分布、闲置数量、更高版本和更晚修改的预览分别统计。
4. **覆盖数** 表示具备有效建议的清单条目数。**查阅明细数** 只统计助手实际查询过的不同条目。比如 3,605 项全部有同类建议，助手可能只查询了其中 14 项明细。不能由覆盖率推断它读过每份文件。
5. 校验任务编号、分组、数量、字段和本地限制。中断、缺项、冲突、越权或返回旧扫描结果时，整份建议都不会被采用。可点击 **重试分析** 复用本次本地清单，无需重新扫描。关闭应用后临时清单和模型建议不会保留。

跳过的路径和被排除的文件不计入建议覆盖。系统及凭据目录、应用自身、隔离区和手动排除项受到保护。目录联接、云占位文件和无法读取的路径在扫描详情中提示。硬链接别名可单独定位，占用按文件身份去重。目录大小包含其子文件，请勿把两者相加。

默认工具数据包括临时编号、格式、体积、未修改天数、匿名工程和版本关系、本地类别及保护限制。只在明确启用时增加允许共享的文件名。文件内容、完整路径、哈希、原始工程名和本地记录留在本机。启用深查时，程序会在本机读取候选文件内容和重建输入。服务商可能对收到的数据另有保留规则，涉及敏感资料时可选择仅本地扫描。

| 本地限制 | 允许的建议 | 含义 |
| --- | --- | --- |
| `keep` | `keep` | 建议保留。目录、备份和受保护项目不能被模型解锁 |
| `review` | `review`、`keep` | 需核对用途、工程依赖或保留件。个人资料仍需逐份确认 |
| `rebuild` | `rebuild`、`review`、`keep` | 本地有可重建依据。助手没有执行权限 |

桌面端在本地扫描完成后立即显示清理建议。只有通过本地核验且清理影响较小的可重建缓存才进入「推荐清理」。在收到完整建议后，助手的 `review` 会将这类缓存移至「需要你决定」，`keep` 会将它们移至「建议保留」。已有手动选择保持不变，复核窗口同时显示收到的助手建议。单独的删除按钮仅供使用者在本机界面操作，CLI、MCP 和对话回传均无此权限。

## 让其他 Agent 查询

能运行本机 CLI 并读取 JSON 的 Agent 可以自行分析。要从桌面程序自动调用一个新助手，还需非交互启动或 API、授权检查、只读工具调用、结构化结果和取消支持。仅有云端终端的助手无法直接读取这台电脑的磁盘。

```powershell
.\mingcleanup.cmd help
.\mingcleanup.cmd inventory --root "D:\示例工程" --summary-only
.\mingcleanup.cmd inventory --root "D:\示例工程"
.\mingcleanup.cmd serve --root "D:\示例工程"
```

- `inventory` 一次输出一个 JSON 文档，`schemaVersion` 为 2。`inventory` 字段是完整分组统计，`items` 包含全部脱敏明细。大目录可加 `--summary-only` 只看统计。
- `serve` 是标准输入输出上的 MCP 服务。它在首次查询时扫描一次，后续查询复用同一份索引，标准输入关闭后释放。只提供 `inventory` 和 `inspect`，不接受任意 SQL 或文件操作。需要为首次大盘查询预留足够超时时间。
- `inspect` 可指定 `cohort`、已见过的 `related` 文件编号、`offset`、`count`（1 至 60）或 `order`（`id`、`oldest`、`largest`）。这些是查询参数，桌面不会按条数分批创建模型任务。
- 三个查询命令 `inventory`、`serve`、`scan` 均不调用模型，不改候选文件或扫描历史。`--root` 需要本机固定盘上的绝对目录，遵循本机保护清单。可选 `--deep`、`--names`、`--idle-days`、`--large-mib`。外部 Agent 自身的权限和数据发送策略由其运行环境管理。

### 兼容旧版的分类查询

```powershell
.\mingcleanup.cmd scan --root "D:\示例工程" --category projects --limit 8
.\mingcleanup.cmd scan --root "D:\SteamLibrary" --category software
.\mingcleanup.cmd scan --root "D:\示例工程" --deep --category duplicate --limit 24
.\mingcleanup.cmd schema
```

`scan` 输出版本 1 的分类候选，默认 24 项，`--limit` 可设为 1 至 80。可使用 `nextOffset` 作为下次 `--offset`。每次调用会重扫，编号只对当次结果有效。`projects` 对应「工程迭代」，`software` 对应「软件」，也可选 `iteration`、`personal`、`duplicate`、`cache`、`residue`、`large`。仅此命令支持 `--relative-paths`，包含本地相对路径和文件名。`schema` 返回旧版候选建议格式。退出码 0 表示成功，1 表示执行失败，2 表示参数或范围不合法，130 表示取消。

## 验证

`.\scripts\test.ps1 -Capture` 运行六组离线检查。以下可选命令在 Release 构建后执行。前两条会使用真实 Codex 额度，分别发送 5 项和 3,605 项的虚构清单特征。第三条在本机 DSH 上运行，使用回环地址和模拟服务端，不需要真实密钥。第四条在临时数据库写入一百万条虚构记录，测试索引、全量覆盖和末尾搜索，不创建一百万个文件。豆包的离线测试通过模拟 HTTP 响应验证两次工具查询和最终建议。

```powershell
dotnet .\tests\Services\bin\Release\net10.0-windows\MingCleanUp.Tests.dll --codex-live
dotnet .\tests\Services\bin\Release\net10.0-windows\MingCleanUp.Tests.dll --codex-live-large
node .\tests\Dsh\mock.cjs Release
dotnet .\tests\Services\bin\Release\net10.0-windows\MingCleanUp.Tests.dll --catalog-stress
```
