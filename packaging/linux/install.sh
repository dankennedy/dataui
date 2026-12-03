#!/usr/bin/env bash
# Installs DataUi for the current user (no root needed): the app goes in ~/.local/opt/dataui, a
# `dataui` command in ~/.local/bin, and an entry with its icon in the applications menu.
#   bash install.sh              install or upgrade
#   bash install.sh --uninstall  remove the app (your connections and history are kept)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
target="$HOME/.local/opt/dataui"
bin="$HOME/.local/bin"
applications="$data/applications"
icons="$data/icons/hicolor/256x256/apps"

if [[ "${1:-}" == "--uninstall" ]]; then
    rm -rf "$target"
    rm -f "$bin/dataui" "$applications/dataui.desktop" "$icons/dataui.png"
    update-desktop-database "$applications" >/dev/null 2>&1 || true
    echo "DataUi removed. Your connections and history in $data/DataUi were kept."
    exit 0
fi

mkdir -p "$target" "$bin" "$applications" "$icons"
install -m 755 "$here/DataUi" "$target/DataUi"
install -m 644 "$here/dataui.png" "$icons/dataui.png"
ln -sf "$target/DataUi" "$bin/dataui"

cat > "$applications/dataui.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=DataUi
Comment=SQL client for SQL Server, Azure SQL, PostgreSQL, MySQL and SQLite
Exec=$target/DataUi
Icon=dataui
Terminal=false
Categories=Development;Database;
StartupWMClass=DataUi
EOF
update-desktop-database "$applications" >/dev/null 2>&1 || true
gtk-update-icon-cache -q "$data/icons/hicolor" >/dev/null 2>&1 || true

echo "DataUi installed. Start it from the applications menu, or run: dataui"
case ":$PATH:" in
    *":$bin:"*) ;;
    *) echo "Note: $bin is not on your PATH yet; log out and back in, or use $target/DataUi." ;;
esac

# Libraries the app uses that a minimal system may lack (Ubuntu 24.04 package names).
missing=()
need() { ldconfig -p 2>/dev/null | grep -q "$1" || missing+=("$2"); }
need "libicuuc.so" "libicu74"
need "libwebkit2gtk-4.1.so.0" "libwebkit2gtk-4.1-0"
need "libsecret-1.so.0" "libsecret-1-0"
need "libfontconfig.so.1" "libfontconfig1"
if ((${#missing[@]})); then
    echo
    echo "Some libraries DataUi uses are missing. Install them with:"
    echo "    sudo apt install ${missing[*]}"
    echo "(WebKitGTK is for F1 syntax help, libsecret for saving passwords; the rest are required.)"
fi
