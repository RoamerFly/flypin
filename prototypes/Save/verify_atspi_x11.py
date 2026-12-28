"""Run under a fresh Xvfb session with GTK3, AT-SPI, xdotool and dbus-run-session."""
import io
import os
from pathlib import Path
import struct
import subprocess as sp
import sys
from xml.etree import ElementTree as ET
from zipfile import ZipFile

import office_x11 as ui

scale = int(os.getenv("FLYPIN_GTK_SCALE", "1"))


def physical(*values):
    return tuple(value * scale for value in values)


def provider():
    import gi
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gtk, Gdk
    host = Gtk.Window(title="Snap GTK test")
    host.set_decorated(False)
    host.set_default_size(340, 190)
    host.move(60, 120)
    layout = Gtk.Fixed()
    button = Gtk.Button()
    button.set_size_request(160, 56)
    layout.put(button, 55, 40)
    host.add(layout)
    style = Gtk.CssProvider()
    style.load_from_data(b"* { background: #114477; border: none; box-shadow: none; }")
    Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), style, 800)
    host.show_all()
    Gtk.main()


def focus(name):
    win = ui.window(name)[0]
    ui.flush(.25)
    ui.x.XSetInputFocus(ui.d, win, 2, 0)
    ui.flush()


def capture(n, expected, f2=False):
    focus("保存图片")
    sp.run(["xdotool", "key", "F1"], check=True)
    focus("选择截图区域")
    if f2:
        sp.run(["xdotool", "key", "F2"], check=True)
    ui.move(*physical(150, 180))
    ui.flush(1.15)
    preview = ui.grab_area(*physical(60, 120, 340, 190))
    blue = (17, 68, 119)
    color = (51, 153, 34) if n == 3 else blue
    assert preview.getpixel(physical(90, 60)) == color, "Target shaded in preview"
    outer = preview.getpixel(physical(25, 150))
    assert (outer == blue) == (n in (2, 4)), (n, outer)
    ui.click(*physical(150, 180))
    focus("保存图片")
    paths = sorted(Path("env/data/history").glob("*.flypin"))
    assert len(paths) == n, paths
    with ZipFile(paths[-1]) as archive:
        selection = ET.fromstring(archive.read("review.xml")).find("Anchor/Selection")
        got = tuple(int(selection.findtext(k)) for k in ("X", "Y", "Width", "Height"))
        assert got == expected, (got, expected)
        image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGB")
        assert image.size == expected[2:] and image.getcolors() == [(image.width * image.height, color)]
        print("PASS preview and saved pixels", n, got, image.getcolors())


def test(gtk):
    xid, w, h, x, y = ui.window("Snap GTK test")
    bounds = [x, y, w, h]
    ui.flush(.7)
    assert tuple(bounds) == physical(60, 120, 340, 190), bounds
    assert len(ui.grab_area(*bounds).getcolors()) == 1
    button = physical(115, 160, 160, 56)

    def probe(rect, pid=gtk.pid, **overrides):
        data = struct.pack("<qI4i", xid, pid, *rect)
        run = sp.run(["./FlyPin.Save", "--snap-controls"], input=data, capture_output=True,
                     env=dict(os.environ, **overrides), timeout=4)
        assert run.returncode in (0, 3, 4), run.stderr
        results = list(struct.iter_unpack("<4i", run.stdout))
        print("worker", run.returncode, results, run.stderr.decode(errors="replace")[:400])
        return results

    assert button in probe(bounds)
    assert not probe(physical(61, 120, 340, 190))
    assert not probe(bounds, pid=os.getpid())
    assert not probe(bounds, NO_AT_BRIDGE="1")
    assert not probe(bounds, AT_SPI_BUS_ADDRESS="unix:path=/nonexistent/flypin-test")
    print("PASS geometry mismatch and unavailable accessibility bus")
    app = sp.Popen(["./FlyPin.Save"])
    try:
        capture(1, button)
        capture(2, tuple(bounds), True)
        root = ui.x.XDefaultRootWindow(ui.d)
        cover = physical(130, 170, 80, 40)
        front = ui.x.XCreateSimpleWindow(ui.d, root, *cover, 0, 0, 0x339922)
        ui.x.XMapWindow(ui.d, front)
        ui.flush()
        capture(3, cover)
        ui.x.XDestroyWindow(ui.d, front)
        ui.flush()
    finally:
        app.terminate()
        app.wait(timeout=6)
    app = sp.Popen(["./FlyPin.Save"], env=dict(os.environ,
                   AT_SPI_BUS_ADDRESS="unix:path=/nonexistent/flypin-test"))
    try:
        capture(4, tuple(bounds))
    finally:
        app.terminate()
        app.wait(timeout=6)


if __name__ == "__main__":
    if sys.argv[1:] == ["--gtk"]:
        provider()
        sys.exit()
    if scale not in (1, 2):
        sys.exit("Use scale 1 or 2")
    if not __debug__:
        sys.exit("Assertions required")
    ui.launch()
    assert os.geteuid() != 0
    os.environ.pop("NO_AT_BRIDGE", None)
    gtk = sp.Popen([sys.executable, str(Path(__file__).resolve()), "--gtk"],
                   env=dict(os.environ, GDK_SCALE=str(scale), GDK_BACKEND="x11"))
    try:
        test(gtk)
    finally:
        gtk.terminate()
        gtk.wait(timeout=6)
