"""Move a native X11 pin between Openbox desktops on a private X server."""
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def run(*args):
    return sp.check_output(["xdotool", *map(str, args)], text=True, timeout=5).strip()


def wait_for(check, description):
    until = time.monotonic() + 12
    while time.monotonic() < until:
        try:
            result = check()
            if result:
                return result
        except sp.CalledProcessError:
            pass
        time.sleep(.15)
    raise AssertionError(description)


def locate(title):
    def find():
        for line in sp.check_output(["xwininfo", "-root", "-tree"], text=True).splitlines():
            if title in line:
                xid = str(int(line.split()[0], 16))
                if "IsViewable" in sp.check_output(["xwininfo", "-id", xid], text=True):
                    return xid
    return wait_for(find, title)


def location(pin):
    state = dict(s.split("=") for s in run("getwindowgeometry", "--shell", pin).splitlines())
    return tuple(int(state[k]) for k in ("X", "Y", "WIDTH", "HEIGHT"))


def check(app):
    run("set_num_desktops", 2)
    run("set_desktop", 0)
    main = locate("保存图片")
    run("windowactivate", "--sync", main)
    time.sleep(.6)
    run("key", "ctrl+2")
    pin = locate("FlyPin 贴图")
    time.sleep(.5)
    x, y, w, h = location(pin)
    assert run("get_desktop_for_window", pin) == "0"
    start = (x + w // 2, y + h // 2)
    run("mousemove", *start, "mousedown", 1)
    try:
        for step in range(1, 11):
            time.sleep(.05)
            run("mousemove", start[0] + step * 13, start[1] + step * 8)
    finally:
        run("mouseup", 1)
    time.sleep(.4)
    moved = location(pin)
    print("drag geometry", (x, y, w, h), moved)
    assert 100 <= moved[0]-x <= 135 and 60 <= moved[1]-y <= 85 and moved[2:] == (w,h)
    run("set_desktop_for_window", pin, 1)
    wait_for(lambda: run("get_desktop_for_window", pin) == "1", "desktop transfer failed")
    wait_for(lambda: "IsUnMapped" in sp.check_output(["xwininfo", "-id", pin], text=True)
             or "IsUnviewable" in sp.check_output(["xwininfo", "-id", pin], text=True),
             "pin still visible on first desktop")
    run("set_desktop", 1)
    assert locate("FlyPin 贴图") == pin
    time.sleep(.5)
    assert location(pin) == moved
    run("windowactivate", "--sync", pin)
    run("key", "ctrl+s")
    store = Path("env/data/pin-prototype")
    wait_for(lambda: list(store.glob("*.json")), "pin lost keyboard interaction after transfer")
    run("key", "Escape")
    wait_for(lambda: not list(store.glob("*.png")) and not list(store.glob("*.json")), "cleanup")
    run("set_desktop", 0)
    assert locate("保存图片") == main
    run("windowactivate", "--sync", main, "key", "alt+F4")
    assert app.wait(timeout=8) == 0
    print("PASS X11 pointer drag, desktop transfer, retained geometry, interaction and cleanup")


if len(sys.argv) == 2:
    from PIL import Image
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "独立桌面"
        shutil.copytree(sys.argv[1], dest, ignore=shutil.ignore_patterns("env"))
        Image.new("RGB", (320,180), "teal").save(dest / "样图.png")
        env = dict(os.environ, HOME=tmp, XDG_CONFIG_HOME=tmp, GDK_BACKEND="x11")
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                "dbus-run-session", "--", sys.executable, "-u", str(Path(__file__).resolve()),
                "--child", tmp], env=env, cwd=dest, timeout=60, check=True)
elif len(sys.argv) == 3 and sys.argv[1] == "--child" and Path.cwd() == Path(sys.argv[2]) / "独立桌面":
    wm = sp.Popen(["openbox", "--sm-disable"])
    try:
        wait_for(lambda: run("get_num_desktops").isdigit(), "Openbox startup")
        app = sp.Popen(["./FlyPin.Save", "样图.png"])
        try:
            check(app)
        finally:
            if app.poll() is None:
                app.terminate()
                app.wait(timeout=5)
    finally:
        if wm.poll() is None:
            wm.terminate()
            wm.wait(timeout=5)
else:
    sys.exit("Expected a self-contained linux-x64 directory")
