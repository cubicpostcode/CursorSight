#!/usr/bin/env bash
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
# Starts the real CursorSight window and reads it back through AT-SPI, as a screen reader would.
#   usage: run-integration.sh shell-check.sh <folder with the CursorSight program> [folder for a screenshot]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
cd "$1"
port=$((20000 + RANDOM % 10000))
python3 "$here/fake_ollama.py" $port & ollama=$!
mkdir -p "$XDG_CONFIG_HOME/CursorSight"
echo "{ \"OllamaEndpoint\": \"http://127.0.0.1:$port\" }" > "$XDG_CONFIG_HOME/CursorSight/settings.json"
export OLLAMA_MODELS=/ # Setup checks the free space here; the private home folder can be on a small drive.
./CursorSight & app=$!
trap 'kill $app $ollama 2>/dev/null || true' EXIT
for _ in $(seq 75); do xdotool search --name '^CursorSight$' >/dev/null 2>&1 && break; sleep 0.2; done
sleep 1.5
kill -0 $app
for _ in $(seq 20); do
  rulers=$(xwininfo -root -tree | grep -c '"CursorSight rulers".* 1280x800+0+0 ' || true)
  [ "$rulers" = "$CURSORSIGHT_COMPOSITOR" ] && break
  sleep 0.3
done
[ "$rulers" = "$CURSORSIGHT_COMPOSITOR" ] || { echo "Wrong ruler window:"; xwininfo -root -tree; exit 1; }
xdotool windowactivate --sync "$(xdotool search --name '^CursorSight$' | head -1)"
[ -z "${2:-}" ] || import -window root "$2/shell-$CURSORSIGHT_COMPOSITOR.png" || true
cat > "$XDG_RUNTIME_DIR/look.py" <<'P'
# Arguments: the name that must have the focus, then "role:name" for everything that must exist.
# A role:name may end in =text, which must then be part of the text in that control.
import gi, sys
gi.require_version('Atspi', '2.0')
from gi.repository import Atspi
def walk(o, out, depth=0):
    if o is None or depth > 24: return
    text = Atspi.Text.get_text(o, 0, -1) if o.get_role_name() == 'entry' else ''
    out.append((o.get_role_name(), o.get_name(), o.get_state_set().contains(Atspi.StateType.FOCUSED), text, o.get_help_text() if hasattr(o, 'get_help_text') else ''))
    for i in range(min(o.get_child_count(), 30)): walk(o.get_child_at_index(i), out, depth + 1)
found, desktop = [], Atspi.get_desktop(0)
for i in range(desktop.get_child_count()):
    a = desktop.get_child_at_index(i)
    if a and a.get_name() == 'CursorSight': walk(a, found)
focused = [n for _, n, f, *_ in found if f]
def there(w):
    (role, name), text = w.split('=')[0].split(':'), w.partition('=')[2]
    return any(r.removeprefix('push ') == role and n == name and text in t for r, n, _, t, _ in found)
missing = [w for w in sys.argv[2:] if not there(w)]
missing += [f'{n} is read with an underscore' for _, n, *_ in found if '_' in (n or '')]
texts, buttons = [(n, t) for _, n, _, t, _ in found if t], [(r, n, h) for r, n, _, _, h in found if 'button' in r]
if sys.argv[1] not in focused or missing: sys.exit(f'Expected focus on {sys.argv[1]!r}, found {focused}. Missing: {missing}. Texts: {texts}. Buttons: {buttons}')
P
# A new process for every try: the AT-SPI library remembers old states.
look() {
  for _ in $(seq 16); do
    if result=$(python3 "$XDG_RUNTIME_DIR/look.py" "$@" 2>&1); then return 0; fi
    sleep 0.2
  done
  echo "Line ${BASH_LINENO[0]}: $result"; return 1
}
f10=76 # The key code: xdotool turns the name F10 into Alt+F10 on this keyboard.
# The window that really gets the keys, which is not always the one that looks focused.
keyboard() {
  for _ in $(seq 10); do [ "$(xdotool getwindowfocus getwindowname)" = "$1" ] && return 0; sleep 0.2; done
  echo "Line ${BASH_LINENO[0]}: the keyboard is not in '$1'"; return 1
}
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
xdotool key Escape
look File
xdotool key Escape
look Status

# The guided vision setup, by keyboard, with a server that only looks like Ollama.
# The pointer rests where the Vision menu opens. The menu must start at its first item all the same.
xdotool key $f10
look File
xdotool key v
look 'Describe Under Pointer'
xdotool key u
look 'OK, Download' button:Cancel
keyboard 'Set Up Vision AI'
xdotool mousemove 1200 750 # Empty desktop, where nothing changes under the pointer.
[ -z "${2:-}" ] || sleep 1
[ -z "${2:-}" ] || import -window root "$2/setup-$CURSORSIGHT_COMPOSITOR.png" || true
xdotool key Return
look Status 'entry:Status=Downloading vision model'
sleep 2
look Status 'entry:Under pointer=A test picture.'
# The settings window, for names.
xdotool key $f10
look File
xdotool key s
look 'More Settings'
xdotool key Return
look Voice button:Close 'check box:Describe everything by itself, not only pictures'
xdotool key Escape
look Status
grep -q '"EnableOllama": true' "$XDG_CONFIG_HOME/CursorSight/settings.json"

# The very first start, on a computer without Ollama: one question with everything in it. The answer here is no.
kill $app; wait $app 2>/dev/null || true
rm "$XDG_CONFIG_HOME/CursorSight/settings.json"
if command -v ollama >/dev/null || curl -s -m 2 http://localhost:11434 >/dev/null; then echo 'SKIP  first start: this computer has a real Ollama'
else
  ./CursorSight & app=$!
  for _ in $(seq 75); do xdotool search --name '^Set Up Vision AI$' >/dev/null 2>&1 && break; sleep 0.2; done
  look 'OK, Install' button:Cancel
  keyboard 'Set Up Vision AI'
  [ -z "${2:-}" ] || sleep 1
  [ -z "${2:-}" ] || import -window root "$2/first-$CURSORSIGHT_COMPOSITOR.png" || true
  xdotool key Escape
  look Status
  grep -q '"EnableOllama": false' "$XDG_CONFIG_HOME/CursorSight/settings.json"
fi
echo 'Shell check passed'
log=$(find "$XDG_CONFIG_HOME" -name error.log)
[ -z "$log" ] || { cat "$log"; exit 1; }
