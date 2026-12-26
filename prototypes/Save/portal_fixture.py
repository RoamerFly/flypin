"""Run in a private dbus-run-session. No display or desktop permissions needed."""
from gi.repository import Gio, GLib
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import struct
import zlib

V = GLib.Variant
bus = Gio.bus_get_sync(Gio.BusType.SESSION)
root = "/org/freedesktop/portal/desktop"
name = "org.freedesktop.portal.Desktop"
node = Gio.DBusNodeInfo.new_for_xml("""<node>
<interface name="org.freedesktop.portal.Screenshot"><method name="Screenshot">
<arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/>
</method></interface>
<interface name="org.freedesktop.portal.Request"><method name="Close"/></interface>
</node>""")
closed = []
window = sys.argv[1] == "--window"
questions = window and os.getenv("FLYPIN_TEST_QUESTION_PORTAL")=="1"
sequence = ["declined", "invalid", "image", "image"] * (2 if questions else 1)


def receive(conn, sender, path, interface, method, args, reply):
    if method == "Close":
        closed.append(path)
        reply.return_value(V("()", ()))
        return
    parent, options = args.unpack()
    assert options["interactive"]
    request = root + "/request/" + sender[1:].replace(".", "_") + "/" + options["handle_token"]
    case = sequence.pop(0) if window else mode
    if case == "cancelled":
        conn.register_object(request, node.interfaces[1], receive)
    else:
        uri = image.as_uri() if case == "image" else "https://invalid.example/image"
        result = V("(ua{sv})", (int(case == "declined"), {"uri": V("s", uri)}))
        conn.emit_signal(sender, request, "org.freedesktop.portal.Request", "Response", result)
    reply.return_value(V("(o)", (request,)))


def chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


owner, = bus.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                       "RequestName", V("(su)", (name, 4)), None, 0, 3000, None).unpack()
assert owner == 1
bus.register_object(root, node.interfaces[0], receive)
with tempfile.TemporaryDirectory() as folder:
    image = Path(folder) / "测试 图片.png"
    def make_png(width, height):
        return (b"\x89PNG\r\n\x1a\n"
                + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(bytes((width*3+1)*height))) + chunk(b"IEND", b""))
    image.write_bytes(make_png(48, 24) if window else make_png(2, 1))
    source = Path(folder) / "原图.png"
    source.write_bytes(make_png(128, 80))
    target = Path(folder) / "export"
    for mode in (["window"] if window else ["image", "declined", "invalid", "cancelled"]):
        args = ([*sys.argv[2:], "--portal-window-smoke", source, target] if window else
                [*sys.argv[1:], "--probe-portal"])
        process = subprocess.Popen(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        def poll():
            if process.poll() is None:
                return True
            loop.quit()
            return False
        loop = GLib.MainLoop()
        GLib.timeout_add(50, poll)
        loop.run()
        out, error = process.communicate()
        if window:
            if (target / "failure.txt").exists():
                print((target / "failure.txt").read_text(encoding="utf8"))
            print(out, error)
            assert process.returncode == 0 and not sequence
            if questions:
                assert "PASS Wayland question" in out
            assert "PASS 12x24" in (target / "result.txt").read_text()
        elif mode == "invalid":
            assert process.returncode == 1 and "IOException" in error, error
        else:
            assert process.returncode == 0 and out.strip() == ("image 2x1" if mode == "image" else mode), (out, error)
        print("PASS portal", mode)
    assert len(closed) == int(not window)
