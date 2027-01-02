#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -lt 1 ]; then
  echo "Usage: $0 <manifest-dir> [psylaunch-dir] [out-dir]" >&2
  exit 1
fi

MANIFEST_DIR="$(cd "$1" && pwd)"
PSYLAUNCH_DIR="$(cd "${2:-$(dirname "$0")/../..}" && pwd)"
OUT_DIR="${3:-$(pwd)/dist-linux}"
ARCH="${PSYLAUNCH_ARCH:-$(uname -m)}"
case "$ARCH" in
  aarch64|arm64) ARCH="arm64" ;;
  *) ARCH="x86_64" ;;
esac

eval "$(/usr/bin/python3 - "$MANIFEST_DIR" <<'PY'
import json, pathlib, shlex, sys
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
print("DISPLAY_NAME=" + shlex.quote(display_name))
print("APP_ID=" + shlex.quote(p["appId"]))
print("VERSION=" + shlex.quote(p["version"]))
print("URI_SCHEME=" + shlex.quote(p.get("uriScheme", "")))
print("DISCORD_ID=" + shlex.quote(discord_id))
PY
)"

mkdir -p "$OUT_DIR"
PKG_NAME="${PRODUCT_ID}-${VERSION}-linux-${ARCH}"
STAGE="$OUT_DIR/$PKG_NAME"
rm -rf "$STAGE"
mkdir -p "$STAGE"

cp -R "$PSYLAUNCH_DIR/platforms/linux/psylaunch_core" "$STAGE/psylaunch_core"
cp -R "$PSYLAUNCH_DIR/platforms/linux/psylaunch_gtk" "$STAGE/psylaunch_gtk"
cp -R "$MANIFEST_DIR/." "$STAGE/"
cp "$PSYLAUNCH_DIR/core/std_controls.json" "$STAGE/std_controls.json"
cp "$PSYLAUNCH_DIR/core/theme_tokens.json" "$STAGE/theme_tokens.json"
cp "$PSYLAUNCH_DIR/LICENSE" "$STAGE/LICENSE"
cp "$PSYLAUNCH_DIR/THIRD_PARTY_NOTICES.md" "$STAGE/THIRD_PARTY_NOTICES.md"
find "$STAGE" -name "__pycache__" -type d -exec rm -rf {} +

cat > "$STAGE/$PRODUCT_ID" <<'SH'
#!/usr/bin/env bash
HERE="$(cd "$(dirname "$0")" && pwd)"
export PSYLAUNCH_INSTALL_DIR="$HERE"
export PSYLAUNCH_RESOURCES="$HERE"
export PYTHONPATH="$HERE${PYTHONPATH:+:$PYTHONPATH}"
exec /usr/bin/python3 -m psylaunch_gtk "$@"
SH
chmod +x "$STAGE/$PRODUCT_ID"

MIME_TYPES=""
[ -n "$URI_SCHEME" ] && MIME_TYPES="${MIME_TYPES}x-scheme-handler/${URI_SCHEME};"
[ -n "$DISCORD_ID" ] && MIME_TYPES="${MIME_TYPES}x-scheme-handler/discord-${DISCORD_ID};"

cat > "$STAGE/${APP_ID}.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=${DISPLAY_NAME}
Exec=${PRODUCT_ID} %u
Terminal=false
Categories=Game;
MimeType=${MIME_TYPES}
DESKTOP

cat > "$STAGE/install.sh" <<SH
#!/usr/bin/env bash
set -euo pipefail
HERE="\$(cd "\$(dirname "\$0")" && pwd)"
PREFIX="\${HOME}/.local"
mkdir -p "\$PREFIX/bin" "\$PREFIX/share/applications"
ln -sf "\$HERE/${PRODUCT_ID}" "\$PREFIX/bin/${PRODUCT_ID}"
sed "s|^Exec=.*|Exec=\$HERE/${PRODUCT_ID} %u|" "\$HERE/${APP_ID}.desktop" > "\$PREFIX/share/applications/${APP_ID}.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "\$PREFIX/share/applications" || true
SH
chmod +x "$STAGE/install.sh"

cat > "$STAGE/uninstall.sh" <<SH
#!/usr/bin/env bash
set -euo pipefail
PREFIX="\${HOME}/.local"
rm -f "\$PREFIX/bin/${PRODUCT_ID}" "\$PREFIX/share/applications/${APP_ID}.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "\$PREFIX/share/applications" || true
SH
chmod +x "$STAGE/uninstall.sh"

TAR_PATH="$OUT_DIR/${PKG_NAME}.tar.xz"
tar -C "$OUT_DIR" -cJf "$TAR_PATH" "$PKG_NAME"
echo "$TAR_PATH"
