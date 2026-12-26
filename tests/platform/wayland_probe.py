"""Run on an isolated Wayland compositor. Does not request any desktop content."""
import gi
gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, Gtk, GLib

display = Gdk.Display.get_default()
assert display and "Wayland" in display.__class__.__name__, type(display)
window = Gtk.Window()
window.set_default_size(320, 160)
window.set_decorated(False)
window.show_all()
GLib.timeout_add(600, Gtk.main_quit)
Gtk.main()
assert window.get_mapped()
surface = window.get_window()
assert surface.get_width() == 320 and surface.get_height() == 160
print("P02 PASS native Wayland surface 320x160 scale", surface.get_scale_factor())
surface.set_pass_through(True)
assert surface.get_pass_through()
surface.set_pass_through(False)
assert not surface.get_pass_through()
print("P03 PASS Wayland input region toggle, click routing untested")
window.destroy()
