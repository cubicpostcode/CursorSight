#!/usr/bin/env bash
# Starts the real CursorSight window and reads it back through AT-SPI, as a screen reader would.
#   usage: run-integration.sh shell-check.sh <folder with the CursorSight program> [folder for a screenshot]
set -euo pipefail
cd "$1"
./CursorSight & app=$!
trap 'kill $app 2>/dev/null || true' EXIT
for _ in $(seq 75); do xdotool search --name '^CursorSight$' >/dev/null 2>&1 && break; sleep 0.2; done
sleep 1.5
kill -0 $app
rulers=$(xwininfo -root -tree | grep -c '"CursorSight rulers".* 1280x800+0+0 ' || true)
[ "$rulers" = "$CURSORSIGHT_COMPOSITOR" ] || { echo "Wrong ruler window:"; xwininfo -root -tree; exit 1; }
xdotool windowactivate --sync "$(xdotool search --name '^CursorSight$' | head -1)"
[ -z "${2:-}" ] || import -window root "$2/shell-$CURSORSIGHT_COMPOSITOR.png" || true
cat > "$XDG_RUNTIME_DIR/look.py" <<'P'
# Arguments: the name that must have the focus, then "role:name" for everything that must exist.
import gi, sys
gi.require_version('Atspi', '2.0')
from gi.repository import Atspi
def walk(o, out, depth=0):
    if o is None or depth > 24: return
    out.append((o.get_role_name(), o.get_name(), o.get_state_set().contains(Atspi.StateType.FOCUSED)))
    for i in range(min(o.get_child_count(), 30)): walk(o.get_child_at_index(i), out, depth + 1)
found, desktop = [], Atspi.get_desktop(0)
for i in range(desktop.get_child_count()):
    a = desktop.get_child_at_index(i)
    if a and a.get_name() == 'CursorSight': walk(a, found)
focused = [n for _, n, f in found if f]
missing = [w for w in sys.argv[2:] if tuple(w.split(':')) not in {(r, n) for r, n, _ in found}]
if sys.argv[1] not in focused or missing: sys.exit(f'Expected focus on {sys.argv[1]!r}, found {focused}. Missing: {missing}')
P
# A new process for every try: the AT-SPI library remembers old states.
look() {
  for _ in $(seq 8); do
    if result=$(python3 "$XDG_RUNTIME_DIR/look.py" "$@" 2>&1); then return 0; fi
    sleep 0.2
  done
  echo "Line ${BASH_LINENO[0]}: $result"; return 1
}
f10=76 # The key code: xdotool turns the name F10 into Alt+F10 on this keyboard.
look Status
xdotool key alt
look File
xdotool key alt
look Status
xdotool key $f10
look File
xdotool key $f10
look Status
xdotool key $f10
look File 'menu item:File' 'menu item:Rulers' 'menu item:Vision' 'menu item:Voice' 'menu item:Settings' 'menu item:Help' \
  entry:Status entry:Position 'entry:Under pointer'
xdotool key Down
look 'Pause or Resume Tracking'
echo 'Shell check passed'
log=$(find "$XDG_CONFIG_HOME" -name error.log)
[ -z "$log" ] || { cat "$log"; exit 1; }
