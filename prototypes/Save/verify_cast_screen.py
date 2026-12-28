"""Drive the installed UI on verify_cast's private Xvfb monitor, feeding it back via PipeWire."""
import ctypes as c
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import threading
import time
from PIL import ImageGrab

exe, target = map(Path, sys.argv[1:])
root = Path(os.environ["XDG_RUNTIME_DIR"])
if (root != target.parent or not root.name.startswith("flypin-cast-") or
        not re.fullmatch(r":\d+", os.environ["DISPLAY"]) or
        not Path(os.environ["XAUTHORITY"]).parent.name.startswith("xvfb-run.")):
    sys.exit("Expected the private verify_cast display")
target.mkdir()
app = root/("private-app-"+target.name)
shutil.copytree(exe.parent, app, ignore=shutil.ignore_patterns("data"))
data = app/"env/data"
data.mkdir()
(data/"image-save.xml").write_text(f"<ImageSaveHistory><LastFolder>{target}</LastFolder></ImageSaveHistory>")
env = dict(os.environ, WAYLAND_DISPLAY="private-test", PULSE_SERVER="unix:/nonexistent/test",
           FLYPIN_XVFB_TEST="1", FLYPIN_XVFB_CAMERA="0", FLYPIN_V4L2="0")
env.pop("PULSE_SINK", None)
x = c.CDLL("libX11.so.6")
t = c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype = c.c_void_p
d = c.c_void_p(x.XOpenDisplay(None))
assert d and x.XDisplayWidth(d, 0) == 1280 and x.XDisplayHeight(d, 0) == 800
bg = x.XCreateSimpleWindow(d, x.XDefaultRootWindow(d), 0, 0, 1280, 800, 0, 0, 0x00ff00)
x.XMapWindow(d, bg)
if target.name == "scaled":
    # Wrong crop offsets should include magenta even with an otherwise solid desktop.
    for box in [(0, 0, 100, 800), (920, 0, 360, 800), (0, 0, 1280, 60), (0, 545, 1280, 255)]:
        x.XMapWindow(d, x.XCreateSimpleWindow(d, bg, *box, 0, 0, 0xff00ff))
x.XSync(d, 0)
finished = threading.Event()
hold_until = 0.0
animated = os.getenv("FLYPIN_CAST_DELAYED_HIDE") == "animate"
pending_toolbar = None


def publish():
    temp = root/"desktop.tmp"
    while not finished.is_set():
        screen = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).resize((320, 200))
        remaining = hold_until - time.monotonic()
        if remaining > 0:
            if not animated or remaining > .25:
                finished.wait(.01)
                continue
            # A delayed compositor can still deliver hover updates before
            # the actual hide. A changed frame need not be a clean frame.
            screen = pending_toolbar.copy()
            screen.paste((255, int(remaining * 900), 0), (80, 10, 92, 20))
        temp.write_bytes(screen.tobytes("raw", "BGRX"))
        temp.replace(root/(target.name+".bgrx"))
        finished.wait(.055)


def visible(title):
    for line in sp.check_output(["xwininfo", "-root", "-tree"], text=True).splitlines():
        if title in line:
            xid = int(line.split()[0], 16)
            if "IsViewable" in sp.check_output(["xwininfo", "-id", str(xid)], text=True):
                return xid, list(map(int, re.search(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)", line).groups()))


def wait(title):
    for _ in range(130):
        assert child.poll() is None
        found = visible(title)
        if found:
            xid, bounds = found
            x.XSetInputFocus(d, xid, 2, 0)
            x.XSync(d, 0)
            time.sleep(.35)
            print(title, bounds, flush=True)
            return bounds
        time.sleep(.1)
    raise TimeoutError(title)


def keys(*codes):
    for state, order in [(1, codes), (0, reversed(codes))]:
        for code in order:
            t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, code), state, 0)
    x.XSync(d, 0)


def click(bounds, offset):
    w, h, left, top = bounds
    assert (w, h) == (514, 90), bounds
    t.XTestFakeMotionEvent(d, 0, left+offset, top+30, 0)
    for state in (1, 0):
        t.XTestFakeButtonEvent(d, 1, state, 0)
    x.XSync(d, 0)


def paint(color):
    x.XSetWindowBackground(d, bg, color)
    x.XClearWindow(d, bg)
    x.XSync(d, 0)


publisher = threading.Thread(target=publish, daemon=True)
publisher.start()
launch = [app/exe.name]
child = sp.Popen(launch, cwd=app, env=env)
try:
    editor = "FlyPin  ·  保存图片"
    toolbar = "FlyPin 区域录屏"
    wait(editor)
    keys(0xffe3, 0xffe1, ord("r"))
    picker = wait("选择截图区域")
    if target.name == "scaled":
        width, height, x0, y0 = picker
        scale = min(width / 320, height / 200)
        origin_x = x0 + (width - 320 * scale) / 2
        origin_y = y0 + (height - 200 * scale) / 2
        for u, v, state in [(32, 20, 1), (224, 130, 0)]:
            left, top = round(origin_x + u * scale), round(origin_y + v * scale)
            t.XTestFakeMotionEvent(d, 0, left, top, 0)
            x.XSync(d, 0)
            time.sleep(.15)
            t.XTestFakeButtonEvent(d, 1, state, 0)
            x.XSync(d, 0)
            time.sleep(.15)
        placed = wait(toolbar)
        assert placed == [514, 90, 128, 532], placed
        print("PASS scaled stream toolbar below selection", placed, flush=True)
    else:
        keys(0xff0d)
    if target.name == "untyped":
        # A second launch can arrive while the toolbar is still hiding.
        click(wait(toolbar), 322)
        time.sleep(.05)
        assert not visible(toolbar)
        sp.run(launch, cwd=app, env=env, check=True, timeout=7)
        print("PASS early pause", wait(toolbar))
    for index, args in enumerate(([], ["--capture"])):
        bounds = wait(toolbar)
        if index:
            paint(0x0000ff)
        if os.getenv("FLYPIN_CAST_DELAYED_HIDE")=="1":
            # Keep the previous desktop image available while the compositor
            # catches up to the hide request. The video must not start with it.
            hold_until = time.monotonic()+.28
        elif animated:
            pending_toolbar = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).resize((320, 200))
            hold_until = time.monotonic()+.42
        click(bounds, 322)
        time.sleep(2.3)
        assert not visible(toolbar) and not visible(editor)
        sp.run(launch+args, cwd=app, env=env, check=True, timeout=7)
        bounds = wait(toolbar)
        if not index:
            paint(0xff0000)
            time.sleep(.8)
    click(bounds, 445)
    wait(editor)
    assert len(list(target.glob("*.mp4"))) == 1 and publisher.is_alive()
    print("PASS monitor", target.name, "hidden toolbar, relaunch and capture command pause, save")
finally:
    finished.set()
    publisher.join(2)
    if child.poll() is None:
        child.terminate()
        child.wait(5)
