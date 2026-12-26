"""Exercise the real F1, Esc, drag and Save paths on a private Xvfb display."""
import ctypes as c
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path
from PIL import Image
if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "app"
        shutil.copytree(sys.argv[1], dest, ignore=shutil.ignore_patterns("env"))
        env = os.environ.copy()
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                sys.executable, str(Path(__file__).resolve()), "--child", tmp],
               cwd=dest, check=True, env=env, timeout=40)
    sys.exit(0)
if len(sys.argv) != 3 or sys.argv[1] != "--child" or Path.cwd() != Path(sys.argv[2]) / "app":
    sys.exit("Pass the path to a linux-x64 self-contained publish directory")

x=c.CDLL("libX11.so.6")
t=c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
def flush():
    x.XSync(d,0)
    time.sleep(.12)
def window(title):
    for _ in range(55):
        listing=sp.check_output(['xwininfo','-root','-tree']).decode()
        for line in listing.splitlines():
            if title in line:
                xid=int(line.split()[0],16)
                if 'IsViewable' not in sp.check_output(['xwininfo','-id',str(xid)]).decode():continue
                print(line,flush=True)
                x.XSetInputFocus(d,xid,2,0)
                flush()
                return list(map(int,re.findall(r'(\d+)x(\d+)\+(-?\d+)\+(-?\d+)',line)[0]))
        time.sleep(.1)
    raise Exception(listing)
def key(code):
    for state in [1,0]: t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),state,0)
    flush()
def button(state):
    t.XTestFakeButtonEvent(d,1,state,0)
    flush()
def move(a,b):
    t.XTestFakeMotionEvent(d,0,a,b,0)
    flush()
root=x.XDefaultRootWindow(d)
bg=x.XCreateSimpleWindow(d,root,0,0,1440,900,0,0,0x21a760)
x.XMapWindow(d,bg)
flush()
out=Path.cwd()
data=out/'env/data'
data.mkdir(parents=True)
(data/'image-save.xml').write_text(f'<ImageSaveHistory><LastFolder>{out}</LastFolder></ImageSaveHistory>')
p=sp.Popen(['./FlyPin.Save'])
try:
    window('保存图片')
    time.sleep(.6)
    key(0xffbe)
    window('选择截图区域')
    key(0xff1b)
    window('保存图片')
    key(0xffbe)
    w,h,a,b=window('选择截图区域')
    move(a+w*3//4,b+h*3//4)
    button(1)
    move(a+w//4,b+h//4)
    button(0)
    w,h,a,b=window('保存图片')
    time.sleep(.5)
    move(a+w-150,b+h-44)
    button(1)
    button(0)
    time.sleep(.5)
    saved=next(out.glob('FlyPin_*.png'))
    im=Image.open(saved).convert("RGBA")
    print(saved,im.size,im.getpixel((20,20)))
    assert im.size==(720,450) and im.getpixel((20,20))==(33,167,96,255)
finally:
    p.terminate()
    p.wait(3)
print("PASS X11 F1 Escape reverse-drag save 720x450 RGBA")
