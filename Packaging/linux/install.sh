#!/bin/sh
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Installs CursorSight for the current user, in ~/.local. No administrator password is needed.
#   ./install.sh            install, or update
#   ./install.sh --remove   remove it again; settings stay in ~/.config/CursorSight
set -eu
here=$(cd "$(dirname "$0")" && pwd)
base=$HOME/.local; lib=$base/lib/cursorsight; data=${XDG_DATA_HOME:-$base/share}
[ "$(id -u)" != 0 ] || { echo "Please run this as yourself, not as root."; exit 1; }

remove() {
  # Only a folder that really holds CursorSight.
  if [ -f "$lib/CursorSight" ]; then rm -rf "$lib"; fi
  rm -f "$base/bin/cursorsight" "$data/applications/io.github.cubicpostcode.CursorSight.desktop"
  for size in 16 24 32 48 256; do rm -f "$data/icons/hicolor/${size}x$size/apps/cursorsight.png"; done
}

case ${1:-} in
  --remove) remove; echo "CursorSight was removed. Your settings are still in ~/.config/CursorSight."; exit 0;;
  '') ;;
  *) echo "Usage: ./install.sh [--remove]"; exit 2;;
esac

if ! "$here/files/lib/cursorsight/CursorSight" --version >/dev/null 2>&1; then
  echo "CursorSight cannot start on this computer. This is what it says:"
  "$here/files/lib/cursorsight/CursorSight" --version || true
  echo "Nothing was installed. See README.txt for what it needs."
  exit 1
fi
if [ -e "$lib" ] && [ ! -f "$lib/CursorSight" ]; then echo "$lib already exists and is not CursorSight. Nothing was installed."; exit 1; fi
remove
mkdir -p "$base/lib" "$base/bin" "$data/applications"
cp -r "$here/files/lib/cursorsight" "$lib"
cp -r "$here/files/share/doc/cursorsight" "$lib/doc"
ln -s "$lib/CursorSight" "$base/bin/cursorsight"
sed "s|^Exec=.*|Exec=\"$lib/CursorSight\"|" "$here/files/share/applications/io.github.cubicpostcode.CursorSight.desktop" > "$data/applications/io.github.cubicpostcode.CursorSight.desktop"
for size in 16 24 32 48 256; do
  mkdir -p "$data/icons/hicolor/${size}x$size/apps"
  cp "$here/files/share/icons/hicolor/${size}x$size/apps/cursorsight.png" "$data/icons/hicolor/${size}x$size/apps/"
done
echo "CursorSight is installed. Start it from your applications menu."
echo "What works on this computer:"
"$lib/CursorSight" --status | sed 1d
