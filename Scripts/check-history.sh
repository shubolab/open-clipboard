#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."

case "${1:-}" in
    "") sources=(Tests/HistoryNavigationChecks/*.swift) ;;
    --record-demo) sources=(Scripts/RecordDemo.swift) ;;
    --check-panel-paste) sources=(Scripts/CheckPanelPaste.swift) ;;
    --measure-drag) sources=(Scripts/CheckDragMemory.swift) ;;
    --measure-capture) sources=(Scripts/CheckCaptureMemory.swift) ;;
    --measure-images) sources=(Scripts/CheckImageMemory.swift) ;;
    --measure-paging) sources=(Scripts/MeasureHistoryPaging.swift) ;;
    *) echo "Usage: $0 [--record-demo|--check-panel-paste|--measure-drag|--measure-images|--measure-capture|--measure-paging]" >&2; exit 2 ;;
esac

# Link the current macOS target without launching its menu bar entry point.
swift build -j 4 --target OpenClipboard
bin_dir=$(swift build -j 4 --show-bin-path)
work=$(mktemp -d "${TMPDIR:-/tmp}/open-clipboard-navigation.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
objects=()
for target in ClipboardCore OpenClipboard; do
    for source in Sources/"$target"/*.swift; do
        [[ "$source" == Sources/OpenClipboard/main.swift ]] && continue
        objects+=("$bin_dir/$target.build/${source##*/}.o")
    done
done
# Compile the check files together and reuse the target's imported SDK modules.
swiftc -j 4 -whole-module-optimization -Onone -module-cache-path "$bin_dir/ModuleCache" \
    -parse-as-library -swift-version 5 -target "$(uname -m)-apple-macosx14.0" \
    -I "$bin_dir/Modules" -Xcc "-fmodule-map-file=$PWD/Sources/CSQLite/module.modulemap" \
    "${sources[@]}" "${objects[@]}" -lsqlite3 -o "$work/HistoryNavigationChecks"

# AppKit can end a command-line process with status zero before its async
# checks finish. Verify the marker reached only after the last assertion.
run_checks() {
    local suite=$1
    shift
    "$work/HistoryNavigationChecks" "$@" | tee "$work/checks.log"
    if ! grep -Fxq "Completed $suite checks" "$work/checks.log"; then
        echo "Incomplete $suite checks" >&2
        return 1
    fi
}

if [[ "${1:-}" == --record-demo ]]; then
    # Use the same localized controls and labels as the packaged application.
    app="$work/Demo.app"
    mkdir -p "$app/Contents/MacOS"
    mv "$work/HistoryNavigationChecks" "$app/Contents/MacOS/OpenClipboard"
    cp Packaging/Info.plist "$app/Contents/Info.plist"
    plutil -replace CFBundleIdentifier -string dev.openclipboard.recording "$app/Contents/Info.plist"
    plutil -remove CFBundleURLTypes "$app/Contents/Info.plist"
    ditto Packaging/Localization "$app/Contents/Resources"
    "$app/Contents/MacOS/OpenClipboard" -AppleLanguages '(zh-Hans)' -AppleLocale zh_CN
    mkdir -p Docs
    mv "$work/history-panel.gif" Docs/history-panel.gif
    mv "$work/history-panel.jpg" Docs/history-panel.jpg
elif [[ "${1:-}" == --measure-paging ]]; then
    # A fresh process per layout gives each AppKit view its own peak footprint.
    for layout in rich compact grid; do
        run_checks paging "$layout"
    done
elif [[ "${1:-}" == --measure-capture ]]; then
    for kind in image text; do
        for mode in new repeat changed; do
            run_checks capture "$kind" "$mode" "$work"
        done
    done
elif [[ "${1:-}" == --measure-images ]]; then
    for mode in seed card tiff tiff-preview group-preview inspector preview whole edit text list plain original full richcard richpreview textpage textmatches links exclusion files; do
        run_checks image "$mode" "$work"
    done
elif [[ "${1:-}" == --measure-drag ]]; then
    run_checks drag seed "$work"
    for trial in 1 2 3; do
        run_checks drag deferred "$work"
        run_checks drag inline "$work"
    done
elif [[ "${1:-}" == --check-panel-paste ]]; then
    # This opt-in test briefly focuses its own receiver and the menu-bar picker.
    # It passes recorded events through a private pipe, never to the system.
    run_checks "panel paste" --test-mode --data-directory "$work/history"
else
    run_checks editor --editor
    run_checks navigation --navigation
    run_checks history
fi
