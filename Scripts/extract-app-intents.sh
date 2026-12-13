#!/bin/bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
    printf 'Usage: %s APP SWIFT_BIN_DIR TARGET_TRIPLE STAGING_DIR\n' "$0" >&2
    exit 2
fi

app="$1"
bin_dir="$2"
triple="$3"
staging="$4"
root=$(cd "$(dirname "$0")/.." && pwd)
processor=$(xcrun --find appintentsmetadataprocessor)
toolchain=$(dirname "$(dirname "$(dirname "$(xcrun --find swiftc)")")")
sdk=$(xcrun --sdk macosx --show-sdk-path)
xcode_version=$(xcodebuild -version | awk '/^Build version / { print $3 }')

intent_source="$root/Sources/OpenClipboard/CaptureIntents.swift"
other_sources=()
for source in "$root"/Sources/OpenClipboard/*.swift; do
    if [[ "$source" != "$intent_source" ]]; then other_sources+=("$source"); fi
done
printf '%s\n' "$intent_source" "${other_sources[@]}" > "$staging/intent-sources.txt"
printf '%s\n' '["AppIntent", "AppShortcutsProvider"]' > "$staging/intent-protocols.json"
const_values="$staging/CaptureIntents.swiftconstvalues"

xcrun --sdk macosx swiftc -frontend -emit-silgen \
    -primary-file "$intent_source" "${other_sources[@]}" \
    -target "$triple" -sdk "$sdk" -swift-version 5 -module-name OpenClipboard \
    -I "$bin_dir/Modules" -I "$root/Sources/CSQLite" \
    -module-cache-path "$bin_dir/ModuleCache" \
    -D OPEN_CLIPBOARD_NATIVE_SHORTCUTS \
    -const-gather-protocols-file "$staging/intent-protocols.json" \
    -emit-const-values-path "$const_values" -o /dev/null
printf '%s\n' "$const_values" > "$staging/intent-constant-values.txt"

"$processor" \
    --toolchain-dir "$toolchain" --sdk-root "$sdk" --xcode-version "$xcode_version" \
    --platform-family macOS --deployment-target 14.0 --target-triple "$triple" \
    --module-name OpenClipboard --bundle-identifier dev.openclipboard.app \
    --binary-file "$app/Contents/MacOS/OpenClipboard" \
    --output "$app/Contents/Resources" \
    --source-file-list "$staging/intent-sources.txt" \
    --swift-const-vals-list "$staging/intent-constant-values.txt" \
    --compile-time-extraction --no-app-shortcuts-localization

if [[ ! -s "$app/Contents/Resources/Metadata.appintents/extract.actionsdata" ]]; then
    printf 'Xcode did not produce discoverable Open Clipboard actions.\n' >&2
    exit 1
fi
