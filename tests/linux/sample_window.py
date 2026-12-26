#!/usr/bin/env python3
# Copyright (C) 2026 Cubic Postcode. GPL-3.0-or-later.
"""A GTK 3 window with known controls at known places, for the X11 and AT-SPI tests. Clicks and keys are written to the
file given as the first argument, so the tests can check that input really arrived."""
import sys
import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk

log = open(sys.argv[1], "a", buffering=1)
window = Gtk.Window(title="CursorSight sample")
window.connect("destroy", lambda *_: (log.write("closed\n"), Gtk.main_quit()))
box = Gtk.Fixed()

button = Gtk.Button(label="Save")
button.connect("clicked", lambda *_: log.write("clicked\n"))
entry = Gtk.Entry(text="John")
entry.get_accessible().set_name("Name")
password = Gtk.Entry(text="hunter2", visibility=False)
password.set_input_purpose(Gtk.InputPurpose.PASSWORD)
password.get_accessible().set_name("Password")
check = Gtk.CheckButton(label="Wrap text", active=True)

for i, widget in enumerate((button, entry, password, check)):
    widget.set_size_request(300, 60)
    widget.connect("focus-in-event", lambda *_, n=i: log.write(f"focus {n}\n"))
    box.put(widget, 20, 20 + i * 80)

window.add(box)
window.set_default_size(400, 360)
window.show_all()
window.move(100, 100)
if "--fullscreen" in sys.argv: window.fullscreen()  # On Wayland, a test cannot know where a window is.
Gtk.main()
