#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Installs a finished package on an empty system, as root in a container, and checks that it is complete and leaves nothing behind.
#   usage: package-check.sh <folder with the packages> <folder tests/linux>
set -euo pipefail
packages=$1; tests=$2; export DEBIAN_FRONTEND=noninteractive LC_ALL=C.UTF-8
[ "$(id -u)" = 0 ] && [ -n "${CONTAINER:-}" ] || { echo 'Only for a throwaway container: set CONTAINER=1.'; exit 1; }
. /etc/os-release; echo "== $PRETTY_NAME, $(dpkg --print-architecture)"
ok() { echo "ok    $1"; }
complete() { # Every library is there, apart from those of the package itself.
  local missing; missing=$(find "$1" -name '*.so' -o -name CursorSight | xargs ldd 2>/dev/null | grep 'not found' | sort -u || true)
  [ -z "$missing" ] || { echo "FAIL  libraries: $missing"; exit 1; }
}
useradd -m person
apt-get update -q >/dev/null

# 1. The .deb, alone: what it needs must come by itself.
apt-get install -yq "$packages"/cursorsight_*_"$(dpkg --print-architecture)".deb >/tmp/apt.log 2>&1 || { tail -20 /tmp/apt.log; exit 1; }
complete /usr/lib/cursorsight; ok 'installs with everything it needs'
su person -c 'cursorsight --version'
su person -c 'cursorsight --status' > /tmp/status; grep -q '^Voice commands: ' /tmp/status; ! grep -q 'no speech recognizer' /tmp/status; ok 'starts, and finds its speech recognizer'

# 2. Used on a real (virtual) desktop, from its installed place.
apt-get install -yq xvfb xauth openbox picom espeak-ng pulseaudio pulseaudio-utils xdotool x11-utils imagemagick python3-gi gir1.2-gtk-3.0 gir1.2-atspi-2.0 curl procps dbus-x11 xz-utils >/tmp/apt.log 2>&1 || { tail -20 /tmp/apt.log; exit 1; }
su person -c "timeout 150 '$tests/run-integration.sh' '$tests/shell-check.sh' /usr/lib/cursorsight" > /tmp/shell.log 2>&1 || { tail -30 /tmp/shell.log; exit 1; }
grep -q 'Shell check passed' /tmp/shell.log; ok 'window, keyboard and first start'

# 3. The same on Wayland, where the system's GNOME is new enough to share its screen with permission.
case "$ID:$VERSION_ID" in debian:13 | ubuntu:26.04)
  apt-get install -yq --no-install-recommends gnome-shell xwayland xdg-desktop-portal xdg-desktop-portal-gnome xdg-desktop-portal-gtk gnome-control-center pipewire pipewire-pulse wireplumber dbus libglib2.0-bin fonts-dejavu-core adwaita-icon-theme libcap2-bin >/tmp/apt.log 2>&1 || { tail -20 /tmp/apt.log; exit 1; }
  setcap -r "$(command -v gnome-shell)" 2>/dev/null || true # A container may not give it the priority it asks for.
  mkdir -p /tmp/.X11-unix; chmod 1777 /tmp/.X11-unix
  # GNOME needs the system bus, which containers do not start. Without this folder, it does not look for systemd's login service.
  rm -rf /run/systemd/seats
  mkdir -p /run/dbus; [ -S /run/dbus/system_bus_socket ] || dbus-daemon --system --fork --nopidfile
  su person -c "LIMIT=90 '$tests/run-wayland.sh' bash '$tests/wayland-shell-check.sh' /usr/lib/cursorsight" > /tmp/wayland.log 2>&1 || { tail -60 /tmp/wayland.log; exit 1; }
  grep -q 'Wayland shell check passed' /tmp/wayland.log; ok 'Wayland: permission, window, second start'
  rm -f /tmp/.X11-unix/*
  su person -c "LIMIT=90 '$tests/run-wayland.sh' '$packages/tests/CursorSight.Tests' -class CursorSight.Tests.Linux.WaylandIntegrationTests" > /tmp/wayland.log 2>&1 || { tail -90 /tmp/wayland.log; exit 1; }
  grep 'Total:' /tmp/wayland.log; ok 'Wayland: pointer, screen, clicks, keys, shortcuts, password fields'
esac

# 4. The shortcuts on GNOME with X11, which keeps some keys for itself. Newer versions of GNOME have no X11 session.
case "$ID:$VERSION_ID" in debian:13 | ubuntu:24.04)
  [ "$ID" = debian ] || apt-get install -yq --no-install-recommends gnome-shell dbus libglib2.0-bin adwaita-icon-theme >/tmp/apt.log 2>&1 || { tail -20 /tmp/apt.log; exit 1; }
  rm -rf /run/systemd/seats
  mkdir -p /run/dbus; [ -S /run/dbus/system_bus_socket ] || dbus-daemon --system --fork --nopidfile
  su person -c "CURSORSIGHT_DESKTOP=gnome timeout 90 '$tests/run-integration.sh' '$packages/tests/CursorSight.Tests' -method CursorSight.Tests.Linux.LinuxIntegrationTests.Global_shortcuts_fire" > /tmp/gnome.log 2>&1 || { tail -60 /tmp/gnome.log; exit 1; }
  grep 'Total: 1,' /tmp/gnome.log; ok 'GNOME on X11: shortcuts'
esac

# 5. Removed completely.
apt-get purge -yq cursorsight >/dev/null 2>&1
[ -z "$(find /usr -ipath '*cursorsight*')" ] || { echo 'FAIL  left behind:'; find /usr -ipath '*cursorsight*'; exit 1; }; ok 'removed without a trace'

# 6. The archive, for one user.
cp "$packages"/cursorsight-*-linux-"$([ "$(uname -m)" = aarch64 ] && echo arm64 || echo x64)".tar.xz /tmp/c.tar.xz; chmod 644 /tmp/c.tar.xz
su person -c 'cd ~ && tar xf /tmp/c.tar.xz && cd cursorsight-*/ && ./install.sh > ~/log && ~/.local/bin/cursorsight --version && ./install.sh >/dev/null && ./install.sh --remove'
su person -c 'grep "^Voice commands: " ~/log; [ -z "$(find ~/.local -iname "*cursorsight*")" ]'; ok 'archive installs, updates and is removed'
echo "Package check passed on $PRETTY_NAME"
