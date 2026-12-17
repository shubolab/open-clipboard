# 从 Mac 换到 Windows

以下操作以 Windows 0.88.0 的默认设置为准，对照 [Mac 主线 6a8045e](https://github.com/vibecodingworks/open-clipboard/tree/6a8045e) 和 [Mac 稳定版 v0.19.66](https://github.com/vibecodingworks/open-clipboard/releases/tag/v0.19.66)。Windows 在 `dev-windows` 的 `Windows/` 目录独立开发，使用单独的 Windows 预发布标签。下载方式见[安装与使用](../README.md)。

## 最快试一遍

1. 在记事本复制一段文字，把光标放进浏览器输入框。
2. 按 **Ctrl + Alt + V** 呼出历史，输入关键词。按 **↓** 进入结果，**空格** 查看详情。
3. 确认底部写着「粘贴至」和目标应用名。按 **Enter** 或双击候选。输入框中原先选中的内容会被替换。
4. 底部显示「复制」时，确认后到目标应用按 **Ctrl + V**。从开始菜单打开的独立窗口默认用于整理和复制。回到目标窗口用历史快捷键打开浮窗即可自动粘贴。

[浮窗](history.png) · [独立窗口](standalone.png) · [小尺寸窗口](standalone-small.png) · [图文预览](inline-preview.png) · [英文界面](history-en.png)

## 常用操作

| Mac 操作 | Windows 入口 | 核对要点 |
| --- | --- | --- |
| ⇧⌘V 呼出历史 | Ctrl + Alt + V | 看底栏确认当前目标。固定浮窗后可连续复用。 |
| ⌘1–9、⌘0 | Alt + 1–9、Alt + 0 | 按住 Alt 查看可见条目的编号。数字键和小键盘都可用。 |
| 空格快速预览 | 空格、↑ / ↓、← / → | 上下切换记录，左右切换文件、图片、PDF 页面或长文分段。按 Esc 返回。 |
| ⌘F、⌘G、⇧⌘G | Ctrl + F、Ctrl + G、Ctrl + Shift + G | 按 Ctrl + F 聚焦搜索，进入预览后用 Ctrl + G 跳到下一处，加 Shift 返回上一处。输入 `cafe42` 也能找到 `Café４２`。 |
| ⇧⌘[ 和 ⇧⌘] 切组 | Ctrl + Shift + Tab 和 Ctrl + Tab | 默认也支持 Ctrl + Shift + [ 或 ]。切组保留手动输入的搜索词。 |
| 加入普通分组、置顶 | Ctrl + M、Ctrl + P | [分组查找](group-picker.png)可查看多选归属。普通分组、置顶支持拖动排序。 |
| ⌘T、⌘N、⌘E | Ctrl + T、Ctrl + N、Ctrl + E | 改标题、新建文本、编辑文字或[标记图片](markup.png)。Ctrl + S 保存。 |
| ⌘O 打开项目 | Ctrl + O | 多网址和多文件可以挑选。Ctrl + Shift + O 在资源管理器定位原文件。 |
| 临时切换文本格式 | 默认 Shift + Enter | 在列表单选文本时按 Ctrl + Shift + V 只粘贴纯文本。文件、图片保留原类型。 |
| ⌘R、⌘/ | Ctrl + R、Ctrl + / | 回到第一个分组并清空搜索，或切换底部状态栏。 |
| 固定一条预览 | Ctrl + Shift + P | 可以继续浏览历史。Ctrl + B 切换侧栏或快速预览里的候选。 |
| 数据库和查看器 | Ctrl + D、Ctrl + Shift + I | [数据库](database.png)可查记录和分组。[查看器](inspector-drop.png)按需读取系统剪贴板或拖入的表示。 |
| ⌘, 和帮助 | Ctrl + 逗号、F1 | 全局快捷键被占用时，可在快捷键设置中查看生效的备用组合。 |

## 迁移与差异

- 用 Mac 导出的 `.ocarchive` 在 Windows「设置 → 数据管理」预览并合并。反向迁移选「导出给 Mac」。Mac 归档和 PasteNow JSON 都是明文，妥善保管。本机加密备份 `.ocwin` 依赖 Windows 账户和电脑。
- [导入前](mac-import.png)核对新增、合并、转成文本、跳过以及下次清理会隐藏的条数。按保留期从「全部」隐藏的旧记录仍可在「从 Mac 导入的条目」分组中查找。文件路径只转成文字，不访问对应文件。应用排除规则、快捷键、设置和统计留在各自设备上。
- Windows 也会识别 Mac 的 9 种隐私、临时和自动生成标记。导入时会[单列过滤数](mac-marked.png)，与格式损坏或不支持的记录分开计数。
- 通过剪贴板桥接工具传递内容时，可识别 `public.utf8-plain-text`、`public.utf16-plain-text`、`public.html`、`public.rtf` 等格式。有 Windows Unicode 正文时优先使用它。显式提供的正文为空或损坏时，不从备用 HTML 推断内容。
- Windows 使用系统托盘、资源管理器、Windows 共享面板、Win32 剪贴板和 OLE 拖放。自动粘贴会核对目标和焦点。高权限窗口、切换目标或原窗口不再可用时，请先核对剪贴板再手动粘贴。
- 常见 HTML、RTF、内嵌 PNG 和 JPEG 支持预览与编辑。图文编辑后会按 Windows 能表达的样式重新生成。原生 RTFD 包、HEIC 单一格式和特殊色域没有完整对应。应用对格式的支持不同，接收端可能只取纯文本。
- 在 Windows 上，网页预览按需使用 WebView2。初始设置下不自动联网获取链接标题。快捷键、文字编辑、长文、分组和归档的具体限制见[完整说明](../README.md)。

## 验证范围

- 在 Windows x64 安装版的示例空间实际操作记事本和 Chrome。测试页用[本机服务](../Tests/serve-paste-target.cjs)记录原生粘贴事件、回车、焦点、选区两端、图像和换行。实际使用一个键盘布局，其他布局通过测试模拟。
- 用 Mac 主线和稳定版的 Swift ClipboardCore 在 WSL 中生成、回读和重新导出归档，复现步骤见[兼容测试](../Tests/Compatibility/README.md)。Mac 端的 AppKit 与 Pages 渲染，以及 Word 的接收效果，仍待实机核对。
- Windows 剪贴板和 WPF 回归在独立窗口站中运行。另用独立进程验证文字、文件、图片和 PDF 的 OLE 传输。跨应用的鼠标拖放仍需进一步实测。
