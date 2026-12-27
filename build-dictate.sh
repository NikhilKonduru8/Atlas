#!/bin/bash
# Builds "Atlas Dictate.app" (dictation only) from the Swift package and signs it.
# Signing with your Apple Development identity keeps macOS permissions
# (Microphone, Accessibility, Input Monitoring) across rebuilds.
set -euo pipefail
cd "$(dirname "$0")"

swift build -c release --arch arm64 --product AtlasDictate

# Assemble and sign outside the project folder: if it lives in an iCloud-synced place (Desktop,
# Documents), macOS tags every file there and codesign refuses to sign the app.
APP_NAME="Atlas Dictate.app"
STAGE="${TMPDIR:-/tmp}/atlas-dictate-build"
APP="$STAGE/$APP_NAME"
ENTITLEMENTS="Support/AtlasDictate/AtlasDictate.entitlements"
rm -rf "$STAGE" "build/$APP_NAME"
mkdir -p "$STAGE"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
BIN_DIR=$(swift build -c release --arch arm64 --show-bin-path)
cp "$BIN_DIR/AtlasDictate" "$APP/Contents/MacOS/AtlasDictate"
cp Support/AtlasDictate/Info.plist "$APP/Contents/Info.plist"
cp Support/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"

# Strip extended attributes (Finder info, quarantine…) that make codesign fail.
xattr -cr "$APP"

IDENTITY=$(security find-identity -v -p codesigning | awk -F'"' '/Apple Development/ {print $2; exit}')
if [ -n "${IDENTITY}" ]; then
  codesign --force --deep --options runtime --entitlements "$ENTITLEMENTS" --sign "$IDENTITY" "$APP"
  echo "Signed with: $IDENTITY"
else
  codesign --force --deep --entitlements "$ENTITLEMENTS" --sign - "$APP"
  echo "Ad-hoc signed (permissions may need re-granting after each rebuild)"
fi

echo "Built $APP"

# ./build-dictate.sh --install → copy into /Applications (shows in Launchpad, Spotlight, Finder).
if [ "${1:-}" = "--install" ]; then
  pkill -x AtlasDictate 2>/dev/null || true
  rm -rf "/Applications/$APP_NAME"
  ditto "$APP" "/Applications/$APP_NAME"
  echo "Installed /Applications/$APP_NAME"
else
  mkdir -p build
  ditto "$APP" "build/$APP_NAME"
  echo "Copied to build/$APP_NAME (run with --install to put it in /Applications)"
fi
