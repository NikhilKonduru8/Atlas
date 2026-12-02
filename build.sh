#!/bin/bash
# Builds Atlas.app from the Swift package and signs it.
# Signing with your Apple Development identity keeps macOS permissions
# (Microphone, Accessibility, Input Monitoring, Screen Recording) across rebuilds.
set -euo pipefail
cd "$(dirname "$0")"

swift build -c release --arch arm64

# Assemble and sign outside the project folder: if it lives in an iCloud-synced place (Desktop,
# Documents), macOS tags every file there and codesign refuses to sign the app.
STAGE="${TMPDIR:-/tmp}/atlas-build"
APP="$STAGE/Atlas.app"
rm -rf "$STAGE" build
mkdir -p "$STAGE"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
BIN_DIR=$(swift build -c release --arch arm64 --show-bin-path)
cp "$BIN_DIR/Atlas" "$APP/Contents/MacOS/Atlas"
cp Support/Info.plist "$APP/Contents/Info.plist"
cp Support/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"

# Strip extended attributes (Finder info, quarantine…) that make codesign fail.
xattr -cr "$APP"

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
else
  mkdir -p build
  ditto "$APP" build/Atlas.app
  echo "Copied to build/Atlas.app (run with --install to put it in /Applications)"
fi
