#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Starts the real app on Wayland: it must explain itself, get its permission, open its window, and not ask a second time.
#   usage: run-wayland.sh wayland-shell-check.sh <folder with the published app>
set -euo pipefail
cd "$1"
settings="$XDG_CONFIG_HOME/check"
token="$XDG_STATE_HOME/cursorsight/screen-permission"

./CursorSight --status > "$WORK/status.txt"
grep '^Pointer position: limited. Your desktop asks for your permission' "$WORK/status.txt"
[ ! -e "$token" ] || { echo "FAIL  --status asked for permission"; exit 1; }

cat > "$WORK/window.py" <<'P'
import sys, time, gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib
def texts(n, depth=0):
    yield (n.get_name() or "") + ("=" + Atspi.Text.get_text(n, 0, -1) if n.is_text() else "")
    if depth < 30:
        for i in range(n.get_child_count()):
            child = n.get_child_at_index(i)
            if child: yield from texts(child, depth + 1)
end = time.time() + float(sys.argv[1])
while time.time() < end:
    try:
        desktop = Atspi.get_desktop(0)
        for i in range(desktop.get_child_count()):
            app = desktop.get_child_at_index(i)
            if app and app.get_name() == "CursorSight":
                found = [t for t in texts(app) if t]
                if any(t.startswith("Status=Tracking") for t in found): sys.exit(print("ok   ", len(found), "names in the window, and it is tracking"))
    except GLib.Error: pass
    time.sleep(0.3)
sys.exit("FAIL  no window that tracks the pointer. Last names: " + str(locals().get("found")))
P

for start in first second; do
  ./CursorSight --settings "$settings" > "$WORK/app.log" 2>&1 & app=$!
  # The second start gets less time: nobody would answer a second question.
  python3 "$WORK/window.py" $([ $start = first ] && echo 25 || echo 10) || { cat "$WORK/app.log" "$settings/error.log" 2> /dev/null; exit 1; }
  [ "$(stat -c %a "$token")" = 600 ] || { echo "FAIL  the permission file can be read by others"; exit 1; }
  kill $app; wait $app 2> /dev/null || true
  [ ! -s "$settings/error.log" ] || { cat "$settings/error.log"; exit 1; }
  echo "ok    $start start"
done
echo "Wayland shell check passed"
