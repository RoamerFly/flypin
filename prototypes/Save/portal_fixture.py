"""Run in a private dbus-run-session. No display or desktop permissions needed."""
from gi.repository import Gio, GLib
from pathlib import Path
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


def receive(conn, sender, path, interface, method, args, reply):
    if method == "Close":
        closed.append(path)
        reply.return_value(V("()", ()))
        return
    parent, options = args.unpack()
    assert options["interactive"]
    request = root + "/request/" + sender[1:].replace(".", "_") + "/" + options["handle_token"]
    if mode == "cancelled":
        conn.register_object(request, node.interfaces[1], receive)
    else:
        uri = image.as_uri() if mode == "image" else "https://invalid.example/image"
        result = V("(ua{sv})", (int(mode == "declined"), {"uri": V("s", uri)}))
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
    image.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 1, 8, 2, 0, 0, 0))
                      + chunk(b"IDAT", zlib.compress(bytes(7))) + chunk(b"IEND", b""))
    for mode in ("image", "declined", "invalid", "cancelled"):
        process = subprocess.Popen([*sys.argv[1:], "--probe-portal"], stdout=subprocess.PIPE,
                                   stderr=subprocess.PIPE, text=True)
        def poll():
            if process.poll() is None:
                return True
            loop.quit()
            return False
        loop = GLib.MainLoop()
        GLib.timeout_add(50, poll)
        loop.run()
        out, error = process.communicate()
        if mode == "invalid":
            assert process.returncode == 1 and "IOException" in error, error
        else:
            assert process.returncode == 0 and out.strip() == ("image 2x1" if mode == "image" else mode), (out, error)
        print("PASS portal", mode)
    assert len(closed) == 1
