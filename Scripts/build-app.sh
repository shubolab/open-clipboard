#!/bin/bash
set -euo pipefail

cd "$(dirname "$0")/.."
case "${1:-}" in
    "") ;;
    --universal) ;;
    *) printf 'Usage: %s [--universal]\n' "$0" >&2; exit 2 ;;
esac

mkdir -p dist
staging=$(mktemp -d "$PWD/dist/.staging.XXXXXXXX")
trap 'rm -rf "$staging"' EXIT

# Opt in per checkout by creating .git/open-clipboard-releases. Keep local
# source snapshots when several universal builds finish between releases.
queue="$PWD/.git/open-clipboard-releases"
release_inputs() (
    export GIT_INDEX_FILE="$staging/release.index"
    git read-tree --empty &&
        git add -- Package.swift Packaging Scripts Sources Tests &&
        git write-tree
)
queue_release() (
    export GIT_INDEX_FILE="$staging/release.index"
    local version tree
    [[ "$(release_inputs)" = "$inputs" ]] || return 1
    version=$(plutil -extract CFBundleShortVersionString raw "$1/Contents/Info.plist") || return 1
    [[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || return 1
    git add -- README.md Docs || return 1
    tree=$(git write-tree) || return 1
    git archive --format=tar.gz --output="$staging/source.tar.gz" "$tree" || return 1
    mv "$staging/source.tar.gz" "$queue/$version-$tree.tar.gz"
)
inputs=
if [[ "${1:-}" = --universal && -d "$queue" ]]; then
    inputs=$(release_inputs) || echo "Unable to snapshot release inputs" >&2
fi

app="$staging/Open Clipboard.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp Packaging/Info.plist "$app/Contents/Info.plist"
cp Packaging/OpenClipboard.sdef "$app/Contents/Resources/"
ditto Packaging/Localization "$app/Contents/Resources"
mkdir -p "$app/Contents/Library/LaunchAgents"
cp Packaging/dev.openclipboard.app.recovery.plist "$app/Contents/Library/LaunchAgents/"
compile_flags=(-j 4 -c release -Xswiftc -Osize -Xswiftc -no-whole-module-optimization)

native_shortcuts=false
if xcrun --find appintentsmetadataprocessor >/dev/null 2>&1; then
    native_shortcuts=true
    compile_flags+=(-Xswiftc -DOPEN_CLIPBOARD_NATIVE_SHORTCUTS)
fi

host_architecture=$(uname -m)
host_cache="$PWD/.build/$host_architecture-apple-macosx/debug/ModuleCache"
host_flags=()
if [[ -d "$host_cache" ]]; then
    host_flags=(-Xswiftc -module-cache-path -Xswiftc "$host_cache")
fi

if [[ "${1:-}" == "--universal" ]]; then
    for architecture in arm64 x86_64; do
        triple="$architecture-apple-macosx14.0"
        if [[ "$architecture" == "$host_architecture" ]]; then
            swift build "${compile_flags[@]}" "${host_flags[@]}" --triple "$triple" --product OpenClipboard
        else
            swift build "${compile_flags[@]}" --triple "$triple" --product OpenClipboard
        fi
        bin_dir=$(swift build -j 4 -c release --triple "$triple" --show-bin-path)
        cp "$bin_dir/OpenClipboard" "$staging/$architecture"
    done
    lipo -create "$staging/arm64" "$staging/x86_64" -output "$app/Contents/MacOS/OpenClipboard"
else
    triple="$host_architecture-apple-macosx14.0"
    swift build "${compile_flags[@]}" "${host_flags[@]}" --product OpenClipboard
    bin_dir=$(swift build -j 4 -c release --show-bin-path)
    install -m 755 "$bin_dir/OpenClipboard" "$app/Contents/MacOS/OpenClipboard"
fi
chmod 755 "$app/Contents/MacOS/OpenClipboard"

swift Packaging/DrawIcon.swift "$staging/AppIcon.iconset"
iconutil -c icns "$staging/AppIcon.iconset" -o "$app/Contents/Resources/AppIcon.icns"
if $native_shortcuts; then
    Scripts/extract-app-intents.sh "$app" "$bin_dir" "$triple" "$staging"
fi
codesign --force --sign - "$app"
if [[ -d "dist/Open Clipboard.app" ]]; then
    mv "dist/Open Clipboard.app" "$staging/previous.app"
fi
if ! mv "$app" "dist/Open Clipboard.app"; then
    if [[ -d "$staging/previous.app" ]]; then
        mv "$staging/previous.app" "dist/Open Clipboard.app"
    fi
    exit 1
fi
if [[ -n "$inputs" ]]; then
    queue_release "dist/Open Clipboard.app" ||
        echo "Skipped release snapshot: build inputs changed or archive failed" >&2
fi
printf '%s\n' "$PWD/dist/Open Clipboard.app"
