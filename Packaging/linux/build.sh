#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Builds the GNU/Linux packages of CursorSight in Packaging/out: a .deb for Debian, Ubuntu and their relatives, and an archive with
# a small installer for all others. Nothing else needs to be installed for .NET.
#   usage: build.sh [x64|arm64]      default: the kind of this computer
#   needs: the .NET SDK, python3 and dpkg-deb. PUBLISHED=<folder> packs a finished self-contained publish instead of making one.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd); root=$(cd "$here/../.." && pwd); out=${OUT:-$root/Packaging/out}
arch=${1:-$([ "$(uname -m)" = aarch64 ] && echo arm64 || echo x64)}
case $arch in x64) deb=amd64;; arm64) deb=arm64;; *) echo "Unknown kind of computer: $arch" >&2; exit 2;; esac
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
mkdir -p "$out"

app=${PUBLISHED:-$work/publish}
if [ -z "${PUBLISHED:-}" ]; then
  dotnet publish "$root/src/CursorSight.Desktop" -c Release -f net11.0 -r "linux-$arch" --self-contained -o "$app"
fi
[ -f "$app/speech/model/am/final.mdl" ] || { echo "The speech model is missing from $app" >&2; exit 1; }

# One tree for both packages: usr/lib/cursorsight has the program, the rest makes it show up in menus.
tree=$work/tree; lib=$tree/usr/lib/cursorsight; doc=$tree/usr/share/doc/cursorsight
mkdir -p "$lib" "$doc" "$tree/usr/bin" "$tree/usr/share/applications" "$tree/usr/share/metainfo"
cp -r "$app/." "$lib/"
# Only for tracing .NET itself, and it needs a library that current systems do not have.
rm -f "$lib/libcoreclrtraceptprovider.so"
ln -s ../lib/cursorsight/CursorSight "$tree/usr/bin/cursorsight"
cp "$here/io.github.cubicpostcode.CursorSight.desktop" "$tree/usr/share/applications/"
sed "s/@VERSION@/$version/; s/@DATE@/$(date -u +%F)/" "$here/metainfo.xml" > "$tree/usr/share/metainfo/io.github.cubicpostcode.CursorSight.metainfo.xml"
for size in 16 24 32 48 256; do
  icons=$tree/usr/share/icons/hicolor/${size}x$size/apps; mkdir -p "$icons"
  cp "$root/Packaging/Assets/Square44x44Logo.targetsize-$size.png" "$icons/cursorsight.png"
done
python3 "$root/Packaging/make_notices.py" "$app/CursorSight.deps.json" "$doc/THIRD-PARTY-NOTICES.txt" "$here/speech-licences.txt"
{
  echo "CursorSight $version"
  echo "Copyright (C) 2026 Cubic Postcode"
  echo "Source: https://github.com/cubicpostcode/CursorSight"
  echo
  echo "Free software under the GNU General Public License, version 3 or (at your option) any later version. The full text follows."
  echo "Software by others in this package, with its licences: THIRD-PARTY-NOTICES.txt in this folder."
  echo
  cat "$root/LICENSE"
} > "$doc/copyright"
find "$tree" -type d -exec chmod 755 {} +
find "$tree" -type f -exec chmod 644 {} +
chmod 755 "$lib/CursorSight" "$lib/createdump"

# ---- the .deb
size=$(du -sk "$tree" | cut -f1)
mkdir "$tree/DEBIAN"
cat > "$tree/DEBIAN/control" <<C
Package: cursorsight
Version: ${version/-/\~}
Architecture: $deb
Maintainer: Cubic Postcode
Installed-Size: $size
Section: utils
Priority: optional
Homepage: https://github.com/cubicpostcode/CursorSight
Depends: libc6 (>= 2.28), libgcc-s1, libstdc++6, libatomic1, libicu78 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu80 | libicu82, libssl3t64 | libssl3 | libssl1.1, ca-certificates, libfontconfig1, libx11-6, libxext6, libxi6, libxrandr2, libxtst6, libxcursor1, libice6, libsm6, libpulse0, at-spi2-core, speech-dispatcher
Recommends: speech-dispatcher-espeak-ng, libpipewire-0.3-0t64 | libpipewire-0.3-0, libvulkan1, mesa-vulkan-drivers
Description: speaks what is under the mouse pointer
 CursorSight helps blind and low-vision people to use the mouse pointer. It
 speaks the name of what is under the pointer, reads text in pictures, and says
 where the pointer is. The computer can also be controlled by voice, offline.
 .
 It works on X11 and Wayland. On Wayland, the desktop asks for your permission
 first, and the rulers are not available.
C
deb_file=$out/cursorsight_${version/-/\~}_$deb.deb
rm -f "$deb_file"; dpkg-deb --root-owner-group -Zxz -z6 --build "$tree" "$deb_file" >/dev/null
rm -r "$tree/DEBIAN"

# ---- the archive
name=cursorsight-$version-linux-$arch
mkdir "$work/$name"
mv "$tree/usr" "$work/$name/files"
cp "$here/install.sh" "$here/README.txt" "$work/$name/"; chmod 755 "$work/$name/install.sh"
tar -C "$work" --owner=0 --group=0 --sort=name -cJf "$out/$name.tar.xz" "$name"

cd "$out" && sha256sum "$(basename "$deb_file")" "$name.tar.xz" | tee "SHA256SUMS-$arch.txt"
