#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Runs the GNU/Linux integration tests in a private virtual X11 desktop, with its own D-Bus session, accessibility bus,
# speech service and sound server. Nothing touches the user's real session.
# CURSORSIGHT_COMPOSITOR=0 leaves out the compositor, as on some light desktops.
# CURSORSIGHT_DESKTOP=gnome uses GNOME on X11 instead of a light window manager.
#   usage: run-integration.sh <command that runs the tests> [arguments...]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
export XDG_RUNTIME_DIR="$work/run" XDG_CONFIG_HOME="$work/config" HOME="$work/home"
export XDG_SESSION_TYPE=x11 GDK_BACKEND=x11 NO_AT_BRIDGE=0 LIBGL_ALWAYS_SOFTWARE=1
unset WAYLAND_DISPLAY PULSE_SERVER
mkdir -p "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$HOME"; chmod 700 "$XDG_RUNTIME_DIR"
export CURSORSIGHT_SAMPLE_LOG="$work/sample.log" CURSORSIGHT_INTEGRATION=1
export CURSORSIGHT_COMPOSITOR=${CURSORSIGHT_COMPOSITOR:-1} TMPDIR="$XDG_RUNTIME_DIR"
: > "$CURSORSIGHT_SAMPLE_LOG"

cat > "$work/session.sh" <<'S'
set -eu
if [ "${CURSORSIGHT_DESKTOP:-}" = gnome ]; then
  CURSORSIGHT_COMPOSITOR=0
  gsettings set org.gnome.desktop.interface enable-animations false
  gsettings set org.gnome.shell welcome-dialog-last-shown-version 999
  gnome-shell --x11 >"$XDG_RUNTIME_DIR/gnome.log" 2>&1 &
  overview() { gdbus call --session -d org.gnome.Shell -o /org/gnome/Shell -m org.freedesktop.DBus.Properties.Set org.gnome.Shell OverviewActive '<false>' >/dev/null 2>&1; }
  for _ in $(seq 100); do overview && break; sleep 0.2; done
  sleep 2; overview || { echo 'GNOME did not start:'; tail -n 30 "$XDG_RUNTIME_DIR/gnome.log"; exit 1; }
else
  openbox >/dev/null 2>&1 &
fi
if [ "$CURSORSIGHT_COMPOSITOR" = 1 ]; then picom --backend xrender --config /dev/null >/dev/null 2>&1 & fi
pulseaudio --daemonize=no --exit-idle-time=-1 -n -L "module-null-sink sink_name=speaker" -L "module-null-sink sink_name=mouth" \
  -L "module-remap-source master=mouth.monitor source_name=microphone" -L "module-native-protocol-unix" >/dev/null 2>&1 &
# What is played to "mouth" arrives at "microphone".
for _ in $(seq 30); do pactl set-default-sink speaker 2>/dev/null && break; sleep 0.1; done
pactl set-default-source microphone
speech-dispatcher --spawn >/dev/null 2>&1 || true
python3 "$HERE/sample_window.py" "$CURSORSIGHT_SAMPLE_LOG" &
for _ in $(seq 50); do xdotool search --name "CursorSight sample" >/dev/null 2>&1 && break; sleep 0.2; done
sleep 1
status=0
"$@" || status=$?
kill $(jobs -p) 2>/dev/null || true
pkill -f "$XDG_RUNTIME_DIR/speech-dispatcher" 2>/dev/null || true
exit $status
S
export HERE="$here"
status=0
xvfb-run -a -s "-screen 0 1280x800x24" dbus-run-session -- bash "$work/session.sh" "$@" || status=$?
rm -rf "$work" 2>/dev/null || true
exit $status
