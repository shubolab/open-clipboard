#!/bin/bash
# Ask Launch Services to run the packaged app's read-only permission check.
# Running the binary from a shell can instead report the terminal's permission.
set -euo pipefail
cd "$(dirname "$0")/.."
app="$PWD/dist/Open Clipboard.app"
if [[ ! -d "$app" ]] || [[ "$(plutil -extract CFBundleVersion raw "$app/Contents/Info.plist")" -lt 77 ]]; then
    echo "Build Open Clipboard 0.19.11 or newer with Scripts/build-app.sh first." >&2
    exit 2
fi
output=$(mktemp "${TMPDIR:-/tmp}/open-clipboard-permission.XXXXXXXX")
trap 'rm -f "$output"' EXIT
# A warm launch can exit before open -W obtains the PID. Wait for the single
# complete output line instead, with a bound for launches that macOS rejects.
open -n -g --stdout "$output" "$app" --args --check-auto-paste
for ((attempt = 0; attempt < 100; attempt++)); do
    if IFS= read -r status < "$output"; then
        case "$status" in
            event-posting=allowed) echo "$status"; exit 0 ;;
            event-posting=denied) echo "$status"; exit 1 ;;
            *) break ;;
        esac
    fi
    sleep 0.1
done
echo "The application did not return its permission status." >&2
exit 2
