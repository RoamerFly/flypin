"""X11 controls shared by isolated Writer and Calc desktop tests."""
import ctypes as c
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image


def launch(document=None, *, timeout=145):
    global x, xt, d
    if len(sys.argv) == 2:
        with tempfile.TemporaryDirectory(prefix="flypin-office-") as location:
            home = Path(location)
            app = home/"测试 app"
            shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("env"))
            data = app/"env/data"
            data.mkdir(parents=True)
            (data/"image-save.xml").write_text(f"<ImageSaveHistory><LastFolder>{app}</LastFolder></ImageSaveHistory>")
            if document:
                document(home/"inspections.fodt")
            env = dict(os.environ, HOME=location, PYTHONPATH=str(Path(Image.__file__).parents[1]), XDG_CONFIG_HOME=str(home/"config"),
                       XDG_CACHE_HOME=str(home/"cache"), SAL_USE_VCLPLUGIN="gen", XDG_SESSION_TYPE="x11")
            env.pop("WAYLAND_DISPLAY", None)
            sp.run(["xvfb-run","-a","-s","-dpi 96 -screen 0 1440x1600x24 -nolisten tcp",
                    "dbus-run-session","--",sys.executable,"-Bu",str(Path(sys.argv[0]).resolve()),"--child",location],
                   env=env,cwd=app,timeout=timeout,check=True)
        sys.exit()
    if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"测试 app":
        sys.exit("Expected a self-contained linux-x64 desktop directory")

    home = Path(sys.argv[2])
    x = c.CDLL("libX11.so.6")
    xt = c.CDLL("libXtst.so.6")
    x.XOpenDisplay.restype = c.c_void_p
    d = c.c_void_p(x.XOpenDisplay(None))
    return home


def flush(delay=.12):
    x.XSync(d,0)
    time.sleep(delay)


def window(title):
    for _ in range(100):
        listing = sp.check_output(["xwininfo","-root","-tree"]).decode()
        for line in listing.splitlines():
            if title not in line:
                continue
            xid = int(line.split()[0],16)
            if "IsViewable" not in sp.check_output(["xwininfo","-id",str(xid)]).decode():
                continue
            print(line.strip())
            return xid,*map(int,re.findall(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line)[0])
        time.sleep(.12)
    raise TimeoutError((title,listing[:1200]))


def move(a,b):
    xt.XTestFakeMotionEvent(d,0,a,b,0)
    flush()


def button(n,state):
    xt.XTestFakeButtonEvent(d,n,state,0)
    flush(.08)


def click(a,b):
    move(a,b)
    button(1,1)
    button(1,0)


def grab_area(left,top,width,h):
    pixels = sp.check_output(["ffmpeg","-nostdin","-v","error","-f","x11grab","-draw_mouse","0",
        "-video_size",f"{width}x{h}","-i",f"{os.environ['DISPLAY']}+{left},{top}",
        "-frames:v","1","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=10)
    return Image.frombytes("RGB",(width,h),pixels)
