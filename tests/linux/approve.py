#!/usr/bin/env python3
# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.
"""Answers GNOME's permission questions in the test session, through their accessible controls, as a screen reader user
would. Each question is answered once: if it comes again, CursorSight did not remember the permission and the test fails."""
import time
import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib


def walk(node, depth=0):
    if node is None or depth > 40:
        return
    yield node
    for i in range(node.get_child_count()):
        yield from walk(node.get_child_at_index(i), depth + 1)


def controls(app):
    """Everything that can be pressed, as (role, name, control)."""
    return [(n.get_role_name(), n.get_name(), n) for n in walk(app) if n.is_action() and n.get_n_actions() == 1]


def press(found, role, name=None):
    for r, n, node in found:
        if r == role and (name is None or n == name):
            print("Pressing", r, repr(n), flush=True)
            return node.do_action(0)
    return False


answered, seen = set(), set()
while len(answered) < 2:
    time.sleep(0.3)
    try:
        desktop = Atspi.get_desktop(0)
        for i in range(desktop.get_child_count()):
            app = desktop.get_child_at_index(i)
            found = controls(app) if app and app.get_name() not in ("gnome-shell", "sample_window.py") else []
            names = {n for _, n, _ in found}
            if found and (app.get_name(), *sorted(names)) not in seen:
                seen.add((app.get_name(), *sorted(names)))
                print("Question from", app.get_name(), sorted((r, n) for r, n, _ in found), flush=True)
            if "Share" in names and "share" not in answered:
                # One screen is chosen from the start. Pressing it would take it out again.
                for role, name, node in found:
                    if role == "toggle button" and not node.get_state_set().contains(Atspi.StateType.PRESSED):
                        press([(role, name, node)], role)
                # A switch in GNOME 50, but not in every version.
                for role, name, node in found:
                    if name == "Allow Remote Interaction" and not node.get_state_set().contains(Atspi.StateType.CHECKED):
                        press([(role, name, node)], role)
                time.sleep(0.5)
                if press(controls(app), "button", "Share"):
                    answered.add("share")
            elif "Add" in names and "add" not in answered:
                if press(found, "button", "Add"):
                    answered.add("add")
    except GLib.Error:
        pass  # A window closed while it was being read.
