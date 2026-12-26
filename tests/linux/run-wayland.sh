#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Runs a command in a private GNOME Wayland desktop without a screen, with its own D-Bus session, portals, PipeWire and
# speech service. Nothing touches the user's real session.
#   usage: run-wayland.sh <command> [arguments...]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
export WORK="$work" HERE="$here" HOME="$work/home" XDG_RUNTIME_DIR="$work/run" XDG_CONFIG_HOME="$work/config" XDG_DATA_HOME="$work/data" XDG_STATE_HOME="$work/state" XDG_CACHE_HOME="$work/cache"
mkdir -p "$HOME" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME/applications" "$XDG_STATE_HOME" "$XDG_CACHE_HOME"; chmod 700 "$XDG_RUNTIME_DIR"
export XDG_SESSION_TYPE=wayland XDG_CURRENT_DESKTOP=GNOME GDK_BACKEND=wayland WAYLAND_DISPLAY=cursorsight-test LIBGL_ALWAYS_SOFTWARE=1 TMPDIR="$XDG_RUNTIME_DIR"
export CURSORSIGHT_SAMPLE_LOG="$work/sample.log" CURSORSIGHT_INTEGRATION=wayland
unset DISPLAY PULSE_SERVER
: > "$CURSORSIGHT_SAMPLE_LOG"
# The desktop only gives shortcuts to an installed app.
sed 's|^Exec=.*|Exec=/bin/true|' "$here/../../Packaging/linux/io.github.cubicpostcode.CursorSight.desktop" > "$XDG_DATA_HOME/applications/io.github.cubicpostcode.CursorSight.desktop"

cat > "$work/session.sh" <<'S'
set -u
gsettings set org.gnome.desktop.interface toolkit-accessibility true
gsettings set org.gnome.desktop.interface enable-animations false
gsettings set org.gnome.shell welcome-dialog-last-shown-version 999
pipewire > "$WORK/pipewire.log" 2>&1 &
sleep 0.3
wireplumber > "$WORK/wireplumber.log" 2>&1 &
pipewire-pulse > "$WORK/pulse.log" 2>&1 &
env -u WAYLAND_DISPLAY gnome-shell --headless --wayland-display="$WAYLAND_DISPLAY" --virtual-monitor 1280x800 > "$WORK/shell.log" 2>&1 &
for _ in $(seq 100); do gdbus call --session -d org.gnome.Mutter.RemoteDesktop -o /org/gnome/Mutter/RemoteDesktop -m org.freedesktop.DBus.Peer.Ping > /dev/null 2>&1 && break; sleep 0.2; done
# A real session tells apps where Xwayland is. CursorSight's own window uses it.
export DISPLAY=":$(ls /tmp/.X11-unix | sed -n 's/^X//p' | head -n 1)" XAUTHORITY="$(ls "$XDG_RUNTIME_DIR"/.mutter-Xwaylandauth.* | head -n 1)"
speech-dispatcher --spawn > /dev/null 2>&1 || true
python3 "$HERE/sample_window.py" "$CURSORSIGHT_SAMPLE_LOG" --fullscreen > "$WORK/sample.err" 2>&1 &
python3 "$HERE/approve.py" 2> /dev/null &
sleep 3
# GNOME starts with its overview open, which keeps clicks and keys away from windows.
gdbus call --session -d org.gnome.Shell -o /org/gnome/Shell -m org.freedesktop.DBus.Properties.Set org.gnome.Shell OverviewActive '<false>'
sleep 1
status=0
timeout "${LIMIT:-100}" "$@" || status=$?
if [ $status -ne 0 ]; then echo "--- GNOME"; tail -n 15 "$WORK/shell.log"; echo "--- PipeWire"; tail -n 5 "$WORK/pipewire.log"; cat "$WORK/sample.err"; fi
kill $(jobs -p) 2> /dev/null || true
pkill -f "$XDG_RUNTIME_DIR/speech-dispatcher" 2> /dev/null || true
exit $status
S
status=0
dbus-run-session -- bash "$work/session.sh" "$@" 2> "$work/session.err" || status=$?
[ $status -eq 0 ] || grep -vE 'dbus-daemon|deprecated|portals.conf|RealtimeKit|^$' "$work/session.err" | tail -n 25
sleep 0.5
rm -rf "$work" 2> /dev/null || true
exit $status
