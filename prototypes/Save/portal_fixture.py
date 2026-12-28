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
expected_closes = []
window = sys.argv[1] == "--window"
questions = window and os.getenv("FLYPIN_TEST_QUESTION_PORTAL")=="1"
retake = window and os.getenv("FLYPIN_TEST_RETAKE_PORTAL") == "1"
normal = ["declined", "invalid", "image", "image"]
sequence = ["backend_error"] + normal + normal + ["cancelled", "image", "delayed"] if questions else normal
if retake:
    sequence = ["image", "repeat", "changed"] + sequence


def receive(conn, sender, path, interface, method, args, reply):
    if method == "Close":
        closed.append(path)
        reply.return_value(V("()", ()))
        return
    parent, options = args.unpack()
    assert options["interactive"]
    request = root + "/request/" + sender[1:].replace(".", "_") + "/" + options["handle_token"]
    case = sequence.pop(0) if window else mode
    if case in ("cancelled", "delayed"):
        expected_closes.append(request)
        conn.register_object(request, node.interfaces[1], receive)
        if questions:
            (target / (case + ".ready")).touch()
        if case == "delayed":
            # A backend may register the request before acknowledging Screenshot.
            # Keep the method pending until the client's deadline has expired.
            GLib.timeout_add(4500, lambda: reply.return_value(V("(o)", (request,))))
            return
    else:
        uri = {"image": image.as_uri(), "repeat": repeat.as_uri(), "changed": source.as_uri()}.get(
            case, "https://invalid.example/image")
        result = V("(ua{sv})", (2 if case == "backend_error" else int(case == "declined"), {"uri": V("s", uri)}))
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
    def make_png(width, height, rows=None):
        return (b"\x89PNG\r\n\x1a\n"
                + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(rows or bytes((width*3+1)*height))) + chunk(b"IEND", b""))
    image.write_bytes(make_png(48, 24) if window else make_png(2, 1))
    source = Path(folder) / "原图.png"
    source.write_bytes(make_png(128, 80))
    repeat = Path(folder) / "同尺寸不同内容.png"
    if retake:
        rows = b"".join(bytes([0]) + b"".join(bytes([x, y, 137]) for x in range(48)) for y in range(24))
        repeat.write_bytes(make_png(48, 24, rows))
    target = Path(folder) / "export"
    for mode in (["window"] if window else ["image", "declined", "invalid", "cancelled", "delayed"]):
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
            if retake:
                assert "PASS portal retake" in out
            if questions:
                assert "PASS closed hidden chat and exited during authorization" in out
                assert closed == expected_closes
                assert "PASS Wayland question" in out
            assert "PASS 12x24" in (target / "result.txt").read_text()
        elif mode == "invalid":
            assert process.returncode == 1 and "IOException" in error, error
        else:
            expected = {"image":"image 2x1", "delayed":"cancelled"}.get(mode,mode)
            assert process.returncode == 0 and out.strip() == expected, (out, error)
            assert closed == expected_closes, (mode, closed, expected_closes)
        print("PASS portal", mode)
    assert len(closed) == (0 if window and not questions else 2)
