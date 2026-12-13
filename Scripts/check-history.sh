#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."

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
swiftc -j 4 -parse-as-library -swift-version 5 -target "$(uname -m)-apple-macosx14.0" \
    -I "$bin_dir/Modules" -Xcc "-fmodule-map-file=$PWD/Sources/CSQLite/module.modulemap" \
    Tests/HistoryNavigationChecks/*.swift "${objects[@]}" -lsqlite3 -o "$work/HistoryNavigationChecks"
"$work/HistoryNavigationChecks"
