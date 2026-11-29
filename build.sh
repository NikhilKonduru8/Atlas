#!/bin/bash
# Builds Atlas.app from the Swift package and signs it.
# Signing with your Apple Development identity keeps macOS permissions
# (Microphone, Accessibility, Input Monitoring, Screen Recording) across rebuilds.
set -euo pipefail
cd "$(dirname "$0")"

swift build -c release --arch arm64

APP="build/Atlas.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
BIN_DIR=$(swift build -c release --arch arm64 --show-bin-path)
cp "$BIN_DIR/Atlas" "$APP/Contents/MacOS/Atlas"
cp Support/Info.plist "$APP/Contents/Info.plist"
cp Support/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"

IDENTITY=$(security find-identity -v -p codesigning | awk -F'"' '/Apple Development/ {print $2; exit}')
if [ -n "${IDENTITY}" ]; then
  codesign --force --deep --options runtime --entitlements Support/Atlas.entitlements --sign "$IDENTITY" "$APP"
  echo "Signed with: $IDENTITY"
else
  codesign --force --deep --entitlements Support/Atlas.entitlements --sign - "$APP"
  echo "Ad-hoc signed (permissions may need re-granting after each rebuild)"
fi

echo "Built $APP"

# ./build.sh --install → copy into /Applications (shows in Launchpad, Spotlight, Finder).
if [ "${1:-}" = "--install" ]; then
  pkill -x Atlas 2>/dev/null || true
  rm -rf /Applications/Atlas.app
  ditto "$APP" /Applications/Atlas.app
  echo "Installed /Applications/Atlas.app"
fi
