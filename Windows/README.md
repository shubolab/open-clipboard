# Open Clipboard · Windows 探索版

在 **Windows 10 1809 及以上的 x64 系统**上记录、搜索和复用最近复制的内容。程序使用 C#、WPF、Win32 和 Windows 自带的 SQLite。历史只保存在本机。

[下载 0.1.5 安装包](https://github.com/shubolab/open-clipboard/releases/download/windows-0.1.5-preview/Open-Clipboard-0.1.5-Windows-x64.msi)　·　[免安装 ZIP](https://github.com/shubolab/open-clipboard/releases/download/windows-0.1.5-preview/Open-Clipboard-0.1.5-Windows-x64.zip)　·　[更新说明与 SHA-256](https://github.com/shubolab/open-clipboard/releases/tag/windows-0.1.5-preview)

<p align="center">
  <img src="Docs/history.png" width="340" alt="浅色面板，显示两行文字、链接、风景缩略图和颜色样本">
  <img src="Docs/dark.png" width="340" alt="深色面板，保留置顶图标和复制时间">
  <br><sub>使用模拟数据渲染的 Windows 原生界面　·　<a href="Docs/grid.png">网格</a>　·　<a href="Docs/compact.png">简洁列表</a>　·　<a href="Docs/long-preview.png">长文本</a>　·　<a href="Docs/quick.png">数字快选</a>　·　<a href="Docs/multiple.png">多选</a>　·　<a href="Docs/settings.png">设置</a></sub>
</p>

## 第一次使用

1. 安装 MSI，从开始菜单打开 **Open Clipboard**。也可以解压 ZIP 后运行 `OpenClipboard.exe`。需要 .NET Framework 4.8，当前程序和安装包没有代码签名。
2. 在其他应用里复制文字、网址、图片或文件。启动前已有的内容不会被自动读取，可以从托盘右键菜单选择「保存当前剪贴板」。空面板的「添加示例体验」只写入本地历史。
3. 在要粘贴的窗口中按 **Ctrl + Alt + V**，输入关键词，按 **↑ / ↓** 选择，按 **Enter** 或双击取用。快捷键冲突时，在托盘菜单或设置页查看当前组合。
4. 看底栏确认粘贴目标。通过快捷键呼出后，点右上角的图钉固定窗口，即可连续粘贴。切换应用后重新呼出，或从目标窗口点回固定面板，底栏会更新目标。取消固定后，下次取用会收起面板。
5. 从开始菜单或托盘直接打开、没有可靠目标或关闭自动粘贴时，回车只复制。关闭自动粘贴后，从快捷键呼出的面板仍会交还焦点。目标窗口变化、输入控件不匹配、剪贴板更新或权限不足时会停止自动粘贴。确认当前剪贴板内容后可按 **Ctrl + V** 手动粘贴。

点击右上角关闭按钮会将程序收进系统托盘。要完全退出，右键托盘图标选择「退出 Open Clipboard」，也可以从设置页底部退出。要启动到托盘，可加 `--background`。

想用示例试用而不影响自己的历史时，退出运行中的应用，再用 `OpenClipboard.exe --demo` 打开「示例空间」。它默认暂停记录，历史和设置只放在内存里，完全退出后丢弃。复制和粘贴仍会写入系统剪贴板。

## 常用操作

| 操作 | 按键 |
| --- | --- |
| 聚焦搜索、切换类别 | Ctrl + F、Ctrl + Tab 或 Ctrl + Shift + Tab |
| 丰富列表、简洁列表、网格 | Ctrl + 1、Ctrl + 2、Ctrl + 3，或点左下角的布局图标 |
| 清除搜索并回到「全部」顶部 | Ctrl + R |
| 打开或收起预览、切换记录、长文本翻段 | 空格、↑ / ↓、← / → |
| 查找下一处或上一处 | 预览中按 F3 或 Ctrl + G，加 Shift 反向查找 |
| 快速取用 | 按住 Alt 查看编号，按 Alt + 1–9 选择可见记录 |
| 确认当前条目 | Enter、双击，或在列表按 Ctrl + V |
| 连选或间隔多选 | 在列表按 Shift + ↑ / ↓，或按住 Ctrl 点击多条 |
| 临时使用纯文本 | Shift + Enter、Shift + 双击，或在列表按 Ctrl + Shift + V |
| 只复制纯文本 | Ctrl + Shift + C |
| 只复制、置顶或取消置顶 | Ctrl + C、Ctrl + P |
| 新建、编辑、保存文本 | Ctrl + N、Ctrl + E、Ctrl + Enter 或 Ctrl + S |
| 删除、撤销 | Del、Ctrl + Z 或提示条中的「撤销」 |
| 打开设置、返回或收起 | Ctrl + 逗号、Esc |

- 各类别分别记住布局。默认在「文本」用简洁列表，在「图片」用网格。可在设置启用 Vim 导航键，浏览时用 J / K、H / L，在结果区按 / 进入搜索。
- 收起后默认恢复分组、查询、滚动位置与选区，期间有新复制则返回全部历史。设置中可改为始终恢复或每次重置。搜索词和选区只在当前运行期间保留。
- 搜索支持正文、文件路径和来源应用，空格分隔的多个词都要匹配。文本记录中的十六进制颜色会显示色块。文件只记录路径，原文件移动或删除后无法通过历史恢复。
- 多条文字、链接和颜色按列表从上到下的顺序合并，用换行分隔，一次粘贴为纯文本，总量最多 524,288 个 UTF-16 单元。多组文件按同样顺序合并，最多 512 个路径。历史中的原格式保留。多选时按回车、双击选区或用右键操作，数字快选仍只取一条。图片请单独选取。
- 默认保留带有 Unicode 文本副本的 HTML、RTF 格式。设置可改为默认使用纯文本，也可以从右键菜单临时选择另一种格式。搜索框和编辑器中的 **Ctrl + V** 仍用于输入文字。预览中按 **Enter** 取用整条记录，选中文字后按 **Ctrl + C** 只复制选区。
- 已有的纯文本历史无法恢复更早丢失的样式，请重新复制来源文字。预览只显示正文，编辑并保存改动会将该条转为纯文本。纯文本快捷键保留图片和文件本身，复制文件路径请用右键菜单。
- 右键文件记录可复制完整路径。右上角图钉用于固定窗口，条目内的图钉保护该记录免被普通清理删除。未改动的示例可以在设置里移除。
- 设置可选择跟随系统、浅色或深色，调整浮窗位置和呼出键。首次从开始菜单打开会保留任务栏窗口。通过快捷键临时唤出的面板切走后会收起。 如需从任务栏或辅助工具定位浮窗，可打开「在任务栏显示浮窗」，下次呼出时生效。

## 隐私和保留范围

- 数据库位于 `%LOCALAPPDATA%\OpenClipboard\Windows\history.sqlite`。正文、来源、图片、缩略图和设置通过当前 Windows 账户的 DPAPI 加密。数据库仍可看到记录编号、时间、置顶状态和数据大小。能以同一账户运行的软件可能访问这些数据。
- 托盘和面板底部可暂停记录。默认排除部分密码管理器，跳过明确要求不记录的剪贴板格式。可在设置中追加进程名。排除列表非空时，来源不明的内容也会跳过。普通应用复制的敏感内容未必带有隐私标记，必要时请先暂停。
- 原始格式可能包含来源网址或链接，和正文一样以加密形式保存在本机。每条附加格式最多 2 MiB，优先保留 HTML。无法读取或过大的格式会跳过，有可用文本时仍保留正文。
- 默认保留 300 条普通记录，可改为 100、500 或 1000。置顶不占普通条数，仍占容量。文本、附加格式和路径合计上限 24 MiB，图片合计 128 MiB。单条文本最多 524,288 个 UTF-16 单元，图片最多 12 MiB、2400 万像素，一组最多 512 条文件路径。容量按内容计算，数据库文件还包括加密和索引等开销。
- MSI 按当前用户安装到 `%LOCALAPPDATA%\Programs\Open Clipboard`。升级前保存编辑内容并从托盘退出，运行新版 MSI 即可。卸载会移除程序和开始菜单入口，保留历史和偏好。如需彻底清理，在退出并卸载后删除上面的数据目录。ZIP 和 MSI 使用同一份历史。

## 开发与验证

在 Windows x64 上安装 .NET 10 SDK，使用 PowerShell 在仓库根目录运行。脚本也支持将 SDK 解压到 `Windows\.build\dotnet`。首次构建需要从 NuGet 获取 .NET Framework 参考程序集，打包时在本目录内安装 WiX 4.0.6。

```powershell
.\Windows\build.ps1 -Test
.\Windows\build.ps1 -Screenshots
.\Windows\build.ps1 -Package
```

- `-Test` 在临时目录验证加密持久化、去重、保留上限、窗口交互和搜索。真实剪贴板测试在单独的 Windows 窗口站和桌面执行。无法创建隔离环境时测试会失败，不会改写交互桌面的剪贴板。
- 用记事本和 Chrome 实测时，可以运行 `node Windows/Tests/serve-paste-target.cjs`，在本机浏览器打开输出的回环地址。复制页面底部的示例，点击按钮选中输入框的占位文字，按呼出快捷键选取历史。检查原生粘贴事件计数只增加一次，括号两侧保留，普通回贴保留粗体，Shift + Enter 只发送纯文本。结束时按 Ctrl + C 停止本机服务。
- `-Screenshots` 同时在 `Windows\.build\previews` 生成模拟数据界面图。修改应用图标后可运行 `Windows\Packaging\MakeIcon.ps1` 从矢量资源重新生成 ICO。
- `-Package` 先运行测试，生成 `Windows\dist` 中的 MSI、ZIP 和 SHA-256。安装版和免安装版使用相同的应用二进制。当前实测环境为 Windows Server 2025 x64。
- Windows 版本只在 `dev-windows` 开发，代码、测试和打包独立于 macOS。提交版本号和 `Packaging/Notes/<版本>.md` 后推送分支，使用干净提交重新打包并试装。用 PowerShell 7 运行 `Windows\Packaging\Release.ps1` 做只读检查，显式传入 `-Publish` 才会发布。脚本依赖 GitHub CLI，使用 `windows-<版本>-preview` 标签和 Pre-release 标记，不设为 Latest。
