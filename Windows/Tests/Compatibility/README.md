# Mac 归档兼容检查

这里的 Swift 程序只在生成和校验测试样本时使用。Windows 安装包与日常构建不需要 Swift，也不运行 Mac 应用。

## 样本来源

- `main-0.19.69.ocarchive.gz` 来自 `6a8045e` 的 ClipboardCore。9 条记录包含重复属性列表引用、长 Unicode 正文、多对象选区、图片、隐藏富文本、带标题链接和无法转换的私有格式。预期迁入 8 条与 7 个分组。
- `stable-0.19.66.ocarchive.gz` 来自 `v0.19.66` 的 ClipboardCore。加上 `--legacy` 生成一个仍用简化 JSON 格式保存的智能分组，预期迁入 8 条与 8 个分组。对固定的 2026 年测试日期，「雾桥检索」匹配两条记录。

测试用 `HistoryStore.exportArchive` 生成样本。Swift 的 JSON 键顺序和 SQLite 页布局可能变化。断言比较内容、筛选结果和顺序，无需逐字节复刻归档文件。

## 复现往返

在 Windows 的项目根目录运行以下命令。指定一个尚不存在的输出路径，程序只生成测试数据。

```powershell
.\Windows\build.ps1 -Test
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --mac
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --defaults
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --panel --mac
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --swift-out .\Windows\.build\out.ocarchive
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --views-out .\Windows\.build\views.ocarchive
```

在有 Swift、SQLite 开发头文件和链接器的 Linux 环境中，从仓库根目录运行。每个版本用一个全新的临时目录。若自行指定 SDK，给两条 swiftc 命令传入一致的路径和链接参数。

```bash
set -eu
revision=6a8045e
work=$(mktemp -d)
repo="$PWD"
git archive "$revision" Sources/ClipboardCore Sources/CSQLite | tar -x -C "$work"
cd "$work"
swiftc -swift-version 5 -package-name OpenClipboard -I Sources/CSQLite \
  -whole-module-optimization -emit-module -emit-library -module-name ClipboardCore \
  Sources/ClipboardCore/*.swift -o libClipboardCore.so -emit-module-path ClipboardCore.swiftmodule
swiftc -swift-version 5 -I . -I Sources/CSQLite -L . -lClipboardCore \
  "$repo/Windows/Tests/Compatibility/MacArchiveFixture.swift" -o fixture
export LD_LIBRARY_PATH="$work:${LD_LIBRARY_PATH:-}"
./fixture "$work/fixture.ocarchive"
./fixture "$repo/Windows/.build/out.ocarchive" --check "$repo/Windows/.build/back-$revision.ocarchive"
for language in defaults defaults-en; do
  ./fixture "$repo/Windows/.build/views.ocarchive" "--$language" "$repo/Windows/.build/$language-$revision.ocarchive"
done
```

对 `v0.19.66` 重复上述流程，生成原始样本时在 `fixture.ocarchive` 后加 `--legacy`。两个版本都应报告 12 条、可见 11 条。手动置顶依次为「雾桥手记」和 Spring，「尾部查找」应命中「远航」。最后在 Windows 上验证 Swift 回传的两份文件。

```powershell
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --swift-in .\Windows\.build\back-6a8045e.ocarchive
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --swift-in .\Windows\.build\back-v0.19.66.ocarchive
foreach ($revision in '6a8045e', 'v0.19.66') {
    foreach ($language in 'defaults', 'defaults-en') {
        .\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --views-in ".\Windows\.build\$language-$revision.ocarchive"
    }
}
```

第二组用例模拟已有默认分组的 Mac。名称取自主线 HistoryCollectionLayout.swift 和中文资源。导入 Windows 的 9 条样本后，主线和稳定版均应只有 4 个默认智能分组，文本 6 条、链接 2 条、图像 1 条。「今天」的结果取决于测试时刻和所在时区。回传到 Windows 时应合并 9 条，只增加一个收纳迁入记录的普通分组。另测改名、改条件、同名自建列表和恢复旧版备份。

## 旧文件列表与图文混排

用相同编译参数把源文件换成 `SelectionFixture.swift`，二进制文件命名为 `selection`，运行 `./selection test.ocarchive`。主线与稳定版在本次测试中生成了相同内容，压缩后的 `selection.ocarchive.gz` 只随测试程序分发。归档含 11 条模拟记录，8 条应迁入，3 条因私密标记、不完整图组或错误文件列表跳过。来源应用名和路径均为测试数据。

```powershell
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --mac
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --mixed-out .\Windows\.build\mixed.ocarchive
```

在两个版本的 Swift 核心分别运行 `./fixture mixed.ocarchive --check mixed-back.ocarchive`，输出文件各用新名字。每次都应有 8 条记录，包括两份文件清单、三条富文本和三条纯文本。模拟日期在 2023 年，测试库按默认 30 天保留期重开后，8 条记录全部保存在迁入分组，首页可见数为 0。运行下列命令验证回传文件，确认合并 8 条且无新增。测试还会核对重复文件、中文、表情、内嵌图的替代文字、加粗和斜体样式。

```powershell
.\Windows\Tests\bin\Release\net48\OpenClipboard.Tests.exe --mixed-in .\Windows\.build\mixed-back.ocarchive
```

若要验证过滤行为，运行 `./selection privacy.ocarchive --privacy`。归档会多出 8 条演示数据，每条的最后一个对象带有零字节标记。连同原有 3 条跳过项，预期 19 条中 8 条有效、11 条跳过。重新导入时预计合并 8 条。`--mac` 还会核对仅出现在类型索引中的标记、手动排序、中英界面转换和 0.86.0 旧格式匹配。

这些检查覆盖主线存储和归档逻辑。AppKit 粘贴目标的具体渲染效果还需要在 Mac 桌面验证。
