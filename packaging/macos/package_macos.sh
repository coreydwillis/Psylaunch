#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -lt 1 ]; then
  echo "Usage: $0 <manifest-dir> [psylaunch-dir] [out-dir]" >&2
  exit 1
fi

MANIFEST_DIR="$(cd "$1" && pwd)"
PSYLAUNCH_DIR="$(cd "${2:-$(dirname "$0")/../..}" && pwd)"
OUT_DIR="${3:-$(pwd)/dist-macos}"
ARCH="${PSYLAUNCH_ARCH:-$(uname -m)}"
case "$ARCH" in
  arm64|aarch64) ARCH="arm64" ;;
  *) ARCH="x64" ;;
esac

eval "$(/usr/bin/python3 - "$MANIFEST_DIR" <<'PY'
import html, json, pathlib, shlex, sys
mdir = pathlib.Path(sys.argv[1])
m = json.loads((mdir / "launcher.json").read_text(encoding="utf-8"))
p = m["product"]
name_key = p.get("nameKey", "")
display_name = p["id"]
for rel in ("uiStrings/strings.json", "strings.json"):
    spath = mdir / rel
    if spath.is_file():
        sdoc = json.loads(spath.read_text(encoding="utf-8"))
        table = sdoc.get("strings", sdoc) if isinstance(sdoc, dict) else {}
        if isinstance(table, dict) and isinstance(table.get(name_key), str) and table[name_key].strip():
            display_name = table[name_key].strip()
        break
discord_id = str(p.get("discordAppId") or m.get("capabilities", {}).get("multiplayer", {}).get("discordAppId", "") or "")
print("PRODUCT_ID=" + shlex.quote(p["id"]))
print("DISPLAY_NAME_XML=" + shlex.quote(html.escape(display_name, quote=False)))
print("APP_ID=" + shlex.quote(p["appId"]))
print("VERSION=" + shlex.quote(p["version"]))
print("URI_SCHEME=" + shlex.quote(p.get("uriScheme", "")))
print("DISCORD_ID=" + shlex.quote(discord_id))
PY
)"

mkdir -p "$OUT_DIR"
APP_BUNDLE="$OUT_DIR/${PRODUCT_ID}.app"
rm -rf "$APP_BUNDLE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

swift build --package-path "$PSYLAUNCH_DIR/platforms/macos" -c release
BIN_PATH="$(swift build --package-path "$PSYLAUNCH_DIR/platforms/macos" -c release --show-bin-path)/PsylaunchMac"
cp "$BIN_PATH" "$APP_BUNDLE/Contents/MacOS/$PRODUCT_ID"
chmod +x "$APP_BUNDLE/Contents/MacOS/$PRODUCT_ID"

cp -R "$MANIFEST_DIR/." "$APP_BUNDLE/Contents/Resources/"
cp "$PSYLAUNCH_DIR/core/std_controls.json" "$APP_BUNDLE/Contents/Resources/std_controls.json"
cp "$PSYLAUNCH_DIR/core/theme_tokens.json" "$APP_BUNDLE/Contents/Resources/theme_tokens.json"
cp "$PSYLAUNCH_DIR/LICENSE" "$APP_BUNDLE/Contents/Resources/LICENSE"
cp "$PSYLAUNCH_DIR/THIRD_PARTY_NOTICES.md" "$APP_BUNDLE/Contents/Resources/THIRD_PARTY_NOTICES.md"

ICON_XML=""
if [ -f "$MANIFEST_DIR/icon.icns" ]; then
  cp "$MANIFEST_DIR/icon.icns" "$APP_BUNDLE/Contents/Resources/icon.icns"
  ICON_XML="<key>CFBundleIconFile</key><string>icon.icns</string>"
fi

URL_SCHEMES_XML=""
if [ -n "$URI_SCHEME" ] || [ -n "$DISCORD_ID" ]; then
  SCHEMES=""
  [ -n "$URI_SCHEME" ] && SCHEMES="${SCHEMES}<string>${URI_SCHEME}</string>"
  [ -n "$DISCORD_ID" ] && SCHEMES="${SCHEMES}<string>discord-${DISCORD_ID}</string>"
  URL_SCHEMES_XML="<key>CFBundleURLTypes</key><array><dict><key>CFBundleURLName</key><string>${APP_ID}</string><key>CFBundleURLSchemes</key><array>${SCHEMES}</array></dict></array>"
fi

cat > "$APP_BUNDLE/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>${PRODUCT_ID}</string>
  <key>CFBundleIdentifier</key><string>${APP_ID}</string>
  <key>CFBundleName</key><string>${PRODUCT_ID}</string>
  <key>CFBundleDisplayName</key><string>${DISPLAY_NAME_XML}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSLocalNetworkUsageDescription</key><string>${DISPLAY_NAME_XML} discovers and connects to local multiplayer rooms on your network.</string>
  ${ICON_XML}
  ${URL_SCHEMES_XML}
</dict>
</plist>
PLIST

# Optional signing & notarization (leave unset for unsigned local builds):
if [ -n "${CODESIGN_IDENTITY:-}" ]; then
  codesign --force --deep --options runtime --sign "$CODESIGN_IDENTITY" "$APP_BUNDLE"
fi

DMG_NAME="${PRODUCT_ID}-${VERSION}-macos-${ARCH}.dmg"
if command -v hdiutil >/dev/null 2>&1; then
  hdiutil create -volname "$PRODUCT_ID" -srcfolder "$APP_BUNDLE" -ov -format UDZO "$OUT_DIR/$DMG_NAME"
  if [ -n "${APPLE_NOTARY_PROFILE:-}" ]; then
    xcrun notarytool submit "$OUT_DIR/$DMG_NAME" --keychain-profile "$APPLE_NOTARY_PROFILE" --wait
    xcrun stapler staple "$OUT_DIR/$DMG_NAME"
  fi
fi

echo "Packaged macOS app at $APP_BUNDLE"
