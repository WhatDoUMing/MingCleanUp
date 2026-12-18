# 给 Agent 记录新生成的预览

每次成功生成一张可重建的预览时，可运行一次 [Record-Preview.ps1](../scripts/Record-Preview.ps1)。脚本读取你指定的预览与输入，记录工程位置、相对路径和 SHA-256。它不会扫描旧文件，也不会授予清理权限。

假设工程根目录有 `package.json` 或其他工程标记，生成脚本用 `assets/monthly.csv` 和 `src/render.py` 输出 `output/v3/preview.png`。从 MingCleanUp 根目录执行下列命令。

```powershell
.\scripts\Record-Preview.ps1 -ProjectRoot 'D:\示例工程' -Preview 'output/v3/preview.png' -Inputs 'assets/monthly.csv','src/render.py'
```

下一轮改用新版本路径，例如 `output/v4/preview.png`。记录写入工程根的 `.mingcleanup-previews.json`。工具拒绝重复的预览路径、指向自身的输入、越界路径和已有的非本工具记录。记录含本机工程绝对路径，请留在本地，避免加入公开仓库。

## 在应用中启用

1. 先确认记录来自可信的生成过程，且列全了重建依赖。发布件、手动润色稿和唯一原稿不应交给这一步。记录能验证文件是否变化，不能证明渲染过程一定能重现。
2. 在「扫描设置」中点「导入清单」。选中上述 JSON，核对工程和预览后确认。同一工程的新清单会替换已导入的旧版本。磁盘上的清单新增记录后需要重新导入。
3. 选择完整工程根或包含它的目录，启用内容核验并扫描。只扫输出子目录时不会读取范围外的输入来批准批选。
4. 进入「Agent 迭代」，选一份要留下的预览。点击「选中本组可重建项」只会加入当前可见且通过核验的预览。复核清单时还可撤回。

## 核验条件

预览与输入必须在同一工程中，记录里的相对路径和完整摘要必须匹配。只要工程覆盖不全、文件被改过、输入缺失或存在不适合处置的属性，程序就会取消批选资格或锁定文件。文件夹中自行出现的 JSON 不会自动受信。

也可由自己的构建工具生成版本 1 的 JSON。最外层包含整数 `Version`、绝对路径 `ProjectRoot` 和数组 `Previews`。每项提供 `RelativePath`、64 位十六进制 `Sha256` 和非空数组 `Inputs`，每个输入包含 `RelativePath` 和 `Sha256`。单份导入文件上限 4 MiB。
