# Open Clipboard 开发交接

2026-12-14 15:15（上海）按用户要求暂停。下次先读本页，再查工作区。**最新运行版是 0.19.69（构建 136），下一版有 3 个未编译的源码和测试文件。** 暂停时没有编译或测试在跑。

## 一分钟恢复

1. 在仓库根目录运行下列只读检查。分支为 `main`。提交 `f4ca213` 包含 0.19.67 到 0.19.69 的已验证成果、演示和实测数据。下一版草稿和本交接记录单独提交。

   ```sh
   git status -sb
   git log -3 --oneline
   plutil -extract CFBundleShortVersionString raw 'dist/Open Clipboard.app/Contents/Info.plist'
   git diff --stat f4ca213 -- Package.swift Packaging Scripts Sources Tests README.md
   ```

2. 以 `f4ca213` 为基线核对下列 3 个未验证文件。若要单独构建稳定版，可用 `git archive f4ca213` 导出到独立目录，保留当前工作区。
3. 下次可直接说「读 HANDOFF.md，从未完成的导入导出和来源应用选择继续，保持低优先级串行编译」。

## 下一版待办，按接手顺序

- [ ] **核对归档统计。** `Sources/ClipboardCore/HistoryArchive.swift` 和 `Tests/ClipboardCoreTests/HistoryStoreTests.swift` 已改，尚未编译或跑测试。导出返回实际写入的条数。导入返回 `ArchiveImportSummary` 的 `addedCount`、`mergedCount` 和 `clipCount`。合并包括重复、元数据更新和恢复待删记录，统计时点是事务提交后、后续清理前。先运行核心检查。
- [ ] **补完智能列表的来源应用选择器。** `Sources/OpenClipboard/SourceAppPicker.swift` 已有批量勾选、计数和键盘处理草稿，中途停工。检查代码完整性。在 `Packaging/Localization/zh-Hans.lproj/Settings.strings` 补齐 `Select All`、`Deselect All`、`Select All Results`、`Deselect All Results`、`%lld of %lld selected · %lld total`。在 `Tests/HistoryNavigationChecks/SourcePickerChecks.swift` 补测仅改变当前搜索结果、保留其他项及手填标识符、空结果、中文组字、取消、表格与搜索框的 ⌘A。检查中英文窄窗。
- [ ] **接入进度和完成反馈。用户已选定窗口内显示进行中状态，完成后短暂提示实际条数，仅失败时弹窗。** 此处尚未改 UI。入口在 `AppDelegate.swift` 的 `archive`、`importTextFile`、`importPasteNowHistory`、`exportPasteNowHistory`。原生归档导出仍静默，导入只刷新。JSON 已有详细报告，保留跳过项、规则和拆分明细，可改为按需查看。
- [ ] 在 AppDelegate 统一管理传输状态，选文件取消时释放，开始前复核，防止跨窗口重复和同时重置数据库。历史面板用 `HistoryWindow.updateFooter`，保留删除确认、撤销和权限提示。数据库窗口用 `DatabaseWindowController` 的副标题和工具栏，避免查询回调覆盖进度。重开窗口同步状态。完成复用 `showStatus`，失败传递正确的父窗口。检查退出期间的写入，JSON 导出使用独立的 `originalDataExportQueue`。
- [ ] 用模拟数据补测成功、重复导入、错误、取消、窗口关闭再开、传输中退出。全部通过后再决定打包 0.19.70（构建 137），同步更新双语版本说明和 README。当前版本号未改，运行中的应用没有加载以上草稿。

## 上一版已验证

- `dist/Open Clipboard.app` 为 Intel 和 Apple Silicon 通用版，已验签并在本机后台运行。按 ⇧⌘V 或点菜单栏图标呼出。系统当时未授予辅助功能事件发送权限，自动粘贴受限，仍可复制后手动 ⌘V。
- 普通分组超过 20 个时支持搜索、区分已全部加入和部分加入、操作一次关闭。搜索框宽 210 点，卡片高 80 点。已修复跨页预览定位、重开后 Shift 缩选、文件菜单高亮与短时窗口缓存过期问题。README 顶部有原生面板实录 `Docs/history-panel.gif`。
- 0.19.69 通过 89 项核心、184 项界面和 62 项粘贴检查。另测过 512 个分组、1 万条记录和实际快捷键。隔离短文本测试后台约 7.0–7.2 MiB，打开 324 × 840 点丰富列表约 17.2 MiB。完整功能和界面一致性仍待逐项核对。

## 固定约束与验证命令

Swift + AppKit + SQLite，macOS 优先，Linux 后续考虑。先做本地版，暂缓同步。REA 技能已安装。README 开头保留实际运行 GIF，不加入对照来源说明或外链。重要选型先向用户确认。

已定行为包括手动音效开关、保留数字快选并暂停冲突动作、禁止新绑常用系统组合键、按日历月年或自定义天数清理、长文本定位命中词后分段浏览、连续启动上限为 2 分钟 3 次及每小时 8 次。分组切换超过 20 个用搜索，归属修改按普通分组数判断。

Intel 6 核 12 线程、16 GB。保持桌面流畅，复用 `.build` 缓存，下面命令逐条运行，出错先排查。界面测试选桌面空闲时，使用隔离剪贴板和模拟记录。最后两条按是否需要更新演示和打包执行。

```sh
nice -n 15 /usr/sbin/taskpolicy -b swift run -j 4 ClipboardCoreChecks
OPEN_CLIPBOARD_CHECK_POPOVER=1 nice -n 15 /usr/sbin/taskpolicy -b Scripts/check-history.sh
nice -n 15 /usr/sbin/taskpolicy -b Scripts/check-history.sh --check-panel-paste
nice -n 15 /usr/sbin/taskpolicy -b Scripts/check-history.sh --record-demo
nice -n 15 /usr/sbin/taskpolicy -b Scripts/build-app.sh --universal
```
