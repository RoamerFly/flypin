"""Test actual click routing and clipboard ownership on an isolated X server."""
from pathlib import Path
import ctypes as c
import os
import json
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image

if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "贴图 app"
        shutil.copytree(sys.argv[1], dest, ignore=shutil.ignore_patterns("env"))
        env = os.environ.copy()
        env.pop("WAYLAND_DISPLAY", None)
        env["GDK_BACKEND"] = "x11"
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                "dbus-run-session", "--", "/usr/bin/python3", "-u", str(Path(__file__).resolve()), "--child", tmp],
               cwd=dest, check=True, env=env, timeout=90)
    sys.exit(0)
if len(sys.argv) != 3 or sys.argv[1] != "--child" or Path.cwd() != Path(sys.argv[2]) / "贴图 app":
    sys.exit("Pass a self-contained linux-x64 build")

import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, Gtk

x = c.CDLL("libX11.so.6")
t = c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype = c.c_void_p
d = c.c_void_p(x.XOpenDisplay(None))
root = x.XDefaultRootWindow(d)
out = Path.cwd()
store = out/"env/data/pin-prototype"
source = out/"图像.png"
img = Image.new("RGBA", (320, 180), (27, 143, 98, 255))
img.paste((0, 0, 0, 0), (0, 0, 60, 50))
img.paste((90, 120, 220, 128), (20, 60, 70, 120))
img.save(source)


def flush(delay=.16):
    x.XSync(d, 0)
    time.sleep(delay)


def locate(title):
    limit = time.monotonic() + 20
    while time.monotonic() < limit:
        listing = sp.check_output(["xwininfo", "-root", "-tree"]).decode()
        for line in listing.splitlines():
            if title not in line:
                continue
            xid = int(line.split()[0],16)
            if "IsViewable" not in sp.check_output(["xwininfo", "-id", str(xid)]).decode():
                continue
            flush()
            return xid
        time.sleep(.1)
    raise TimeoutError(listing)


def geometry(xid):
    s = sp.check_output(["xwininfo", "-id", str(xid)]).decode()
    return tuple(int(re.search(label+r":\s+(-?\d+)", s)[1]) for label in
                 ["Absolute upper-left X", "Absolute upper-left Y", "Width", "Height"])


def key(xid, sym, ctrl=False):
    x.XSetInputFocus(d, xid, 2, 0)
    flush()
    for down in (1,0):
        if down and ctrl:
            t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, 0xffe3), 1, 0)
        t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, sym), down, 0)
        if not down and ctrl:
            t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, 0xffe3), 0, 0)
    flush(.4)


def click(a, b, button=1):
    t.XTestFakeMotionEvent(d, 0, a, b, 0)
    flush()
    for state in (1,0):
        t.XTestFakeButtonEvent(d, button, state, 0)
    flush(.3)


def below():
    event = (c.c_long*24)()
    click(720,450)
    return bool(x.XCheckTypedWindowEvent(d, receiver, 4, c.byref(event)))


def close(xid):
    class ClientMessage(c.Structure):
        _fields_ = [("type",c.c_int),("serial",c.c_ulong),("send",c.c_int),
                    ("display",c.c_void_p),("window",c.c_ulong),("message",c.c_ulong),
                    ("format",c.c_int),("data",c.c_long*5)]
    storage = (c.c_long*24)()
    msg = ClientMessage.from_buffer(storage)
    msg.type, msg.display, msg.window, msg.format = 33, d, xid, 32
    msg.message = x.XInternAtom(d, b"WM_PROTOCOLS", 0)
    msg.data[0] = x.XInternAtom(d, b"WM_DELETE_WINDOW", 0)
    x.XSendEvent(d, xid, 0, 0, c.byref(storage))
    flush()


p = sp.Popen(["./FlyPin.Save", str(source)])
try:
    main = locate("保存图片")
    flush(.6)
    receiver = x.XCreateSimpleWindow(d,root,620,390,200,120,0,0,0xccaaff)
    x.XSelectInput(d, receiver, 4)
    x.XMapRaised(d, receiver)
    flush()
    key(main, ord('2'), True)
    pin = locate("FlyPin 贴图")
    print("pin", geometry(pin))
    assert not below(), "Pin did not intercept"
    key(pin, ord('p'))
    assert below(), "Pass-through failed"
    a,b,w,h = geometry(main)
    click(a+w-265,b+35)
    assert not below(), "Restore failed"
    print("PASS X11 intercept, pass-through and restore")
    key(pin, ord('c'), True)
    read = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).wait_for_image()
    assert read and read.get_has_alpha(), "External client cannot read RGBA"
    rgba = Image.frombytes("RGBA", (read.get_width(), read.get_height()),read.get_pixels(),
                           "raw", "RGBA", read.get_rowstride())
    assert rgba.size == img.size and rgba.getpixel((5,5))[3] == 0
    assert rgba.getpixel((80,80)) == img.getpixel((80,80))
    assert rgba.getpixel((25,80))[3] == 128
    print("PASS external GTK clipboard 320x180 RGBA")
    click(720,450,4)
    flush()
    assert geometry(pin)[2] > 322, geometry(pin)
    key(pin, ord('s'), True)
    assert len(list(store.glob("*.png"))) == 1
    old = geometry(pin)
    close(main)
    assert p.wait(5) == 0
    source.unlink()
    p = sp.Popen(["./FlyPin.Save"])
    main = locate("保存图片")
    pin = locate("FlyPin 贴图")
    flush(.6)
    assert geometry(pin) == old, (old, geometry(pin))
    p.kill()
    assert p.wait(5) != 0
    p = sp.Popen(["./FlyPin.Save"])
    main = locate("保存图片")
    pin = locate("FlyPin 贴图")
    flush(.6)
    assert geometry(pin) == old
    print("PASS persisted pin after abrupt process termination")
    close(main)
    assert p.wait(5) == 0
    layout, = store.glob("*.json")
    state = json.loads(layout.read_text())
    state.update(X=-5000, Y=6500)
    layout.write_text(json.dumps(state))
    p = sp.Popen(["./FlyPin.Save"])
    main = locate("保存图片")
    pin = locate("FlyPin 贴图")
    a,b,w,h = geometry(pin)
    assert 0 <= a <= 1440-w and 0 <= b <= 900-h, (a,b,w,h)
    print("PASS moved disconnected-screen pin back on desktop", geometry(pin))
    close(main)
    assert p.wait(5) == 0
    layout.write_text('{"X":')
    p = sp.Popen(["./FlyPin.Save"])
    main = locate("保存图片")
    pin = locate("FlyPin 贴图")
    flush(.5)
    assert geometry(pin) == (a,b,w,h)
    key(pin, ord('c'), True)
    recovered = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).wait_for_image()
    assert recovered and recovered.get_pixels() == read.get_pixels()
    print("PASS recovered identical RGBA despite truncated layout")
    key(pin, 0xff1b)
    assert not list(store.glob("*.png")) and not list(store.glob("*.json"))
    close(main)
    assert p.wait(5) == 0
    print("PASS restored pin position and zoom after restart without source, then removed snapshot")
finally:
    if p.poll() is None:
        p.terminate()
        p.wait(5)
