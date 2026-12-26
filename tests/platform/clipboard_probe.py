"""Exercise GTK selection ownership and cross-process image transfer on Xvfb."""
import os
import subprocess
import sys
import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GdkPixbuf, GLib, Gtk

if not os.environ.get("FLYPIN_XVFB_TEST"):
    sys.exit("Use run-x11.sh")

clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
if "read" in sys.argv:
    image = clipboard.wait_for_image()
    assert image and image.get_has_alpha()
    assert image.get_width() == 64 and image.get_height() == 32
    assert image.get_pixels() == bytes([32, 128, 255, 128]) * 2048
    sys.exit(0)


def check_reader():
    if reader.poll() is None:
        return True
    Gtk.main_quit()
    return False


image = GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB, True, 8, 64, 32)
image.fill(0x2080ff80)
clipboard.set_image(image)
with subprocess.Popen([sys.executable, __file__, "read"]) as reader:
    GLib.timeout_add(25, check_reader)
    GLib.timeout_add_seconds(10, Gtk.main_quit)
    Gtk.main()
    if reader.poll() is None:
        reader.kill()
        raise TimeoutError("clipboard read timed out")
    if reader.returncode:
        sys.exit(reader.returncode)
print("P03 PASS second process read all 2048 RGBA pixels")
