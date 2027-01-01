"""Generate native GTK table captures on a disposable Xvfb display."""
from pathlib import Path
import sys
import time

import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk, Gdk
from PIL import Image


def settle():
    until = time.monotonic() + 0.18
    while time.monotonic() < until:
        while Gtk.events_pending():
            Gtk.main_iteration_do(False)
        time.sleep(0.005)
    Gdk.Display.get_default().sync()


def frame():
    width, height = window.get_size()
    x, y = window.get_position()
    buf = Gdk.pixbuf_get_from_window(Gdk.get_default_root_window(), x, y, width, height)
    return Image.frombytes("RGB", (width, height), buf.get_pixels(), "raw",
                           "RGB", buf.get_rowstride()).convert("RGBA")


def exercise(axis):
    horizontal = axis == "horizontal"
    folder = Path(sys.argv[1]) / axis
    folder.mkdir(parents=True, exist_ok=False)
    window.resize(630, 320)
    settle()
    adj = scroll.get_hadjustment() if horizontal else scroll.get_vadjustment()
    scroll.get_hadjustment().set_value(0)
    scroll.get_vadjustment().set_value(0)
    settle()
    distance = int(adj.get_upper() - adj.get_page_size())
    assert distance > 100, distance
    viewport = window.get_size()
    width, height = viewport
    window.resize(width + (distance if horizontal else 0), height + (0 if horizontal else distance))
    settle()
    assert adj.get_upper() == adj.get_page_size()
    full = frame()
    window.resize(*viewport)
    settle()
    def normalize(image):
        return image.transpose(Image.Transpose.TRANSPOSE) if horizontal else image
    full.save(folder / "reference.png")
    reference = normalize(full)
    (folder / "reference.rgba").write_bytes(reference.tobytes())
    size = normalize(frame()).size
    info = [f"{size[0]} {size[1]}"]
    positions = list(range(0, distance, 119 if horizontal else 93)) + [distance]
    for index, position in enumerate(positions + positions[-2::-1]):
        adj.set_value(position)
        settle()
        assert adj.get_value() == position
        raw = frame()
        raw.save(folder / f"{index}.png")
        captured = normalize(raw)
        assert captured.size == size
        (folder / f"{index}.rgba").write_bytes(captured.tobytes())
        info.append(str(position))
    (folder / "positions.txt").write_text("\n".join(info))
    print(f"GTK {axis}: {size}, {len(info)-1} frames, reference {reference.size}")


Gtk.Settings.get_default().set_property("gtk-enable-animations", False)
window = Gtk.Window()
window.set_decorated(False)
window.move(0, 0)
window.set_default_size(630, 320)
scroll = Gtk.ScrolledWindow()
scroll.set_policy(Gtk.PolicyType.EXTERNAL, Gtk.PolicyType.EXTERNAL)
window.add(scroll)
columns = ["Station", "Morning", "Noon", "Evening", "Night", "Minimum", "Peak", "Average"]
model = Gtk.ListStore(*([str] * (len(columns)+1)))
for i in range(31):
    row = [f"ST-{i+1:03}"] + [f"{(i*263+j*89+i*j*67)%1901/10:.1f} mm" for j in range(1, len(columns))]
    model.append([*row, ["#e5f2fa", "#ffffff", "#f5f7e8"][i%3]])
table = Gtk.TreeView(model=model)
table.set_can_focus(False)
table.get_selection().set_mode(Gtk.SelectionMode.NONE)
table.set_grid_lines(Gtk.TreeViewGridLines.BOTH)
for i, title in enumerate(columns):
    renderer = Gtk.CellRendererText()
    renderer.set_property("xpad", 12)
    column = Gtk.TreeViewColumn(title, renderer, text=i, cell_background=len(columns))
    column.set_sizing(Gtk.TreeViewColumnSizing.FIXED)
    column.set_fixed_width(150)
    table.append_column(column)
scroll.add(table)
window.show_all()
settle()
exercise("vertical")
exercise("horizontal")
if "--live" in sys.argv:
    from gi.repository import GLib
    def adjust(stream, condition):
        line = sys.stdin.readline()
        if not line:
            Gtk.main_quit()
            return False
        x, y = map(int, line.split())
        scroll.get_hadjustment().set_value(x)
        scroll.get_vadjustment().set_value(y)
        return True
    GLib.io_add_watch(sys.stdin, GLib.IO_IN | GLib.IO_HUP, adjust)
    print("READY", flush=True)
    Gtk.main()
window.destroy()
