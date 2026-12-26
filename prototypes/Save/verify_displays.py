"""Exercise two logical monitors and the user-facing selection controls in private Xvfb."""
import ctypes as c
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image, ImageChops

if len(sys.argv)==2:
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"测试 app"
        shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
        data = app/"env/data"
        data.mkdir(parents=True)
        (data/"global-f1").write_text("1")
        (data/"image-save.xml").write_text(f"<ImageSaveHistory><LastFolder>{app}</LastFolder></ImageSaveHistory>")
        env = dict(os.environ,XDG_SESSION_TYPE="x11")
        env.pop("WAYLAND_DISPLAY",None)
        sp.run(["xvfb-run","-a","-s","-screen 0 2800x900x24 -noreset -nolisten tcp",
            "dbus-run-session","--",sys.executable,"-Bu",str(Path(__file__).resolve()),"--child",tmp],
            env=env,cwd=app,check=True,timeout=90)
    sys.exit()
if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"测试 app":
    sys.exit("Pass a self-contained linux-x64 application directory")

x=c.CDLL("libX11.so.6")
t=c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
root=x.XDefaultRootWindow(d)


def flush(delay=.11):
    x.XSync(d,0)
    time.sleep(delay)


def key(symbol):
    for state in (1,0):
        t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,symbol),state,0)
    flush()


def move(a,b):
    t.XTestFakeMotionEvent(d,0,a,b,0)
    flush()


def drag(a,b,u,v):
    move(a,b)
    t.XTestFakeButtonEvent(d,1,1,0)
    flush()
    move(u,v)
    t.XTestFakeButtonEvent(d,1,0,0)
    flush()


def window(title, bounds=None, previous=None):
    for _ in range(85):
        assert app.poll() is None
        listing = sp.check_output(["xwininfo","-root","-tree"]).decode()
        for line in listing.splitlines():
            if title not in line:
                continue
            handle = int(line.split()[0],16)
            if handle==previous or "IsViewable" not in sp.check_output(["xwininfo","-id",str(handle)]).decode():
                continue
            rect = tuple(map(int,re.findall(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line)[0]))
            if bounds and rect!=bounds:
                continue
            x.XSetInputFocus(d,handle,2,0)
            flush(.35)
            print("active",title,rect)
            return handle,rect
        time.sleep(.1)
    raise TimeoutError((title,bounds,listing[:1200]))


def start(a,b,bounds):
    window("保存图片")
    move(a,b)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    return window("选择截图区域",bounds)[0]


def save(expected):
    _,(w,h,a,b)=window("保存图片")
    old = set(Path.cwd().glob("FlyPin_*.png"))
    drag(a+w-150,b+h-44,a+w-150,b+h-44)
    flush(.7)
    saved,=set(Path.cwd().glob("FlyPin_*.png"))-old
    with Image.open(saved) as result:
        assert result.size==expected.size,(result.size,expected.size)
        assert result.convert("RGBA").getchannel("A").getextrema()==(255,255)
        diff=ImageChops.difference(result.convert("RGB"),expected).getbbox()
        assert diff is None,diff
        print("PASS saved exact monitor pixels",result.size)
    # A cancelled selection preserves the stem. Archive each checked PNG so
    # the next save independently proves that the old image survived.
    saved.rename("checked-"+str(time.monotonic_ns())+".png")


def tile(a,b,w,h,rgb):
    panel=x.XCreateSimpleWindow(d,root,a,b,w,h,0,0,int(rgb,16))
    x.XMapWindow(d,panel)
    reference.paste("#"+rgb,(a,b,a+w,b+h))
    return panel


sp.check_call(["xrandr","--setmonitor","Left","1200/317x900/238+0+0","screen"])
sp.check_call(["xrandr","--setmonitor","Right","1600/423x900/238+1200+0","none"])
print(sp.check_output(["xrandr","--listactivemonitors"]).decode())
reference=Image.new("RGB",(2800,900))
bg=tile(0,0,1200,900,"2257aa")
tile(1200,0,1600,900,"21a760")
tile(1321,159,377,261,"ce407c")
tile(966,643,377,153,"fcb647")
flush()
left=(1200,900,0,0)
right=(1600,900,1200,0)
with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        start(2180,330,right)
        drag(1999,611,1277,102)
        save(reference.crop((1277,102,1999,611)))
        start(2010,300,right)
        key(0xff09)
        window("选择截图区域",left)
        key(0xff0d)
        save(reference.crop((0,0,1200,900)))
        previous=start(2450,230,right)
        key(ord("a"))
        window("选择截图区域",right,previous)
        # 2800x900 shown inside 1600x900 at a scale of 4/7.
        drag(2400,650,1600,250)
        save(reference.crop((700,100,2100,800)))
        start(140,340,left)
        sp.check_call(["xrandr","--delmonitor","Right"])
        sp.check_call(["xrandr","--delmonitor","Left"])
        key(0xff09)
        save(reference.crop((700,100,2100,800)))
        start(110,220,(2800,900,0,0))
        key(0xff0d)
        save(reference)
        print("PASS pointer monitor, Tab, spanning drag, monitor removal and retry")
    finally:
        app.terminate()
