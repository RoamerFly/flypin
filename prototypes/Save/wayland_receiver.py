"""Independent GTK input target on the disposable nested Wayland seat."""
import os
import sys

import gi

gi.require_version("Gdk", "3.0")
gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, GLib, Gtk

assert os.environ.get("GITHUB_ACTIONS") == "true" and not os.getenv("DISPLAY")
assert os.environ.get("WAYLAND_DISPLAY") == "wayland-flypin"
assert "Wayland" in Gdk.Display.get_default().__gtype__.name
GLib.set_prgname("flypin-gtk-receiver")
window = Gtk.Window(title="GTK click receiver")
window.set_decorated(False)
window.set_default_size(900, 550)
css = Gtk.CssProvider()
css.load_from_data(b"window { background-color: #00633e; }")
window.get_style_context().add_provider(css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
window.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)
presses = []


def press(_, event):
    if event.type == Gdk.EventType.BUTTON_PRESS and event.button == 1:
        presses.append((round(event.x), round(event.y)))
    return True


def request(stream, flags):
    if flags & (GLib.IO_HUP | GLib.IO_ERR) or stream.readline().strip() != "count":
        Gtk.main_quit()
        return False
    print(len(presses), flush=True)
    return True


def ready():
    if not window.get_mapped() or not window.is_maximized():
        return True
    print("READY", os.getpid(), flush=True)
    return False


window.connect("button-press-event", press)
window.maximize()
window.show_all()
GLib.io_add_watch(sys.stdin, GLib.IO_IN | GLib.IO_HUP | GLib.IO_ERR, request)
GLib.timeout_add(100, ready)
Gtk.main()
print("GTK left presses", presses, file=sys.stderr)
